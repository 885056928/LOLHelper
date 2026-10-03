"""从 101 站点实际使用的公开目录下载图标；不执行远程 JS，不枚举猜测 ID。"""
import argparse
import concurrent.futures
import hashlib
import io
import json
import re
from html import unescape
from html.parser import HTMLParser
from pathlib import Path
from urllib.parse import urlparse
from urllib.request import Request, urlopen
from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
ASSETS = ROOT / "Main" / "Assets" / "Icons"
REPORTS = ROOT / "reports"
BASE = "https://game.gtimg.cn/images/lol/act/img/"
SOURCES = {
    "champions": BASE + "js/heroList/hero_list.js",
    "items": BASE + "js/items/items.js",
    "runes": BASE + "js/runeList/rune_list2.js",
    "summoner-spells": BASE + "js/summonerskillList/summonerskill_list.js",
    "augments": BASE + "js/kiwi/kiwi_augments.json",
    "wards": BASE + "js/eyeskinList/eyeskin_list.js",
    "classic-champions": BASE + "jade/js/heroes_index.js",
    "classic-items": BASE + "jade/js/items.js",
    "masteries": BASE + "jade/js/masteries.js",
    "classic-runes": BASE + "jade/js/runes.js",
    "classic-spells": BASE + "jade/js/summoner.js",
}


def fetch(url):
    parsed = urlparse(url)
    if parsed.scheme != "https" or parsed.hostname not in {"game.gtimg.cn", "down.qq.com"}:
        raise ValueError("资源地址不属于已确认的腾讯 HTTPS CDN")
    with urlopen(Request(url, headers={"User-Agent": "LeagueAssistantAssetDownloader/1.0"}), timeout=20) as response:
        if urlparse(response.url).hostname not in {"game.gtimg.cn", "down.qq.com"}:
            raise ValueError("资源重定向到未知来源")
        return response.read()


def metadata(url):
    data = fetch(url)
    # 站点的 .js 目录实际返回 JSON，仅解析数据，不 eval 或运行下载的脚本。
    return json.loads(data.decode("utf-8-sig"))


class DescriptionParser(HTMLParser):
    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.parts = []
        self.ignored = 0

    def handle_starttag(self, tag, attrs):
        if tag in {"script", "style"}:
            self.ignored += 1
        elif not self.ignored and tag in {"br", "hr", "p", "div", "li"}:
            self.parts.append("\n")

    def handle_endtag(self, tag):
        if tag in {"script", "style"} and self.ignored:
            self.ignored -= 1
        elif not self.ignored and tag in {"p", "div", "li", "stats"}:
            self.parts.append("\n")

    def handle_data(self, data):
        if not self.ignored:
            self.parts.append(data)


def plain_text(value):
    if value is None:
        return ""
    parser = DescriptionParser()
    # 个别目录把标签空格和引号转义一并保存，先还原标记格式再提取可见文本。
    markup = re.sub(r"\\+(['\"])", r"\1", unescape(str(value)))
    markup = re.sub(r"<\s*(/?)\s*([A-Za-z][\w-]*)", r"<\1\2", markup)
    parser.feed(markup)
    text = "".join(parser.parts).replace("\xa0", " ").replace("\r", "")
    # 网站效果包含运行时公式和内嵌图标占位，不能猜测数值或把模板代码显示给玩家。
    text = re.sub(r"@[^@\n]+@", "〔动态数值〕", text)
    text = re.sub(r"%i:[^%]+%", "〔属性〕", text)
    text = re.sub(r"\{\{[^{}\n]+\}\}", "〔动态关键词〕", text)
    lines = [re.sub(r"[ \t]+", " ", line).strip() for line in text.splitlines()]
    text = "\n".join(line for line in lines if line).strip()
    if "〔动态数值〕" in text:
        text += "\n（网站未展开部分动态数值。）"
    if "〔动态关键词〕" in text:
        text += "\n（网站未展开部分动态关键词或技能名。）"
    return text


def describe(category, data):
    parts = []

    def spell_label(value):
        return "被动" if value.lower() == "passive" else value.upper()

    def append(label, value):
        if isinstance(value, list):
            value = " / ".join(str(x) for x in value)
        text = plain_text(value)
        if text and text != "-":
            parts.append((label + "：" if label else "") + text)

    if category in {"champions", "classic-champions"}:
        append("称号", data.get("title") if category == "classic-champions" else data.get("name"))
        roles = {"mage": "法师", "assassin": "刺客", "fighter": "战士", "tank": "坦克", "marksman": "射手", "support": "辅助"}
        append("定位", [roles.get(x, x) for x in data.get("roles", [])])
        append("介绍", data.get("shortBio") or data.get("introduce"))
        for key, label in [("hp", "基础生命值"), ("mp", "基础法力"), ("attackdamage", "基础攻击力"), ("armor", "基础护甲"), ("movespeed", "移动速度"), ("attackrange", "攻击距离")]:
            append(label, data.get(key))
        if data.get("passive"):
            passive = data["passive"]
            append("被动 · " + passive.get("name", ""), passive.get("description"))
        spell_order = {"passive": 0, "q": 1, "w": 2, "e": 3, "r": 4}
        for spell in sorted(data.get("spells", []), key=lambda x: spell_order.get(x.get("spellKey", "").lower(), 5)):
            append(spell_label(spell.get("spellKey", "")) + " · " + spell.get("name", ""), spell.get("description") or spell.get("dynamicDescription"))
    elif category in {"items", "classic-items"}:
        price = data.get("priceTotal", data.get("total", data.get("price")))
        if price is not None:
            append("价格", str(price) + " 金币")
        effect = data.get("description") or data.get("plaintext")
        effect_text = plain_text(effect)
        append("", effect if effect_text and effect_text != "-" else "站点未提供该装备的属性或效果说明。")
    elif category in {"runes", "classic-runes"}:
        append("符文系", data.get("styleName"))
        append("类型", data.get("slotLabel") or data.get("typeLabel"))
        append("", data.get("longdesc") or data.get("effect") or data.get("tooltip") or data.get("shortdesc"))
    elif category == "masteries":
        append("天赋树", data.get("treeLabel"))
        append("最高等级", data.get("maxRank"))
        append("效果", data.get("effect"))
    elif category in {"summoner-spells", "classic-spells", "abilities"}:
        append("所属英雄", data.get("ownerName"))
        append("技能位置", spell_label(data.get("spellKey", "")))
        append("解锁等级", data.get("summonerLevel", data.get("summonerlevel")))
        cooldown = data.get("cooldown")
        if cooldown is not None and str(cooldown).strip():
            append("冷却", str(cooldown) + " 秒")
        append("消耗", data.get("cost"))
        append("射程", data.get("range"))
        append("效果", data.get("description") or data.get("dynamicDescription"))
    elif category == "augments":
        append("品质", {"kPrismatic": "棱彩", "kGold": "黄金", "kSilver": "白银"}.get(data.get("level"), data.get("level")))
        append("效果", data.get("desc") or data.get("tooltip"))
    elif category == "wards":
        append("外观说明", data.get("description"))
        append("获取说明", data.get("regionalddescriptions"))
        if not parts:
            parts.append("守卫外观图标；站点未提供额外说明。")
    return "\n\n".join(parts) if parts else "站点未提供该图标的具体说明。"


def collect():
    entries = {}
    source_data = {}
    errors = []

    def add(category, identifier, name, url, variant="default", data=None, description_source=None):
        if not identifier or not url:
            return
        if not all(re.fullmatch(r"[A-Za-z0-9_-]+", str(part)) for part in (category, identifier, variant)):
            raise ValueError("图标标识包含不允许的路径字符")
        key = (category, str(identifier), variant)
        if key in entries:
            if data is not None:
                entries[key]["description"] = describe(category, data)
                entries[key]["descriptionSourceUrl"] = description_source or SOURCES.get(category, "")
            return
        entries[key] = {"category": category, "id": str(identifier), "name": name or str(identifier),
                        "variant": variant, "sourceUrl": url,
                        "file": f"{category}/{identifier}{'' if variant == 'default' else '-' + variant}.png",
                        "description": describe(category, data or {}),
                        "descriptionSourceUrl": description_source or SOURCES.get(category, "")}

    with concurrent.futures.ThreadPoolExecutor(max_workers=6) as pool:
        jobs = {pool.submit(metadata, url): category for category, url in SOURCES.items()}
        for job in concurrent.futures.as_completed(jobs):
            category = jobs[job]
            try:
                source_data[category] = job.result()
            except Exception as error:
                errors.append({"category": category, "sourceUrl": SOURCES[category], "error": str(error)})

    for hero in source_data.get("champions", {}).get("hero", []):
        add("champions", hero["heroId"], hero.get("title"), BASE + "champion/" + hero["alias"] + ".png", data=hero)
    for item in source_data.get("items", {}).get("items", []):
        add("items", item["itemId"], item.get("name"), item.get("iconPath"), data=item)

    def walk_runes(node, identifier=""):
        if isinstance(node, dict):
            if "icon" in node:
                add("runes", node.get("id", identifier), node.get("name"), node["icon"], data=node)
            for key, value in node.items():
                if isinstance(value, (dict, list)):
                    walk_runes(value, key if key.isdigit() else identifier)
        elif isinstance(node, list):
            for value in node:
                walk_runes(value, identifier)

    walk_runes(source_data.get("runes", {}).get("rune", {}))
    for identifier, spell in source_data.get("summoner-spells", {}).get("summonerskill", {}).items():
        add("summoner-spells", identifier, spell.get("name"), spell.get("icon"), data=spell)
    for augment in source_data.get("augments", []):
        add("augments", augment["augmentID"], augment.get("name_cn"), augment.get("large_Icon"), data=augment)
    for identifier, ward in source_data.get("wards", {}).get("eyeskin", {}).items():
        add("wards", identifier, ward.get("name"), ward.get("icon"), data=ward)
    for hero in source_data.get("classic-champions", {}).get("heroes", []):
        add("classic-champions", hero["heroId"], hero.get("name"), hero.get("portrait"), data=hero)
        add("classic-champions", hero["heroId"], hero.get("name"), hero.get("avatar"), "avatar", data=hero)
    for item in source_data.get("classic-items", {}).get("items", []):
        add("classic-items", item["itemId"], item.get("name"), item.get("icon"), data=item)
    for mastery in source_data.get("masteries", {}).get("masteries", []):
        add("masteries", mastery["masteryId"], mastery.get("name"), mastery.get("iconOn"), data=mastery)
        add("masteries", mastery["masteryId"], mastery.get("name"), mastery.get("iconOff"), "off", data=mastery)
    for rune in source_data.get("classic-runes", {}).get("runes", []):
        add("classic-runes", rune["runeId"], rune.get("name"), rune.get("icon"), data=rune)
    for spell in source_data.get("classic-spells", {}).get("summoner", []):
        add("classic-spells", spell["spellId"], spell.get("name"), spell.get("icon"), data=spell)

    # 英雄技能属于图标资源；不下载皮肤海报、视频和语音，避免把大媒体当作图标。
    heroes = source_data.get("champions", {}).get("hero", [])
    with concurrent.futures.ThreadPoolExecutor(max_workers=6) as pool:
        jobs = {pool.submit(metadata, BASE + "js/hero/" + h["heroId"] + ".js"): h for h in heroes}
        for job in concurrent.futures.as_completed(jobs):
            hero = jobs[job]
            try:
                detail = job.result()
                detail_url = BASE + "js/hero/" + hero["heroId"] + ".js"
                add("champions", hero["heroId"], hero.get("title"), BASE + "champion/" + hero["alias"] + ".png",
                    data={**detail.get("hero", hero), "spells": detail.get("spells", [])}, description_source=detail_url)
                for spell in detail.get("spells", []):
                    add("abilities", hero["heroId"] + "-" + spell["spellKey"], spell.get("name"), spell.get("abilityIconPath"),
                        data={**spell, "ownerName": hero.get("title")}, description_source=detail_url)
            except Exception as error:
                errors.append({"category": "abilities", "id": hero["heroId"], "error": str(error)})
    classic = source_data.get("classic-champions", {}).get("heroes", [])
    with concurrent.futures.ThreadPoolExecutor(max_workers=6) as pool:
        jobs = {pool.submit(metadata, BASE + "jade/js/heroes/" + str(h["heroId"]) + ".js"): h for h in classic}
        for job in concurrent.futures.as_completed(jobs):
            hero = jobs[job]
            try:
                detail = job.result()
                detail_url = BASE + "jade/js/heroes/" + str(hero["heroId"]) + ".js"
                for variant, url in [("default", hero.get("portrait")), ("avatar", hero.get("avatar"))]:
                    add("classic-champions", hero["heroId"], hero.get("name"), url, variant, data=detail, description_source=detail_url)
            except Exception as error:
                errors.append({"category": "classic-champions", "id": hero["heroId"], "error": str(error)})
    return sorted(entries.values(), key=lambda x: (x["category"], x["id"], x["variant"])), errors


def download(entry):
    try:
        target = (ASSETS / entry["file"]).resolve()
        # 外部目录和重试报告均需校验，禁止绝对路径或 ../ 越过本任务的资源目录。
        target.relative_to(ASSETS.resolve())
        if target.is_file():
            with Image.open(target) as image:
                image.verify()
        else:
            data = fetch(entry["sourceUrl"])
            with Image.open(io.BytesIO(data)) as image:
                # WPF 原生支持 PNG；JPEG 或 WebP 图标统一转换，避免引入运行时解码包。
                image.load()
                target.parent.mkdir(parents=True, exist_ok=True)
                temporary = target.with_suffix(".download")
                image.convert("RGBA").save(temporary, format="PNG")
                temporary.replace(target)
        with Image.open(target) as image:
            width, height = image.size
        return {**entry, "status": "Passed", "width": width, "height": height,
                "sha256": hashlib.sha256(target.read_bytes()).hexdigest()}
    except Exception as error:
        return {**entry, "status": "Failed", "error": str(error)}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--retry-failed", action="store_true")
    parser.add_argument("--metadata-only", action="store_true", help="只更新已有图标说明，不下载或改写图片")
    args = parser.parse_args()
    ASSETS.mkdir(parents=True, exist_ok=True)
    REPORTS.mkdir(exist_ok=True)
    report_path = REPORTS / "icon-download-report.json"
    if args.metadata_only:
        entries, errors = collect()
        lookup = {(x["category"], x["id"], x["variant"]): x for x in entries}
        previous = json.loads(report_path.read_text(encoding="utf-8"))
        updated = 0
        missing = []
        for entry in previous["entries"]:
            match = lookup.get((entry["category"], entry["id"], entry["variant"]))
            if match is not None:
                entry.update({key: match[key] for key in ["description", "descriptionSourceUrl"]})
                updated += 1
            elif entry["status"] == "Passed":
                missing.append({"category": entry["category"], "id": entry["id"], "variant": entry["variant"]})
        passed = [x for x in previous["entries"] if x["status"] == "Passed"]
        report_path.write_text(json.dumps(previous, ensure_ascii=False, indent=2), encoding="utf-8")
        (ASSETS / "manifest.json").write_text(json.dumps({"sourcePage": previous["sourcePage"], "entries": passed}, ensure_ascii=False, indent=2), encoding="utf-8")
        result = {"updated": updated, "availableIcons": len(passed), "sourceErrors": errors, "missingDescriptions": missing}
        (REPORTS / "icon-description-update.json").write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding="utf-8")
        print(json.dumps(result, ensure_ascii=True), flush=True)
        return 1 if errors or missing else 0
    if args.retry_failed:
        previous = json.loads(report_path.read_text(encoding="utf-8"))
        entries = previous["entries"]
        errors = previous["sourceErrors"]
    else:
        entries, errors = collect()
    print(f"CATALOG {len(entries)} icons; sourceErrors={len(errors)}", flush=True)
    results = []
    # 每个任务拥有不同文件，最多八个入站下载；输出清单仍按固定顺序整理。
    with concurrent.futures.ThreadPoolExecutor(max_workers=8) as pool:
        jobs = [pool.submit(download, entry) for entry in entries]
        for index, job in enumerate(concurrent.futures.as_completed(jobs), 1):
            results.append(job.result())
            if index % 200 == 0:
                print(f"PROGRESS {index}/{len(entries)}", flush=True)
    results.sort(key=lambda x: (x["category"], x["id"], x["variant"]))
    passed = [x for x in results if x["status"] == "Passed"]
    counts = {kind: sum(x["category"] == kind for x in passed) for kind in sorted({x["category"] for x in results})}
    report = {"sourcePage": "https://101.qq.com/#/rankings/rift", "sources": SOURCES,
              "counts": counts, "passed": len(passed), "failed": len(results) - len(passed),
              "sourceErrors": errors, "entries": results}
    report_path.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    (ASSETS / "manifest.json").write_text(json.dumps({"sourcePage": report["sourcePage"], "entries": passed}, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps({key: report[key] for key in ["counts", "passed", "failed", "sourceErrors"]}, ensure_ascii=True), flush=True)
    return 1 if errors or report["failed"] else 0


if __name__ == "__main__":
    raise SystemExit(main())

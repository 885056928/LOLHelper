"""从已确认的公开目录及 OP.GG 补充资源下载图标；不执行远程 JS，不枚举猜测 ID。"""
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
DATA_DRAGON = "https://ddragon.leagueoflegends.com/"
ALLOWED_HOSTS = {"game.gtimg.cn", "down.qq.com", "ddragon.leagueoflegends.com", "opgg-static.akamaized.net"}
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
    if parsed.scheme != "https" or parsed.hostname not in ALLOWED_HOSTS:
        raise ValueError("资源地址不属于已确认的官方 HTTPS CDN")
    with urlopen(Request(url, headers={"User-Agent": "LeagueAssistantAssetDownloader/1.0"}), timeout=20) as response:
        if urlparse(response.url).scheme != "https" or urlparse(response.url).hostname not in ALLOWED_HOSTS:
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
        append("英雄故事", data.get("shortBio") or data.get("introduce") or data.get("lore") or "官方资料未提供英雄故事。")
        for key, label in [("hp", "基础生命值"), ("hpperlevel", "成长生命值"), ("mp", "基础法力/能量"), ("mpperlevel", "成长法力/能量"), ("attackdamage", "基础攻击力"), ("attackdamageperlevel", "成长攻击力"), ("armor", "基础护甲"), ("armorperlevel", "成长护甲"), ("spellblock", "基础魔抗"), ("spellblockperlevel", "成长魔抗"), ("attackspeed", "基础攻击速度"), ("attackspeedperlevel", "成长攻速（%）"), ("hpregen", "基础生命回复"), ("hpregenperlevel", "成长生命回复"), ("mpregen", "基础法力/能量回复"), ("mpregenperlevel", "成长法力/能量回复"), ("movespeed", "移动速度"), ("attackrange", "攻击距离")]:
            append(label, data.get(key))
        if data.get("passive"):
            passive = data["passive"]
            append("被动 · " + passive.get("name", ""), passive.get("description"))
        spell_order = {"passive": 0, "q": 1, "w": 2, "e": 3, "r": 4}
        for spell in sorted(data.get("spells", []), key=lambda x: spell_order.get(x.get("spellKey", "").lower(), 5)):
            append(spell_label(spell.get("spellKey", "")) + " · " + spell.get("name", ""), describe("abilities", spell))
        append("英雄资料版本", data.get("version"))
        append("故事来源", data.get("loreSourceUrl"))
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


def hero_name(hero):
    # 腾讯普通英雄目录的 name 是称号，title 才是名字，不沿用经典目录的反向字段。
    return "·".join(x for x in [plain_text(hero.get("name")), plain_text(hero.get("title"))] if x)


def collect_heroes(catalog=None):
    catalog = catalog if catalog is not None else metadata(SOURCES["champions"])
    heroes = catalog["hero"]
    version = str(catalog["version"])
    entries, errors = [], []
    try:
        # 只使用与腾讯目录同一补丁的故事，不能默默混入另一个版本的数值。
        versions = metadata(DATA_DRAGON + "api/versions.json")
        story_version = next(v for v in versions if v.startswith(version + "."))
        story_base = DATA_DRAGON + "cdn/" + story_version + "/data/zh_CN/champion/"
        story_catalog = metadata(story_base[:-1] + ".json")["data"]
        stories = {str(x["key"]): x["id"] for x in story_catalog.values()}
    except Exception as error:
        return [], [{"category": "champions", "error": "同版本官方故事目录读取失败：" + str(error)}]

    def read_hero(hero):
        identifier = str(hero["heroId"])
        if not re.fullmatch(r"[0-9]+", identifier):
            raise ValueError("英雄 ID 无效")
        url = BASE + "js/hero/" + identifier + ".js"
        detail = metadata(url)
        if str(detail["hero"]["heroId"]) != identifier or str(detail["version"]) != version:
            raise ValueError("英雄详情 ID 或版本与目录不一致")
        spells = detail["spells"]
        if {x["spellKey"].lower() for x in spells} != {"passive", "q", "w", "e", "r"}:
            raise ValueError("英雄被动及 Q/W/E/R 技能不完整")
        alias = stories[identifier]
        if not re.fullmatch(r"[A-Za-z0-9]+", alias):
            raise ValueError("官方故事标识无效")
        story_url = story_base + alias + ".json"
        story = metadata(story_url)["data"][alias]
        if str(story["key"]) != identifier or not plain_text(story.get("lore")):
            raise ValueError("英雄故事 ID 不一致或内容缺失")
        name = hero_name(hero)
        data = {**detail["hero"], "spells": spells, "version": version, "lore": story["lore"],
                "loreSourceUrl": story_url}
        result = [{"category": "champions", "id": identifier, "name": name, "variant": "default",
                   "sourceUrl": BASE + "champion/" + hero["alias"] + ".png", "file": "champions/" + identifier + ".png",
                   "description": describe("champions", data), "descriptionSourceUrl": url}]
        for key in ["passive", "q", "w", "e", "r"]:
            group = [s for s in spells if s["spellKey"].lower() == key]
            # 同一槽位可能有多个形态或站点重复条目；保留不同说明，不能只取最后一条覆盖。
            descriptions = list(dict.fromkeys(s["name"] + "\n" + describe("abilities", {**s, "ownerName": name}) for s in group))
            result.append({"category": "abilities", "id": identifier + "-" + key, "name": " / ".join(dict.fromkeys(s["name"] for s in group)), "variant": "default",
                "sourceUrl": group[0]["abilityIconPath"], "file": "abilities/" + identifier + "-" + key + ".png",
                "description": "\n\n".join(descriptions) + "\n\n资料版本：" + version,
                "descriptionSourceUrl": url})
        return result

    with concurrent.futures.ThreadPoolExecutor(max_workers=6) as pool:
        jobs = {pool.submit(read_hero, hero): hero for hero in heroes}
        for job in concurrent.futures.as_completed(jobs):
            try:
                entries.extend(job.result())
            except Exception as error:
                errors.append({"category": "champions", "id": str(jobs[job]["heroId"]), "error": str(error)})
    return sorted(entries, key=lambda x: (x["category"], x["id"])), errors


def retain_history_icons(entries, previous):
    """旧战绩可能引用已从当前商店/符文目录移除的 ID，只补回缺失项，不覆盖当前资料。"""
    index = {(entry["category"], entry["id"], entry["variant"]): entry for entry in entries}
    for entry in previous:
        if entry["category"] not in {"items", "runes", "augments"}:
            continue
        key = (entry["category"], entry["id"], entry["variant"])
        if key not in index:
            index[key] = entry
    return sorted(index.values(), key=lambda x: (x["category"], x["id"], x["variant"]))


def collect_augments():
    """按腾讯当前强化目录补齐原始 ID，不把装备或普通符文的相同编号混入此分类。"""
    entries = []
    for augment in metadata(SOURCES["augments"]):
        identifier = str(augment["augmentID"])
        if not identifier.isdigit() or not augment.get("name_cn") or not augment.get("large_Icon"):
            raise ValueError("腾讯强化目录缺少有效 ID、中文名称或图标")
        entries.append({"category": "augments", "id": identifier, "variant": "default", "name": augment["name_cn"],
                        "sourceUrl": augment["large_Icon"], "file": f"augments/{identifier}.png",
                        "description": describe("augments", augment), "descriptionSourceUrl": SOURCES["augments"]})
    if not entries or len({entry["id"] for entry in entries}) != len(entries):
        raise ValueError("腾讯强化目录为空或包含重复 ID")
    return entries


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
        add("champions", hero["heroId"], hero_name(hero), BASE + "champion/" + hero["alias"] + ".png", data=hero)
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
    if "champions" in source_data:
        hero_entries, hero_errors = collect_heroes(source_data["champions"])
        for entry in hero_entries:
            entries[(entry["category"], entry["id"], entry["variant"])] = entry
        errors.extend(hero_errors)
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
    manifest = ASSETS / "manifest.json"
    previous = json.loads(manifest.read_text(encoding="utf-8-sig"))["entries"] if manifest.exists() else []
    return retain_history_icons(entries.values(), previous), errors


def download(entry, force=False):
    try:
        target = (ASSETS / entry["file"]).resolve()
        # 外部目录和重试报告均需校验，禁止绝对路径或 ../ 越过本任务的资源目录。
        target.relative_to(ASSETS.resolve())
        if target.is_file() and not force:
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
    parser.add_argument("--heroes-only", action="store_true", help="只更新已有英雄与技能名称、故事和属性，不下载图片")
    parser.add_argument("--augments-only", action="store_true", help="按腾讯目录补齐海克斯强化图标及说明，保留其他分类和历史强化")
    args = parser.parse_args()
    ASSETS.mkdir(parents=True, exist_ok=True)
    REPORTS.mkdir(exist_ok=True)
    report_path = REPORTS / "icon-download-report.json"
    if args.augments_only:
        previous = json.loads((ASSETS / "manifest.json").read_text(encoding="utf-8-sig"))
        try:
            index = {(entry["category"], entry["id"], entry["variant"]): entry for entry in previous["entries"]}
            # 同一个强化的图片地址也会随补丁改变；仅在来源变化时重新下载，校验成功前保留旧图片。
            results = [download(entry, force=index.get((entry["category"], entry["id"], entry["variant"]), {}).get("sourceUrl") not in (None, entry["sourceUrl"]))
                       for entry in collect_augments()]
            report = {"sourceUrl": SOURCES["augments"], "entries": results}
            (REPORTS / "augment-update-report.json").write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
            if any(entry["status"] != "Passed" for entry in results):
                print("强化图标下载不完整，保留原有清单；详情见 reports/augment-update-report.json", flush=True)
                return 1
            for entry in results:
                index[(entry["category"], entry["id"], entry["variant"])] = entry
            previous["entries"] = sorted(index.values(), key=lambda x: (x["category"], x["id"], x["variant"]))
            temporary = ASSETS / "manifest.pending.json"
            temporary.write_text(json.dumps(previous, ensure_ascii=False, indent=2), encoding="utf-8")
            temporary.replace(ASSETS / "manifest.json")
            print(f"Updated {len(results)} Tencent augment icons; other categories and historical IDs retained", flush=True)
            return 0
        except Exception as error:
            print(f"强化目录更新失败，保留原有清单：{error}", flush=True)
            return 1
    if args.metadata_only or args.heroes_only:
        entries, errors = collect_heroes() if args.heroes_only else collect()
        # 完整读取失败时不发布部分更新，保留上一次可用的离线资料。
        if errors:
            print(json.dumps({"sourceErrors": errors}, ensure_ascii=True), flush=True)
            return 1
        lookup = {(x["category"], x["id"], x["variant"]): x for x in entries}
        previous = json.loads((report_path if report_path.exists() else ASSETS / "manifest.json").read_text(encoding="utf-8"))
        updated = 0
        missing = []
        for entry in previous["entries"]:
            match = lookup.get((entry["category"], entry["id"], entry["variant"]))
            if match is not None:
                entry.update({key: match[key] for key in ["name", "description", "descriptionSourceUrl"]})
                updated += 1
            elif entry["status"] == "Passed" and (not args.heroes_only or entry["category"] in {"champions", "abilities"}):
                missing.append({"category": entry["category"], "id": entry["id"], "variant": entry["variant"]})
        passed = [x for x in previous["entries"] if x["status"] == "Passed"]
        available = {(x["category"], x["id"], x["variant"]) for x in passed}
        missing.extend({"category": x["category"], "id": x["id"], "variant": x["variant"]} for x in entries if (x["category"], x["id"], x["variant"]) not in available)
        if missing and (not args.heroes_only or any(x["category"] == "champions" for x in missing)):
            print(json.dumps({"missingLocalIcons": missing}, ensure_ascii=True), flush=True)
            return 1
        report_path.write_text(json.dumps(previous, ensure_ascii=False, indent=2), encoding="utf-8")
        (ASSETS / "manifest.json").write_text(json.dumps({"sourcePage": previous["sourcePage"], "entries": passed}, ensure_ascii=False, indent=2), encoding="utf-8")
        result = {"updated": updated, "availableIcons": len(passed), "sourceErrors": errors, "missingDescriptions": missing}
        (REPORTS / "icon-description-update.json").write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding="utf-8")
        print(json.dumps(result, ensure_ascii=True), flush=True)
        # 技能图片缺失不应阻止完整英雄文字资料更新；该技能仍包含在所属英雄说明中。
        return 1 if errors or (missing and not args.heroes_only) else 0
    if args.retry_failed:
        previous = json.loads(report_path.read_text(encoding="utf-8"))
        entries = previous["entries"]
        errors = previous["sourceErrors"]
    else:
        entries, errors = collect()
    if errors:
        print(json.dumps({"sourceErrors": errors}, ensure_ascii=True), flush=True)
        return 1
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

import unittest
import contextlib
import io
import json
import sys
import tempfile
from pathlib import Path
from unittest.mock import patch
import download_assets as assets
from download_assets import plain_text, describe


class IconDescriptionsTests(unittest.TestCase):
    def test_current_catalog_retains_historical_match_icons_without_overwriting_current(self):
        def entry(category, identifier, name):
            return {"category": category, "id": identifier, "variant": "default", "name": name}
        old = [entry("items", "3040", "炽天使之拥"), entry("runes", "8138", "眼球收集器"),
               entry("items", "1001", "旧鞋子"), entry("champions", "1", "旧英雄")]
        result = assets.retain_history_icons([entry("items", "1001", "当前鞋子")], old)
        self.assertEqual({(x["category"], x["id"]) for x in result}, {("items", "3040"), ("runes", "8138"), ("items", "1001")})
        self.assertEqual(next(x for x in result if x["id"] == "1001")["name"], "当前鞋子")

    def test_full_champion_name_uses_tencent_title_order(self):
        self.assertEqual(assets.hero_name({"name": "黑暗之女", "title": "安妮"}), "黑暗之女·安妮")
        self.assertEqual(assets.hero_name({"title": "安妮"}), "安妮")

    def test_hero_includes_growth_resistance_and_spell_parameters(self):
        text = describe("champions", {"name": "黑暗之女", "title": "安妮", "hp": "560", "hpperlevel": "96",
            "spellblock": "30", "attackspeed": "0.61", "lore": "安妮的背景故事。",
            "spells": [{"spellKey": "q", "name": "碎裂之火", "cooldown": "4", "cost": "60", "range": "625", "description": "造成魔法伤害。"}]})
        for value in ["安妮的背景故事", "成长生命值：96", "基础魔抗：30", "基础攻击速度：0.61", "冷却：4 秒", "消耗：60", "射程：625"]:
            self.assertIn(value, text)

    def test_missing_story_is_explicit(self):
        self.assertIn("未提供英雄故事", describe("champions", {"title": "安妮"}))

    def test_complete_hero_catalog_is_matched_by_id_and_version(self):
        catalog = {"version": "16.19", "hero": [{"heroId": "1", "name": "黑暗之女", "title": "安妮", "alias": "Annie"}]}
        spells = [{"spellKey": key, "name": key, "description": "技能效果", "abilityIconPath": assets.BASE + "spell/test.png"} for key in ["passive", "q", "w", "e", "r"]]
        spells.append({"spellKey": "q", "name": "另一形态", "description": "变形后的技能效果", "abilityIconPath": assets.BASE + "spell/other.png"})
        def source(url):
            if url.endswith("versions.json"): return ["16.20.1", "16.19.1"]
            if url.endswith("champion.json"): return {"data": {"DifferentAlias": {"id": "DifferentAlias", "key": "1"}}}
            if url.endswith("DifferentAlias.json"): return {"data": {"DifferentAlias": {"key": "1", "lore": "完整故事"}}}
            return {"version": "16.19", "hero": catalog["hero"][0], "spells": spells}
        with patch.object(assets, "metadata", side_effect=source):
            entries, errors = assets.collect_heroes(catalog)
        self.assertEqual(errors, [])
        self.assertEqual(len(entries), 6)
        hero = next(x for x in entries if x["category"] == "champions")
        self.assertEqual(hero["name"], "黑暗之女·安妮")
        self.assertIn("完整故事", hero["description"])
        self.assertIn("16.19.1", hero["description"])
        self.assertIn("变形后的技能效果", hero["description"])
        self.assertIn("变形后的技能效果", next(x for x in entries if x["id"] == "1-q")["description"])
        self.assertIn("黑暗之女·安妮", next(x for x in entries if x["category"] == "abilities")["description"])

    def test_incomplete_or_mismatched_hero_cannot_overwrite_good_data(self):
        catalog = {"version": "16.19", "hero": [{"heroId": "1", "name": "黑暗之女", "title": "安妮", "alias": "Annie"}]}
        complete = [{"spellKey": key} for key in ["passive", "q", "w", "e", "r"]]
        for detail in [{"version": "16.18", "hero": catalog["hero"][0], "spells": complete},
                       {"version": "16.19", "hero": {"heroId": "2"}, "spells": complete},
                       {"version": "16.19", "hero": catalog["hero"][0], "spells": complete[:-1]}]:
            def source(url):
                if url.endswith("versions.json"): return ["16.19.1"]
                if url.endswith("champion.json"): return {"data": {"Annie": {"id": "Annie", "key": "1"}}}
                return detail
            with self.subTest(detail=detail), patch.object(assets, "metadata", side_effect=source):
                entries, errors = assets.collect_heroes(catalog)
                self.assertTrue(errors)
                self.assertEqual(entries, [])
                self.assertNotIn("故事目录读取失败", errors[0]["error"])

    def test_source_failure_preserves_manifest_for_all_update_modes(self):
        for mode in [[], ["--metadata-only"], ["--heroes-only"]]:
            with self.subTest(mode=mode), tempfile.TemporaryDirectory() as folder:
                root = Path(folder)
                icons = root / "icons"
                icons.mkdir()
                path = icons / "manifest.json"
                original = json.dumps({"sourcePage": "腾讯101", "entries": []}, ensure_ascii=False)
                path.write_text(original, encoding="utf-8")
                failed = ([], [{"category": "champions", "error": "模拟详情请求失败"}])
                with patch.object(assets, "ASSETS", icons), patch.object(assets, "REPORTS", root / "reports"), patch.object(sys, "argv", ["download_assets.py", *mode]), patch.object(assets, "collect", return_value=failed), patch.object(assets, "collect_heroes", return_value=failed), patch.object(assets, "download") as download, contextlib.redirect_stdout(io.StringIO()):
                    self.assertEqual(assets.main(), 1)
                    self.assertEqual(path.read_text(encoding="utf-8"), original)
                    download.assert_not_called()

    def test_hero_update_keeps_other_categories_and_missing_skill_text(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            icons = root / "icons"
            icons.mkdir()
            path = icons / "manifest.json"
            item = {"category": "items", "id": "1", "variant": "default", "name": "装备", "description": "原装备效果", "status": "Passed"}
            hero = {"category": "champions", "id": "1", "variant": "default", "name": "安妮", "description": "旧资料", "status": "Passed"}
            path.write_text(json.dumps({"sourcePage": "腾讯101", "entries": [item, hero]}), encoding="utf-8")
            update = [{**hero, "name": "黑暗之女·安妮", "description": "含被动的完整资料", "descriptionSourceUrl": "英雄详情"},
                      {"category": "abilities", "id": "1-passive", "variant": "default"}]
            with patch.object(assets, "ASSETS", icons), patch.object(assets, "REPORTS", root / "reports"), patch.object(sys, "argv", ["download_assets.py", "--heroes-only"]), patch.object(assets, "collect_heroes", return_value=(update, [])), contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(assets.main(), 0)
            result = json.loads(path.read_text(encoding="utf-8"))["entries"]
            self.assertEqual(result[0], item)
            self.assertEqual(result[1]["description"], "含被动的完整资料")

    def test_item_preserves_attributes_effect_and_price(self):
        text = describe("items", {"price": "3500", "description": "<mainText><stats><attention>130</attention>法术强度</stats><br><br><passive>魔法乐章</passive><br>总法术强度提升30%。</mainText>"})
        self.assertIn("3500", text)
        self.assertIn("130法术强度", text)
        self.assertIn("魔法乐章\n总法术强度提升30%", text)
        self.assertNotIn("<", text)

    def test_html_entities_and_non_content_are_cleaned(self):
        self.assertEqual(plain_text("伤害&nbsp;&amp;&nbsp;护盾<br><script>bad()</script>持续3秒"), "伤害 & 护盾\n持续3秒")

    def test_dynamic_values_are_not_invented(self):
        text = plain_text("造成@Damage@伤害，获得%i:scaleAS%加成。")
        self.assertNotIn("@Damage@", text)
        self.assertIn("〔动态数值〕", text)
        self.assertNotIn("%i:", text)

    def test_unexpanded_keywords_are_marked(self):
        text = plain_text("技能施加{{ Item_Keyword_OnHit }}，触发{{SpellName}}。")
        self.assertNotIn("{{", text)
        self.assertIn("〔动态关键词〕", text)
        self.assertIn("未展开", text)

    def test_site_escaped_markup_is_cleaned(self):
        self.assertEqual(plain_text("< scaleAP>100%法术强度< /scaleAP>"), "100%法术强度")
        self.assertEqual(plain_text(r"+9 <lol-uikit-tooltipped-keyword key=\\\'Adaptive\\\'>适应之力</lol-uikit-tooltipped-keyword>"), "+9 适应之力")

    def test_entity_encoded_markup_is_cleaned(self):
        self.assertEqual(plain_text("&lt;b&gt;迅捷&lt;/b&gt;&lt;br&gt;增加移速"), "迅捷\n增加移速")

    def test_classic_mastery_uses_effect(self):
        text = describe("masteries", {"treeLabel": "攻击 Offense", "maxRank": 4, "effect": "+1/2/3/4%攻击速度"})
        self.assertIn("+1/2/3/4%攻击速度", text)
        self.assertIn("4", text)

    def test_hero_description_includes_own_abilities(self):
        text = describe("champions", {"name": "九尾妖狐", "title": "阿狸", "roles": ["mage", "assassin"],
            "spells": [{"spellKey": "e", "name": "魅惑妖术", "description": "魅惑第一个命中的敌人。"}]})
        self.assertIn("法师", text)
        self.assertIn("刺客", text)
        self.assertIn("魅惑妖术", text)
        self.assertIn("魅惑第一个命中的敌人", text)

    def test_missing_description_is_explicit(self):
        self.assertIn("未提供", describe("items", {}))
        self.assertIn("守卫", describe("wards", {}))


if __name__ == "__main__":
    unittest.main()

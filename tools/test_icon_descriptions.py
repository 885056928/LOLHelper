import unittest
from download_assets import plain_text, describe


class IconDescriptionsTests(unittest.TestCase):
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

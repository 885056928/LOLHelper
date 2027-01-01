using System.Globalization;
using System.Text.RegularExpressions;
using Main.Assets;

namespace Main.ViewModels;

/// <summary>仅把可核实的中文条件填入现有筛选表单。原句和玩家名均不发往模型。</summary>
internal static class HistoryQuery
{
    internal static (HistoryCriteria? Criteria, string Message) Parse(string query, IReadOnlyList<string> modes, DateOnly today)
    {
        var text = query.Trim().TrimEnd('？', '?', '。');
        if (text.Length is 0 or > 160)
        {
            return (null, "请输入 1 到 160 字的查询条件。");
        }
        var criteria = new HistoryCriteria();
        var encounter = Regex.Match(text, @"^(?:找出|查询)?我?(?:和|跟)(.+?)(?:一共)?(?:遇到过|遇到|碰到过|碰到)(?:多少次|几次|的对局)?$");
        if (encounter.Success)
        {
            criteria.Encounter = encounter.Groups[1].Value.Trim();
            return criteria.Encounter.Length > 0 ? (criteria, "") : (null, "请填写玩家名。");
        }

        text = Regex.Replace(text, @"[\s，,。]", "");
        var recent = Regex.Match(text, @"(?:最近|近)([0-9]{1,6})(天|局|场)");
        if (recent.Success)
        {
            var n = int.Parse(recent.Groups[1].Value, CultureInfo.InvariantCulture);
            if (n <= 0)
            {
                return (null, "最近天数或局数必须大于零。");
            }
            if (recent.Groups[2].Value == "天")
            {
                if (n > today.DayNumber + 1)
                {
                    return (null, "最近天数超出可用日期范围。");
                }
                criteria.Start = today.AddDays(1 - n).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                criteria.End = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
            else
            {
                criteria.Recent = n.ToString(CultureInfo.InvariantCulture);
            }
            text = text.Remove(recent.Index, recent.Length);
        }
        else if (text.Contains("今天") || text.Contains("昨天"))
        {
            var day = text.Contains("昨天") ? "昨天" : "今天";
            criteria.Start = criteria.End = today.AddDays(day == "昨天" ? -1 : 0).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            text = text.Replace(day, "");
        }

        // 离散计数的严格比较可精确转换为闭区间；小数 KDA 和时长不做近似换算。
        var counts = Regex.Matches(text, @"(击杀|助攻|死亡|阵亡)(至少|不少于|超过|大于|最多|不超过|小于|少于|等于|>=|<=|>|<|=)?([0-9]{1,6})(?:次|个)?");
        foreach (Match count in counts.Cast<Match>().Reverse())
        {
            var range = count.Groups[1].Value switch
            {
                "击杀" => criteria.Kills, "助攻" => criteria.Assists, _ => criteria.Deaths
            };
            var value = int.Parse(count.Groups[3].Value, CultureInfo.InvariantCulture);
            var op = count.Groups[2].Value;
            if (op is "至少" or "不少于" or ">=" or "超过" or "大于" or ">" or "等于" or "=" or "")
            {
                if (range.Minimum.Length > 0)
                {
                    return (null, "有重复下限，请直接填写数值范围。");
                }
                range.Minimum = (value + (op is "超过" or "大于" or ">" ? 1 : 0)).ToString(CultureInfo.InvariantCulture);
            }
            if (op is "最多" or "不超过" or "<=" or "小于" or "少于" or "<" or "等于" or "=" or "")
            {
                if (range.Maximum.Length > 0)
                {
                    return (null, "有重复上限，请直接填写数值范围。");
                }
                range.Maximum = (value - (op is "小于" or "少于" or "<" ? 1 : 0)).ToString(CultureInfo.InvariantCulture);
            }
            text = text.Remove(count.Index, count.Length);
        }

        var mode = modes.Where(m => m != "全部模式" && m != HistoryCriteria.Ranked && text.Contains(m))
            .OrderByDescending(m => m.Length).FirstOrDefault();
        if (mode is not null)
        {
            criteria.Mode = mode;
            text = text.Replace(mode, "");
        }
        else if (text.Contains("排位") && !text.Contains("单双") && !text.Contains("灵活"))
        {
            criteria.Mode = HistoryCriteria.Ranked;
            text = text.Replace("排位赛", "").Replace("排位", "");
        }
        var won = Regex.Match(text, "获胜|胜利|赢了|赢|胜");
        var lost = Regex.Match(text, "失败|落败|输了|输|败|负");
        if (won.Success && lost.Success)
        {
            return (null, "胜负要求冲突，请保留一种结果。");
        }
        if (won.Success || lost.Success)
        {
            criteria.Result = won.Success ? "胜" : "负";
            text = text.Replace(won.Success ? won.Value : lost.Value, "");
        }
        var award = Regex.Match(text, "MVP|SVP", RegexOptions.IgnoreCase);
        if (award.Success)
        {
            criteria.Award = award.Value.ToUpperInvariant();
            text = text.Remove(award.Index, award.Length);
        }
        var lane = Regex.Match(text, "上单|上路|打野|中单|中路|下路|辅助|ADC", RegexOptions.IgnoreCase);
        if (lane.Success)
        {
            criteria.Lane = lane.Value.ToUpperInvariant() switch
            {
                "上单" or "上路" => "TOP", "打野" => "JUNGLE", "中单" or "中路" => "MIDDLE",
                "下路" or "ADC" => "BOTTOM", _ => "UTILITY"
            };
            text = text.Remove(lane.Index, lane.Length);
        }

        // 先识别主体，再按本地资料中的完整名、英雄称号或名字匹配，未知词不静默丢弃。
        var names = GameIconCatalog.Entries.Where(e => e.Category is "champions" or "items" or "augments")
            .SelectMany(e => e.Category == "champions" ? e.Name.Split('·').Append(e.Name) : [e.Name])
            .Where(n => n.Length > 0 && text.Contains(n, StringComparison.OrdinalIgnoreCase)).Distinct()
            .OrderByDescending(n => n.Length).ToArray();
        var own = new List<string>();
        var allies = new List<string>();
        var enemies = new List<string>();
        var target = own;
        var noise = new Regex(@"^(?:找出|查询|查一下|看看|我的|我|使用|玩了|玩|选择|同时拥有|拥有|同时有|出了|装备|强化|拿到|但|最终|对局|比赛|场次|里面|里|中|有|的|和|与|、|了)");
        while (text.Length > 0)
        {
            var side = Regex.Match(text, "^(对面|对方|敌方|对手|队友|我方|本人)");
            if (side.Success)
            {
                target = side.Value switch { "队友" or "我方" => allies, "本人" => own, _ => enemies };
                text = text[side.Length..];
                continue;
            }
            var id = Regex.Match(text, "^[0-9]{1,9}");
            if (id.Success && id.Value[0] != '0')
            {
                target.Add(id.Value);
                text = text[id.Length..];
                continue;
            }
            var name = names.FirstOrDefault(n => text.StartsWith(n, StringComparison.OrdinalIgnoreCase));
            if (name is not null)
            {
                target.Add(name);
                text = text[name.Length..];
                continue;
            }
            var filler = noise.Match(text);
            if (!filler.Success)
            {
                return (null, $"未识别“{text}”，请使用本地资料名称或手动筛选。");
            }
            text = text[filler.Length..];
        }
        criteria.Search = string.Join(" ", own);
        criteria.AllyHeroes = string.Join(" ", allies);
        criteria.EnemyHeroes = string.Join(" ", enemies);
        if (!recent.Success && criteria.Start.Length == 0 && counts.Count == 0 && criteria.Mode == "全部模式" &&
            criteria.Result == "全部结果" && !lane.Success && !award.Success && own.Count + allies.Count + enemies.Count == 0)
        {
            return (null, "没有识别到查询条件，已保留原筛选。");
        }
        var error = criteria.Validate();
        return error.Length == 0 ? (criteria, "") : (null, error);
    }
}

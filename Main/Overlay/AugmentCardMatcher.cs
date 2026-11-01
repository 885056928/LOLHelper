using System.Text;
using System.Windows;
using LCU_API;
using Main.Assets;

namespace Main.Overlay;

internal sealed record AugmentCard(int Id, string Name, int? Tier, Rect NameBounds)
{
    public string TierText => Tier is { } value ? "T" + value : "未知";
    // 以识别到的标题字号作为缩放基准，将标记放在卡片下方空白处，而不是写死屏幕坐标。
    public Point MarkerCenter => new(NameBounds.Left + NameBounds.Width / 2, NameBounds.Top + NameBounds.Height * 9.5);
}

internal sealed class AugmentCardMatcher
{
    public AugmentCardMatcher(AramMayhemRankings rankings)
    {
        var tiers = rankings.Augments.ToDictionary(x => x.AugmentId);
        var names = rankings.Augments.Select(x => (x.AugmentId, x.Name))
            .Concat(GameIconCatalog.Entries.Where(x => x.Category == "augments" && int.TryParse(x.Id, out _)).Select(x => (int.Parse(x.Id), x.Name)));
        _names = names.Where(x => Normalize(x.Name).Length >= 2).GroupBy(x => Normalize(x.Name))
            .Where(group => group.Select(x => x.Item1).Distinct().Count() == 1)
            .ToDictionary(group => group.Key, group => (group.First().Item1, group.First().Name,
                tiers.TryGetValue(group.First().Item1, out var rank) ? (int?)rank.Tier : null));
    }

    private readonly Dictionary<string, (int Id, string Name, int? Tier)> _names;

    public IReadOnlyList<AugmentCard> FindTitles(OcrFrame frame)
    {
        var found = new List<AugmentCard>();
        foreach (var line in frame.Words.GroupBy(x => x.Line))
        {
            var words = line.OrderBy(x => x.X).ToArray();
            for (var start = 0; start < words.Length; start++)
            {
                var text = new StringBuilder();
                var bounds = new Rect(words[start].X, words[start].Y, words[start].Width, words[start].Height);
                for (var end = start; end < Math.Min(words.Length, start + 20); end++)
                {
                    var word = words[end];
                    if (end > start && word.X - (words[end - 1].X + words[end - 1].Width) > Math.Max(word.Height, words[end - 1].Height) * 2.5) break;
                    text.Append(Normalize(word.Text));
                    bounds.Union(new Rect(word.X, word.Y, word.Width, word.Height));
                    if (_names.TryGetValue(text.ToString(), out var entry) && bounds.Height >= 12 && bounds.Top > frame.Height * .2 && bounds.Bottom < frame.Height * .8)
                        found.Add(new(entry.Id, entry.Name, entry.Tier, bounds));
                }
            }
        }
        // “灵魂虹吸”含“虹吸”等真实短名称；同一物理标题优先完整长名称，不能当成额外一张卡。
        return found.Where(candidate => !found.Any(other => other.Id != candidate.Id && Normalize(other.Name).Length > Normalize(candidate.Name).Length &&
                Rect.Intersect(other.NameBounds, candidate.NameBounds) is var overlap && !overlap.IsEmpty &&
                overlap.Width * overlap.Height >= candidate.NameBounds.Width * candidate.NameBounds.Height * .75))
            .GroupBy(x => x.Id).Select(x => x.OrderByDescending(y => y.NameBounds.Height).First()).OrderBy(x => x.NameBounds.Left).ToArray();
    }

    public IReadOnlyList<AugmentCard> FindSelection(OcrFrame frame)
    {
        var titles = FindTitles(frame);
        // 必须确认三个横向分离、同高度的标题；不以单个HUD文字或旧截图猜测当前选择面板。
        if (titles.Count != 3 || titles[2].NameBounds.Left - titles[0].NameBounds.Left < frame.Width * .25 ||
            titles.Zip(titles.Skip(1)).Any(pair => pair.Second.NameBounds.Left - pair.First.NameBounds.Right < frame.Width * .05) ||
            titles.Max(x => x.NameBounds.Top) - titles.Min(x => x.NameBounds.Top) > titles.Max(x => x.NameBounds.Height) * 2 ||
            titles.Any(x => x.MarkerCenter.Y + 24 >= frame.Height)) return [];
        return titles;
    }

    private static string Normalize(string text) => string.Concat(text.Normalize(NormalizationForm.FormKC).Where(char.IsLetterOrDigit));
}

using System.Text;
using System.Windows;
using LCU_API;
using Main.Assets;

namespace Main.Overlay;

internal sealed record AugmentCard(int Id, string Name, int? Tier, Rect NameBounds)
{
    public bool IsPending { get; init; }
    public string TierText => IsPending ? "…" : Tier is { } value ? "T" + value : "未知";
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
        => FindTitleCandidates(frame).GroupBy(x => x.Id).Select(x => x.OrderByDescending(y => y.NameBounds.Height).First()).OrderBy(x => x.NameBounds.Left).ToArray();

    internal IReadOnlyList<AugmentCard> FindTitleCandidates(OcrFrame frame)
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
                    // 中文 OCR 在悬停提示出现时可能把“护”拆成左右偏旁。仅合并同一行的确切拆字，仍须完整命中唯一名称。
                    var title = text.ToString().Replace("扌户", "护", StringComparison.Ordinal);
                    if (_names.TryGetValue(title, out var entry) && bounds.Height >= 12 && bounds.Top > frame.Height * .2 && bounds.Bottom < frame.Height * .8)
                    {
                        found.Add(new(entry.Id, entry.Name, entry.Tier, bounds));
                    }
                }
            }
        }
        // “灵魂虹吸”含“虹吸”等真实短名称；同一物理标题优先完整长名称，不能当成额外一张卡。
        return found.Where(candidate => !found.Any(other => other.Id != candidate.Id && Normalize(other.Name).Length > Normalize(candidate.Name).Length &&
                Rect.Intersect(other.NameBounds, candidate.NameBounds) is var overlap && !overlap.IsEmpty &&
                overlap.Width * overlap.Height >= candidate.NameBounds.Width * candidate.NameBounds.Height * .75))
            .DistinctBy(x => (x.Id, x.NameBounds)).OrderBy(x => x.NameBounds.Left).ToArray();
    }

    public IReadOnlyList<AugmentCard> FindSelection(OcrFrame frame)
    {
        var titles = FindTitleCandidates(frame);
        AugmentCard[] best = [];
        var bestHeight = 0d;
        var bestAlignment = double.MaxValue;
        var ambiguous = false;
        var tolerance = frame.Width * .002;
        // 悬停提示可带来额外标题或同一强化的第二个位置；按三卡的同排、等距布局筛选，而不是要求全屏恰好三个名称。
        for (var left = 0; left < titles.Count - 2; left++)
        for (var middle = left + 1; middle < titles.Count - 1; middle++)
        for (var right = middle + 1; right < titles.Count; right++)
        {
            var row = new[] { titles[left], titles[middle], titles[right] };
            if (row.Select(x => x.Id).Distinct().Count() != 3) continue;
            var centers = row.Select(x => x.NameBounds.Left + x.NameBounds.Width / 2).ToArray();
            var firstGap = centers[1] - centers[0];
            var secondGap = centers[2] - centers[1];
            var spread = row.Max(x => x.NameBounds.Top) - row.Min(x => x.NameBounds.Top);
            var height = row.Average(x => x.NameBounds.Height);
            if (Math.Min(firstGap, secondGap) < frame.Width * .12 || Math.Max(firstGap, secondGap) > Math.Min(firstGap, secondGap) * 1.4 ||
                spread > row.Max(x => x.NameBounds.Height) * .75 || row.Any(x => x.MarkerCenter.Y + 24 >= frame.Height)) continue;
            // 卡片标题应同高、等距；不能因悬停提示字号更大就让它抢占真实卡槽。
            var alignment = spread + Math.Abs(firstGap - secondGap) + (row.Max(x => x.NameBounds.Height) - row.Min(x => x.NameBounds.Height)) * 4;
            if (alignment < bestAlignment - tolerance)
            {
                best = row;
                bestHeight = height;
                bestAlignment = alignment;
                ambiguous = false;
            }
            else if (Math.Abs(alignment - bestAlignment) <= tolerance)
            {
                if (!row.Select(x => x.Id).SequenceEqual(best.Select(x => x.Id))) ambiguous = true;
                else if (height > bestHeight) { best = row; bestHeight = height; }
            }
        }
        return ambiguous ? [] : best;
    }

    private static string Normalize(string text) => string.Concat(text.Normalize(NormalizationForm.FormKC).Where(char.IsLetterOrDigit));
}

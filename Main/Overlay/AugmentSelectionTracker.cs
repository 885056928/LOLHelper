using System.Windows;

namespace Main.Overlay;

/// <summary>只在完整三卡确认后跟踪卡槽；刷新中的卡槽不复用旧评级，其他已识别卡槽保持显示。</summary>
internal sealed class AugmentSelectionTracker
{
    public AugmentSelectionTracker(AugmentCardMatcher matcher) => _matcher = matcher;

    private readonly AugmentCardMatcher _matcher;
    private IReadOnlyList<AugmentCard> _anchors = [];
    private Size _frameSize;

    public void Reset()
    {
        _anchors = [];
        _frameSize = default;
    }

    public IReadOnlyList<AugmentCard> Update(OcrFrame frame)
    {
        var size = new Size(frame.Width, frame.Height);
        if (_frameSize != size) Reset();
        var complete = _matcher.FindSelection(frame);
        if (complete.Count == 3 && (_anchors.Count != 3 || complete.Where((card, index) => !Fits(card, _anchors[index], frame.Width)).Any()))
        {
            // OCR标题边界会有几个像素的抖动；同一行卡槽保持锚点，避免标签按字号倍数上下跳动。
            _anchors = complete;
            _frameSize = size;
            return complete.Select((card, index) => card with { NameBounds = _anchors[index].NameBounds }).ToArray();
        }
        if (_anchors.Count != 3) return [];
        var candidates = _matcher.FindTitleCandidates(frame);
        var visible = _anchors.Select(anchor => FindInSlot(candidates, anchor, frame.Width)).ToArray();
        // 至少两个真实标题仍在原卡槽，才能确认面板仍在；只有一个或全无时立即撤下，不延用旧画面。
        var confirmed = visible.Where(x => x is not null).ToArray();
        if (confirmed.Length < 2 || confirmed.Select(x => x!.Id).Distinct().Count() != confirmed.Length)
        {
            Reset();
            return [];
        }
        return visible.Select((card, index) => card is not null ? card with { NameBounds = _anchors[index].NameBounds } :
            new AugmentCard(0, "正在识别", null, _anchors[index].NameBounds) { IsPending = true }).ToArray();
    }

    private static AugmentCard? FindInSlot(IReadOnlyList<AugmentCard> candidates, AugmentCard anchor, int width)
    {
        double Distance(AugmentCard card) => Math.Abs(card.NameBounds.Left + card.NameBounds.Width / 2 - anchor.NameBounds.Left - anchor.NameBounds.Width / 2) +
            Math.Abs(card.NameBounds.Top - anchor.NameBounds.Top) * 2 + Math.Abs(card.NameBounds.Height - anchor.NameBounds.Height) * 2;
        var choices = candidates.Where(card => Fits(card, anchor, width)).GroupBy(x => x.Id)
            .Select(group => group.OrderBy(Distance).First()).OrderBy(Distance).ToArray();
        if (choices.Length == 0) return null;
        // 同槽出现两个位置/字号难以区分的不同名称时显示识别中，不能优先猜旧ID或更大字号。
        if (choices.Length > 1 && Distance(choices[1]) - Distance(choices[0]) <= anchor.NameBounds.Height * .25) return null;
        return choices[0];
    }

    private static bool Fits(AugmentCard card, AugmentCard anchor, int width)
        => Math.Abs(card.NameBounds.Left + card.NameBounds.Width / 2 - anchor.NameBounds.Left - anchor.NameBounds.Width / 2) < width * .06 &&
           Math.Abs(card.NameBounds.Top + card.NameBounds.Height / 2 - anchor.NameBounds.Top - anchor.NameBounds.Height / 2) < anchor.NameBounds.Height * .8;
}

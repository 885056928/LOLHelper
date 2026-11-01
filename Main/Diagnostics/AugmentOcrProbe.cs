using System.IO;
using System.Text.Json;
using LCU_API;
using Main.Overlay;

namespace Main.Diagnostics;

internal static class AugmentOcrProbe
{
    public static async Task<string> RunAsync(string imagePath, string? baselinePath = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var worker = new AugmentOcrWorker();
        using var cache = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(LcuClient.MayhemRankingDirectory, "aram-mayhem.json"), timeout.Token));
        var rankings = JsonSerializer.Deserialize<AramMayhemRankings>(cache.RootElement.GetProperty("Rankings"))!;
        var matcher = new AugmentCardMatcher(rankings);
        var tracker = new AugmentSelectionTracker(matcher);
        if (baselinePath is not null)
        {
            var baseline = await worker.ReadAsync(new { ImagePath = Path.GetFullPath(baselinePath) }, timeout.Token);
            tracker.Update(baseline);
        }
        var frame = await worker.ReadAsync(new { ImagePath = Path.GetFullPath(imagePath) }, timeout.Token);
        var cards = tracker.Update(frame);
        return JsonSerializer.Serialize(new { Status = "Passed", ReadOnly = true, rankings.Patch, frame.Width, frame.Height,
            TitleMatches = matcher.FindTitles(frame).Select(x => new { x.Id, x.Name, x.TierText, x.MarkerCenter.X, x.MarkerCenter.Y }),
            DisplayedCardCount = cards.Count, PendingCardCount = cards.Count(x => x.IsPending) }, new JsonSerializerOptions { WriteIndented = true });
    }
}

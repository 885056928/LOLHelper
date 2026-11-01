using System.IO;
using System.Text.Json;
using LCU_API;
using Main.Overlay;

namespace Main.Diagnostics;

internal static class AugmentOcrProbe
{
    public static async Task<string> RunAsync(string imagePath)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var worker = new AugmentOcrWorker();
        var frame = await worker.ReadAsync(new { ImagePath = Path.GetFullPath(imagePath) }, timeout.Token);
        using var cache = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(LcuClient.MayhemRankingDirectory, "aram-mayhem.json"), timeout.Token));
        var rankings = JsonSerializer.Deserialize<AramMayhemRankings>(cache.RootElement.GetProperty("Rankings"))!;
        var matcher = new AugmentCardMatcher(rankings);
        return JsonSerializer.Serialize(new { Status = "Passed", ReadOnly = true, rankings.Patch, frame.Width, frame.Height,
            TitleMatches = matcher.FindTitles(frame).Select(x => new { x.Id, x.Name, x.TierText, x.MarkerCenter.X, x.MarkerCenter.Y }),
            DisplayedCardCount = matcher.FindSelection(frame).Count }, new JsonSerializerOptions { WriteIndented = true });
    }
}

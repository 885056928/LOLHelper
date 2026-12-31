using System.Windows;
using Main.Diagnostics;
using Main.ViewModels;
using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Main;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            if (e.Args.Contains("--self-test"))
            {
                await File.WriteAllTextAsync(ArgumentValue(e.Args, "--self-test") ?? "self-test-result.txt", await SelfTests.RunAsync());
                Shutdown(0);
                return;
            }
            if (e.Args.Contains("--probe"))
            {
                await File.WriteAllTextAsync(ArgumentValue(e.Args, "--probe") ?? "live-probe.json", await LiveProbe.RunAsync());
                Shutdown(0);
                return;
            }
            if (e.Args.Contains("--probe-mayhem"))
            {
                await File.WriteAllTextAsync(ArgumentValue(e.Args, "--probe-mayhem") ?? "mayhem-rankings.json", await LiveProbe.MayhemRankingsAsync());
                Shutdown(0);
                return;
            }
            if (int.TryParse(ArgumentValue(e.Args, "--probe-mayhem-hero"), out var probeChampion))
            {
                await File.WriteAllTextAsync(ArgumentValue(e.Args, "--hero-report") ?? "hero-recommendations.json", await LiveProbe.MayhemChampionRecommendationsAsync(probeChampion));
                Shutdown(0);
                return;
            }
            if (ArgumentValue(e.Args, "--ocr-image") is { } ocrImage)
            {
                await File.WriteAllTextAsync(ArgumentValue(e.Args, "--ocr-report") ?? "ocr-report.json", await AugmentOcrProbe.RunAsync(ocrImage, ArgumentValue(e.Args, "--ocr-baseline")));
                Shutdown(0);
                return;
            }
            if (e.Args.Contains("--update-icons"))
            {
                await File.WriteAllTextAsync(ArgumentValue(e.Args, "--update-icons") ?? "icon-update-result.json", await LiveProbe.UpdateIconsAsync());
                Shutdown(0);
                return;
            }
            var snapshotPath = ArgumentValue(e.Args, "--snapshot");
            var demo = e.Args.Contains("--demo") || snapshotPath is not null;
            var model = new MainViewModel(demo ? null : new LCU_API.MatchHistoryDatabase());
            if (!demo && !e.Args.Contains("--mayhem-rankings"))
            {
                // 第一轮监控前先恢复开关，避免用默认值发出用户已经关闭的操作。
                await model.RestoreSettingsAsync();
            }
            if (demo && !e.Args.Contains("--offline")) model.LoadDemo(e.Args.Contains("--analysis") ? "ChampSelect" : "GameStart");
            if (ArgumentValue(e.Args, "--category") is { } category) model.IconLibrary.Category = category;
            if (ArgumentValue(e.Args, "--search") is { } search) model.IconLibrary.SearchTerm = search;
            if (int.TryParse(ArgumentValue(e.Args, "--page"), out var page)) model.SelectedPage = page;
            Window window;
            if (e.Args.Contains("--mayhem-rankings"))
            {
                // 排行预览仅执行只读探测，不启动主窗口或自动操作，供实际资料截图验证。
                var previewChampion = int.TryParse(ArgumentValue(e.Args, "--champion"), out var selectedChampion) ? selectedChampion : 0;
                using var report = System.Text.Json.JsonDocument.Parse(previewChampion > 0 ? await LiveProbe.MayhemChampionRecommendationsAsync(previewChampion) : await LiveProbe.MayhemRankingsAsync());
                var result = report.RootElement;
                var rankings = System.Text.Json.JsonSerializer.Deserialize<LCU_API.AramMayhemRankings>(result.GetProperty("Rankings"))!;
                var rankingModel = new MayhemRankingsViewModel();
                rankingModel.SelectChampion(previewChampion);
                rankingModel.Apply(new(rankings, result.GetProperty("CheckedAt").GetDateTimeOffset(), result.GetProperty("IsStale").GetBoolean(),
                    result.GetProperty("Message").GetString()!), result.GetProperty("GameVersion").GetString()!);
                if (previewChampion > 0) rankingModel.ApplyRecommendations(System.Text.Json.JsonSerializer.Deserialize<LCU_API.MayhemChampionRecommendations>(result.GetProperty("Recommendations"))!);
                if (e.Args.Contains("--augments")) rankingModel.ShowAugmentsCommand.Execute(null);
                window = new Views.MayhemRankingsWindow(rankingModel);
            }
            else window = e.Args.Contains("--match-details") && model.PersonalMatches.Count > 0
                ? new Views.MatchDetailsWindow(model.CreateMatchDetails(model.PersonalMatches[0]))
                : e.Args.Contains("--analysis") || e.Args.Contains("--analysis-full") ? new Views.AnalysisWindow(model) : new MainWindow(model, demo);
            if (int.TryParse(ArgumentValue(e.Args, "--width"), out var width)) window.Width = width;
            if (snapshotPath is not null && int.TryParse(ArgumentValue(e.Args, "--height"), out var height)) window.Height = height;
            MainWindow = window;
            if (window is Views.MatchDetailsWindow or Views.AnalysisWindow or Views.MayhemRankingsWindow) window.Closed += (_, _) => Shutdown(0);
            window.Show();
            if (snapshotPath is not null)
            {
                await Dispatcher.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.ApplicationIdle);
                // 截图包含共享自定义标题栏，保证预览能验证完整窗口样式。
                var visual = window;
                var bitmap = new RenderTargetBitmap((int)visual.ActualWidth, (int)visual.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(visual);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var file = File.Create(snapshotPath)) encoder.Save(file);
                window.Close();
            }
        }
        catch (Exception ex)
        {
            var path = ArgumentValue(e.Args, "--self-test") ?? ArgumentValue(e.Args, "--hero-report") ?? ArgumentValue(e.Args, "--ocr-report") ?? ArgumentValue(e.Args, "--probe") ?? ArgumentValue(e.Args, "--probe-mayhem") ?? ArgumentValue(e.Args, "--update-icons") ?? "startup-error.txt";
            await File.WriteAllTextAsync(path, "FAIL: " + (e.Args.Contains("--self-test") ? ex.ToString() : ex.Message));
            Shutdown(1);
        }
    }

    private static string? ArgumentValue(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length && !args[index + 1].StartsWith("--", StringComparison.Ordinal) ? args[index + 1] : null;
    }
}

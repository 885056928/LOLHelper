using Main.ViewModels;
using Main.Overlay;
using LCU_API;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;

namespace Main.Diagnostics;

internal static class AugmentOverlayTests
{
    public static async Task RunAsync()
    {
        var model = new MainViewModel();
        SelfTests.Equal(File.Exists(Path.Combine(AppContext.BaseDirectory, "Overlay", "Recognize-Augments.ps1")), true, "构建及发布必须包含系统OCR辅助脚本");
        SelfTests.Equal(model.AugmentOverlayEnabled, true, "强化评级默认开启");
        SelfTests.Equal(model.IsMayhemGame, false, "未确认海克斯对局不能截图");
        model.AugmentOverlayEnabled = false;
        SelfTests.Equal(model.AugmentOverlayStatus.Contains("关闭"), true, "关闭状态有明确说明");
        var rankings = new AramMayhemRankings("16.21", [], [new(1, 1325, "玻璃大炮", 0, 10), new(2, 1048, "珠光护手", 1, 8), new(3, 1133, "魔法飞弹", 2, 5)]);
        var matcher = new AugmentCardMatcher(rankings);
        var frame = new OcrFrame(1280, 720,
        [
            new("玻", 200, 270, 20, 22, 0), new("璃", 222, 270, 20, 22, 0), new("大", 244, 270, 20, 22, 0), new("炮", 266, 270, 20, 22, 0),
            new("珠光护手", 600, 270, 90, 22, 0), new("魔法飞弹", 1000, 270, 90, 22, 0)
        ], "");
        var cards = matcher.FindSelection(frame);
        SelfTests.Equal(cards.Count, 3, "跨OCR分词识别同排三张卡片");
        SelfTests.Equal(cards[0].TierText, "T0", "OP梯队0显示为用户要求的T0");
        SelfTests.Equal(cards[1].TierText, "T1", "评级匹配真实强化ID");
        SelfTests.Equal(cards[2].TierText, "T2", "三张卡片保留独立评级");
        var substrings = new AugmentCardMatcher(rankings with { Augments = rankings.Augments.Concat(new[] {
            new MayhemAugmentRanking(4, 1077, "灵魂虹吸", 2, 1), new MayhemAugmentRanking(5, 2073, "虹吸", 3, 1) }).ToArray() });
        var substringFrame = frame with { Words = new[] { new OcrWord("灵魂", 200, 270, 42, 22, 0), new OcrWord("虹吸", 244, 270, 42, 22, 0) }.Concat(frame.Words.Skip(4)).ToArray() };
        SelfTests.Equal(substrings.FindSelection(substringFrame).Count, 3, "长名称包含已收录短名称时仍识别三卡");
        SelfTests.Equal(substrings.FindSelection(substringFrame)[0].Id, 1077, "优先完整灵魂虹吸而不是其中的虹吸");
        SelfTests.Equal(cards[0].MarkerCenter.Y > 415 && cards[0].MarkerCenter.Y < 520, true, "标记按标题高度定位到截图红框空白区");
        SelfTests.Equal(matcher.FindSelection(frame with { Words = frame.Words.Take(4).ToArray() }).Count, 0, "单个标题不能误判完整选择界面");
        SelfTests.Equal(matcher.FindSelection(frame with { Words = [] }).Count, 0, "面板关闭或无结果撤下全部标签");
        var changedWords = frame.Words.ToArray();
        changedWords[4] = changedWords[4] with { Text = "无法识别的卡片" };
        SelfTests.Equal(matcher.FindSelection(frame with { Words = changedWords }).Count, 0, "刷新期间缺少任一标题隐藏整组，不能复用旧评级");
        changedWords[4] = frame.Words[4] with { Y = 400 };
        SelfTests.Equal(matcher.FindSelection(frame with { Words = changedWords }).Count, 0, "HUD不同高度的文字不能拼成选项");
        var missingRank = new AugmentCardMatcher(rankings with { Augments = rankings.Augments.Take(2).ToArray() });
        SelfTests.Equal(missingRank.FindTitles(frame).First(x => x.Id == 1133).TierText, "未知", "本地已知强化但站点缺排名时不猜测梯队");

        var overlay = new Views.AugmentOverlayWindow();
        overlay.ShowCards(new GameFrameBounds(IntPtr.Zero, 0, 0, 1280, 720), frame, cards);
        await overlay.Dispatcher.InvokeAsync(overlay.UpdateLayout, DispatcherPriority.ApplicationIdle);
        var handle = new WindowInteropHelper(overlay).Handle;
        var style = GameOverlayNative.GetWindowLongPtr(handle, GameOverlayNative.ExtendedStyle).ToInt64();
        SelfTests.Equal((style & GameOverlayNative.TransparentNoActivate) == GameOverlayNative.TransparentNoActivate, true, "原生鼠标穿透/不激活/工具窗样式完整");
        SelfTests.Equal(overlay.ShowActivated, false, "覆盖层不抢游戏焦点");
        SelfTests.Equal(overlay.IsHitTestVisible, false, "覆盖层没有可交互遮挡");
        SelfTests.Equal(((AugmentOverlayViewModel)overlay.DataContext).Labels.Count, 3, "实际覆盖窗口绑定三张标签");
        var bitmap = new RenderTargetBitmap(1280, 720, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(overlay);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory("reports");
        using (var file = File.Create("reports/augment-overlay-labels.png")) encoder.Save(file);
        overlay.Close();

        // 生成仅含测试标题的三卡图，供独立OCR探测验证真实系统引擎，不依赖游戏画面或玩家数据。
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(System.Windows.Media.Brushes.Black, null, new Rect(0, 0, 1280, 720));
            var names = new[] { "玻璃大炮", "珠光护手", "魔法飞弹" };
            for (var i = 0; i < names.Length; i++)
            {
                drawing.DrawRoundedRectangle(System.Windows.Media.Brushes.DarkSlateGray, null, new Rect(120 + i * 400, 60, 280, 580), 12, 12);
                drawing.DrawText(new FormattedText(names[i], System.Globalization.CultureInfo.GetCultureInfo("zh-CN"), FlowDirection.LeftToRight,
                    new Typeface("Microsoft YaHei UI"), 24, System.Windows.Media.Brushes.White, 1), new Point(200 + i * 400, 270));
            }
        }
        var optical = new RenderTargetBitmap(1280, 720, 96, 96, PixelFormats.Pbgra32);
        optical.Render(visual);
        var opticalEncoder = new PngBitmapEncoder();
        opticalEncoder.Frames.Add(BitmapFrame.Create(optical));
        using (var file = File.Create("reports/augment-ocr-three-cards.png")) opticalEncoder.Save(file);
        var host = new MainWindow(model, demo: true) { Width = 1000 };
        host.Show();
        await host.Dispatcher.InvokeAsync(host.UpdateLayout, DispatcherPriority.ApplicationIdle);
        var checkBox = (System.Windows.Controls.CheckBox)host.FindName("AugmentOverlayCheckBox");
        SelfTests.Equal(checkBox.IsChecked, false, "强化开关绑定ViewModel");
        checkBox.IsChecked = true;
        SelfTests.Equal(model.AugmentOverlayEnabled, true, "强化开关支持界面关闭再开启");
        SelfTests.Equal(checkBox.TranslatePoint(new Point(checkBox.ActualWidth, checkBox.ActualHeight), host).X <= host.ActualWidth, true, "最小窗口中开关完整可见");
        host.Hide();

        using var lifetime = new CancellationTokenSource();
        model.AugmentOverlayEnabled = false;
        var session = new AugmentOverlaySession(model);
        var monitoring = session.RunAsync(lifetime.Token);
        var blockedField = typeof(AugmentOverlaySession).GetField("_blocked", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        blockedField.SetValue(session, true);
        model.AugmentOverlayEnabled = true;
        SelfTests.Equal((bool)blockedField.GetValue(session)!, false, "快速关闭再开启立即解除暂停，不依赖轮询恰好观察关闭态");
        await lifetime.CancelAsync();
        await monitoring.WaitAsync(TimeSpan.FromSeconds(5));
    }
}

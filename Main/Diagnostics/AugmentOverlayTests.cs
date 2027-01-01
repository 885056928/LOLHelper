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
        var hoverMatcher = new AugmentCardMatcher(rankings with { Augments = rankings.Augments.Append(new MayhemAugmentRanking(4, 1077, "灵魂虹吸", 3, 1)).ToArray() });
        var hoverFrame = frame with { Words = frame.Words.Append(new OcrWord("灵魂虹吸", 500, 360, 100, 22, 1)).ToArray() };
        SelfTests.Equal(hoverMatcher.FindSelection(hoverFrame).Count, 3, "悬停提示增加第四个标题不能让三卡评级消失");
        var separated = hoverFrame with
        {
            Words = [.. hoverFrame.Words.Where(w => w.Text != "珠光护手"), new("珠光", 600, 274, 48, 23, 2),
                new("扌", 648, 274, 9, 23, 2), new("户", 655, 274, 16, 23, 2), new("手", 672, 275, 24, 22, 2)]
        };
        SelfTests.Equal(hoverMatcher.FindSelection(separated)[1].Id, 1048, "中文 OCR 拆分左右偏旁仍能识别真实强化");
        var repeatedTitle = frame with { Words = frame.Words.Append(new OcrWord("玻璃大炮", 430, 400, 160, 36, 1)).ToArray() };
        SelfTests.Equal(matcher.FindSelection(repeatedTitle).Count, 3, "同名悬停标题不能替换卡片上的实际标题");
        SelfTests.Equal(matcher.FindSelection(repeatedTitle)[0].NameBounds.Top, 270d, "仍使用三卡所在行的位置");
        var tracker = new AugmentSelectionTracker(hoverMatcher);
        var refreshing = frame with { Words = frame.Words.Where(x => x.X < 500 || x.X > 900).ToArray() };
        SelfTests.Equal(tracker.Update(refreshing).Count, 0, "首次只看到两张卡片不能猜测第三张位置");
        tracker.Update(frame);
        var nearbyTooltip = frame with { Words = frame.Words.Append(new OcrWord("灵魂虹吸", 620, 270, 100, 30, 1)).ToArray() };
        SelfTests.Equal(hoverMatcher.FindSelection(nearbyTooltip)[1].Id, 1048, "同排较大字号提示不能抢占中间真实标题");
        SelfTests.Equal(tracker.Update(nearbyTooltip)[1].TierText, "T1", "原卡槽仍识别到真实标题时不被提示换成T3");
        var ambiguousTooltip = frame with { Words = frame.Words.Append(new OcrWord("灵魂虹吸", 600, 270, 90, 22, 1)).ToArray() };
        SelfTests.Equal(hoverMatcher.FindSelection(ambiguousTooltip).Count, 0, "首次出现完全重叠的不同名称不能猜测三卡");
        SelfTests.Equal(tracker.Update(ambiguousTooltip)[1].TierText, "…", "原卡槽名称无法区分时只将该槽标为识别中");
        SelfTests.Equal(tracker.Update(ambiguousTooltip)[0].TierText, "T0", "有歧义时其他确定卡片不闪退");
        var pending = tracker.Update(refreshing);
        SelfTests.Equal(pending.Count, 3, "已确认卡槽刷新时不隐藏整组标签");
        SelfTests.Equal(pending[0].TierText, "T0", "刷新中未变化的左侧评级保留");
        SelfTests.Equal(pending[1].TierText, "…", "缺失的卡片显示识别中，不保留旧T1");
        SelfTests.Equal(pending[2].TierText, "T2", "刷新中未变化的右侧评级保留");
        var rerolled = frame with { Words = frame.Words.Select(x => x.X == 600 ? x with { Text = "灵魂虹吸" } : x).ToArray() };
        SelfTests.Equal(tracker.Update(rerolled)[1].TierText, "T3", "新卡片识别成功立即替换为新评级");
        var jitter = rerolled with { Words = rerolled.Words.Select(x => x with { X = x.X + 1, Y = x.Y + 1, Height = x.Height + 1 }).ToArray() };
        SelfTests.Equal(tracker.Update(jitter)[1].MarkerCenter, cards[1].MarkerCenter, "OCR微小字号及坐标抖动不移动标记");
        var duplicatedSlot = frame with { Words = frame.Words.Select(x => x.X == 600 ? x with { Text = "玻璃大炮" } : x).ToArray() };
        SelfTests.Equal(tracker.Update(duplicatedSlot).Count, 0, "同一强化在两个卡槽出现时不能把提示文字作为第二张真实卡片");
        tracker.Update(frame);
        SelfTests.Equal(tracker.Update(frame with { Words = [] }).Count, 0, "卡片面板关闭立即清除跟踪状态");
        SelfTests.Equal(tracker.Update(refreshing).Count, 0, "关闭后的残余两条文字不能重开旧标签");
        tracker.Update(frame);
        SelfTests.Equal(tracker.Update(refreshing with { Width = 1920 }).Count, 0, "分辨率变化时不能复用旧卡槽");
        var labels = new AugmentOverlayViewModel();
        labels.SetLabels([new(100, 200, "T0"), new(400, 200, "T1"), new(700, 200, "T2")]);
        var originalLabels = labels.Labels.ToArray();
        var collectionChanges = 0;
        var propertyChanges = 0;
        labels.Labels.CollectionChanged += (_, _) => collectionChanges++;
        foreach (var label in labels.Labels) label.PropertyChanged += (_, _) => propertyChanges++;
        labels.SetLabels([new(101, 201, "T0"), new(401, 201, "T1"), new(701, 201, "T2")]);
        SelfTests.Equal(propertyChanges, 0, "相同结果及轻微坐标误差不触发标签刷新");
        labels.SetLabels([new(100, 200, "T0"), new(400, 200, "…"), new(700, 200, "T2")]);
        SelfTests.Equal(propertyChanges, 1, "单卡刷新只改变该卡文字");
        SelfTests.Equal(collectionChanges, 0, "持续识别不重建标签集合");
        SelfTests.Equal(labels.Labels.Select((label, index) => ReferenceEquals(label, originalLabels[index])).All(x => x), true, "三个标签对象持续复用");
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
        var items = (System.Windows.Controls.ItemsControl)overlay.Content;
        var containers = Enumerable.Range(0, 3).Select(items.ItemContainerGenerator.ContainerFromIndex).ToArray();
        SelfTests.Equal(containers.All(x => x is not null), true, "标签容器已实际生成");
        overlay.ShowCards(new GameFrameBounds(IntPtr.Zero, 0, 0, 1280, 720), frame, pending);
        await overlay.Dispatcher.InvokeAsync(overlay.UpdateLayout, DispatcherPriority.ApplicationIdle);
        SelfTests.Equal(Enumerable.Range(0, 3).All(i => ReferenceEquals(containers[i], items.ItemContainerGenerator.ContainerFromIndex(i))), true, "单卡刷新保留实际WPF标签容器");
        overlay.ShowCards(new GameFrameBounds(IntPtr.Zero, 0, 0, 1280, 720), frame, cards);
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
        var hoverVisual = new DrawingVisual();
        using (var drawing = hoverVisual.RenderOpen())
        {
            drawing.DrawDrawing(visual.Drawing);
            drawing.DrawRoundedRectangle(System.Windows.Media.Brushes.Black, null, new Rect(460, 350, 260, 90), 8, 8);
            drawing.DrawText(new FormattedText("灵魂虹吸", System.Globalization.CultureInfo.GetCultureInfo("zh-CN"), FlowDirection.LeftToRight,
                new Typeface("Microsoft YaHei UI"), 26, System.Windows.Media.Brushes.White, 1), new Point(500, 365));
        }
        var hoverBitmap = new RenderTargetBitmap(1280, 720, 96, 96, PixelFormats.Pbgra32);
        hoverBitmap.Render(hoverVisual);
        var hoverEncoder = new PngBitmapEncoder();
        hoverEncoder.Frames.Add(BitmapFrame.Create(hoverBitmap));
        using (var file = File.Create("reports/augment-ocr-hover-tooltip.png")) hoverEncoder.Save(file);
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
        var foregroundSession = new AugmentOverlaySession(model);
        var windowField = typeof(AugmentOverlaySession).GetField("_window", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var observedField = typeof(AugmentOverlaySession).GetField("_observedBounds", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var foregroundWindow = (Views.AugmentOverlayWindow)windowField.GetValue(foregroundSession)!;
        var foregroundBounds = new GameFrameBounds(IntPtr.Zero, 0, 0, 1280, 720);
        foregroundWindow.ShowCards(foregroundBounds, frame, cards);
        observedField.SetValue(foregroundSession, foregroundBounds);
        foregroundSession.CheckForeground(foregroundBounds);
        SelfTests.Equal(foregroundWindow.IsVisible, true, "延迟到达的同游戏前台事件不隐藏有效标签");
        foregroundSession.CheckForeground(null);
        SelfTests.Equal(foregroundWindow.IsVisible, false, "实际切出游戏仍立即隐藏");
        foregroundWindow.Close();
    }
}

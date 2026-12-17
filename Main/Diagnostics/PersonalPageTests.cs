using System.Reflection;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Media;
using LCU_API;
using Main.ViewModels;

namespace Main.Diagnostics;

internal static class PersonalPageTests
{
    public static async Task RunAsync()
    {
        var model = new MainViewModel();
        using var profileJson = JsonDocument.Parse("""{"summonerId":8,"puuid":"self","xpSinceLastLevel":1333,"xpUntilNextLevel":2784,"percentCompleteForNextLevel":47}""");
        var profile = LcuJson.ParseProfile(profileJson.RootElement);
        model.ApplyProfile(profile);
        SelfTests.Equal(profile.XpSinceLastLevel, 1333L, "读取本级已获得经验");
        SelfTests.Equal(profile.XpUntilNextLevel, 2784L, "升级经验阈值保持客户端字段语义");
        SelfTests.Equal(profile.PercentCompleteForNextLevel, 47, "保留客户端经验百分比");
        SelfTests.Equal(Math.Abs(model.ProfileExperiencePercent - 1333 * 100.0 / 2784) < 0.001, true, "经验进度以本级经验除以升级阈值");
        SelfTests.Equal(model.HasProfileExperience, true, "正常经验可用");

        model.ApplyProfile(profile with { XpSinceLastLevel = 0 });
        SelfTests.Equal(model.ProfileExperiencePercent, 0d, "真实零经验显示零进度");
        model.ApplyProfile(profile with { XpSinceLastLevel = 2784 });
        SelfTests.Equal(model.ProfileExperiencePercent, 100d, "升级边界进度为百分之百");

        foreach (var json in new[] { "{}", "{\"xpSinceLastLevel\":-1,\"xpUntilNextLevel\":0}", "{\"xpSinceLastLevel\":\"bad\",\"percentCompleteForNextLevel\":101}" })
        {
            using var missingJson = JsonDocument.Parse(json);
            model.ApplyProfile(LcuJson.ParseProfile(missingJson.RootElement));
            SelfTests.Equal(model.HasProfileExperience, false, "缺失、非法及零阈值不冒充真实经验");
            SelfTests.Equal(model.ProfileExperienceText.Contains("未提供"), true, "没有经验时明确说明");
        }
        model.ApplyProfile(profile with { XpSinceLastLevel = null, XpUntilNextLevel = null });
        SelfTests.Equal(model.ProfileExperiencePercent, 47d, "仅提供百分比时仍显示进度");
        SelfTests.Equal(model.ProfileExperienceText, "经验进度 47%", "缺失计数不伪造当前及总经验");

        model.LoadDemo();
        var window = new MainWindow(model, demo: true);
        var bar = (ProgressBar)window.FindName("ProfileExperienceBar");
        var list = (ListBox)window.FindName("PersonalMatchList");
        var view = (Views.MatchDetailsView)window.FindName("PersonalMatchDetails");
        // 未显示的测试窗口也要完成继承上下文及绑定调度，不能在同优先级回调之前读取初值。
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        SelfTests.Equal(BindingOperations.GetBinding(bar, ProgressBar.ValueProperty)?.Mode, BindingMode.OneWay, "经验条只读绑定避免回写异常");
        SelfTests.Equal(bar.Value, 64d, "实际主页显示演示经验");
        SelfTests.Equal(list.Items.Count, 10, "左侧每页展示十条战绩");
        SelfTests.Equal(ScrollViewer.GetVerticalScrollBarVisibility(list), ScrollBarVisibility.Disabled, "战绩列表不使用纵向滚动");
        SelfTests.Equal(ScrollViewer.GetHorizontalScrollBarVisibility(list), ScrollBarVisibility.Disabled, "战绩列表不使用横向滚动");
        SelfTests.Equal(view.FindName("TeamFit") is Grid, true, "全员详情铺满可用区域，完整展示全部玩家");
        SelfTests.Equal(ReferenceEquals(list.SelectedItem, model.SelectedPersonalMatch), true, "列表选择绑定当前战绩");
        SelfTests.Equal(ReferenceEquals(view.DataContext, model.PersonalDetails), true, "右侧绑定所选历史详情");
        SelfTests.Equal(model.PersonalDetails!.Players.Count, 10, "首次进入个人页读取全员");
        var teams = (ItemsControl)view.FindName("TeamList");
        SelfTests.Equal(teams.Items.Count, 2, "实际详情视图绑定双方分组");
        SelfTests.Equal(ReferenceEquals(teams.ItemsSource, model.PersonalDetails.Teams), true, "分组属于当前所选对局");
        list.SelectedIndex = 4;
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.DataBind);
        SelfTests.Equal(model.SelectedPersonalMatch, model.PersonalMatches[4], "实际左侧列表选择更新当前场次");
        SelfTests.Equal(ReferenceEquals(view.DataContext, model.PersonalDetails), true, "实际列表操作更新右侧详情绑定");

        foreach (var page in new[] { 1, 0 })
        {
            model.SelectedPersonalMatch = model.PersonalMatches[4];
            var preservedId = model.SelectedPersonalMatch.GameId;
            var records = model.PersonalMatches.ToArray();
            model.SelectedPage = page;
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.DataBind);
            model.PersonalMatches.Clear();
            foreach (var record in records) model.PersonalMatches.Add(record with { });
            typeof(MainViewModel).GetMethod("NotifyPersonalSummary", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(model, [preservedId]);
            model.SelectedPage = 1;
            await DetailsTask(model).WaitAsync(TimeSpan.FromSeconds(5));
            SelfTests.Equal(model.SelectedPersonalMatch?.GameId, preservedId, "当前或隐藏页刷新后按 GameId 保留原选择");
        }
        var removedId = model.SelectedPersonalMatch!.GameId;
        model.PersonalMatches.Remove(model.SelectedPersonalMatch);
        typeof(MainViewModel).GetMethod("NotifyPersonalSummary", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(model, [removedId]);
        SelfTests.Equal(model.SelectedPersonalMatch, model.PersonalMatches[0], "已移除的场次回退到最新一局");

        // 用真实完成信号阻塞上一任务，验证快速选择时排队任务不会读取过期场次。
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        typeof(MainViewModel).GetField("_personalDetailsTask", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(model, held.Task);
        try
        {
            model.SelectedPersonalMatch = model.PersonalMatches[1];
            var superseded = model.PersonalDetails!;
            model.SelectedPersonalMatch = model.PersonalMatches[2];
            var latest = model.PersonalDetails!;
            SelfTests.Equal(latest.Players.Count, 0, "切换后不会临时显示上一局玩家");
            held.TrySetResult();
            await DetailsTask(model).WaitAsync(TimeSpan.FromSeconds(5));
            SelfTests.Equal(superseded.Players.Count, 0, "排队中过期的场次不读取详情");
            SelfTests.Equal(ReferenceEquals(model.PersonalDetails, latest), true, "旧任务不覆盖最新选择");
            var own = latest.Players.Single(x => x.IsSelf).Record;
            SelfTests.Equal(own.GameId, model.SelectedPersonalMatch.GameId, "右侧数据属于所选 GameId");
            SelfTests.Equal(own.Kda, model.SelectedPersonalMatch.Kda, "左右本人 KDA 一致");
            SelfTests.Equal(own.Win, model.SelectedPersonalMatch.Win, "左右本人胜负一致");

            model.RetryPersonalDetailsCommand.Execute(null);
            await DetailsTask(model).WaitAsync(TimeSpan.FromSeconds(5));
            SelfTests.Equal(ReferenceEquals(model.PersonalDetails, latest), false, "重试重新读取当前场次");
            model.SelectedPersonalMatch = null;
            await DetailsTask(model).WaitAsync(TimeSpan.FromSeconds(5));
            SelfTests.Equal(model.PersonalDetails, null, "清除选择清空右侧全员内容");
            model.SelectedPage = 0;
            model.SelectedPage = 1;
            await DetailsTask(model).WaitAsync(TimeSpan.FromSeconds(5));
            SelfTests.Equal(model.SelectedPersonalMatch, model.PersonalMatches[0], "回到个人页默认选择最新一局");
        }
        finally
        {
            held.TrySetResult();
            await model.StopPersonalDetailsAsync();
        }
        var stoppedDetails = model.PersonalDetails;
        model.SelectedPersonalMatch = model.PersonalMatches[3];
        SelfTests.Equal(ReferenceEquals(model.PersonalDetails, stoppedDetails), true, "停止后不再启动新的读取");
        await CheckPaginationAsync();
        await CheckFullLayoutAsync();
        await CheckOverviewAsync();
    }

    private static async Task CheckOverviewAsync()
    {
        var model = new MainViewModel();
        var window = new MainWindow(model, demo: true) { Opacity = 0, Width = 1000, Height = 680 };
        window.Show();
        await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
        // 用与 WPF 普通悬停提示相同的字符串内容打开弹层，检查最终文字和底色。
        foreach (var name in new[] { "AutoAcceptCheckBox", "AutoStartCheckBox", "AutoHonorCheckBox", "AugmentOverlayCheckBox" })
        {
            var toggle = (CheckBox)window.FindName(name);
            var tip = new ToolTip { PlacementTarget = toggle, Content = toggle.ToolTip };
            try
            {
                tip.IsOpen = true;
                await window.Dispatcher.InvokeAsync(tip.UpdateLayout, DispatcherPriority.ApplicationIdle);
                var label = Descendants(tip).OfType<TextBlock>().Single();
                SelfTests.Equal(label.Text, (string)toggle.ToolTip, $"{name} 提示保留原文");
                SelfTests.Equal(((SolidColorBrush)tip.Background).Color, ((SolidColorBrush)window.FindResource("SurfaceBrush")).Color, $"{name} 提示使用深色背景");
                SelfTests.Equal(((SolidColorBrush)label.Foreground).Color, ((SolidColorBrush)window.FindResource("TextBrush")).Color, $"{name} 提示使用浅色文字");
                SelfTests.Equal(label.TextWrapping, TextWrapping.Wrap, $"{name} 长提示自动换行");
            }
            finally
            {
                tip.IsOpen = false;
            }
        }
        var shortcut = (Button)window.FindName("ItemShortcut");
        SelfTests.Equal(shortcut.IsVisible, true, "无战绩时显示离线资料入口");
        model.IconLibrary.SearchTerm = "安妮";
        shortcut.Command.Execute(shortcut.CommandParameter);
        await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
        var library = (Views.IconLibraryView)window.FindName("Library");
        var categories = (ListBox)library.FindName("Categories");
        SelfTests.Equal(model.SelectedPage, 3, "离线装备入口打开图标页");
        SelfTests.Equal(categories.SelectedValue, "items", "快捷入口同步选中资料分类");
        SelfTests.Equal(model.IconLibrary.SearchTerm, "", "清除上一分类的搜索限制");
        categories.SelectedValue = "champions";
        await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
        SelfTests.Equal(model.IconLibrary.Category, "champions", "分类按钮双向切换");
        var description = (ScrollViewer)library.FindName("Description");
        description.ScrollToEnd();
        await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
        SelfTests.Equal(description.VerticalOffset > 0, true, "长说明允许滚动");
        ((ListBox)library.FindName("IconList")).SelectedIndex = 1;
        await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
        SelfTests.Equal(description.VerticalOffset, 0d, "切换条目后回到说明开头");

        model.LoadDemo("Lobby");
        model.NavigateCommand.Execute("0");
        await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
        SelfTests.Equal(shortcut.IsVisible, false, "有战绩时切换为近期表现");
        var strip = (ItemsControl)window.FindName("RecentStrip");
        var latest = (ItemsControl)window.FindName("LatestList");
        var buttons = Descendants(strip).OfType<Button>().ToArray();
        var rows = Descendants(latest).OfType<Button>().ToArray();
        SelfTests.Equal(buttons.Length, 15, "每局对应一个可点击胜负格");
        SelfTests.Equal(rows.Length, 5, "概览最近五局");
        SelfTests.Equal(model.PersonalKda, model.Allies[0].KdaText, "主页和分析使用同一KDA口径");
        foreach (var control in buttons.Concat(rows).Concat<FrameworkElement>(Descendants(window).OfType<CheckBox>().Where(x => x.IsVisible)))
        {
            var bounds = control.TransformToAncestor(window).TransformBounds(new Rect(control.RenderSize));
            SelfTests.Equal(bounds.Right <= window.ActualWidth && bounds.Bottom <= window.ActualHeight - 32, true, "最小窗口下快捷开关和近期对局完整可见");
        }
        // 直接执行实际控件绑定，验证第二页与第一页来回跳转后的列表和全员详情同步。
        foreach (var (button, index) in new[] { (buttons[14], 14), (rows[2], 2) })
        {
            button.Command.Execute(button.CommandParameter);
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            await DetailsTask(model).WaitAsync(TimeSpan.FromSeconds(5));
            SelfTests.Equal(model.SelectedPage, 1, "概览进入个人战绩");
            SelfTests.Equal(model.PersonalPageNumber, index / 10 + 1, "定位实际页码");
            SelfTests.Equal(((ListBox)window.FindName("PersonalMatchList")).SelectedItem, model.PersonalMatches[index], "目标场次实际高亮");
            SelfTests.Equal(model.PersonalDetails!.Players.Single(x => x.IsSelf).Record.GameId, model.PersonalMatches[index].GameId, "目标详情与点击场次相同");
            model.SelectedPage = 0;
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
        }
        model.SelectedPersonalMatch = null;
        await model.StopPersonalDetailsAsync();
        buttons[14].Command.Execute(buttons[14].CommandParameter);
        SelfTests.Equal(model.PersonalPageNumber, 2, "停止读取后仍能定位本地已有记录");
        SelfTests.Equal(model.PersonalDetails, null, "停止读取后快捷入口不重新请求详情");
        window.Hide();
    }

    private static async Task CheckFullLayoutAsync()
    {
        var model = new MainViewModel();
        model.LoadDemo();
        var window = new MainWindow(model, demo: true) { Opacity = 0 };
        window.Show();
        foreach (var (width, height) in new[] { (1250, 850), (1000, 850), (1000, 680) })
        {
            window.Width = width;
            window.Height = height;
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            SelfTests.Equal(Math.Abs(window.ActualHeight - height) < 1, true, "窗口允许使用指定较矮高度，不能被最小高度强制扩大");
            var list = (ListBox)window.FindName("PersonalMatchList");
            var fit = (FrameworkElement)window.FindName("PersonalListFit");
            SelfTests.Equal(Math.Abs(list.ActualHeight - fit.ActualHeight) < 1, true, "战绩列表铺满左侧可用高度");
            for (var i = 0; i < list.Items.Count; i++)
            {
                var item = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(i);
                var bounds = item.TransformToAncestor(fit).TransformBounds(new Rect(item.RenderSize));
                SelfTests.Equal(bounds.Bottom <= fit.ActualHeight + 1, true, $"{width}宽度下第{i + 1}条战绩完全可见");
                foreach (var text in Descendants(item).OfType<TextBlock>())
                {
                    var textBounds = text.TransformToAncestor(item).TransformBounds(new Rect(text.RenderSize));
                    SelfTests.Equal(textBounds.Bottom <= item.ActualHeight + 1, true, "紧凑战绩卡片文字不在底部裁切");
                }
            }
            var details = (Views.MatchDetailsView)window.FindName("PersonalMatchDetails");
            var teams = (ItemsControl)details.FindName("TeamList");
            var teamFit = (FrameworkElement)details.FindName("TeamFit");
            SelfTests.Equal(Math.Abs(teams.ActualWidth - teamFit.ActualWidth) < 1 && Math.Abs(teams.ActualHeight - teamFit.ActualHeight) < 1, true, "全员表格铺满右侧可用宽高");
            var teamBounds = teams.TransformToAncestor(teamFit).TransformBounds(new Rect(teams.RenderSize));
            SelfTests.Equal(teamBounds.Bottom <= teamFit.ActualHeight + 1 && teamBounds.Right <= teamFit.ActualWidth + 1, true, "全员战绩完整适配可用宽高");
            var grids = Descendants(details).OfType<Grid>().ToArray();
            foreach (var row in grids.Where(x => x.Name == "PlayerColumnGrid"))
            {
                var player = (MatchPlayer)row.DataContext;
                var header = grids.First(x => x.Name == "TeamHeaderGrid" && x.DataContext is MatchTeamViewModel team && team.Players.Contains(player));
                foreach (var column in new[] { 2, 3, 4 })
                {
                    var rowX = row.TransformToAncestor(details).Transform(new Point(row.ColumnDefinitions.Take(column).Sum(x => x.ActualWidth), 0)).X;
                    var headerX = header.TransformToAncestor(details).Transform(new Point(header.ColumnDefinitions.Take(column).Sum(x => x.ActualWidth), 0)).X;
                    SelfTests.Equal(Math.Abs(rowX - headerX) < 1, true, "统计列在较矮窗口仍与表头对齐");
                }
            }
        }
        window.Hide();
        await model.StopPersonalDetailsAsync();
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static async Task CheckPaginationAsync()
    {
        var model = new MainViewModel();
        model.LoadDemo();
        var original = model.PersonalMatches.ToArray();
        for (var i = 15; i < 23; i++) model.PersonalMatches.Add(original[0] with { GameId = 2000 + i, StartedAt = original[0].StartedAt.AddHours(-i * 3) });
        void Refresh(long? gameId = null) => typeof(MainViewModel).GetMethod("NotifyPersonalSummary", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(model, [gameId]);
        Refresh();
        var window = new MainWindow(model, demo: true);
        var list = (ListBox)window.FindName("PersonalMatchList");
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        SelfTests.Equal(model.PersonalPageCount, 3, "23条战绩分成三页");
        SelfTests.Equal(model.PersonalPageMatches.Count, 10, "第一页十条");
        SelfTests.Equal(model.CanPreviousPersonalPage, false, "第一页不可向前");
        model.PreviousPersonalPageCommand.Execute(null);
        SelfTests.Equal(model.PersonalPageNumber, 1, "第一页命令不越界");
        model.NextPersonalPageCommand.Execute(null);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await DetailsTask(model).WaitAsync(TimeSpan.FromSeconds(5));
        SelfTests.Equal(list.Items.Count, 10, "实际列表绑定第二页十条");
        SelfTests.Equal(model.SelectedPersonalMatch, model.PersonalMatches[10], "翻页自动选择该页第一局");
        SelfTests.Equal(model.PersonalDetails!.Players.Single(x => x.IsSelf).Record.GameId, model.SelectedPersonalMatch!.GameId, "翻页后右侧详情属于新页场次");
        model.NextPersonalPageCommand.Execute(null);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        SelfTests.Equal(list.Items.Count, 3, "末页显示实际三条");
        SelfTests.Equal(model.CanNextPersonalPage, false, "末页不可向后");
        model.NextPersonalPageCommand.Execute(null);
        SelfTests.Equal(model.PersonalPageNumber, 3, "末页命令不越界");
        var selectedId = model.SelectedPersonalMatch!.GameId;
        var selectedRecord = model.SelectedPersonalMatch;
        // 最新记录插入会改变页码，刷新必须按 GameId 找到所属页，不能仍显示旧页详情。
        for (var i = 0; i < 10; i++) model.PersonalMatches.Insert(0, original[0] with { GameId = 3000 + i });
        Refresh(selectedId);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        SelfTests.Equal(model.PersonalPageNumber, 4, "刷新按保留场次定位到新页");
        SelfTests.Equal(model.SelectedPersonalMatch?.GameId, selectedId, "刷新保留跨页选择");
        SelfTests.Equal(list.Items.Contains(selectedRecord), true, "选中的场次在实际当前页可见");
        SelfTests.Equal(list.SelectedItem, selectedRecord, "同一对象刷新后实际列表仍高亮保留场次");
        SelfTests.Equal(model.PersonalSummary, PlayerRowViewModel.Summarize(model.PersonalMatches.Take(15).ToArray()), "概览摘要仍统计最近十五局");
        SelfTests.Equal(model.RecentPersonalMatches.Count, 15, "概览胜负带仍为十五格");
        model.PersonalMatches.Clear();
        foreach (var match in original.Take(2)) model.PersonalMatches.Add(match);
        Refresh(selectedId);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        SelfTests.Equal(model.PersonalPageNumber, 1, "刷新缩小时回到有效第一页");
        SelfTests.Equal(list.Items.Count, 2, "不足一页显示实际数量");
        model.PersonalMatches.Clear();
        Refresh();
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        SelfTests.Equal(list.Items.Count, 0, "空数据清除分页列表");
        SelfTests.Equal(model.SelectedPersonalMatch, null, "空数据清除选择");
        SelfTests.Equal(model.CanNextPersonalPage, false, "空数据没有下一页");
        await model.StopPersonalDetailsAsync();
    }

    private static Task DetailsTask(MainViewModel model)
        => (Task)typeof(MainViewModel).GetField("_personalDetailsTask", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(model)!;
}

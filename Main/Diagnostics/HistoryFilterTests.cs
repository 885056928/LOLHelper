using System.Reflection;
using System.Windows.Controls;
using System.Windows.Threading;
using Main.ViewModels;

namespace Main.Diagnostics;

internal static class HistoryFilterTests
{
    public static async Task RunAsync()
    {
        var model = new MainViewModel();
        model.LoadDemo();
        var original = model.PersonalMatches.ToArray();
        var summary = model.PersonalSummary;
        var window = new MainWindow(model, demo: true) { Width = 1000, Height = 680, Opacity = 0 };
        window.Show();
        try
        {
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            var mode = (ComboBox)window.FindName("HistoryModeBox");
            var result = (ComboBox)window.FindName("HistoryResultBox");
            var period = (ComboBox)window.FindName("HistoryPeriodBox");
            var search = (TextBox)window.FindName("HistorySearchBox");
            var list = (ListBox)window.FindName("PersonalMatchList");
            var stats = (Button)window.FindName("PersonalStatsButton");
            var footer = (StackPanel)stats.Parent;
            SelfTests.Equal(footer.IsVisible && footer.ActualWidth <= list.ActualWidth, true, "最小窗口下战绩翻页与统计入口完整显示");
            mode.IsDropDownOpen = true;
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            SelfTests.Equal(mode.ItemContainerGenerator.ContainerFromIndex(1) is ComboBoxItem { IsVisible: true }, true, "筛选菜单实际可见");
            mode.SelectedItem = original[0].Mode;
            mode.IsDropDownOpen = false;
            result.SelectedItem = "负";
            period.SelectedValue = 7;
            search.Text = "103 3089";
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            SelfTests.Equal(model.HistoryDays == 7 && model.HistoryResult == "负" && model.HistoryMode == original[0].Mode, true, "下拉框绑定模式、胜负及时间");
            SelfTests.Equal(list.Items.Count, 1, "英雄与装备须同时命中并满足下拉条件");
            SelfTests.Equal(list.SelectedItem, original[0], "筛选后选中首条战绩");
            SelfTests.Equal(model.PersonalSummary, summary, "筛选不影响概览");
            SelfTests.Equal(model.CreatePersonalStats().Metrics[0].Value, original.Length.ToString(), "分析统计独立于战绩页筛选");
            search.Text = "没有这个英雄";
            SelfTests.Equal(model.NoHistoryResults && model.SelectedPersonalMatch is null && model.PersonalDetails is null, true, "无结果清除选择和右侧详情");
            model.OpenRecentMatchCommand.Execute(original[12]);
            SelfTests.Equal(!model.HasHistoryFilters && model.PersonalPageNumber == 2 && ReferenceEquals(list.SelectedItem, original[12]), true, "概览可定位到被筛选隐藏的场次");

            var offset = TimeSpan.FromHours(8);
            var midnight = new DateTimeOffset(DateTimeOffset.UtcNow.ToOffset(offset).Date, offset);
            var refresh = typeof(MainViewModel).GetMethod("NotifyPersonalSummary", BindingFlags.NonPublic | BindingFlags.Instance)!;
            model.PersonalMatches.Clear();
            for (var i = 0; i < 13; i++)
            {
                model.PersonalMatches.Add(original[0] with
                {
                    GameId = 5000 + i, StartedAt = midnight.AddMinutes(-i), Win = null, AugmentIds = [98765]
                });
            }
            refresh.Invoke(model, [null]);
            model.HistoryResult = "未知";
            model.HistoryDays = 1;
            SelfTests.Equal(model.PersonalPageMatches.Count, 1, "北京时间午夜属于今天，前一分钟属于昨天");
            model.HistoryDays = 0;
            model.HistorySearch = original[0].ChampionName + " 98765";
            model.HistoryMode = original[0].Mode;
            model.NextPersonalPageCommand.Execute(null);
            SelfTests.Equal(model.PersonalPageMatches.Count, 3, "组合条件下正确计算末页");
            var selected = model.SelectedPersonalMatch!.GameId;
            refresh.Invoke(model, [selected]);
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            SelfTests.Equal(model.PersonalPageNumber == 2 && model.SelectedPersonalMatch?.GameId == selected &&
                mode.SelectedItem?.ToString() == model.HistoryMode, true, "刷新保持筛选、页码和选择");
            model.ResetHistoryFiltersCommand.Execute(null);
            SelfTests.Equal(!model.HasHistoryFilters && model.PersonalPageNumber == 1 && search.Text.Length == 0, true, "重置同步清空界面并回到第一页");
        }
        finally
        {
            window.Hide();
            await model.StopPersonalDetailsAsync();
        }
    }
}

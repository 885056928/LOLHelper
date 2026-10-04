using System.Reflection;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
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
        SelfTests.Equal(list.Items.Count, 15, "左侧展示全部十五局");
        SelfTests.Equal(ReferenceEquals(list.SelectedItem, model.SelectedPersonalMatch), true, "列表选择绑定当前战绩");
        SelfTests.Equal(ReferenceEquals(view.DataContext, model.PersonalDetails), true, "右侧绑定所选历史详情");
        SelfTests.Equal(model.PersonalDetails!.Players.Count, 10, "首次进入个人页读取全员");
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
    }

    private static Task DetailsTask(MainViewModel model)
        => (Task)typeof(MainViewModel).GetField("_personalDetailsTask", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(model)!;
}

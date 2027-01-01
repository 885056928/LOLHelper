using LCU_API;

namespace Main.ViewModels;

public sealed partial class MainViewModel
{
    #region 属性
    private const int MinimumSharedGames = 3;
    private const int DetailBudget = 15;
    private const int DetailFailureLimit = 2;
    #endregion

    #region 方法
    internal async Task LoadRelationsAsync(IReadOnlyList<(PlayerRowViewModel Row, string Puuid)> resolved, CancellationToken token)
    {
        var owner = _profile!;
        var database = _historyDatabase!;
        var players = PublicPlayers(resolved, owner.Puuid);
        foreach (var (row, id) in players)
        {
            row.Notebook = new PlayerNotebookViewModel(database, owner.Puuid, id, row.Name);
        }

        // 先展示本地结果，补查同场详情排在原有战绩与段位任务之后。
        var ids = players.Select(x => x.Puuid).ToArray();
        var local = await database.ReadRelationsAsync(owner.Puuid, ids, token);
        token.ThrowIfCancellationRequested();
        if (local is not null)
        {
            ApplyRelations(players, local);
        }
        else
        {
            Notice = "暂时无法读取本地备注和历史遭遇。";
        }
    }

    private static List<(PlayerRowViewModel Row, string Puuid)> PublicPlayers(
        IReadOnlyList<(PlayerRowViewModel Row, string Puuid)> resolved, string owner)
    {
        return resolved.Where(x => !x.Row.Member.IsAnonymous && !string.IsNullOrWhiteSpace(x.Puuid) && x.Puuid != owner)
            .DistinctBy(x => x.Puuid).ToList();
    }

    internal async Task FillSharedDetailsAsync(LcuClient api, IReadOnlyList<(PlayerRowViewModel Row, string Puuid)> resolved,
        CancellationToken token)
    {
        var owner = _profile!;
        var database = _historyDatabase!;
        var players = PublicPlayers(resolved, owner.Puuid);
        var mine = PersonalMatches.Select(m => m.GameId).ToHashSet();
        var common = players
            .SelectMany(p => p.Row.Matches.DistinctBy(m => m.GameId))
            .GroupBy(m => m.GameId).Where(g => g.Key > 0 && (mine.Contains(g.Key) || g.Count() >= 2))
            .OrderByDescending(g => g.First().StartedAt).Select(g => g.Key);
        // 结算或回到大厅时只补本人最新一局，让日后再次遇见时不依赖曾经手动打开详情。
        if (resolved.Count == 0 && _phase is ("EndOfGame" or "Lobby") && PersonalMatches.FirstOrDefault() is { GameId: > 0 } latest)
        {
            common = [latest.GameId];
        }
        var fetched = false;
        var failed = 0;
        var remaining = DetailBudget;
        foreach (var gameId in common)
        {
            token.ThrowIfCancellationRequested();
            if (failed >= DetailFailureLimit || remaining == 0)
            {
                break;
            }
            if (await database.GetDetailsAsync(owner, gameId, null, token) is { } saved &&
                saved.Players.Count(p => !string.IsNullOrWhiteSpace(p.Puuid)) >= 2)
            {
                continue;
            }
            remaining--;
            try
            {
                // 旧版只保存了显示名的详情也需要按 ID 重新核实。保存仍走完整性保护。
                var data = await database.GetDetailsAsync(owner, gameId,
                    ct => api.GetMatchDetailsAsync(gameId, owner, ct), token, refresh: true);
                if (data?.Players.Count > 0 && data.RefreshNotice is null)
                {
                    if (data.PersonalRecord(owner.Puuid) is { } personal)
                    {
                        CompletePersonalHistory(personal);
                    }
                    fetched = true;
                }
                else
                {
                    failed++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
            {
                failed++;
                System.Diagnostics.Debug.WriteLine("历史同场详情不可用：" + ex.GetType().Name);
            }
        }
        if (fetched && players.Count > 0)
        {
            var updated = await database.ReadRelationsAsync(owner.Puuid, players.Select(x => x.Puuid), token);
            token.ThrowIfCancellationRequested();
            if (updated is not null)
            {
                ApplyRelations(players, updated);
            }
            else
            {
                failed++;
            }
        }
        if (failed > 0)
        {
            Notice = "部分历史遭遇读取失败，仅展示已核实的记录。";
        }
    }

    internal static void ApplyRelations(IReadOnlyList<(PlayerRowViewModel Row, string Puuid)> players, PlayerRelations data)
    {
        foreach (var (row, id) in players)
        {
            if (row.Notebook is { } book)
            {
                book.Apply(data.Notes.GetValueOrDefault(id, PlayerNote.Empty), data.Between(book.Owner, id));
                row.RefreshTags();
            }
            row.PairLabel = "";
            row.PairHint = "";
        }

        // 每一对独立验证，不因 A 与 B、B 与 C 经常同队就推断 A 与 C 也组队。
        var pairNumber = 0;
        for (var i = 0; i < players.Count; i++)
        {
            var (a, first) = players[i];
            for (var j = i + 1; j < players.Count; j++)
            {
                var (b, second) = players[j];
                if (a.Team != b.Team || a.Member.IsAnonymous || b.Member.IsAnonymous || first == second)
                {
                    continue;
                }
                var common = a.Matches.Select(x => x.GameId).Intersect(b.Matches.Select(x => x.GameId)).ToHashSet();
                var count = data.Between(first, second).Count(x => x.SameTeam && common.Contains(x.Mine.GameId));
                if (count < MinimumSharedGames)
                {
                    continue;
                }
                var code = ((char)('A' + pairNumber++)).ToString();
                AddPartner(a, b.Name, code, count);
                AddPartner(b, a.Name, code, count);
            }
        }
    }

    internal void UpdatePlayerNote(PlayerNotebookViewModel draft)
    {
        foreach (var row in Allies.Concat(Enemies))
        {
            if (row.Notebook is { } book && book.Owner == draft.Owner && book.Player == draft.Player)
            {
                book.UpdateNote(draft.Note);
            }
        }
    }

    private static void AddPartner(PlayerRowViewModel row, string other, string code, int count)
    {
        row.PairLabel += row.PairLabel.Length == 0 ? "疑似组队 " + code : "/" + code;
        row.PairHint += (row.PairHint.Length == 0 ? "" : "\n") +
            $"{code} · 与 {other} 最近15局中同队 {count} 次，仅提示可能组队。";
    }
    #endregion
}

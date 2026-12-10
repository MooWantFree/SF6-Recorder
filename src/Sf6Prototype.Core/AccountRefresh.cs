namespace Sf6Prototype;

public sealed record AccountRefreshResult(BattlePager Pager,SyncResult Sync);

public static class AccountRefresh
{
    // Use the same per-account timestamp as the history header, independent of reminder and timer settings.
    public static bool IsDueOnStartup(BattleStore store, string accountId, DateTimeOffset startedAt) =>
        DateRanges.IsRefreshOverdue(store.LastSuccessfulLoad(accountId), startedAt, seconds: 24 * 60 * 60);

    public static async Task<AccountRefreshResult> RunAsync(BattleStore store,IBattleSource source,string accountId,CancellationToken token)
    {
        var pager=new BattlePager(store,accountId);
        var result=await pager.LoadAccountAsync(source,token,()=>Task.CompletedTask);
        return new(pager,result);
    }
}

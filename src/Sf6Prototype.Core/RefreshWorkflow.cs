using System.Net;
using System.Net.Http;

namespace Sf6Prototype;

public interface IRefreshSource : IBattleSource, IProfileSource
{
    string AccountId { get; }
    event Action<RequestActivity>? Activity;
    Task ValidateAsync(CancellationToken token);
}
public enum RefreshMode { Account, Initial, More, Scores }
public sealed record RefreshPlan(BattlePager Pager, RefreshMode Mode, string Category = "", ScoreRange? Range = null,
    bool ForceHead = false, IReadOnlyList<Battle>? Filtered = null, DailyProfileRefresh? Profile = null);
public sealed record RefreshResult(SyncResult Sync, bool ScoresPending);
public sealed class RefreshCallbacks
{
    public Action BeforeValidation { get; init; } = () => { };
    public Func<Task> PrepareImages { get; init; } = () => Task.CompletedTask;
    public Action<IReadOnlyList<ImageDownload>> ImagesReady { get; init; } = _ => { };
    public Action AvatarUpdated { get; init; } = () => { };
    public Func<Task> PageSaved { get; init; } = () => Task.CompletedTask;
    public Func<string?>? PreferredCategory { get; init; }
    public Action BattlesLoaded { get; init; } = () => { };
    public Action<bool> BeforeProfile { get; init; } = _ => { };
    public Action<BattleLoadProgress,int> Progress { get; init; } = (_,_) => { };
    public Action<RequestActivity> Request { get; init; } = _ => { };
}

// Shared refresh use case. Views supply presentation callbacks and the post-validation
// account selection; ordering, metadata policy, paging and cleanup live here.
public static class RefreshWorkflow
{
    public static async Task<RefreshResult> RunAsync(IRefreshSource source, bool validate,
        Func<Task<RefreshPlan>> prepare, RefreshCallbacks callbacks, bool automatic, CancellationToken token)
    {
        source.Activity += callbacks.Request;
        BattlePager? pager = null;
        DailyProfileRefresh? daily = null;
        var profileAttempted = false;
        var scoresPending = false;
        bool NeedsProfile() => !profileAttempted && daily != null && (daily.Required || pager?.RankHeadFetched == true);
        void Progress(BattleLoadProgress progress) => callbacks.Progress(progress, NeedsProfile() ? 1 : 0);
        async Task<bool> RefreshProfileAsync(bool duringPaging)
        {
            if (!NeedsProfile()) return false;
            token.ThrowIfCancellationRequested();
            profileAttempted = true;
            try
            {
                callbacks.BeforeProfile(duringPaging);
                var images = await daily!.RefreshPlayAsync(source,token,captureScores:pager!.RankHeadFetched);
                daily.SaveVerifiedScores(pager);
                token.ThrowIfCancellationRequested(); callbacks.ImagesReady(images);
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException
                && ex is not HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests }
                && (!automatic || ex is not LoginRequiredException))
            { Diagnostics.Write("sync", "refresh_profile", ex); scoresPending = pager!.RankHeadFetched; return false; }
        }
        async Task PageSaved()
        {
            // Publish replay-derived settlements first, then settle the latest match as
            // soon as its ranked head is verified, before reading unrelated history.
            await callbacks.PageSaved();
            token.ThrowIfCancellationRequested();
            if (pager!.RankHeadFetched && await RefreshProfileAsync(duringPaging:true))
                await callbacks.PageSaved();
        }
        try
        {
            token.ThrowIfCancellationRequested();
            if (validate) { callbacks.BeforeValidation(); await source.ValidateAsync(token); }
            token.ThrowIfCancellationRequested();
            var plan = await prepare(); pager = plan.Pager; daily = plan.Profile;
            daily?.SaveVerifiedScores(pager,cached:true);
            pager.ProgressChanged += Progress;
            if (daily?.Required == true)
            {
                await callbacks.PrepareImages();
                token.ThrowIfCancellationRequested();
                try
                {
                    callbacks.ImagesReady(await daily.RefreshAvatarAsync(source, token));
                    callbacks.AvatarUpdated();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException and not LoginRequiredException
                    && ex is not HttpRequestException {StatusCode:HttpStatusCode.TooManyRequests})
                { Diagnostics.Write("sync", "refresh_avatar", ex); }
            }
            var result = plan.Mode switch
            {
                RefreshMode.Account => await pager.LoadAccountAsync(source,token,PageSaved,callbacks.PreferredCategory),
                RefreshMode.Scores => await pager.LoadScoreRangeAsync(source,plan.Range!,token,PageSaved,plan.ForceHead),
                RefreshMode.More => await pager.LoadMoreAsync(source,plan.Category,plan.Filtered!,token,PageSaved),
                _ => await pager.LoadInitialAsync(source,plan.Category,token,PageSaved)
            };
            token.ThrowIfCancellationRequested();
            callbacks.BattlesLoaded();
            await RefreshProfileAsync(duringPaging:false);
            return new(result with {Requests=source.Requests}, scoresPending);
        }
        finally
        {
            source.Activity -= callbacks.Request;
            if (pager != null) pager.ProgressChanged -= Progress;
        }
    }
}

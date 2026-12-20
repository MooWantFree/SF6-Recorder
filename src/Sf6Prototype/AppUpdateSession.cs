namespace Sf6Prototype;

// Owned by the main window. Closing settings or switching players must not stop an app download.
internal sealed class AppUpdateSession
{
    internal Func<UpdateRelease, ConnectionSettings, IProgress<int>, CancellationToken, Task> Download { get; set; } = GitHubUpdates.DownloadAsync;
    internal required Func<UpdateRelease, Task> Apply { get; init; }
    internal event Action? Changed;
    internal event Action<UpdateRelease, bool>? Stopped;
    private CancellationTokenSource? _cancellation;
    private Task _pending = Task.CompletedTask;
    internal UpdateRelease? Release { get; private set; }
    internal bool Requested { get; private set; }
    internal bool Ready { get; private set; }
    internal bool Applying { get; private set; }
    internal int Percent { get; private set; }

    private bool MatchesPackage(UpdateRelease release)
    {
        // Each check creates a new UpdateInfo, even when the full package is unchanged.
        if (Release is not { } current || current.Version != release.Version || current.Channel != release.Channel)
            return false;
        var active = current.Package.TargetFullRelease;
        var candidate = release.Package.TargetFullRelease;
        return active.FileName == candidate.FileName && active.Size == candidate.Size &&
            string.Equals(active.SHA256, candidate.SHA256, StringComparison.OrdinalIgnoreCase);
    }

    internal void Start(UpdateRelease release, ConnectionSettings settings, bool requested)
    {
        if (Applying) return;
        if (!MatchesPackage(release))
        {
            _ = Stop();
            Release = release;
            Percent = 0;
            Requested = requested;
            _cancellation = new();
            Changed?.Invoke();
            _pending = DownloadAsync(_pending, release, settings, _cancellation);
            return;
        }
        Requested |= requested;
        if (requested && Ready) _ = RestartAsync(release);
        else Changed?.Invoke();
    }

    private async Task DownloadAsync(Task previous, UpdateRelease release, ConnectionSettings settings, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            // A cancelled transfer may still be releasing the package file.
            await previous;
            token.ThrowIfCancellationRequested();
            var progress = new Progress<int>(value =>
            {
                if (token.IsCancellationRequested || Ready || _cancellation != cancellation) return;
                Percent = value;
                if (Requested) Changed?.Invoke();
            });
            await Download(release, settings, progress, token);
            token.ThrowIfCancellationRequested();
            Ready = true;
            Changed?.Invoke();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested) Fail(release, error);
        }
        finally
        {
            if (_cancellation == cancellation) _cancellation = null;
            cancellation.Dispose();
        }
    }

    internal async Task RestartAsync(UpdateRelease release)
    {
        if (!Ready || Applying || !MatchesPackage(release)) return;
        Applying = true;
        Changed?.Invoke();
        try { await Apply(release); }
        catch (Exception error) { Fail(release, error); }
    }

    internal void HideReadyNotice()
    {
        if (!Ready || Applying) return;
        Requested = false;
        Changed?.Invoke();
    }

    private void Fail(UpdateRelease release, Exception error)
    {
        Diagnostics.Write("updates", "update_failed", error);
        var report = Requested;
        _ = Stop();
        if (report) Stopped?.Invoke(release, true);
    }

    internal Task Stop(bool notify = false)
    {
        if (Release is not { } release) return _pending;
        Release = null;
        Requested = Ready = Applying = false;
        var cancellation = _cancellation;
        _cancellation = null;
        cancellation?.Cancel();
        Changed?.Invoke();
        if (notify) Stopped?.Invoke(release, false);
        return _pending;
    }
}

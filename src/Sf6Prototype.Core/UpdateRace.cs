using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace Sf6Prototype;

public enum UpdateSource { Automatic, GitHub, Mirrors }

// Mirrors commonly redirect /latest to a tagged URL on their own host.
// In mirror-only mode never follow a redirect back to GitHub or another host.
internal sealed class MirrorRedirectHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var current = request.RequestUri!;
        for (var redirects = 0; ; redirects++)
        {
            using var next = new HttpRequestMessage(HttpMethod.Get, current);
            foreach (var product in request.Headers.UserAgent) next.Headers.UserAgent.Add(product);
            next.Headers.Range = request.Headers.Range;
            var response = await base.SendAsync(next, token).ConfigureAwait(false);
            if (response.StatusCode is not (HttpStatusCode.Moved or HttpStatusCode.Redirect or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect) || response.Headers.Location is not { } location)
                return response;
            response.Dispose();
            var target = new Uri(current, location);
            if (redirects >= 5 || target.Scheme != Uri.UriSchemeHttps || target.Authority != current.Authority || target.UserInfo != "")
                throw new HttpRequestException("Mirror redirect outside the selected origin.");
            current = target;
        }
    }
}

internal static class UpdateRace
{
    // The empty prefix denotes the original GitHub URL.
    internal static string[] Routes(ConnectionSettings settings)
    {
        if (settings.UpdateSource == UpdateSource.GitHub) return [""];
        var mirrors = ParseMirrors(settings.UpdateMirrors);
        if (settings.UpdateSource == UpdateSource.Automatic) return ["", .. mirrors];
        if (mirrors.Length < 2) throw new ArgumentException(Strings.NeedUpdateMirrors);
        return mirrors;
    }

    internal static string[] ParseMirrors(string addresses)
    {
        var mirrors = new List<string>();
        var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in addresses.Split(['\r','\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var url = value.Contains("://") ? value : "https://" + value;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                uri.HostNameType != UriHostNameType.Dns || uri.IsLoopback || uri.UserInfo != "" ||
                uri.Query != "" || uri.Fragment != "" || value.Contains('\\') || value.Any(char.IsWhiteSpace) ||
                uri.IdnHost.TrimEnd('.') is "github.com" || uri.IdnHost.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException(Strings.InvalidUpdateMirror);
            if (hosts.Add(uri.IdnHost.TrimEnd('.'))) mirrors.Add(uri.AbsoluteUri.TrimEnd('/') + "/");
        }
        return mirrors.ToArray();
    }

    // Race only if the preferred connection has failed or stalled. A working
    // connection keeps its chance to finish while the alternatives warm up.
    internal static async Task<(string Prefix, T Value)> SelectAsync<T>(IReadOnlyList<string> routes, bool preferFirst,
        Func<string, CancellationToken, Task<T>> fetch, CancellationToken token, bool checking = false,
        Comparison<T>? compare = null)
    {
        token.ThrowIfCancellationRequested();
        if (routes.Count == 1) return (routes[0], await fetch(routes[0], token).ConfigureAwait(false));
        using var race = CancellationTokenSource.CreateLinkedTokenSource(token);
        async Task<(string, T)> Run(string route) => (route, await fetch(route, race.Token).ConfigureAwait(false));
        var first = Run(routes[0]);
        var pending = new List<Task<(string, T)>> { first };
        try
        {
            if (preferFirst && !first.IsCompleted)
                await Task.WhenAny(first, Task.Delay(TimeSpan.FromSeconds(4), race.Token)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (preferFirst && first.IsCompletedSuccessfully) return first.Result;
            if (checking && routes[0] == "" && AuthoritativeFailure(first.Exception?.GetBaseException()))
                return await first.ConfigureAwait(false);

            foreach (var route in routes.Skip(1)) pending.Add(Run(route));
            (string Prefix, T Value)? best = null;
            while (pending.Count > 0)
            {
                var done = await Task.WhenAny(pending).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                pending.Remove(done);
                (string Prefix, T Value) candidate;
                try { candidate = await done.ConfigureAwait(false); }
                catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or InvalidDataException or JsonException)
                {
                    if (checking && done == first && routes[0] == "" && AuthoritativeFailure(ex)) throw;
                    continue;
                }
                if (compare == null) return candidate;

                // A fast /latest response may be stale. Give the remaining routes
                // one shared window, without extending it for each new result.
                if (best is not { } current)
                {
                    best = candidate;
                    race.CancelAfter(TimeSpan.FromSeconds(2));
                }
                else
                {
                    var order = compare(candidate.Value, current.Value);
                    if (order > 0 || (order == 0 && candidate.Prefix == "")) best = candidate;
                }
            }
            token.ThrowIfCancellationRequested();
            return best ?? await first.ConfigureAwait(false);
        }
        finally
        {
            race.Cancel();
            await ((Task)Task.WhenAll(pending)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private static bool AuthoritativeFailure(Exception? error) => error is InvalidDataException or JsonException
        or HttpRequestException { StatusCode: HttpStatusCode.NotFound };
}

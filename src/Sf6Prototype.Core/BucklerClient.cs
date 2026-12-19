using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sf6Prototype;

public sealed class LoginRequiredException(string message) : Exception(message);
public interface IBattleSource
{
    int Requests { get; }
    Task<BattlePage> FetchPageAsync(string owner, string category, int page, CancellationToken token);
}
public sealed class BucklerClient : IRefreshSource, IRankSource, ICharacterNameSource, IDisposable
{
    public const string Origin = "https://www.streetfighter.com";
    private static string LocalizedRoot(string language)
    {
        // English is CFN's default locale and needs no path prefix.
        var prefix = language switch
        {
            "en" => "", "zh-Hans" => "zh-hans/", "zh-Hant" => "zh-hant/", "ja" => "ja-jp/",
            _ => throw new ArgumentException(Strings.InvalidLanguage)
        };
        return $"/6/buckler/{prefix}";
    }
    public static string ProfilePath(string owner, string language)
    {
        if (owner.Length != 10 || !owner.All(char.IsAsciiDigit)) throw new ArgumentException(Strings.InvalidPlayerUid);
        return $"{LocalizedRoot(language)}profile/{owner}";
    }
    public static Uri MatchupPage(string language) => new(Origin + LocalizedRoot(language) + "stats/dia");
    private readonly HttpClient _http;
    private readonly CookieContainer _cookies;
    private readonly CookieVault _vault;
    private readonly CfnArchive _archive;
    private readonly RequestGate _gate;
    private SavedSession _session;
    public int Requests { get; private set; }
    public event Action<RequestActivity>? Activity;
    public Action<CharacterObservation>? CharacterObserver {get;set;}
    public string AccountName => _session.AccountName;
    public string AccountId => _session.AccountId;
    public BucklerClient(ConnectionSettings settings, SavedSession session, CookieVault vault)
        : this(settings, session, vault, cookies => settings.CreateHandler(cookies)) { }

    internal BucklerClient(ConnectionSettings settings, SavedSession session, CookieVault vault,
        Func<CookieContainer, HttpMessageHandler> createHandler, RequestGate? gate = null)
    {
        _session = session; _vault = vault; _cookies = CookieVault.ToContainer(session);
        _archive=new(vault.DataDirectory);
        _gate = gate ?? RequestGate.Shared;
        _http = new HttpClient(createHandler(_cookies)) { Timeout = TimeSpan.FromSeconds(25), DefaultRequestVersion = HttpVersion.Version20, DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(session.UserAgent);
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        _http.DefaultRequestHeaders.Referrer = new Uri($"{Origin}/6/buckler/zh-hans/profile/{settings.PlayerId}/battlelog");
    }
    public async Task ValidateAsync(CancellationToken token)
    {
        var (code, body) = await GetAsync("/6/buckler/api/auth/getlogindata", token, persistCookies:false);
        EnsureSuccess(code);
        using var d = ParseJson(body);
        if (!d.RootElement.TryGetProperty("loginUser", out var user) || user.ValueKind != JsonValueKind.Object)
            throw ExpiredSession();
        var id = MatchParser.Id(user, "shortId");
        if (id.Length == 0 || id == "0") throw ExpiredSession();
        if (id != AccountId) throw new LoginRequiredException(Strings.AccountChanged);
        Persist(_session with { AccountName = MatchParser.Text(user, "fighterId"), SignInRequired = false });
    }
    private LoginRequiredException ExpiredSession()
    {
        // Keep the saved identity and cookies, even if the failed request set cookies.
        if (!_session.SignInRequired)
            _session = _vault.TryUpdate(_session, _session with { SignInRequired = true }) ?? _session;
        return new LoginRequiredException(Strings.CapcomSessionExpired);
    }
    public async Task<BattlePage> FetchPageAsync(string owner, string category, int page, CancellationToken token)
    {
        if (category.Length>0 && !BattleCategory.All.Any(c => c.Key == category)) throw new ArgumentException(Strings.UnknownCategory);
        if (string.IsNullOrEmpty(_session.BuildId)) await RefreshBuildAsync(owner, token);
        string Url() => $"/6/buckler/_next/data/{Uri.EscapeDataString(_session.BuildId)}/zh-hans/profile/{owner}/battlelog{(category.Length==0 ? "" : "/"+category)}.json?page={page}&sid={owner}";
        var (code, body) = await GetAsync(Url(), token);
        if (code == 404)
        {
            await RefreshBuildAsync(owner, token);
            (code, body) = await GetAsync(Url(), token);
        }
        EnsureSuccess(code);
        if (!body.TrimStart().StartsWith('{')) throw new LoginRequiredException(Strings.VerificationRequired);
        await _archive.RecordAsync("battlelog",owner,$"{(category.Length==0 ? "all" : category)}/page-{page}",body);
        try
        {
            var parsed=MatchParser.Parse(body,owner,category);
            CharacterObserver?.Invoke(CharacterObservation.Battles(parsed.Battles));
            return parsed;
        }
        catch (JsonException ex) { Diagnostics.Write("replays", "parse", ex); throw new InvalidDataException(Strings.InvalidReplayJson); }
        catch (KeyNotFoundException ex) { Diagnostics.Write("replays", "parse", ex); throw new InvalidDataException(Strings.ReplayStructureChanged); }
    }
    public async Task<string> FetchPlayAsync(string owner, CancellationToken token)
    {
        if (!Regex.IsMatch(owner,@"^\d{10}$")) throw new ArgumentException(Strings.InvalidUserCode);
        if (string.IsNullOrEmpty(_session.BuildId)) await RefreshBuildAsync(owner, token);
        string Url() => $"/6/buckler/_next/data/{Uri.EscapeDataString(_session.BuildId)}/zh-hans/profile/{owner}/play.json?sid={owner}";
        var (code, body) = await GetAsync(Url(), token);
        if (code == 404) { await RefreshBuildAsync(owner, token); (code, body) = await GetAsync(Url(), token); }
        EnsureSuccess(code);
        await _archive.RecordAsync("play",owner,"zh-hans",body);
        if(CharacterObserver!=null) CharacterObserver(CharacterObservation.Profile(body));
        return body;
    }
    public async Task<SeasonMatchups> FetchMatchupsAsync(string owner, int act, MatchupMode mode, CancellationToken token)
    {
        var id = PlayerLookup.ParseUid(owner);
        if (act < SeasonMatchups.AllSeasons) throw new ArgumentException(Strings.InvalidSeasonFilter);
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        var payload = JsonSerializer.Serialize(new { targetShortId = long.Parse(id), targetSeasonId = act, targetModeId = (int)mode, lang = "zh-hans" });
        var (code, body) = await GetAsync("/6/buckler/api/profile/play/act/characterwinratebyrivalcharacter", token, payload);
        EnsureSuccess(code);
        await _archive.RecordAsync("matchups",id,$"act-{act}/mode-{(int)mode}",body);
        token.ThrowIfCancellationRequested();
        if (!body.TrimStart().StartsWith('{')) throw new LoginRequiredException(Strings.VerificationRequired);
        return SeasonMatchups.Parse(body, id, act, DateTimeOffset.UtcNow) with { Mode = mode };
    }
    public async Task<string> FetchSeasonRanksAsync(string owner, int season, bool peakMr, CancellationToken token)
    {
        if (!Regex.IsMatch(owner,@"^\d{10}$")) throw new ArgumentException(Strings.InvalidPlayer);
        var query = new RankQuery(season,peakMr); query.Validate();
        var endpoint = peakMr ? "highest/master_rating_info" : "leagueinfo";
        var payload = JsonSerializer.Serialize(new { targetShortId=long.Parse(owner),targetSeasonId=season,locale="zh-hans",peak=query.HighestLp });
        var (code,body) = await GetAsync($"/6/buckler/api/profile/play/act/{endpoint}",token,payload); EnsureSuccess(code);
        await _archive.RecordAsync("ranks",owner,query.HighestLp ? "highest-lp" : $"act-{season}/{(peakMr ? "peak-mr" : "lp")}",body);
        if(CharacterObserver!=null) CharacterObserver(CharacterObservation.Ranks(body));
        return body;
    }
    public async Task<string> FetchCharacterNamesAsync(string owner,string language,CancellationToken token)
    {
        // Use the actual localized page routes; English intentionally has no locale segment.
        var (code,html)=await GetAsync(CharacterNames.PagePath(owner,language),token);
        EnsureSuccess(code);
        var match=Regex.Match(html,"<script[^>]*id=\"__NEXT_DATA__\"[^>]*>(.*?)</script>",RegexOptions.Singleline);
        if(!match.Success) throw new LoginRequiredException(Strings.PageNotVerified);
        await _archive.RecordAsync("character-names",owner,language,match.Groups[1].Value);
        return match.Groups[1].Value;
    }
    public async Task<string> FetchCardAsync(string owner, CancellationToken token)
    {
        var (code, body) = await GetAsync($"/6/buckler/api/zh-hans/card/{owner}", token);
        EnsureSuccess(code);
        await _archive.RecordAsync("card",owner,"zh-hans",body);
        return body;
    }
    private async Task RefreshBuildAsync(string owner, CancellationToken token)
    {
        var (code, html) = await GetAsync($"/6/buckler/zh-hans/profile/{owner}/battlelog", token); EnsureSuccess(code);
        var match = Regex.Match(html, "<script[^>]*id=\"__NEXT_DATA__\"[^>]*>(.*?)</script>", RegexOptions.Singleline);
        if (!match.Success) throw new LoginRequiredException(Strings.PageNotVerified);
        using var data = JsonDocument.Parse(match.Groups[1].Value);
        if(data.RootElement.TryGetProperty("props",out var props) && props.ValueKind==JsonValueKind.Object && props.TryGetProperty("pageProps",out _))
            await _archive.RecordAsync("battlelog",owner,"initial",match.Groups[1].Value);
        Persist(_session with { BuildId = data.RootElement.GetProperty("buildId").GetString()! });
    }
    private async Task<(int Code, string Body)> GetAsync(string path, CancellationToken token, string? payload = null, bool persistCookies = true)
    {
        var endpoint = path.Contains("battlelog") ? "battles" : path.Contains("getlogindata") ? "session" :
            path.Contains("/card/") ? "card" : path.Contains("play") ? "profile" : "character_names";
        for (var attempt = 0; ; attempt++)
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                using var request = new HttpRequestMessage(payload==null ? HttpMethod.Get : HttpMethod.Post,Origin+path);
                request.Headers.CacheControl = new() { NoCache=true,NoStore=true };
                if(payload!=null) request.Content = new StringContent(payload,System.Text.Encoding.UTF8,"application/json");
                Activity?.Invoke(new(RequestPhase.Waiting));
                var sent=0L;
                using var response = await _gate.SendAsync(() =>
                {
                    Requests++;
                    sent=System.Diagnostics.Stopwatch.GetTimestamp();Activity?.Invoke(new(RequestPhase.Sending));
                    return _http.SendAsync(request, token);
                }, token);
                var code = (int)response.StatusCode;
                Diagnostics.Write("http", endpoint, elapsedMs: System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, statusCode: code, attempt: attempt + 1);
                Activity?.Invoke(new(RequestPhase.Completed,System.Diagnostics.Stopwatch.GetElapsedTime(sent).TotalSeconds,code==200));
                if (code == 429)
                {
                    var seconds = Math.Ceiling(_gate.RemainingDelay.TotalSeconds);
                    throw new HttpRequestException(seconds > 0 ? Localization.Format(Strings.RateLimitDelay, seconds) : Strings.RateLimitPaused, null, HttpStatusCode.TooManyRequests);
                }
                if (code == 401) throw ExpiredSession();
                if (persistCookies) Persist(_session);
                if (code >= 500 && attempt < 1) {Activity?.Invoke(new(RequestPhase.Retrying)); await Task.Delay(TimeSpan.FromSeconds(5), token); continue; }
                var body = await response.Content.ReadAsStringAsync(token);
                return (code, body);
            }
            catch (TaskCanceledException ex) when (!token.IsCancellationRequested && attempt < 1)
            {Diagnostics.Write("http", "timeout_retry", ex, attempt: attempt + 1); Activity?.Invoke(new(RequestPhase.Retrying)); await Task.Delay(TimeSpan.FromSeconds(5), token); }
            catch (Exception ex)
            {
                Diagnostics.Write("http", token.IsCancellationRequested ? "cancelled" : endpoint, ex, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, attempt: attempt + 1);
                throw;
            }
        }
    }
    private static void EnsureSuccess(int code)
    {
        if (code == 403 || code is >= 300 and < 400) throw new LoginRequiredException(Localization.Format(Strings.HttpVerificationRequired, code));
        if (code != 200) throw new HttpRequestException(Localization.Format(Strings.HttpSyncStopped, code),null,(HttpStatusCode)code);
    }
    private static JsonDocument ParseJson(string text)
    {
        try { return JsonDocument.Parse(text); }
        catch (JsonException ex) { Diagnostics.Write("http","parse_json",ex); throw new LoginRequiredException(Strings.LoginVerificationPage); }
    }
    private void Persist(SavedSession updated)
    {
        var cookies = CookieVault.FromContainer(_cookies);
        if (updated == _session && cookies.SequenceEqual(_session.Cookies)) return;
        updated = updated with { Cookies = cookies };
        _session = _vault.TryUpdate(_session, updated) ?? updated;
    }

    public void Dispose() => _http.Dispose();
}

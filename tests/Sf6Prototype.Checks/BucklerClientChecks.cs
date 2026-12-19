using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Sf6Prototype;

internal static class BucklerClientChecks
{
    private sealed class ReplyHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => reply(request);
    }

    public static async Task<int> RunAsync()
    {
        var count = 0;
        void Check(bool passed, string message) { if (!passed) throw new Exception(message); count++; }
        var root = Path.Combine(Environment.CurrentDirectory, ".local", "checks", Guid.NewGuid().ToString("N"));
        var vault = new CookieVault(root);
        var settings = new ConnectionSettings { PlayerId = "1234567890" };
        var gate = new RequestGate(TimeSpan.Zero);
        var a = new SavedSession(settings.PlayerId, "A", "Sf6Checks/1.0", "build", "direct", []);
        var b = a with { AccountId = "2234567890", AccountName = "B" };
        BucklerClient Client(SavedSession snapshot, Func<CookieContainer, Task<HttpResponseMessage>> send) =>
            new(settings, snapshot, vault, jar => new ReplyHandler(_ => send(jar)), gate);
        static HttpResponseMessage Ok(string body = "{}") => new(HttpStatusCode.OK) { Content = new StringContent(body) };
        static void SetCookie(CookieContainer jar, string value) =>
            jar.Add(new Cookie("fixture", value, "/", "www.streetfighter.com"));

        var beforeLogin = DateTimeOffset.UtcNow;
        var signedIn = vault.Save(a);
        Check(signedIn.LastSignInUtc >= beforeLogin && signedIn.LastSignInUtc <= DateTimeOffset.UtcNow &&
            !signedIn.SignInRequired, "Only interactive sign-in creates the login timestamp");
        var changes = 0;
        vault.SignInRequiredChanged += () => changes++;
        using (var offline = Client(signedIn, _ => throw new HttpRequestException("Offline")))
        {
            try { await offline.ValidateAsync(default); throw new Exception("Offline request succeeded"); }
            catch (HttpRequestException) { }
            Check(!vault.Load()!.SignInRequired && changes == 0, "Transport failures do not expire a saved account");
        }
        using (var expired = Client(signedIn, jar => { SetCookie(jar,"discard"); return Task.FromResult(Ok()); }))
        {
            try { await expired.ValidateAsync(default); throw new Exception("Missing login user accepted"); }
            catch (LoginRequiredException) { }
        }
        var remembered = new CookieVault(root).LoadForStartup()!;
        Check(remembered.SignInRequired && remembered.LastSignInUtc == signedIn.LastSignInUtc &&
            remembered.Cookies.Count == 0 && remembered.AccountName == a.AccountName && changes == 1,
            "Expiry survives restart without changing the saved identity, credentials or sign-in time");
        Check(!vault.Save(b).SignInRequired && vault.Activate(a.AccountId).SignInRequired,
            "Expiry follows the account across switches");
        using (var valid = Client(vault.Load()!, _ => Task.FromResult(Ok(JsonSerializer.Serialize(
            new { loginUser = new { shortId = a.AccountId, fighterId = "A" } })))))
            await valid.ValidateAsync(default);
        Check(vault.Load() is {SignInRequired:false} validated && validated.LastSignInUtc == signedIn.LastSignInUtc && changes == 2,
            "A successful session check clears expiry without claiming a new sign-in");
        using var reader = File.OpenRead(Path.Combine(root, "Accounts", a.AccountId + ".dpapi"));
        var releaseReader = Task.Run(async () => { await Task.Delay(40); reader.Dispose(); });
        using (var denied = Client(vault.Load()!, _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized))))
        {
            try { await denied.FetchCardAsync(a.AccountId,default); throw new Exception("Unauthorized request succeeded"); }
            catch (LoginRequiredException) { }
        }
        await releaseReader;
        var deniedSession = vault.Load()!;
        Check(deniedSession.SignInRequired && changes == 3, "An unauthorized response updates the account indicator even with a temporary reader");
        var again = vault.Save(deniedSession);
        using (var lateExpiry = Client(deniedSession, _ => Task.FromResult(Ok())))
        {
            try { await lateExpiry.ValidateAsync(default); throw new Exception("Missing user accepted"); }
            catch (LoginRequiredException) { }
        }
        Check(!again.SignInRequired && again.LastSignInUtc > signedIn.LastSignInUtc && vault.Load()!.Revision == again.Revision &&
            changes == 3, "A late failure cannot expire a fresh login");

        vault.Save(b);
        var selected = vault.Save(a);
        var archive=new CfnArchive(root);
        Check(!File.Exists(Path.Combine(root,"cfn-archive.sqlite")),"Login validation and failed responses never create a CFN data archive");
        const string changedPage="""
            {"pageProps":{"future_field":{"value":1,"access_token":"private"},"loginUser":{"id":"private"},
             "replays":[{"nested":[{"sessionId":"private","cookie":"private","kept":true}]}]},"buildId":"private"}
            """;
        using(var future=Client(selected,_=>Task.FromResult(Ok(changedPage))))
        {
            try { await future.FetchPageAsync(a.AccountId,"rank",2,default); throw new Exception("Unknown format accepted"); }
            catch(InvalidDataException) { }
        }
        var savedPage=archive.History("battlelog",a.AccountId,"rank/page-2").Single();
        Check(savedPage.Json.Contains("future_field") && savedPage.Json.Contains("kept") && !savedPage.Json.Contains("private"),
            "Even a changed replay format is recoverable without session metadata or credentials");
        foreach(var value in new[]{1,1,2})
        {
            using var play=Client(selected,_=>Task.FromResult(Ok(JsonSerializer.Serialize(new {pageProps=new {play=new {value}}}))));
            await play.FetchPlayAsync(b.AccountId,default);
        }
        var versions=new CfnArchive(root).History("play",b.AccountId).ToArray();
        Check(versions.Length==3 && versions[0].Json.Contains("\"value\":2") && versions[1].Json==versions[2].Json &&
            !archive.History("play",a.AccountId).Any(),"Earlier responses survive replacement, keyed by the requested player");
        using(var db=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(root,"cfn-archive.sqlite")}"))
        {
            db.Open();
            using var cmd=db.CreateCommand();
            cmd.CommandText="SELECT COUNT(*) FROM bodies";
            Check(Convert.ToInt32(cmd.ExecuteScalar())==3,"Duplicate captures share one compressed body");
        }
        var requestedModes = new List<int>();
        var requestedActs = new List<int>();
        using (var history = new BucklerClient(settings, selected, vault, _ => new ReplyHandler(async request =>
        {
            Check(request.Method == HttpMethod.Post && request.RequestUri?.AbsolutePath ==
                "/6/buckler/api/profile/play/act/characterwinratebyrivalcharacter", "Season matchups use the official matrix endpoint");
            using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            var body = payload.RootElement;
            requestedModes.Add(body.GetProperty("targetModeId").GetInt32());
            requestedActs.Add(body.GetProperty("targetSeasonId").GetInt32());
            Check(body.GetProperty("targetShortId").GetInt64()==1234567890 &&
                body.GetProperty("lang").GetString()=="zh-hans", "The request includes the player and selected ACT");
            return Ok("{\"response\":{\"character_win_rates_by_rival_character\":[]}}");
        }), gate))
        {
            foreach (var mode in new[] {MatchupMode.All, MatchupMode.Ranked, MatchupMode.Casual, MatchupMode.CustomRoom, MatchupMode.BattleHub})
            {
                var season = await history.FetchMatchupsAsync(a.AccountId, 0, mode, CancellationToken.None);
                Check(season.Overall.Rate==null && season.Mode==mode,"An empty ACT zero keeps its mode");
            }
            Check(requestedModes.SequenceEqual([1,2,3,4,5]) && history.Requests==5,"Each matchup filter uses its official mode ID");
            try { await history.FetchMatchupsAsync(a.AccountId,0,(MatchupMode)6,CancellationToken.None); throw new Exception("Bad mode accepted"); }
            catch (ArgumentOutOfRangeException) { Check(history.Requests==5,"Invalid modes do not send requests"); }
            var career = await history.FetchMatchupsAsync(a.AccountId, SeasonMatchups.AllSeasons, MatchupMode.Ranked, CancellationToken.None);
            Check(requestedActs.SequenceEqual([0,0,0,0,0,-1]) && requestedModes.Last()==2 &&
                career is { Act: -1, Mode: MatchupMode.Ranked }, "Career totals use CFN's all-season filter and preserve the mode");
            Check(archive.History("matchups",a.AccountId).Select(row=>row.Variant).Distinct().Count()==6,
                "The response archive distinguishes all modes and the career filter");
            try { await history.FetchMatchupsAsync(a.AccountId,-2,MatchupMode.All,CancellationToken.None); throw new Exception("Invalid ACT accepted"); }
            catch (ArgumentException) { Check(history.Requests==6,"Other negative ACT values are rejected before sending"); }
        }
        var idle = new BucklerClient(settings, selected, vault);
        vault.Activate(b.AccountId);
        idle.Dispose();
        Check(vault.Load()?.AccountId == b.AccountId, "Closing an idle rank client preserves the newly selected account");

        foreach (var change in new[] { "switch", "switch-back", "remove", "sign-in-again" })
        {
            selected = vault.Save(a);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var late = Client(selected, async jar =>
            {
                entered.SetResult();
                await release.Task;
                SetCookie(jar, "obsolete");
                return Ok();
            });
            var request = late.FetchCardAsync(a.AccountId, CancellationToken.None);
            await entered.Task;
            if (change is "switch" or "switch-back") vault.Activate(b.AccountId);
            else vault.Remove(a.AccountId);
            if (change == "switch-back") vault.Activate(a.AccountId);
            if (change == "sign-in-again") vault.Save(a);
            var before = vault.Load();
            release.SetResult();
            await request;
            late.Dispose();
            var after = vault.Load();
            Check(before?.AccountId == after?.AccountId && before?.Revision == after?.Revision,
                $"A late HTTP response and disposal preserve the selected session after {change}");
            var stored = vault.Accounts().SingleOrDefault(s => s.AccountId == a.AccountId);
            Check(change == "remove" ? stored == null : stored?.Cookies.Count == 0,
                $"A late client cannot restore or overwrite saved account cookies after {change}");
        }

        selected = vault.Save(a);
        using var writer = Client(selected, jar => { SetCookie(jar, "fresh"); return Task.FromResult(Ok()); });
        using var older = Client(selected, jar => { SetCookie(jar, "old"); return Task.FromResult(Ok()); });
        await writer.FetchCardAsync(a.AccountId, CancellationToken.None);
        var first = vault.Load()!;
        await older.FetchCardAsync(a.AccountId, CancellationToken.None);
        Check(first.Cookies.Single().Value == "fresh" && vault.Load()!.Revision == first.Revision,
            "An older same-account client cannot replace a newer cookie revision");
        await writer.FetchCardAsync(a.AccountId, CancellationToken.None);
        Check(vault.Load()!.Revision == first.Revision, "A response with unchanged cookies keeps the session revision");

        using var mismatched = Client(first, jar =>
        {
            SetCookie(jar, "different-account");
            return Task.FromResult(Ok(JsonSerializer.Serialize(new { loginUser = new { shortId = b.AccountId, fighterId = "B" } })));
        });
        try { await mismatched.ValidateAsync(CancellationToken.None); throw new Exception("Expected account mismatch"); }
        catch (LoginRequiredException) { count++; }
        Check(vault.Load()!.Revision == first.Revision && vault.Accounts().Single(s => s.AccountId == b.AccountId).Cookies.Count == 0,
            "Mismatched validation persists neither response cookies nor a different identity");

        using (var locked = new FileStream(Path.Combine(root, "session.dpapi.tmp"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            try { vault.Save(first with { AccountName = "Latest" }); throw new Exception("Expected a locked selector"); }
            catch (IOException) { count++; }
        }
        var recovered = new CookieVault(root).Load()!;
        Check(recovered.AccountName == "Latest" && recovered.Revision == vault.Accounts().Single(s => s.AccountId == a.AccountId).Revision &&
            vault.TryUpdate(first, first with { AccountName = "Stale" }) == null,
            "A partial account write recovers the committed revision and rejects older clients");

        var legacyDirectory = Directory.CreateDirectory(Path.Combine(root, "legacy")).FullName;
        var legacyPath = Path.Combine(legacyDirectory, "session.dpapi");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { a.AccountId, a.AccountName, a.UserAgent, a.BuildId, a.RouteKey, a.Cookies });
        File.WriteAllBytes(legacyPath, ProtectedData.Protect(bytes, Encoding.UTF8.GetBytes("SF6.LocalSession.v1"), DataProtectionScope.CurrentUser));
        var legacy = new CookieVault(legacyDirectory);
        var snapshot = legacy.Load()!;
        Check(snapshot.Revision == Guid.Empty && legacy.Accounts().Single().AccountId == a.AccountId,
            "Existing single-account files without revisions migrate without another login");
        using var migrated = new BucklerClient(settings, snapshot, legacy, jar => new ReplyHandler(_ =>
        {
            SetCookie(jar, "rotated");
            return Task.FromResult(Ok(JsonSerializer.Serialize(new { loginUser = new { shortId = a.AccountId, fighterId = "Renamed" } })));
        }), gate);
        await migrated.ValidateAsync(CancellationToken.None);
        var saved = new CookieVault(legacyDirectory).Load()!;
        Check(saved.AccountName == "Renamed" && saved.Cookies.Single().Value == "rotated" && saved.Revision != Guid.Empty &&
            legacy.Accounts().Single().Revision == saved.Revision, "Validated legacy sessions save the updated name and cookies across restarts");
        var statusPath = Path.Combine(legacyDirectory,"status.json");
        void Status(string accountId, DateTimeOffset updatedAt) => File.WriteAllText(statusPath,
            JsonSerializer.Serialize(new { stage="login_required",accountId,updatedAt }));
        Status(b.AccountId, DateTimeOffset.UtcNow.AddMinutes(1));
        Check(legacy.LoadForStartup() is { SignInRequired:false,LastSignInUtc:null }, "Ignore another account's status");
        Status(a.AccountId, DateTimeOffset.UtcNow.AddDays(-1));
        Check(!legacy.LoadForStartup()!.SignInRequired, "Ignore a status older than the session");
        Status(a.AccountId, DateTimeOffset.UtcNow.AddMinutes(1));
        Check(legacy.LoadForStartup() is { SignInRequired:true,LastSignInUtc:null } && legacy.Load()!.SignInRequired,
            "Restore known expiry for an older build without inventing a login date");
        legacy.Save(a);
        Check(!legacy.LoadForStartup()!.SignInRequired, "An old status cannot invalidate an explicit login");
        await CheckRateLimitsAsync(vault, first, Check);
        return count;
    }

    private static async Task CheckRateLimitsAsync(CookieVault vault, SavedSession session, Action<bool, string> check)
    {
        var settings = new ConnectionSettings { PlayerId = session.AccountId };
        foreach (var header in new[] { "delta", "date", "missing", "zero" })
        {
            var gate = new RequestGate(TimeSpan.FromMilliseconds(10));
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var startedCooldown = DateTimeOffset.MinValue;
            using var limited = new BucklerClient(settings, session, vault, _ => new ReplyHandler(async request =>
            {
                entered.SetResult();
                await release.Task;
                var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                startedCooldown = DateTimeOffset.UtcNow;
                response.Headers.RetryAfter = header switch
                {
                    "delta" => new RetryConditionHeaderValue(TimeSpan.FromSeconds(1)),
                    "date" => new RetryConditionHeaderValue(startedCooldown.AddMinutes(2)),
                    "zero" => new RetryConditionHeaderValue(TimeSpan.Zero),
                    _ => null
                };
                return response;
            }), gate);
            var queuedSentAt = DateTimeOffset.MinValue;
            using var other = new BucklerClient(settings, session, vault, _ => new ReplyHandler(request =>
            {
                queuedSentAt = DateTimeOffset.UtcNow;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
            }), gate);
            var first = limited.FetchCardAsync(session.AccountId, CancellationToken.None);
            await entered.Task;
            using var cancel = new CancellationTokenSource();
            var queued = other.FetchCardAsync(session.AccountId, cancel.Token);
            release.SetResult();
            try { await first; throw new Exception("Expected HTTP 429"); }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests) { }
            gate.Interval = TimeSpan.Zero;
            if (header == "delta")
            {
                await queued.WaitAsync(TimeSpan.FromSeconds(10));
                check(queuedSentAt - startedCooldown >= TimeSpan.FromSeconds(1) && other.Requests == 1,
                    "An already queued client sends only after Retry-After expires");
            }
            else
            {
                var deadline = DateTimeOffset.UtcNow + gate.RemainingDelay;
                var expected = startedCooldown.AddMinutes(header == "date" ? 2 : 1);
                check((deadline - expected).Duration() < TimeSpan.FromSeconds(2) && !queued.IsCompleted,
                    $"The {header} Retry-After deadline survives changing the regular interval");
                cancel.Cancel();
                try { await queued; throw new Exception("Expected cancellation during cooldown"); }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
                check(other.Requests == 0, "Cancelling a cooldown wait never sends the queued request");
            }
            check(limited.Requests == 1, "A rate-limited HTTP response is never retried by its sender");
        }
    }
}

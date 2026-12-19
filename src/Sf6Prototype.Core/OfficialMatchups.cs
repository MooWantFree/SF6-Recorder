using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace Sf6Prototype;

public sealed record OfficialRate(int BasisPoints, bool SmallSample);

// One monthly snapshot, shared by all players. Keep only the combined-control chart
// in character order. CFN also sends the same cells sorted by win rate.
public sealed record OfficialMatchups(DateOnly Month, Dictionary<int, Dictionary<int, OfficialRate>>[] Tiers)
{
    public static readonly DateOnly FirstMonth = new(2023, 6, 1);

    public OfficialRate? Find(int tier, int fighter, int rival) =>
        Tiers[tier - 1].GetValueOrDefault(fighter)?.GetValueOrDefault(rival);

    public static DateOnly LatestMonth(DateTimeOffset now)
    {
        // The chart switches to the preceding month on the second Thursday at 01:30 UTC.
        var today = DateOnly.FromDateTime(now.UtcDateTime.AddMinutes(-90));
        var first = today.AddDays(1 - today.Day);
        var release = first.AddDays(7 + ((int)DayOfWeek.Thursday - (int)first.DayOfWeek + 7) % 7);
        return first.AddMonths(today >= release ? -1 : -2);
    }

    public static OfficialMatchups Parse(DateOnly month, ReadOnlyMemory<byte> json)
    {
        using var document = JsonDocument.Parse(json);
        var chart = document.RootElement.GetProperty("diaData").GetProperty("c").GetProperty("ci_sort");
        var tiers = new Dictionary<int, Dictionary<int, OfficialRate>>[8];
        for (int i = 0; i < tiers.Length; i++)
        {
            var rows = tiers[i] = new();
            foreach (var row in chart.GetProperty((i + 1).ToString(CultureInfo.InvariantCulture)).GetProperty("records").EnumerateArray())
            {
                var fighter = row.GetProperty("id").GetInt32();
                var opponents = new Dictionary<int, OfficialRate>();
                rows.Add(fighter, opponents);
                foreach (var cell in row.GetProperty("values").EnumerateArray())
                {
                    var rival = cell.GetProperty("_oid").GetInt32();
                    var value = cell.GetProperty("val").GetString();
                    if (fighter == rival || value is "-" or "-.---") continue;
                    // CFN reports wins per ten games, e.g. "5.072" means 50.72%.
                    if (!decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var wins)
                        || wins is < 0 or > 10) throw new InvalidDataException();
                    opponents.Add(rival, new((int)decimal.Round(wins * 1000), cell.GetProperty("sf").GetInt32() == 1));
                }
            }
            if (!rows.Values.Any(row => row.Count > 0)) throw new InvalidDataException();
        }
        return new(month, tiers);
    }

    private static string CachePath(string directory, DateOnly month) =>
        Path.Combine(directory, "official-matchups-" + month.ToString("yyyyMM", CultureInfo.InvariantCulture) + ".json");

    public static OfficialMatchups? Read(string directory, DateOnly month, bool allowOlder = false)
    {
        if (ReadFile(CachePath(directory, month)) is { } exact && exact.Month == month) return exact;
        // Older installations stored a single chart. Never substitute a different month for a manual choice.
        var legacy = ReadFile(Path.Combine(directory, "official-matchups.json"));
        if (legacy?.Month == month) return legacy;
        if (!allowOlder) return null;
        for (var prior = month.AddMonths(-1); prior >= FirstMonth; prior = prior.AddMonths(-1))
        {
            if (legacy?.Month == prior) return legacy;
            if (ReadFile(CachePath(directory, prior)) is { } cached && cached.Month == prior) return cached;
        }
        return null;
    }

    private static OfficialMatchups? ReadFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var data = JsonSerializer.Deserialize<OfficialMatchups>(File.ReadAllBytes(path));
            return data is { Month.Day: 1, Tiers.Length: 8 } && data.Tiers.All(t => t is {Count: > 0} &&
                t.Values.All(row => row != null && row.Values.All(r => r is {BasisPoints: >= 0 and <= 10000}))) ? data : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { Diagnostics.Write("matchups", "read", ex); return null; }
    }

    public void Save(string directory) => AtomicFile.WriteText(CachePath(directory, Month), JsonSerializer.Serialize(this));

    public static async Task<OfficialMatchups> FetchAsync(ConnectionSettings settings, DateOnly month, string directory, CancellationToken token)
    {
        // Public data only. Never attach a player ID, account cookies or profile referrer.
        using var client = new HttpClient(settings.CreateHandler()) { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 32 * 1024 * 1024 };
        client.DefaultRequestVersion = System.Net.HttpVersion.Version20;
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) SF6-Recorder");
        client.DefaultRequestHeaders.Referrer = BucklerClient.MatchupPage("zh-Hans");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        var url = BucklerClient.Origin + "/6/buckler/api/zh-hans/stats/dia/" + month.ToString("yyyyMM", CultureInfo.InvariantCulture);
        using var response = await RequestGate.Shared.SendAsync(() => client.GetAsync(url, token), token);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsByteArrayAsync(token);
        await new CfnArchive(directory).RecordAsync("official-matchups","",month.ToString("yyyyMM",CultureInfo.InvariantCulture),json);
        return await Task.Run(() => Parse(month, json), token);
    }
}

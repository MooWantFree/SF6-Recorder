using System.IO;
using System.Text.Json;

namespace Sf6Prototype;

// Only parsed rank data is persisted. Keep the profile (including season choices)
// separate from individual results so refreshing one season preserves the others.
public sealed class RankHistoryCache(string directory)
{
    private static readonly JsonSerializerOptions StorageOptions = new() { IgnoreReadOnlyProperties = true };
    internal sealed record SavedProfile(OpponentProfile Profile, DateTimeOffset FetchedAt);
    internal sealed record SavedQuery(string Owner, RankQuery Query, int CurrentSeason, RankQueryResult Result);

    private string PathFor(string owner, RankQuery? query = null)
    {
        var name = query switch
        {
            null => "profile",
            { HighestLp: true } => "highest-lp",
            { } q => $"act-{q.Season}-{(q.PeakMr ? "peak-mr" : "lp")}"
        };
        return Path.Combine(directory, "RankHistory", PlayerLookup.ParseUid(owner), name + ".json");
    }

    private static T? Read<T>(string path) where T : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(path)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { Diagnostics.Write("rank_history","read",ex); return null; }
    }

    private static bool Valid(IReadOnlyList<CharacterRank>? ranks) =>
        ranks != null && ranks.All(r => r is { CharacterId: > 0, Name: not null });

    internal SavedProfile? Profile(string owner)
    {
        var saved = Read<SavedProfile>(PathFor(owner));
        return saved?.Profile is { CurrentSeason: >= 0, Seasons: not null, Name: not null } p &&
            p.OwnerId == owner && p.Seasons.Contains(p.CurrentSeason) && p.Seasons.All(i => i >= 0) &&
            saved.FetchedAt != default && Valid(p.Characters) ? saved : null;
    }

    internal SavedQuery? Result(string owner, RankQuery query)
    {
        var saved = Read<SavedQuery>(PathFor(owner,query));
        return saved is { CurrentSeason: >= 0, Result: not null } && saved.Owner == owner &&
            saved.Query == query && saved.Result.FetchedAt != default && Valid(saved.Result.Characters) ? saved : null;
    }

    internal void Save(SavedProfile profile) => Write(PathFor(profile.Profile.OwnerId),profile);
    internal void Save(SavedQuery query) => Write(PathFor(query.Owner,query.Query),query);
    private static void Write<T>(string path, T data)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AtomicFile.WriteText(path,JsonSerializer.Serialize(data, StorageOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Diagnostics.Write("rank_history","save",ex); }
    }
}

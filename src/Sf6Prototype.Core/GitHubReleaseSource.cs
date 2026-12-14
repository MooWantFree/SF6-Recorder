using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using Velopack;
using Velopack.Logging;
using Velopack.Sources;

namespace Sf6Prototype;

// Public Release redirects and assets avoid the unauthenticated REST API.
// Package URLs remain pinned even if Latest changes during a download.
public sealed class GitHubReleaseSource(HttpClient client, CancellationToken checkToken, string? tag = null,
    string channel = GitHubUpdates.SelfContainedChannel, ConnectionSettings? settings = null) : IUpdateSource
{
    private readonly string[] _routes = UpdateRace.Routes(settings ?? new());
    private string _feedPrefix = "";
    internal bool IsMirrored => _feedPrefix != "";
    public string? Tag { get; private set; } = tag;
    public string Channel { get; } = channel;
    public Uri? ReleasePage => Tag == null ? null : new($"{GitHubUpdates.RepositoryUrl}/releases/tag/{Uri.EscapeDataString(Tag)}");
    public async Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel,
        Guid? stagingId = null, VelopackAsset? latestLocalRelease = null)
    {
        if (channel != Channel || !SupportedChannel(channel) || appId != GitHubUpdates.PackageId)
            throw new InvalidDataException("Unexpected update channel or application.");
        var result = await UpdateRace.SelectAsync(_routes, _routes[0] == "", ReadFeedAsync, checkToken, checking: true,
            compare: static (a, b) => a.Packages.Max(p => p.Version)!.CompareTo(b.Packages.Max(p => p.Version))).ConfigureAwait(false);
        _feedPrefix = result.Prefix;
        Tag = result.Value.ReleaseTag;
        return new() { Assets = result.Value.Packages };
    }
    private async Task<(string ReleaseTag, VelopackAsset[] Packages)> ReadFeedAsync(string prefix, CancellationToken token)
    {
        var releaseTag = Tag;
        if (releaseTag == null && prefix == "")
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, GitHubUpdates.RepositoryUrl + "/releases/latest");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
            {
                using var fallback = await client.GetAsync(request.RequestUri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                releaseTag = ReadTag(fallback);
            }
            else releaseTag = ReadTag(response);
        }
        var packages = await ReadPackagesAsync(prefix, releaseTag, token).ConfigureAwait(false);
        // Mirrors proxy files reliably but may swallow the /latest page redirect.
        // Our per-release manifests contain one full package for each channel.
        if (releaseTag == null)
        {
            if (packages.Length != 1 || !Regex.IsMatch(packages[0].Version.ToString(), @"\A[0-9]+\.[0-9]+\.[0-9]+\z"))
                throw new InvalidDataException("Expected a single stable release.");
            releaseTag = $"v{packages[0].Version}";
        }
        return (releaseTag, packages);
    }
    private async Task<VelopackAsset[]> ReadPackagesAsync(string prefix, string? releaseTag, CancellationToken token)
    {
        using var feedResponse = await client.GetAsync(AssetUrl(prefix, releaseTag, $"releases.{Channel}.json"), HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        feedResponse.EnsureSuccessStatusCode();
        await feedResponse.Content.LoadIntoBufferAsync(2 * 1024 * 1024, token).ConfigureAwait(false);
        VelopackAssetFeed feed;
        try {feed = VelopackAssetFeed.FromJson(await feedResponse.Content.ReadAsStringAsync(token).ConfigureAwait(false));}
        catch(Exception ex) when(ex is ArgumentException or FormatException) {throw new InvalidDataException("Invalid release feed.",ex);}
        var packages = (feed.Assets ?? []).Where(a => a?.Type == VelopackAssetType.Full).ToArray();
        if (packages.Length == 0) throw new InvalidDataException("No full update package in the release feed.");
        foreach (var asset in packages) ValidateAsset(asset, Channel);
        return packages;
    }
    internal async Task ConfirmPackageAsync(VelopackAsset candidate)
    {
        // Never trust a single mirror to supply both the executable and its checksum.
        var alternatives = _routes.Where(p => p != _feedPrefix).ToArray();
        var (_, pinned) = await UpdateRace.SelectAsync(alternatives, alternatives[0] == "",
            (prefix, token) => ReadPackagesAsync(prefix, Tag, token), checkToken, checking: true).ConfigureAwait(false);
        if (pinned.Length != 1 || pinned[0].FileName != candidate.FileName || pinned[0].Size != candidate.Size ||
            !string.Equals(pinned[0].SHA256, candidate.SHA256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Update sources disagree about the package.");
    }
    private static string ReadTag(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        var page = response.RequestMessage?.RequestUri;
        var prefix = GitHubUpdates.RepositoryUrl + "/releases/tag/";
        if (page == null || !page.AbsoluteUri.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidDataException("Latest did not resolve to this project's release.");
        var tag = Uri.UnescapeDataString(page.AbsoluteUri[prefix.Length..]);
        if (!Regex.IsMatch(tag, @"\A[vV]?[0-9]+\.[0-9]+\.[0-9]+\z")) throw new InvalidDataException("Expected a stable version tag.");
        return tag;
    }
    private static Uri AssetUrl(string prefix, string? tag, string name)
    {
        var path = tag == null ? "latest/download" : $"download/{Uri.EscapeDataString(tag)}";
        return new($"{prefix}{GitHubUpdates.RepositoryUrl}/releases/{path}/{Uri.EscapeDataString(name)}");
    }
    private static bool SupportedChannel(string channel) =>
        channel is GitHubUpdates.SelfContainedChannel or GitHubUpdates.FrameworkDependentChannel;
    public static void ValidateAsset(VelopackAsset asset, string channel = GitHubUpdates.SelfContainedChannel)
    {
        if (asset.PackageId != GitHubUpdates.PackageId || asset.Version == null || asset.Version.IsPrerelease ||
            asset.Type != VelopackAssetType.Full || asset.Size <= 0 ||
            string.IsNullOrEmpty(asset.FileName) || asset.FileName != Path.GetFileName(asset.FileName) ||
            asset.FileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !asset.FileName.EndsWith("-full.nupkg", StringComparison.OrdinalIgnoreCase) ||
            !Regex.IsMatch(asset.SHA256 ?? "", @"\A[0-9a-fA-F]{64}\z"))
            throw new InvalidDataException("Invalid update package metadata.");
        // Channel-specific package names prevent feed mistakes or cached downloads
        // from silently switching an installation to the other runtime variant.
        var suffix = channel == GitHubUpdates.SelfContainedChannel ? "" : "-" + channel;
        if (!SupportedChannel(channel) || asset.FileName != $"{GitHubUpdates.PackageId}-{asset.Version}{suffix}-full.nupkg")
            throw new InvalidDataException("The update package does not match its channel or version.");
    }
    public async Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset releaseEntry, string localFile,
        Action<int> progress, CancellationToken cancelToken = default)
    {
        ValidateAsset(releaseEntry, Channel);
        if (Tag == null) throw new InvalidOperationException("No release selected.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancelToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(30));
        await UpdateDownload.CopyAsync(client, _routes, prefix => AssetUrl(prefix, Tag, releaseEntry.FileName),
            releaseEntry.Size, localFile, progress, timeout.Token).ConfigureAwait(false);
    }
}

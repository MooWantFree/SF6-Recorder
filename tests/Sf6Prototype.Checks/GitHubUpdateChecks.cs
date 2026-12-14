using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Sf6Prototype;
using Velopack;
using Velopack.Locators;
using Velopack.Logging;

public static class GitHubUpdateChecks
{
    public static async Task<int> Run()
    {
        var count=0;
        void Check(bool ok,string message) {if(!ok)throw new Exception(message);count++;}
        var root=Path.Combine(Environment.CurrentDirectory,".local","checks","updates-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var payload=Encoding.UTF8.GetBytes("a fake update payload");
        var hash=Convert.ToHexString(SHA256.HashData(payload));
        string Feed(string version="0.0.3",string id=GitHubUpdates.PackageId,string? file=null,string? sha=null,
            string channel=GitHubUpdates.SelfContainedChannel) =>
            JsonSerializer.Serialize(new {Assets=new[]{new {PackageId=id,Version=version,Type="Full",
                FileName=file ?? $"SF6Recorder-{version}{(channel==GitHubUpdates.SelfContainedChannel ? "" : "-"+channel)}-full.nupkg",SHA256=sha??hash,Size=payload.Length}}});
        TestVelopackLocator Locator(string current="0.0.2",string? channel=GitHubUpdates.SelfContainedChannel)
        {
            var directory=Path.Combine(root,Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);
            return new(GitHubUpdates.PackageId,current,directory,Path.Combine(directory,"current"),directory,Path.Combine(directory,"Update.exe"),channel);
        }
        var requests=new List<Uri>();
        HttpClient Client(string feed,HttpStatusCode feedStatus=HttpStatusCode.OK,bool headUnsupported=false) => new(new ReplyHandler((request,_)=>
        {
            requests.Add(request.RequestUri!);
            Check(request.RequestUri!.Host=="github.com" && request.Headers.Authorization==null,"Release checks and downloads never use REST API or account credentials");
            if(request.RequestUri.AbsolutePath.EndsWith("/latest"))
            {
                if(headUnsupported && request.Method==HttpMethod.Head) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.MethodNotAllowed));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {RequestMessage=new(HttpMethod.Get,GitHubUpdates.RepositoryUrl+"/releases/tag/v0.0.3")});
            }
            if(request.RequestUri.AbsolutePath.EndsWith(".json"))
                return Task.FromResult(new HttpResponseMessage(feedStatus) {Content=new StringContent(feed)});
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {Content=new ByteArrayContent(payload)});
        }));
        foreach(var (version,current,expected) in new[]{("0.0.3","0.0.2",UpdateStatus.Available),("0.0.2","0.0.2",UpdateStatus.UpToDate),("0.0.9","0.0.10",UpdateStatus.UpToDate),("1.0.0","0.0.2",UpdateStatus.Available)})
        {
            using var client=Client(Feed(version));
            var result=await GitHubUpdates.CheckAsync(client,Locator(current),CancellationToken.None);
            Check(result.Status==expected,"Velopack compares numeric installed and feed versions");
        }
        using(var client=Client(Feed(),headUnsupported:true))
            Check((await GitHubUpdates.CheckAsync(client,Locator(),CancellationToken.None)).Status==UpdateStatus.Available,"HEAD fallback reads GET response headers");
        using(var client=Client("",HttpStatusCode.NotFound))
            Check((await GitHubUpdates.CheckAsync(client,Locator(),CancellationToken.None)).Status==UpdateStatus.NoRelease,"Old GitHub releases without update assets do not advertise an installable update");
        foreach(var bad in new[]{"{","{}",Feed(id:"AnotherApp"),Feed(file:"../danger-full.nupkg"),Feed(sha:"invalid"),Feed(version:"0.0.3-beta")})
        {
            using var client=Client(bad);
            try {await GitHubUpdates.CheckAsync(client,Locator(),CancellationToken.None);throw new Exception("Invalid feed accepted");}
            catch(Exception ex) when(ex is JsonException or InvalidDataException) {count++;}
        }
        using(var client=Client(Feed(),HttpStatusCode.TooManyRequests))
        {
            try {await GitHubUpdates.CheckAsync(client,Locator(),CancellationToken.None,new() {UpdateSource=UpdateSource.GitHub});throw new Exception("HTTP failure accepted");}
            catch(HttpRequestException ex) {Check(ex.StatusCode==HttpStatusCode.TooManyRequests,"Transport errors are not no-update results");}
        }
        using(var client=Client(Feed()))
        {
            var locator=Locator();var result=await GitHubUpdates.CheckAsync(client,locator,CancellationToken.None);var release=result.Release!;
            Check(release.Page.AbsoluteUri.EndsWith("/tag/v0.0.3"),"Release page identifies the checked tag");
            requests.Clear();
            var source=new GitHubReleaseSource(client,CancellationToken.None,release.Tag);
            var file=Path.Combine(locator.PackagesDir!,release.Package.TargetFullRelease.FileName);
            await source.DownloadReleaseEntry(new NullVelopackLogger(),release.Package.TargetFullRelease,file,_=>{});
            Check(requests.Count==1 && requests[0].AbsolutePath.Contains("/download/v0.0.3/"),"Downloads remain pinned and never ask Latest again");
            await GitHubUpdates.VerifyAsync(release,locator,CancellationToken.None);count++;
            File.WriteAllBytes(file,Encoding.UTF8.GetBytes("tampered cached file"));
            try {await GitHubUpdates.VerifyAsync(release,locator,CancellationToken.None);throw new Exception("Corrupt cache accepted");}
            catch(InvalidDataException) {count++;}
            requests.Clear();
            await GitHubUpdates.DownloadAsync(client,release,locator,new Progress<int>(),CancellationToken.None);
            Check(File.ReadAllBytes(file).SequenceEqual(payload) && requests.Count==1,
                "Velopack downloads a replacement for a corrupt cached package instead of getting stuck on retry");
        }
        using(var cancel=new CancellationTokenSource())
        using(var client=new HttpClient(new ReplyHandler(async (_,token)=>{cancel.Cancel();await Task.Delay(Timeout.Infinite,token);return new(HttpStatusCode.OK);})))
        {
            try {await GitHubUpdates.CheckAsync(client,Locator(),cancel.Token);throw new Exception("Cancellation ignored");}
            catch(OperationCanceledException) {count++;}
        }
        foreach(var channel in new[]{GitHubUpdates.SelfContainedChannel,GitHubUpdates.FrameworkDependentChannel})
        {
            requests.Clear();
            using var client=Client(Feed(channel:channel));
            var locator=Locator(channel:channel);
            var result=await GitHubUpdates.CheckAsync(client,locator,CancellationToken.None);
            var release=result.Release!;
            Check(result.Status==UpdateStatus.Available && release.Channel==channel && requests.Count==2 &&
                requests[1].AbsolutePath.EndsWith($"/releases.{channel}.json"),
                "The installed Velopack channel alone selects its update feed without a runtime probe or preference");
            requests.Clear();
            await GitHubUpdates.DownloadAsync(client,release,locator,new Progress<int>(),CancellationToken.None);
            var packagePath=Path.Combine(locator.PackagesDir!,release.Package.TargetFullRelease.FileName);
            Check(requests.Count==1 && requests[0].AbsolutePath.EndsWith("/download/v0.0.3/"+release.Package.TargetFullRelease.FileName) &&
                File.ReadAllBytes(packagePath).SequenceEqual(payload),"Both channels download only their own package, pinned to the checked tag");
            requests.Clear();
            await GitHubUpdates.DownloadAsync(client,release,locator,new Progress<int>(),CancellationToken.None);
            Check(requests.Count==0,"A verified cached update is reused within its original channel");
            var other=channel==GitHubUpdates.SelfContainedChannel ? GitHubUpdates.FrameworkDependentChannel : GitHubUpdates.SelfContainedChannel;
            try {await GitHubUpdates.DownloadAsync(client,release with {Channel=other},locator,new Progress<int>(),CancellationToken.None);throw new Exception("Cross-channel download accepted");}
            catch(InvalidDataException) {count++;}
            try {await GitHubUpdates.VerifyAsync(release,Locator(channel:other),CancellationToken.None);throw new Exception("Cross-channel apply accepted");}
            catch(InvalidDataException) {count++;}
            Check(requests.Count==0 && File.ReadAllBytes(packagePath).SequenceEqual(payload),"A mismatched channel cannot download or remove another channel's cached package");
            using(var wrongFeed=Client(Feed(channel:other)))
            {
                try {await GitHubUpdates.CheckAsync(wrongFeed,locator,CancellationToken.None);throw new Exception("Cross-channel feed accepted");}
                catch(InvalidDataException) {count++;}
            }
            requests.Clear();
            using(var missingFeed=Client("",HttpStatusCode.NotFound))
                Check((await GitHubUpdates.CheckAsync(missingFeed,locator,CancellationToken.None)).Status==UpdateStatus.NoRelease && requests.Count==2 &&
                    requests[1].AbsolutePath.EndsWith($"/releases.{channel}.json"),"A missing channel never falls back to the other runtime variant");
            using(var sameVersion=Client(Feed("0.0.2",channel:channel)))
                Check((await GitHubUpdates.CheckAsync(sameVersion,locator,CancellationToken.None)).Status==UpdateStatus.UpToDate,
                    "Channel selection does not enable lateral installs or version downgrades");
        }
        requests.Clear();
        using(var client=Client(Feed()))
            Check((await GitHubUpdates.CheckAsync(client,Locator(channel:null),CancellationToken.None)).Release?.Channel==GitHubUpdates.SelfContainedChannel,
                "Legacy manifests without a channel retain Velopack's Windows default");
        requests.Clear();
        using(var client=Client(Feed()))
        {
            try {await GitHubUpdates.CheckAsync(client,Locator(channel:"unknown"),CancellationToken.None);throw new Exception("Unknown channel accepted");}
            catch(InvalidDataException) {Check(requests.Count==0,"Unsupported installation channels fail before requesting an update feed");}
        }
        foreach (var mode in new[]{UpdateSource.Automatic, UpdateSource.Mirrors})
        foreach (var (installed,fast,slow) in new[]{("0.0.9","0.0.9","0.0.10"),("0.0.8","0.0.9","0.0.10"),("0.0.9","0.0.10","0.0.9")})
        {
            var settings = new ConnectionSettings { UpdateSource=mode, UpdateMirrors="fast.test\nslow.test" };
            var confirmed = false;
            using var client = new HttpClient(new ReplyHandler(async (request,ct) =>
            {
                var uri = request.RequestUri!;
                if (uri.Host == "github.com") throw new HttpRequestException("Offline");
                if (uri.AbsolutePath.Contains("/latest/"))
                {
                    if (uri.Host == "slow.test") await Task.Delay(50,ct);
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content=new StringContent(Feed(uri.Host=="fast.test" ? fast : slow)) };
                }
                confirmed = uri.Host == (fast=="0.0.10" ? "slow.test" : "fast.test") &&
                    uri.AbsolutePath.EndsWith("/download/v0.0.10/releases.win.json");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content=new StringContent(Feed("0.0.10")) };
            }));
            var result = await GitHubUpdates.CheckAsync(client,Locator(installed),CancellationToken.None,settings);
            Check(result.Release?.Tag=="v0.0.10" && confirmed,
                $"{mode}: select the newest numeric version and independently confirm it (installed {installed}, fast {fast}, slow {slow})");
        }
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
        {
            var mirrorStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var client = new HttpClient(new ReplyHandler(async (request,ct) =>
            {
                var uri = request.RequestUri!;
                if (uri.Host == "github.com" && uri.AbsolutePath.EndsWith("/latest"))
                {
                    await mirrorStarted.Task.WaitAsync(ct);
                    await Task.Delay(50,ct);
                    return new HttpResponseMessage(HttpStatusCode.OK) {
                        RequestMessage=new(HttpMethod.Get,GitHubUpdates.RepositoryUrl+"/releases/tag/v0.0.10") };
                }
                if (uri.Host=="mirror.test") mirrorStarted.TrySetResult();
                return new HttpResponseMessage(HttpStatusCode.OK) {
                    Content=new StringContent(Feed(uri.Host=="mirror.test" ? "0.0.9" : "0.0.10")) };
            }));
            var result = await GitHubUpdates.CheckAsync(client,Locator("0.0.9"),timeout.Token,
                new() {UpdateSource=UpdateSource.Automatic, UpdateMirrors="mirror.test"});
            Check(result.Release?.Tag=="v0.0.10","A delayed GitHub response can supersede a stale mirror after fallback starts");
        }
        using (var cancel = new CancellationTokenSource())
        {
            var check = UpdateRace.SelectAsync(["fast","slow"],false,async (route,ct) =>
            {
                if (route=="slow") await Task.Delay(Timeout.Infinite,ct);
                return 1;
            },cancel.Token,checking:true,compare:static (a,b)=>a.CompareTo(b));
            cancel.Cancel();
            try { await check; throw new Exception("A cached feed masked caller cancellation"); }
            catch (OperationCanceledException) { count++; }
        }
        foreach (var mode in new[]{UpdateSource.Automatic, UpdateSource.Mirrors})
        foreach (var channel in new[]{GitHubUpdates.SelfContainedChannel, GitHubUpdates.FrameworkDependentChannel})
        {
            var settings = new ConnectionSettings {UpdateSource=mode, UpdateMirrors="slow.test\nfast.test/prefix\nother.test"};
            var locator = Locator(channel:channel);
            var urls = new System.Collections.Concurrent.ConcurrentQueue<Uri>();
            var cancelled = 0;
            using var client = new HttpClient(new ReplyHandler(async (request,ct) =>
            {
                var uri = request.RequestUri!;
                urls.Enqueue(uri);
                if (uri.Host == "github.com") throw new HttpRequestException("Offline");
                if (uri.Host == "slow.test")
                {
                    try { await Task.Delay(Timeout.Infinite,ct); }
                    finally { Interlocked.Increment(ref cancelled); }
                }
                if (uri.Host == "other.test" && !uri.AbsolutePath.Contains("/download/v0.0.3/releases."))
                    throw new HttpRequestException("No response");
                return new HttpResponseMessage(HttpStatusCode.OK) {Content=uri.AbsolutePath.EndsWith(".json")
                    ? new StringContent(Feed(channel:channel)) : new ByteArrayContent(payload)};
            }));
            var result = await GitHubUpdates.CheckAsync(client,locator,CancellationToken.None,settings);
            var release = result.Release!;
            Check(release.Tag == "v0.0.3" && release.Page.AbsoluteUri == GitHubUpdates.RepositoryUrl+"/releases/tag/v0.0.3" &&
                urls.Any(u=>u.AbsoluteUri == $"https://fast.test/prefix/{GitHubUpdates.RepositoryUrl}/releases/latest/download/releases.{channel}.json") &&
                urls.Any(u=>u.Host == "other.test" && u.AbsolutePath.EndsWith($"/download/v0.0.3/releases.{channel}.json")),
                "A valid mirror feed is independently checked at the pinned version even when another mirror stalls");
            await GitHubUpdates.DownloadAsync(client,release,locator,new Progress<int>(),CancellationToken.None,settings);
            Check(urls.Any(u=>u.Host == "fast.test" && u.AbsolutePath.EndsWith("/download/v0.0.3/"+release.Package.TargetFullRelease.FileName)) &&
                cancelled == 3 && urls.Any(u=>u.Host=="github.com") == (mode == UpdateSource.Automatic),
                "Only automatic mode tries GitHub, and losing mirrors stop after feed, confirmation and download");
        }
        using (var client = new HttpClient(new ReplyHandler((request,_) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
            Content = new StringContent(request.RequestUri!.AbsolutePath.Contains("/latest/") ? Feed() : Feed(sha:new string('0',64))) }))))
        {
            try { await GitHubUpdates.CheckAsync(client,Locator(),CancellationToken.None,new() {UpdateSource=UpdateSource.Mirrors});
                throw new Exception("Disagreeing mirror checksums were accepted"); }
            catch (InvalidDataException) { count++; }
        }
        using (var client = new HttpClient(new MirrorRedirectHandler(new ReplyHandler((request,_) =>
        {
            var url=request.RequestUri!;
            Check(url.Host=="mirror.test","Mirror redirects never reach GitHub");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect) {
                Headers = { Location = url.AbsolutePath=="/start" ? new Uri("/tag",UriKind.Relative) : new Uri(GitHubUpdates.RepositoryUrl) } });
        }))))
        {
            try { await client.GetAsync("https://mirror.test/start"); throw new Exception("Offsite redirect accepted"); }
            catch(HttpRequestException) { count++; }
        }
        const int blockSize=1024*1024;
        var data=RandomNumberGenerator.GetBytes(blockSize+1234);
        var resumed=false;
        using (var client = new HttpClient(new ReplyHandler((request,_) =>
        {
            if (request.RequestUri!.Host=="github.com")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content=new StreamContent(new MemoryStream(data[..blockSize])) { Headers={ ContentLength=data.Length } } });
            resumed=request.Headers.Range?.Ranges.Single().From==blockSize;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) {
                Content=new ByteArrayContent(data[blockSize..]) {Headers={ContentRange=new(blockSize,data.Length-1,data.Length)}} });
        })))
        {
            var path=Path.Combine(root,"resumed.bin");
            await UpdateDownload.CopyAsync(client,["","https://mirror.test/"],p=>new Uri(p+GitHubUpdates.RepositoryUrl),data.Length,path,_=>{},CancellationToken.None);
            Check(resumed && File.ReadAllBytes(path).SequenceEqual(data),"An interrupted stream resumes at the last complete block without duplicated bytes");
        }
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
        {
            var slowCancelled=false;
            var result=await UpdateRace.SelectAsync(["","mirror"],true,async (route,ct)=>
            {
                if (route == "")
                {
                    try { await Task.Delay(Timeout.Infinite,ct); }
                    finally { slowCancelled=true; }
                }
                return route;
            },timeout.Token);
            Check(slowCancelled && result.Prefix=="mirror","A stalled connection gives way to a responding mirror before the overall timeout");
        }
        var portable=Path.Combine(root,"portable");var currentDir=Path.Combine(portable,"current");
        Check(DataPaths.Resolve(currentDir,updateRoot:portable)==Path.Combine(portable,"Data"),"Packaged apps retain Data outside the replaced current directory");
        Check(DataPaths.Resolve(currentDir,Path.Combine(root,"explicit"),portable)==Path.Combine(root,"explicit"),"Restart and capture data overrides survive packaged layout");
        using(var handler=new ConnectionSettings {UseProxy=true,ProxyAddress="http://127.0.0.1:12345"}.CreateHandler())
            Check(handler.UseProxy && handler.Proxy!.GetProxy(new Uri(GitHubUpdates.RepositoryUrl))!.Port==12345 && !handler.UseCookies,"Update transport uses the selected proxy without game cookies");
        using(var handler=new ConnectionSettings {UseProxy=false}.CreateHandler()) Check(!handler.UseProxy,"Disabling the proxy uses direct requests");
        return count;
    }
    private sealed class ReplyHandler(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> reply):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)=>reply(request,cancellationToken);
    }
}

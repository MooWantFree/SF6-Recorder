using Sf6Prototype;

public static class RankQueryChecks
{
    public static async Task<int> Run()
    {
        var count=0;
        void Check(bool condition,string message) { if(!condition) throw new Exception(message); count++; }
        async Task Fails<T>(Func<Task> operation,string message) where T:Exception
        {
            try { await operation(); } catch(T) { count++; return; }
            throw new Exception(message);
        }
        const string owner="3396336472";
        var source=new FakeSource();
        var session=new RankQuerySession(source,owner);
        var token=CancellationToken.None;
        var profile=await session.LoadProfileAsync(token);
        Check(ReferenceEquals(profile,await session.LoadProfileAsync(token)) && source.ProfileCalls==1,"A window reuses its player profile and season list");
        var current=await session.GetAsync(new(14),token);
        Check(current.Characters.Single().Lp==25000 && source.Calls.Count==0,"Current-season ranks reuse the initial profile without another request");

        var highest=await session.GetAsync(new(-1),token);
        Check(source.Calls.Single()==(owner,new RankQuery(-1)) && highest.Characters.Single() is {Lp:26000,Mr:null,MasterLeague:null,MasterRatingRanking:null},"All-time highest LP uses one special query and does not present unrelated MR values");
        Check(ReferenceEquals(highest,await session.GetAsync(new(-1),token)),"Returning to highest LP reuses the result and its original fetch timestamp");
        var eleven=await session.GetAsync(new(11),token);
        await session.GetAsync(new(12),token);
        Check(ReferenceEquals(eleven,await session.GetAsync(new(11),token)) && source.Calls.Count(c=>c.Query==new RankQuery(11))==1,"Season 11 to 12 to 11 fetches season 11 only once");
        var peak=await session.GetAsync(new(11,true),token);
        Check(!ReferenceEquals(peak,eleven) && peak.Characters.Single().Mr==1800 && source.Calls.Count(c=>c.Query.Season==11)==2,"Season standings and peak MR have separate cache entries");
        await session.GetAsync(new(11,true),token);
        Check(source.Calls.Count(c=>c.Query==new RankQuery(11,true))==1,"Peak MR is cached too");

        source.Response=_=>"{\"response\":{\"character_league_infos\":[]}}";
        var empty=await session.GetAsync(new(10),token);
        Check(empty.Characters.Count==0 && ReferenceEquals(empty,await session.GetAsync(new(10),token)),"Successful empty seasons are cached without repeat requests");
        source.Response=_=>throw new HttpRequestException("offline");
        await Fails<HttpRequestException>(()=>session.GetAsync(new(9),token),"Network failures must propagate");
        source.Response=_=>"{}";
        await Fails<InvalidDataException>(()=>session.GetAsync(new(9),token),"Invalid responses must not be accepted as empty seasons");
        source.Response=_=>SeasonJson;
        await session.GetAsync(new(9),token);
        Check(source.Calls.Count(c=>c.Query==new RankQuery(9))==3,"Failed network and parsing attempts do not poison the cache");

        using var cancellation=new CancellationTokenSource();
        source.Response=_=> { cancellation.Cancel(); return SeasonJson; };
        await Fails<OperationCanceledException>(()=>session.GetAsync(new(8),cancellation.Token),"Cancellation after a response must not cache it");
        source.Response=_=>SeasonJson;
        await session.GetAsync(new(8),token);
        Check(source.Calls.Count(c=>c.Query==new RankQuery(8))==2,"A cancelled query is fetched again on retry");
        var calls=source.Calls.Count;
        await Fails<OperationCanceledException>(()=>session.GetAsync(new(11),cancellation.Token),"Cancelled windows must not serve cached results");
        Check(source.Calls.Count==calls,"A pre-cancelled query never reaches the network");

        await session.LoadProfileAsync(token,refresh:true);
        Check(source.ProfileCalls==2 && !ReferenceEquals(eleven,await session.GetAsync(new(11),token)),"Explicit refresh reloads the profile and invalidates old season results");
        session.Clear();
        Check(session.Profile==null && !ReferenceEquals(highest,await session.GetAsync(new(-1),token)),"Closing the window clears both profile and query results");
        var anotherWindow=new RankQuerySession(source,owner);
        var before=source.Calls.Count;
        await anotherWindow.GetAsync(new(-1),token);
        Check(source.Calls.Count==before+1,"Opening another window starts with a fresh cache");
        var otherPlayer=new RankQuerySession(source,"1234567890");
        await otherPlayer.GetAsync(new(-1),token);
        Check(source.Calls.Last().Owner=="1234567890","Queries remain isolated by the window's player identity");
        await Fails<InvalidDataException>(()=>otherPlayer.LoadProfileAsync(token),"A mismatched player profile must be rejected");
        Check(otherPlayer.Profile==null,"Rejected profiles do not populate the window cache");

        before=source.Calls.Count;
        foreach(var invalid in new[]{new RankQuery(-2),new RankQuery(-1,true),new RankQuery(0,true)})
            await Fails<ArgumentException>(()=>session.GetAsync(invalid,token),"Unsupported rank filters must be rejected");
        Check(source.Calls.Count==before,"Invalid filters never trigger requests");
        await session.GetAsync(new(0),token);
        Check(source.Calls.Last().Query==new RankQuery(0) && !new RankQuery(0).HighestLp,"Season zero remains a valid LP season, separate from all-time highest");

        var directory=Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory,".local","checks",Guid.NewGuid().ToString("N"))).FullName;
        var store=new BattleStore(Path.Combine(directory,"ranks.sqlite"));
        var remote=new FakeSource();
        RankQuerySession Reopen() => new(remote,owner,new ProfileCache(directory).RankHistory,store);
        var first=Reopen();
        await first.LoadProfileAsync(token);
        var best=await first.GetAsync(new(-1),token);
        var final=await first.GetAsync(new(11),token);
        var finalPeak=await first.GetAsync(new(11,true),token);
        await first.GetAsync(new(14,true),token);
        remote.Response=_=>"{\"response\":{\"character_league_infos\":[]}}";
        await first.GetAsync(new(0),token);
        first.Clear();
        var reopened=Reopen();
        var restored=await reopened.LoadProfileAsync(token);
        Check(restored.CurrentSeason==14 && restored.Characters.Single().Lp==25000 &&
            (await reopened.GetAsync(new(-1),token)).FetchedAt==best.FetchedAt &&
            (await reopened.GetAsync(new(11),token)).FetchedAt==final.FetchedAt &&
            (await reopened.GetAsync(new(11,true),token)).FetchedAt==finalPeak.FetchedAt &&
            (await reopened.GetAsync(new(0),token)).Characters.Count==0 && remote.ProfileCalls==1 && remote.Calls.Count==5,
            "Profile, all-time LP, completed LP and peak MR, including empty results, survive a new window");
        var isolated=new RankQuerySession(remote,"1234567890",new RankHistoryCache(directory));
        await Fails<InvalidDataException>(()=>isolated.LoadProfileAsync(token),"A disk cache cannot substitute a different player");
        await isolated.GetAsync(new(11),token);
        Check(remote.Calls.Last().Owner=="1234567890","Persisted rank queries are scoped by player");
        remote.Response=_=>SeasonJson.Replace("26000","27000");
        await reopened.LoadProfileAsync(token,refresh:true);
        var fresh=await reopened.GetAsync(new(11),token,refresh:true);
        Check(fresh.Characters.Single().Lp==27000,"Refresh bypasses the disk and memory caches");
        remote.Response=_=>throw new HttpRequestException("offline");
        await Fails<HttpRequestException>(()=>reopened.GetAsync(new(11),token,refresh:true),"Failed manual refresh is reported");
        var offline=Reopen();
        await offline.LoadProfileAsync(token);
        Check((await offline.GetAsync(new(11),token)).Characters.Single().Lp==27000 &&
            (await offline.GetAsync(new(11,true),token)).Characters.Single().Lp==26000,
            "Failed refresh leaves both the previous good result and the other query type intact");

        // Learn a new current season. Previously active results must not become final by accident.
        remote.Profile=ProfileJson.Replace("\"current_season_id\":14","\"current_season_id\":15");
        remote.Response=_=>SeasonJson.Replace("1800","1900");
        var next=Reopen();
        await next.LoadProfileAsync(token,refresh:true);
        before=remote.Calls.Count;
        await next.GetAsync(new(11),token);
        Check(remote.Calls.Count==before && (await next.GetAsync(new(14,true),token)).Characters.Single().Mr==1900 &&
            remote.Calls.Count==before+1,"ACT rollover finalizes the old active snapshot once and leaves completed seasons alone");
        var rankTime=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        store.SavePage([new Battle { OwnerId=owner,ReplayId="new-ranked",Category="rank",PlayedAt=rankTime }]);
        var afterRank=Reopen();
        var profileCalls=remote.ProfileCalls;
        await afterRank.LoadProfileAsync(token);
        before=remote.Calls.Count;
        await afterRank.GetAsync(new(-1),token);
        await afterRank.GetAsync(new(14,true),token);
        Check(remote.ProfileCalls==profileCalls+1 && remote.Calls.Count==before+1 && remote.Calls.Last().Query.HighestLp,
            "New ranked matches invalidate the profile and highest LP, not a completed peak MR snapshot");
        File.WriteAllText(Path.Combine(directory,"RankHistory",owner,"act-11-lp.json"),"{");
        var recovered=Reopen();
        await recovered.LoadProfileAsync(token);
        before=remote.Calls.Count;
        await recovered.GetAsync(new(11),token);
        Check(remote.Calls.Count==before+1,"Corrupt snapshots are replaced by a validated response");
        var profilePath=Path.Combine(directory,"RankHistory",owner,"profile.json");
        var stored=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(profilePath))!;
        stored["FetchedAt"]=DateTimeOffset.UtcNow.AddDays(-2);
        File.WriteAllText(profilePath,stored.ToJsonString());
        remote.Unavailable=true;
        var disconnected=Reopen();
        profileCalls=remote.ProfileCalls;
        before=remote.Calls.Count;
        Check((await disconnected.LoadProfileAsync(token)).CurrentSeason==15 && remote.ProfileCalls==profileCalls+1 &&
            (await disconnected.GetAsync(new(11,true),token)).Characters.Single().Mr==1800 && remote.Calls.Count==before,
            "A stale profile is revalidated daily and previously saved historical rows remain accessible offline");
        remote.Unavailable=false;
        var reconnected=Reopen();
        await reconnected.LoadProfileAsync(token);
        Check(remote.ProfileCalls==profileCalls+2,"Offline fallback never advances the cache timestamp");
        using var stop=new CancellationTokenSource();
        remote.Response=_=>{stop.Cancel();return SeasonJson;};
        await Fails<OperationCanceledException>(()=>reconnected.GetAsync(new(12),stop.Token),"Cancelled downloads must not persist");
        Check(!File.Exists(Path.Combine(directory,"RankHistory",owner,"act-12-lp.json")),"Cancellation leaves no snapshot");
        return count;
    }

    private const string SeasonJson="""
        {"response":{"character_league_infos":[{"character_id":1,"character_name":"RYU","league_info":
        {"league_point":26000,"league_rank":36,"master_rating":1800,"master_league":42,"master_rating_ranking":800}}]}}
        """;
    private const string ProfileJson="""
        {"pageProps":{"fighter_banner_info":{"personal_info":{"short_id":3396336472,"fighter_id":"Player"}},
        "play":{"current_season_id":14,"season_ids":[14,13,12,11,0],"character_league_infos":[
        {"character_id":1,"character_name":"RYU","league_info":{"league_point":25000,"league_rank":36,"master_rating":1500}}]}}}
        """;
    private sealed class FakeSource:IRankSource
    {
        public List<(string Owner,RankQuery Query)> Calls { get; }=[];
        public int ProfileCalls { get; private set; }
        public string Profile { get; set; }=ProfileJson;
        public bool Unavailable { get; set; }
        public Func<RankQuery,string> Response { get; set; }=_=>SeasonJson;
        public Task<string> FetchPlayAsync(string owner,CancellationToken token)
        { token.ThrowIfCancellationRequested(); ProfileCalls++; if(Unavailable) throw new HttpRequestException("offline"); return Task.FromResult(Profile); }
        public Task<string> FetchSeasonRanksAsync(string owner,int season,bool peakMr,CancellationToken token)
        { token.ThrowIfCancellationRequested(); var query=new RankQuery(season,peakMr); Calls.Add((owner,query)); return Task.FromResult(Response(query)); }
    }
}

using Sf6Prototype;

internal static class PlayStatsChecks
{
    public static int Run()
    {
        int checks = 0;
        void Check(bool ok, string message) { if (!ok) throw new Exception(message); checks++; }
        const string id = "1234567890";
        const string json = """
        {"pageProps":{"access_token":"excluded","fighter_banner_info":{"personal_info":{"short_id":1234567890,"fighter_id":"Demo"}},
         "play":{"current_season_id":14,"season_ids":[14,13],
         "character_league_infos":[{"character_id":1,"character_name":"Raw","league_info":{"league_point":12000}}],
         "character_win_rates":[{"character_id":1,"character_name":"Raw","battle_count":12,"win_count":7},
          {"character_id":2,"battle_count":0,"win_count":0},{"character_id":253,"battle_count":12,"win_count":7}],
         "character_win_rates_by_rival_character":[{"character_id":1,"rival_character_win_rates":[
          {"rival_character_id":253,"battle_count":12,"win_count":7},{"rival_character_id":2,"battle_count":2,"win_count":0},
          {"rival_character_id":3,"battle_count":10,"win_count":7},{"rival_character_id":4,"battle_count":0,"win_count":0}]}],
         "base_info":{"content_play_time_list":[{"content_type":2,"play_time":3612}],"enjoy_total_point":15},
         "character_play_point_infos":[{"character_id":1,"play_point":{"fighting_ground":30,"world_tour":4,"battle_hub":2}}],
         "battle_stats":{"rank_match_play_count":500,"gauge_rate_ca":0.225,"just_parry":0.3}}}}
        """;
        var when = DateTimeOffset.UtcNow;
        var dir = Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory, ".local", "checks", Guid.NewGuid().ToString("N"))).FullName;
        var cache = new ProfileCache(dir);
        cache.SaveStats(id, "{\"props\":" + json + "}", when);
        var stats = cache.Stats(id)!;
        Check(stats.AvailableSeasons.SequenceEqual([14,13]) && (stats with {Seasons=null}).AvailableSeasons.Last()==0,
            "Official seasons are retained and old caches can select earlier ACTs");
        Check(stats.MatchupSeasons.SequenceEqual([-1,14,13]) && (stats with {Seasons=null}).MatchupSeasons.First()==-1,
            "The cumulative matchup filter comes first even on profiles without a cached season list");
        const string matrix = """
        {"response":{"character_win_rates_by_rival_character":[
         {"character_id":1,"character_name":"Raw","rival_character_win_rates":[
          {"rival_character_id":253,"battle_count":6,"win_count":3},{"rival_character_id":2,"battle_count":6,"win_count":3}]},
         {"character_id":253,"rival_character_win_rates":[{"rival_character_id":2,"battle_count":6,"win_count":3},
          {"rival_character_id":253,"battle_count":6,"win_count":3}]}]}}
        """;
        var historical = SeasonMatchups.Parse(matrix,id,13,when);
        cache.SaveMatchups(historical);
        cache.SaveMatchups(historical with { Mode=MatchupMode.Ranked, Overall=new(253,"",4,1) });
        Check(cache.Matchups(id,13,MatchupMode.Ranked)?.Overall.Matches==4 &&
            cache.Matchups(id,13,MatchupMode.Casual)==null && cache.Matchups(id,13)?.Overall.Matches==6,
            "Mode caches do not overwrite the all-mode season snapshot");
        var oldPath=Path.Combine(dir,$"matchups-{id}-13.json");
        var oldData=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(oldPath))!.AsObject();
        oldData.Remove("Mode");
        File.WriteAllText(oldPath,oldData.ToJsonString());
        Check(cache.Matchups(id,13)?.Mode==MatchupMode.All,"Existing all-mode caches remain readable");
        var dbPath=Path.Combine(dir,"freshness.sqlite");
        var store=new BattleStore(dbPath);
        var since=when.AddHours(-1);
        var active=historical with {Act=14,FetchedAt=since};
        var career=active with {Act=SeasonMatchups.AllSeasons};
        var match=new Battle {OwnerId=id,ReplayId="a",Category="rank",PlayedAt=since.ToUnixTimeSeconds()+60};
        store.SavePage([match with {OwnerId="9999999999"},match with {ReplayId="old",PlayedAt=since.ToUnixTimeSeconds()-3600}]);
        Check(!store.MatchupsNeedRefresh(active,14) && !store.MatchupsNeedRefresh(career,14),
            "Another player and older-page backfill cannot invalidate cached matchups");
        store.SavePage([match]);
        var restarted=new BattleStore(dbPath);
        Check(restarted.MatchupsNeedRefresh(active,14) && restarted.MatchupsNeedRefresh(career,14) &&
            restarted.MatchupsNeedRefresh(career with {Mode=MatchupMode.Ranked},14) &&
            !restarted.MatchupsNeedRefresh(active with {Mode=MatchupMode.Casual},14) &&
            !restarted.MatchupsNeedRefresh(active with {Act=13},14),
            "New rankings invalidate only current and cumulative results for all modes and ranked across restarts");
        var after=DateTimeOffset.UtcNow;
        store.SavePage([match with {OpponentLeagueRank=12}]);
        Check(!store.MatchupsNeedRefresh(active with {FetchedAt=after},14),
            "Duplicate and metadata-only updates do not invalidate refreshed results");
        foreach (var (mode,category) in new[] {(MatchupMode.Casual,"casual"),(MatchupMode.BattleHub,"hub"),(MatchupMode.CustomRoom,"custom")})
        {
            var scoped=active with {Mode=mode};
            store.SavePage([match with {ReplayId=category+"-old",Category=category,Season=13}]);
            Check(!store.MatchupsNeedRefresh(scoped,14) && store.MatchupsNeedRefresh(career with {Mode=mode},14),
                "A known previous ACT affects only cumulative results for "+category);
            store.SavePage([match with {ReplayId=category,Category=category,Season=14}]);
            Check(store.MatchupsNeedRefresh(scoped,14),"Current ACT invalidation respects "+category);
        }
        Check(historical.Overall is {Matches:6,Wins:3} && historical.Characters.Single() is {Id:1,Matches:6,Name:"Raw"}
            && historical.Rivals[253].Single().Id==2 && historical.Rivals[1].Length==1,
            "Historical summaries use the all-rivals cell exactly once");
        Check(cache.Matchups(id,13)?.Overall.Wins==3 && cache.Matchups(id,12)==null &&
            cache.Matchups("9999999999",13)==null && cache.Stats(id)?.Overall.Wins==7,
            "A historical cache cannot replace current or other player data");
        try { SeasonMatchups.Parse("{\"response\":{}}",id,0,when); throw new Exception("Invalid response accepted"); }
        catch (InvalidDataException) { checks++; }
        Check(stats.Overall is {Matches:12,Wins:7} && stats.Characters.Single().Name=="Raw" && stats.Act==14,
            "Totals are not double counted and unused characters are excluded");
        Check(stats.Rivals[1].Select(r=>r.Id).SequenceEqual([3,2]) && stats.Rivals[1][1].Rate==0,
            "Rivals exclude the summary and zero matches, but keep zero wins");
        Check(stats.Seconds[2]==3612 && stats.Likes==15 && stats.Points.Single().Total==36 &&
            stats.Metrics["rank_match_play_count"]==500 && stats.Metrics["gauge_rate_ca"]==0.225,
            "Lifetime counts and recent gauge proportions are not derived from ACT results");
        Check(cache.Scores(id)==null && stats.Ranks.Single().Lp==12000 && cache.Stats("2222222222")==null &&
            !File.ReadAllText(Path.Combine(dir,$"play-stats-{id}.json")).Contains("excluded"),
            "Stats refresh is scoped by player, excludes unrelated page fields, and does not settle replays");
        try { cache.SaveStats(id,json.Replace(id,"2222222222"),when); throw new Exception("Mismatched profile accepted"); }
        catch (InvalidDataException) { checks++; }
        cache.SaveScores(id,json.Replace("character_win_rates\"","changed\""),when);
        Check(cache.Scores(id)?.Season==14 && cache.Stats(id)?.FetchedAt==when,"A changed stats schema preserves the last snapshot and still updates scores");
        var empty = PlayStats.Parse(json.Replace("\"battle_count\":12,\"win_count\":7","\"battle_count\":0,\"win_count\":0"),id,when);
        Check(empty.Overall.Rate==null && empty.Characters.Length==0,"An empty ACT has no win rate");
        cache.SaveScores(id,json,when.AddMinutes(1));
        Check(cache.Stats(id)?.FetchedAt==when.AddMinutes(1),"Existing score fetches populate the stats cache");
        var release = new DateTimeOffset(2026,1,8,1,30,0,TimeSpan.Zero);
        Check(OfficialMatchups.LatestMonth(release.AddSeconds(-1))==new DateOnly(2025,11,1) &&
            OfficialMatchups.LatestMonth(release)==new DateOnly(2025,12,1), "Official month rolls over on the second Thursday in UTC");
        int? Tier(int? league, int lp, int? mr=null) => new CharacterRank(1,"",lp,mr,league,null).MatchupTier();
        Check(Tier(1,0)==1 && Tier(5,999)==1 && Tier(6,1000)==2 && Tier(null,18999)==6 && Tier(35,24999)==7 &&
            Tier(36,25000,1850)==8 && Tier(37,25000)==8 && Tier(39,0)==null && Tier(null,-1)==null,
            "Official league groups stars, respects unranked sentinels and includes all Master divisions");
        var chartJson = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { diaData=new { c=new {
            ci_sort=Enumerable.Range(1,8).ToDictionary(t=>t,t=>new { records=new[] {
                new { id=16, values=new[] { new { _oid=21, val="5.072", sf=1 }, new { _oid=16, val="-", sf=0 },
                    new { _oid=4, val="-.---", sf=0 }, new { _oid=1, val=$"{t}.000", sf=0 } } } } })
        } } });
        var chart = OfficialMatchups.Parse(new DateOnly(2026,11,1),chartJson);
        chart.Save(dir);
        var saved=OfficialMatchups.Read(dir,chart.Month)!;
        Check(saved.Month==chart.Month && saved.Find(8,16,21)==new OfficialRate(5072,true) &&
            saved.Find(7,16,1)==new OfficialRate(7000,false) && saved.Find(8,16,1)==new OfficialRate(8000,false),
            "Official cache preserves directional matchup IDs, league and small samples in hundredths of a percent");
        Check(saved.Find(7,16,16)==null && saved.Find(7,16,4)==null && saved.Find(7,21,16)==null,
            "Mirror, missing and unreported rates remain unavailable");
        var earlier=chart.Month.AddMonths(-1);
        (chart with {Month=earlier}).Save(dir);
        Check(OfficialMatchups.Read(dir,earlier)?.Month==earlier && OfficialMatchups.Read(dir,chart.Month)?.Month==chart.Month,
            "Downloading a previous month does not overwrite a newer chart");
        File.Move(Path.Combine(dir,"official-matchups-202610.json"),Path.Combine(dir,"official-matchups.json"));
        File.WriteAllText(Path.Combine(dir,"official-matchups-202611.json"),"{");
        Check(OfficialMatchups.Read(dir,chart.Month)==null && OfficialMatchups.Read(dir,earlier)?.Month==earlier &&
            OfficialMatchups.Read(dir,chart.Month,allowOlder:true)?.Month==earlier,
            "Only auto may fall back to an older chart and legacy data is still available by month");
        return checks;
    }
}

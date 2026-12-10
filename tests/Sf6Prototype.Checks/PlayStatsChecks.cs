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
        return checks;
    }
}

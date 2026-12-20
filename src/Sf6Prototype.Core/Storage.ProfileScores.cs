namespace Sf6Prototype;

public sealed record ProfileScore(long FetchedAt,int Season,CharacterRank Rank);

public sealed partial class BattleStore
{
    // Only a verified ranked head can associate a profile observation with a replay.
    // Keep it separate from the immutable pre-match scores and the replay links.
    public void SaveProfileScores(string owner,CurrentScores scores,IEnumerable<Battle> heads)
    {
        using var db=Open();
        using var tx=db.BeginTransaction();
        var changed=false;
        foreach(var battle in heads.Where(b=>b.OwnerId==owner && b.Category=="rank")
            .GroupBy(b=>b.CharacterId).Select(g=>g.MaxBy(b=>(b.PlayedAt,b.ReplayId))!))
        {
            var point=ScoreCalculator.Point(battle,null,false,scores);
            if(point.ProfileRank is not { Lp: >=0 } rank) continue;
            using var cmd=db.CreateCommand();
            cmd.Transaction=tx;
            cmd.CommandText="""
                INSERT INTO profile_scores(owner_id,replay_id,character_id,fetched_at,season,lp,mr,league_rank,master_league,ranking)
                SELECT owner_id,replay_id,character_id,$at,$season,$lp,$mr,$league,$master,$ranking FROM battles b
                WHERE owner_id=$owner AND replay_id=$id AND category='rank' AND character_id=$cid AND played_at=$time
                  AND NOT EXISTS (SELECT 1 FROM battles n WHERE n.owner_id=b.owner_id AND n.category='rank'
                    AND n.character_id=b.character_id AND n.played_at<=$at
                    AND (n.played_at>b.played_at OR (n.played_at=b.played_at AND n.replay_id>b.replay_id)))
                ON CONFLICT(owner_id,replay_id) DO UPDATE SET fetched_at=excluded.fetched_at,
                  season=excluded.season,lp=excluded.lp,mr=excluded.mr,league_rank=excluded.league_rank,
                  master_league=excluded.master_league,ranking=excluded.ranking
                WHERE excluded.fetched_at>profile_scores.fetched_at AND
                  (excluded.lp IS NOT profile_scores.lp OR excluded.mr IS NOT profile_scores.mr OR excluded.season<>profile_scores.season);
                """;
            Add(cmd,"$owner",owner);Add(cmd,"$id",battle.ReplayId);Add(cmd,"$cid",battle.CharacterId);Add(cmd,"$time",battle.PlayedAt);
            Add(cmd,"$at",scores.FetchedAt.ToUnixTimeSeconds());Add(cmd,"$season",scores.Season);
            Add(cmd,"$lp",rank.Lp);Add(cmd,"$mr",rank.Mr);Add(cmd,"$league",rank.LeagueRank);
            Add(cmd,"$master",rank.MasterLeague);Add(cmd,"$ranking",rank.MasterRatingRanking);
            changed|=cmd.ExecuteNonQuery()>0;
        }
        tx.Commit();
        if(changed) Changed();
    }

    public Dictionary<string,ProfileScore> ProfileScores(string owner)
    {
        using var db=Open();using var cmd=db.CreateCommand();
        cmd.CommandText="""
            SELECT p.replay_id,p.fetched_at,p.season,p.character_id,b.character,p.lp,p.mr,p.league_rank,p.master_league,p.ranking
            FROM profile_scores p JOIN battles b USING(owner_id,replay_id,character_id) WHERE p.owner_id=$owner
            """;
        Add(cmd,"$owner",owner);
        using var reader=cmd.ExecuteReader();
        int? Optional(int i)=>reader.IsDBNull(i) ? null : reader.GetInt32(i);
        var result=new Dictionary<string,ProfileScore>();
        while(reader.Read()) result.Add(reader.GetString(0),new(reader.GetInt64(1),reader.GetInt32(2),
            new(reader.GetInt32(3),reader.GetString(4),reader.GetInt32(5),Optional(6),Optional(7),Optional(8),Optional(9))));
        return result;
    }
}

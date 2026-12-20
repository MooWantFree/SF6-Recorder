namespace Sf6Prototype;

public static class ScoreCalculator
{
    public static List<ScorePoint> Calculate(IEnumerable<Battle> rows, CurrentScores? current = null,
        bool settlementsComplete = true, IReadOnlyDictionary<string,string>? links = null,
        IReadOnlyDictionary<string,ProfileScore>? profiles = null)
    {
        if(!settlementsComplete) return rows.Where(b=>b.Category=="rank").OrderBy(b=>b.PlayedAt).ThenBy(b=>b.ReplayId)
            .Select(b=>new ScorePoint(b.PlayedAt,b.Time,b.Lp,b.Mr,null,null,b.ReplayId)).ToList();
        var result=new List<ScorePoint>();
        foreach(var group in rows.Where(b=>b.Category=="rank").GroupBy(b=>b.CharacterId))
        {
            var ordered=group.OrderBy(b=>b.PlayedAt).ThenBy(b=>b.ReplayId).ToList();
            for(var i=0;i<ordered.Count;i++)
            {
                var b=ordered[i];var next=i+1<ordered.Count ? ordered[i+1] : null;
                var linked=next!=null && (links==null || links.TryGetValue(b.ReplayId,out var id) && id==next.ReplayId);
                result.Add(Point(b,next,linked,current,profiles?.GetValueOrDefault(b.ReplayId)));
            }
        }
        return result.OrderBy(p=>p.PlayedAt).ThenBy(p=>p.ReplayId).ToList();
    }
    internal static ScorePoint Point(Battle b,Battle? next,bool linked,CurrentScores? current,ProfileScore? saved=null)
    {
        if(next!=null && linked) return new(b.PlayedAt,b.Time,b.Lp,b.Mr,LpDelta(b.Lp,next.Lp),
            MrDelta(b,next.Mr,next.Season),b.ReplayId);
        // A later import may reveal a match already played when the profile was read.
        if(saved!=null && (saved.Rank.CharacterId!=b.CharacterId || saved.FetchedAt<=b.PlayedAt ||
            next!=null && saved.FetchedAt>=next.PlayedAt)) saved=null;
        var now=next==null && current!=null && current.FetchedAt.ToUnixTimeSeconds()>b.PlayedAt &&
            (saved==null || current.FetchedAt.ToUnixTimeSeconds()>=saved.FetchedAt)
            ? current.Characters.FirstOrDefault(c=>c.CharacterId==b.CharacterId && c.Lp>=0) : null;
        var rank=now ?? saved?.Rank;
        var lp=LpDelta(b.Lp,rank?.Lp);
        var mr=Plausible(b,MrDelta(b,rank?.Mr,now!=null ? current!.Season : saved?.Season));
        var estimated=lp!=null || mr!=null;
        return new(b.PlayedAt,b.Time,b.Lp,b.Mr,lp,mr,b.ReplayId,estimated) {ProfileRank=estimated ? rank : null};
    }
    private static int? LpDelta(int? before,int? after)
    {
        if(before is not >=0 || after is not >=0) return null;
        var delta=after-before;
        // Official scores are authoritative regardless of the match outcome. Losses of
        // exactly 120 LP are valid; gains have no upper bound.
        return delta < -120 ? null : delta;
    }
    private static int? MrDelta(Battle b, int? nextMr, int? nextSeason) =>
        b.Mr > 0 && nextMr > 0 && b.Season != null && b.Season == nextSeason ? nextMr - b.Mr : null;
    // MR retains its existing outcome check in addition to the season boundary.
    private static int? Plausible(Battle b, int? delta) =>
        delta == null || b.Outcome switch { "胜" => delta > 0, "负" => delta <= 0, _ => true } ? delta : null;
}

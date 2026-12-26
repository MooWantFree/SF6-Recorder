using Sf6Prototype;

public static class ScoreMergeChecks
{
    private const string Owner="1234567890";
    private static readonly Battle A=new() {OwnerId=Owner,PlayerName="Player",ReplayId="A",Category="rank",
        CharacterId=1,Character="RYU",PlayedAt=1000,Lp=25000,Mr=1500,Season=1,MyRounds=2,OpponentRounds=1};
    private static readonly ProfileScore Original=new(1100,1,new(1,"RYU",25040,1505,36,40,800));

    private static void Observe(BattleStore store,ProfileScore profile,Battle? replay=null)
    {
        var battle=replay ?? A;
        store.SavePage([battle]);
        store.SaveProfileScores(Owner,new(DateTimeOffset.FromUnixTimeSeconds(profile.FetchedAt),profile.Season,[profile.Rank]),[battle]);
    }

    private static void Link(BattleStore store,Battle next)
    {
        store.SavePage([next,A]);
        store.SaveRankLinks(Owner,[next,A],new());
    }

    private sealed record Evidence(ProfileScore? Saved,string? Next,ScorePoint Point)
    {
        public override string ToString() =>
            $"at={Saved?.FetchedAt}, season={Saved?.Season}, LP={Saved?.Rank.Lp}, MR={Saved?.Rank.Mr}, next={Next}, " +
            $"estimated={Point.Estimated}, delta=({Point.LpDelta},{Point.MrDelta})";
    }
    private static Evidence Read(string path)
    {
        // A fresh store and no current profile cache expose exactly what survived the merge.
        var store=new BattleStore(path);
        var profiles=store.ProfileScores(Owner);
        var links=store.ScoreLinks(Owner);
        var point=BattleStore.Scores(store.Query(new(Owner)),links:links,profiles:profiles).Single(p=>p.ReplayId=="A");
        return new(profiles.GetValueOrDefault("A"),links.GetValueOrDefault("A"),point);
    }

    public static async Task<int> Run()
    {
        var count=0;
        void Check(bool ok,string message) {if(!ok) throw new Exception(message);count++;}
        var root=Path.Combine(Environment.CurrentDirectory,".local","checks",Guid.NewGuid().ToString("N"));
        async Task<Evidence> Compare(string name,Action<BattleStore> seed,Action<BattleStore> refresh)
        {
            var directory=Path.Combine(root,name);
            var destination=Path.Combine(directory,"import.sqlite");
            var direct=Path.Combine(directory,"refresh.sqlite");
            var source=Path.Combine(directory,"source.sqlite");
            seed(new BattleStore(destination));
            var before=Read(destination);
            DatabaseTransfer.Backup(destination,direct);
            refresh(new BattleStore(direct));
            // Capture the same incoming evidence independently, without the destination's history.
            refresh(new BattleStore(source));
            var refreshed=Read(direct);
            var merge=await DatabaseTransfer.ImportAsync(source,destination,directory);
            var imported=Read(destination);
            Check(imported==refreshed,$"{name} import {imported} differs from refresh {refreshed}");
            var changed=before.Saved!=imported.Saved || before.Next!=imported.Next;
            Check(merge.ScoresUpdated==(changed ? 1 : 0),$"{name} reported the wrong number of updated matches");
            var repeated=await DatabaseTransfer.ImportAsync(source,destination,directory);
            Check(repeated.Added==0 && Read(destination)==imported,$"{name} changed on repeated import");
            Check(repeated.ScoresUpdated==0 && repeated.Summary==Strings.ImportNoScoreOrMatchChanges,
                $"{name} reported a score update on repeated import");
            return imported;
        }

        void Seed(BattleStore store)=>Observe(store,Original);
        var newer=Original with {FetchedAt=1200,Rank=Original.Rank with {Lp=25080,LeagueRank=37,MasterLeague=41,MasterRatingRanking=400}};
        async Task Estimate(string name,ProfileScore candidate,ProfileScore expected,int lp,int? mr,Battle? replay=null)
        {
            var result=await Compare(name,Seed,store=>Observe(store,candidate,replay));
            Check(result.Saved==expected && result.Point is {Estimated:true,Lp:25000,Mr:1500} &&
                result.Point.ProfileRank==expected.Rank && result.Point.LpDelta==lp && result.Point.MrDelta==mr,
                $"{name} selected the wrong snapshot or changed pre-match scores: {result}");
        }
        await Estimate("newer-lp",newer,newer,80,5);
        var mrOnly=Original with {FetchedAt=1200,Rank=Original.Rank with {Mr=1512}};
        await Estimate("newer-mr",mrOnly,mrOnly,40,12);
        var missingMr=mrOnly with {Rank=mrOnly.Rank with {Mr=null}};
        await Estimate("mr-to-null",missingMr,missingMr,40,null);
        var gainedMr=await Compare("null-to-mr",store=>Observe(store,missingMr with {FetchedAt=1100}),store=>Observe(store,mrOnly));
        Check(gainedMr.Saved==mrOnly && gainedMr.Point.MrDelta==12,"A later profile supplies a previously missing MR");
        var season=Original with {FetchedAt=1200,Season=2};
        await Estimate("season-only",season,season,40,null);
        await Estimate("older",newer with {FetchedAt=1099},Original,40,5);
        await Estimate("same-second",newer with {FetchedAt=1100},Original,40,5);
        await Estimate("unchanged-scores",newer with {Rank=newer.Rank with {Lp=25040}},Original,40,5);
        await Estimate("different-pre-lp",newer,Original,40,5,A with {Lp=25001});
        await Estimate("different-pre-mr",newer,Original,40,5,A with {Mr=null});
        await Estimate("different-time",newer,Original,40,5,A with {PlayedAt=1001});
        await Estimate("different-character",newer with {Rank=newer.Rank with {CharacterId=2}},Original,40,5,A with {CharacterId=2});

        var b=A with {ReplayId="B",PlayedAt=1200,Lp=25100,Mr=1515};
        var c=A with {ReplayId="C",PlayedAt=1300,Lp=25200,Mr=1525};
        var combined=Path.Combine(root,"combined.sqlite");
        var incoming=Path.Combine(root,"incoming.sqlite");
        var local=new BattleStore(combined);
        var other=A with {OwnerId="9999999999"};
        local.SavePage([A,other]);
        var sourceStore=new BattleStore(incoming);
        Link(sourceStore,b);
        Observe(sourceStore,Original);
        Observe(sourceStore,newer with {FetchedAt=1250,Rank=newer.Rank with {Lp=25150,Mr=1520}},b);
        sourceStore.SavePage([other]);
        sourceStore.SaveProfileScores(other.OwnerId,new(DateTimeOffset.FromUnixTimeSeconds(1100),1,[Original.Rank]),[other]);
        var mixed=await DatabaseTransfer.ImportAsync(incoming,combined,root);
        Check(mixed is {Added:1,Existing:2,ScoresUpdated:2},
            "Count each existing player/replay once even with a new link and profile, and exclude the new match's score");
        Check(mixed.Summary==Localization.Format(Strings.MatchesAdded,1)+Environment.NewLine+Localization.Format(Strings.ImportScoresUpdated,2),
            "A mixed import reports both new matches and updated scores");

        var across=await Compare("next-at-observation",store=>{Seed(store);store.SavePage([b]);},store=>Observe(store,newer));
        Check(across.Saved==Original && across.Next==null && across.Point is {Estimated:true,LpDelta:40,MrDelta:5},
            "A profile at the next ranked match cannot replace a valid earlier estimate");
        var restored=await Compare("backfilled-between-observations",store=>Observe(store,newer),
            store=>{store.SavePage([b]);Observe(store,Original);});
        Check(restored.Saved==Original && restored.Next==null && restored.Point is {Estimated:true,LpDelta:40,MrDelta:5},
            "An intervening replay invalidates the newer profile and permits recovery of the valid earlier one");
        var unrelated=await Compare("unrelated-matches",store=>
        {
            Seed(store);
            store.SavePage([b with {Category="casual"},b with {ReplayId="other-fighter",CharacterId=2},
                b with {OwnerId="9999999999"}]);
        },store=>Observe(store,newer));
        Check(unrelated.Saved==newer && unrelated.Point.LpDelta==80,
            "Other players, fighters and casual matches cannot invalidate a ranked estimate");

        foreach(var repair in new[]{true,false})
        {
            var result=await Compare(repair ? "repair-link" : "preserve-link",
                store=>{Seed(store);Link(store,repair ? c : b);},store=>Link(store,repair ? b : c));
            Check(result.Next=="B" && result.Point is {Estimated:false,LpDelta:100,MrDelta:15,ProfileRank:null},
                "Only the verified adjacent replay can settle A, regardless of link arrival order");
        }
        var gap=await Compare("unverified-gap",store=>{Observe(store,newer);Link(store,c);},store=>store.SavePage([b]));
        Check(gap.Next!="B" && gap.Point is {Estimated:false,LpDelta:null,MrDelta:null},
            "An unlinked backfill blocks both the old estimate and a settlement across the gap");
        return count;
    }
}

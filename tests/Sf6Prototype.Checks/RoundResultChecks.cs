using System.Text.Json;
using System.Text.Json.Nodes;
using Sf6Prototype;

internal static class RoundResultChecks
{
    public static int Run(string fixture)
    {
        var count=0;void Check(bool value,string message){if(!value)throw new Exception(message);count++;}
        const string owner="3396336472";
        var raw=fixture.Replace("[1,0,1]","[8,0,7]").Replace("[0,1,0]","[0,6,0]");
        var battle=MatchParser.Parse(raw,owner,"rank").Battles.Single();
        Check(battle.RoundResults!.SequenceEqual([8,0,7]) && battle.OpponentRoundResults!.SequenceEqual([0,6,0]) && battle.Score=="2 : 1","The viewed player's ordered round codes and total score are parsed independently");
        var rounds=RoundResult.From(battle);
        Check(rounds.Select(r=>r.Own).SequenceEqual(["Perfect","—","CA"]) && rounds[1].Opponent=="SA" && rounds[1].Label=="2R","Each round exposes the correct side, finish and chronological round number");
        Check(Enumerable.Range(0,9).Select(code=>RoundResult.Symbol(code)).SequenceEqual(["—","V","C","T","D","OD","SA","CA","Perfect"]),"Known result codes retain their individual meanings");
        Check(RoundResult.Symbol(99)=="?" && RoundResult.Kind(99)=="other" && RoundResult.Description(99).Contains("99"),"Unknown result codes are disclosed without inventing a finish");
        var reverse=Favorites.FromPlayer(battle,battle.OpponentId);
        Check(reverse.RoundResults!.SequenceEqual(battle.OpponentRoundResults!) && reverse.OpponentRoundResults!.SequenceEqual(battle.RoundResults),"Favorite perspectives swap both round sequences");
        var missing=MatchParser.Parse(raw.Replace("\"round_results\":[8,0,7],",""),owner,"rank").Battles.Single();
        Check(missing.RoundResults==null && RoundResult.From(missing).Count==3 && RoundResult.From(missing)[0].Own=="?","One missing side stays unknown without concealing the available other side");
        var invalid=MatchParser.Parse(raw.Replace("[8,0,7]","[8,null,7]"),owner,"rank").Battles.Single();
        Check(invalid.RoundResults==null && invalid.MyRounds==null,"Malformed arrays do not produce fabricated counts or partial round sequences");
        var root=Path.Combine(Environment.CurrentDirectory,".local","checks",Guid.NewGuid().ToString("N"));
        var path=Path.Combine(root,"battles.sqlite");var store=new BattleStore(path);
        Check(store.SavePage([battle])==1,"A new replay saves its parsed fields and full source object together");
        Check(store.SavePage([battle])==0,"Reading the same replay again never counts it as a new match");
        var saved=new BattleStore(path).Query(new(owner)).Single();
        Check(saved.RoundResults!.SequenceEqual([8,0,7]) && saved.OpponentRoundResults!.SequenceEqual([0,6,0]) && saved.MyRounds==battle.MyRounds && saved.Lp==battle.Lp,"Round arrays, scores and metadata survive restart");
        store.SavePage([battle with {RoundResults=[1,1],OpponentRoundResults=[]}]);
        saved=store.Query(new(owner)).Single();
        Check(saved.RoundResults!.SequenceEqual([8,0,7]) && saved.OpponentRoundResults!.SequenceEqual([0,6,0]),"Subsequent incomplete or conflicting responses never erase recorded round evidence");
        Check(JsonSerializer.Deserialize<Battle>(JsonSerializer.Serialize(saved))!.RoundResults!.SequenceEqual([8,0,7]),"Round codes serialize as numeric arrays rather than localized labels");
        Check(saved.RawJson!.Value.GetProperty("player2_info").GetProperty("round_results")[0].GetInt32()==8 && !JsonSerializer.Serialize(saved).Contains("must-not-be-exported"),"The complete replay is retained independently from surrounding session metadata");
        var extended=raw.Replace("\"replay_id\":","\"future_field\":{\"values\":[true,null,123],\"label\":\"原文\"},\"replay_id\":");
        Check(store.SavePage(MatchParser.Parse(extended,owner,"rank").Battles)==0,"A new upstream field enriches the existing raw payload without inserting another replay");
        var restored=new BattleStore(path).Query(new(owner)).Single();
        Check(restored.RawJson!.Value.GetProperty("future_field").GetProperty("label").GetString()=="原文" && restored.RawJson.Value.GetProperty("future_field").GetProperty("values")[1].ValueKind==JsonValueKind.Null,"Unknown nested fields, array types and Unicode survive storage and restart");
        Check(Favorites.FromPlayer(restored,restored.OpponentId).RawJson!.Value.GetRawText()==restored.RawJson.Value.GetRawText(),"Changing player perspective never rewrites the original official JSON");
        var page=JsonNode.Parse(fixture)!;
        var replay=page["pageProps"]!["replay_list"]![0]!;
        replay["replay_id"]="RANDOM";
        var one=replay["player1_info"]!;
        var two=replay["player2_info"]!;
        foreach(var side in new[]{one,two})
        {
            side["character_id"]=254;
            side["character_name"]="Random";
        }
        two["playing_character_id"]=1;
        two["playing_character_name"]="RYU";
        Battle ParseRandom()=>MatchParser.Parse(page.ToJsonString(),owner,"rank").Battles.Single();
        Check(ParseRandom().OpponentPick==null,"Missing opponent rolls never use the owner's playing character");
        one["playing_character_id"]=254;
        Check(ParseRandom().OpponentPick==null,"An unresolved random selection stays random");
        one["playing_character_id"]=16;
        one["playing_character_name"]="Juri";
        var random=ParseRandom();
        Check(random.OpponentPick is {Id:16,Name:"Juri"} && random.CharacterId==254 && random.OpponentCharacterId==254 &&
            CharacterObservation.Battles([random]).Ids.Contains(16),"Both original selections survive while the actual opponent is discoverable");
        Check((random with {OpponentId="unknown"}).OpponentPick==null && (random with {OpponentCharacterId=1}).OpponentPick==null,
            "A different player or explicit character selection cannot receive a random badge");
        var filter=new BattleFilter(owner,OpponentCharacter:"Random");
        store.SavePage([random with {RawJson=null}]);
        Check(store.QuerySummaries(filter).Single().OpponentPick==null,"Legacy random results without replay data remain readable");
        Check(store.SavePage([random])==0 && store.QuerySummaries(filter).Single().OpponentPick==random.OpponentPick,
            "Adding missing replay data refreshes the cached pick without counting another match");
        store.AddTag(owner,random.ReplayId,"Random");
        var reopened=new BattleStore(path);
        var view=reopened.ReadView(filter);
        var favorite=reopened.FavoriteRecords(true).Single().Battle;
        Check(new[]{reopened.QuerySummaries(filter).Single(),view[0],view.Find([random.ReplayId]).Single(),favorite}
            .All(b=>b.RawJson==null && b.OpponentPick==random.OpponentPick && b.OpponentCharacter=="Random"),
            "All lightweight reads recover the pick from archived JSON and retain the original filter");
        Check(Favorites.FromPlayer(favorite,random.OpponentId).OpponentPick is {Id:1,Name:"RYU"},
            "Reversed favorites resolve player two even when the original UID includes a decimal point");
        var archive=new CfnArchive(root);
        File.WriteAllText(Path.Combine(root,"settings.json"),"""{"proxy":"private"}""");
        File.WriteAllText(Path.Combine(root,"play-stats-"+owner+".json"),"""{"career":42}""");
        File.WriteAllText(Path.Combine(root,"official-matchups-202610.json"),"""{"chart":1}""");
        File.WriteAllText(Path.Combine(root,"official-matchups-202609.json"),"broken");
        archive.SeedExisting();
        File.WriteAllText(Path.Combine(root,"play-stats-"+owner+".json"),"{}");
        archive.SeedExisting();
        Check(archive.History("legacy-cache",owner).Single().Json.Contains("42") &&
            archive.History("legacy-cache","").Single().Variant=="official-matchups-202610.json",
            "Initial cache preservation is idempotent and excludes unrelated files and broken JSON");
        Check(archive.History("legacy-replay",owner,random.ReplayId).Single().Json.Contains("playing_character_id"),
            "The initial archive includes historical raw replays");
        return count;
    }
}

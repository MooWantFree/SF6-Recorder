using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Sf6Prototype;
using Localization = Sf6Prototype.Localization;

internal static class LocalizationChecks
{
    public static int Run()
    {
        var count=0;
        void Check(bool ok,string message) {if(!ok) throw new Exception(message);count++;}
        var root=Path.Combine(Environment.CurrentDirectory,".local","checks",Guid.NewGuid().ToString("N"));
        var store=new BattleStore(Path.Combine(root,"language.sqlite"));
        const string owner="1234567890";
        var battle=new Battle {OwnerId=owner,OpponentId="9999999999",Opponent="Player",PlayerName="Player",ReplayId="LOCALIZED",Category="rank",CharacterId=1,Character="RYU",OpponentCharacter="CHUN-LI",Lp=25000,Mr=1500,MyRounds=2,OpponentRounds=0,PlayedAt=DateRanges.Epoch(new DateTime(2026,1,2))!.Value};
        store.SavePage([battle,battle with {ReplayId="LOSS",MyRounds=0,OpponentRounds=2,PlayedAt=battle.PlayedAt-60}]);
        store.AddTag(owner,battle.ReplayId,"我的タグ");
        File.WriteAllText(Path.Combine(root,"character-names.json"),System.Text.Json.JsonSerializer.Serialize(new CharacterNameCatalog(1,
            [new(1,"ryu",new(){["en"]="RYU",["zh-Hans"]="隆",["zh-Hant"]="隆",["ja"]="リュウ"})])));
        var archive=new Archive(store,new ProfileCache(root));archive.Load(owner);
        var random=battle with {OpponentCharacterId=254,OpponentCharacter="Random",RawJson=System.Text.Json.JsonSerializer.SerializeToElement(new {
            player2_info=new {player=new {short_id=battle.OpponentId},character_id=254,playing_character_id=1,playing_character_name="RYU"}
        })};
        archive.Profiles.SaveStats(owner, """
            {"pageProps":{"fighter_banner_info":{"personal_info":{"short_id":"1234567890"}},
            "play":{"current_season_id":14,"season_ids":[14,13,0],"character_league_infos":[
              {"character_id":1,"league_info":{"league_point":12000}}],
            "battle_stats":{"gauge_rate_drive_guard":0.7499,"gauge_rate_drive_impact":0.25,"gauge_rate_drive_arts":0,
                "gauge_rate_sa_lv1":0,"gauge_rate_sa_lv2":0,"gauge_rate_sa_lv3":1,"gauge_rate_ca":0,
                "drive_reversal":0.1,"drive_parry":0.2,"throw_drive_parry":0.3,"received_throw_drive_parry":0.4,"just_parry":0.5,
                "drive_impact":0.6,"punish_counter":0.7,"drive_impact_to_drive_impact":0.8,"received_drive_impact":0.9,
                "received_punish_counter":1,"received_drive_impact_to_drive_impact":1.1,"stun":1.2,"received_stun":1.3,
                "throw_count":1.4,"received_throw_count":1.5,"throw_tech":1.6,"corner_time":1.7,"cornered_time":1.8,
                "rank_match_play_count":9999,"target_clear_count":8765},
            "character_win_rates":[{"character_id":1,"character_name":"Original","battle_count":20,"win_count":9},
              {"character_id":2,"character_name":"LUKE","battle_count":2,"win_count":1}],
            "character_win_rates_by_rival_character":[{"character_id":1,"rival_character_win_rates":[
              {"rival_character_id":2,"battle_count":12,"win_count":3},{"rival_character_id":3,"battle_count":6,"win_count":5},
              {"rival_character_id":4,"battle_count":2,"win_count":1}]},
              {"character_id":2,"rival_character_win_rates":[{"rival_character_id":4,"battle_count":2,"win_count":1}]}]}}}
            """,DateTimeOffset.UtcNow);
        var stats=new StatsView();
        // Application resource invalidations propagate through registered windows, including hidden ones.
        var statsHost=new Window { Content=stats };
        var fighters=(ListBox)stats.FindName("Fighters");
        var rivals=(ItemsControl)stats.FindName("Rivals");
        var seasons=(ComboBox)stats.FindName("SeasonPicker");
        var modes=(ComboBox)stats.FindName("ModePicker");
        stats.Reload(archive);
        Check(modes.Items.Count==5 && Equals(modes.SelectedValue,MatchupMode.All),"All modes is selected by default");
        Check(stats.FindName("ByWins")==null && ((ItemsControl)stats.FindName("Summary")).Items.Count==3,
            "Matchups omits the wins column and the corresponding summary");
        int[] Order() => rivals.Items.Cast<object>().Select(item =>
            ((CharacterRecord)item.GetType().GetProperty("Data")!.GetValue(item)!).Id).ToArray();
        void Sort(string name, string arrow, params int[] ids)
        {
            var header=(Button)stats.FindName(name);
            header.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(Order().SequenceEqual(ids) && Equals(header.Tag,arrow),$"{name} sorts numeric values {arrow}");
        }
        Check(fighters.SelectedIndex==1 && Order().SequenceEqual([2,3,4]),"The most played fighter shows all opponents, including small samples");
        var tiers=Enumerable.Range(1,8).Select(_=>new Dictionary<int,Dictionary<int,OfficialRate>>()).ToArray();
        tiers[4][1]=new() { [2]=new(5105,false), [4]=new(4829,true) };
        var chart=new OfficialMatchups(new(2026,11,1),tiers);
        stats.SetOfficial(chart,loading:false);
        var reference=(MatchupReference)stats.FindName("Reference");
        var officialLink=(Button)reference.FindName("OfficialLink");
        var officialLinkIcon=(System.Windows.Shapes.Path)reference.FindName("OfficialLinkIcon");
        Uri? requestedPage=null;
        stats.OfficialPageRequested+=page=>requestedPage=page;
        var monthLabel=(TextBlock)reference.FindName("MonthLabel");
        var tierLabel=(TextBlock)reference.FindName("TierLabel");
        var officialHeader=(Button)stats.FindName("ByOfficial");
        string Official(int row) => (string)rivals.Items[row].GetType().GetProperty("OfficialText")!.GetValue(rivals.Items[row])!;
        string Difference(int row) => (string)rivals.Items[row].GetType().GetProperty("DifferenceText")!.GetValue(rivals.Items[row])!;
        Check(tierLabel.Text=="Gold" && monthLabel.Text=="2026-11" && Official(0)==$"{51.05:F2}%" &&
            Official(1)=="—" && Official(2)==$"{48.29:F2}%*", "Official cells use the selected fighter's league and retain sample warnings");
        Check(Difference(0)==$"-{26.05:F2}%" && Difference(1)=="—" && Difference(2)==$"+{1.71:F2}%",
            "Differences subtract the benchmark from the personal win rate, retaining missing values");
        tiers[7][1]=new() { [2]=new(5000,false) };
        tiers[7][2]=new() { [4]=new(4910,false) };
        var reset=(Button)reference.FindName("Reset");
        reference.Select(null,8);
        Check(tierLabel.Text=="Master" && Equals(officialHeader.Content,Strings.StatsOfficialRate) &&
            Official(0)==$"{50:F2}%" && Difference(0)==$"-{25:F2}%" && reset.Visibility==Visibility.Visible,
            "A manual rank changes the comparison and keeps the reference header");
        fighters.SelectedIndex=2;
        Check(tierLabel.Text=="Master" && Official(0)==$"{49.10:F2}%","A manual rank follows the selection to an unranked fighter");
        fighters.SelectedIndex=0;
        Check(reference.Visibility==Visibility.Collapsed,"An aggregate has no matchup reference picker");
        fighters.SelectedIndex=1;
        DateOnly? requestedMonth=null;
        stats.OfficialRequested+=(month,_)=>requestedMonth=month;
        reference.Select(OfficialMatchups.FirstMonth,reference.Tier);
        Check(requestedMonth==OfficialMatchups.FirstMonth && monthLabel.Text=="2023-06" && tierLabel.Text=="Master" &&
            Official(0)=="—" && Difference(0)=="—", "Switching months keeps the tier and clears stale cells");
        var olderTiers=Enumerable.Range(1,8).Select(_=>new Dictionary<int,Dictionary<int,OfficialRate>>()).ToArray();
        olderTiers[7][1]=new() { [2]=new(4782,false) };
        stats.SetOfficial(new(OfficialMatchups.FirstMonth,olderTiers),loading:false);
        Check(Official(0)==$"{47.82:F2}%" && Difference(0)==$"-{22.82:F2}%" && Order().SequenceEqual([2,3,4]),
            "A historical month updates the reference and difference while preserving personal results");
        ((Button)reference.FindName("AutoTier")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(reference.Month==OfficialMatchups.FirstMonth && tierLabel.Text=="Gold" && Equals(officialHeader.Content,Strings.StatsOfficialRate),
            "Rank can return to auto without changing the selected month");
        reference.Select(reference.Month,8);
        reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        stats.SetOfficial(chart,loading:false);
        Check(requestedMonth==null && reference.Month==null && reference.Tier==null && reset.Visibility==Visibility.Collapsed &&
            tierLabel.Text=="Gold" && Official(0)==$"{51.05:F2}%","Reset restores automatic month and fighter rank");
        Sort("ByDifference","↓",4,2,3);
        Sort("ByDifference","↑",2,4,3);
        Sort("ByOfficial","↓",2,4,3);
        Sort("ByOfficial","↑",4,2,3);
        Sort("ByMatches","↓",2,3,4);
        Sort("ByMatches","↑",4,3,2);
        Sort("ByMatches","↓",2,3,4);
        Sort("ByRate","↓",3,4,2);
        Sort("ByRate","↑",2,4,3);
        Check(seasons.Items.Count==4 && seasons.SelectedIndex==1 && Equals(seasons.SelectedValue,14),
            "The cumulative option precedes the current default ACT and all older ACTs including zero");
        var previous=DateTimeOffset.UtcNow.AddDays(-1);
        archive.Profiles.SaveMatchups(new(owner,13,previous,new(253,"",5,2),[new(1,"Raw",5,2)],
            new() { [1]=[new(2,"Opponent",5,2)] }));
        int requests=0;
        TaskCompletionSource<SeasonMatchups?>? pendingFilter=null;
        stats.MatchupsRequested+=(_,_)=>{requests++;return pendingFilter?.Task ?? Task.FromResult<SeasonMatchups?>(null);};
        var cumulative=new SeasonMatchups(owner,SeasonMatchups.AllSeasons,previous,new(253,"",100,61),[new(1,"Raw",100,61)],
            new() { [1]=[new(4,"Opponent",100,61)] });
        archive.Profiles.SaveMatchups(cumulative);
        archive.Profiles.SaveMatchups(cumulative with {Mode=MatchupMode.Ranked, Rivals=new(){[1]=[new(3,"Opponent",40,23)]}});
        seasons.SelectedIndex=0;
        Check(Equals(seasons.SelectedValue,-1) && stats.FilteredMatchups?.Overall.Matches==100 &&
            Order().SequenceEqual([4]) && requests==0, "The first entry loads the all-season matrix");
        modes.SelectedValue=MatchupMode.Ranked;
        stats.Reload(archive);
        Check(seasons.SelectedIndex==0 && stats.FilteredMatchups is {Act:-1,Mode:MatchupMode.Ranked} &&
            Order().SequenceEqual([3]) && requests==0,"Cumulative matchups keep the selected mode across reloads");
        modes.SelectedValue=MatchupMode.All;
        seasons.SelectedValue=13;
        Check(tierLabel.Text==Strings.StatsSelectTier && Official(0)=="—" && Difference(0)=="—","An earlier ACT cannot borrow the current fighter rank");
        Check(stats.FilteredMatchups?.Act==13 && stats.FetchedAt==previous && rivals.Items.Count==1 && requests==0,
            "Selecting a cached season switches the matrix without a request");
        seasons.SelectedValue=0;
        Check(requests==1 && Equals(seasons.SelectedValue,13) && stats.FilteredMatchups?.Act==13 && rivals.Items.Count==1,
            "An unavailable season restores the prior selection and data");
        seasons.SelectedValue=14;
        Check(stats.FilteredMatchups==null && Order().SequenceEqual([2,4,3]) && requests==1,"Current season restores its matrix and retains sorting");
        var ranked = new SeasonMatchups(owner,14,previous,new(253,"",10,3),[new(1,"Raw",10,3)],
            new() { [1]=[new(3,"Opponent",10,3)] }) {Mode=MatchupMode.Ranked};
        archive.Profiles.SaveMatchups(ranked);
        archive.Profiles.SaveMatchups(ranked with {Act=13,Rivals=new() { [1]=[new(4,"Opponent",10,3)] }});
        modes.SelectedValue=MatchupMode.Ranked;
        Check(tierLabel.Text=="Gold","Current ranked matches retain the official comparison");
        Check(stats.FilteredMatchups is {Act:14,Mode:MatchupMode.Ranked} && Order().SequenceEqual([3]) && requests==1,
            "The current ACT can display just ranked matches");
        seasons.SelectedValue=13;
        Check(stats.FilteredMatchups is {Act:13,Mode:MatchupMode.Ranked} && Order().SequenceEqual([4]) && requests==1,
            "Changing season keeps the selected mode");
        modes.SelectedValue=MatchupMode.Casual;
        Check(requests==2 && Equals(modes.SelectedValue,MatchupMode.Ranked) && Order().SequenceEqual([4]),
            "A failed mode change retains the matching selection and rows");
        modes.SelectedValue=MatchupMode.All;
        Check(stats.FilteredMatchups is {Act:13,Mode:MatchupMode.All} && Order().SequenceEqual([2]),"All modes respects the selected ACT");
        seasons.SelectedValue=14;
        Check(stats.FilteredMatchups==null && Order().SequenceEqual([2,4,3]) && requests==2,"Resetting both filters restores the default data and sorting");
        var sections=(ListBox)stats.FindName("Sections");
        bool Visible(string name)=>((UIElement)stats.FindName(name)).Visibility==Visibility.Visible;
        pendingFilter=new();
        modes.SelectedValue=MatchupMode.Casual;
        Check(Visible("StatsLoading") && !Visible("Matchups") && !Visible("Summary") && !Visible("FilterLoading") &&
            sections.IsEnabled && !modes.IsEnabled && Equals(modes.SelectedValue,MatchupMode.Casual),
            "Only the results are replaced when requesting an uncached filter");
        sections.SelectedIndex=1;
        Check(Visible("Trends") && !Visible("StatsLoading"),"Performance remains available during a matchup request");
        sections.SelectedIndex=2;
        Check(Visible("Columns") && Visible("Summary") && !Visible("StatsLoading"),"Lifetime totals remain available during a matchup request");
        sections.SelectedIndex=0;
        Check(Visible("StatsLoading") && !Visible("Matchups") && requests==3,"Revisiting a pending filter does not repeat the request");
        pendingFilter.SetResult(null);
        stats.Dispatcher.Invoke(()=>{},DispatcherPriority.ContextIdle);
        Check(!Visible("StatsLoading") && Visible("Matchups") && modes.IsEnabled && Equals(modes.SelectedValue,MatchupMode.All) &&
            Order().SequenceEqual([2,4,3]),"A cancelled filter restores the original selection, sort and rows");
        pendingFilter=new();
        modes.SelectedValue=MatchupMode.Ranked;
        var refresh=stats.SelectMatchupsAsync(14,MatchupMode.Ranked,refresh:true);
        Check(!Visible("StatsLoading") && Visible("Matchups") && Order().SequenceEqual([3]),
            "Refreshing an existing filter keeps its rows visible");
        pendingFilter.SetResult(ranked);
        stats.Dispatcher.Invoke(()=>{},DispatcherPriority.ContextIdle);
        Check(refresh.IsCompletedSuccessfully && Visible("Matchups"),"Filtered refresh finishes without leaving placeholders");
        modes.SelectedValue=MatchupMode.All;
        var history=new HistoryView();history.Bind(archive);
        history.Reload(restore:new(){Outcome="胜",Character="RYU",SelectedReplay=battle.ReplayId});
        var longDirectory=@"C:\Games\"+new string('W',120)+@"\bin\";
        var gamePath=longDirectory+"StreetFighter6.exe";
        var acceleratorPath=longDirectory+"加速器.lnk";
        var acceleratorSettings=new SettingsWindow(null!,new ConnectionSettings {
            QuickLaunch=new() {Target=QuickLaunchTarget.Accelerator,AcceleratorPath=acceleratorPath}});
        var selector=(ListBox)acceleratorSettings.FindName("LaunchTargetBox");
        var label=(TextBlock)acceleratorSettings.FindName("LaunchFileLabel");
        var find=(Button)acceleratorSettings.FindName("FindGameButton");
        var steamPath=SteamGame.Find();
        acceleratorSettings.Dispatcher.Invoke(()=>{selector.SelectedValue="Game";},DispatcherPriority.Normal);
        var deadline=DateTime.UtcNow.AddSeconds(10);
        while (!find.IsEnabled && DateTime.UtcNow<deadline)
            acceleratorSettings.Dispatcher.Invoke(()=>{},DispatcherPriority.ContextIdle);
        Check(find.IsEnabled && (steamPath==null ? label.Text==Strings.QuickLaunchNoGame :
            Equals(label.ToolTip,steamPath) && label.Text.EndsWith(Path.GetFileName(steamPath))),
            "Switching from a saved accelerator to SF6 displays the detected installation or the missing-game message without clicking Find");
        var settings=new SettingsWindow(null!,new ConnectionSettings {Language="system",
            QuickLaunch=new() {GamePath=gamePath,AcceleratorPath=acceleratorPath}});
        var language=(ComboBox)settings.FindName("LanguageBox");
        var launchTargets=(ListBox)settings.FindName("LaunchTargetBox");
        settings.ShowCategory((FrameworkElement)settings.FindName("GeneralPage"));
        var save=(Button)settings.FindName("SaveButton");
        var scores=new ScoresView();scores.Bind(archive);scores.Reload();var requested=0;scores.DataRequested+=()=>requested++;
        Check(language.Items.OfType<ComboBoxItem>().Select(i=>i.Tag?.ToString()).SequenceEqual(["system","en","zh-Hans","zh-Hant","ja"]),"Language choices use stable persisted identifiers in the requested order");
        Check(language.Items.OfType<ComboBoxItem>().Skip(1).Select(i=>i.Content?.ToString()).SequenceEqual(["English","简体中文","繁體中文","日本語"]),"Language names stay recognizable in every UI language");
        try
        {
            foreach(var (culture,title,button,result) in new[]{("en","Settings","Save","Win"),("zh-Hans","设置","保存","胜"),("zh-Hant","設定","儲存","勝"),("ja","設定","保存","勝ち")})
            {
                LocalizationWpf.Apply(culture);
                settings.Dispatcher.Invoke(()=>{},DispatcherPriority.ContextIdle);
                history.RefreshLanguage();
                scores.RefreshLanguage();
                Check(settings.Title==title && save.Content?.ToString()==button,"Existing XAML windows update after changing language");
                Check(AutomationProperties.GetName(language)==Strings.LanguageLabel && Strings.LanguageLabel.EndsWith("(Language)"),"The language selector has a localized accessible name and permanent Language hint");
                Check(history.CaptureState() is {Outcome:"胜",Character:"RYU",SelectedReplay:"LOCALIZED"} && history.Filtered.Count==1,"Switching languages preserves the active outcome, character and replay");
                Check(history.Selected?.Result==result && history.Selected.Battle.Character=="RYU" && history.Selected.Tags.Single().Name=="我的タグ","Only presentation labels change; character and custom tag names stay intact");
                var character=culture switch {"ja"=>"リュウ","zh-Hans" or "zh-Hant"=>"隆",_=>"RYU"};
                var randomRow=archive.Row(random);
                var randomLabel=culture switch {"ja"=>"ランダム","zh-Hans"=>"随机","zh-Hant"=>"隨機",_=>"Random"};
                Check(randomRow.HasRandomPick && randomRow.OpponentCharacter==character && randomRow.OtherSide.Character==$"{randomLabel} → {character}" &&
                    new HistoryMatchRow(random,true,archive.Profiles.Names).OpponentCharacter==character,"Random opponent details and history use localized character names");
                randomRow.Update(archive.Row(random with {RawJson=null}));
                Check(!randomRow.HasRandomPick && randomRow.OtherSide.Character==randomLabel,"A recycled row clears the badge when the pick is unavailable");
                Check(history.Selected!.Character==character && ((HistoryView.CharacterChoice)((ComboBox)history.FindName("CharacterFilter")).SelectedItem).Name==character,"Rows and character filters share the official ID-based name mapping");
                Check(((CharacterCard)((ListBox)scores.FindName("CharacterList")).SelectedItem).Name==character && requested==0,"Score cards localize without any data request");
                stats.Reload(archive);
                Check(Equals(seasons.Items[0].GetType().GetProperty("Label")!.GetValue(seasons.Items[0]),Strings.StatsAllSeasons),
                    $"The first season filter is localized in {culture}");
                var prefix=culture switch { "zh-Hans"=>"zh-hans/", "zh-Hant"=>"zh-hant/", "ja"=>"ja-jp/", _=>"" };
                requestedPage=null;
                officialLink.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(requestedPage?.AbsoluteUri==$"https://www.streetfighter.com/6/buckler/{prefix}stats/dia",
                    $"The CFN link targets the localized chart in {culture} ({requestedPage})");
                Check(AutomationProperties.GetName(officialLink)==Strings.StatsOpenOfficial,
                    $"The CFN link has an accessible name in {culture}");
                Check(reference.Month==null && reference.Tier==null,"Opening CFN preserves the automatic filters");
                Check(Equals(officialHeader.Content,Strings.StatsOfficialRate) &&
                    Equals(((Button)reference.FindName("Reset")).ToolTip,Strings.StatsResetReference),
                    $"The reference header and picker labels update in {culture}");
                Check(((TextBlock)stats.FindName("RivalTitle")).Text==Localization.Format(Strings.StatsVs,character) &&
                    Order().SequenceEqual([2,4,3]),$"Stats preserves the character and sorting in {culture}");
                foreach(var section in new[] {1,2,0})
                {
                    ((ListBox)stats.FindName("Sections")).SelectedIndex=section;
                    stats.Measure(new Size(1072,630));stats.Arrange(new Rect(0,0,1072,630));stats.UpdateLayout();
                    Check(stats.DesiredSize.Width<=1072 && stats.DesiredSize.Height<=630,"Stats fits the minimum viewport in "+culture);
                    if(section==0)
                    {
                        Check(officialLink.Foreground==stats.FindResource("Ink") && officialLinkIcon.Stroke==officialLink.Foreground &&
                            officialLinkIcon.Data!=null && officialLinkIcon.IsDescendantOf(officialLink),
                            $"The CFN link and its external icon share the primary text color and click target in {culture}");
                        var firstRow=rivals.ItemContainerGenerator.ContainerFromIndex(0);
                        var rates=Descendants<TextBlock>(firstRow).Where(t=>t.Text==$"{25:F2}%").ToArray();
                        Check(rates.Length==1 && rates[0].Parent is Grid bar && bar.ActualWidth>rates[0].ActualWidth &&
                            rates[0].HorizontalAlignment==HorizontalAlignment.Center &&
                            bar.Children.OfType<Grid>().Any(fill=>fill.ColumnDefinitions.Count==2 &&
                                Math.Abs(fill.ColumnDefinitions[0].ActualWidth-bar.ActualWidth*.25)<1),
                            "The personal win rate appears once, centered over its proportional bar in "+culture);
                        double X(FrameworkElement item,double fraction=0) =>
                            item.TranslatePoint(new Point(item.ActualWidth*fraction,0),stats).X;
                        TextBlock Label(string button) => Descendants<TextBlock>((Button)stats.FindName(button)).Single(t=>t.Name=="SortLabel");
                        var leftHeaders=Descendants<TextBlock>((Border)stats.FindName("FighterHeaderHost")).ToArray();
                        var fighter=Descendants<TextBlock>(fighters.ItemContainerGenerator.ContainerFromIndex(1)).ToArray();
                        var rankRuns=fighter.SelectMany(t=>t.Inlines.OfType<System.Windows.Documents.Run>()).ToArray();
                        Check(rankRuns.Any(r=>r.Text=="Gold IV" && r.Foreground==stats.FindResource("RankGold")) &&
                            rankRuns.Any(r=>r.Text.Contains(" LP") && r.Foreground==stats.FindResource("Ink3")),
                            "Only the fighter rank uses the history rank color in "+culture);
                        IEnumerable<string> VisibleLabels(int index) => Descendants<TextBlock>(fighters.ItemContainerGenerator.ContainerFromIndex(index))
                            .Where(t=>t.Visibility==Visibility.Visible)
                            .Select(t=>string.Concat(t.Inlines.OfType<System.Windows.Documents.Run>().Select(r=>r.Text)));
                        Check(VisibleLabels(2).Contains(ScoreDisplay.NewChallenger) && !VisibleLabels(0).Contains(ScoreDisplay.NewChallenger),
                            "Only individual fighters without a rank show New Challenger without scores in "+culture);
                        bool Centered(TextBlock header, TextBlock cell) => cell.TextAlignment==TextAlignment.Center &&
                            Math.Abs(X(header,.5)-X(cell,.5))<1;
                        Check(leftHeaders.All(t=>t.TextAlignment==TextAlignment.Center) &&
                            Centered(leftHeaders[0],fighter.First(t=>t.Text==character)) &&
                            Centered(leftHeaders[0],fighter.First(t=>t.Text==Localization.Format(Strings.MatchCount,"20"))) &&
                            Centered(leftHeaders[1],fighter.First(t=>t.Text==$"{45:F2}%")) &&
                            Centered(leftHeaders[1],fighter.First(t=>t.Inlines.OfType<System.Windows.Documents.Run>().Any(r=>r.Text=="Gold IV"))),
                            "Fighter names, counts, rates and ranks center under their headers in "+culture);
                        var cells=Descendants<TextBlock>(firstRow).ToArray();
                        var rivalHeader=Descendants<TextBlock>((Border)stats.FindName("RivalHeaderHost")).Single(t=>t.Parent is RivalTableGrid);
                        var opponentName=cells.First(t=>t.TextTrimming==TextTrimming.CharacterEllipsis);
                        var opponentPortrait=Descendants<ContentControl>(firstRow).Single(t=>t.Parent is RivalTableGrid);
                        Check(rivalHeader.TextAlignment==TextAlignment.Left && opponentName.TextAlignment==TextAlignment.Left &&
                            Math.Abs(X(rivalHeader)-X(opponentName))<1 && Math.Abs(X(opponentName)-X(opponentPortrait,1)-8)<1,
                            "Opponent names stay next to their portrait and align with the header in "+culture);
                        foreach(var (column,value) in new[]{("ByMatches","12"),("ByOfficial",Official(0)),("ByDifference",Difference(0))})
                            Check(Centered(Label(column),cells.Single(t=>t.Text==value)),
                                $"{column} header centers over its value in {culture}");
                        var center=X(rates[0],.5);
                        Check(Math.Abs(X(Label("ByRate"),.5)-center)<1,"Win rate label is centered over the bar in "+culture);
                        Sort("ByMatches","↓",2,3,4);
                        stats.UpdateLayout();
                        Check(Math.Abs(X(Label("ByRate"),.5)-center)<1,"Removing the arrow keeps the win rate label centered in "+culture);
                        Sort("ByRate","↓",3,4,2);
                        Sort("ByRate","↑",2,4,3);
                    }
                    if(section==1)
                    {
                        var trends=(ItemsControl)stats.FindName("Trends");
                        Check(trends.Items.Count==2 && ((ItemsControl)stats.FindName("Summary")).Visibility==Visibility.Collapsed &&
                            ((ItemsControl)stats.FindName("Columns")).Visibility==Visibility.Collapsed,"Battle trends contains only the first two CFN columns");
                        var columns=Enumerable.Range(0,2).Select(i=>trends.ItemContainerGenerator.ContainerFromIndex(i)).ToArray();
                        string[] Values(int index) => Descendants<TextBlock>(columns[index]).Where(t=>t.Name=="TrendValue" && t.ActualHeight>0).Select(t=>t.Text).ToArray();
                        string Expected(int i) => Localization.Format(i switch {
                            1 => Strings.StatsTime, >16 => Strings.StatsSeconds, _ => Strings.StatsTimes }, i/10d);
                        // The final six Drive averages are paired across each comparison row.
                        Check(Values(0).SequenceEqual(new[]{1,2,3,4,5,6,9,7,10,8,11}.Select(Expected)) &&
                            Values(1).SequenceEqual(Enumerable.Range(12,7).Select(Expected)),"All 18 CFN averages keep their groups, order and units in "+culture);
                        // Headers use separate runs for the subject and sample period.
                        var labels=Descendants<TextBlock>(trends).Where(t=>t.ActualHeight>0 && t.Name!="GaugeName")
                            .Select(t=>string.Concat(t.Inlines.OfType<System.Windows.Documents.Run>().Select(run=>run.Text))).ToArray();
                        var expectedLabels=new[] {
                            Strings.StatsDrive, Strings.StatsParry, Strings.StatsImpact, Strings.StatsOverdrive, Strings.StatsRush,
                            Strings.StatsCancel, Strings.StatsReversal, Strings.StatsDamage, Strings.StatsReversalHeader, Strings.StatsUses,
                            Strings.StatsParryHeader, Strings.StatsParrySuccess, Strings.StatsThrowParry, Strings.StatsThrownParry, Strings.StatsPerfect,
                            Strings.StatsImpactHeader, Strings.StatsImpactSelf, Strings.StatsImpactOpponent, Strings.StatsImpactCount,
                            Strings.StatsReceived, Strings.StatsCounter, Strings.StatsCountered, Strings.StatsImpactReturn, Strings.StatsImpactTaken,
                            Strings.StatsSuper, Strings.StatsSuperLv1, Strings.StatsSuperLv2, Strings.StatsSuperLv3, Strings.StatsCriticalArt,
                            Strings.StatsStuns, Strings.StatsStun, Strings.StatsStunned, Strings.StatsThrows, Strings.StatsThrowCount,
                            Strings.StatsThrown, Strings.StatsTech, Strings.StatsWall, Strings.StatsCorner, Strings.StatsCornered };
                        Check(((TextBlock)stats.FindName("Scope")).Text==Strings.StatsRecent &&
                            labels.Where(expectedLabels.Contains).SequenceEqual(expectedLabels),
                            "Each CFN group, legend and average uses its own localized label in "+culture);
                        var rings=Descendants<ItemsControl>(trends).Where(c=>c.Name=="GaugeArcs" && c.ActualHeight>0).ToArray();
                        Check(rings.Select(p=>p.Items.Count).SequenceEqual([7,4]),"Both gauge rings render with CFN categories in "+culture);
                        var drive=Descendants<System.Windows.Shapes.Path>(rings[0]).ToArray();
                        var super=Descendants<System.Windows.Shapes.Path>(rings[1]).ToArray();
                        Check(drive.Concat(super).All(s=>s.Fill==null && s.Stroke!=null && s.StrokeThickness==30),
                            "The gauge arcs use CFN stroke width and leave the center empty");
                        var pen=new Pen(drive[0].Stroke,drive[0].StrokeThickness);
                        Check(drive.Count(s=>s.Data!=null)==2 && drive[0].Data.StrokeContains(pen,new Point(280,150)) &&
                            drive[1].Data.StrokeContains(pen,new Point(58,58)) &&
                            Math.Abs(drive.Sum(s=>s.Data?.GetWidenedPathGeometry(pen).GetArea()??0)-Math.Tau*130*30)<150,
                            "Rounded rates fill the ring clockwise from noon without drawing absent or zero shares");
                        Check(AutomationProperties.GetName(drive[0])==$"{Strings.StatsParry}  {74.99:F2}%" &&
                            drive[2].ToolTip?.ToString()==$"{Strings.StatsOverdrive}  {0:F2}%" && drive[3].ToolTip?.ToString()==$"{Strings.StatsRush}  —",
                            "Gauge labels distinguish original percentages, zero and missing data in "+culture);
                        Check(super.Count(s=>s.Data!=null)==1 && super[2].Data is EllipseGeometry { RadiusX:130, RadiusY:130 } &&
                            !super[2].Data.StrokeContains(pen,new Point(150,150)),"A single 100% share forms a hollow ring");
                        var charts=Descendants<StatsGauge>(trends).ToArray();
                        var legend=(ListBox)charts[0].FindName("Legend");
                        var center=(TextBlock)charts[0].FindName("GaugeValue");
                        Check(charts.Length==2 && Math.Abs(charts[0].ActualHeight-charts[1].ActualHeight)<1 &&
                            legend.SelectedIndex==0 && ((ListBox)charts[1].FindName("Legend")).SelectedIndex==2,
                            "The charts align and independently highlight their largest share in "+culture);
                        drive[1].RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0){RoutedEvent=Mouse.MouseEnterEvent});
                        Check(legend.SelectedIndex==1 && center.Text==$"{25:F2}%","Hovering an arc updates the legend and center value");
                        charts[0].RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0){RoutedEvent=Mouse.MouseLeaveEvent});
                        Check(legend.SelectedIndex==0 && center.Text==$"{74.99:F2}%","Leaving the ring restores its leading share");
                    }
                }
                language.SelectedValue=culture;
                var draft=(ConnectionSettings)typeof(SettingsWindow).GetMethod("Draft",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(settings,[true])!;
                Check(draft.Language==culture,"Settings draft stores the language code, not its translated label");
                var content=(FrameworkElement)settings.Content;
                content.Measure(new Size(settings.Width-16,double.PositiveInfinity));content.Arrange(new Rect(content.DesiredSize));content.UpdateLayout();
                settings.Dispatcher.Invoke(()=>{},DispatcherPriority.ContextIdle);
                content.UpdateLayout();
                var options=launchTargets.Items.Cast<ListBoxItem>().ToArray();
                var pathLabel=(TextBlock)settings.FindName("LaunchFileLabel");
                Check(pathLabel.Text==@"C:\…\bin\StreetFighter6.exe" && Equals(pathLabel.ToolTip,gamePath),
                    $"SF6 keeps its filename visible at {pathLabel.ActualWidth} DIP: {pathLabel.Text}");
                var help=(FrameworkElement)settings.FindName("QuickLaunchHelp");
                Check(Equals(help.ToolTip,Strings.QuickLaunchHint) && (culture!="zh-Hans" ||
                    Equals(help.ToolTip,"软件右上角的位置出现快速启动对应程序的快捷方式")),"Quick launch displays the localized help on hover");
                Check(options.Select(item=>item.Content).SequenceEqual(new[] {Strings.QuickLaunchGameName,Strings.QuickLaunchAcceleratorName,Strings.QuickLaunchOff}) &&
                    options.All(item=>item.ActualWidth>0 && item.TranslatePoint(new Point(item.ActualWidth,0),launchTargets).X<=launchTargets.ActualWidth+1),
                    $"All quick launch targets are shown inline and fit in {culture}");
                launchTargets.SelectedValue="Accelerator";
                Check(pathLabel.Text==@"C:\…\bin\加速器.lnk" && Equals(pathLabel.ToolTip,acceleratorPath),
                    "Accelerator shortcuts use the same middle ellipsis as game executables");
                Check(((FrameworkElement)settings.FindName("LaunchFilePanel")).Visibility==Visibility.Visible &&
                    ((Button)settings.FindName("FindGameButton")).Visibility==Visibility.Collapsed,"Selecting the accelerator exposes its file picker");
                launchTargets.SelectedValue="Off";
                Check(((FrameworkElement)settings.FindName("LaunchFilePanel")).Visibility==Visibility.Collapsed,"Turning quick launch off hides its file controls");
                launchTargets.SelectedIndex=-1;
                Check(Equals(launchTargets.SelectedValue,"Off"),"Clearing the selection retains the active quick launch choice");
                launchTargets.SelectedValue="Game";
                // Content includes the custom title bar; reserve only the outer frame.
                var windowHeight=content.DesiredSize.Height+2*SystemParameters.ResizeFrameHorizontalBorderHeight;
                Check(windowHeight<=720,$"The localized settings window fits the minimum height in {culture} ({windowHeight:F2} DIP)");
                foreach(var text in Descendants<TextBlock>(content).Where(t=>t.Visibility==Visibility.Visible && t.TextWrapping==TextWrapping.NoWrap && t.Text.Length>0 && t.ActualWidth>0))
                {
                    var width=new FormattedText(text.Text,text.Language.GetSpecificCulture(),text.FlowDirection,new Typeface(text.FontFamily,text.FontStyle,text.FontWeight,text.FontStretch),text.FontSize,Brushes.Black,
                        null,TextOptions.GetTextFormattingMode(text),VisualTreeHelper.GetDpi(text).PixelsPerDip).Width;
                    Check(width<=text.ActualWidth+1,$"Settings label fits in {culture}: {text.Text} (measured={width:F2}, available={text.ActualWidth:F2})");
                }
            }
        }
        finally {statsHost.Close();LocalizationWpf.Apply("zh");}
        var lazy=new StatsView();
        lazy.Reload(archive);
        var currentRequests=0;
        var filteredRequests=0;
        lazy.CurrentStatsRequested+=()=>{currentRequests++;return Task.CompletedTask;};
        var pending=new TaskCompletionSource<SeasonMatchups?>();
        lazy.MatchupsRequested+=(act,mode)=>{filteredRequests++;return pending.Task;};
        store.SavePage([battle with {ReplayId="NEW-RANK",PlayedAt=DateTimeOffset.UtcNow.ToUnixTimeSeconds()}]);
        lazy.Reload(archive);
        Check(currentRequests==0 && filteredRequests==0,"Reloading saved battles does not prefetch any statistics");
        var loading=lazy.SelectMatchupsAsync(SeasonMatchups.AllSeasons,MatchupMode.All);
        Check(!loading.IsCompleted && filteredRequests==1 && lazy.FilteredMatchups?.Overall.Matches==100 &&
            ((UIElement)lazy.FindName("Matchups")).Visibility==Visibility.Visible,
            "A stale cumulative selection is immediately readable while its refresh runs");
        pending.SetResult(null);
        lazy.Dispatcher.Invoke(()=>{},DispatcherPriority.ContextIdle);
        Check(loading.IsCompletedSuccessfully && lazy.FilteredMatchups?.Overall.Matches==100,
            "A failed lazy refresh retains the last good selection");
        pending=new();
        var retry=lazy.RefreshStaleAsync();
        var updated=cumulative with { FetchedAt=DateTimeOffset.UtcNow, Overall=new(253,"",101,62) };
        archive.Profiles.SaveMatchups(updated);
        pending.SetResult(updated);
        lazy.Dispatcher.Invoke(()=>{},DispatcherPriority.ContextIdle);
        Check(retry.IsCompletedSuccessfully && lazy.FilteredMatchups?.Overall.Matches==101 &&
            lazy.RefreshStaleAsync().IsCompletedSuccessfully && filteredRequests==2,
            "Reopening retries a stale result and a successful response ends automatic retries");
        Check(lazy.SelectMatchupsAsync(13,MatchupMode.All).IsCompletedSuccessfully && filteredRequests==2,
            "A completed ACT stays cached after a recent match");
        Check(lazy.SelectMatchupsAsync(14,MatchupMode.All).IsCompletedSuccessfully && currentRequests==1,
            "Returning to the current all-mode selection refreshes the main play snapshot only when needed");
        return count;
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T:DependencyObject
    {
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
        {
            var child=VisualTreeHelper.GetChild(parent,i);
            if(child is T item) yield return item;
            foreach(var nested in Descendants<T>(child)) yield return nested;
        }
    }
}

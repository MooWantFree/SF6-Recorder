using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Sf6Prototype;

internal static class CachedPagingChecks
{
    public static int Run()
    {
        var count=0;
        void Check(bool value,string message) {if(!value)throw new Exception(message);count++;}
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var previousContext=SynchronizationContext.Current;
        var main=new MainWindow();main.ApplyTemplate();
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(main.Dispatcher));
        void Set(string field,object value)=>typeof(MainWindow).GetField(field,flags)!.SetValue(main,value);
        object? Call(string method,params object[] args)=>typeof(MainWindow).GetMethod(method,flags)!.Invoke(main,args);
        var root=Path.Combine(Environment.CurrentDirectory,".local","checks",Guid.NewGuid().ToString("N"));
        var store=new BattleStore(Path.Combine(root,"cached-paging.sqlite"));
        const string owner="1234567890";
        store.SavePage(Enumerable.Range(0,30).Select(i=>new Battle {OwnerId=owner,PlayerName="缓存玩家",ReplayId=$"CACHE-{i}",Category="rank",
            CharacterId=1,Character="隆",OpponentCharacter="春丽",PlayedAt=2000-i,Lp=10000+i,MyRounds=2,OpponentRounds=1}));
        foreach(var category in BattleCategory.All.Select(c=>c.Key).Prepend(""))store.CompleteCategory(owner,category,null);
        var profiles=new ProfileCache(root);var archive=new Archive(store,profiles);
        Set("_store",store);Set("_profiles",profiles);Set("_archive",archive);Set("_vault",new CookieVault(root));
        Set("_settings",new ConnectionSettings {PlayerId=owner,RefreshReminderSeconds=0});
        ((PlayerNavigation)typeof(MainWindow).GetField("_navigation",flags)!.GetValue(main)!).SetHome(new(owner,"缓存玩家"));
        var history=(HistoryView)main.FindName("History");history.Bind(archive);
        ((ScoresView)main.FindName("Scores")).Bind(archive);((MatchDetailPanel)main.FindName("Detail")).Bind(archive);
        Set("_ready",true);Call("ReloadLocal",false,false,null!,false);
        var list=(ListBox)history.FindName("MatchesList");var ring=(RefreshProgressGlyph)main.FindName("SyncRing");
        var coordinator=(SyncCoordinator)typeof(MainWindow).GetField("_sync",flags)!.GetValue(main)!;
        var requests=0;coordinator.RequestChanged+=_=>requests++;
        var showedProgress=false;
        var visibility=DependencyPropertyDescriptor.FromProperty(UIElement.VisibilityProperty,typeof(RefreshProgressGlyph));
        EventHandler observe=(_,_)=>showedProgress|=ring.Visibility==Visibility.Visible;
        visibility.AddValueChanged(ring,observe);
        try
        {
            Check(list.Items.OfType<MatchListRow>().Count()==20 && !history.Pager!.MoreNeedsNetwork(history.Filtered,""),
                "The fixture has twenty visible matches and another local page ready without a session");
            var work=(Task)Call("BeginLoadAsync",PlayerLoadIntent.More)!;
            var deadline=DateTime.UtcNow.AddSeconds(10);
            do {main.Dispatcher.Invoke(()=>{},DispatcherPriority.ContextIdle);Thread.Yield();} while(!work.IsCompleted && DateTime.UtcNow<deadline);
            Check(work.IsCompleted,"Cached pagination completes without a network source or login window");work.GetAwaiter().GetResult();
            Check(list.Items.OfType<MatchListRow>().Count()==30,"Loading more actually appends the cached page");
            Check(requests==0 && !showedProgress && ring.Visibility==Visibility.Collapsed,
                "A complete cached load never exposes the refresh animation, including a completion flash");
            Check(!coordinator.IsBusy && ((Button)main.FindName("CancelButton")).Visibility==Visibility.Hidden,
                "Cached pagination releases busy state without exposing a cancel action");
            list.SelectedIndex=12;
            var before=history.CaptureState();
            var view=(RefreshViewTarget)Call("CurrentRefreshView")!;
            store.SavePage([archive.All[0] with {ReplayId="NEW-HEAD",PlayedAt=3000}]);
            Call("ReloadRefreshView",view with {Owner="9999999999"},CancellationToken.None,true,false);
            Call("ReloadRefreshView",view with {NavigationVersion=view.NavigationVersion-1},CancellationToken.None,true,false);
            var after=history.CaptureState();
            Check(!archive.All.Any(b=>b.ReplayId=="NEW-HEAD") && after.SelectedReplay==before.SelectedReplay &&
                after.ScrollOffset==before.ScrollOffset && after.VisibleReplays.SequenceEqual(before.VisibleReplays),
                "Results for another player or an earlier visit leave the displayed list, selection and viewport intact");
            Call("ReloadRefreshView",view,CancellationToken.None,true,false);
            Check(archive.All.Any(b=>b.ReplayId=="NEW-HEAD"),"The matching visit can publish its committed page");
            history.Reload(restore:new HistoryViewState {FavoritesOnly=true});
            var favoriteRefresh=(Task)Call("SynchronizeAsync")!;
            Check(favoriteRefresh.IsCompletedSuccessfully && history.FavoritesOnly && requests==0 && !coordinator.IsBusy,
                "Refreshing the favorites view without a session stays local");
            var tabs=(ListBox)main.FindName("PageTabs");
            var stats=(StatsView)main.FindName("Stats");
            bool Visible(string name)=>((UIElement)stats.FindName(name)).Visibility==Visibility.Visible;
            var attempts=0;
            coordinator.Started+=request=>
            {
                if(request.Operation!=SyncOperation.LoadStats) return;
                attempts++;
                Check(Visible("StatsLoading") && !Visible("Empty"),"An uncached stats visit shows loading instead of a refresh instruction");
            };
            tabs.SelectedIndex=2;
            Check(attempts==1 && !coordinator.IsBusy && Visible("Empty") && !Visible("StatsLoading"),
                "Opening uncached stats automatically tries once and offers retry when the synthetic session is missing");
            ((Button)stats.FindName("Retry")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(attempts==2 && requests==0,"Retry starts one more stats load without opening a login window");
            tabs.SelectedIndex=0;
            var pending=new TaskCompletionSource();
            var loading=coordinator.RunAsync(new(SyncOperation.LoadHistory),async context=>{await pending.Task;context.Complete();});
            tabs.SelectedIndex=2;
            var sections=(ListBox)stats.FindName("Sections");
            var skeleton=(ContentPresenter)stats.FindName("StatsLoading");
            Check(Visible("StatsLoading") && Visible("Body") && Visible("FilterLoading") && !Visible("Empty") &&
                !Visible("Matchups") && !Visible("SeasonPicker") && sections.IsEnabled,
                "An uncached visit keeps section navigation and reserves the filter area while waiting for history");
            foreach(var (index,template) in new[]{(0,"MatchupSkeleton"),(1,"PerformanceSkeleton"),(2,"LifetimeSkeleton")})
            {
                sections.SelectedIndex=index;
                stats.Measure(new Size(1072,630));stats.Arrange(new Rect(0,0,1072,630));stats.UpdateLayout();
                Check(skeleton.ContentTemplate==stats.FindResource(template) && skeleton.ActualHeight>0 &&
                    !skeleton.IsHitTestVisible && Visible("FilterLoading")== (index==0) && Visible("Scope")== (index!=0),
                    $"Section {index} renders its own non-interactive skeleton without exposing stale values");
            }
            var fetchedAt=DateTimeOffset.UtcNow;
            profiles.SaveStats(owner,"""
                {"pageProps":{"fighter_banner_info":{"personal_info":{"short_id":1234567890,"fighter_id":"Test"}},
                "play":{"current_season_id":14,"season_ids":[14],"character_league_infos":[],"character_win_rates":[]}}}
                """,fetchedAt);
            pending.SetResult();
            main.Dispatcher.Invoke(()=>{},DispatcherPriority.ContextIdle);
            Check(loading.IsCompletedSuccessfully && stats.FetchedAt==fetchedAt && Visible("Columns") &&
                !Visible("StatsLoading") && sections.SelectedIndex==2 && attempts==2,
                "An arriving snapshot preserves the chosen section even with zero matches");
            sections.SelectedIndex=0;
            stats.SetBusy(true);
            Check(Visible("Summary") && Visible("Matchups") && !Visible("StatsLoading"),
                "Background work leaves the cached matrix and summary visible");
            stats.SetBusy(false);
            tabs.SelectedIndex=0;tabs.SelectedIndex=2;
            Check(attempts==2 && requests==0 && Visible("Body") && !Visible("StatsLoading"),
                "Returning to cached stats does not repeat the request");
            Check(App.DataDirectory=="" && new WindowInteropHelper(main).Handle==IntPtr.Zero,
                "Cached paging checks use synthetic data and never open the application or a native window");
        }
        finally
        {
            visibility.RemoveValueChanged(ring,observe);Set("_ready",false);Call("HideButtonProgress");
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
        return count;
    }
}

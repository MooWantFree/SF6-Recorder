using Sf6Prototype;

public static class SettingsChecks
{
    public static int Run()
    {
        var count=0;
        void Check(bool condition,string message) { if(!condition) throw new Exception(message); count++; }
        void Reject(Action action,string message)
        {
            try { action(); } catch(ArgumentException) { count++; return; }
            throw new Exception(message);
        }
        var directory=Path.Combine(Environment.CurrentDirectory,".local","checks",Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path=Path.Combine(directory,"settings.json");
        var defaults=ConnectionSettings.Load(directory);
        Check(defaults is {Language:Localization.SystemLanguage,UseProxy:false,ApiIntervalSeconds:2,WindowCloseAction:CloseAction.Ask},
            "Fresh settings use system language, direct requests every two seconds and ask before closing");
        Check(defaults is {RefreshAfterMatch:true,FocusLatestMatchAfterRefresh:true,RecentMatchesCollapsed:false,MatchEndWaitSeconds:1,MatchEndRetrySeconds:8,MatchEndSamplesPerSecond:4},
            "Fresh match-end settings match the selected baseline without copying account or proxy state");
        var existing=defaults with {Language="ja",UseProxy=true,AllowPasswordSaving=false,RefreshReminderSeconds=86400,AutoRefreshSeconds=600,
            RefreshAfterMatch=false,CheckForUpdatesOnStartup=false,UpdateSource=UpdateSource.Mirrors,UpdateMirrors="a.test\nb.test/path",MatchEndWaitSeconds=5,WindowCloseAction=CloseAction.MinimizeToTray};
        existing.Save(directory);
        Check(ConnectionSettings.Load(directory)==existing,"New defaults preserve every explicitly saved preference");
        File.WriteAllText(path,"""{"UpdateSource":999}""");
        Check(ConnectionSettings.Load(directory).UpdateSource==UpdateSource.Automatic,"Unknown update sources revert to automatic selection");
        Check(defaults is {RefreshReminderSeconds:0,AutoRefreshSeconds:0},"New installations disable periodic refresh and update reminders");
        File.WriteAllText(path,"""{"UseProxy":true,"ProxyAddress":"http://127.0.0.1:8888","PlayerId":"1234567890"}""");
        var legacy=ConnectionSettings.Load(directory);
        Check(defaults.AllowPasswordSaving && legacy.AllowPasswordSaving,
            "Fresh installations and settings without a password preference offer to save passwords");
        Check(defaults.UpdateSource==UpdateSource.Automatic && legacy.UpdateSource==UpdateSource.Automatic,
            "New and existing installations use GitHub first with automatic mirror fallback");
        Check(defaults.CheckForUpdatesOnStartup && legacy.CheckForUpdatesOnStartup,
            "Fresh installations and older settings without an update preference check on startup");
        Check(UpdateRace.Routes(defaults).SequenceEqual(["","https://ghfast.top/","https://gh-proxy.com/","https://ghproxy.net/"]),
            "Automatic selection starts with GitHub followed by the default mirrors");
        Check(UpdateRace.Routes(existing).SequenceEqual(["https://a.test/","https://b.test/path/"]),"Custom HTTPS mirror prefixes replace all defaults");
        foreach (var bad in new[]{"http://example.org","https://user:pass@host.test","example.org?q=1","github.com","localhost","bad host"})
            Reject(() => (defaults with {UpdateMirrors=bad}).ValidateUpdateSources(),"Invalid or unsafe mirror address accepted");
        Reject(() => (existing with {UpdateMirrors="a.test\nhttps://A.test/path"}).ValidateUpdateSources(),"Two paths on one host cannot cross-check packages");
        var release = new Version(0, 0, 7);
        var laterRelease = new Version(0, 0, 8);
        var reminderStart = new DateTimeOffset(2026, 11, 15, 10, 0, 0, TimeSpan.FromHours(8));
        (legacy with { UpdateReminder = new(IgnoredVersion: "0.0.7") }).Save(directory);
        var ignored = ConnectionSettings.Load(directory).UpdateReminder;
        Check(!ignored.ShouldPrompt(release, reminderStart.AddYears(1)) && ignored.ShouldPrompt(laterRelease, reminderStart),
            "Skipping an update survives restart and applies only to that version");
        (legacy with { UpdateReminder = UpdateReminder.InFiveDays(reminderStart) }).Save(directory);
        var deferred = ConnectionSettings.Load(directory).UpdateReminder;
        var due = reminderStart.ToUniversalTime().AddDays(5);
        Check(deferred.RemindAfterUtc == due && !deferred.ShouldPrompt(laterRelease, due.AddTicks(-1)) &&
            deferred.ShouldPrompt(release, due), "A saved reminder is due at exactly five days across time zones");
        Check(legacy.ApiIntervalSeconds==2 && new ConnectionSettings().ApiIntervalSeconds==2,"New settings and files without an explicit interval default to two seconds");
        foreach(var seconds in new[]{0.1,1,3,5,10,3600,2.5})
        {
            var setting=legacy with {ApiIntervalSeconds=ConnectionSettings.ParseApiIntervalSeconds(seconds.ToString(System.Globalization.CultureInfo.InvariantCulture))};setting.Save(directory);
            Check(ConnectionSettings.Load(directory).ApiIntervalSeconds==seconds,"Decimal API intervals survive persistence: "+seconds);
        }
        foreach(var invalid in new[]{"","0","-1","0.01","3601","NaN","Infinity","1e3","1,5","+5","5s"})
            Reject(()=>ConnectionSettings.ParseApiIntervalSeconds(invalid),"Invalid API interval: "+invalid);
        Check(ConnectionSettings.LowApiInterval(0.1) && ConnectionSettings.LowApiInterval(1.99) && !ConnectionSettings.LowApiInterval(2) && !ConnectionSettings.LowApiInterval(3),"Only intervals below two seconds show a risk hint");
        var validApi=File.ReadAllText(path);
        Reject(()=>(legacy with {ApiIntervalSeconds=double.NaN}).Save(directory),"Invalid API intervals cannot overwrite saved settings");
        Check(File.ReadAllText(path)==validApi,"API interval validation preserves the settings file on failure");
        File.WriteAllText(path,"""{"ApiIntervalSeconds":0,"PlayerId":"1234567890"}""");
        Check(ConnectionSettings.Load(directory) is {ApiIntervalSeconds:2,PlayerId:"1234567890"},"Invalid stored API intervals fall back without losing the account");
        Check(legacy is {RefreshReminderSeconds:0,AutoRefreshSeconds:0,UseProxy:true,ProxyAddress:"http://127.0.0.1:8888",PlayerId:"1234567890"},"Old settings gain safe interval defaults without losing connection or account preferences");
        var custom=legacy with {RefreshReminderSeconds=ConnectionSettings.ParseReminderSeconds("5")}; custom.Save(directory);
        Check(ConnectionSettings.Load(directory) is {RefreshReminderSeconds:5,UseProxy:true,PlayerId:"1234567890"},"A custom reminder survives save and restart alongside existing settings");
        foreach(var seconds in new[]{0,86400,43200,3600,600})
        {
            var changed=custom with {RefreshReminderSeconds=ConnectionSettings.ParseReminderSeconds(seconds.ToString())}; changed.Save(directory);
            Check(ConnectionSettings.Load(directory).RefreshReminderSeconds==seconds,$"Reminder preset {seconds} seconds persists");
        }
        Check(ConnectionSettings.ParseReminderSeconds(" 0005 ")==5 && ConnectionSettings.ParseReminderSeconds(int.MaxValue.ToString())==int.MaxValue,"Whole-second input accepts whitespace, leading zeros and the full supported integer range");
        foreach(var invalid in new[]{"","-1","1.5","NaN","+5","86400s","2147483648"})
        {
            Reject(()=>ConnectionSettings.ParseReminderSeconds(invalid),"Invalid reminder input must not be accepted: "+invalid);
            Reject(()=>ConnectionSettings.ParseAutoRefreshSeconds(invalid),"Invalid automatic refresh input must not be accepted: "+invalid);
        }
        foreach(var seconds in new[]{0,300,1200,3600,7})
        {
            var changed=custom with {RefreshReminderSeconds=0,AutoRefreshSeconds=ConnectionSettings.ParseAutoRefreshSeconds(seconds.ToString())}; changed.Save(directory);
            Check(ConnectionSettings.Load(directory) is {RefreshReminderSeconds:0} loaded && loaded.AutoRefreshSeconds==seconds,$"Automatic refresh interval {seconds} and a disabled reminder persist independently");
        }
        var before=File.ReadAllText(path);
        Reject(()=>(custom with {RefreshReminderSeconds=-1}).Save(directory),"Negative reminder intervals must not overwrite valid settings");
        Reject(()=>(custom with {AutoRefreshSeconds=-1}).Save(directory),"Negative automatic refresh intervals must not overwrite valid settings");
        Check(File.ReadAllText(path)==before,"Failed validation leaves the previous settings file intact");
        File.WriteAllText(path,"""{"RefreshReminderSeconds":-5,"AutoRefreshSeconds":-10,"PlayerId":"1234567890"}""");
        Check(ConnectionSettings.Load(directory) is {RefreshReminderSeconds:0,AutoRefreshSeconds:0,PlayerId:"1234567890"},"Invalid persisted intervals fall back safely without resetting the account");
        var now=new DateTimeOffset(2026,11,12,12,0,0,TimeSpan.FromHours(8));
        Check(!DateRanges.IsRefreshOverdue(now.AddSeconds(-5),now,5) && DateRanges.IsRefreshOverdue(now.AddSeconds(-6),now,5),"A five-second custom interval uses seconds, not the former fixed 24-hour threshold");
        Check(!DateRanges.IsRefreshOverdue(now.AddHours(-2),now,86400) && DateRanges.IsRefreshOverdue(now.AddHours(-2),now,3600),"Changing the saved interval immediately changes whether the same player needs a reminder");
        Check(!DateRanges.IsRefreshOverdue(null,now,5),"Unknown last-update timestamps do not invent an overdue reminder");
        Check(!DateRanges.IsRefreshOverdue(now.AddYears(-1),now,0),"Zero disables the reminder regardless of data age");

        var schedule=new AutoRefreshSchedule();
        schedule.Configure(0,now);
        Check(schedule.DueAt==null && !schedule.TryBegin(now.AddYears(1),true),"Zero schedules no automatic requests, even after a long absence");
        schedule.Configure(300,now);
        Check(!schedule.TryBegin(now.AddSeconds(299),true) && schedule.TryBegin(now.AddSeconds(300),true),"Automatic refresh waits a complete configured interval");
        Check(!schedule.TryBegin(now.AddSeconds(300),true),"Duplicate timer ticks cannot launch the same refresh twice");
        Check(!schedule.TryBegin(now.AddSeconds(600),false) && schedule.IsDue(now.AddSeconds(601)),"Busy or unavailable sessions defer rather than drop a due refresh");
        Check(schedule.TryBegin(now.AddDays(1),true) && !schedule.TryBegin(now.AddDays(1),true),"Resume from sleep starts one run without a catch-up burst");
        schedule.Restart(now.AddDays(1).AddMinutes(2));
        Check(!schedule.IsDue(now.AddDays(1).AddMinutes(6)) && schedule.IsDue(now.AddDays(1).AddMinutes(7)),"The next interval starts after a long-running download finishes");
        schedule.Pause(); schedule.Restart(now);
        Check(!schedule.TryBegin(now.AddDays(1),true),"Login failures stay paused when a run completes");
        schedule.Resume(now);
        Check(schedule.TryBegin(now.AddMinutes(5),true),"Successful login or manual refresh resumes scheduling");
        schedule.Configure(1200,now);
        Check(!schedule.IsDue(now.AddMinutes(5)) && schedule.IsDue(now.AddMinutes(20)),"Saving a different interval replaces the previous deadline");
        schedule.Configure(0,now);
        Check(!schedule.IsDue(now.AddYears(1)),"Disabling an active timer cancels future runs");
        Reject(()=>schedule.Configure(-1,now),"A negative schedule cannot cause a rapid retry loop");
        Check(new ConnectionSettings().WindowCloseAction==CloseAction.Ask,"Closing a new installation asks instead of silently exiting or hiding");
        foreach(var action in Enum.GetValues<CloseAction>())
        {
            (custom with {WindowCloseAction=action}).Save(directory);
            Check(ConnectionSettings.Load(directory).WindowCloseAction==action,"Remembered close action survives restart: "+action);
        }
        File.WriteAllText(path,"""{"WindowCloseAction":99}""");
        Check(ConnectionSettings.Load(directory).WindowCloseAction==CloseAction.Ask,"Unknown persisted close actions fall back to asking");
        return count;
    }
}

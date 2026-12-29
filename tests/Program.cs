using AlertMM.Core;

int checks = 0;
void Check(bool passed, string name)
{
    if (!passed) throw new InvalidOperationException(name);
    checks++;
}

var now = DateTimeOffset.UtcNow;
var tracker = new NotificationTracker(now);
var key = new NotificationKey(7, now);
Check(!tracker.ShouldInspect(new(7, now.AddTicks(-1))), "Ignore pre-start notifications");
Check(tracker.ShouldInspect(key), "Inspect a new notification");
Check(tracker.ShouldInspect(key), "Retry after a failed read");
tracker.MarkInspected(key);
Check(!tracker.ShouldInspect(key), "Skip an inspected notification");
Check(tracker.ShouldInspect(new(7, now.AddTicks(1))), "Inspect a reused ID with a new timestamp");

string? Id(string text) => AlertEventDetails.FromNotification("", text).EventId;
const string problem = "🔴 Alert\nStatus: #PROBLEM\nEvent ID: 42";
const string recovery = "🟢 Alert Problem started Status: #Resolved Event ID: 42";
Check(Id(problem) == "42" && Id(recovery) == "42", "Extract multiline and flattened IDs");
Check(!AlertEventDetails.IsRecovery(problem) && AlertEventDetails.IsRecovery(recovery), "Separate event phases");
Check(Id("Event ID: 4…") is null && Id("Event ID: 4 ...") is null, "Reject truncated IDs");
Check(Id("Event ID: 1 Event ID: 2") is null && Id("Event ID: 1 Event ID: 1") == "1", "Reject conflicting IDs");
foreach (bool telegram in new[] { true, false })
{
    var alarms = new CrossSourceAlarmTracker();
    Check(alarms.Register("42", false, telegram, "first") is null, "First alarm");
    Check(alarms.Register("42", false, !telegram, "second") == "first", "Suppress a cross-source duplicate");
    Check(alarms.Register("42", false, telegram, "first") is null, "Allow same-source repeats");
    Check(alarms.Register("42", true, !telegram, "second") is null, "Allow recovery");
    Check(alarms.Register("42", true, telegram, "first") == "second", "Deduplicate recovery independently");
}

var temp = Directory.CreateTempSubdirectory("AlertMM.Checks-");
try
{
    var journal = new NotificationJournal(temp.FullName);
    var padding = new string('x', 4100);
    foreach (string body in new[] { $"{padding}\nEvent ID: 42\nStatus: RESOLVED", $"Event ID: 1\n{padding}\nEvent ID: 2" })
    {
        var details = AlertEventDetails.FromNotification("", body);
        journal.Append(new(now, "Telegram", "Alert", body, "started", details, JournalEntryKind.AlarmStarted));
    }
    var entries = journal.ReadRecent();
    Check(Id(entries[0].Body) == "1" && entries[0].GetAlarmDetails().EventId is null, "Keep ambiguous IDs after clipping");
    Check(Id(entries[1].Body) is null && entries[1].GetAlarmDetails().EventId == "42", "Keep IDs beyond the clip");
    Check(!AlertEventDetails.IsRecovery(entries[1].Body) && entries[1].Recovery == true, "Keep recovery status after clipping");
    Check((entries[0] with { Details = null }).GetAlarmDetails().EventId == "1", "Read legacy entries without details");
    Check((int)JournalEntryKind.AlarmQueued == 1 && (int)JournalEntryKind.AlarmStarted == 2,
        "Read older journals without changing the meaning of a queued or started alarm");
    journal.Append(new(now, "Mattermost", "Alert", $"{padding}\n{recovery}", "joined",
        AlertEventDetails.FromNotification("", recovery), JournalEntryKind.AlarmJoined));
    var joined = journal.ReadRecent()[0];
    Check(joined.Kind == JournalEntryKind.AlarmJoined && joined.GetAlarmDetails().EventId == "42" &&
        joined.Recovery == true, "Keep full event metadata for an alert added to an active group");

    string path = Path.Combine(temp.FullName, "config.json");
    File.Copy(Path.Combine(AppContext.BaseDirectory, "config.json"), path);
    var config = MonitorConfig.Load(path);
    Check(!config.HasWebHosts && !config.SiteMonitor.Enabled && config.SiteMonitor.Url == "", "No default domain");
    try
    {
        (config.SiteMonitor with { Enabled = true }).Validate();
        throw new InvalidOperationException("Site checks require a URL");
    }
    catch (InvalidDataException) { }
    Check(config.EvaluateNotification("", problem).IsAlert, "Mattermost problem rule");
    Check(config.EvaluateTelegramNotification("", "ALERT").IsAlert, "Telegram alert rule");
    foreach (string marker in new[] { "#OK", "🟢", "RESOLVED" })
        Check(config.EvaluateNotification("", $"ALERT {marker}").Kind == RuleDecisionKind.Ignored, $"Ignore {marker}");

    string settings = Path.Combine(temp.FullName, MonitorConfig.SettingsFileName);
    config = MonitorConfig.SaveMattermost(path, " chat.example.org ", null);
    Check(config.SiteMonitor.Url == "https://chat.example.org" && !config.SiteMonitor.Enabled &&
        MonitorConfig.Load(path).GetMattermostWebHost(["Title", "Body", "из chat.example.org"]) == "chat.example.org",
        "First setup adds HTTPS and enables Firefox independently of site polling");
    config = MonitorConfig.SaveMattermost(path, "https://new.example.org:8443/team", null);
    foreach (var browser in Enum.GetValues<WebNotificationBrowser>())
        Check(config.GetMattermostWebHost(["Title", "Body", "new.example.org:8443"], browser) == "new.example.org" &&
            config.GetMattermostWebHost(["Title", "Body", "chat.example.org"], browser) is null,
            "Changed site replaces the previous browser domain");
    var saved = File.ReadAllText(settings);
    foreach (var address in new[] { "https://", "ftp://chat.example.org", "https://user:pass@chat.example.org", "bad domain", "https://chat.example.org/#channel" })
    {
        try { MonitorConfig.SaveMattermost(path, address, null); throw new Exception("Accepted invalid address"); }
        catch (InvalidDataException) { Check(File.ReadAllText(settings) == saved, "Invalid address leaves settings untouched"); }
    }
    string external = Path.Combine(temp.FullName, "shared.json");
    File.Copy(path, external);
    File.WriteAllText(settings, """{"site_monitor":{"interval_seconds":77,"enabled":true,"url":"https://old.example.org"},"sound_path":"custom.wav","sources":{"mattermost_web_hosts":["chat.example.org"]}}""");
    config = MonitorConfig.SaveMattermost(path, "http://status.example.org", ["chat.example.org"], externalRulesPath: external);
    Check(!config.UsesSiteHost && config.WebHosts.SequenceEqual(["chat.example.org"]) &&
        config.SiteMonitor.IntervalSeconds == 77 && config.SiteMonitor.Enabled && config.ConfiguredSoundPath == "custom.wav"
        && File.ReadAllText(path) == File.ReadAllText(external), "Preserve nested hosts, site options, local sound and shared rules");
    MonitorConfig.SaveMattermost(path, "status.example.org", []);
    Check(!MonitorConfig.Load(path).HasWebHosts && !MonitorConfig.Load(path).UsesSiteHost, "Explicit browser opt-out");
    MonitorConfig.SaveMattermost(path, "new.example.org", null);
    Check(MonitorConfig.Load(path).WebHosts.SequenceEqual(["new.example.org"]), "Remove nested override");
    config = MonitorConfig.SaveMattermost(path, "", null);
    Check(!config.SiteMonitor.Enabled && !config.HasWebHosts && config.IsMattermost("Mattermost.Desktop", ""), "Clear site without disabling Desktop");
    File.WriteAllText(settings, """{"sources":{"mattermost_web_hosts":["chat.example.org"]}}""");
    config = MonitorConfig.Load(path);
    Check(config.GetMattermostWebHost(["Title", "Body", "chat.example.org"]) == "chat.example.org", "Allow configured host");
    Check(config.GetMattermostWebHost(["Title", "Body", "chat.example.org.invalid"]) is null, "Reject similar host");

    File.WriteAllText(settings, """{"site_monitor":{"url":"https://mm.example.org/"}}""");
    config = MonitorConfig.Load(path);
    Check(config.GetMattermostWebHost(["Title", "Body", "mm.example.org"]) == "mm.example.org" &&
        config.GetMattermostWebHost(["Title", "Body", "chat.example.org"]) is null, "Infer only the site monitor host");
    File.WriteAllText(settings, """{"site_monitor":{"url":"https://mm.example.org/"},"sources":{"mattermost_web_hosts":[]}}""");
    Check(!MonitorConfig.Load(path).HasWebHosts, "An explicit empty list disables host inference");
}
finally
{
    temp.Delete(recursive: true);
}
checks += ProxyChecks.Run();
checks += ConfigPathChecks.Run();
checks += UpdateChecks.Run();
checks += BrightnessChecks.Run();
int panel = 30;
var limitedPanel = new QuickBrightness(10, () => ((uint)panel, panel), value => panel = (int)value);
Check(limitedPanel.Toggle() == 10 && limitedPanel.RaiseForAlarm(5, _ => throw new InvalidOperationException()) == 10 &&
      limitedPanel.Toggle() == 30, "Keep the restore button if the alarm target is below the display minimum");
if (args is ["--verify-release", _, _] or ["--verify-online", _, _])
    await UpdateChecks.VerifyReleaseAsync(args[1], args[2], args[0] == "--verify-online");
foreach (var (width, height) in new[] { (1175, 850), (3840, 2160), (580, 960) })
{
    var (cols, rows) = Appearance.AsciiGrid(width, height);
    Check(cols * rows < 800 && rows >= 18 && Math.Abs(width / (double)cols - height / (double)rows) < 5, "ASCII covers the full viewport");
}
Check(Enumerable.Range(0, 18).Count(i => Appearance.LampBrightness(5.5, i, 18) < .99) == 2 &&
      Appearance.LampBrightness(5.425, 4, 18) is > .67 and < .69 &&
      Appearance.LampBrightness(0, 0, 2) == 1 && Appearance.LampBrightness(8, 4, 18) > .999,
      "Only two winter lights gently dim, with long steady intervals");
var classic = Appearance.Restore(null, null, null);
Check(classic == new Appearance(DashboardTheme.Classic, true, 60) && classic.Animate(true, false, true, false), "Classic pulse by default");
Check(Appearance.Restore(99, false, 130) == new Appearance(DashboardTheme.Classic, false, 100), "Unknown theme and intensity");
Check(Appearance.Restore(1, true, 60).Theme == DashboardTheme.Radar &&
      Appearance.Restore(2, true, 60).Theme == DashboardTheme.Ascii &&
      Appearance.Restore(3, true, 60).Theme == DashboardTheme.Winter &&
      Appearance.Restore(4, true, 60).Theme == DashboardTheme.Horizon &&
      Appearance.Restore(5, true, 60).Theme == DashboardTheme.Spring &&
      Appearance.Restore(6, true, 60).Theme == DashboardTheme.Summer &&
      Appearance.Restore(7, true, 60).Theme == DashboardTheme.Autumn, "Saved theme IDs survive upgrades");
var seasonal = Appearance.Restore(8, false, 55);
Check(seasonal.Theme == DashboardTheme.Seasonal, "Restore the calendar choice even with animation off");
var months = new[] { DashboardTheme.Winter, DashboardTheme.Winter, DashboardTheme.Spring, DashboardTheme.Spring,
    DashboardTheme.Spring, DashboardTheme.Summer, DashboardTheme.Summer, DashboardTheme.Summer,
    DashboardTheme.Autumn, DashboardTheme.Autumn, DashboardTheme.Autumn, DashboardTheme.Winter };
for (int month = 1; month <= 12; month++)
{
    var first = new DateTime(2028, month, 1);
    Check(seasonal.ThemeOn(first) == months[month - 1] && seasonal.ThemeOn(first.AddTicks(-1)) == months[(month + 10) % 12],
        $"Local season boundary for month {month}");
}
var manual = Appearance.Restore((int)DashboardTheme.Classic, seasonal.Motion, seasonal.Strength);
Check(manual.ThemeOn(new DateTime(2028, 3, 1)) == DashboardTheme.Classic &&
      manual.ThemeOn(new DateTime(2028, 12, 1)) == DashboardTheme.Classic, "Manual choice overrides the calendar");
foreach (var theme in Enum.GetValues<DashboardTheme>())
{
    var style = Appearance.Restore((int)theme, true, 0);
    Check(style.Theme == theme && style.Strength == 10 && style.Animate(true, false, true, false), "Restore active theme");
    Check(!style.Animate(false, false, true, false) && !style.Animate(true, true, true, false), "Pause in tray or minimized");
    Check(!style.Animate(true, false, false, false) && !style.Animate(true, false, true, true) &&
          !(style with { Motion = false }).Animate(true, false, true, false), "Respect reduced motion and contrast");
}
Console.WriteLine($"{checks} checks passed.");

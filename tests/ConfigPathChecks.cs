using AlertMM.Core;

internal static class ConfigPathChecks
{
    public static int Run()
    {
        int count = 0;
        void Check(bool result, string message)
        {
            if (!result) throw new InvalidOperationException(message);
            count++;
        }

        var profile = Directory.CreateTempSubdirectory("AlertMM.Config-");
        try
        {
            string local = Path.Combine(profile.FullName, "config.json");
            string settings = Path.Combine(profile.FullName, MonitorConfig.SettingsFileName);
            string shared = profile.CreateSubdirectory("общие правила").FullName;
            string external = Path.Combine(shared, "alerts.json");
            File.WriteAllText(local, """{"alert_patterns":["LOCAL"],"ignore_patterns":[]}""");
            File.WriteAllText(settings, """{"mattermost_web_hosts":["chat.example.org"],"sound_path":"local.wav"}""");
            File.WriteAllText(Path.Combine(shared, MonitorConfig.SettingsFileName), "invalid");
            const string original = """
                {"rules":{"alert_patterns":["EXTERNAL"],"ignore_patterns":[]},
                 "sound":{"path":"remote.wav"},"mattermost_web_hosts":["remote.example.org"]}
                """;
            File.WriteAllText(external, original);

            var rules = MonitorConfig.Load(local, externalRulesPath: external);
            Check(rules.IsAlert("EXTERNAL") && !rules.IsAlert("LOCAL"), "Use selected rules");
            Check(rules.GetMattermostWebHost(["", "", "chat.example.org"]) == "chat.example.org" &&
                rules.GetMattermostWebHost(["", "", "remote.example.org"]) is null, "Keep local trusted hosts");
            Check(rules.SoundPath == Path.Combine(profile.FullName, "local.wav"), "Keep relative sounds in the profile");
            File.WriteAllText(Path.Combine(profile.FullName, "new.wav"), "");
            MonitorConfig.SaveSoundPath(local, "new.wav", externalRulesPath: external);
            Check(File.ReadAllText(external) == original && MonitorConfig.Load(local).ConfiguredSoundPath == "new.wav",
                "Save sound locally without updating external rules");

            File.WriteAllText(external, """{"alert_patterns":["UPDATED"],"ignore_patterns":[]}""");
            Check(MonitorConfig.Load(local, externalRulesPath: external).IsAlert("UPDATED"), "Reload edited rules");
            File.WriteAllText(external, """{"alert_patterns":["("],"ignore_patterns":[]}""");
            try
            {
                MonitorConfig.Load(local, externalRulesPath: external);
                throw new InvalidOperationException("Invalid rules were accepted");
            }
            catch (InvalidDataException) { count++; }
            File.Delete(external);
            try
            {
                MonitorConfig.Load(local, externalRulesPath: external);
                throw new InvalidOperationException("Missing rules silently fell back to defaults");
            }
            catch (FileNotFoundException) { count++; }
            Check(!File.Exists(external) && MonitorConfig.Load(local).IsAlert("LOCAL"), "Restore the original rules");
            return count;
        }
        finally
        {
            profile.Delete(recursive: true);
        }
    }
}

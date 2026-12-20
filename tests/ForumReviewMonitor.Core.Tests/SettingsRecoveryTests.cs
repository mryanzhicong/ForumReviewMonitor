using ForumReviewMonitor.Core.Models;
using ForumReviewMonitor.Core.Storage;

namespace ForumReviewMonitor.Core.Tests;

internal static class SettingsRecoveryTests
{
    public static void Run(MonitorDataStore store, Action<bool, string> check)
    {
        var folder = Directory.CreateDirectory(Path.Combine(store.DataDirectory, "cfg")).FullName;
        var config = new SettingsStore(folder);
        byte[] original = [1, 3, 5, 8];
        File.WriteAllBytes(config.SettingsFilePath, original);
        var defaults = config.Load();
        check(config.LoadWarning != null && File.ReadAllBytes(config.SettingsFilePath).SequenceEqual(original), "load failure preserves configuration");
        var blocked = Path.Combine(folder, "backups");
        File.WriteAllText(blocked, "fixture");
        try { config.Save(defaults); throw new Exception("unexpected overwrite"); }
        catch (InvalidOperationException) { check(File.ReadAllBytes(config.SettingsFilePath).SequenceEqual(original), "blocked backup protects original settings"); }
        File.Delete(blocked);
        defaults.ThemeMode = "Dark";
        config.Save(defaults);
        check(File.ReadAllBytes(config.RecoveryPath!).SequenceEqual(original), "original bytes backed up before auto-save");
        config.Save(defaults);
        check(Directory.GetFiles(blocked).Length == 1 && config.Load().ThemeMode == "Dark", "normal settings saves resume after protection");
    }
}

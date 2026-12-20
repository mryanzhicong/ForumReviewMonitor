using ForumReviewMonitor.Core.Storage;
using ForumReviewMonitor.Core.Tests;

int passed = 0;
void Assert(bool condition, string name)
{
    if (!condition) throw new Exception("FAIL: " + name);
    Console.WriteLine("PASS: " + name);
    passed++;
}

string tempDir = Path.Combine(Path.GetTempPath(), "ForumReviewMonitor.Core.Tests." + Guid.NewGuid().ToString("N"));
try
{
    var store = new MonitorDataStore(tempDir);
    SettingsRecoveryTests.Run(store, Assert);
    ReminderTests.Run(store, Assert);
    StatusTests.Run(store, Assert);
    await BackfillTests.Run(store, Assert);
    BackupTests.Run(store, Assert);
    await CoreTests.Run(store, Assert);
    await MonitorTests.Run(store, Assert);
    TransferTests.Run(store, Assert);
    Console.WriteLine($"All {passed} assertions passed.");
}
finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    if (Directory.Exists(tempDir))
    {
        try { Directory.Delete(tempDir, recursive: true); } catch { }
    }
}

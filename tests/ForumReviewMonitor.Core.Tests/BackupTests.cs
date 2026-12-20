using ForumReviewMonitor.Core.Models;
using ForumReviewMonitor.Core.Storage;
using Microsoft.Data.Sqlite;

namespace ForumReviewMonitor.Core.Tests;

internal static class BackupTests
{
    internal static void Run(MonitorDataStore store, Action<bool, string> check)
    {
        var site = new Settings { ForumUrl = "https://restore.example/a/" };
        var other = new Settings { ForumUrl = "https://restore.example/b/" };
        var repository = store.ReviewStats;
        var instant = DateTimeOffset.UtcNow;
        var row = new ReviewStatsRecord { Id = 10, Title = "original", FirstSeen = instant, LastStatusAt = instant };
        repository.SaveChanges(site, [row]);
        string original = repository.CreateManualBackup(site);
        var selected = repository.ListBackups(site).Single();
        check(!selected.Legacy && selected.Name == Path.GetFileName(original), "manual backup carries site identity");
        string otherBackup = repository.CreateManualBackup(other);
        string folder = Path.GetDirectoryName(original)!;
        string key = SqliteDatabase.ForumFileKey(site);
        string foreign = Path.Combine(folder, key + "-20010101-000000-0000000.db");
        string invalid = Path.Combine(folder, key + "-20010102-000000-0000000.db");
        string legacy = Path.Combine(folder, key + "-20010103-000000-0000000.db");
        string config = Path.Combine(folder, "settings-test.dat");
        File.Copy(otherBackup, foreign);
        File.WriteAllText(invalid, "not a backup");
        File.WriteAllText(config, "untouched");
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = legacy, Pooling = false }.ToString()))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE review_stats(id INTEGER PRIMARY KEY, type TEXT, title TEXT, author TEXT, post_created_at TEXT,
                  review_queued_at TEXT, first_seen TEXT, completed_observed_at TEXT, server_completed_at TEXT);
                INSERT INTO review_stats VALUES (3,'topic','legacy','test',NULL,NULL,'2020-01-01T00:00:00Z',NULL,NULL);
                """;
            cmd.ExecuteNonQuery();
        }
        var entries = repository.ListBackups(site);
        check(entries.Count == 2 && entries.Single(b => b.Legacy).Name == Path.GetFileName(legacy),
            "exclude corrupt and relabeled foreign backup, retain unmarked historical database");

        void Reject(Action action, string label)
        {
            try { action(); }
            catch (InvalidOperationException) { check(true, label); return; }
            throw new Exception("Unexpected restore: " + label);
        }

        Reject(() => repository.RestoreStats(other, selected, true), "restore rejects another forum");
        Reject(() => repository.RestoreStats(site, selected with { Name = "../" + selected.Name }, false), "restore rejects paths");
        var old = entries.Single(b => b.Legacy);
        Reject(() => repository.RestoreStats(site, old, false), "unmarked database requires confirmation");

        row.Title = "after backup";
        repository.SaveChanges(site, [row, new ReviewStatsRecord { Id = 11, FirstSeen = instant }]);
        var delivered = new DeliveryState();
        delivered.Mark("Windows", [new ReviewItem(99, "topic", "title", "tester", instant)], instant);
        store.DeliveryStates.Save(site, delivered);
        var safety = repository.RestoreStats(site, selected, false);
        check(repository.LoadAll(site).Records.Single().Title == "original", "restore replaces only statistics with selected snapshot");
        check(store.DeliveryStates.Load(site).SentAt["Windows"][99] == instant, "restore preserves live delivery timestamps");
        var undo = repository.ListBackups(site).Single(b => b.Name == Path.GetFileName(safety));
        repository.RestoreStats(site, undo, false);
        check(repository.LoadAll(site).Records.Count == 2, "pre-restore safety backup can undo recovery");
        repository.RestoreStats(site, old, true);
        check(repository.LoadAll(site).Records.Single().Title == "legacy", "verified legacy schema restores without new columns");

        using (var conn = store.Database.OpenConnection(site))
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "CREATE TRIGGER reject_restore BEFORE INSERT ON review_stats BEGIN SELECT RAISE(ABORT,'fixture'); END";
            cmd.ExecuteNonQuery();
            try { repository.RestoreStats(site, selected, false); throw new Exception("unexpected restore"); }
            catch (SqliteException) { check(repository.LoadAll(site).Records.Single().Title == "legacy", "failed restore rolls back deletion"); }
            cmd.CommandText = "DROP TRIGGER reject_restore";
            cmd.ExecuteNonQuery();
        }

        for (int n = 0; n < 11; n++) repository.CreateManualBackup(site);
        check(!File.Exists(original) && repository.ListBackups(site).Count(b => !b.Legacy) == 10, "rotation keeps ten most recent site backups");
        check(new[] { otherBackup, legacy, invalid, foreign, config }.All(File.Exists),
            "rotation leaves other sites, legacy, corrupt and unrelated files unchanged");
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = legacy, Pooling = false }.ToString()))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE review_stats SET title='edited'";
            cmd.ExecuteNonQuery();
        }
        Reject(() => repository.RestoreStats(site, old, true), "restore rejects replaced snapshot even if same path and length");
    }
}

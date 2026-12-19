using ForumReviewMonitor.Core.Clients;
using ForumReviewMonitor.Core.Models;
using ForumReviewMonitor.Core.Services;
using ForumReviewMonitor.Core.Storage;
using Microsoft.Data.Sqlite;

namespace ForumReviewMonitor.Core.Tests;

internal static class TransferTests
{
    internal static void Run(MonitorDataStore store, Action<bool, string> check)
    {
        void Refuse(Action action, string label)
        {
            try { action(); }
            catch (InvalidOperationException) { check(true, label); return; }
            throw new Exception("Unexpected acceptance: " + label);
        }

        var a = new Settings { ForumUrl = "https://board.example/a/", Cookie = "_t=secret" };
        var b = new Settings { ForumUrl = "https://board.example/b/" };
        var first = DateTimeOffset.Parse("2026-06-17T12:34:56.7654321+05:30");
        ReviewStatsRecord Row(long id) => new()
        {
            Id = id, Title = "=2+2,\"测试\"\r\n多行", Author = "'@test", Type = "回复", FirstSeen = first,
            ReviewQueuedAt = first.AddMinutes(-1), PostCreatedAt = first.AddMinutes(-2),
            CompletedAt = first.AddHours(2), ServerCompletedAt = first.AddMinutes(105), BackfillAttempts = 2
        };
        string Export(bool json, params ReviewStatsRecord[] rows)
        {
            using var output = new StringWriter();
            StatisticsTransfer.Write(output, a.BaseUri, rows, json);
            return output.ToString();
        }
        StatisticsFile Read(string data, bool json) => StatisticsTransfer.Read(new StringReader(data), json);
        var row = Row(10);
        foreach (var json in new[] { true, false })
        {
            var label = json ? "JSON" : "CSV";
            string encoded = Export(json, row);
            var file = Read(encoded, json);
            var read = file.Records.Single();
            check(file.Forum == a.BaseUri && !encoded.Contains("secret"), label + " carries forum without credentials");
            check(read.FirstSeen.EqualsExact(first) && read.CompletedAt!.Value.EqualsExact(row.CompletedAt!.Value)
                && read.ServerCompletedAt!.Value.EqualsExact(row.ServerCompletedAt!.Value)
                && read.BackfillAttempts == 2, label + " preserves offsets, ticks, distinct completion times and retries");
            check(read.Title == row.Title && read.Author == row.Author, label + " quotes, formula prefix and multiline roundtrip");
            if (!json) check(encoded.Contains("'=2+2"), "CSV formula protected");
            Refuse(() => Read(encoded.Replace("2026-06-17", "broken"), json), label + " malformed time rejected");
        }
        Refuse(() => Read(Export(true, row).Replace("\"Version\":1", "\"Version\":9"), true), "reject unsupported JSON version");
        Refuse(() => Read("{\"Format\":\"Settings\"}", true), "reject non-statistics JSON");
        var csv = Export(false, row, Row(11));
        int last = csv.LastIndexOf(a.BaseUri.AbsoluteUri, StringComparison.Ordinal);
        Refuse(() => Read(csv[..last] + csv[last..].Replace("/a/", "/b/"), false), "mixed sites rejected within CSV");
        Refuse(() => Read(csv.TrimEnd()[..^1], false), "unterminated CSV rejected");

        using var client = new DiscourseClient();
        var service = new StatisticsService(client, store.ReviewStats);
        var records = Read(Export(true, row, Row(11), Row(11)), true);
        Refuse(() => service.PreviewImport(b, records), "same domain but different forum rejected");
        var local = Row(10);
        local.Title = "本地标题";
        local.FirstSeen = first.AddMinutes(2);
        local.ServerCompletedAt = null;
        store.ReviewStats.SaveChanges(a, [local]);
        var alternative = Row(10);
        alternative.Title = local.Title;
        alternative.ServerCompletedAt = null;
        alternative.CompletedAt = first.AddHours(3);
        check(service.PreviewImport(a, new StatisticsFile(a.BaseUri, [alternative])).Conflicts == 1,
            "conflicting local observations are visible");
        var extreme = Enumerable.Range(0, 4).Select(i => new ReviewStatsRecord
        {
            Id = i + 1, FirstSeen = first, PostCreatedAt = DateTimeOffset.MinValue, CompletedAt = DateTimeOffset.MaxValue
        });
        check(new StatisticsSummary(extreme, null, null, first).Average != "—", "duration average avoids tick overflow");
        var plan = service.PreviewImport(a, records);
        check(plan.Added == 1 && plan.Updated == 1 && plan.Skipped == 1 && plan.ConflictIds.SequenceEqual([10L]), "preview counts including duplicate and conflict");
        check(store.ReviewStats.LoadAll(a).Records.Single().FirstSeen == local.FirstSeen, "preview does not write statistics");
        Refuse(() => service.CommitImport(b, plan, false), "cannot redirect preview to another site");
        var legacy = service.PreviewImport(a, new StatisticsFile(null, [Row(12)]));
        Refuse(() => service.CommitImport(a, legacy, false), "legacy confirmation required");
        records.Records[1].Title = "after preview";
        var result = service.CommitImport(a, plan, false);
        var saved = store.ReviewStats.LoadAll(a).Records.OrderBy(r => r.Id).ToList();
        check(saved.Count == 2 && saved[0].Title == local.Title && saved[0].FirstSeen == first &&
              saved[0].ServerCompletedAt == row.ServerCompletedAt && saved[1].Title == row.Title, "frozen preview, local conflict precedence and earlier first detection");
        check(File.Exists(result.BackupPath), "automatic backup created");
        using (var backup = new SqliteConnection(new SqliteConnectionStringBuilder
              { DataSource = result.BackupPath!, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        {
            backup.Open();
            using var query = backup.CreateCommand();
            query.CommandText = "SELECT COUNT(*) FROM review_stats WHERE server_completed_at IS NULL AND id=10";
            check(Convert.ToInt32(query.ExecuteScalar()) == 1, "backup contains pre-import WAL data");
            query.CommandText = "PRAGMA quick_check";
            check((string?)query.ExecuteScalar() == "ok", "backup integrity checked");
        }
        Refuse(() => service.CommitImport(a, legacy, true), "stale preview rejected");
        var repeat = service.PreviewImport(a, Read(Export(false, row, Row(11)), false));
        check(service.CommitImport(a, repeat, false).BackupPath == null && repeat.Skipped == 2, "no duplicate writes or backups");

        var isolated = new MonitorDataStore(Path.Combine(store.DataDirectory, "io"));
        var blocked = new StatisticsService(client, isolated.ReviewStats);
        isolated.ReviewStats.SaveChanges(a, [local]);
        File.WriteAllText(Path.Combine(isolated.DataDirectory, "backups"), "block test");
        var blockedPlan = blocked.PreviewImport(a, records);
        try { blocked.CommitImport(a, blockedPlan, false); throw new Exception("unexpected commit without backup"); }
        catch (IOException) { check(isolated.ReviewStats.LoadAll(a).Records.Single().FirstSeen == local.FirstSeen, "failed backup aborts all writes"); }

        using var db = store.Database.OpenConnection(a);
        using var cmd = db.CreateCommand();
        cmd.CommandText = "CREATE TRIGGER fail_second BEFORE INSERT ON review_stats WHEN NEW.id=14 BEGIN SELECT RAISE(ABORT,'fixture'); END;";
        cmd.ExecuteNonQuery();
        var fail = service.PreviewImport(a, new StatisticsFile(a.BaseUri, [Row(13), Row(14)]));
        try { service.CommitImport(a, fail, false); throw new Exception("expected failure"); }
        catch (SqliteException) { check(store.ReviewStats.LoadAll(a).Records.Count == 2, "second-row error rolls back first insert"); }
    }
}

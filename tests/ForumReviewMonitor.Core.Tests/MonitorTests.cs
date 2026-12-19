using System.Net;
using ForumReviewMonitor.Core.Clients;
using ForumReviewMonitor.Core.Models;
using ForumReviewMonitor.Core.Services;
using ForumReviewMonitor.Core.Storage;
using Microsoft.Data.Sqlite;

namespace ForumReviewMonitor.Core.Tests;

internal static class MonitorTests
{
    internal static async Task Run(MonitorDataStore store, Action<bool, string> check)
    {
        var site = new Settings { ForumUrl = $"https://{Guid.NewGuid():N}.example/forum/", Cookie = "_t=one" };
        var second = new Settings { ForumUrl = site.ForumUrl.Replace("/forum/", "/other/"), Cookie = "_t=two" };
        var selected = SiteProfileService.Select(site, second, true);
        check(selected.Cookie == second.Cookie && selected.OtherForums.Single().Cookie == site.Cookie, "profile credentials isolated");
        var restored = SiteProfileService.Select(selected, selected.OtherForums[0], true);
        check(restored.BaseUri == site.BaseUri && restored.OtherForums.Single().OtherForums.Count == 0, "switch keeps flat profile list");
        try { SiteProfileService.Select(site, new Settings { ForumUrl = site.ForumUrl.TrimEnd('/') }, true); check(false, "duplicate accepted"); }
        catch (InvalidOperationException) { check(true, "canonical duplicate rejected"); }

        Directory.CreateDirectory(store.DataDirectory);
        string db = store.Database.GetDatabasePath(site);
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db }.ToString()))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE review_stats (id INTEGER PRIMARY KEY, type TEXT NOT NULL, title TEXT NOT NULL, author TEXT NOT NULL,
                post_created_at TEXT, review_queued_at TEXT, first_seen TEXT NOT NULL, completed_observed_at TEXT, server_completed_at TEXT);
                INSERT INTO review_stats VALUES (100,'type','old','tester',null,null,'2025-01-01T00:00:00Z','2025-01-02T00:00:00Z',null);
                CREATE TRIGGER no_delete BEFORE DELETE ON review_stats BEGIN SELECT RAISE(ABORT,'unexpected full delete'); END;
                """;
            cmd.ExecuteNonQuery();
        }
        var legacy = store.ReviewStats.LoadAll(site).Records.Single();
        check(legacy.Title == "old" && legacy.BackfillAttempts == 0, "v1.7.1 database migrates without lost records");
        var now = DateTimeOffset.Now;
        store.ReviewStats.SaveChanges(site, Enumerable.Range(101, 6).Select(id => new ReviewStatsRecord { Id = id, FirstSeen = now, CompletedAt = now }));
        check(store.ReviewStats.LoadAll(site).Records.Count == 7, "incremental writes retain untouched rows");

        var trace = new List<string>();
        static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
        using var client = new DiscourseClient(new FakeHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("review.json"))
            {
                if (req.Headers.GetValues("Cookie").Single() != (path.StartsWith("/forum/") ? site.Cookie : second.Cookie))
                    throw new Exception("wrong credential");
                return Json("""{"reviewables":[{"id":42,"type":"Other","created_at":"2020-01-01T00:00:00Z"}]}""");
            }
            trace.Add(path);
            if (path.EndsWith("/101.json"))
                return Json("""{"reviewable":{"id":101,"status":2},"reviewable_histories":[{"reviewable_history_type":1,"status":2,"created_at":"2026-01-01T00:00:00Z"}]}""");
            return new(HttpStatusCode.NotFound);
        }));
        using var robots = new RobotWebhookClient(new FakeHandler(_ => throw new Exception("unexpected webhook")));
        var notifications = new NotificationService(robots, store.DeliveryStates, (uri, title, _) => trace.Add(uri.AbsolutePath + title));
        var statistics = new StatisticsService(client, store.ReviewStats);
        var monitor = new MonitorService(client, notifications, statistics, store.DeliveryStates, store.ReviewStats);

        var first = await monitor.CheckAsync(site, default);
        check(trace[0] == "/forum/审核提醒" && trace.Count == 6, "notification precedes bounded batch of five details");
        check(first.Stats.Records.Single(r => r.Id == 101).ServerCompletedAt != null, "one failed detail does not discard later results");
        var delta = new List<ReviewStatsRecord>();
        first.Stats.Apply(first.Items, now, delta);
        check(delta.Count == 0, "unchanged snapshot produces no stats writes");

        site.OverdueHours = 1;
        for (int i = 0; i < 6; i++) await monitor.CheckAsync(site, default);
        check(trace.Count(t => t.Contains("审核超时")) == 1 && trace.Count(t => t.Contains("审核提醒")) == 1, "overdue independently delivered once");
        check(trace.Count(t => t.EndsWith("/100.json")) == 3 && trace.Count(t => t.EndsWith("/101.json")) == 1, "persistent retry cap and success suppression");

        await monitor.CheckAsync(second, default);
        check(trace.Last() == "/other/审核提醒" && store.ReviewStats.LoadAll(second).Records.Count == 1, "same review ID isolated by forum");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try { await monitor.CheckAsync(site, cancelled.Token); check(false, "cancellation ignored"); }
        catch (OperationCanceledException) { check(true, "cancellation propagated"); }

        var persisted = store.ReviewStats.LoadAll(site);
        persisted.Apply([new ReviewItem(100, "type", "late", "x", now)], now);
        check(persisted.Records.Single(r => r.Id == 100).BackfillAttempts == 0, "reopening resets retry budget");

        var schedule = new MonitorScheduler();
        var sites = new[] { site, second };
        second.IntervalMinutes = 1;
        var slow = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var hanging = new DiscourseClient(new DelayedHandler(slow.Task));
        var stalled = new MonitorService(
            hanging,
            new NotificationService(robots, store.DeliveryStates, (_, _, _) => { }),
            new StatisticsService(hanging, store.ReviewStats),
            store.DeliveryStates,
            store.ReviewStats);
        check(schedule.Begin(sites, now, true).Length == 2, "manual check reserves both sites");
        var pending = stalled.CheckAsync(site, default);
        await monitor.CheckAsync(second, default);
        schedule.Finish(second, now);
        check(!pending.IsCompleted && schedule.Next(sites) == now.AddMinutes(1), "slow site does not block next due time");
        check(schedule.Begin(sites, now.AddMinutes(1), false).Single() == second, "only fast site scheduled again");
        await monitor.CheckAsync(second, default);
        schedule.Finish(second, now.AddMinutes(1));
        slow.SetException(new TaskCanceledException("simulated timeout"));
        try { await pending; check(false, "missing timeout"); }
        catch (OperationCanceledException) { schedule.Finish(site, now.AddMinutes(1)); }
        check(schedule.Next(sites) == now.AddMinutes(2) && !schedule.For(site).Checking, "timeout releases reservation without changing fast interval");
        check((await monitor.CheckAsync(site, default)).Items.Single().Id == 42, "successful recovery after timeout");

        using var outside = new DiscourseClient(new FakeHandler(_ => Json("""{"reviewables":[{"id":5,"type":"Other"}],"meta":{"load_more_reviewables":"/other/review?offset=1"}}""")));
        try { await outside.FetchAsync(site, default); check(false, "escaped subdirectory"); }
        catch (InvalidOperationException ex) { check(ex.Message.Contains("路径"), "pagination limited to same forum subdirectory"); }

        var day = now.LocalDateTime.Date;
        var rows = new[] { new ReviewStatsRecord { FirstSeen = now, Title = "=1+1" }, new ReviewStatsRecord { FirstSeen = now.AddDays(-45) } };
        var filtered = new StatisticsSummary(rows, day, day, now);
        check(filtered.Rows.Count == 1 && filtered.Trend.Single().Count == 1, "inclusive local dates filter trend and rows");
        var all = new StatisticsSummary(rows, null, null, now);
        check(all.Trend.Count <= 14 && all.Trend.Sum(x => x.Count) == 2, "trend buckets preserve totals");
        using var writer = new StringWriter();
        StatisticsSummary.WriteCsv(writer, filtered.Rows);
        check(writer.ToString().Contains("'=1+1") && writer.ToString().Trim().Split('\n').Length == 2, "filtered CSV neutralizes title formulas");

        // CSV import round-trip & merge
        var csvRecords = new[]
        {
            new ReviewStatsRecord
            {
                Id = 501, Type = "待审主题", Title = "=SUM(A1), \"引号测试\"", Author = "alice",
                PostCreatedAt = now.AddHours(-3), ReviewQueuedAt = now.AddHours(-2), FirstSeen = now.AddHours(-1),
                CompletedAt = now, ServerCompletedAt = now
            },
            new ReviewStatsRecord
            {
                Id = 502, Type = "举报帖子", Title = "进行中条目", Author = "bob",
                FirstSeen = now.AddMinutes(-20)
            }
        };
        using var csvOut = new StringWriter();
        StatisticsSummary.WriteCsv(csvOut, csvRecords);
        using var csvIn = new StringReader(csvOut.ToString());
        var parsedCsv = StatisticsSummary.ReadCsv(csvIn);
        check(parsedCsv.Count == 2 && parsedCsv[0].Title == "=SUM(A1), \"引号测试\"" && parsedCsv[0].ServerCompletedAt != null && parsedCsv[1].CompletedAt == null, "CSV round-trip restores formula titles and completion sources");

        var importSite = new Settings { ForumUrl = $"https://{Guid.NewGuid():N}.example/import/" };
        store.ReviewStats.SaveAll(importSite, new ReviewStats
        {
            Records = [new() { Id = 501, Type = "待审主题", Title = "旧标题", Author = "alice", FirstSeen = now.AddMinutes(-30), CompletedAt = now }]
        });
        var importStatsService = new StatisticsService(client, store.ReviewStats);
        var mergeResult = importStatsService.CommitImport(importSite, importStatsService.PreviewImport(importSite, new StatisticsFile(null, parsedCsv)), allowLegacy: true);
        check(mergeResult.Added == 1 && mergeResult.Updated == 1 && mergeResult.Skipped == 0, "CSV merge adds new rows and enriches existing rows");
        var merged501 = store.ReviewStats.LoadAll(importSite).Records.Single(r => r.Id == 501);
        check(merged501.ServerCompletedAt != null && merged501.PostCreatedAt != null, "CSV merge upgrades local observation with server completion and missing timestamps");
        var repeatMerge = importStatsService.CommitImport(importSite, importStatsService.PreviewImport(importSite, new StatisticsFile(null, parsedCsv)), allowLegacy: true);
        check(repeatMerge.Added == 0 && repeatMerge.Updated == 0 && repeatMerge.Skipped == 2, "re-importing identical CSV skips duplicates");

        try { StatisticsSummary.ReadCsv(new StringReader("A,B,C\n1,2,3\n")); check(false, "invalid CSV header accepted"); }
        catch (InvalidOperationException) { check(true, "invalid CSV header rejected"); }

        // Settings export & import (full + sanitized with local secret preservation)
        var exportSource = new Settings
        {
            ForumUrl = "https://primary.example/",
            Cookie = "_t=primary-secret",
            IntervalMinutes = 10,
            OverdueHours = 6,
            ThemeMode = "Dark",
            CloseToTray = false,
            WeCom = new RobotSettings { Enabled = true, Webhook = "https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=abc" },
            OtherForums = [new Settings { ForumUrl = "https://extra.example/", AuthMode = "API Key", ApiKey = "k-123", IntervalMinutes = 20 }]
        };
        var fullJson = SettingsTransferService.ExportJson(exportSource, includeSecrets: true);
        var fullImported = SettingsTransferService.ParseImportJson(fullJson);
        check(fullImported.SiteCount == 2 && fullImported.IncludesSecrets && fullImported.Settings.Cookie == "_t=primary-secret" && fullImported.Settings.ThemeMode == "Dark" && fullImported.Settings.OtherForums.Single().ApiKey == "k-123", "full config export/import round-trip preserves secrets and multi-site settings");

        var safeJson = SettingsTransferService.ExportJson(exportSource, includeSecrets: false);
        check(!safeJson.Contains("primary-secret") && !safeJson.Contains("k-123") && !safeJson.Contains("key=abc"), "sanitized config export omits all secrets and webhooks");
        var safeImported = SettingsTransferService.ParseImportJson(safeJson, exportSource);
        check(!safeImported.IncludesSecrets && safeImported.PreservedCredentialSites == 2 && safeImported.Settings.Cookie == "_t=primary-secret" && safeImported.Settings.OtherForums.Single().ApiKey == "k-123", "sanitized config import preserves existing local site credentials");

        try { SettingsTransferService.ParseImportJson("{\"Format\":\"OtherApp\",\"Settings\":{}}"); check(false, "foreign config accepted"); }
        catch (InvalidOperationException) { check(true, "foreign config rejected"); }
    }
}

internal sealed class DelayedHandler(Task<HttpResponseMessage> response) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => response.WaitAsync(ct);
}

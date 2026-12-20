using System.Text.Json.Nodes;
using ForumReviewMonitor.Core.Clients;
using ForumReviewMonitor.Core.Models;
using ForumReviewMonitor.Core.Services;
using ForumReviewMonitor.Core.Storage;

namespace ForumReviewMonitor.Core.Tests;

internal static class StatusTests
{
    public static void Run(MonitorDataStore store, Action<bool, string> check)
    {
        var site = new Settings { ForumUrl = "https://status.example/forum/" };
        using var client = new DiscourseClient();
        var service = new StatisticsService(client, store.ReviewStats);
        var start = DateTimeOffset.Parse("2026-03-15T10:00:00.1234567+05:30");
        var item = new ReviewItem(97, "post", "example", "alice", start.AddMinutes(-1));
        ReviewStatsRecord Read() => store.ReviewStats.LoadAll(site).Records.Single();
        StatsImportResult Import(ReviewStatsRecord row) => service.CommitImport(site,
            service.PreviewImport(site, new StatisticsFile(site.BaseUri, [row])), allowLegacy: false);

        service.Record(site, [item], start);
        check(Read().LastStatusAt?.EqualsExact(start) == true, "first pending observation records status timestamp");
        var unchanged = new List<ReviewStatsRecord>();
        store.ReviewStats.LoadAll(site).Apply([item], start.AddMinutes(5), unchanged);
        check(unchanged.Count == 0, "unchanged pending rows do not require writes");
        var complete = start.AddMinutes(10);
        service.Record(site, [], complete);
        var old = Read();
        check(old.LastStatusAt == complete && old.CompletedAt == complete, "leaving queue timestamps completion");
        old.RetryAfter = complete.AddHours(1);
        old.BackfillAttempts = 2;
        store.ReviewStats.SaveChanges(site, [old]);
        check(Read().RetryAfter == old.RetryAfter, "local retry timestamp survives reload");
        foreach (bool json in new[] { false, true })
        {
            using var output = new StringWriter();
            StatisticsTransfer.Write(output, site.BaseUri, [old], json);
            var text = output.ToString();
            var imported = StatisticsTransfer.Read(new StringReader(text), json).Records.Single();
            check(imported.LastStatusAt?.EqualsExact(complete) == true && imported.RetryAfter == null,
                $"status timestamp travels without local retry schedule (JSON={json})");
            if (json)
            {
                var envelope = JsonNode.Parse(text)!;
                envelope["Records"]![0]!.AsObject().Remove("LastPendingAt");
                envelope["Records"]![0]!.AsObject().Remove("LastStatusAt");
                text = envelope.ToJsonString();
            }
            else
            {
                text = string.Join("\n", text.TrimEnd().Split('\n').Select(line => line[..line.LastIndexOf(',', line.LastIndexOf(',') - 1)]));
            }
            check(StatisticsTransfer.Read(new StringReader(text), json).Records.Single().LastStatusAt == null,
                $"pre-timestamp transfer remains readable (JSON={json})");
        }

        var reopened = start.AddMinutes(15);
        service.Record(site, [item], reopened);
        var local = Read();
        check(local.CompletedAt == null && local.LastStatusAt == reopened && local.FirstSeen == start &&
            local.RetryAfter == null && local.BackfillAttempts == 0, "reopen advances status and clears local retries");
        old.ServerCompletedAt = complete.AddSeconds(-5);
        check(Import(old).Updated == 0 && Read().CompletedAt == null, "old completed snapshot cannot close reopened item");
        old.LastStatusAt = null;
        check(Import(old).Updated == 0 && Read().ServerCompletedAt == null, "unknown legacy status cannot close confirmed pending item");
        old.LastStatusAt = reopened;
        check(Import(old).Updated == 0, "equal timestamps prefer pending");

        old.LastStatusAt = old.CompletedAt = start.AddMinutes(20);
        old.ServerCompletedAt = start.AddMinutes(19);
        check(Import(old).Updated == 1 && Read().ServerCompletedAt == old.ServerCompletedAt,
            "newer completion can supersede pending state");
        check(Import(local).Updated == 0, "older pending snapshot cannot reopen newer completion");
        local.LastStatusAt = start.AddMinutes(25);
        check(Import(local).Updated == 1 && Read().CompletedAt == null && Read().ServerCompletedAt == null,
            "newer pending snapshot removes both completion times");
        check(Import(local).Updated == 0 && Read().FirstSeen == start, "status merge is idempotent and preserves first sighting");
        service.Record(site, [item], start.AddMinutes(40));
        old.LastStatusAt = old.CompletedAt = start.AddMinutes(35);
        check(Import(old).Updated == 0 && Read().CompletedAt == null, "fresh pending observation defeats missed completion and reopen");
        service.Record(site, [], start.AddMinutes(45));
        var nextCycle = Read();
        check(Import(old).Updated == 0 && Read().ServerCompletedAt == null, "older cycle cannot supply stale server completion");
        store.ReviewStats.SaveChanges(site, [old]);
        nextCycle.ServerCompletedAt = start.AddMinutes(44);
        check(Import(nextCycle).Updated == 1 && Read().ServerCompletedAt == nextCycle.ServerCompletedAt,
            "later completed cycle replaces both earlier times");
        var observed = start.AddMinutes(60);
        service.Record(site, [item], observed);
        var delayed = new ReviewStatsRecord { Id = item.Id, FirstSeen = start, LastPendingAt = start,
            CompletedAt = observed.AddMinutes(5), LastStatusAt = observed.AddMinutes(5), ServerCompletedAt = observed.AddMinutes(-5) };
        check(Import(delayed).Updated == 0, "delayed prior server completion cannot close newer pending observation");
        delayed.ServerCompletedAt = null;
        Import(delayed);
        check(Read().LastPendingAt == observed, "imported completion retains later local pending observation");
        check(Import(nextCycle).Updated == 0 && Read().ServerCompletedAt == null, "old completion rejected after multi-step merge");
    }
}

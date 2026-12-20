using System.Net;
using ForumReviewMonitor.Core.Clients;
using ForumReviewMonitor.Core.Models;
using ForumReviewMonitor.Core.Services;
using ForumReviewMonitor.Core.Storage;

namespace ForumReviewMonitor.Core.Tests;

internal static class BackfillTests
{
    public static async Task Run(MonitorDataStore store, Action<bool,string> check)
    {
        var site = new Settings { ForumUrl = "https://retry.example/", Cookie = "_t=fake" };
        var now = DateTimeOffset.UtcNow;
        store.ReviewStats.SaveChanges(site, Enumerable.Range(1, 7).Select(id => new ReviewStatsRecord
        {
            Id = id, FirstSeen = now.AddHours(-2), CompletedAt = now, BackfillAttempts = id == 7 ? 3 : 0
        }));
        int calls = 0;
        bool working = false;
        using var client = new DiscourseClient(new FakeHandler(request =>
        {
            calls++;
            var id = long.Parse(request.RequestUri!.Segments.Last().Split('.')[0]);
            if (working) return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"reviewable":{"id":{{id}},"status":2},"reviewable_histories":[{"reviewable_history_type":1,"status":2,"created_at":"2026-01-01T00:00:00Z"}]}""")
            };
            return id switch
            {
                1 => throw new HttpRequestException(),
                2 => throw new TaskCanceledException(),
                3 => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                4 => new HttpResponseMessage(HttpStatusCode.TooManyRequests),
                _ => new HttpResponseMessage(HttpStatusCode.Gone)
            };
        }));
        var service = new StatisticsService(client, store.ReviewStats);
        var warnings = new List<string>();
        await service.BackfillAsync(site, warnings, default);
        var deferred = store.ReviewStats.LoadAll(site).Records.Where(x => x.Id <= 4).ToList();
        check(calls == 4 && deferred.All(x => x.BackfillAttempts == 0 && x.RetryAfter > now),
            "timeouts, network, server errors and rate limits defer without consuming retries");
        check(store.ReviewStats.LoadBackfillBatch(site).Select(x => x.Id).SequenceEqual([5L, 6L]), "deferred items leave room for later rows");
        await service.BackfillAsync(site, warnings, default);
        check(store.ReviewStats.LoadAll(site).Records.Single(x => x.Id == 5).BackfillAttempts == 1,
            "permanent missing detail charges retry budget");
        working = true;
        int reset = await service.RetryMissingAsync(site, warnings, default);
        var result = store.ReviewStats.LoadAll(site).Records;
        check(reset == 5 && result.Count(x => x.ServerCompletedAt != null) == 5 && result.Single(x => x.Id == 7).ServerCompletedAt != null,
            "manual retry requeues exhausted and deferred details with one bounded batch");
        await service.BackfillAsync(site, warnings, default);
        check(store.ReviewStats.LoadAll(site).Records.All(x => x.ServerCompletedAt != null && x.RetryAfter == null), "remaining history recovers automatically");
    }
}

using System.Net;
using System.Text;
using System.Text.Json;
using ForumReviewMonitor.Core.Clients;
using ForumReviewMonitor.Core.Models;
using ForumReviewMonitor.Core.Storage;

namespace ForumReviewMonitor.Core.Tests;

internal static class CoreTests
{
    internal static async Task Run(MonitorDataStore store, Action<bool, string> assert)
    {
        await RunInternal(store, assert);
    }

    private static async Task Throws<T>(Func<Task> action, string name, Action<bool, string> assert) where T : Exception
    {
        try { await action(); }
        catch (T) { assert(true, name); return; }
        throw new Exception("FAIL (did not throw): " + name);
    }

    private static async Task RunInternal(MonitorDataStore store, Action<bool, string> assert)
    {
        var json = """
        {"reviewables":[
          {"id":1,"type":"ReviewableQueuedPost","payload":{"title":"Hello &amp; world"},"created_by_id":7,"created_at":"2026-09-05T01:00:00Z","target_created_at":"2026-09-05T00:30:00Z"},
          {"id":2,"type":"ReviewableFlaggedPost","topic_id":4,"created_by_id":9,"target_created_by_id":7},
          {"id":3,"type":"PluginReviewable","target_created_by":{"username":"plugin-author"}},
          {"id":4,"type":"ReviewableQueuedPost","topic_id":4,"created_by_id":7},
          {"id":5,"type":"ReviewableUser","target_created_by_id":7},
          {"id":6,"type":"ReviewableFlaggedPost","created_by_id":9}
        ],"users":[{"id":7,"username":"alice"},{"id":9,"username":"reporter"}],"topics":[{"id":4,"title":"Existing topic"}],"meta":{"total_rows_reviewables":6}}
        """;
        var page = ReviewParser.Parse(json);
        assert(page.Items.Count == 6 && page.Total == 6, "parse all types");
        assert(page.Items[0].Title == "Hello & world" && page.Items[0].Author == "alice", "queued title and creator");
        assert(page.Items[0].CreatedAt == DateTimeOffset.Parse("2026-09-05T01:00:00Z") && page.Items[0].PostCreatedAt == DateTimeOffset.Parse("2026-09-05T00:30:00Z"), "queue and post timestamps are distinct");
        assert(page.Items[1].Title == "Existing topic" && page.Items[1].Author == "alice", "flagged author is not reporter");
        assert(page.Items[2].Type == "PluginReviewable" && page.Items[2].Author == "plugin-author", "unknown plugin type retained");
        assert(page.Items[3].Type == "待审回复" && page.Items[4].Title == "用户审核：alice", "reply and user handling");
        assert(page.Items[5].Author == "未知作者", "do not misattribute missing author to reporter");
        await Throws<InvalidOperationException>(() => Task.FromResult(ReviewParser.Parse("{\"errors\":[\"login\"]}")), "invalid response is not empty queue", assert);

        var now = DateTimeOffset.UtcNow;
        var one = new ReviewItem(1, "post", "A", "a", null);
        var two = new ReviewItem(2, "post", "B", "b", null);
        var state = new DeliveryState();
        assert(state.Due("Windows", [one], 0, now).Count == 1, "first snapshot notifies");
        state.Mark("Windows", [one], now);
        assert(state.Due("Windows", [one], 0, now).Count == 0, "unchanged item suppressed");
        assert(state.Due("Windows", [two], 0, now).Single().Id == 2, "same count new ID notifies");
        assert(state.Due("飞书", [one], 0, now).Count == 1, "channel failure independent");
        assert(state.Due("Windows", [one], 30, now.AddMinutes(31)).Count == 1, "optional repeat reminder");
        state = JsonSerializer.Deserialize<DeliveryState>(JsonSerializer.Serialize(state))!;
        assert(state.Due("Windows", [one], 0, now).Count == 0, "dedup survives restart");
        state.Prune([]);
        assert(state.Due("Windows", [one], 0, now).Count == 1, "returned pending item notifies again");

        var t0 = DateTimeOffset.UtcNow;
        var statsData = new ReviewStats();
        statsData.Apply([new ReviewItem(1, "待审主题", "A", "a", t0.AddMinutes(-30)), new ReviewItem(2, "待审回复", "B", "b", null)], t0);
        assert(statsData.Records.Count == 2 && statsData.Records.All(r => r.CompletedAt == null) && statsData.Records[1].FirstSeen == t0, "stats records first sight of pending items");
        statsData.Apply([new ReviewItem(1, "待审主题", "A", "a", t0.AddMinutes(-30))], t0.AddMinutes(15));
        var completedRecord = statsData.Records.Single(r => r.Id == 2);
        assert(completedRecord.CompletedAt == t0.AddMinutes(15) && completedRecord.Duration == TimeSpan.FromMinutes(15), "missing post time falls back to first seen");
        statsData.Apply([new ReviewItem(1, "待审主题", "A", "a", t0.AddMinutes(-30)), new ReviewItem(2, "待审回复", "B", "b", null)], t0.AddMinutes(30));
        assert(statsData.Records.Single(r => r.Id == 2).CompletedAt == null, "reopened item returns to pending");
        statsData.Apply([new ReviewItem(2, "待审回复", "B", "b", null)], t0.AddMinutes(45));
        var first = statsData.Records.Single(r => r.Id == 1);
        assert(first.CompletedAt == t0.AddMinutes(45) && first.Duration == TimeSpan.FromMinutes(75), "duration measures post creation to completion");
        statsData = JsonSerializer.Deserialize<ReviewStats>(JsonSerializer.Serialize(statsData))!;
        assert(statsData.Records.Count == 2 && statsData.Records.Single(r => r.Id == 1).Duration == TimeSpan.FromMinutes(75), "stats survive restart");

        var completion = ReviewParser.ParseCompletionTime("""{"reviewable":{"id":1,"status":2,"reviewable_history_ids":[7,8]},"reviewable_histories":[{"id":7,"reviewable_history_type":0,"status":0,"created_at":"2026-09-05T01:00:00Z"},{"id":8,"reviewable_history_type":1,"status":2,"created_at":"2026-09-05T02:00:00Z"}],"reviewable_scores":[{"reviewed_at":"2026-09-05T02:05:00Z"}]}""", 1);
        assert(completion == DateTimeOffset.Parse("2026-09-05T02:00:00Z"), "server status transition is preferred over score timestamps");
        assert(ReviewParser.ParseCompletionTime("""{"reviewable":{"id":2,"status":1},"reviewable_scores":[{"reviewed_at":"2026-09-05T03:00:00Z"}]}""", 2) == DateTimeOffset.Parse("2026-09-05T03:00:00Z"), "score timestamp is fallback when history is absent");
        assert(ReviewParser.ParseCompletionTime("""{"reviewable":{"id":3,"status":0},"reviewable_histories":[{"reviewable_history_type":1,"status":1,"created_at":"2026-09-05T03:00:00Z"}]}""", 3) == null, "pending item has no completion time");

        var databaseSettings = new Settings { ForumUrl = "https://stats-test.example/" };
        var databaseStats = new ReviewStats
        {
            Records = [new() { Id = 99, Type = "待审主题", Title = "SQLite 记录", Author = "tester", FirstSeen = t0, ReviewQueuedAt = t0.AddMinutes(-5), CompletedAt = t0, ServerCompletedAt = t0.AddMinutes(-1) }]
        };
        store.ReviewStats.SaveAll(databaseSettings, databaseStats);
        var databaseState = new DeliveryState();
        databaseState.Mark("Windows", [new ReviewItem(99, "待审主题", "SQLite 记录", "tester", t0)], t0);
        store.DeliveryStates.Save(databaseSettings, databaseState);
        assert(store.ReviewStats.LoadAll(databaseSettings).Records.Single().ServerCompletedAt == t0.AddMinutes(-1), "SQLite preserves statistics timestamps");
        assert(store.DeliveryStates.Load(databaseSettings).Delivered["Windows"].SetEquals([99]), "SQLite preserves notification deduplication state");

        var settings = new Settings { Cookie = "_t=test", ForumUrl = "https://forum.openeuler.org/" };
        var authOnly = new Settings { Cookie = "_t=test", IntervalMinutes = -1, WeCom = new() { Enabled = true, Webhook = "invalid" } };
        authOnly.ValidateAuthentication();
        assert(true, "authentication validation independent of monitor and webhook settings");
        await Throws<InvalidOperationException>(() => { new Settings().ValidateAuthentication(); return Task.CompletedTask; }, "empty credentials produce explicit failure", assert);
        await Throws<InvalidOperationException>(() => { new Settings { AuthMode = "API Key", Cookie = "existing-cookie" }.ValidateAuthentication(); return Task.CompletedTask; }, "API mode requires API key even when Cookie exists", assert);

        int calls = 0;
        using (var client = new DiscourseClient(new FakeHandler(request =>
        {
            calls++;
            assert(request.Headers.GetValues("Cookie").Single() == "_t=test", "cookie header attached");
            if (calls == 1) return Reply("""{"reviewables":[{"id":10,"type":"Other"}],"meta":{"total_rows_reviewables":2,"load_more_reviewables":"/review?status=pending&offset=10"}}""");
            assert(request.RequestUri!.AbsolutePath == "/review.json" && request.RequestUri.Query.Contains("offset=10"), "pagination follows server cursor as JSON");
            return Reply("""{"reviewables":[{"id":11,"type":"Other"}],"meta":{"total_rows_reviewables":2}}""");
        }))) assert((await client.FetchAsync(settings, default)).Count == 2 && calls == 2, "fetch all pages");

        using (var client = new DiscourseClient(new FakeHandler(_ => Reply("""{"reviewables":[],"meta":{"total_rows_reviewables":4}}"""))))
            await Throws<InvalidOperationException>(() => client.FetchAsync(settings, default), "incomplete snapshot rejected", assert);
        using (var client = new DiscourseClient(new FakeHandler(_ => new(HttpStatusCode.Forbidden))))
            await Throws<AuthenticationException>(() => client.FetchAsync(settings, default), "403 requires credentials", assert);
        using (var client = new DiscourseClient(new FakeHandler(_ => Reply("<html>login</html>"))))
            await Throws<AuthenticationException>(() => client.FetchAsync(settings, default), "HTML login not parsed as zero", assert);
        using (var client = new DiscourseClient(new FakeHandler(_ => Reply("""{"reviewables":[{"id":1}],"meta":{"load_more_reviewables":"https://evil.example/review?offset=10"}}"""))))
            await Throws<InvalidOperationException>(() => client.FetchAsync(settings, default), "cross origin pagination cannot leak cookie", assert);
        using (var client = new DiscourseClient(new FakeHandler(request =>
        {
            var id = long.Parse(request.RequestUri!.Segments[^1].Replace(".json", ""));
            assert(id is 10 or 11, "completion details query requested IDs");
            return Reply($$"""{"reviewable":{"id":{{id}},"status":2},"reviewable_histories":[{"reviewable_history_type":1,"status":2,"created_at":"2026-09-05T0{{id - 8}}:00:00Z"}]}""");
        })))
        {
            var completionTimes = await client.FetchCompletionTimesAsync(settings, [10, 11], default);
            assert(completionTimes.Count == 2 && completionTimes[11] == DateTimeOffset.Parse("2026-09-05T03:00:00Z"), "completion history parsed by reviewable ID");
        }

        settings.AuthMode = "API Key";
        settings.ApiKey = "test-key";
        settings.ApiUsername = "moderator";
        using (var client = new DiscourseClient(new FakeHandler(request =>
        {
            assert(!request.Headers.Contains("Cookie") && request.Headers.GetValues("Api-Key").Single() == "test-key" && request.Headers.GetValues("Api-Username").Single() == "moderator", "API key mode never sends Cookie");
            return Reply("""{"reviewables":[],"meta":{"total_rows_reviewables":0}}""");
        }))) await client.FetchAsync(settings, default);

        var bot = new RobotSettings { Enabled = true, Webhook = "https://open.feishu.cn/open-apis/bot/v2/hook/test", Secret = "test-secret" };
        var built = RobotWebhookClient.Build("飞书", bot, "测试", DateTimeOffset.FromUnixTimeSeconds(1600000000));
        using (var doc = JsonDocument.Parse(built.Json))
        {
            assert(doc.RootElement.GetProperty("timestamp").GetString() == "1600000000" && doc.RootElement.GetProperty("content").GetProperty("text").GetString() == "测试", "Feishu payload timestamp and text");
        }
        assert(RobotWebhookClient.DingSign("test-secret", 1600000000000).Length == 44 && RobotWebhookClient.FeishuSign("test-secret", 1600000000).Length == 44, "signatures base64 SHA256 length");
        using (var client = new RobotWebhookClient(new FakeHandler(_ => Reply("{\"code\":19024}"))))
            await Throws<InvalidOperationException>(() => client.SendAsync("飞书", bot, "test", default), "HTTP 200 business error is failure", assert);
        using (var client = new RobotWebhookClient(new FakeHandler(_ => Reply("{}"))))
            await Throws<InvalidOperationException>(() => client.SendAsync("飞书", bot, "test", default), "missing acknowledgement is failure", assert);
        using (var client = new RobotWebhookClient(new FakeHandler(_ => Reply("{\"errcode\":0}"))))
            await client.SendAsync("企业微信", bot, "test", default);
        assert(true, "WeCom successful acknowledgement");

        if (OperatingSystem.IsWindows())
        {
            var clear = Encoding.UTF8.GetBytes("private-cookie-value");
            var encrypted = DpapiProtector.Transform(clear, true);
            assert(!encrypted.SequenceEqual(clear) && DpapiProtector.Transform(encrypted, false).SequenceEqual(clear), "Windows DPAPI roundtrip");
        }
    }

    internal static HttpResponseMessage Reply(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };
}

internal sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(respond(request));
}

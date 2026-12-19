using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using ForumReviewMonitor.Core.Models;

namespace ForumReviewMonitor.Core.Clients;

public static class ReviewParser
{
    public static ReviewPage Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("reviewables", out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("响应缺少审核列表；请检查认证、接口地址或论坛版本。");
        var users = Map(root, "users");
        var topics = Map(root, "topics");
        var items = new List<ReviewItem>();
        foreach (var row in rows.EnumerateArray())
        {
            var id = Number(row, "id") ?? throw new InvalidOperationException("审核项缺少 ID，已停止本次检查以避免漏报。");
            var payload = Object(row, "payload");
            var topic = Object(row, "topic");
            if (topic.ValueKind != JsonValueKind.Object && Number(row, "topic_id") is long topicId) topics.TryGetValue(topicId, out topic);
            var author = Object(row, "target_created_by");
            var authorId = Number(row, "target_created_by_id") ?? Number(row, "target_created_by");
            if (author.ValueKind != JsonValueKind.Object && authorId is long uid) users.TryGetValue(uid, out author);
            var type = Text(row, "type") ?? "未知类型";
            // For flagged content created_by can be the reporter; never label that person as its author.
            if (author.ValueKind != JsonValueKind.Object && type == "ReviewableQueuedPost")
            {
                author = Object(row, "created_by");
                var creatorId = Number(row, "created_by_id") ?? Number(row, "created_by");
                if (author.ValueKind != JsonValueKind.Object && creatorId is long cid) users.TryGetValue(cid, out author);
            }
            string authorName = Text(author, "username") ?? Text(payload, "username") ?? "未知作者";
            string title = Text(payload, "title") ?? Text(topic, "title") ?? Text(row, "title") ?? Text(row, "fancy_title")
                ?? (type == "ReviewableUser" ? "用户审核：" + authorName : "审核项 #" + id);
            string label = type switch
            {
                "ReviewableQueuedPost" => Number(row, "topic_id") is null ? "待审主题" : "待审回复",
                "ReviewableFlaggedPost" => "举报帖子",
                "ReviewableUser" => "用户审核",
                _ => type
            };
            DateTimeOffset? created = DateTimeOffset.TryParse(Text(row, "created_at"), out var date) ? date : null;
            DateTimeOffset? postCreated = DateTimeOffset.TryParse(Text(row, "target_created_at"), out var targetDate) ? targetDate : null;
            items.Add(new(id, label, WebUtility.HtmlDecode(title), authorName, created, postCreated));
        }
        var meta = Object(root, "meta");
        return new(items, Text(meta, "load_more_reviewables"), (int?)Number(meta, "total_rows_reviewables"));
    }

    public static DateTimeOffset? ParseCompletionTime(string json, long expectedId)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var reviewable = Object(root, "reviewable");
        if (Number(reviewable, "id") != expectedId)
            throw new InvalidOperationException("审核详情响应缺少对应审核项。");
        if (Number(reviewable, "status") == 0 || string.Equals(Text(reviewable, "status"), "pending", StringComparison.OrdinalIgnoreCase))
            return null;

        // Discourse side-loads histories and scores at the response root, not inside reviewable.
        var transitions = Array(root, "reviewable_histories")
            .Where(history => Number(history, "reviewable_history_type") == 1 && Number(history, "status") != 0)
            .Select(history => Date(history, "created_at"))
            .Where(date => date.HasValue)
            .Select(date => date!.Value)
            .ToList();
        if (transitions.Count > 0) return transitions.Max();

        var reviewed = Array(root, "reviewable_scores")
            .Select(score => Date(score, "reviewed_at"))
            .Where(date => date.HasValue)
            .Select(date => date!.Value)
            .ToList();
        return reviewed.Count > 0 ? reviewed.Max() : null;
    }

    private static Dictionary<long, JsonElement> Map(JsonElement root, string key)
    {
        var result = new Dictionary<long, JsonElement>();
        if (root.TryGetProperty(key, out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var value in list.EnumerateArray())
            {
                if (Number(value, "id") is long id) result[id] = value;
            }
        }
        return result;
    }

    private static IEnumerable<JsonElement> Array(JsonElement value, string key)
    {
        var child = Object(value, key);
        return child.ValueKind == JsonValueKind.Array ? child.EnumerateArray() : Enumerable.Empty<JsonElement>();
    }

    public static JsonElement Object(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var child) ? child : default;

    public static string? Text(JsonElement value, string key)
    {
        var child = Object(value, key);
        return child.ValueKind == JsonValueKind.String ? child.GetString() : null;
    }

    private static DateTimeOffset? Date(JsonElement value, string key) =>
        DateTimeOffset.TryParse(Text(value, key), out var date) ? date : null;

    public static long? Number(JsonElement value, string key)
    {
        var child = Object(value, key);
        if (child.ValueKind == JsonValueKind.Number && child.TryGetInt64(out long n)) return n;
        if (child.ValueKind == JsonValueKind.String && long.TryParse(child.GetString(), out n)) return n;
        return null;
    }
}

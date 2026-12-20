using System;
using System.Collections.Generic;
using System.Linq;

namespace ForumReviewMonitor.Core.Models;

public sealed class ReviewStatsRecord
{
    public long Id { get; set; }
    public string Type { get; set; } = "";
    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public DateTimeOffset? PostCreatedAt { get; set; }
    public DateTimeOffset? ReviewQueuedAt { get; set; }
    public DateTimeOffset FirstSeen { get; set; }
    public DateTimeOffset? CompletedAt { get; set; } // 首次观察到已完成的时间
    public DateTimeOffset? ServerCompletedAt { get; set; }
    // Timestamp of the locally observed status, independent of the first sighting and server history.
    public DateTimeOffset? LastStatusAt { get; set; }
    // For a completed row, distinguish the last pending observation from a prior review cycle.
    public DateTimeOffset? LastPendingAt { get; set; }
    public int BackfillAttempts { get; set; }
    public DateTimeOffset? RetryAfter { get; set; }

    public DateTimeOffset? EffectiveCompletedAt => ServerCompletedAt ?? CompletedAt;
    public TimeSpan? Duration => EffectiveCompletedAt is DateTimeOffset done ? done - (PostCreatedAt ?? ReviewQueuedAt ?? FirstSeen) : null;
    public string PostCreatedText => PostCreatedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "—";
    public string QueuedText => ReviewQueuedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "—";
    public string DetectedText => FirstSeen.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public string CompletedText => EffectiveCompletedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "—";
    public string CompletionSourceText => ServerCompletedAt != null ? "服务端" : CompletedAt != null ? "本地观察" : "—";
    public string DurationText => Duration is TimeSpan span ? FormatDuration(span) : "—";

    public static string FormatDuration(TimeSpan span)
    {
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        if (span.TotalMinutes < 1) return $"{(int)span.TotalSeconds} 秒";
        if (span.TotalHours < 1) return $"{(int)span.TotalMinutes} 分钟";
        if (span.TotalDays < 1) return $"{(int)span.TotalHours} 小时 {(int)span.TotalMinutes % 60} 分";
        return $"{(int)span.TotalDays} 天 {(int)span.TotalHours % 24} 小时";
    }
}

public sealed class ReviewStats
{
    public List<ReviewStatsRecord> Records { get; set; } = new();

    public List<ReviewStatsRecord> Apply(List<ReviewItem> current, DateTimeOffset now) => Apply(current, now, null);

    public List<ReviewStatsRecord> Apply(List<ReviewItem> current, DateTimeOffset now, ICollection<ReviewStatsRecord>? changed)
    {
        var newlyCompleted = new List<ReviewStatsRecord>();
        var currentIds = current.Select(x => x.Id).ToHashSet();
        var map = new Dictionary<long, ReviewStatsRecord>();
        foreach (var record in Records)
        {
            if (currentIds.Contains(record.Id))
            {
                map.TryAdd(record.Id, record);
            }
            else if (record.CompletedAt == null)
            {
                record.LastPendingAt = record.LastStatusAt;
                record.CompletedAt = now;
                record.LastStatusAt = now;
                record.BackfillAttempts = 0;
                record.RetryAfter = null;
                newlyCompleted.Add(record);
                changed?.Add(record);
            }
        }
        foreach (var item in current)
        {
            if (map.TryGetValue(item.Id, out var record))
            {
                if (record.CompletedAt == null && record.LastStatusAt.HasValue &&
                    record.Type == item.Type && record.Title == item.Title &&
                    record.Author == item.Author && (record.ReviewQueuedAt != null || item.CreatedAt == null) &&
                    (record.PostCreatedAt != null || item.PostCreatedAt == null))
                    continue;
                record.Type = item.Type;
                record.Title = item.Title;
                record.Author = item.Author;
                record.ReviewQueuedAt ??= item.CreatedAt;
                record.PostCreatedAt ??= item.PostCreatedAt;
                if (record.CompletedAt != null || record.LastStatusAt == null) record.LastStatusAt = now;
                record.LastPendingAt = null;
                record.CompletedAt = null;
                record.ServerCompletedAt = null;
                record.BackfillAttempts = 0;
                record.RetryAfter = null;
            }
            else
            {
                record = new ReviewStatsRecord
                {
                    Id = item.Id,
                    Type = item.Type,
                    Title = item.Title,
                    Author = item.Author,
                    ReviewQueuedAt = item.CreatedAt,
                    PostCreatedAt = item.PostCreatedAt,
                    FirstSeen = now,
                    LastStatusAt = now
                };
                Records.Add(record);
                map.Add(item.Id, record);
            }
            changed?.Add(record);
        }
        return newlyCompleted;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using ForumReviewMonitor.Core.Models;

namespace ForumReviewMonitor.Core.Services;

public sealed record StatsImportResult(int Added, int Updated, int Skipped, ReviewStats Stats, string? BackupPath);

public sealed class StatsImportPlan
{
    public Uri Forum { get; }
    public bool IsLegacy { get; }
    public int Added { get; }
    public int Updated { get; }
    public int Skipped { get; }
    public int Conflicts => ConflictIds.Count;
    public IReadOnlyList<long> ConflictIds { get; }

    private readonly Dictionary<long, Row> original;
    private readonly Dictionary<long, Row> merged;
    private readonly List<Row> changes;

    internal IEnumerable<ReviewStatsRecord> Changes => changes.Select(row => row.ToRecord());
    internal ReviewStats MergedStats => new() { Records = merged.Values.Select(row => row.ToRecord()).ToList() };

    internal StatsImportPlan(Uri forum, StatisticsFile file, ReviewStats local)
    {
        Forum = forum;
        IsLegacy = file.Forum == null;
        original = local.Records.ToDictionary(r => r.Id, Row.From);
        merged = new(original);
        var conflicts = new HashSet<long>();
        foreach (var item in file.Records)
        {
            if (item == null || item.Id <= 0 || item.FirstSeen == DateTimeOffset.MinValue ||
                item.Type == null || item.Title == null || item.Author == null || item.BackfillAttempts < 0)
                throw new InvalidOperationException("统计文件包含无效的记录，请检查后重新导入。");

            var incoming = Row.From(item) with { RetryAfter = null };
            if (incoming.CompletedAt == null && incoming.ServerCompletedAt != null)
                incoming = incoming with { CompletedAt = incoming.ServerCompletedAt };
            if (merged.TryGetValue(item.Id, out var existing))
            {
                if (existing.ConflictsWith(incoming)) conflicts.Add(item.Id);
                merged[item.Id] = existing.Enrich(incoming);
            }
            else
            {
                merged.Add(item.Id, incoming);
            }
        }

        // A duplicate ID contributes at most one write, even if several rows filled different fields.
        changes = merged.Values.Where(row => !original.TryGetValue(row.Id, out var old) || old != row).ToList();
        Added = merged.Count - original.Count;
        Updated = changes.Count - Added;
        Skipped = file.Records.Count - changes.Count;
        ConflictIds = conflicts.Order().ToList().AsReadOnly();
    }

    internal void VerifySnapshot(ReviewStats latest)
    {
        if (latest.Records.Count != original.Count ||
            latest.Records.Any(r => !original.TryGetValue(r.Id, out var old) || old != Row.From(r)))
            throw new InvalidOperationException("预览后本地统计已变化，请重新预览后再导入。");
    }

    // Keep the preview independent of the caller's mutable file and dashboard records.
    private sealed record Row(long Id, string Type, string Title, string Author, DateTimeOffset? PostCreatedAt,
        DateTimeOffset? ReviewQueuedAt, DateTimeOffset FirstSeen, DateTimeOffset? CompletedAt,
        DateTimeOffset? ServerCompletedAt, int BackfillAttempts, DateTimeOffset? LastStatusAt,
        DateTimeOffset? RetryAfter, DateTimeOffset? LastPendingAt)
    {
        public static Row From(ReviewStatsRecord r) => new(r.Id, r.Type, r.Title, r.Author, r.PostCreatedAt,
            r.ReviewQueuedAt, r.FirstSeen, r.CompletedAt, r.ServerCompletedAt, r.BackfillAttempts,
            r.LastStatusAt, r.RetryAfter, r.LastPendingAt);

        public ReviewStatsRecord ToRecord() => new()
        {
            Id = Id, Type = Type, Title = Title, Author = Author, PostCreatedAt = PostCreatedAt,
            ReviewQueuedAt = ReviewQueuedAt, FirstSeen = FirstSeen, CompletedAt = CompletedAt,
            ServerCompletedAt = ServerCompletedAt, BackfillAttempts = BackfillAttempts,
            LastStatusAt = LastStatusAt, RetryAfter = RetryAfter, LastPendingAt = LastPendingAt
        };

        public bool ConflictsWith(Row other)
        {
            static bool Different(string a, string b) =>
                !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) && a != b;
            static bool DifferentTime(DateTimeOffset? a, DateTimeOffset? b) =>
                a.HasValue && b.HasValue && a != b;

            return Different(Type, other.Type) || Different(Title, other.Title) || Different(Author, other.Author) ||
                   DifferentTime(PostCreatedAt, other.PostCreatedAt) || DifferentTime(ReviewQueuedAt, other.ReviewQueuedAt) ||
                   DifferentTime(ServerCompletedAt, other.ServerCompletedAt) ||
                   (ServerCompletedAt == null && other.ServerCompletedAt == null && DifferentTime(CompletedAt, other.CompletedAt)) ||
                   CompletedAt.HasValue != other.CompletedAt.HasValue;
        }

        public Row Enrich(Row incoming)
        {
            static string Fill(string local, string value) =>
                string.IsNullOrWhiteSpace(local) && !string.IsNullOrWhiteSpace(value) ? value : local;

            var enriched = this with
            {
                Type = Fill(Type, incoming.Type),
                Title = Fill(Title, incoming.Title),
                Author = Fill(Author, incoming.Author),
                PostCreatedAt = PostCreatedAt ?? incoming.PostCreatedAt,
                ReviewQueuedAt = ReviewQueuedAt ?? incoming.ReviewQueuedAt,
                FirstSeen = FirstSeen == DateTimeOffset.MinValue || incoming.FirstSeen < FirstSeen ? incoming.FirstSeen : FirstSeen
            };
            if (CompletedAt.HasValue == incoming.CompletedAt.HasValue)
            {
                if (CompletedAt.HasValue)
                {
                    if ((incoming.ServerCompletedAt ?? incoming.CompletedAt) <= LastPendingAt) return enriched;
                    if ((ServerCompletedAt ?? CompletedAt) <= incoming.LastPendingAt)
                        return enriched.WithStatus(incoming);
                }
                // Same cycle: an older export can still supply missing metadata.
                return enriched with
                {
                    LastStatusAt = LastStatusAt == null || incoming.LastStatusAt > LastStatusAt
                        ? incoming.LastStatusAt : LastStatusAt,
                    LastPendingAt = LastPendingAt == null || incoming.LastPendingAt > LastPendingAt
                        ? incoming.LastPendingAt : LastPendingAt,
                    ServerCompletedAt = ServerCompletedAt ?? incoming.ServerCompletedAt,
                    RetryAfter = incoming.ServerCompletedAt.HasValue ? null : RetryAfter
                };
            }

            // Older files have no transition time. They may enrich metadata but cannot
            // replace a status confirmed by a newer monitor, especially after a re-open.
            if (incoming.LastStatusAt == null && LastStatusAt != null) return enriched;
            if (CompletedAt == null && incoming.ServerCompletedAt <= LastStatusAt) return enriched;
            if (incoming.CompletedAt == null && ServerCompletedAt <= incoming.LastStatusAt)
                return enriched.WithStatus(incoming);
            var localStamp = LastStatusAt ?? CompletedAt ?? FirstSeen;
            var incomingStamp = incoming.LastStatusAt ?? incoming.CompletedAt ?? incoming.FirstSeen;
            if (incomingStamp < localStamp || (incomingStamp == localStamp && incoming.CompletedAt.HasValue))
                return enriched;
            return enriched.WithStatus(incoming);
        }

        private Row WithStatus(Row incoming)
        {
            var pending = incoming.LastPendingAt;
            if (CompletedAt == null && (pending == null || LastStatusAt > pending))
                pending = LastStatusAt;
            return this with
            {
                LastPendingAt = incoming.CompletedAt.HasValue ? pending : null,
                LastStatusAt = incoming.LastStatusAt,
                CompletedAt = incoming.CompletedAt,
                ServerCompletedAt = incoming.ServerCompletedAt,
                BackfillAttempts = 0,
                RetryAfter = null
            };
        }
    }
}

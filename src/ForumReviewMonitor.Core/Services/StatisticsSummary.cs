using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ForumReviewMonitor.Core.Models;

namespace ForumReviewMonitor.Core.Services;

/// <summary>The dashboard and CSV use one cohort, selected by local date of first detection.</summary>
public sealed class StatisticsSummary
{
    public IReadOnlyList<ReviewStatsRecord> Rows { get; }
    public IReadOnlyList<TrendBucket> Trend { get; }
    public IReadOnlyList<TimeSpan> Durations { get; }
    public int Pending { get; }
    public string Average { get; } = "—";
    public string Median { get; } = "—";
    public string Longest { get; } = "—";

    public StatisticsSummary(IEnumerable<ReviewStatsRecord> records, DateTime? from, DateTime? to, DateTimeOffset now)
    {
        Rows = records.Where(record =>
            {
                var date = record.FirstSeen.LocalDateTime.Date;
                return (!from.HasValue || date >= from.Value.Date) && (!to.HasValue || date <= to.Value.Date);
            })
            .OrderBy(r => r.CompletedAt.HasValue)
            .ThenByDescending(r => r.EffectiveCompletedAt ?? r.FirstSeen)
            .ToList();
        Pending = Rows.Count(r => !r.CompletedAt.HasValue);
        if (Pending > 0)
            Longest = ReviewStatsRecord.FormatDuration(now - Rows.Take(Pending).Min(r => r.PostCreatedAt ?? r.ReviewQueuedAt ?? r.FirstSeen));

        Durations = Rows.Skip(Pending).Select(r => r.Duration!.Value)
            .Select(span => span < TimeSpan.Zero ? TimeSpan.Zero : span)
            .Order()
            .ToList();
        if (Durations.Count > 0)
        {
            Average = ReviewStatsRecord.FormatDuration(TimeSpan.FromTicks((long)Durations.Average(d => (decimal)d.Ticks)));
            var first = Durations[(Durations.Count - 1) / 2];
            var second = Durations[Durations.Count / 2];
            Median = ReviewStatsRecord.FormatDuration(first + TimeSpan.FromTicks((second - first).Ticks / 2));
        }
        Trend = BuildTrend(from?.Date, to?.Date);
    }

    private IReadOnlyList<TrendBucket> BuildTrend(DateTime? from, DateTime? to)
    {
        if (Rows.Count == 0) return [];
        DateTime start = from ?? Rows.Min(r => r.FirstSeen.LocalDateTime.Date);
        DateTime end = to ?? Rows.Max(r => r.FirstSeen.LocalDateTime.Date);
        int days = (end - start).Days + 1;
        // Limit rendered columns, even for an unbounded multi-year selection.
        int width = (days + 13) / 14;
        int[] counts = new int[(days + width - 1) / width];
        foreach (var row in Rows)
            counts[(row.FirstSeen.LocalDateTime.Date - start).Days / width]++;
        return counts.Select((count, i) =>
            new TrendBucket(start.AddDays(i * width), start.AddDays(Math.Min(days, (i + 1) * width) - 1), count)).ToList();
    }

    // Compatibility API for callers that have no forum identity.
    public static void WriteCsv(TextWriter writer, IEnumerable<ReviewStatsRecord> rows) =>
        StatisticsTransfer.WriteLegacyCsv(writer, rows);

    public static List<ReviewStatsRecord> ReadCsv(TextReader reader) =>
        StatisticsTransfer.Read(reader, json: false).Records;
}

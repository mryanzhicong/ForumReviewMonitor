using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ForumReviewMonitor.Core.Models;

namespace ForumReviewMonitor.Core.Services;

// Only a legacy CSV may lack an origin. Its destination must be confirmed by the user.
public sealed record StatisticsFile(Uri? Forum, List<ReviewStatsRecord> Records);

public static class StatisticsTransfer
{
    public const int MaxCharacters = 32 * 1024 * 1024;
    public const int MaxRecords = 100_000;
    private const string Format = "ForumReviewMonitor.Statistics";
    private const string LegacyHeader = "ID,类型,标题,作者,发帖时间,进入审核列表时间,检测到时间,处理完成时间,完成时间来源,耗时";
    private const string SiteHeader = LegacyHeader + ",本地观察完成时间,服务端完成时间,补查次数,论坛地址";
    private const string StatusHeader = SiteHeader + ",状态更新时间";
    private const string Header = StatusHeader + ",完成前最后待审时间";
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        MaxDepth = 5,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    // Explicit field list keeps settings, credentials and derived display strings out of the file.
    private sealed record Envelope(string Format, int Version, string Forum, JsonElement Records);
    private sealed record Row(long Id, string Type, string Title, string Author, string? PostCreatedAt,
        string? ReviewQueuedAt, string FirstSeen, string? CompletedAt, string? ServerCompletedAt,
        int BackfillAttempts, string? LastStatusAt = null, string? LastPendingAt = null)
    {
        public static Row From(ReviewStatsRecord r) => new(r.Id, r.Type, r.Title, r.Author, Iso(r.PostCreatedAt),
            Iso(r.ReviewQueuedAt), Iso(r.FirstSeen)!, Iso(r.CompletedAt), Iso(r.ServerCompletedAt),
            r.BackfillAttempts, Iso(r.LastStatusAt), Iso(r.LastPendingAt));

        public ReviewStatsRecord ToRecord(int number, bool legacy = false)
        {
            DateTimeOffset? Time(string? value)
            {
                if (value == null || (legacy && value is "" or "—" or "-")) return null;
                if (legacy && DateTimeOffset.TryParseExact(value, "yyyy-MM-dd HH:mm", Invariant,
                    DateTimeStyles.AssumeLocal, out var local)) return local;
                if (DateTimeOffset.TryParseExact(value, "O", Invariant, DateTimeStyles.None, out var stamp)) return stamp;
                throw new InvalidOperationException($"第 {number} 条统计记录的时间格式无效。");
            }

            var record = new ReviewStatsRecord
            {
                Id = Id, Type = Type, Title = Title, Author = Author,
                FirstSeen = Time(FirstSeen) ?? throw new InvalidOperationException($"第 {number} 条统计记录缺少检测时间。"),
                PostCreatedAt = Time(PostCreatedAt), ReviewQueuedAt = Time(ReviewQueuedAt),
                CompletedAt = Time(CompletedAt), ServerCompletedAt = Time(ServerCompletedAt),
                BackfillAttempts = BackfillAttempts, LastStatusAt = Time(LastStatusAt), LastPendingAt = Time(LastPendingAt)
            };
            Validate(record, number);
            return record;
        }
    }

    private static string? Iso(DateTimeOffset? value) => value?.ToString("O", Invariant);

    private static void Validate(ReviewStatsRecord r, int number)
    {
        if (r.Id <= 0 || r.FirstSeen == DateTimeOffset.MinValue || r.BackfillAttempts < 0 ||
            (r.ServerCompletedAt != null && r.CompletedAt == null) ||
            r.Type is null || r.Title is null || r.Author is null ||
            r.Type.Contains('\0') || r.Title.Contains('\0') || r.Author.Contains('\0'))
            throw new InvalidOperationException($"第 {number} 条统计记录无效，请检查审核 ID、时间及补查次数。");
    }

    private static Uri Origin(string url)
    {
        var settings = new Settings { ForumUrl = url };
        settings.ValidateAuthentication(requireAuth: false);
        return settings.BaseUri;
    }

    public static void Write(TextWriter writer, Uri forum, IEnumerable<ReviewStatsRecord> rows, bool json)
    {
        string origin = Origin(forum.OriginalString).AbsoluteUri;
        using var output = new StringWriter(Invariant);
        int count = 0;
        IEnumerable<ReviewStatsRecord> CheckedRows()
        {
            foreach (var row in rows)
            {
                if (++count > MaxRecords) throw TooLarge();
                Validate(row, count);
                yield return row;
            }
        }
        if (json)
        {
            output.Write(JsonSerializer.Serialize(new
            {
                Format, Version = 1, Forum = origin, Records = CheckedRows().Select(Row.From)
            }, JsonOptions));
        }
        else
        {
            output.WriteLine(Header);
            foreach (var row in CheckedRows())
            {
                var r = Row.From(row);
                WriteLine(output, r.Id.ToString(Invariant), r.Type, r.Title, r.Author,
                    r.PostCreatedAt, r.ReviewQueuedAt, r.FirstSeen, r.ServerCompletedAt ?? r.CompletedAt,
                    row.CompletionSourceText, row.DurationText, r.CompletedAt, r.ServerCompletedAt,
                    r.BackfillAttempts.ToString(Invariant), origin, r.LastStatusAt, r.LastPendingAt);
                if (output.GetStringBuilder().Length > MaxCharacters) throw TooLarge();
            }
        }
        if (output.GetStringBuilder().Length > MaxCharacters) throw TooLarge();
        writer.Write(output.GetStringBuilder());
    }

    private static InvalidOperationException TooLarge() =>
        new($"统计文件最多支持 {MaxCharacters:N0} 个字符、10 万条记录，请按日期分批导出。");

    public static StatisticsFile Read(TextReader reader, bool json)
    {
        var buffer = new char[8192];
        var text = new StringBuilder();
        int n;
        while ((n = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (text.Length + n > MaxCharacters) throw TooLarge();
            text.Append(buffer, 0, n);
        }
        if (text.Length > 0 && text[0] == '\uFEFF') text.Remove(0, 1);
        if (!json) return ReadCsv(text.ToString());

        try
        {
            var file = JsonSerializer.Deserialize<Envelope>(text.ToString(), JsonOptions);
            if (file?.Format != Format || file.Version != 1 || file.Records.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("请选择本程序导出的统计 JSON 文件，文件格式或版本不匹配。");
            var origin = Origin(file.Forum);
            if (file.Records.GetArrayLength() > MaxRecords) throw TooLarge();
            var rows = new List<ReviewStatsRecord>();
            foreach (var element in file.Records.EnumerateArray())
            {
                var row = element.Deserialize<Row>(JsonOptions) ?? throw new JsonException();
                rows.Add(row.ToRecord(rows.Count + 1));
            }
            return new(origin, rows);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("统计 JSON 文件损坏或字段不完整，请重新导出。", ex);
        }
    }

    internal static void WriteLegacyCsv(TextWriter writer, IEnumerable<ReviewStatsRecord> rows)
    {
        writer.WriteLine(LegacyHeader);
        foreach (var r in rows)
            WriteLine(writer, r.Id.ToString(Invariant), r.Type, r.Title, r.Author, r.PostCreatedText,
                r.QueuedText, r.DetectedText, r.CompletedText, r.CompletionSourceText, r.DurationText);
    }

    private static bool NeedsPrefix(string value) =>
        value.StartsWith('\'') || value.TrimStart() is ['=' or '+' or '-' or '@', ..];

    private static void WriteLine(TextWriter writer, params string?[] values)
    {
        static string Quote(string? value)
        {
            value ??= "";
            // Double leading apostrophes too, so a literal "'=..." survives a round trip.
            if (NeedsPrefix(value)) value = "'" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
        writer.WriteLine(string.Join(',', values.Select(Quote)));
    }

    private static StatisticsFile ReadCsv(string text)
    {
        using var rows = CsvRows(text).GetEnumerator();
        if (!rows.MoveNext()) throw new InvalidOperationException("CSV 文件为空。");
        var header = rows.Current;
        bool legacy = header.SequenceEqual(LegacyHeader.Split(','));
        bool hasPending = header.SequenceEqual(Header.Split(','));
        bool hasStatus = hasPending || header.SequenceEqual(StatusHeader.Split(','));
        if (!legacy && !hasStatus && !header.SequenceEqual(SiteHeader.Split(',')))
            throw new InvalidOperationException("CSV 表头不匹配，请选择本程序导出的统计文件。");

        Uri? origin = null;
        var result = new List<ReviewStatsRecord>();
        while (rows.MoveNext())
        {
            var c = rows.Current;
            int number = result.Count + 1;
            if (number > MaxRecords) throw TooLarge();
            if (c.Count != header.Count || !long.TryParse(c[0], NumberStyles.None, Invariant, out long id))
                throw new InvalidOperationException($"第 {number} 条统计记录的列数或审核 ID 无效。");

            string Field(int column) => c[column].StartsWith('\'') && NeedsPrefix(c[column][1..]) ? c[column][1..] : c[column];
            string? Optional(int column) => c[column] == "" ? null : c[column];
            int attempts = 0;
            if (!legacy)
            {
                origin ??= Origin(c[13]);
                if (c[13] != origin.AbsoluteUri && Origin(c[13]).AbsoluteUri != origin.AbsoluteUri)
                    throw new InvalidOperationException("CSV 中包含多个论坛的数据，请分别导出。");
                if (!int.TryParse(c[12], NumberStyles.None, Invariant, out attempts))
                    throw new InvalidOperationException($"第 {number} 条统计记录的补查次数无效。");
            }
            var row = new Row(id, Field(1), Field(2), Field(3), Optional(4), Optional(5), c[6],
                legacy ? Optional(7) : Optional(10), legacy ? (c[8] == "服务端" ? Optional(7) : null) : Optional(11),
                attempts, hasStatus ? Optional(14) : null, hasPending ? Optional(15) : null);
            var record = row.ToRecord(number, legacy);
            if (c[8] != record.CompletionSourceText || (!legacy && Optional(7) != (row.ServerCompletedAt ?? row.CompletedAt)))
                throw new InvalidOperationException($"第 {number} 条统计记录的完成时间与来源不一致。");
            result.Add(record);
        }
        return new(origin, result);
    }

    // Quoted fields can contain commas, escaped quotes and line breaks.
    private static IEnumerable<List<string>> CsvRows(string text)
    {
        int i = 0;
        while (i < text.Length)
        {
            if (text[i] is '\r' or '\n') { i++; continue; }
            var row = new List<string>();
            while (true)
            {
                if (row.Count >= 16) throw new InvalidOperationException("CSV 列数过多。");
                if (i < text.Length && text[i] == '"')
                {
                    var field = new StringBuilder();
                    i++;
                    while (true)
                    {
                        int end = text.IndexOf('"', i);
                        if (end < 0) throw new InvalidOperationException("CSV 引号未闭合。");
                        field.Append(text, i, end - i);
                        i = end + 1;
                        if (i == text.Length || text[i] != '"') break;
                        field.Append('"');
                        i++;
                    }
                    row.Add(field.ToString());
                }
                else
                {
                    int start = i;
                    while (i < text.Length && text[i] is not (',' or '\r' or '\n' or '"')) i++;
                    row.Add(text[start..i]);
                }
                if (i == text.Length || text[i] is '\r' or '\n') break;
                if (text[i++] != ',') throw new InvalidOperationException("CSV 字段引号或分隔符无效。");
            }
            yield return row;
        }
    }
}

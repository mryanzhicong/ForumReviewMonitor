using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using ForumReviewMonitor.Core.Models;
using Microsoft.Data.Sqlite;

namespace ForumReviewMonitor.Core.Storage;

public sealed partial class ReviewStatsRepository(SqliteDatabase database)
{
    public ReviewStats LoadAll(Settings settings) => ReadRows(settings, "");

    internal ReviewStats LoadImportSnapshot(Settings site)
    {
        var path = database.GetDatabasePath(site);
        if (!File.Exists(path)) return new ReviewStats();
        using var connection = OpenReadOnly(path);
        return ReadSnapshot(connection);
    }

    private static ReviewStats ReadSnapshot(SqliteConnection connection)
    {
        // Preview old databases without migrating or writing to them before confirmation.
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM pragma_table_info('review_stats')";
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var reader = command.ExecuteReader())
            while (reader.Read()) columns.Add(reader.GetString(0));
        return ReadRows(connection, "", null, null, columns);
    }

    internal string? ApplyImport(Settings site, IEnumerable<ReviewStatsRecord> changes, Action<ReviewStats> verify)
    {
        var rows = changes.ToList();
        if (rows.Count == 0)
        {
            verify(LoadImportSnapshot(site));
            return null;
        }

        using var connection = database.OpenConnection(site);
        connection.DefaultTimeout = 5;
        // Hold the writer reservation across validation, online backup and all upserts.
        using var transaction = connection.BeginTransaction(deferred: false);
        verify(ReadRows(connection, "", null, transaction));
        string backupPath = CreateBackup(site);
        SaveChanges(connection, rows, transaction);
        transaction.Commit();
        TrimBackups(site, backupPath);
        return backupPath;
    }

    private static SqliteConnection OpenReadOnly(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 5
        }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public ReviewStats LoadActiveRows(Settings settings, IEnumerable<long> ids) =>
        ReadRows(settings, """
            WHERE id IN (
                SELECT id FROM review_stats WHERE completed_observed_at IS NULL
                UNION SELECT value FROM json_each($ids)
            )
            """, JsonSerializer.Serialize(ids));

    public List<ReviewStatsRecord> LoadBackfillBatch(Settings settings) =>
        ReadRows(settings, """
            WHERE completed_observed_at IS NOT NULL AND server_completed_at IS NULL AND backfill_attempts < 3
              AND (retry_after IS NULL OR julianday(retry_after) <= julianday('now'))
            ORDER BY retry_after IS NOT NULL, backfill_attempts, completed_observed_at, id LIMIT 5
            """).Records;

    internal int RequeueBackfill(Settings settings)
    {
        using var connection = database.OpenConnection(settings);
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE review_stats SET backfill_attempts=0, retry_after=NULL
            WHERE completed_observed_at IS NOT NULL AND server_completed_at IS NULL
              AND (backfill_attempts >= 3 OR retry_after IS NOT NULL)
            """;
        return command.ExecuteNonQuery();
    }

    internal void SaveObservation(Settings site, List<ReviewStatsRecord> changes, DateTimeOffset now, bool hasPending)
    {
        if (!hasPending && changes.Count == 0) return;
        using var connection = database.OpenConnection(site);
        using var transaction = connection.BeginTransaction();
        if (changes.Count > 0) SaveChanges(connection, changes, transaction);
        if (hasPending)
        {
            // One indexed update for the active queue. A later observation can disprove
            // another machine's stale completion even when we missed the reopen event.
            using var stamp = connection.CreateCommand();
            stamp.Transaction = transaction;
            stamp.CommandText = """
                UPDATE review_stats SET last_status_at=$now
                WHERE completed_observed_at IS NULL AND last_status_at IS NOT $now
                """;
            stamp.Parameters.AddWithValue("$now", now.ToString("O"));
            stamp.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    public void SaveAll(Settings settings, ReviewStats stats) => SaveChanges(settings, stats.Records);

    public void SaveChanges(Settings settings, IEnumerable<ReviewStatsRecord> records)
    {
        if (records.TryGetNonEnumeratedCount(out int count) && count == 0) return;
        using var connection = database.OpenConnection(settings);
        SaveChanges(connection, records);
    }

    private ReviewStats ReadRows(Settings settings, string clause, string? ids = null)
    {
        using var connection = database.OpenConnection(settings);
        return ReadRows(connection, clause, ids, null);
    }

    private static ReviewStats ReadRows(SqliteConnection connection, string clause, string? ids,
        SqliteTransaction? transaction, HashSet<string>? legacyColumns = null)
    {
        string Column(string name, string fallback = "NULL") =>
            legacyColumns == null || legacyColumns.Contains(name) ? name : fallback;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT id, type, title, author, post_created_at, review_queued_at, first_seen, completed_observed_at, server_completed_at, " +
            $"{Column("backfill_attempts", "0")}, {Column("last_status_at")}, {Column("retry_after")}, {Column("last_pending_at")} FROM review_stats " + clause;
        if (ids != null) command.Parameters.AddWithValue("$ids", ids);
        using var reader = command.ExecuteReader();
        var stats = new ReviewStats();
        while (reader.Read())
        {
            stats.Records.Add(new ReviewStatsRecord
            {
                Id = reader.GetInt64(0),
                Type = reader.GetString(1),
                Title = reader.GetString(2),
                Author = reader.GetString(3),
                PostCreatedAt = SqliteDatabase.ParseTimestamp(reader.IsDBNull(4) ? null : reader.GetString(4)),
                ReviewQueuedAt = SqliteDatabase.ParseTimestamp(reader.IsDBNull(5) ? null : reader.GetString(5)),
                FirstSeen = SqliteDatabase.ParseTimestamp(reader.GetString(6)) ?? DateTimeOffset.MinValue,
                CompletedAt = SqliteDatabase.ParseTimestamp(reader.IsDBNull(7) ? null : reader.GetString(7)),
                ServerCompletedAt = SqliteDatabase.ParseTimestamp(reader.IsDBNull(8) ? null : reader.GetString(8)),
                BackfillAttempts = reader.GetInt32(9),
                LastStatusAt = SqliteDatabase.ParseTimestamp(reader.IsDBNull(10) ? null : reader.GetString(10)),
                RetryAfter = SqliteDatabase.ParseTimestamp(reader.IsDBNull(11) ? null : reader.GetString(11)),
                LastPendingAt = SqliteDatabase.ParseTimestamp(reader.IsDBNull(12) ? null : reader.GetString(12))
            });
        }
        return stats;
    }

    internal static void SaveChanges(SqliteConnection connection, IEnumerable<ReviewStatsRecord> records)
    {
        using var transaction = connection.BeginTransaction();
        SaveChanges(connection, records, transaction);
        transaction.Commit();
    }

    private static void SaveChanges(SqliteConnection connection, IEnumerable<ReviewStatsRecord> records, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO review_stats
                (id, type, title, author, post_created_at, review_queued_at, first_seen, completed_observed_at, server_completed_at, backfill_attempts, last_status_at, retry_after, last_pending_at)
            VALUES ($id, $type, $title, $author, $post, $queued, $first, $observed, $server, $attempts, $status, $retry, $pending)
            ON CONFLICT(id) DO UPDATE SET
                type=excluded.type, title=excluded.title, author=excluded.author,
                post_created_at=excluded.post_created_at, review_queued_at=excluded.review_queued_at,
                first_seen=excluded.first_seen, completed_observed_at=excluded.completed_observed_at,
                server_completed_at=excluded.server_completed_at, backfill_attempts=excluded.backfill_attempts,
                last_status_at=excluded.last_status_at, retry_after=excluded.retry_after, last_pending_at=excluded.last_pending_at
            WHERE (type,title,author,post_created_at,review_queued_at,first_seen,completed_observed_at,server_completed_at,backfill_attempts,last_status_at,retry_after,last_pending_at)
               IS NOT (excluded.type,excluded.title,excluded.author,excluded.post_created_at,excluded.review_queued_at,
                       excluded.first_seen,excluded.completed_observed_at,excluded.server_completed_at,excluded.backfill_attempts,
                       excluded.last_status_at,excluded.retry_after,excluded.last_pending_at)
            """;
        var id = command.Parameters.Add("$id", SqliteType.Integer);
        var type = command.Parameters.Add("$type", SqliteType.Text);
        var title = command.Parameters.Add("$title", SqliteType.Text);
        var author = command.Parameters.Add("$author", SqliteType.Text);
        var post = command.Parameters.Add("$post", SqliteType.Text);
        var queued = command.Parameters.Add("$queued", SqliteType.Text);
        var first = command.Parameters.Add("$first", SqliteType.Text);
        var observed = command.Parameters.Add("$observed", SqliteType.Text);
        var server = command.Parameters.Add("$server", SqliteType.Text);
        var attempts = command.Parameters.Add("$attempts", SqliteType.Integer);
        var status = command.Parameters.Add("$status", SqliteType.Text);
        var pending = command.Parameters.Add("$pending", SqliteType.Text);
        var retry = command.Parameters.Add("$retry", SqliteType.Text);
        command.Prepare();
        foreach (var record in records)
        {
            id.Value = record.Id;
            type.Value = record.Type;
            title.Value = record.Title;
            author.Value = record.Author;
            post.Value = (object?)SqliteDatabase.FormatTimestamp(record.PostCreatedAt) ?? DBNull.Value;
            queued.Value = (object?)SqliteDatabase.FormatTimestamp(record.ReviewQueuedAt) ?? DBNull.Value;
            first.Value = record.FirstSeen.ToString("O");
            observed.Value = (object?)SqliteDatabase.FormatTimestamp(record.CompletedAt) ?? DBNull.Value;
            server.Value = (object?)SqliteDatabase.FormatTimestamp(record.ServerCompletedAt) ?? DBNull.Value;
            attempts.Value = record.BackfillAttempts;
            status.Value = (object?)SqliteDatabase.FormatTimestamp(record.LastStatusAt) ?? DBNull.Value;
            pending.Value = (object?)SqliteDatabase.FormatTimestamp(record.LastPendingAt) ?? DBNull.Value;
            retry.Value = (object?)SqliteDatabase.FormatTimestamp(record.RetryAfter) ?? DBNull.Value;
            command.ExecuteNonQuery();
        }
    }
}

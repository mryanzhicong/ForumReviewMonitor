using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using ForumReviewMonitor.Core.Models;
using Microsoft.Data.Sqlite;

namespace ForumReviewMonitor.Core.Storage;

public sealed class ReviewStatsRepository(SqliteDatabase database)
{
    public ReviewStats LoadAll(Settings settings) => ReadRows(settings, "");

    internal ReviewStats LoadImportSnapshot(Settings site)
    {
        var path = database.GetDatabasePath(site);
        if (!File.Exists(path)) return new ReviewStats();
        using var connection = OpenReadOnly(path);
        return ReadRows(connection, "", null, null);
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
        string backupPath = Backup(site);
        SaveChanges(connection, rows, transaction);
        transaction.Commit();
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

    private string Backup(Settings site)
    {
        string folder = Path.Combine(database.DataDirectory, "backups");
        Directory.CreateDirectory(folder);
        var name = $"{SqliteDatabase.ForumFileKey(site)}-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}.db";
        string path = Path.Combine(folder, name);
        // SQLite on Windows needs room for journal suffixes even in deep portable folders.
        string pending = Path.Combine(folder, Path.GetRandomFileName());
        try
        {
            // A separate reader sees committed WAL pages and avoids backing up on a writing connection.
            using var source = OpenReadOnly(database.GetDatabasePath(site));
            using (var destination = new SqliteConnection(new SqliteConnectionStringBuilder
                   { DataSource = pending, Pooling = false, DefaultTimeout = 5 }.ToString()))
            {
                destination.Open();
                source.BackupDatabase(destination);
            }
            File.Move(pending, path);
            return path;
        }
        catch
        {
            if (File.Exists(pending)) File.Delete(pending);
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
            ORDER BY completed_observed_at, id LIMIT 5
            """).Records;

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

    private static ReviewStats ReadRows(SqliteConnection connection, string clause, string? ids, SqliteTransaction? transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT id, type, title, author, post_created_at, review_queued_at, first_seen, completed_observed_at, server_completed_at, backfill_attempts FROM review_stats " + clause;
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
                BackfillAttempts = reader.GetInt32(9)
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
                (id, type, title, author, post_created_at, review_queued_at, first_seen, completed_observed_at, server_completed_at, backfill_attempts)
            VALUES ($id, $type, $title, $author, $post, $queued, $first, $observed, $server, $attempts)
            ON CONFLICT(id) DO UPDATE SET
                type=excluded.type, title=excluded.title, author=excluded.author,
                post_created_at=excluded.post_created_at, review_queued_at=excluded.review_queued_at,
                first_seen=excluded.first_seen, completed_observed_at=excluded.completed_observed_at,
                server_completed_at=excluded.server_completed_at, backfill_attempts=excluded.backfill_attempts
            WHERE (type,title,author,post_created_at,review_queued_at,first_seen,completed_observed_at,server_completed_at,backfill_attempts)
               IS NOT (excluded.type,excluded.title,excluded.author,excluded.post_created_at,excluded.review_queued_at,
                       excluded.first_seen,excluded.completed_observed_at,excluded.server_completed_at,excluded.backfill_attempts)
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
            command.ExecuteNonQuery();
        }
    }
}

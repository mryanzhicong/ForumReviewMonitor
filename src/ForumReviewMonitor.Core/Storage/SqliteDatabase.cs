using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ForumReviewMonitor.Core.Models;
using Microsoft.Data.Sqlite;

namespace ForumReviewMonitor.Core.Storage;

public sealed class SqliteDatabase
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string DataDirectory { get; }

    public SqliteDatabase(string dataDirectory)
    {
        DataDirectory = dataDirectory;
    }

    public static string ForumFileKey(Settings settings) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(settings.BaseUri.AbsoluteUri)))[..16];

    public string GetDatabasePath(Settings settings) =>
        Path.Combine(DataDirectory, $"monitor-{ForumFileKey(settings)}.db");

    private string StatePath(Settings settings) =>
        Path.Combine(DataDirectory, $"state-{ForumFileKey(settings)}.json");

    private string StatsPath(Settings settings) =>
        Path.Combine(DataDirectory, $"stats-{ForumFileKey(settings)}.json");

    public SqliteConnection OpenConnection(Settings settings)
    {
        Directory.CreateDirectory(DataDirectory);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = GetDatabasePath(settings) }.ToString());
        try
        {
            connection.Open();
            EnsureSchema(connection);
            MigrateLegacy(settings, connection);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    internal static string? FormatTimestamp(DateTimeOffset? value) => value?.ToString("O");

    internal static DateTimeOffset? ParseTimestamp(string? value) =>
        DateTimeOffset.TryParse(value, out var time) ? time : null;

    private static void EnsureSchema(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS delivered (channel TEXT NOT NULL, reviewable_id INTEGER NOT NULL, sent_at TEXT NULL, PRIMARY KEY (channel, reviewable_id));
            CREATE TABLE IF NOT EXISTS reminders (channel TEXT PRIMARY KEY, sent_at TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS review_stats (
              id INTEGER PRIMARY KEY, type TEXT NOT NULL, title TEXT NOT NULL, author TEXT NOT NULL,
              post_created_at TEXT NULL, review_queued_at TEXT NULL, first_seen TEXT NOT NULL,
              completed_observed_at TEXT NULL, server_completed_at TEXT NULL,
              backfill_attempts INTEGER NOT NULL DEFAULT 0, last_status_at TEXT NULL, retry_after TEXT NULL, last_pending_at TEXT NULL);
            """;
        command.ExecuteNonQuery();
        void AddColumn(string table, string name, string definition)
        {
            command.CommandText = $"SELECT 1 FROM pragma_table_info('{table}') WHERE name='{name}'";
            if (command.ExecuteScalar() != null) return;
            command.CommandText = $"ALTER TABLE {table} ADD COLUMN {name} {definition}";
            command.ExecuteNonQuery();
        }
        AddColumn("delivered", "sent_at", "TEXT NULL");
        AddColumn("review_stats", "backfill_attempts", "INTEGER NOT NULL DEFAULT 0");
        AddColumn("review_stats", "last_status_at", "TEXT NULL");
        AddColumn("review_stats", "retry_after", "TEXT NULL");
        AddColumn("review_stats", "last_pending_at", "TEXT NULL");
        command.CommandText = """
            CREATE INDEX IF NOT EXISTS pending_rows ON review_stats(id) WHERE completed_observed_at IS NULL;
            CREATE INDEX IF NOT EXISTS retry_rows ON review_stats(completed_observed_at,id)
              WHERE completed_observed_at IS NOT NULL AND server_completed_at IS NULL AND backfill_attempts < 3;
            """;
        command.ExecuteNonQuery();
    }

    private void MigrateLegacy(Settings settings, SqliteConnection connection)
    {
        string statePath = StatePath(settings);
        string statsPath = StatsPath(settings);
        if (!File.Exists(statePath) && !File.Exists(statsPath)) return;
        try
        {
            using var exists = connection.CreateCommand();
            exists.CommandText = "SELECT EXISTS (SELECT 1 FROM delivered) OR EXISTS (SELECT 1 FROM reminders)";
            if (File.Exists(statePath) && Convert.ToInt64(exists.ExecuteScalar()) == 0)
            {
                var state = JsonSerializer.Deserialize<DeliveryState>(File.ReadAllText(statePath), JsonOptions)
                    ?? throw new InvalidDataException();
                DeliveryStateRepository.Save(connection, state);
                File.Move(statePath, statePath + ".migrated", true);
            }
            exists.CommandText = "SELECT EXISTS (SELECT 1 FROM review_stats)";
            if (File.Exists(statsPath) && Convert.ToInt64(exists.ExecuteScalar()) == 0)
            {
                var stats = JsonSerializer.Deserialize<ReviewStats>(File.ReadAllText(statsPath), JsonOptions)
                    ?? throw new InvalidDataException();
                ReviewStatsRepository.SaveChanges(connection, stats.Records);
                File.Move(statsPath, statsPath + ".migrated", true);
            }
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("本地 JSON 数据迁移到 SQLite 失败；原文件未删除。", ex);
        }
    }
}

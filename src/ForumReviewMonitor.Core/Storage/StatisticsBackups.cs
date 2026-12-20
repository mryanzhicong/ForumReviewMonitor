using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using ForumReviewMonitor.Core.Models;
using Microsoft.Data.Sqlite;

namespace ForumReviewMonitor.Core.Storage;

public sealed record StatsBackup(string Name, DateTime CreatedUtc, long Bytes, bool Legacy)
{
    internal string Fingerprint { get; init; } = "";
}

public sealed partial class ReviewStatsRepository
{
    private const string BackupTime = "yyyyMMdd-HHmmss-fffffff";
    private const int BackupLimit = 10;
    private string BackupFolder => Path.Combine(database.DataDirectory, "backups");

    public string CreateManualBackup(Settings site)
    {
        using var connection = database.OpenConnection(site);
        string path = CreateBackup(site);
        TrimBackups(site, path);
        return path;
    }

    private string CreateBackup(Settings site)
    {
        Directory.CreateDirectory(BackupFolder);
        CheckFolder();
        string key = SqliteDatabase.ForumFileKey(site);
        string name = $"{key}-{DateTime.UtcNow.ToString(BackupTime, CultureInfo.InvariantCulture)}.db";
        string path = Path.Combine(BackupFolder, name);
        // Leave room for SQLite journal suffixes on Windows, even under deep portable paths.
        string pending = Path.Combine(BackupFolder, Path.GetRandomFileName());
        try
        {
            // Use a separate snapshot reader while the live connection holds a writer reservation.
            using var source = OpenReadOnly(database.GetDatabasePath(site));
            using (var destination = new SqliteConnection(new SqliteConnectionStringBuilder
                   { DataSource = pending, Pooling = false, DefaultTimeout = 5 }.ToString()))
            {
                destination.Open();
                source.BackupDatabase(destination);
                using var stamp = destination.CreateCommand();
                stamp.CommandText = """
                    PRAGMA journal_mode=DELETE;
                    DROP TABLE IF EXISTS stats_backup_identity;
                    CREATE TABLE stats_backup_identity(site_key TEXT NOT NULL, backup_name TEXT NOT NULL);
                    INSERT INTO stats_backup_identity VALUES ($key, $name);
                    """;
                stamp.Parameters.AddWithValue("$key", key);
                stamp.Parameters.AddWithValue("$name", name);
                stamp.ExecuteNonQuery();
                VerifyIntegrity(destination);
            }
            File.Move(pending, path);
            return path;
        }
        finally
        {
            if (File.Exists(pending)) File.Delete(pending);
        }
    }

    private void CheckFolder()
    {
        if ((File.GetAttributes(BackupFolder) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("备份目录不能是链接或重解析点。");
    }

    private static bool TryBackupName(string name, string key, out DateTime created)
    {
        created = default;
        return name.Length == key.Length + 1 + BackupTime.Length + 3 &&
               name.StartsWith(key + "-", StringComparison.Ordinal) && name.EndsWith(".db", StringComparison.Ordinal) &&
               DateTime.TryParseExact(name.AsSpan(key.Length + 1, BackupTime.Length), BackupTime,
                   CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out created);
    }

    private static void VerifyIntegrity(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA quick_check";
        if (command.ExecuteScalar() as string != "ok")
            throw new InvalidOperationException("备份完整性校验失败。");
    }

    private static bool IsLegacy(SqliteConnection connection, string key, string name)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA trusted_schema=OFF; SELECT type FROM sqlite_schema WHERE name='review_stats'";
        if (command.ExecuteScalar() as string != "table") throw new InvalidOperationException("备份缺少统计表。");
        command.CommandText = "SELECT type FROM sqlite_schema WHERE name='stats_backup_identity'";
        if (command.ExecuteScalar() == null) return true;
        command.CommandText = "SELECT site_key, backup_name FROM stats_backup_identity";
        using var reader = command.ExecuteReader();
        if (!reader.Read() || reader.GetString(0) != key || reader.GetString(1) != name || reader.Read())
            throw new InvalidOperationException("备份与当前论坛或原始文件名不匹配。");
        return false;
    }

    private StatsBackup InspectBackup(string key, string name, out ReviewStats? snapshot, bool readRows)
    {
        snapshot = null;
        if (!TryBackupName(name, key, out var created))
            throw new InvalidOperationException("请从当前论坛的备份列表中选择备份。");
        CheckFolder();
        string path = Path.Combine(BackupFolder, name);
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
            (File.Exists(path + "-wal") && new FileInfo(path + "-wal").Length > 0))
            throw new InvalidOperationException("备份文件不是独立数据库，无法使用。");

        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var connection = OpenReadOnly(path);
        bool legacy = IsLegacy(connection, key, name);
        VerifyIntegrity(connection);
        if (readRows)
        {
            snapshot = ReadSnapshot(connection);
            if (snapshot.Records.Any(row => row.Id <= 0 || row.FirstSeen == DateTimeOffset.MinValue ||
                row.BackfillAttempts < 0 || (row.ServerCompletedAt != null && row.CompletedAt == null)))
                throw new InvalidOperationException("备份中的统计数据不完整。");
        }
        return new StatsBackup(name, created, stream.Length, legacy)
        {
            Fingerprint = Convert.ToHexString(SHA256.HashData(stream))
        };
    }

    public List<StatsBackup> ListBackups(Settings site)
    {
        if (!Directory.Exists(BackupFolder)) return [];
        CheckFolder();
        string key = SqliteDatabase.ForumFileKey(site);
        var backups = new List<StatsBackup>();
        foreach (var path in Directory.EnumerateFiles(BackupFolder, key + "-*.db"))
        {
            try { backups.Add(InspectBackup(key, Path.GetFileName(path), out _, false)); }
            catch (Exception ex) when (Unreadable(ex)) { /* Never rotate an unverified file. */ }
        }
        return backups.OrderByDescending(b => b.CreatedUtc).ToList();
    }

    private static bool Unreadable(Exception ex) => ex is IOException or UnauthorizedAccessException
        or SqliteException or InvalidOperationException or InvalidCastException;

    private void TrimBackups(Settings site, string newest)
    {
        try
        {
            string key = SqliteDatabase.ForumFileKey(site);
            if (Directory.EnumerateFiles(BackupFolder, key + "-*.db").Take(BackupLimit + 1).Count() <= BackupLimit) return;
            foreach (var old in ListBackups(site).Where(b => !b.Legacy && b.Name != Path.GetFileName(newest)).Skip(BackupLimit - 1))
            {
                try
                {
                    if (InspectBackup(key, old.Name, out _, false) == old)
                        File.Delete(Path.Combine(BackupFolder, old.Name));
                }
                catch (Exception ex) when (Unreadable(ex)) { /* Keep inaccessible or changed files. */ }
            }
        }
        catch (Exception ex) when (Unreadable(ex)) { /* Retention must not mask a successful commit. */ }
    }

    public string RestoreStats(Settings site, StatsBackup backup, bool allowLegacy)
    {
        var verified = InspectBackup(SqliteDatabase.ForumFileKey(site), backup.Name, out var snapshot, true);
        if (verified != backup) throw new InvalidOperationException("备份已发生变化，请刷新列表后重试。");
        if (verified.Legacy && !allowLegacy) throw new InvalidOperationException("旧备份没有论坛标识，请确认来源。");

        using var connection = database.OpenConnection(site);
        connection.DefaultTimeout = 5;
        using var transaction = connection.BeginTransaction(deferred: false);
        var safety = CreateBackup(site);
        using var clear = connection.CreateCommand();
        clear.Transaction = transaction;
        clear.CommandText = "DELETE FROM review_stats";
        clear.ExecuteNonQuery();
        SaveChanges(connection, snapshot!.Records, transaction);
        transaction.Commit();
        TrimBackups(site, safety);
        return safety;
    }
}

using System.Text.Json;
using ForumReviewMonitor.Core.Models;
using ForumReviewMonitor.Core.Storage;
using Microsoft.Data.Sqlite;

namespace ForumReviewMonitor.Core.Tests;

internal static class ReminderTests
{
    internal static void Run(MonitorDataStore store, Action<bool, string> check)
    {
        var site = new Settings { ForumUrl = "https://reminders.example/" };
        const string channel = "Windows";
        var t0 = new DateTimeOffset(2026, 6, 7, 10, 0, 0, TimeSpan.Zero);
        var a = new ReviewItem(1, "post", "A", "author", null);
        var b = a with { Id = 2, Title = "B" };
        var c = a with { Id = 3, Title = "C" };
        Directory.CreateDirectory(store.DataDirectory);
        using (var old = new SqliteConnection(new SqliteConnectionStringBuilder
               { DataSource = store.Database.GetDatabasePath(site), Pooling = false }.ToString()))
        {
            old.Open();
            using var command = old.CreateCommand();
            command.CommandText = """
                CREATE TABLE delivered (channel TEXT NOT NULL, reviewable_id INTEGER NOT NULL, PRIMARY KEY(channel, reviewable_id));
                CREATE TABLE reminders (channel TEXT PRIMARY KEY, sent_at TEXT NOT NULL);
                INSERT INTO delivered VALUES ('Windows', 1);
                INSERT INTO reminders VALUES ('Windows', $sent);
                """;
            command.Parameters.AddWithValue("$sent", t0.ToString("O"));
            command.ExecuteNonQuery();
        }

        var repo = store.DeliveryStates;
        var state = repo.Load(site);
        check(state.Due(channel, [a, b], 60, t0.AddMinutes(30)).SequenceEqual([b]),
            "legacy SQLite channel timestamp prevents an early repeat");
        state.Mark(channel, [b], t0.AddMinutes(30));
        state.Mark("other", [a], t0.AddMinutes(45));
        state.Mark(channel + ":overdue", [a], t0.AddMinutes(50));
        repo.Save(site, state);
        state = repo.Load(site);
        var hour = t0.AddHours(1);
        check(state.Due(channel, [a, b, c], 60, hour).SequenceEqual([a, c]),
            "new items do not defer the original item's reminder across restart");
        check(state.Due("other", [a], 60, hour).Count == 0 &&
              state.Due(channel + ":overdue", [a], 0, hour.AddDays(1)).Count == 0,
            "independent channel clocks and one-time overdue notices");
        state.Mark(channel, [a, c], hour);
        check(state.Due(channel, [a, b, c], 60, hour.AddMinutes(30)).SequenceEqual([b]),
            "only the second item is due at its own deadline");
        check(state.Due(channel, [a, b, c], 0, hour.AddDays(1)).Count == 0,
            "disabled repeats stay disabled");
        state.Prune([b, c]);
        repo.Save(site, state);
        state = repo.Load(site);
        check(!state.SentAt[channel].ContainsKey(a.Id) &&
              state.Due(channel, [a, b, c], 60, hour.AddMinutes(1)).SequenceEqual([a]),
            "pruning clears a closed item's timestamp so reopening notifies immediately");

        var legacy = new Settings { ForumUrl = "https://legacy-reminders.example/" };
        string path = Path.Combine(store.DataDirectory, $"state-{SqliteDatabase.ForumFileKey(legacy)}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            Delivered = new { Windows = new[] { a.Id } },
            LastReminder = new { Windows = t0 }
        }));
        var migrated = repo.Load(legacy);
        migrated.Mark(channel, [b], t0.AddMinutes(30));
        repo.Save(legacy, migrated);
        check(File.Exists(path + ".migrated") && repo.Load(legacy).Due(channel, [a, b], 60, hour).SequenceEqual([a]),
            "legacy JSON reminder clocks survive migration and subsequent deliveries");
    }
}

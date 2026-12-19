using System;
using ForumReviewMonitor.Core.Models;
using Microsoft.Data.Sqlite;

namespace ForumReviewMonitor.Core.Storage;

public sealed class DeliveryStateRepository(SqliteDatabase database)
{
    public DeliveryState Load(Settings settings)
    {
        using var connection = database.OpenConnection(settings);
        var state = new DeliveryState();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT channel, reviewable_id FROM delivered";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                string channel = reader.GetString(0);
                if (!state.Delivered.TryGetValue(channel, out var ids))
                    state.Delivered[channel] = ids = new();
                ids.Add(reader.GetInt64(1));
            }
        }
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT channel, sent_at FROM reminders";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (SqliteDatabase.ParseTimestamp(reader.GetString(1)) is DateTimeOffset time)
                    state.LastReminder[reader.GetString(0)] = time;
            }
        }
        return state;
    }

    public void Save(Settings settings, DeliveryState state)
    {
        using var connection = database.OpenConnection(settings);
        Save(connection, state);
    }

    internal static void Save(SqliteConnection connection, DeliveryState state)
    {
        using var transaction = connection.BeginTransaction();
        using var clear = connection.CreateCommand();
        clear.Transaction = transaction;
        clear.CommandText = "DELETE FROM delivered; DELETE FROM reminders;";
        clear.ExecuteNonQuery();

        foreach (var (channel, ids) in state.Delivered)
        {
            foreach (long id in ids)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "INSERT INTO delivered VALUES ($channel, $id)";
                command.Parameters.AddWithValue("$channel", channel);
                command.Parameters.AddWithValue("$id", id);
                command.ExecuteNonQuery();
            }
        }

        foreach (var (channel, sentAt) in state.LastReminder)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO reminders VALUES ($channel, $time)";
            command.Parameters.AddWithValue("$channel", channel);
            command.Parameters.AddWithValue("$time", sentAt.ToString("O"));
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }
}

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
            command.CommandText = """
                SELECT d.channel, d.reviewable_id, COALESCE(d.sent_at, r.sent_at)
                FROM delivered d LEFT JOIN reminders r ON r.channel = d.channel
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                string channel = reader.GetString(0);
                if (!state.Delivered.TryGetValue(channel, out var ids))
                    state.Delivered[channel] = ids = new();
                long id = reader.GetInt64(1);
                ids.Add(id);
                if (!reader.IsDBNull(2) && SqliteDatabase.ParseTimestamp(reader.GetString(2)) is DateTimeOffset sent)
                {
                    if (!state.SentAt.TryGetValue(channel, out var times))
                        state.SentAt[channel] = times = new();
                    times[id] = sent;
                }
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

        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = "INSERT INTO delivered (channel, reviewable_id, sent_at) VALUES ($channel, $id, $sent)";
        var channelParam = insert.Parameters.Add("$channel", SqliteType.Text);
        var idParam = insert.Parameters.Add("$id", SqliteType.Integer);
        var sentParam = insert.Parameters.Add("$sent", SqliteType.Text);
        insert.Prepare();
        foreach (var (channel, ids) in state.Delivered)
        {
            channelParam.Value = channel;
            foreach (long id in ids)
            {
                idParam.Value = id;
                sentParam.Value = (object?)SqliteDatabase.FormatTimestamp(state.LastSent(channel, id)) ?? DBNull.Value;
                insert.ExecuteNonQuery();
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

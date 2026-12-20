using System;
using System.Collections.Generic;
using System.Linq;

namespace ForumReviewMonitor.Core.Models;

public sealed class DeliveryState
{
    public Dictionary<string, HashSet<long>> Delivered { get; set; } = new();
    public Dictionary<string, Dictionary<long, DateTimeOffset>> SentAt { get; set; } = new();
    // Older JSON and SQLite snapshots stored only the last notification per channel.
    public Dictionary<string, DateTimeOffset> LastReminder { get; set; } = new();

    internal DateTimeOffset? LastSent(string channel, long id)
    {
        if (SentAt.TryGetValue(channel, out var times) && times.TryGetValue(id, out var sent))
            return sent;
        return LastReminder.TryGetValue(channel, out var legacy) ? legacy : null;
    }

    public List<ReviewItem> Due(string channel, List<ReviewItem> current, int repeatMinutes, DateTimeOffset now)
    {
        Delivered.TryGetValue(channel, out var seen);
        var interval = TimeSpan.FromMinutes(repeatMinutes);
        return current.Where(item => seen == null || !seen.Contains(item.Id) ||
            (repeatMinutes > 0 && (LastSent(channel, item.Id) is not { } sent || now - sent >= interval))).ToList();
    }

    public void Mark(string channel, IEnumerable<ReviewItem> items, DateTimeOffset now)
    {
        if (!Delivered.TryGetValue(channel, out var ids)) Delivered[channel] = ids = new();
        if (!SentAt.TryGetValue(channel, out var times)) SentAt[channel] = times = new();
        // Freeze the legacy baseline before a new item changes the channel-wide timestamp.
        if (LastReminder.TryGetValue(channel, out var legacy) && times.Count < ids.Count)
            foreach (long id in ids) times.TryAdd(id, legacy);
        foreach (var item in items)
        {
            ids.Add(item.Id);
            times[item.Id] = now;
            LastReminder[channel] = now;
        }
    }

    public void Prune(List<ReviewItem> current)
    {
        var ids = current.Select(x => x.Id).ToHashSet();
        foreach (var (channel, delivered) in Delivered)
        {
            delivered.IntersectWith(ids);
            if (SentAt.TryGetValue(channel, out var times))
                foreach (long id in times.Keys.Where(id => !delivered.Contains(id)).ToArray()) times.Remove(id);
            if (delivered.Count == 0) LastReminder.Remove(channel);
        }
    }
}

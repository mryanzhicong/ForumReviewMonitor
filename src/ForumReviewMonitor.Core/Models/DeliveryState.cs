using System;
using System.Collections.Generic;
using System.Linq;

namespace ForumReviewMonitor.Core.Models;

public sealed class DeliveryState
{
    public Dictionary<string, HashSet<long>> Delivered { get; set; } = new();
    public Dictionary<string, DateTimeOffset> LastReminder { get; set; } = new();

    public List<ReviewItem> Due(string channel, List<ReviewItem> current, int repeatMinutes, DateTimeOffset now)
    {
        Delivered.TryGetValue(channel, out var seen);
        bool repeat = repeatMinutes > 0 && LastReminder.TryGetValue(channel, out var last) && now - last >= TimeSpan.FromMinutes(repeatMinutes);
        return current.Where(x => repeat || seen == null || !seen.Contains(x.Id)).ToList();
    }

    public void Mark(string channel, IEnumerable<ReviewItem> items, DateTimeOffset now)
    {
        if (!Delivered.TryGetValue(channel, out var ids)) Delivered[channel] = ids = new();
        ids.UnionWith(items.Select(x => x.Id));
        LastReminder[channel] = now;
    }

    public void Prune(List<ReviewItem> current)
    {
        var ids = current.Select(x => x.Id).ToHashSet();
        foreach (var delivered in Delivered.Values) delivered.IntersectWith(ids);
    }
}

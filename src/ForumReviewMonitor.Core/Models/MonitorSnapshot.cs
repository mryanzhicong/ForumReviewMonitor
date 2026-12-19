using System;
using System.Collections.Generic;

namespace ForumReviewMonitor.Core.Models;

public sealed record MonitorSnapshot(List<ReviewItem> Items, ReviewStats Stats, List<string> Warnings);

public sealed class SiteSession
{
    public DateTimeOffset Due { get; set; }
    public DateTimeOffset? Attempt { get; set; }
    public DateTimeOffset? Success { get; set; }
    public bool AuthAlerted { get; set; }
    public bool Checking { get; set; }
    public string Status { get; set; } = "";
    public List<ReviewItem>? Items { get; set; }
}

public sealed record TrendBucket(DateTime Start, DateTime End, int Count);

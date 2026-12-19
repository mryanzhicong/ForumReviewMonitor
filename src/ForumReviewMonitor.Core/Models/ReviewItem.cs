using System;
using System.Collections.Generic;

namespace ForumReviewMonitor.Core.Models;

public sealed record ReviewItem(
    long Id,
    string Type,
    string Title,
    string Author,
    DateTimeOffset? CreatedAt,
    DateTimeOffset? PostCreatedAt = null)
{
    public string CreatedText => CreatedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "—";
}

public sealed record ReviewPage(List<ReviewItem> Items, string? Next, int? Total);

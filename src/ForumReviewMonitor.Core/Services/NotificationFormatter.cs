using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ForumReviewMonitor.Core.Models;

namespace ForumReviewMonitor.Core.Services;

public static class NotificationFormatter
{
    public static string Create(List<ReviewItem> items, int total, Uri forum, string title = "审核提醒")
    {
        var builder = new StringBuilder($"{forum.Authority}{forum.AbsolutePath} · {title}\n本次需提醒 {items.Count} 项，当前待处理 {total} 项。\n");
        foreach (var item in items.Take(5))
            builder.AppendLine($"[{Clip(item.Type, 24)}] {Clip(item.Title, 50)} — {Clip(item.Author, 24)}");
        if (items.Count > 5)
            builder.AppendLine($"另有 {items.Count - 5} 项，请打开审核列表查看。");
        builder.Append(new Uri(forum, "review?status=pending"));
        return builder.ToString();
    }

    public static string Clip(string text, int max) =>
        string.Concat(text.Replace('\r', ' ').Replace('\n', ' ').EnumerateRunes().Take(max).Select(x => x.ToString()));
}

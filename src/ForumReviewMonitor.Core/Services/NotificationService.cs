using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ForumReviewMonitor.Core.Clients;
using ForumReviewMonitor.Core.Models;
using ForumReviewMonitor.Core.Storage;

namespace ForumReviewMonitor.Core.Services;

public sealed class NotificationService(
    RobotWebhookClient robots,
    DeliveryStateRepository deliveryStates,
    Action<Uri, string, string> windowsNotifier)
{
    private static IEnumerable<(string Name, RobotSettings? Robot)> Channels(Settings site)
    {
        yield return ("Windows", null);
        if (site.WeCom.Enabled) yield return ("企业微信", site.WeCom);
        if (site.DingTalk.Enabled) yield return ("钉钉", site.DingTalk);
        if (site.Feishu.Enabled) yield return ("飞书", site.Feishu);
    }

    public async Task DeliverAsync(
        Settings site,
        DeliveryState state,
        List<ReviewItem> items,
        List<ReviewItem> overdue,
        List<string> warnings,
        CancellationToken ct)
    {
        int previous = state.Delivered.Values.Sum(ids => ids.Count);
        state.Prune(items);
        if (previous != state.Delivered.Values.Sum(ids => ids.Count))
            deliveryStates.Save(site, state);

        foreach (var (name, robot) in Channels(site))
        {
            ct.ThrowIfCancellationRequested();
            var now = DateTimeOffset.UtcNow;
            var key = robot == null
                ? name
                : name + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(robot.Webhook)))[..16];
            var due = state.Due(key, items, site.RepeatMinutes, now);
            var lateKey = key + ":overdue";
            var late = state.Due(lateKey, overdue, 0, now);
            if (due.Count == 0 && late.Count == 0) continue;

            var title = late.Count == 0 ? "审核提醒" : $"审核超时 ≥ {site.OverdueHours} 小时（{late.Count} 项）";
            var text = NotificationFormatter.Create(late.Concat(due).DistinctBy(x => x.Id).ToList(), items.Count, site.BaseUri, title);
            try
            {
                if (robot == null) windowsNotifier(site.BaseUri, title, text);
                else await robots.SendAsync(name, robot, text, ct);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                warnings.Add($"{name}推送失败，下次检查补发。");
                continue;
            }
            var sentAt = DateTimeOffset.UtcNow;
            if (due.Count > 0) state.Mark(key, due, sentAt);
            if (late.Count > 0) state.Mark(lateKey, late, sentAt);
            deliveryStates.Save(site, state);
        }
    }
}

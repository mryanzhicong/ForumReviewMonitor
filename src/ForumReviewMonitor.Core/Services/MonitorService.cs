using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ForumReviewMonitor.Core.Clients;
using ForumReviewMonitor.Core.Models;
using ForumReviewMonitor.Core.Storage;

namespace ForumReviewMonitor.Core.Services;

public sealed class MonitorService(
    DiscourseClient forum,
    NotificationService notifications,
    StatisticsService statistics,
    DeliveryStateRepository deliveryStates,
    ReviewStatsRepository statsRepository)
{
    // One worker per site. No mutable UI state is shared with workers.
    public async Task<MonitorSnapshot> CheckAsync(Settings site, CancellationToken ct, bool includeHistory = true)
    {
        site.Validate();
        var items = await forum.FetchAsync(site, ct);
        ct.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;
        var warnings = new List<string>();
        var state = deliveryStates.Load(site);
        var overdue = statistics.Record(site, items, now);
        await notifications.DeliverAsync(site, state, items, overdue, warnings, ct);
        try
        {
            await statistics.BackfillAsync(site, warnings, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            warnings.Add("历史时间补查未保存，下次重试。");
        }
        return new MonitorSnapshot(items, includeHistory ? statsRepository.LoadAll(site) : new ReviewStats(), warnings);
    }
}

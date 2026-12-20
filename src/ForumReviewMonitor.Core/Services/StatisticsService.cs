using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ForumReviewMonitor.Core.Clients;
using ForumReviewMonitor.Core.Models;
using ForumReviewMonitor.Core.Storage;

namespace ForumReviewMonitor.Core.Services;

public sealed class StatisticsService(DiscourseClient forum, ReviewStatsRepository statsRepository)
{
    public StatsImportPlan PreviewImport(Settings site, StatisticsFile file)
    {
        var target = new Settings { ForumUrl = site.ForumUrl };
        target.ValidateAuthentication(requireAuth: false);
        if (file.Forum != null)
        {
            if (!file.Forum.IsAbsoluteUri || file.Forum.UserInfo != "" || file.Forum.Query != "" ||
                file.Forum.Fragment != "" || file.Forum.AbsoluteUri.TrimEnd('/') != target.BaseUri.AbsoluteUri.TrimEnd('/'))
                throw new InvalidOperationException("文件中的论坛地址与当前站点不匹配，请切换到对应论坛后再导入。");
        }
        return new StatsImportPlan(target.BaseUri, file, statsRepository.LoadImportSnapshot(target));
    }

    public StatsImportResult CommitImport(Settings site, StatsImportPlan plan, bool allowLegacy)
    {
        if (plan.Forum.AbsoluteUri != site.BaseUri.AbsoluteUri)
            throw new InvalidOperationException("当前论坛已切换，请重新预览后再导入。");
        if (plan.IsLegacy && !allowLegacy)
            throw new InvalidOperationException("旧版 CSV 没有论坛地址，请确认文件来源与当前站点一致。");

        var target = new Settings { ForumUrl = plan.Forum.AbsoluteUri };
        string? backup = statsRepository.ApplyImport(target, plan.Changes, plan.VerifySnapshot);
        return new StatsImportResult(plan.Added, plan.Updated, plan.Skipped, plan.MergedStats, backup);
    }

    public List<ReviewItem> Record(Settings site, List<ReviewItem> items, DateTimeOffset now)
    {
        var stats = statsRepository.LoadActiveRows(site, items.Select(i => i.Id));
        var changes = new List<ReviewStatsRecord>();
        stats.Apply(items, now, changes);
        var overdue = new List<ReviewItem>();
        if (site.OverdueHours > 0)
        {
            var cutoff = now.AddHours(-site.OverdueHours);
            var ids = stats.Records
                .Where(r => r.CompletedAt == null && (r.ReviewQueuedAt ?? r.FirstSeen) <= cutoff)
                .Select(r => r.Id)
                .ToHashSet();
            overdue.AddRange(items.Where(i => ids.Contains(i.Id)));
        }
        statsRepository.SaveObservation(site, changes, now, items.Count > 0);
        return overdue;
    }

    public async Task<int> RetryMissingAsync(Settings site, List<string> warnings, CancellationToken ct)
    {
        site.ValidateAuthentication();
        ct.ThrowIfCancellationRequested();
        int requeued = statsRepository.RequeueBackfill(site);
        await BackfillAsync(site, warnings, ct);
        return requeued;
    }

    public async Task BackfillAsync(Settings site, List<string> warnings, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var batch = statsRepository.LoadBackfillBatch(site);
        if (batch.Count == 0) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var attempted = new List<ReviewStatsRecord>();
        foreach (var row in batch)
        {
            if (timeout.IsCancellationRequested) break;
            row.RetryAfter = null;
            attempted.Add(row);
            try
            {
                row.ServerCompletedAt = await forum.FetchCompletionTimeAsync(site, row.Id, timeout.Token);
            }
            catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                // A missing item uses the same bounded retry budget as a missing history.
            }
            catch (Exception ex) when (!ct.IsCancellationRequested &&
                ex is HttpRequestException or OperationCanceledException or System.IO.IOException)
            {
                row.RetryAfter = DateTimeOffset.UtcNow.AddMinutes(15);
                if (ex is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests })
                {
                    warnings.Add("详情请求被拒绝或限流，已暂停本轮补查，请检查认证和访问频率。");
                    break;
                }
                continue;
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
            {
                // A malformed individual detail must not discard earlier successful lookups.
            }
            row.BackfillAttempts++;
        }
        ct.ThrowIfCancellationRequested();
        statsRepository.SaveChanges(site, attempted);
        int deferred = attempted.Count(r => r.RetryAfter != null);
        if (deferred > 0) warnings.Add($"{deferred} 项请求暂时失败，15 分钟后可自动重试，未扣减补查次数。");
        int missing = attempted.Count(r => r.ServerCompletedAt == null && r.RetryAfter == null);
        if (missing > 0) warnings.Add($"{missing} 项暂缺服务器完成时间，保留本地观察时间。");
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ForumReviewMonitor.App.Infrastructure;
using ForumReviewMonitor.App.Views;
using ForumReviewMonitor.Core.Clients;
using ForumReviewMonitor.Core.Logging;
using ForumReviewMonitor.Core.Models;
using ForumReviewMonitor.Core.Services;
using ForumReviewMonitor.Core.Storage;

namespace ForumReviewMonitor.App.Controllers;

internal sealed class MonitoringController : IDisposable
{
    private readonly MonitorDataStore dataStore;
    private readonly AppLogger log;
    private readonly DiscourseClient forum = new();
    private readonly RobotWebhookClient robots = new();
    private readonly MonitorScheduler scheduler = new();
    private readonly SemaphoreSlim workers = new(4);
    private readonly Action<Action> invokeUi;

    private CancellationTokenSource? operation;
    private int activeBatches;

    public bool IsRunning { get; private set; }
    public bool IsBusy { get; private set; }
    public bool IsExiting { get; private set; }
    public string Activity { get; private set; } = "";
    public DateTimeOffset? NextCheckTime { get; private set; }
    public DiscourseClient ForumClient => forum;

    public event Action? StateChanged;
    public event Action<string, string>? ReportRequested;
    public event Action<Exception>? ErrorOccurred;
    public event Action<Settings, ReviewStats>? ActiveSiteStatsUpdated;
    public event Action<Settings>? ActiveSiteSnapshotUpdated;
    public event Action<string, string, Uri?>? NotifyWindowsRequested;

    public MonitoringController(MonitorDataStore dataStore, AppLogger log, Action<Action> invokeUi)
    {
        this.dataStore = dataStore;
        this.log = log;
        this.invokeUi = invokeUi;
    }

    public SiteSession Session(Settings site) => scheduler.For(site);

    public void ForgetSite(Uri uri) => scheduler.Forget(uri);

    public void ForgetAll(IEnumerable<Settings> sites)
    {
        foreach (var site in sites) scheduler.Forget(site.BaseUri);
    }

    public void UpdateSchedule(IEnumerable<Settings> sites)
    {
        NextCheckTime = IsRunning ? scheduler.Next(sites) : null;
    }

    public void RescheduleActiveSite(Settings site, int intervalMinutes, IEnumerable<Settings> allSites)
    {
        if (!IsRunning) return;
        scheduler.For(site).Due = DateTimeOffset.UtcNow.AddMinutes(intervalMinutes);
        UpdateSchedule(allSites);
    }

    public void HandleSystemResume(IEnumerable<Settings> sites)
    {
        if (!IsRunning) return;
        foreach (var site in sites) scheduler.For(site).Due = DateTimeOffset.UtcNow;
        NextCheckTime = DateTimeOffset.UtcNow;
        log.Write("INFO", "电脑已恢复，准备补查。");
    }

    public void SetTestState(bool? isRunning, DateTimeOffset? nextTime)
    {
        if (isRunning.HasValue) IsRunning = isRunning.Value;
        if (nextTime.HasValue) NextCheckTime = nextTime;
    }

    public async Task StartAsync(Func<bool> prepareAndApply, Func<IEnumerable<Settings>> getSites, Func<Settings> getActiveSite)
    {
        if (IsRunning || IsBusy) return;
        if (!prepareAndApply()) return;
        IsRunning = true;
        int siteCount = getSites().Count();
        ReportRequested?.Invoke("INFO", $"监控已启动，共 {siteCount} 个论坛，按各站间隔检查。");
        await CheckAsync(scheduled: false, prepareAndApply, getSites, getActiveSite);
    }

    public void Stop()
    {
        IsRunning = false;
        NextCheckTime = null;
        operation?.Cancel();
        ReportRequested?.Invoke("INFO", "监控已停止。");
        StateChanged?.Invoke();
    }

    public async Task CheckAsync(
        bool scheduled,
        Func<bool> prepareAndApply,
        Func<IEnumerable<Settings>> getSites,
        Func<Settings> getActiveSite)
    {
        if (IsExiting || (IsBusy && (!scheduled || activeBatches == 0))) return;
        if (!IsRunning && !prepareAndApply()) return;

        var sites = getSites().ToArray();
        var due = scheduler.Begin(sites, DateTimeOffset.UtcNow, manual: !scheduled);
        if (due.Length == 0) return;

        // A slow site may still be finishing when another site's next interval expires.
        operation ??= new CancellationTokenSource();
        var token = operation.Token;
        activeBatches++;
        IsBusy = true;
        Activity = "检查中";
        UpdateSchedule(sites);
        StateChanged?.Invoke();

        try
        {
            var results = await Task.WhenAll(due.Select(site => CheckSiteAsync(site, token, getSites, getActiveSite)));
            if (!token.IsCancellationRequested)
            {
                var okCount = results.Count(ok => ok);
                ReportRequested?.Invoke(
                    okCount == results.Length ? "INFO" : "WARN",
                    $"本轮检查 {results.Length} 站，{okCount} 站正常，{results.Length - okCount} 站有异常。详情见运行日志。");
            }
        }
        finally
        {
            if (--activeBatches == 0)
            {
                operation.Dispose();
                operation = null;
                IsBusy = false;
                Activity = "";
            }
            UpdateSchedule(getSites());
            if (!IsExiting) StateChanged?.Invoke();
        }
    }

    private async Task<bool> CheckSiteAsync(
        Settings site,
        CancellationToken stop,
        Func<IEnumerable<Settings>> getSites,
        Func<Settings> getActiveSite)
    {
        var session = Session(site);
        var uri = site.BaseUri;
        bool entered = false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var ct = deadline.Token;
        try
        {
            await workers.WaitAsync(stop);
            entered = true;
            deadline.CancelAfter(TimeSpan.FromMinutes(3));
            ct.ThrowIfCancellationRequested();
            if (!SiteProfileService.HasCredentials(site))
            {
                session.Status = "未配置";
                log.Write("WARN", $"[{uri}] 未填写凭据，已跳过。");
                return false;
            }
            session.Attempt = DateTimeOffset.Now;
            log.Write("INFO", $"[{uri}] 开始读取待审核列表。");
            var notifications = new NotificationService(robots, dataStore.DeliveryStates, (source, title, text) =>
                invokeUi(() =>
                {
                    if (!IsExiting && !ct.IsCancellationRequested) NotifyWindowsRequested?.Invoke(title, text, source);
                    else throw new OperationCanceledException();
                }));
            var statistics = new StatisticsService(forum, dataStore.ReviewStats);
            var service = new MonitorService(forum, notifications, statistics, dataStore.DeliveryStates, dataStore.ReviewStats);
            var snapshot = SiteProfileService.CopySite(site);
            var includeHistory = site == getActiveSite();
            var result = await Task.Run(() => service.CheckAsync(snapshot, ct, includeHistory), ct);
            if (IsExiting) return false;
            session.Success = DateTimeOffset.Now;
            session.AuthAlerted = false;
            session.Status = result.Warnings.Count == 0 ? "成功" : "有警告";
            session.Items = result.Items;
            if (site == getActiveSite())
                ActiveSiteStatsUpdated?.Invoke(site, result.Stats);
            foreach (var warning in result.Warnings) log.Write("WARN", $"[{uri}] {warning}");
            log.Write("INFO", $"[{uri}] 检查完成，待处理 {result.Items.Count} 项。");
            return result.Warnings.Count == 0;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            session.Status = "失败";
            if (IsExiting) return false;
            log.Write("ERROR", $"[{uri}] {ErrorFormatter.SafeError(ex)}");
            if (ex is AuthenticationException && !session.AuthAlerted)
            {
                session.AuthAlerted = true;
                NotifyWindowsRequested?.Invoke("认证需要更新", $"{uri} 认证失效或权限不足，请更新凭据。", uri);
            }
            return false;
        }
        finally
        {
            if (entered) workers.Release();
            scheduler.Finish(site, DateTimeOffset.UtcNow);
            UpdateSchedule(getSites());
            if (!IsExiting && site == getActiveSite()) ActiveSiteSnapshotUpdated?.Invoke(site);
        }
    }

    public async Task ValidateAuthenticationAsync(
        Settings candidate,
        Action<bool> setValidating,
        Action<string, string, ResultTone> setAuthResult)
    {
        if (IsBusy) return;
        IsBusy = true;
        Activity = "验证中";
        operation = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        setValidating(true);
        setAuthResult("正在验证…", "正在连接论坛并检查审核权限，请稍候（最多 60 秒）。可点击“停止监控”取消。", ResultTone.Info);
        log.Write("INFO", $"开始验证 {candidate.AuthMode} 认证。");
        StateChanged?.Invoke();

        bool success = false;
        string detail;
        try
        {
            var items = await forum.FetchAsync(candidate, operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            success = true;
            detail = $"{candidate.AuthMode} 验证成功，可读取 {items.Count} 个待处理项。\n验证时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}\n此次验证未推送通知；点击“保存认证”可保存当前凭据。";
        }
        catch (Exception ex)
        {
            detail = $"{candidate.AuthMode} 验证失败：{ErrorFormatter.SafeError(ex)}";
        }
        finally
        {
            IsBusy = false;
            Activity = "";
            operation.Dispose();
            operation = null;
            setValidating(false);
            StateChanged?.Invoke();
        }

        setAuthResult(success ? "验证成功" : "验证失败", detail, success ? ResultTone.Success : ResultTone.Error);
        ReportRequested?.Invoke(success ? "INFO" : "ERROR", detail);
    }

    public async Task TestPushChannelAsync(
        int index,
        string name,
        RobotSettings? robot,
        Action<int, string, string, bool?> setPushResult)
    {
        if (IsBusy) return;
        IsBusy = true;
        Activity = "测试推送中";
        operation = new CancellationTokenSource();
        StateChanged?.Invoke();
        setPushResult(index, "正在测试…", "正在向 " + name + " 发送测试通知，请稍候。", null);
        try
        {
            const string text = "Discourse 论坛审核助手：这是一条测试通知。";
            if (robot == null) NotifyWindowsRequested?.Invoke("Discourse 测试推送", text, null);
            else await robots.SendAsync(name, robot, text, operation.Token);
            string detail = name + (robot == null ? "：已提交系统通知，实际显示受 Windows 通知和勿扰设置影响。" : "：测试消息发送成功。");
            setPushResult(index, "测试成功", detail, true);
            ReportRequested?.Invoke("INFO", detail);
        }
        catch (Exception ex)
        {
            setPushResult(index, "测试失败", ErrorFormatter.SafeError(ex), false);
            ErrorOccurred?.Invoke(ex);
        }
        finally
        {
            IsBusy = false;
            Activity = "";
            operation.Dispose();
            operation = null;
            StateChanged?.Invoke();
        }
    }

    public bool IsCommittingStats { get; private set; }

    // A modal file picker or preview may stay open indefinitely. Reserve the monitor only for I/O.
    public Task<T> RunStatsOperationAsync<T>(Func<CancellationToken, T> action, bool committing, string? activity = null) =>
        RunStatsTaskAsync(ct => Task.FromResult(action(ct)), committing, activity);

    public async Task<T> RunStatsTaskAsync<T>(Func<CancellationToken, Task<T>> action, bool committing, string? activity = null)
    {
        if (IsExiting) throw new OperationCanceledException();
        if (IsBusy) throw new InvalidOperationException("当前正在检查或处理其他操作，请在完成后重试。");
        IsBusy = true;
        IsCommittingStats = committing;
        Activity = activity ?? (committing ? "备份并合并统计" : "读取统计");
        using var source = new CancellationTokenSource();
        operation = committing ? null : source;
        try
        {
            StateChanged?.Invoke();
            var result = await Task.Run(() => action(source.Token), source.Token);
            source.Token.ThrowIfCancellationRequested();
            return result;
        }
        finally
        {
            IsCommittingStats = false;
            IsBusy = false;
            Activity = "";
            operation = null;
            if (!IsExiting) StateChanged?.Invoke();
        }
    }

    public void BeginExit()
    {
        IsExiting = true;
        IsRunning = false;
        operation?.Cancel();
    }

    public void Dispose()
    {
        operation?.Dispose();
        forum.Dispose();
        robots.Dispose();
        workers.Dispose();
    }
}

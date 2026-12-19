using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows;
using ForumReviewMonitor.App.Infrastructure;
using ForumReviewMonitor.App.Views;
using ForumReviewMonitor.Core.Clients;
using ForumReviewMonitor.Core.Models;
using ForumReviewMonitor.Core.Services;
using ForumReviewMonitor.Core.Storage;
using Microsoft.Win32;

namespace ForumReviewMonitor.App.Controllers;

internal sealed class SettingsController
{
    private readonly MonitorDataStore dataStore;
    private readonly MonitoringController monitoring;

    public Settings CurrentSettings { get; private set; } = new();
    public ReviewStats CurrentStats { get; private set; } = new();
    public IEnumerable<Settings> Sites => CurrentSettings.OtherForums.Prepend(CurrentSettings);

    public event Action? ProfilesChanged;
    public event Action<Settings, bool>? ActiveSettingsChanged;
    public event Action<ReviewStats>? StatsChanged;
    public event Action<string>? ThemeChanged;
    public event Action<string, string>? ReportRequested;
    public event Action<Exception>? ErrorOccurred;
    public event Action? StateChanged;

    public SettingsController(MonitorDataStore dataStore, MonitoringController monitoring)
    {
        this.dataStore = dataStore;
        this.monitoring = monitoring;
    }

    public void LoadInitial()
    {
        CurrentSettings = dataStore.Settings.Load();
        CurrentSettings.ThemeMode = SiteProfileService.NormalizeThemeMode(CurrentSettings.ThemeMode);
        try
        {
            CurrentStats = dataStore.ReviewStats.LoadAll(CurrentSettings);
        }
        catch (Exception ex)
        {
            ReportRequested?.Invoke("WARN", ErrorFormatter.SafeError(ex));
        }
    }

    public void SetActiveStats(ReviewStats stats)
    {
        CurrentStats = stats;
        StatsChanged?.Invoke(stats);
    }

    public void Apply(Settings value)
    {
        SiteProfileService.CheckUnique(value);
        bool changed = CurrentSettings.BaseUri != value.BaseUri ||
                       CurrentSettings.AuthMode != value.AuthMode ||
                       CurrentSettings.Cookie != value.Cookie ||
                       CurrentSettings.ApiKey != value.ApiKey ||
                       CurrentSettings.ApiUsername != value.ApiUsername;
        var loaded = changed ? dataStore.ReviewStats.LoadAll(value) : CurrentStats;
        dataStore.Settings.Save(value);
        if (changed)
        {
            if (CurrentSettings.BaseUri == value.BaseUri) monitoring.ForgetSite(value.BaseUri);
            CurrentStats = loaded;
            StatsChanged?.Invoke(CurrentStats);
        }
        CurrentSettings = value;
        ActiveSettingsChanged?.Invoke(CurrentSettings, changed);
        ProfilesChanged?.Invoke();
    }

    public void SelectProfile(Settings selected, bool keepCurrent, Action<Settings> reloadControls)
    {
        var root = SiteProfileService.Select(CurrentSettings, selected, keepCurrent);
        Apply(root);
        reloadControls(root);
        StateChanged?.Invoke();
    }

    public void DeleteCurrentProfile(Window owner, Action<Settings> reloadControls)
    {
        if (monitoring.IsRunning || monitoring.IsBusy || CurrentSettings.OtherForums.Count == 0) return;
        if (MessageBox.Show(owner, $"移除 {CurrentSettings.BaseUri} 的配置和凭据？本地历史记录会保留。", "删除论坛",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        try
        {
            var old = CurrentSettings.BaseUri;
            SelectProfile(CurrentSettings.OtherForums[0], false, reloadControls);
            monitoring.ForgetSite(old);
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(ex);
        }
    }

    public void SaveAuthentication(SettingsView view)
    {
        try
        {
            Apply(view.ReadAuthentication(CurrentSettings, requireAuth: false));
            ReportRequested?.Invoke("INFO", "认证信息已加密保存。");
        }
        catch (Exception ex)
        {
            string detail = "保存失败：" + ErrorFormatter.SafeError(ex);
            view.SetAuthResult("验证失败", detail, ResultTone.Error);
            ReportRequested?.Invoke("ERROR", detail);
        }
    }

    public void SavePushChannel(SettingsView view, int index)
    {
        try
        {
            if (!Uri.TryCreate(view.DraftForumUrl.TrimEnd('/') + "/", UriKind.Absolute, out var draft) || draft != CurrentSettings.BaseUri)
                throw new InvalidOperationException("论坛地址已修改，请先保存认证，再保存推送渠道。");
            var robot = view.ReadChannel(index, testing: false);
            if (robot == null) return;
            var candidate = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(CurrentSettings))!;
            if (index == 1) candidate.WeCom = robot;
            else if (index == 2) candidate.DingTalk = robot;
            else candidate.Feishu = robot;
            Apply(candidate);
            view.SetPushResult(index, "已保存", SettingsView.ChannelName(index) + "配置已加密保存；" + (robot.Enabled ? "已启用同步推送。" : "当前未启用。"), true);
            ReportRequested?.Invoke("INFO", SettingsView.ChannelName(index) + "配置已保存。");
        }
        catch (Exception ex)
        {
            view.SetPushResult(index, "保存失败", ErrorFormatter.SafeError(ex), false);
            ErrorOccurred?.Invoke(ex);
        }
    }

    public void UpdateCloseToTray(SettingsView view, bool value)
    {
        bool previous = CurrentSettings.CloseToTray;
        if (value == previous) return;
        CurrentSettings.CloseToTray = value;
        try
        {
            dataStore.Settings.Save(CurrentSettings);
            ReportRequested?.Invoke("INFO", value ? "关闭窗口将隐藏到托盘，已自动保存。" : "关闭窗口将直接退出，已自动保存。");
        }
        catch (Exception ex)
        {
            CurrentSettings.CloseToTray = previous;
            view.RevertCloseToTray(previous);
            ErrorOccurred?.Invoke(ex);
        }
    }

    public void UpdateThemeMode(SettingsView view, string mode)
    {
        string normalized = SiteProfileService.NormalizeThemeMode(mode);
        string previous = SiteProfileService.NormalizeThemeMode(CurrentSettings.ThemeMode);
        if (normalized == previous) return;
        CurrentSettings.ThemeMode = normalized;
        try
        {
            dataStore.Settings.Save(CurrentSettings);
            ThemeChanged?.Invoke(normalized);
            string label = normalized switch { "Light" => "浅色", "Dark" => "深色", _ => "跟随系统" };
            ReportRequested?.Invoke("INFO", $"界面主题已设为{label}，已自动保存。");
        }
        catch (Exception ex)
        {
            CurrentSettings.ThemeMode = previous;
            view.RevertThemeMode(previous);
            ErrorOccurred?.Invoke(ex);
        }
    }

    public void UpdateMonitorTime(SettingsView view, MonitorTimeKind kind, int value)
    {
        int previous = kind switch
        {
            MonitorTimeKind.Interval => CurrentSettings.IntervalMinutes,
            MonitorTimeKind.Overdue => CurrentSettings.OverdueHours,
            _ => CurrentSettings.RepeatMinutes
        };
        if (value == previous) return;

        void SetTime(int v)
        {
            if (kind == MonitorTimeKind.Interval) CurrentSettings.IntervalMinutes = v;
            else if (kind == MonitorTimeKind.Overdue) CurrentSettings.OverdueHours = v;
            else CurrentSettings.RepeatMinutes = v;
        }

        SetTime(value);
        try
        {
            dataStore.Settings.Save(CurrentSettings);
            if (kind == MonitorTimeKind.Interval)
                monitoring.RescheduleActiveSite(CurrentSettings, value, Sites);
            string label = kind == MonitorTimeKind.Interval ? "检查间隔" : kind == MonitorTimeKind.Overdue ? "超时提醒" : "重复提醒";
            string unit = kind == MonitorTimeKind.Overdue ? "小时" : "分钟";
            ReportRequested?.Invoke("INFO", $"{label}已设为 {value} {unit}，已自动保存。");
            StateChanged?.Invoke();
        }
        catch (Exception ex)
        {
            SetTime(previous);
            view.RevertMonitorTime(kind, previous);
            ErrorOccurred?.Invoke(ex);
        }
    }

    public void ExportConfigurationWithDialog(Window owner)
    {
        if (monitoring.IsBusy) return;
        var choice = MessageBox.Show(
            owner,
            "是否在导出的配置中包含认证凭据（Cookie / API Key）和机器人 Webhook / 密钥？\n\n" +
            "• 选择“是”：完整导出，适合本人在新设备迁移（请妥善保管文件）。\n" +
            "• 选择“否”：脱敏导出，仅保留站点地址、检查间隔、提醒和界面设置。",
            "导出配置",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        if (choice == MessageBoxResult.Cancel) return;

        bool includeSecrets = choice == MessageBoxResult.Yes;
        var dialog = new SaveFileDialog
        {
            FileName = $"ForumReviewMonitor-config-{DateTime.Now:yyyyMMdd-HHmmss}.json",
            Filter = "JSON 配置文件|*.json"
        };
        if (dialog.ShowDialog(owner) != true) return;
        try
        {
            string json = SettingsTransferService.ExportJson(CurrentSettings, includeSecrets);
            File.WriteAllText(dialog.FileName, json, new UTF8Encoding(false));
            string modeText = includeSecrets ? "完整配置（含凭据）" : "脱敏配置（不含凭据）";
            ReportRequested?.Invoke("INFO", $"已导出 {CurrentSettings.OtherForums.Count + 1} 个站点的{modeText}。");
            MessageBox.Show(owner, $"已成功导出 {CurrentSettings.OtherForums.Count + 1} 个站点的{modeText}。", "导出配置");
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(ex);
            MessageBox.Show(owner, ErrorFormatter.SafeError(ex), "导出配置");
        }
    }

    public void ImportConfigurationWithDialog(Window owner, Action<Settings> onImported)
    {
        if (monitoring.IsRunning || monitoring.IsBusy) return;
        var dialog = new OpenFileDialog { Filter = "JSON 配置文件|*.json|所有文件|*.*" };
        if (dialog.ShowDialog(owner) != true) return;
        try
        {
            string json = File.ReadAllText(dialog.FileName, Encoding.UTF8);
            var parsed = SettingsTransferService.ParseImportJson(json, CurrentSettings);
            string secretNote = parsed.IncludesSecrets
                ? "包含认证凭据与推送配置"
                : parsed.PreservedCredentialSites > 0
                    ? $"不含凭据，已自动保留本机 {parsed.PreservedCredentialSites} 个同名站点的凭据"
                    : "不含认证凭据，导入后请补充各站凭据";
            if (MessageBox.Show(
                owner,
                $"即将导入 {parsed.SiteCount} 个论坛配置（{secretNote}）。\n\n确认替换当前配置吗？各站点本地历史统计数据库会保留。",
                "导入配置",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes)
                return;

            ImportConfiguration(parsed.Settings, onImported);
            ReportRequested?.Invoke("INFO", $"已导入 {parsed.SiteCount} 个论坛配置（{secretNote}）。");
            MessageBox.Show(owner, $"已导入 {parsed.SiteCount} 个论坛配置。", "导入配置");
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(ex);
            MessageBox.Show(owner, ErrorFormatter.SafeError(ex), "导入配置");
        }
    }

    public void ImportConfiguration(Settings imported, Action<Settings> onImported)
    {
        monitoring.ForgetAll(Sites.ToArray());
        var loadedStats = dataStore.ReviewStats.LoadAll(imported);
        dataStore.Settings.Save(imported);
        CurrentSettings = imported;
        CurrentStats = loadedStats;
        onImported(imported);
        ProfilesChanged?.Invoke();
        StatsChanged?.Invoke(CurrentStats);
        ThemeChanged?.Invoke(CurrentSettings.ThemeMode);
    }
}

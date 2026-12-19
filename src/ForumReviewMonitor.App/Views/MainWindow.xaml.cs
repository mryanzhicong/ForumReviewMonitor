using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ForumReviewMonitor.App.Controllers;
using ForumReviewMonitor.App.Infrastructure;
using ForumReviewMonitor.Core.Logging;
using ForumReviewMonitor.Core.Models;
using ForumReviewMonitor.Core.Services;
using ForumReviewMonitor.Core.Storage;
using Microsoft.Win32;

namespace ForumReviewMonitor.App.Views;

public partial class MainWindow : Window
{
    private readonly MonitorDataStore dataStore;
    private readonly AppLogger log;
    private readonly MonitoringController monitoring;
    private readonly SettingsController settingsController;
    private readonly TrayIconController tray;
    private readonly DispatcherTimer timer;

    private bool loadingProfile;
    private DateTimeOffset? lastAttempt;
    private DateTimeOffset? lastSuccess;
    private string resultStatus = "";

    internal MonitorDataStore DataStore => dataStore;
    internal AppLogger Logger => log;
    internal Settings CurrentSettings => settingsController.CurrentSettings;
    internal bool IsMonitoringRunning => monitoring.IsRunning;
    internal DateTimeOffset? NextCheckTime => monitoring.NextCheckTime;

    public MainWindow() : this(false, null) { }

    internal MainWindow(bool headless, MonitorDataStore? store = null)
    {
        dataStore = store ?? new MonitorDataStore();
        log = new AppLogger(dataStore.LogsDirectory);
        monitoring = new MonitoringController(dataStore, log, action => Dispatcher.Invoke(action));
        settingsController = new SettingsController(dataStore, monitoring);

        InitializeComponent();
        Icon = BitmapFrame.Create(AppMetadata.IconUri);
        Height = Math.Min(Height, Math.Max(MinHeight, SystemParameters.WorkArea.Height * 0.85));

        WireControllers();
        WireViews();

        settingsController.LoadInitial();
        ThemeManager.Apply(CurrentSettings.ThemeMode, this);
        SourceInitialized += (_, _) => ThemeManager.ApplyWindowTitleBar(this, ThemeManager.IsDarkActive);

        LogsTabView.LogsDirectory = dataStore.LogsDirectory;
        RefreshProfiles();
        SettingsTabView.LoadFromSettings(CurrentSettings);
        StatisticsTabView.SetStats(settingsController.CurrentStats);

        tray = new TrayIconController(
            visible: !headless,
            onShowWindow: RestoreWindow,
            onStart: async () => await StartAsync(),
            onStop: monitoring.Stop,
            onCheckNow: async () => await CheckAsync(),
            onOpenReview: () => OpenReview(),
            onShowLogs: ShowLogs,
            onExit: ExitApp,
            onBalloonClicked: source =>
            {
                if (CurrentSettings.OtherForums.Count > 0) RestoreWindow();
                else OpenReview(source: source);
            });

        log.Added += line => LogsTabView.AppendLine(line, log.Lines);

        timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += async (_, _) =>
        {
            UpdateStatus();
            if (monitoring.IsRunning && monitoring.NextCheckTime <= DateTimeOffset.UtcNow)
                await CheckAsync(scheduled: true);
        };
        timer.Start();

        SystemEvents.PowerModeChanged += PowerChanged;
        SystemEvents.UserPreferenceChanged += UserPreferenceChanged;
        Closing += OnClosing;
        log.Write("INFO", "程序启动。Windows 通知始终启用；监控尚未启动。");
        if (dataStore.Settings.LoadWarning is string warning) Report("WARN", warning);
    }

    private void WireControllers()
    {
        monitoring.StateChanged += UpdateStatus;
        monitoring.ReportRequested += Report;
        monitoring.ErrorOccurred += Error;
        monitoring.ActiveSiteStatsUpdated += (_, stats) => settingsController.SetActiveStats(stats);
        monitoring.ActiveSiteSnapshotUpdated += site => ShowSnapshot(site);
        monitoring.NotifyWindowsRequested += NotifyWindows;

        settingsController.ProfilesChanged += RefreshProfiles;
        settingsController.StatsChanged += StatisticsTabView.SetStats;
        settingsController.ThemeChanged += ApplyTheme;
        settingsController.ReportRequested += Report;
        settingsController.ErrorOccurred += Error;
        settingsController.StateChanged += UpdateStatus;
        settingsController.ActiveSettingsChanged += (site, changed) =>
        {
            SettingsTabView.BindSettings(site);
            if (changed) ShowSnapshot(site, resetPage: true);
        };
    }

    private void WireViews()
    {
        LogsTabView.ReportRequested += Report;
        ReviewListTabView.OpenItemRequested += id => OpenReview(id);
        ReviewListTabView.ReportRequested += Report;
        StatisticsTabView.Transfer = new StatisticsTransferController(monitoring, settingsController, dataStore, Report);

        SettingsTabView.ValidateAuthRequested += OnValidateAuthRequested;
        SettingsTabView.SaveAuthRequested += () => settingsController.SaveAuthentication(SettingsTabView);
        SettingsTabView.TestChannelRequested += OnTestChannelRequested;
        SettingsTabView.SaveChannelRequested += index => settingsController.SavePushChannel(SettingsTabView, index);
        SettingsTabView.CloseToTrayChanged += value => settingsController.UpdateCloseToTray(SettingsTabView, value);
        SettingsTabView.ThemeModeChanged += mode => settingsController.UpdateThemeMode(SettingsTabView, mode);
        SettingsTabView.MonitorTimeChanged += (kind, value) => settingsController.UpdateMonitorTime(SettingsTabView, kind, value);
        SettingsTabView.ImportConfigRequested += () => settingsController.ImportConfigurationWithDialog(this, OnConfigurationLoaded);
        SettingsTabView.ExportConfigRequested += () => settingsController.ExportConfigurationWithDialog(this);
    }

    private void OnConfigurationLoaded(Settings imported)
    {
        SettingsTabView.LoadFromSettings(imported, resetResults: true);
        ShowSnapshot(imported, resetPage: true);
    }

    private void ShowSnapshot(Settings site, bool resetPage = false)
    {
        var session = monitoring.Session(site);
        lastAttempt = session.Attempt;
        lastSuccess = session.Success;
        resultStatus = session.Status;
        var items = session.Items ?? new List<ReviewItem>();
        CountText.Text = session.Items == null ? "待审核：—" : $"待审核：{items.Count}";
        ReviewListTabView.SetItems(items, resetPage);
    }

    private void RefreshProfiles()
    {
        loadingProfile = true;
        try
        {
            ProfileBox.ItemsSource = settingsController.Sites.Select(s => s.BaseUri.AbsoluteUri).ToArray();
            ProfileBox.SelectedIndex = 0;
            DeleteForumButton.IsEnabled = CurrentSettings.OtherForums.Count > 0;
        }
        finally
        {
            loadingProfile = false;
        }
    }

    internal void SelectProfile(Settings selected, bool keepCurrent)
    {
        settingsController.SelectProfile(selected, keepCurrent, root =>
        {
            SettingsTabView.LoadFromSettings(root, resetResults: true);
            ShowSnapshot(root);
        });
    }

    internal void ImportConfiguration(Settings imported) =>
        settingsController.ImportConfiguration(imported, OnConfigurationLoaded);

    internal Settings ReadForMonitoring() => SettingsTabView.ReadForMonitoring(CurrentSettings);

    internal void SetTestStatus(bool? isRunning = null, string? status = null, DateTimeOffset? nextTime = null)
    {
        monitoring.SetTestState(isRunning, nextTime);
        if (status != null) resultStatus = status;
        UpdateStatus();
    }

    internal void ToggleMonitor()
    {
        if (monitoring.IsRunning || monitoring.IsBusy) monitoring.Stop();
        else _ = StartAsync();
    }

    private bool TryApplyControlsForMonitoring()
    {
        try
        {
            settingsController.Apply(ReadForMonitoring());
            return true;
        }
        catch (Exception ex)
        {
            Error(ex);
            return false;
        }
    }

    private Task StartAsync() =>
        monitoring.StartAsync(TryApplyControlsForMonitoring, () => settingsController.Sites, () => CurrentSettings);

    private Task CheckAsync(bool scheduled = false) =>
        monitoring.CheckAsync(scheduled, TryApplyControlsForMonitoring, () => settingsController.Sites, () => CurrentSettings);

    private async void OnValidateAuthRequested()
    {
        if (monitoring.IsBusy) return;
        Settings candidate;
        try
        {
            candidate = SettingsTabView.ReadAuthentication(CurrentSettings);
        }
        catch (Exception ex)
        {
            string detail = ErrorFormatter.SafeError(ex);
            SettingsTabView.SetAuthResult("验证失败", detail, ResultTone.Error);
            Report("ERROR", detail);
            return;
        }
        await monitoring.ValidateAuthenticationAsync(candidate, SettingsTabView.SetValidatingState, SettingsTabView.SetAuthResult);
    }

    private async void OnTestChannelRequested(int index)
    {
        if (monitoring.IsBusy) return;
        string name = SettingsView.ChannelName(index);
        RobotSettings? robot;
        try
        {
            robot = SettingsTabView.ReadChannel(index, testing: true);
        }
        catch (Exception ex)
        {
            SettingsTabView.SetPushResult(index, "测试失败", ErrorFormatter.SafeError(ex), false);
            Error(ex);
            return;
        }
        await monitoring.TestPushChannelAsync(index, name, robot, SettingsTabView.SetPushResult);
    }

    private void ApplyTheme(string mode)
    {
        ThemeManager.Apply(mode, this);
        SettingsTabView.RefreshThemeVisuals();
        StatisticsTabView.Refresh();
        UpdateStatus();
    }

    private void ForumChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loadingProfile || ProfileBox.SelectedIndex < 1 || monitoring.IsBusy) return;
        try { SelectProfile(CurrentSettings.OtherForums[ProfileBox.SelectedIndex - 1], true); }
        catch (Exception ex) { RefreshProfiles(); Error(ex); }
    }

    private void AddForumClick(object sender, RoutedEventArgs e)
    {
        if (monitoring.IsRunning || monitoring.IsBusy) return;
        var dialog = new AddForumDialog(this, url => SelectProfile(new Settings { ForumUrl = url }, true));
        if (dialog.ShowDialog() == true)
        {
            MainTabs.SelectedIndex = 2;
            Report("INFO", "已添加论坛，请填写该站的认证信息并保存。");
        }
    }

    private void DeleteForumClick(object sender, RoutedEventArgs e)
    {
        settingsController.DeleteCurrentProfile(this, root =>
        {
            SettingsTabView.LoadFromSettings(root, resetResults: true);
            ShowSnapshot(root);
        });
    }

    private async void ToggleMonitorClick(object sender, RoutedEventArgs e)
    {
        if (monitoring.IsRunning || monitoring.IsBusy) monitoring.Stop();
        else await StartAsync();
    }

    private async void CheckClick(object sender, RoutedEventArgs e) => await CheckAsync();

    private void ReviewClick(object sender, RoutedEventArgs e) => OpenReview();

    private void NavigationSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool narrow = e.NewSize.Width < 1040;
        Grid.SetRow(ActionBar, narrow ? 0 : 1);
        ActionBar.Margin = narrow ? new Thickness(0, 0, 0, 8) : new Thickness(0);
    }

    private void NotifyWindows(string title, string text, Uri? source = null)
    {
        tray.ShowBalloon(title, text, source ?? CurrentSettings.BaseUri);
    }

    private void UpdateStatus()
    {
        bool running = monitoring.IsRunning;
        bool busy = monitoring.IsBusy;
        var next = monitoring.NextCheckTime;

        StatusText.Text = running ? "监控：运行中" : "监控：已停止";
        CheckStateText.Text = "检查：" + (busy ? monitoring.Activity : resultStatus == "" ? "尚未检查" : resultStatus);
        CheckStateText.Foreground = (!busy ? resultStatus : "") switch
        {
            "成功" => ThemeManager.IsDarkActive ? ThemeManager.GetBrush("SuccessTextBrush", "#4ADE80") : Brushes.ForestGreen,
            "失败" => ThemeManager.IsDarkActive ? ThemeManager.GetBrush("ErrorTextBrush", "#F87171") : Brushes.Firebrick,
            "有警告" => ThemeManager.IsDarkActive ? ThemeManager.GetBrush("WarningTextBrush", "#FBBF24") : Brushes.DarkOrange,
            _ => ThemeManager.GetBrush("MutedTextBrush", "#526078")
        };
        NextText.Text = running && next.HasValue
            ? $"下次检查：{Math.Max(0, (int)(next.Value - DateTimeOffset.UtcNow).TotalSeconds) / 60:00}:{Math.Max(0, (int)(next.Value - DateTimeOffset.UtcNow).TotalSeconds) % 60:00}"
            : "下次检查：—";
        LastText.Text = $"上次检查：{lastAttempt?.ToString("MM-dd HH:mm:ss") ?? "—"}";
        SuccessText.Text = $"上次成功：{lastSuccess?.ToString("MM-dd HH:mm:ss") ?? "—"}";
        StartButton.IsEnabled = !monitoring.IsCommittingStats;
        StartButton.Content = running ? "停止监控" : busy ? "取消操作" : "启动监控";
        StartButton.Background = running || busy ? ThemeManager.GetBrush("ButtonBackgroundBrush", "#FFFFFF") : ThemeManager.GetBrush("AccentBrush", "#2563EB");
        StartButton.Foreground = running || busy ? ThemeManager.GetBrush("ButtonForegroundBrush", "#24364B") : Brushes.White;
        CheckButton.IsEnabled = !busy;
        ProfileBox.IsEnabled = !busy;
        AddForumButton.IsEnabled = !running && !busy;
        DeleteForumButton.IsEnabled = !running && !busy && CurrentSettings.OtherForums.Count > 0;
        SettingsTabView.SetOperationState(running, busy);
        StatisticsTabView.SetImportEnabled(!busy);
        tray.UpdateStatus(running);
    }

    private void Report(string level, string text)
    {
        string normalized = text.Replace('\r', ' ').Replace('\n', ' ');
        FeedbackText.Text = normalized;
        log.Write(level, normalized);
    }

    private void Error(Exception ex) => Report("ERROR", ErrorFormatter.SafeError(ex));

    private void PowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
            Dispatcher.BeginInvoke(new Action(() => monitoring.HandleSystemResume(settingsController.Sites)));
    }

    private void UserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General && !monitoring.IsExiting &&
            SiteProfileService.NormalizeThemeMode(CurrentSettings.ThemeMode) == "System")
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!monitoring.IsExiting && SiteProfileService.NormalizeThemeMode(CurrentSettings.ThemeMode) == "System")
                    ApplyTheme("System");
            }));
        }
    }

    private void OpenReview(long? id = null, Uri? source = null)
    {
        try
        {
            Process.Start(new ProcessStartInfo(
                new Uri(source ?? CurrentSettings.BaseUri, id.HasValue ? $"review/{id}" : "review?status=pending").AbsoluteUri)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex) { Error(ex); }
    }

    private void ShowLogs()
    {
        RestoreWindow();
        LogTab.IsSelected = true;
        LogsTabView.ScrollToEndIfAuto();
    }

    public void RestoreWindow()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!monitoring.IsExiting && SettingsTabView.IsCloseToTrayChecked)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        if (!monitoring.IsExiting)
        {
            e.Cancel = true;
            ExitApp();
        }
    }

    internal void ExitApp()
    {
        if (monitoring.IsExiting) return;
        if (monitoring.IsCommittingStats)
        {
            Report("INFO", "正在备份并合并统计，请在完成后退出。");
            return;
        }
        monitoring.BeginExit();
        timer.Stop();
        SystemEvents.PowerModeChanged -= PowerChanged;
        SystemEvents.UserPreferenceChanged -= UserPreferenceChanged;
        log.Write("INFO", "程序退出。");
        tray.Dispose();
        monitoring.Dispose();
        Application.Current.Shutdown();
    }
}

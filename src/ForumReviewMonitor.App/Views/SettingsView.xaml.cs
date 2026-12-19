using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ForumReviewMonitor.App.Infrastructure;
using ForumReviewMonitor.Core.Models;
using ForumReviewMonitor.Core.Services;

namespace ForumReviewMonitor.App.Views;

public enum MonitorTimeKind
{
    Interval,
    Repeat,
    Overdue
}

public enum ResultTone
{
    Neutral,
    Info,
    Success,
    Error
}

public partial class SettingsView : UserControl
{
    private readonly Dictionary<int, (string Title, string Detail, bool? Success)> pushResults = new();
    private ResultTone authResultTone = ResultTone.Neutral;
    private Settings currentSettings = new();
    private bool loadingProfile;
    private bool isBusy;

    public bool IsCloseToTrayChecked => CloseTrayBox.IsChecked == true;
    public int SelectedChannelIndex => ChannelBox.SelectedIndex;
    public string DraftForumUrl => ForumBox.Text.Trim();

    public event Action? ValidateAuthRequested;
    public event Action? SaveAuthRequested;
    public event Action<int>? TestChannelRequested;
    public event Action<int>? SaveChannelRequested;
    public event Action<bool>? CloseToTrayChanged;
    public event Action<string>? ThemeModeChanged;
    public event Action<MonitorTimeKind, int>? MonitorTimeChanged;
    public event Action? ImportConfigRequested;
    public event Action? ExportConfigRequested;

    public SettingsView()
    {
        InitializeComponent();
        CookieBox.PasswordChanged += (_, _) => { if (!loadingProfile) ResetAuthResult(); };
        ApiKeyBox.PasswordChanged += (_, _) => { if (!loadingProfile) ResetAuthResult(); };
        ForumBox.TextChanged += AddressChanged;
        UsernameBox.TextChanged += (_, _) => { if (!loadingProfile) ResetAuthResult(); };
        WeComHook.PasswordChanged += (_, _) => { if (!loadingProfile) ResetPushResult(1); };
        DingHook.PasswordChanged += (_, _) => { if (!loadingProfile) ResetPushResult(2); };
        DingSecret.PasswordChanged += (_, _) => { if (!loadingProfile) ResetPushResult(2); };
        FeishuHook.PasswordChanged += (_, _) => { if (!loadingProfile) ResetPushResult(3); };
        FeishuSecret.PasswordChanged += (_, _) => { if (!loadingProfile) ResetPushResult(3); };
        CloseTrayBox.Checked += OnCloseTrayToggled;
        CloseTrayBox.Unchecked += OnCloseTrayToggled;
        IntervalBox.TextChanged += OnMonitorTimeTextChanged;
        RepeatBox.TextChanged += OnMonitorTimeTextChanged;
        OverdueBox.TextChanged += OnMonitorTimeTextChanged;
        OverdueBox.LostKeyboardFocus += RestoreInvalidTime;
        IntervalBox.LostKeyboardFocus += RestoreInvalidTime;
        RepeatBox.LostKeyboardFocus += RestoreInvalidTime;
    }

    public void BindSettings(Settings settings)
    {
        currentSettings = settings;
        UpdateEnabledChannels(settings);
    }

    public void LoadFromSettings(Settings settings, bool resetResults = false)
    {
        currentSettings = settings;
        loadingProfile = true;
        try
        {
            ForumBox.Text = settings.ForumUrl;
            AuthBox.SelectedIndex = settings.AuthMode == "Cookie" ? 0 : 1;
            CookieBox.Password = settings.Cookie;
            ApiKeyBox.Password = settings.ApiKey;
            UsernameBox.Text = settings.ApiUsername;
            IntervalBox.Text = settings.IntervalMinutes.ToString();
            OverdueBox.Text = settings.OverdueHours.ToString();
            RepeatBox.Text = settings.RepeatMinutes.ToString();
            CloseTrayBox.IsChecked = settings.CloseToTray;
            SelectThemeItem(settings.ThemeMode);
            WeComEnabled.IsChecked = settings.WeCom.Enabled;
            WeComHook.Password = settings.WeCom.Webhook;
            DingEnabled.IsChecked = settings.DingTalk.Enabled;
            DingHook.Password = settings.DingTalk.Webhook;
            DingSecret.Password = settings.DingTalk.Secret;
            FeishuEnabled.IsChecked = settings.Feishu.Enabled;
            FeishuHook.Password = settings.Feishu.Webhook;
            FeishuSecret.Password = settings.Feishu.Secret;
            UpdateEnabledChannels(settings);
            if (resetResults)
            {
                pushResults.Clear();
                DisplayPushResult(ChannelBox.SelectedIndex);
                ResetAuthResult();
            }
        }
        finally
        {
            loadingProfile = false;
        }
    }

    public void UpdateEnabledChannels(Settings settings)
    {
        var names = new List<string> { "Windows 通知（始终启用）" };
        if (settings.WeCom.Enabled) names.Add("企业微信");
        if (settings.DingTalk.Enabled) names.Add("钉钉");
        if (settings.Feishu.Enabled) names.Add("飞书");
        EnabledChannelsText.Text = "当前已启用：" + string.Join("、", names);
    }

    public void SetOperationState(bool running, bool busy)
    {
        isBusy = busy;
        TestButton.IsEnabled = !busy;
        ExportConfigButton.IsEnabled = !busy;
        ImportConfigButton.IsEnabled = !running && !busy;
        AuthSettingsPanel.IsEnabled = PushSettingsPanel.IsEnabled = !running && !busy;
    }

    public void SetValidatingState(bool validating)
    {
        ValidateButton.Content = validating ? "正在验证…" : "验证认证";
    }

    public void RevertCloseToTray(bool value)
    {
        loadingProfile = true;
        try { CloseTrayBox.IsChecked = value; }
        finally { loadingProfile = false; }
    }

    public void RevertThemeMode(string themeMode)
    {
        loadingProfile = true;
        try { SelectThemeItem(themeMode); }
        finally { loadingProfile = false; }
    }

    public void RefreshThemeVisuals()
    {
        ApplyAuthTone(authResultTone);
        DisplayPushResult(ChannelBox.SelectedIndex);
    }

    private void SelectThemeItem(string? mode)
    {
        var normalized = SiteProfileService.NormalizeThemeMode(mode);
        ThemeBox.SelectedIndex = normalized switch
        {
            "Light" => 1,
            "Dark" => 2,
            _ => 0
        };
    }

    private string ReadSelectedThemeMode() => ThemeBox.SelectedIndex switch
    {
        1 => "Light",
        2 => "Dark",
        _ => "System"
    };

    public void RevertMonitorTime(MonitorTimeKind kind, int value)
    {
        loadingProfile = true;
        try
        {
            var box = kind switch
            {
                MonitorTimeKind.Interval => IntervalBox,
                MonitorTimeKind.Overdue => OverdueBox,
                _ => RepeatBox
            };
            box.Text = value.ToString();
        }
        finally { loadingProfile = false; }
    }

    public Settings ReadForMonitoring(Settings active)
    {
        var result = ReadControls(active, auth: false);
        if (SiteProfileService.HasCredentials(active) && !SiteProfileService.HasCredentials(result))
            throw new InvalidOperationException("当前站的凭据已清空，请先保存认证以确认此修改，或重新填写凭据。");
        if (!result.OtherForums.Prepend(result).Any(SiteProfileService.HasCredentials))
            throw new InvalidOperationException("请至少为一个论坛填写认证凭据。");
        return result;
    }

    public Settings ReadControls(Settings active, bool auth = true)
    {
        if (!int.TryParse(IntervalBox.Text, out int interval) || !int.TryParse(RepeatBox.Text, out int repeat))
            throw new InvalidOperationException("检查间隔和重复提醒必须填写整数分钟。");
        if (!int.TryParse(OverdueBox.Text, out int hours))
            throw new InvalidOperationException("超时提醒应填写整数小时。");
        var value = new Settings
        {
            ForumUrl = ForumBox.Text.Trim(),
            AuthMode = AuthBox.SelectedIndex == 0 ? "Cookie" : "API Key",
            Cookie = CookieBox.Password.Trim(),
            ApiKey = ApiKeyBox.Password.Trim(),
            ApiUsername = UsernameBox.Text.Trim(),
            IntervalMinutes = interval,
            RepeatMinutes = repeat,
            OverdueHours = hours,
            CloseToTray = CloseTrayBox.IsChecked == true,
            ThemeMode = ReadSelectedThemeMode(),
            WeCom = new RobotSettings { Enabled = WeComEnabled.IsChecked == true, Webhook = WeComHook.Password.Trim() },
            DingTalk = new RobotSettings { Enabled = DingEnabled.IsChecked == true, Webhook = DingHook.Password.Trim(), Secret = DingSecret.Password.Trim() },
            Feishu = new RobotSettings { Enabled = FeishuEnabled.IsChecked == true, Webhook = FeishuHook.Password.Trim(), Secret = FeishuSecret.Password.Trim() },
            OtherForums = active.OtherForums
        };
        value.Validate(auth);
        return value;
    }

    public Settings ReadAuthentication(Settings active, bool requireAuth = true)
    {
        var candidate = new Settings
        {
            ForumUrl = ForumBox.Text.Trim(),
            AuthMode = AuthBox.SelectedIndex == 0 ? "Cookie" : "API Key",
            Cookie = CookieBox.Password.Trim(),
            ApiKey = ApiKeyBox.Password.Trim(),
            ApiUsername = UsernameBox.Text.Trim(),
            IntervalMinutes = active.IntervalMinutes,
            RepeatMinutes = active.RepeatMinutes,
            OverdueHours = active.OverdueHours,
            CloseToTray = active.CloseToTray,
            ThemeMode = active.ThemeMode,
            WeCom = active.WeCom,
            DingTalk = active.DingTalk,
            Feishu = active.Feishu,
            OtherForums = active.OtherForums
        };
        SiteProfileService.CheckUnique(candidate);
        if (candidate.BaseUri != active.BaseUri)
        {
            candidate.WeCom = new();
            candidate.DingTalk = new();
            candidate.Feishu = new();
        }
        candidate.ValidateAuthentication(requireAuth);
        return candidate;
    }

    public static string ChannelName(int index) => index switch
    {
        0 => "Windows",
        1 => "企业微信",
        2 => "钉钉",
        3 => "飞书",
        _ => throw new InvalidOperationException("请选择推送渠道。")
    };

    public RobotSettings? ReadChannel(int index, bool testing)
    {
        RobotSettings? robot = index switch
        {
            0 => null,
            1 => new RobotSettings { Enabled = testing || WeComEnabled.IsChecked == true, Webhook = WeComHook.Password.Trim() },
            2 => new RobotSettings { Enabled = testing || DingEnabled.IsChecked == true, Webhook = DingHook.Password.Trim(), Secret = DingSecret.Password.Trim() },
            3 => new RobotSettings { Enabled = testing || FeishuEnabled.IsChecked == true, Webhook = FeishuHook.Password.Trim(), Secret = FeishuSecret.Password.Trim() },
            _ => throw new InvalidOperationException("请选择推送渠道。")
        };
        if (robot != null) Settings.ValidatePushChannel(ChannelName(index), robot);
        return robot;
    }

    public void ResetAuthResult()
    {
        if (AuthResultTitle == null || isBusy) return;
        SetAuthResult("尚未验证", "认证信息已修改，请重新验证。", ResultTone.Neutral);
    }

    public void SetAuthResult(string title, string detail, ResultTone tone)
    {
        authResultTone = tone;
        AuthResultTitle.Text = title;
        AuthResultText.Text = detail;
        ApplyAuthTone(tone);
    }

    private void ApplyAuthTone(ResultTone tone)
    {
        if (AuthResultPanel == null || AuthResultTitle == null) return;
        AuthResultPanel.Background = tone switch
        {
            ResultTone.Success => ThemeManager.GetBrush("SuccessPanelBrush", "#E8F5EC"),
            ResultTone.Error => ThemeManager.GetBrush("ErrorPanelBrush", "#FFF0EE"),
            ResultTone.Info => ThemeManager.GetBrush("InfoPanelBrush", "#EAF2FF"),
            _ => ThemeManager.GetBrush("NeutralPanelBrush", "#EDF2F8")
        };
        AuthResultTitle.Foreground = tone switch
        {
            ResultTone.Success => ThemeManager.GetBrush("SuccessTextBrush", "#166534"),
            ResultTone.Error => ThemeManager.GetBrush("ErrorTextBrush", "#B42318"),
            ResultTone.Info => ThemeManager.GetBrush("InfoTextBrush", "#1D4ED8"),
            _ => ThemeManager.GetBrush("PrimaryTextBrush", "#334155")
        };
    }

    public void SetPushResult(int index, string title, string detail, bool? success)
    {
        pushResults[index] = (title, detail, success);
        if (ChannelBox.SelectedIndex == index) DisplayPushResult(index);
    }

    internal void AdjustTimeByTag(string tag)
    {
        AdjustTime(tag.StartsWith("Interval", StringComparison.Ordinal) ? IntervalBox : RepeatBox, tag.EndsWith('+') ? 1 : -1);
    }

    internal void TriggerValidate() => ValidateAuthRequested?.Invoke();
    internal void TriggerTestChannel() => TestChannelRequested?.Invoke(ChannelBox.SelectedIndex);
    internal void TriggerSaveChannel() => SaveChannelRequested?.Invoke(ChannelBox.SelectedIndex);

    private void ResetPushResult(int index)
    {
        if (isBusy) return;
        pushResults.Remove(index);
        if (ChannelBox.SelectedIndex == index) DisplayPushResult(index);
    }

    private void DisplayPushResult(int index)
    {
        var result = pushResults.TryGetValue(index, out var saved)
            ? saved
            : (Title: "尚未测试", Detail: "点击当前渠道的测试按钮，结果会显示在这里。", Success: (bool?)null);
        PushResultTitle.Text = result.Title;
        PushResultText.Text = result.Detail;
        PushResultPanel.Background = result.Success == true
            ? ThemeManager.GetBrush("SuccessPanelBrush", "#E8F5EC")
            : result.Success == false
                ? ThemeManager.GetBrush("ErrorPanelBrush", "#FFF0EE")
                : ThemeManager.GetBrush("NeutralPanelBrush", "#EDF2F8");
        PushResultTitle.Foreground = result.Success == true
            ? ThemeManager.GetBrush("SuccessTextBrush", "#166534")
            : result.Success == false
                ? ThemeManager.GetBrush("ErrorTextBrush", "#B42318")
                : ThemeManager.GetBrush("MutedTextBrush", "#526078");
    }

    private void AuthChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CookiePanel == null || ApiPanel == null) return;
        CookiePanel.Visibility = AuthBox.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        ApiPanel.Visibility = AuthBox.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        if (!loadingProfile) ResetAuthResult();
    }

    private void ChannelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (WindowsConfig == null || PushResultPanel == null) return;
        int index = ChannelBox.SelectedIndex;
        WindowsConfig.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        WeComConfig.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        DingConfig.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        FeishuConfig.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;
        TestButton.Content = "测试 " + ChannelName(index) + " 通知";
        SaveChannelButton.Visibility = index == 0 ? Visibility.Collapsed : Visibility.Visible;
        DisplayPushResult(index);
    }

    private void AddressChanged(object sender, TextChangedEventArgs e)
    {
        if (loadingProfile) return;
        CookieBox.Clear();
        ApiKeyBox.Clear();
        UsernameBox.Clear();
        WeComEnabled.IsChecked = DingEnabled.IsChecked = FeishuEnabled.IsChecked = false;
        WeComHook.Clear();
        DingHook.Clear();
        DingSecret.Clear();
        FeishuHook.Clear();
        FeishuSecret.Clear();
        ResetAuthResult();
    }

    private void OnCloseTrayToggled(object sender, RoutedEventArgs e)
    {
        if (loadingProfile) return;
        CloseToTrayChanged?.Invoke(CloseTrayBox.IsChecked == true);
    }

    private void ThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loadingProfile || ThemeBox == null || ThemeBox.SelectedIndex < 0) return;
        ThemeModeChanged?.Invoke(ReadSelectedThemeMode());
    }

    private void OnMonitorTimeTextChanged(object sender, TextChangedEventArgs e)
    {
        if (loadingProfile) return;
        var box = (TextBox)sender;
        var kind = box == IntervalBox ? MonitorTimeKind.Interval : box == OverdueBox ? MonitorTimeKind.Overdue : MonitorTimeKind.Repeat;
        int min = kind == MonitorTimeKind.Interval ? 1 : 0;
        int max = kind == MonitorTimeKind.Interval ? 1440 : kind == MonitorTimeKind.Overdue ? 8760 : 10080;
        if (!int.TryParse(box.Text, out int value) || value < min || value > max)
        {
            box.ToolTip = $"请输入 {min}–{max} 的整数，当前输入尚未保存。";
            return;
        }
        box.ToolTip = null;
        MonitorTimeChanged?.Invoke(kind, value);
    }

    private void RestoreInvalidTime(object sender, KeyboardFocusChangedEventArgs e)
    {
        var box = (TextBox)sender;
        box.Text = (box == IntervalBox ? currentSettings.IntervalMinutes : box == OverdueBox ? currentSettings.OverdueHours : currentSettings.RepeatMinutes).ToString();
        box.ToolTip = null;
    }

    private void AdjustTime(TextBox box, int delta)
    {
        int minimum = box == IntervalBox ? 1 : 0;
        int maximum = box == IntervalBox ? 1440 : 10080;
        int fallback = box == IntervalBox ? 15 : 0;
        int value = int.TryParse(box.Text, out int parsed) ? Math.Clamp(parsed, minimum, maximum) : fallback;
        box.Text = Math.Clamp(value + delta, minimum, maximum).ToString();
        box.CaretIndex = box.Text.Length;
    }

    private void AdjustTimeClick(object sender, RoutedEventArgs e)
    {
        AdjustTimeByTag((string)((FrameworkElement)sender).Tag);
    }

    private void TimeKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down)
        {
            AdjustTime((TextBox)sender, e.Key == Key.Up ? 1 : -1);
            e.Handled = true;
        }
    }

    private void ValidateClick(object sender, RoutedEventArgs e) => ValidateAuthRequested?.Invoke();
    private void SaveAuthClick(object sender, RoutedEventArgs e) => SaveAuthRequested?.Invoke();
    private void TestClick(object sender, RoutedEventArgs e) => TestChannelRequested?.Invoke(ChannelBox.SelectedIndex);
    private void SaveChannelClick(object sender, RoutedEventArgs e) => SaveChannelRequested?.Invoke(ChannelBox.SelectedIndex);
    private void ImportConfigClick(object sender, RoutedEventArgs e) => ImportConfigRequested?.Invoke();
    private void ExportConfigClick(object sender, RoutedEventArgs e) => ExportConfigRequested?.Invoke();
}

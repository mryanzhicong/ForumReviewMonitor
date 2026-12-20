using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ForumReviewMonitor.Core.Storage;

namespace ForumReviewMonitor.App.Views;

internal partial class StatisticsBackupDialog : Window
{
    private sealed record Entry(StatsBackup Backup)
    {
        public string Time => Backup.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        public string Size => $"{Backup.Bytes / 1024.0:N1} KB";
        public string Origin => Backup.Legacy ? "旧版 · 待确认" : "本站";
    }

    private readonly bool canRestore;
    internal StatsBackup? Selected { get; private set; }

    internal StatisticsBackupDialog(Uri site, IReadOnlyList<StatsBackup> copies, bool running)
    {
        InitializeComponent();
        SiteName.Text = site.AbsoluteUri;
        SiteName.ToolTip = site.AbsoluteUri;
        canRestore = !running;
        Hint.Text = running ? "监控中可创建备份。请停止监控后再恢复统计。" :
            "恢复会覆盖本站全部看板统计。程序会先备份当前数据库，通知去重记录和配置保持不变。";
        Empty.Visibility = copies.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Copies.ItemsSource = copies.Select(b => new Entry(b)).ToList();
    }

    private void OnSelection(object sender, SelectionChangedEventArgs e) =>
        RestoreButton.IsEnabled = canRestore && Copies.SelectedItem is Entry;

    private void CreateClick(object sender, RoutedEventArgs e) => DialogResult = true;

    private void RestoreClick(object sender, RoutedEventArgs e)
    {
        if (!canRestore || Copies.SelectedItem is not Entry entry) return;
        var warning = entry.Backup.Legacy ? "旧版备份没有内置论坛标识，请先确认它来自本站。\n\n" : "";
        if (MessageBox.Show(this, warning + $"确认使用 {entry.Time} 的备份替换 {SiteName.Text} 的全部统计？\n\n恢复前会自动备份当前数据。恢复后可用该备份撤销。", "确认恢复统计",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Selected = entry.Backup;
        DialogResult = true;
    }
}

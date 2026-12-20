using System;
using System.Collections.Generic;
using System.Linq;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ForumReviewMonitor.App.Controllers;
using ForumReviewMonitor.App.Infrastructure;
using ForumReviewMonitor.Core.Models;
using ForumReviewMonitor.Core.Services;


namespace ForumReviewMonitor.App.Views;

public partial class StatisticsView : UserControl
{
    private ReviewStats stats = new();
    private bool updatingPeriod;

    internal StatisticsTransferController? Transfer { get; set; }

    public StatisticsView()
    {
        InitializeComponent();
        Refresh();
    }

    public void SetImportEnabled(bool enabled)
    {
        ImportStatsButton.IsEnabled = MaintenanceButton.IsEnabled = enabled;
    }

    private void MaintenanceClick(object sender, RoutedEventArgs e)
    {
        var menu = MaintenanceButton.ContextMenu!;
        menu.PlacementTarget = MaintenanceButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private async void RetryClick(object sender, RoutedEventArgs e)
    {
        if (Transfer != null) await Transfer.RetryAsync(Window.GetWindow(this));
    }

    private async void BackupsClick(object sender, RoutedEventArgs e)
    {
        if (Transfer != null) await Transfer.ManageBackupsAsync(Window.GetWindow(this));
    }

    public void SetStats(ReviewStats newStats)
    {
        stats = newStats;
        Refresh();
    }

    public void Refresh()
    {
        if (StatsGrid == null || DistributionPanel == null) return;
        var from = StatsFrom.SelectedDate;
        var to = StatsTo.SelectedDate;
        StatsRangeError.Text = from > to ? "起始日期不能晚于结束日期" : "";
        var model = new StatisticsSummary(stats.Records, from, to, DateTimeOffset.Now);
        StatsTotalText.Text = model.Rows.Count.ToString();
        StatsCompletedText.Text = (model.Rows.Count - model.Pending).ToString();
        StatsPendingText.Text = model.Pending.ToString();
        StatsAvgText.Text = model.Average;
        StatsMedianText.Text = model.Median;
        StatsLongestText.Text = model.Longest;
        RenderDistribution(model.Durations);
        RenderTrend(model.Trend);
        StatsGrid.ItemsSource = model.Rows;
        ExportStatsButton.IsEnabled = model.Rows.Count > 0;
    }

    internal void ApplyPeriodDays(int days)
    {
        updatingPeriod = true;
        try
        {
            var today = DateTime.Today;
            StatsFrom.SelectedDate = days == 0 ? null : today.AddDays(1 - days);
            StatsTo.SelectedDate = days == 0 ? null : today;
        }
        finally
        {
            updatingPeriod = false;
        }
        Refresh();
    }

    private void StatsDateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!updatingPeriod) Refresh();
    }

    private void StatsPeriodClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && int.TryParse(button.Tag?.ToString(), out var days))
            ApplyPeriodDays(days);
    }

    private void RenderTrend(IReadOnlyList<TrendBucket> trend)
    {
        TrendPanel.Children.Clear();
        TrendScale.Text = TrendStart.Text = TrendEnd.Text = "";
        if (trend.Count == 0)
        {
            TrendPanel.Children.Add(new TextBlock { Text = "所选日期内暂无记录。", Foreground = ThemeManager.GetBrush("MutedTextBrush", "#526078"), VerticalAlignment = VerticalAlignment.Center });
            return;
        }

        int width = (trend[0].End - trend[0].Start).Days + 1;
        TrendScale.Text = width == 1 ? "按天统计" : $"每 {width} 天一组";
        TrendStart.Text = trend[0].Start.ToString("yyyy-MM-dd");
        if (trend[0].Start != trend[^1].End) TrendEnd.Text = trend[^1].End.ToString("yyyy-MM-dd");
        int peak = trend.Max(t => t.Count);
        var blue = ThemeManager.GetBrush("AccentBrush", "#2563EB");
        var zeroBar = ThemeManager.GetBrush("CardBorderBrush", "#DCE4EE");
        foreach (var bucket in trend)
        {
            string label = bucket.Start == bucket.End ? $"{bucket.Start:yyyy-MM-dd}" : $"{bucket.Start:yyyy-MM-dd} 至 {bucket.End:yyyy-MM-dd}";
            var column = new Grid { Background = Brushes.Transparent, ToolTip = $"{label} 新增 {bucket.Count} 项" };
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
            if (bucket.Count > 0)
            {
                stack.Children.Add(new Viewbox
                {
                    Height = 16,
                    StretchDirection = StretchDirection.DownOnly,
                    Child = new TextBlock { Text = bucket.Count.ToString(), FontSize = 11, Foreground = blue }
                });
            }
            stack.Children.Add(new Border
            {
                Height = bucket.Count == 0 ? 1 : Math.Max(2, 39.0 * bucket.Count / peak),
                MaxWidth = 36,
                Background = bucket.Count == 0 ? zeroBar : blue,
                CornerRadius = new CornerRadius(3, 3, 0, 0),
                Margin = new Thickness(3, 0, 3, 0)
            });
            column.Children.Add(stack);
            TrendPanel.Children.Add(column);
        }
    }

    private void RenderDistribution(IReadOnlyList<TimeSpan> durations)
    {
        DistributionPanel.Children.Clear();
        DistributionPanel.Columns = durations.Count == 0 ? 1 : 2;
        var muted = ThemeManager.GetBrush("MutedTextBrush", "#526078");
        var primary = ThemeManager.GetBrush("PrimaryTextBrush", "#1E293B");
        var track = ThemeManager.GetBrush("ProgressTrackBrush", "#E8EDF5");
        var accent = ThemeManager.GetBrush("AccentBrush", "#2563EB");
        if (durations.Count == 0)
        {
            DistributionPanel.Children.Add(new TextBlock { Text = "暂无已完成记录，审核完成后将在此显示分布。", Foreground = muted });
            return;
        }
        int[] counts =
        {
            durations.Count(d => d.TotalHours < 6),
            durations.Count(d => d.TotalHours >= 6 && d.TotalHours < 24),
            durations.Count(d => d.TotalHours >= 24 && d.TotalHours < 72),
            durations.Count(d => d.TotalHours >= 72)
        };
        string[] labels = { "< 6 小时", "6–24 小时", "1–3 天", "≥ 3 天" };
        int max = counts.Max();
        foreach (int i in new[] { 0, 2, 1, 3 })
        {
            var row = new Grid { Margin = new Thickness(i < 2 ? 0 : 12, 0, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = labels[i], VerticalAlignment = VerticalAlignment.Center, Foreground = muted });
            var bar = new ProgressBar
            {
                Minimum = 0,
                Maximum = max,
                Value = counts[i],
                Height = 12,
                Margin = new Thickness(6, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = track,
                Foreground = accent,
                BorderThickness = new Thickness(0)
            };
            Grid.SetColumn(bar, 1);
            row.Children.Add(bar);
            row.Children.Add(new TextBlock
            {
                Text = $"{counts[i]}（{counts[i] * 100.0 / durations.Count:0.#}%）",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = primary
            });
            Grid.SetColumn(row.Children[^1], 2);
            DistributionPanel.Children.Add(row);
        }
    }

    private async void ExportStatsClick(object sender, RoutedEventArgs e)
    {
        if (Transfer == null) return;
        var rows = StatsGrid.Items.Cast<ReviewStatsRecord>().ToList();
        if (rows.Count > 0) await Transfer.ExportAsync(Window.GetWindow(this), rows);
    }

    private async void ImportStatsClick(object sender, RoutedEventArgs e)
    {
        if (Transfer != null) await Transfer.ImportAsync(Window.GetWindow(this));
    }
}

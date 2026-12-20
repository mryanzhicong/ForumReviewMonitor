using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ForumReviewMonitor.App;
using ForumReviewMonitor.App.Controllers;
using ForumReviewMonitor.Core.Clients;
using ForumReviewMonitor.Core.Services;
using ForumReviewMonitor.App.Infrastructure;
using ForumReviewMonitor.App.Views;
using ForumReviewMonitor.Core.Models;
using ForumReviewMonitor.Core.Storage;

internal static class Program
{
    private static int passed;

    [STAThread]
    public static void Main()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ForumReviewMonitor.App.Tests." + Guid.NewGuid().ToString("N"));
        var store = new MonitorDataStore(tempDir);
        var app = new App();
        app.InitializeComponent();
        var window = new MainWindow(headless: true, store: store);
        try
        {
            var reviewView = window.ReviewListTabView;
            var statsView = window.StatisticsTabView;
            var settingsView = window.SettingsTabView;
            var logsView = window.LogsTabView;
            settingsView.ThemeBox.SelectedIndex = 1; // Ensure deterministic light palette for color assertions.

            var interval = settingsView.IntervalBox;
            var repeat = settingsView.RepeatBox;
            void Step(string tag) => settingsView.AdjustTimeByTag(tag);

            interval.Text = "15"; Step("Interval,+"); Check(interval.Text == "16", "mouse increment");
            Step("Interval,-"); Check(interval.Text == "15", "mouse decrement");
            interval.Text = "1"; Step("Interval,-"); Check(interval.Text == "1", "interval minimum");
            interval.Text = "1440"; Step("Interval,+"); Check(interval.Text == "1440", "interval maximum");
            repeat.Text = "0"; Step("Repeat,-"); Check(repeat.Text == "0", "repeat minimum");
            repeat.Text = "10080"; Step("Repeat,+"); Check(repeat.Text == "10080", "repeat maximum");
            interval.Text = "invalid"; Step("Interval,+"); Check(interval.Text == "16", "invalid typed value repaired");
            interval.Text = "15"; repeat.Text = "0";

            var channels = settingsView.ChannelBox;
            channels.SelectedIndex = 1;
            Check(settingsView.WeComConfig.Visibility == Visibility.Visible &&
                  settingsView.DingConfig.Visibility == Visibility.Collapsed &&
                  settingsView.WindowsConfig.Visibility == Visibility.Collapsed,
                  "only selected channel displayed");
            settingsView.WeComHook.Password = "draft-value";
            settingsView.WeComEnabled.IsChecked = true;
            channels.SelectedIndex = 2; channels.SelectedIndex = 1;
            Check(settingsView.WeComHook.Password == "draft-value" && settingsView.WeComEnabled.IsChecked == true, "channel switching preserves draft and enabled state");
            settingsView.WeComHook.Password = "";
            settingsView.TriggerTestChannel();
            Check(settingsView.PushResultTitle.Text == "测试失败", "current channel failure is inline without dialog");
            channels.SelectedIndex = 2;
            Check(settingsView.PushResultTitle.Text == "尚未测试", "channel results are independent");
            channels.SelectedIndex = 1;
            Check(settingsView.PushResultTitle.Text == "测试失败", "channel result retained");
            channels.SelectedIndex = 0;
            Check(settingsView.SaveChannelButton.Visibility == Visibility.Collapsed && settingsView.TestButton.Content.ToString()!.Contains("Windows"), "Windows always-on configuration");

            settingsView.CookieBox.Password = "";
            settingsView.TriggerValidate();
            Check(settingsView.AuthResultTitle.Text == "验证失败", "authentication failure is inline without dialog");
            Check(app.Windows.Count == 1, "no result dialog or extra window");

            string output = Path.Combine(AppContext.BaseDirectory, "screenshots");
            Directory.CreateDirectory(output);

            // Render the actual WPF visual tree without opening a desktop window or sending notifications.
            var content = (FrameworkElement)window.Content;
            var tabs = window.MainTabs;
            window.StartButton.IsEnabled = false;
            content.Measure(new Size(1100, 620)); content.Arrange(new Rect(0, 0, 1100, 620)); content.UpdateLayout();
            var startSurface = (Border)window.StartButton.Template.FindName("Surface", window.StartButton);
            Check(System.Windows.Documents.TextElement.GetForeground(startSurface).ToString() == "#FF58677A", "disabled primary button retains dark readable text");
            Check(settingsView.EnabledChannelsText.Text.Contains("Windows") && !settingsView.EnabledChannelsText.Text.Contains("企业微信"), "enabled summary reflects saved configuration rather than unsaved switches");
            window.StartButton.IsEnabled = true;
            Check(Grid.GetRow(window.ActionBar) == 1, "wide layout shares navigation row");

            window.SetTestStatus(status: "成功");
            Check(window.CheckStateText.Foreground.ToString() == "#FF228B22", "successful check status is fully green");
            window.SetTestStatus(status: "失败");
            Check(window.CheckStateText.Foreground.ToString() == "#FFB22222", "failed check status remains fully red");
            window.SetTestStatus(isRunning: true, status: "");
            Check(window.StartButton.Content.ToString() == "停止监控", "combined button shows stop while running");
            window.ToggleMonitor();
            Check(!window.IsMonitoringRunning && window.StartButton.Content.ToString() == "启动监控", "combined button stops monitoring and returns to start");

            var actionButtons = window.ActionBar.Children.Cast<Button>().ToArray();
            Check(actionButtons.All(button => Math.Abs(button.ActualWidth - 140) < 0.1), "main action buttons have equal widths");
            double ActionGap(int i) => actionButtons[i + 1].TranslatePoint(new Point(), content).X - actionButtons[i].TranslatePoint(new Point(actionButtons[i].ActualWidth, 0), content).X;
            Check(Math.Abs(ActionGap(0) - 8) < 0.1 && Math.Abs(ActionGap(1) - 8) < 0.1, "main action buttons have equal gaps");

            var firstTab = (TabItem)tabs.Items[0];
            tabs.SelectedIndex = 0; content.UpdateLayout();
            double firstX = firstTab.TranslatePoint(new Point(), content).X;
            tabs.SelectedIndex = 1; content.UpdateLayout();
            Check(Math.Abs(firstX - firstTab.TranslatePoint(new Point(), content).X) < 0.1, "tab strip left edge remains fixed after selection change");
            Check(!reviewView.ReviewFirst.IsEnabled && !reviewView.ReviewLast.IsEnabled, "empty list disables first and last buttons");

            var fixtureItems = Enumerable.Range(1, 25).Select(i => new ReviewItem(i, "待审主题", "分页测试标题 " + i, "测试作者", DateTimeOffset.Now)).ToList();
            tabs.SelectedIndex = 0; content.UpdateLayout();
            reviewView.SetItems(fixtureItems);
            var ids = new HashSet<long>();
            for (int i = 0; i < 30; i++)
            {
                Check(reviewView.ReviewGrid.Items.Count == (i < 2 ? 10 : 5), "fixed page size: 10, 10, 5 for 25 items");
                foreach (ReviewItem row in reviewView.ReviewGrid.Items) Check(ids.Add(row.Id), "review item appears once across pages");
                if (!reviewView.ReviewNext.IsEnabled) break;
                reviewView.NavigatePage("1");
            }
            Check(ids.Count == 25, "pagination covers full snapshot");
            reviewView.NavigatePage("-2");
            content.Measure(new Size(1040, 620)); content.Arrange(new Rect(0, 0, 1040, 620)); content.UpdateLayout();
            var reviewGrid = reviewView.ReviewGrid;
            Check(reviewGrid.Items.Count == 10, "resizing keeps ten items per page");
            Check(reviewGrid.RowHeight * 10 + reviewGrid.ColumnHeaderHeight <= reviewGrid.ActualHeight, "ten rows fit minimum window without scrolling");
            reviewView.NavigatePage("last");
            Check(((ReviewItem)reviewGrid.Items[0]).Id == 21 && reviewGrid.Items.Count == 5 && !reviewView.ReviewLast.IsEnabled, "last button jumps to final partial page");
            reviewView.NavigatePage("first");
            Check(((ReviewItem)reviewGrid.Items[0]).Id == 1 && reviewGrid.Items.Count == 10 && !reviewView.ReviewFirst.IsEnabled, "first button returns to first page");

            bool FirstCellCentered(DataGrid grid)
            {
                content.UpdateLayout();
                var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0)!;
                var cell = Find<DataGridCell>(row)!;
                var label = Find<TextBlock>(cell)!;
                double top = label.TranslatePoint(new Point(), cell).Y;
                double bottom = cell.ActualHeight - top - label.ActualHeight;
                return Math.Abs(top - bottom) < 2;
            }
            Check(FirstCellCentered(reviewGrid), "review list text is vertically centered in its row");

            var sampleStats = new ReviewStats { Records = [new() { Id = 99, Type = "待审主题", Title = "示例", Author = "测试", FirstSeen = DateTimeOffset.Now }] };
            var today = DateTime.Today;
            for (int day = 1; day <= 9; day++)
            for (int n = 0; n < (day * 3 % 7) + 1; n++)
            {
                var detected = new DateTimeOffset(today.AddDays(-day).AddHours(8 + n));
                var completed = detected.AddHours(Math.Min(day * 20, new[] { 2, 9, 30, 74 }[(day + n) % 4]));
                sampleStats.Records.Add(new ReviewStatsRecord
                {
                    Id = 100 + day * 10 + n, Type = "待审主题", Author = "测试", Title = $"测试主题 {day}-{n}",
                    FirstSeen = detected, PostCreatedAt = detected.AddMinutes(-20), ReviewQueuedAt = detected.AddMinutes(-5),
                    CompletedAt = completed, ServerCompletedAt = completed.AddMinutes(-3)
                });
            }
            statsView.SetStats(sampleStats);
            tabs.SelectedIndex = 1; content.UpdateLayout();
            Check(FirstCellCentered(statsView.StatsGrid), "statistics text is vertically centered in its row");
            tabs.SelectedIndex = 0;
            statsView.StatsFrom.SelectedDate = today;
            Check(statsView.StatsGrid.Items.Count == 1, "date filter restricts dashboard to today");
            var transferSite = new Settings { ForumUrl = "https://transfer.example/a/" };
            using var client = new DiscourseClient();
            var importer = new StatisticsService(client, store.ReviewStats);
            var visible = statsView.StatsGrid.Items.Cast<ReviewStatsRecord>().ToList();
            foreach (bool json in new[] { false, true })
            {
                var path = Path.Combine(tempDir, json ? "export.json" : "export.csv");
                StatisticsTransferController.WriteFile(path, transferSite.BaseUri, visible, json);
                using var reader = new StreamReader(path);
                var file = StatisticsTransfer.Read(reader, json);
                Check(file.Records.Count == 1 && file.Forum == transferSite.BaseUri, $"filtered {(json ? "JSON" : "CSV")} file includes selected site and rows");
            }
            var copy = new StatsBackup("example.db", DateTime.UtcNow, 4096, false);
            var locked = new StatisticsBackupDialog(transferSite.BaseUri, [copy], true);
            locked.Copies.SelectedIndex = 0;
            Check(!locked.RestoreButton.IsEnabled, "statistics restore disabled while monitoring");
            locked.Close();
            var ready = new StatisticsBackupDialog(transferSite.BaseUri, [copy], false);
            Check(!ready.RestoreButton.IsEnabled && ready.SiteName.Text == transferSite.BaseUri.AbsoluteUri, "backup manager identifies target and requires selection");
            ready.Copies.SelectedIndex = 0;
            Check(ready.RestoreButton.IsEnabled, "selected backup can be restored while stopped");
            ready.Close();
            Check(statsView.MaintenanceButton.ContextMenu!.Items.Count == 2, "retry and backups available from dashboard");
            var legacyPlan = importer.PreviewImport(transferSite, new StatisticsFile(null, visible));
            var preview = new StatisticsImportDialog(legacyPlan, "old.csv");
            Check(preview.Target.Text.Contains(transferSite.BaseUri.AbsoluteUri) && preview.Added.Text == "1" &&
                !preview.ConfirmButton.IsEnabled && !preview.AllowLegacy, "legacy preview shows target and blocks unconfirmed import");
            preview.LegacyConfirmed.IsChecked = true;
            Check(preview.AllowLegacy && preview.ConfirmButton.IsEnabled, "legacy acknowledgement enables commit");
            preview.Close();
            Check(!File.Exists(store.Database.GetDatabasePath(transferSite)), "cancelled preview creates no database");
            store.ReviewStats.SaveChanges(transferSite, visible);
            var duplicatePlan = importer.PreviewImport(transferSite, new StatisticsFile(transferSite.BaseUri, visible));
            var duplicateDialog = new StatisticsImportDialog(duplicatePlan, "same.json");
            Check(duplicateDialog.ConfirmButton.Visibility == Visibility.Collapsed && duplicateDialog.Skipped.Text == "1",
                "duplicate preview offers no write");
            duplicateDialog.Close();
            statsView.StatsTo.SelectedDate = today.AddDays(-1);
            Check(!statsView.ExportStatsButton.IsEnabled, "invalid date range disables export");
            statsView.ApplyPeriodDays(0);
            Check(statsView.StatsGrid.Items.Count == sampleStats.Records.Count, "all dates restores full dashboard");

            window.Logger.Write("INFO", "fixture-search info");
            window.Logger.Write("ERROR", "fixture-search error");
            var logBox = logsView.LogTextBox;
            Check(logBox.Text.Contains("fixture-search info") && logBox.Text.Contains("fixture-search error"), "scrollable log retains all levels");
            logsView.AutoScrollLogs.IsChecked = false;
            window.Logger.Write("INFO", "fixture-follow-disabled");
            Check(logBox.Text.Contains("fixture-follow-disabled"), "log continues recording with auto scroll disabled");
            logsView.AutoScrollLogs.IsChecked = true;

            settingsView.AuthBox.SelectedIndex = 1;
            channels.SelectedIndex = 2;
            foreach (int index in new[] { 0, 1, 2, 3 })
            {
                tabs.SelectedIndex = index;
                content.Measure(new Size(1100, 595)); content.Arrange(new Rect(0, 0, 1100, 595)); content.UpdateLayout();
                var bitmap = new RenderTargetBitmap(1100, 595, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(content);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(Path.Combine(output, $"tab-{index}.png"));
                encoder.Save(stream);
            }

            tabs.SelectedIndex = 2;
            Check(tabs.Items.Count == 4, "four main tabs");
            double[]? stablePositions = null;
            double[] Positions() => new[]
            {
                settingsView.TestButton.TranslatePoint(new Point(), content).Y,
                settingsView.PushResultPanel.TranslatePoint(new Point(), content).Y,
                settingsView.ValidateButton.TranslatePoint(new Point(), content).Y,
                settingsView.MonitorSettingsPanel.TranslatePoint(new Point(), content).Y,
                settingsView.SettingsLayout.ActualHeight
            };
            foreach (int authMode in new[] { 0, 1 })
            foreach (int channel in new[] { 0, 1, 2, 3 })
            {
                settingsView.AuthBox.SelectedIndex = authMode;
                channels.SelectedIndex = channel;
                content.Measure(new Size(1040, 620)); content.Arrange(new Rect(0, 0, 1040, 620)); content.UpdateLayout();
                Check(Grid.GetRow(window.ActionBar) == 0, "narrow layout moves actions to separate row");
                var layout = settingsView.SettingsLayout;
                double bottom = layout.TranslatePoint(new Point(0, layout.ActualHeight), content).Y;
                Check(bottom <= window.StatusText.TranslatePoint(new Point(), content).Y - 8, "all settings fit above status bar");
                var rightColumn = settingsView.RightSettingsColumn;
                Check(Math.Abs(rightColumn.ActualHeight - settingsView.LeftSettingsColumn.ActualHeight) < 0.1 && Math.Abs(rightColumn.TranslatePoint(new Point(), layout).Y) < 0.1, "right settings column matches left settings height from the top");
                var pushCardLoop = settingsView.PushChannelCard;
                var resultCard = settingsView.PushResultPanel;
                Check(Math.Abs(pushCardLoop.TranslatePoint(new Point(0, pushCardLoop.ActualHeight), content).Y - 7 - resultCard.TranslatePoint(new Point(0, resultCard.ActualHeight), content).Y) < 1.1,
                    $"test result keeps bottom inset: push={pushCardLoop.TranslatePoint(new Point(0, pushCardLoop.ActualHeight), content).Y}, result={resultCard.TranslatePoint(new Point(0, resultCard.ActualHeight), content).Y}");
                var testButton = settingsView.TestButton;
                var label = new TextBlock { Text = testButton.Content.ToString(), FontFamily = testButton.FontFamily, FontSize = testButton.FontSize };
                label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Check(label.DesiredSize.Width + testButton.Padding.Left + testButton.Padding.Right + 2 <= testButton.ActualWidth, "full test button label fits for every channel");
                var positions = Positions();
                stablePositions ??= positions;
                Check(positions.Zip(stablePositions).All(pair => Math.Abs(pair.First - pair.Second) < 0.1), "channel and authentication switching preserves button and card positions");
                var selectedConfig = new[] { settingsView.WindowsConfig, settingsView.WeComConfig, settingsView.DingConfig, settingsView.FeishuConfig }[channel];
                Check(selectedConfig.DesiredSize.Height <= settingsView.ChannelConfigSlot.ActualHeight, "channel fields fit reserved area");
            }

            settingsView.PushResultText.Text = string.Concat(Enumerable.Repeat("这是一条很长的失败提示，用于检查结果区布局。", 20));
            settingsView.AuthResultText.Text = settingsView.PushResultText.Text;
            content.UpdateLayout();
            Check(Positions().Zip(stablePositions!).All(pair => Math.Abs(pair.First - pair.Second) < 0.1), "long results do not move buttons or card edges");
            var footer = settingsView.CloseBehaviorPanel;
            var transferCard = settingsView.ConfigTransferCard;
            Check(Math.Abs(footer.ActualWidth - settingsView.AboutPanel.ActualWidth) < 0.1 &&
                  Math.Abs(footer.ActualHeight - settingsView.AboutPanel.ActualHeight) < 0.1 &&
                  Math.Abs(footer.TranslatePoint(new Point(), content).Y - settingsView.AboutPanel.TranslatePoint(new Point(), content).Y) < 0.1 &&
                  settingsView.AboutPanel.TranslatePoint(new Point(), content).Y >= transferCard.TranslatePoint(new Point(0, transferCard.ActualHeight), content).Y + 5,
                  "other configuration and about align in bottom row with config transfer above about");
            content.Measure(new Size(1100, 595)); content.Arrange(new Rect(0, 0, 1100, 595)); content.UpdateLayout();
            double closeBottom = settingsView.CloseTrayBox.TranslatePoint(new Point(0, settingsView.CloseTrayBox.ActualHeight), footer).Y;
            double importBottom = settingsView.ImportConfigButton.TranslatePoint(new Point(0, settingsView.ImportConfigButton.ActualHeight), transferCard).Y;
            double testBottom = settingsView.TestButton.TranslatePoint(new Point(0, settingsView.TestButton.ActualHeight), content).Y;
            double resultTop = settingsView.PushResultPanel.TranslatePoint(new Point(), content).Y;
            double settingsUnusedBottom = settingsView.SettingsLayout.ActualHeight - settingsView.RightSettingsColumn.ActualHeight;
            Check(closeBottom <= footer.ActualHeight - 6 && importBottom <= transferCard.ActualHeight - 6 && testBottom <= resultTop - 4,
                $"all settings cards fit without clipping: close={closeBottom:0.0}/{footer.ActualHeight:0.0}, import={importBottom:0.0}/{transferCard.ActualHeight:0.0}, testGap={resultTop - testBottom:0.0}");
            Check(settingsUnusedBottom >= 0 && settingsUnusedBottom <= 16,
                $"default window has no excessive bottom whitespace: unused={settingsUnusedBottom:0.0}");
            double pushHeightNormal = settingsView.PushChannelCard.ActualHeight;
            double monitorHeightNormal = settingsView.MonitorCard.ActualHeight;
            double testYNormal = settingsView.TestButton.TranslatePoint(new Point(), settingsView.PushChannelCard).Y;
            content.Measure(new Size(1920, 1020)); content.Arrange(new Rect(0, 0, 1920, 1020)); content.UpdateLayout();
            Check(Math.Abs(settingsView.PushChannelCard.ActualHeight - pushHeightNormal) < 0.1 &&
                  Math.Abs(settingsView.MonitorCard.ActualHeight - monitorHeightNormal) < 0.1 &&
                  Math.Abs(settingsView.TestButton.TranslatePoint(new Point(), settingsView.PushChannelCard).Y - testYNormal) < 0.1,
                  "maximizing window preserves card heights and internal control spacing");
            content.Measure(new Size(1100, 595)); content.Arrange(new Rect(0, 0, 1100, 595)); content.UpdateLayout();

            var originalSettings = window.CurrentSettings;
            var address = settingsView.ForumBox;
            var cookie = settingsView.CookieBox;
            var hook = settingsView.WeComHook;
            var originalUrl = address.Text;
            cookie.Password = "_t=old";
            address.Text = "https://draft.example/";
            Check(cookie.Password == "", "changing address clears old credentials");
            cookie.Password = "_t=draft";
            channels.SelectedIndex = 1;
            hook.Password = "https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=fake";
            settingsView.TriggerSaveChannel();
            Check(settingsView.PushResultTitle.Text == "保存失败" && originalSettings.WeCom.Webhook != hook.Password, "unsaved address cannot bind webhook to old site");
            address.Text = originalUrl;
            Check(cookie.Password == "" && hook.Password == "", "returning to saved address clears draft secrets");

            settingsView.OverdueBox.Text = "12";
            Check(store.Settings.Load().OverdueHours == 12, "overdue threshold persists");
            settingsView.OverdueBox.Text = "8761";
            Check(store.Settings.Load().OverdueHours == 12, "invalid threshold does not overwrite saved value");
            settingsView.OverdueBox.Text = "0";
            interval.Text = "23"; repeat.Text = "7";
            Check(store.Settings.Load().IntervalMinutes == 23 && store.Settings.Load().RepeatMinutes == 7, "monitor times persist without a save button");
            interval.Text = "0";
            Check(originalSettings.IntervalMinutes == 23 && store.Settings.Load().IntervalMinutes == 23, "invalid interval does not replace active value");

            window.SetTestStatus(isRunning: true, nextTime: DateTimeOffset.UtcNow.AddMinutes(1));
            interval.Text = "24";
            Check((window.NextCheckTime!.Value - DateTimeOffset.UtcNow).TotalMinutes > 23.9, "interval change updates running countdown");
            Check(settingsView.MonitorSettingsPanel.IsEnabled, "monitor times editable while running");
            window.SetTestStatus(isRunning: false);
            interval.Text = "invalid-unsaved-value";

            var closeBox = settingsView.CloseTrayBox;
            foreach (bool enabled in new[] { false, true })
            {
                closeBox.IsChecked = enabled;
                Check(originalSettings.CloseToTray == enabled && store.Settings.Load().CloseToTray == enabled, "close behavior applies and persists immediately");
                Check(store.Settings.Load().IntervalMinutes == originalSettings.IntervalMinutes, "auto save ignores unrelated unsaved inputs");
            }

            var example = new Settings { ForumUrl = "https://second.example/", Cookie = "_t=second", OverdueHours = 24 };
            window.SelectProfile(example, true);
            Check(settingsView.CookieBox.Password == example.Cookie && settingsView.OverdueBox.Text == "24", "switch loads independent profile controls");
            var stored = store.Settings.Load();
            Check(stored.OtherForums.Count > 0 && stored.OtherForums[0].BaseUri == originalSettings.BaseUri, "encrypted profiles round trip");
            window.ProfileBox.SelectedIndex = 1;
            Check(settingsView.ForumBox.Text == originalSettings.ForumUrl, "selector returns to original forum");

            Check(window.ReadForMonitoring().OtherForums.Any(x => x.Cookie == example.Cookie), "blank new site does not block configured sites");
            window.ProfileBox.SelectedIndex = 1;
            settingsView.CookieBox.Clear();
            try
            {
                window.ReadForMonitoring();
                throw new Exception("blank draft accepted");
            }
            catch (InvalidOperationException err) when (err.Message.Contains("清空"))
            {
                Check(store.Settings.Load().Cookie == example.Cookie, "clearing saved credentials requires explicit save");
            }
            settingsView.MonitorSettingsPanel.IsEnabled = false;
            Check(closeBox.IsEnabled && settingsView.ThemeBox.IsEnabled, "close behavior and theme remain editable while monitor settings are disabled");

            settingsView.ThemeBox.SelectedIndex = 2;
            Check(ThemeManager.IsDarkActive && store.Settings.Load().ThemeMode == "Dark", "dark theme applies and persists immediately");
            Check(ThemeManager.GetBrush("WindowBackgroundBrush", "").ToString() == "#FF0F172A", "dark theme updates window background resource");
            settingsView.ThemeBox.SelectedIndex = 1;
            Check(!ThemeManager.IsDarkActive && store.Settings.Load().ThemeMode == "Light", "light theme applies and persists immediately");
            settingsView.ThemeBox.SelectedIndex = 0;
            Check(store.Settings.Load().ThemeMode == "System", "follow system theme persists immediately");

            Check(statsView.ImportStatsButton.IsEnabled && settingsView.ImportConfigButton.IsEnabled && settingsView.ExportConfigButton.IsEnabled, "import and export buttons enabled while idle");
            window.SetTestStatus(isRunning: true);
            Check(!settingsView.ImportConfigButton.IsEnabled && settingsView.ExportConfigButton.IsEnabled, "config import disabled while running while export remains enabled");
            window.SetTestStatus(isRunning: false);

            var importedCfg = new Settings
            {
                ForumUrl = "https://imported.example/",
                Cookie = "_t=imported",
                IntervalMinutes = 18,
                ThemeMode = "Dark",
                OtherForums = [new Settings { ForumUrl = "https://imported-two.example/", Cookie = "_t=two" }]
            };
            window.ImportConfiguration(importedCfg);
            Check(window.ProfileBox.Items.Count == 2 && settingsView.ForumBox.Text == "https://imported.example/" && ThemeManager.IsDarkActive && store.Settings.Load().IntervalMinutes == 18, "config import replaces active profiles, updates theme, and persists encrypted settings");

            Console.WriteLine($"All {passed} desktop assertions passed. Renders: {output}");
        }
        finally
        {
            window.ExitApp();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        passed++;
        Console.WriteLine("PASS: " + name);
    }

    private static T? Find<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) return match;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            if (Find<T>(VisualTreeHelper.GetChild(root, i)) is T child) return child;
        }
        return null;
    }
}

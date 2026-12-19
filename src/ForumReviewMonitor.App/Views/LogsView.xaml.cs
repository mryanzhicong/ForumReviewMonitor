using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace ForumReviewMonitor.App.Views;

public partial class LogsView : UserControl
{
    public string LogsDirectory { get; set; } = "";
    public event Action<string, string>? ReportRequested;

    public LogsView()
    {
        InitializeComponent();
    }

    public void AppendLine(string line, IEnumerable<string> allLines)
    {
        if (LogTextBox.LineCount >= 2000)
            LogTextBox.Text = string.Join(Environment.NewLine, allLines) + Environment.NewLine;
        else
            LogTextBox.AppendText(line + Environment.NewLine);
        ScrollToEndIfAuto();
    }

    public void ScrollToEndIfAuto()
    {
        if (LogTextBox != null && AutoScrollLogs.IsChecked == true)
            LogTextBox.ScrollToEnd();
    }

    private void CopyLogsClick(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(LogTextBox.Text); }
        catch { ReportRequested?.Invoke("ERROR", "剪贴板暂时不可用，请重试。"); }
    }

    private void ExportLogsClick(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        var dialog = new SaveFileDialog { FileName = $"ForumReviewMonitor-logs-{DateTime.Now:yyyyMMdd-HHmmss}.zip", Filter = "日志压缩包|*.zip" };
        if (dialog.ShowDialog(owner) != true) return;
        try
        {
            string temporary = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".zip");
            try
            {
                ZipFile.CreateFromDirectory(LogsDirectory, temporary);
                File.Copy(temporary, dialog.FileName, true);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
            MessageBox.Show(owner, "日志已导出（保留最近 30 天）。");
        }
        catch
        {
            MessageBox.Show(owner, "导出失败，请检查目标目录权限。");
        }
    }

    private void LogFollowChanged(object sender, RoutedEventArgs e) => ScrollToEndIfAuto();
}

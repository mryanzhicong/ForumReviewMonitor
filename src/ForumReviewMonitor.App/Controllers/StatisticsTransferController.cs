using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using ForumReviewMonitor.App.Infrastructure;
using ForumReviewMonitor.App.Views;
using ForumReviewMonitor.Core.Models;
using ForumReviewMonitor.Core.Services;
using ForumReviewMonitor.Core.Storage;
using Microsoft.Win32;

namespace ForumReviewMonitor.App.Controllers;

internal sealed class StatisticsTransferController(
    MonitoringController monitoring, SettingsController settings, MonitorDataStore store,
    Action<string, string> report)
{
    private static bool IsJson(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".json" => true,
        ".csv" => false,
        _ => throw new InvalidOperationException("请选择 .csv 或 .json 统计文件。")
    };

    public async Task ExportAsync(Window owner, IReadOnlyList<ReviewStatsRecord> rows)
    {
        var forum = settings.CurrentSettings.BaseUri;
        var dialog = new SaveFileDialog
        {
            Title = "导出当前筛选的统计记录",
            FileName = $"审核统计-{forum.IdnHost.Replace('.', '-')}-{DateTime.Now:yyyyMMdd-HHmmss}",
            Filter = "JSON 无损统计（推荐跨电脑合并）|*.json|CSV 表格|*.csv",
            AddExtension = true
        };
        if (dialog.ShowDialog(owner) != true) return;
        try
        {
            var path = dialog.FileName;
            bool json = IsJson(path);
            await Task.Run(() => WriteFile(path, forum, rows, json));
            MessageBox.Show(owner, $"已导出 {forum.AbsoluteUri} 的 {rows.Count} 条统计记录。", "导出统计");
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, ErrorFormatter.SafeError(ex), "导出失败");
        }
    }

    internal static void WriteFile(string path, Uri forum, IReadOnlyList<ReviewStatsRecord> rows, bool json)
    {
        string temp = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.tmp");
        try
        {
            using (var writer = new StreamWriter(temp, false, new UTF8Encoding(!json, true)))
                StatisticsTransfer.Write(writer, forum, rows, json);
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public async Task ImportAsync(Window owner)
    {
        var site = new Settings { ForumUrl = settings.CurrentSettings.ForumUrl };
        var service = new StatisticsService(monitoring.ForumClient, store.ReviewStats);
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = $"导入统计到 {site.BaseUri.AbsoluteUri}",
                Filter = "统计文件|*.json;*.csv|JSON 统计|*.json|CSV 表格|*.csv"
            };
            if (dialog.ShowDialog(owner) != true) return;
            string path = dialog.FileName;
            EnsureTarget(site);
            var plan = await monitoring.RunStatsOperationAsync(ct =>
            {
                using var reader = new StreamReader(path, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
                var file = StatisticsTransfer.Read(reader, IsJson(path));
                if (file.Records.Count == 0) throw new InvalidOperationException("文件中没有可导入的统计记录。");
                ct.ThrowIfCancellationRequested();
                return service.PreviewImport(site, file);
            }, committing: false);
            EnsureTarget(site);
            var preview = new StatisticsImportDialog(plan, path) { Owner = owner };
            if (preview.ShowDialog() != true) return;
            EnsureTarget(site);
            bool allowLegacy = preview.AllowLegacy;
            var result = await monitoring.RunStatsOperationAsync(
                _ => service.CommitImport(site, plan, allowLegacy), committing: true);
            if (monitoring.IsExiting) return;
            if (settings.CurrentSettings.BaseUri == site.BaseUri) settings.SetActiveStats(result.Stats);
            var summary = $"新增 {result.Added} 条，更新 {result.Updated} 条，跳过 {result.Skipped} 条。";
            report("INFO", $"[{site.BaseUri}] 已合并统计，{summary}");
            MessageBox.Show(owner, summary + (result.BackupPath == null ? "" : $"\n\n导入前的数据库备份已保存到\n{result.BackupPath}"), "统计合并完成");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (monitoring.IsExiting) return;
            string message = ex switch
            {
                JsonException or DecoderFallbackException or InvalidDataException => "文件格式或编码无效，请使用本程序导出的统计 JSON 或 UTF-8 CSV。",
                Microsoft.Data.Sqlite.SqliteException => "无法读取、备份或更新数据库，请检查磁盘空间、目录权限及数据库占用情况。",
                _ => ErrorFormatter.SafeError(ex)
            };
            MessageBox.Show(owner, message, "导入统计", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void EnsureTarget(Settings site)
    {
        if (monitoring.IsExiting) throw new OperationCanceledException();
        if (settings.CurrentSettings.BaseUri != site.BaseUri)
            throw new InvalidOperationException("当前论坛已切换，请重新选择统计文件。");
    }
}

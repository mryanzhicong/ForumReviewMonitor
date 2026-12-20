using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

    public async Task RetryAsync(Window owner)
    {
        var site = SiteProfileService.CopySite(settings.CurrentSettings);
        try
        {
            site.ValidateAuthentication();
            if (MessageBox.Show(owner, $"重新补查 {site.BaseUri} 的审核完成时间？\n\n本站已暂停或达到次数上限的记录将重新排队。本轮最多查询 5 条，其余随监控继续补查。不会发送通知。",
                "重新补查完成时间", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            EnsureTarget(site);
            var result = await monitoring.RunStatsTaskAsync(async ct =>
            {
                var service = new StatisticsService(monitoring.ForumClient, store.ReviewStats);
                var warnings = new List<string>();
                int reset = await service.RetryMissingAsync(site, warnings, ct);
                return (Stats: store.ReviewStats.LoadAll(site), Reset: reset, Warnings: warnings);
            }, committing: false, activity: "补查完成时间");
            if (monitoring.IsExiting) return;
            settings.SetActiveStats(result.Stats);
            int remaining = result.Stats.Records.Count(r => r.CompletedAt.HasValue && !r.ServerCompletedAt.HasValue);
            var message = $"已重新排队 {result.Reset} 条，本站仍有 {remaining} 条缺少服务端完成时间。";
            report(result.Warnings.Count > 0 ? "WARN" : "INFO", $"[{site.BaseUri}] {message} {string.Join(" ", result.Warnings)}");
            MessageBox.Show(owner, string.Join("\n", result.Warnings.Prepend(message)), "补查结果");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!monitoring.IsExiting) MessageBox.Show(owner, ErrorFormatter.SafeError(ex), "补查失败"); }
    }

    public async Task ManageBackupsAsync(Window owner)
    {
        var site = new Settings { ForumUrl = settings.CurrentSettings.ForumUrl };
        try
        {
            var copies = await monitoring.RunStatsOperationAsync(_ => store.ReviewStats.ListBackups(site), false, "读取备份");
            EnsureTarget(site);
            var dialog = new StatisticsBackupDialog(site.BaseUri, copies, monitoring.IsRunning) { Owner = owner };
            if (dialog.ShowDialog() != true) return;
            EnsureTarget(site);
            var selected = dialog.Selected;
            if (selected != null && monitoring.IsRunning)
                throw new InvalidOperationException("请先停止监控，再恢复本站统计。");
            var result = await monitoring.RunStatsOperationAsync(_ =>
            {
                if (selected == null) return (Path: store.ReviewStats.CreateManualBackup(site), Stats: (ReviewStats?)null);
                string safety = store.ReviewStats.RestoreStats(site, selected, allowLegacy: selected.Legacy);
                return (Path: safety, Stats: store.ReviewStats.LoadAll(site));
            }, committing: true, activity: selected == null ? "创建备份" : "恢复统计");
            if (monitoring.IsExiting) return;
            if (result.Stats != null) settings.SetActiveStats(result.Stats);
            string message = selected == null ? "已创建本站备份。" : "已恢复本站统计，恢复前的备份可用于撤销。";
            report("INFO", $"[{site.BaseUri}] {message} {Path.GetFileName(result.Path)}");
            MessageBox.Show(owner, message + "\n\n" + result.Path, "备份与恢复");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!monitoring.IsExiting) MessageBox.Show(owner, ex is Microsoft.Data.Sqlite.SqliteException
                ? "数据库或备份不可用，请检查文件完整性、磁盘空间和目录权限。" : ErrorFormatter.SafeError(ex), "备份与恢复");
        }
    }

    private void EnsureTarget(Settings site)
    {
        if (monitoring.IsExiting) throw new OperationCanceledException();
        if (settings.CurrentSettings.BaseUri != site.BaseUri)
            throw new InvalidOperationException("当前论坛已切换，请重新选择统计文件。");
    }
}

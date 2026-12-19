using System.IO;
using System.Windows;
using ForumReviewMonitor.Core.Services;

namespace ForumReviewMonitor.App.Views;

internal partial class StatisticsImportDialog : Window
{
    internal bool AllowLegacy => LegacyConfirmed.IsChecked == true;

    internal StatisticsImportDialog(StatsImportPlan plan, string fileName)
    {
        InitializeComponent();
        Target.Text = $"合并到 {plan.Forum.AbsoluteUri}";
        Source.Text = $"{Path.GetFileName(fileName)}  ·  " + (plan.IsLegacy ? "来源待确认" : "论坛地址匹配");
        Added.Text = plan.Added.ToString();
        Updated.Text = plan.Updated.ToString();
        Skipped.Text = plan.Skipped.ToString();
        Conflicts.Text = plan.Conflicts.ToString();
        if (plan.Conflicts == 0) ConflictNote.Visibility = ConflictList.Visibility = Visibility.Collapsed;
        else
        {
            ConflictNote.Text = "以下 ID 存在字段或完成状态差异，已计入上方处理结果。";
            ConflictList.Text = string.Join("、", plan.ConflictIds);
        }
        if (plan.Added + plan.Updated == 0)
        {
            BackupNote.Text = "没有需要写入的记录，关闭后不会创建备份。";
            ConfirmButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            BackupNote.Text = "写入前会将本站全部统计和通知记录以明文备份到 data\\backups。备份失败将取消导入。仅导入来源可信的文件。";
            if (plan.IsLegacy)
            {
                LegacyPanel.Visibility = Visibility.Visible;
                ConfirmButton.IsEnabled = false;
            }
        }
    }

    private void LegacyChanged(object sender, RoutedEventArgs e) => ConfirmButton.IsEnabled = AllowLegacy;
    private void ConfirmClick(object sender, RoutedEventArgs e) => DialogResult = true;
}

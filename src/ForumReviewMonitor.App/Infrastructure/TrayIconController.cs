using System;
using System.Drawing;
using System.Windows;
using ForumReviewMonitor.Core.Services;
using Forms = System.Windows.Forms;

namespace ForumReviewMonitor.App.Infrastructure;

internal sealed class TrayIconController : IDisposable
{
    private readonly Icon icon;
    private readonly Forms.NotifyIcon notifyIcon;

    public Uri? LastBalloonSite { get; private set; }

    public TrayIconController(
        bool visible,
        Action onShowWindow,
        Action onStart,
        Action onStop,
        Action onCheckNow,
        Action onOpenReview,
        Action onShowLogs,
        Action onExit,
        Action<Uri?> onBalloonClicked)
    {
        using (var stream = Application.GetResourceStream(AppMetadata.IconUri).Stream)
        using (var loaded = new Icon(stream))
            icon = (Icon)loaded.Clone();

        notifyIcon = new Forms.NotifyIcon
        {
            Text = "Discourse 论坛审核助手 · 已停止",
            Icon = icon,
            Visible = visible
        };

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("显示窗口", null, (_, _) => onShowWindow());
        menu.Items.Add("启动监控", null, (_, _) => onStart());
        menu.Items.Add("停止监控", null, (_, _) => onStop());
        menu.Items.Add("立即检查", null, (_, _) => onCheckNow());
        menu.Items.Add("打开审核页面", null, (_, _) => onOpenReview());
        menu.Items.Add("查看日志", null, (_, _) => onShowLogs());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => onExit());
        notifyIcon.ContextMenuStrip = menu;

        notifyIcon.DoubleClick += (_, _) => onShowWindow();
        notifyIcon.BalloonTipClicked += (_, _) => onBalloonClicked(LastBalloonSite);
    }

    public void UpdateStatus(bool running)
    {
        notifyIcon.Text = running ? "Discourse 论坛审核助手 · 监控中" : "Discourse 论坛审核助手 · 已停止";
    }

    public void ShowBalloon(string title, string text, Uri source)
    {
        LastBalloonSite = source;
        notifyIcon.ShowBalloonTip(8000, title, NotificationFormatter.Clip(text, 240), Forms.ToolTipIcon.Info);
    }

    public void Dispose()
    {
        notifyIcon.Visible = false;
        notifyIcon.Dispose();
        icon.Dispose();
    }
}

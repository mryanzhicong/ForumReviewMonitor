using System;
using System.Windows;
using ForumReviewMonitor.App.Infrastructure;
using ForumReviewMonitor.App.Views;

namespace ForumReviewMonitor.App;

public partial class App : Application
{
    private SingleInstanceGuard? singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            singleInstance = new SingleInstanceGuard(
                @"Global\ForumReviewMonitor.v1",
                @"Global\ForumReviewMonitor.Activate.v1");
            if (!singleInstance.TryAcquire())
            {
                singleInstance.SignalExistingInstance();
                Shutdown();
                return;
            }
            var window = new MainWindow();
            MainWindow = window;
            singleInstance.StartListening(window.RestoreWindow);
            window.Show();
        }
        catch (Exception)
        {
            MessageBox.Show("无法启动。请确认程序目录可写，且其他 Windows 会话未运行本程序。", "启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        singleInstance?.Dispose();
        base.OnExit(e);
    }
}

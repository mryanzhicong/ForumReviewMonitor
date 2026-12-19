using System;
using System.Windows;
using ForumReviewMonitor.App.Infrastructure;

namespace ForumReviewMonitor.App.Views;

public partial class AddForumDialog : Window
{
    private readonly Action<string> onSubmit;

    public AddForumDialog(Window owner, Action<string> onSubmit)
    {
        InitializeComponent();
        Owner = owner;
        this.onSubmit = onSubmit;
        SourceInitialized += (_, _) => ThemeManager.ApplyWindowTitleBar(this, ThemeManager.IsDarkActive);
        Loaded += (_, _) =>
        {
            UrlBox.Focus();
            UrlBox.CaretIndex = UrlBox.Text.Length;
        };
    }

    private void AddClick(object sender, RoutedEventArgs e)
    {
        try
        {
            onSubmit(UrlBox.Text.Trim());
            DialogResult = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ErrorFormatter.SafeError(ex), "无法新增论坛");
        }
    }
}

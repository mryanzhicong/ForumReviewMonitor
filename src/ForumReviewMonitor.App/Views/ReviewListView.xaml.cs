using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ForumReviewMonitor.Core.Models;

namespace ForumReviewMonitor.App.Views;

public partial class ReviewListView : UserControl
{
    private const int PageSize = 10;
    private List<ReviewItem> items = new();
    private int currentPage;

    public event Action<long>? OpenItemRequested;
    public event Action<string, string>? ReportRequested;

    public ReviewListView()
    {
        InitializeComponent();
        RefreshPage();
    }

    public void SetItems(List<ReviewItem> newItems, bool resetPage = false)
    {
        items = newItems;
        if (resetPage) currentPage = 0;
        RefreshPage();
    }

    public void RefreshPage()
    {
        if (ReviewGrid == null || ReviewPageText == null) return;
        int pages = Math.Max(1, (items.Count + PageSize - 1) / PageSize);
        currentPage = Math.Clamp(currentPage, 0, pages - 1);
        ReviewGrid.ItemsSource = items.Skip(currentPage * PageSize).Take(PageSize).ToList();
        ReviewPageText.Text = $"第 {currentPage + 1} / {pages} 页 · 共 {items.Count} 项 · 每页 {PageSize} 项";
        ReviewFirst.IsEnabled = ReviewPrev.IsEnabled = currentPage > 0;
        ReviewLast.IsEnabled = ReviewNext.IsEnabled = currentPage < pages - 1;
    }

    internal void NavigatePage(string action)
    {
        currentPage = action switch
        {
            "first" => 0,
            "last" => Math.Max(0, (items.Count - 1) / PageSize),
            _ => currentPage + int.Parse(action)
        };
        RefreshPage();
    }

    private void ReviewPageClick(object sender, RoutedEventArgs e)
    {
        NavigatePage((string)((Button)sender).Tag);
    }

    private void ContentSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ReviewGrid != null && ReviewGrid.Columns.Count > 2 && ReviewGrid.ActualWidth > 0)
            ReviewGrid.Columns[2].Width = Math.Max(100, ReviewGrid.ActualWidth - 434);
        if (ReviewGrid != null && ReviewGrid.ActualHeight > 30)
            ReviewGrid.RowHeight = Math.Clamp(Math.Floor((ReviewGrid.ActualHeight - 30) / PageSize), 18, 28);
        RefreshPage();
    }

    private void RowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ReviewGrid.SelectedItem is ReviewItem item)
            OpenItemRequested?.Invoke(item.Id);
    }

    private void ReviewRowLoaded(object sender, DataGridRowEventArgs e)
    {
        var copy = new MenuItem { Header = "复制标题", Tag = e.Row.Item };
        copy.Click += CopyReviewTitleClick;
        e.Row.ContextMenu = new ContextMenu();
        e.Row.ContextMenu.Items.Add(copy);
    }

    private void CopyReviewTitleClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: ReviewItem item })
        {
            try { Clipboard.SetText(item.Title); }
            catch { ReportRequested?.Invoke("ERROR", "剪贴板暂时不可用，请重试。"); }
        }
    }
}

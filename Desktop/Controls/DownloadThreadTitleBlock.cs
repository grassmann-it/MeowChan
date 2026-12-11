using Avalonia;
using System;
using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace MeowChan.Desktop.Controls;

public sealed class DownloadThreadTitleBlock : TextBlock
{
    private readonly ThreadTitleSlot _title;
    private ThreadRow? _row;
    private MainWindow? _window;

    public DownloadThreadTitleBlock() => _title = new(this, Present);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as MainWindow;
        if (_window != null) _window.DownloadTitleRulesChanged += RefreshTitle;
        BindRow();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_window != null) _window.DownloadTitleRulesChanged -= RefreshTitle;
        _window = null;
        BindRow();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        BindRow();
    }

    private void BindRow()
    {
        if (_row != null) _row.PropertyChanged -= OnRowChanged;
        _row = _window == null ? null : DataContext as ThreadRow;
        if (_row != null) _row.PropertyChanged += OnRowChanged;
        RefreshTitle();
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName)) RefreshTitle();
    }

    private void RefreshTitle()
    {
        MainWindow? window = _window;
        ThreadSnapshot? snapshot = _row?.Snapshot;
        _title.Bind(window != null && snapshot != null && window.NeedsDownloadThreadTitle(snapshot)
            ? token => window.ReadDownloadThreadTitleAsync(snapshot.Id, token) : null);
    }

    private void Present(string? loadedTitle)
    {
        Text = DataContext is ThreadRow row ? _window?.DownloadThreadTitle(row.Snapshot, loadedTitle)
            ?? ThreadTitlePresentation.ForDownload(row.Snapshot, null) : null;
        ToolTip.SetTip(this, Text);
        AutomationProperties.SetName(this, Text);
    }
}

using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls.Docking;

internal sealed class DockReplyList : Grid
{
    private readonly TextBlock _heading = new() { FontWeight = FontWeight.SemiBold, Classes = { "workspace-meta", "tnum" } };
    private readonly TextBlock _empty = new()
    {
        Classes = { WorkspaceEmptyState.TextClass },
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap
    };
    private readonly ListBox _list = new()
    {
        Classes = { "inspector-recent-posts" },
        ItemTemplate = new FuncDataTemplate<InspectorReplyRef>((reply, _) => BuildReplyRow(reply))
    };

    private string? _target, _language;
    private InspectorReplyList? _shown;

    internal DockReplyList(string name, Action<string, Control> open)
    {
        Name = name;
        Margin = new Thickness(WorkspaceMetrics.Space12, WorkspaceMetrics.Space8, WorkspaceMetrics.Space8, WorkspaceMetrics.Space8);
        RowDefinitions = new RowDefinitions("Auto,*");
        RowSpacing = WorkspaceMetrics.Space4;
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        SetRow(_list, 1);
        SetRow(_empty, 1);
        Children.Add(_heading);
        Children.Add(_list);
        Children.Add(_empty);
        _list.DoubleTapped += (_, e) =>
        {
            if (_list.SelectedItem is not InspectorReplyRef reply) return;
            e.Handled = true;
            open(reply.Id, _list);
        };
        _list.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || _list.SelectedItem is not InspectorReplyRef reply) return;
            e.Handled = true;
            open(reply.Id, _list);
        };
        Show(null, null);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Texts.Changed -= OnLanguageChanged;
        Texts.Changed += OnLanguageChanged;
        if (_language != Texts.Language) ApplyTexts();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Texts.Changed -= OnLanguageChanged;
        base.OnDetachedFromVisualTree(e);
    }

    internal void Show(string? target, InspectorReplyList? replies)
    {
        if (_target == target && ReferenceEquals(_shown, replies) && _language == Texts.Language) return;
        _target = target;
        _shown = replies;
        _list.ItemsSource = replies?.Shown;
        _list.IsVisible = replies?.Shown.Count > 0;
        _empty.IsVisible = !_list.IsVisible;
        ApplyTexts();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess()) ApplyTexts();
        else Dispatcher.UIThread.Post(() => { if (this.IsAttachedToVisualTree()) ApplyTexts(); });
    }

    private void ApplyTexts()
    {
        _language = Texts.Language;
        _heading.Text = _target == null ? null : Texts.T("reader.postNumber", _target);
        _heading.IsVisible = _target != null;
        AutomationProperties.SetName(_list, Texts.T("bottomDock.tab.replies"));
        _empty.Text = Texts.T(_shown == null && _target != null ? "detail.postsLoading" : "bottomDock.noReplies");
    }

    private static Grid BuildReplyRow(InspectorReplyRef? reply)
    {
        TextBlock label = new()
        {
            Text = reply?.Label,
            Classes = { "tnum" },
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Control chevron = CommandBindings.NamedIcon("chevron-right", 14);
        chevron[!TextElement.ForegroundProperty] = new DynamicResourceExtension("Workspace.Muted");
        chevron.VerticalAlignment = VerticalAlignment.Center;
        chevron.IsHitTestVisible = false;
        AutomationProperties.SetAccessibilityView(chevron, AccessibilityView.Raw);
        SetColumn(chevron, 1);

        Grid row = new()
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = WorkspaceMetrics.Space8,
            Background = Brushes.Transparent,
            Cursor = PointerCursors.Hand,
            Children = { label, chevron }
        };
        ToolTip.SetTip(row, reply?.Label);
        return row;
    }
}

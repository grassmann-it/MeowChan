using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls.Docking;

internal sealed class DockReplyList : Grid
{
    private readonly TextBlock _heading = new TextBlock { FontWeight = FontWeight.SemiBold }.CaptionText();
    private readonly TextBlock _empty = new TextBlock
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap
    }.CaptionText();
    private readonly ListBox _list = new()
    {
        ItemTemplate = new FuncDataTemplate<InspectorReplyRef>((reply, _) =>
        {
            TextBlock label = new() { Text = reply?.Label };
            label.Classes.Add("tnum");
            return label;
        })
    };

    private string? _target, _language;
    private InspectorReplyList? _shown;

    internal DockReplyList(string name, Action<string, Control> open)
    {
        Name = name;
        Margin = new Thickness(WorkspaceMetrics.Space12, WorkspaceMetrics.Space4, WorkspaceMetrics.Space8, WorkspaceMetrics.Space8);
        RowSpacing = WorkspaceMetrics.Space4;
        RowDefinitions = new RowDefinitions("Auto,*");
        SetRow(_list, 1);
        SetRow(_empty, 1);
        _heading.Classes.Add("tnum");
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

    internal void Show(string? target, InspectorReplyList? replies)
    {
        if (_target == target && ReferenceEquals(_shown, replies) && _language == Texts.Language) return;
        _target = target;
        _shown = replies;
        _language = Texts.Language;
        _heading.Text = target == null ? null : Texts.T("reader.postNumber", target);
        AutomationProperties.SetName(_list, Texts.T("bottomDock.tab.replies"));
        _list.ItemsSource = replies?.Shown;
        _list.IsVisible = replies?.Shown.Count > 0;
        _empty.IsVisible = !_list.IsVisible;
        _empty.Text = Texts.T(replies == null && target != null ? "detail.postsLoading" : "bottomDock.noReplies");
    }
}

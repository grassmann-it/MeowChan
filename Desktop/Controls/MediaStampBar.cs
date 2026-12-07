using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Controls;

internal enum MediaStampBarLayout { Row, List }

internal sealed class MediaStampBar : StackPanel
{
    internal const string TagAll = "thread.tag-media";
    internal const string StampAll = "thread.stamp-media";
    // One raster for the list layout: rows are InputHeight high, 4 apart, and icon, label and preview start on the column edge (the field's edge).
    internal const double RowGap = WorkspaceMetrics.Space4;
    internal const double RowHeight = WorkspaceMetrics.InputHeight;

    private readonly Button _tagAll = new();
    private readonly Button _stampAll = new();
    private readonly Button _stampSelection = new();
    private readonly Button _undo = new();
    private readonly TextBlock _status = new() { Classes = { "muted" }, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly Panel _actions;
    private readonly MediaStampBarLayout _layout;
    private readonly TextBlock? _stampPreview;
    private readonly string _keyContext;

    internal MediaStampBar(string name, string keyContext, Action<string, Control> invoke, Action undo,
        MediaStampBarLayout layout = MediaStampBarLayout.Row)
    {
        _keyContext = keyContext;
        _layout = layout;
        _actions = layout == MediaStampBarLayout.List
            ? new StackPanel { Spacing = RowGap }
            : new WrapPanel { ItemSpacing = 8, LineSpacing = 4 };
        Spacing = 4;
        AddAction(_tagAll, "TagAll", TagAll, opensMenu: true);
        AddAction(_stampAll, "StampAll", StampAll);
        AddAction(_stampSelection, "Apply", QuickTagCommands.StampApply);
        Identify(_undo, "Undo");
        Present(_undo, "corner-up-left");
        Identify(_status, "Status");
        _undo.Click += (_, _) => undo();
        _actions.Children.Add(_undo);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        if (layout == MediaStampBarLayout.List)
        {
            _stampPreview = new TrimTipTextBlock
            {
                Classes = { "workspace-meta" }, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1,
                Margin = new Thickness(0)
            };
            Identify(_stampPreview, "Preview");
            Children.Add(_stampPreview);
        }
        Children.Add(_actions);
        Children.Add(_status);
        return;

        void Identify(Control control, string suffix)
        {
            control.Name = name + suffix;
            AutomationProperties.SetAutomationId(control, name + suffix);
        }

        void AddAction(Button button, string suffix, string command, bool opensMenu = false)
        {
            Identify(button, suffix);
            if (layout == MediaStampBarLayout.List) Present(button, CommandCatalog.IconForState(command, null), opensMenu);
            else if (opensMenu) CommandBindings.ShowIconBeforeText(button, CommandCatalog.IconForState(command, null), opensMenu: true);
            button.Click += (_, _) => invoke(command, button);
            _actions.Children.Add(button);
        }
    }

    internal void AddPreparingAction(Button button, string command)
    {
        if (_layout == MediaStampBarLayout.List)
        {
            Present(button, CommandCatalog.IconForState(command, null));
        }
        _actions.Children.Insert(_actions.Children.IndexOf(_stampSelection), button);
    }

    internal void ShowStampPreview(IReadOnlyList<string> tags)
    {
        if (_stampPreview == null) return;
        string preview = string.Join(", ", tags.Take(2));
        if (tags.Count > 2) preview += ", +" + (tags.Count - 2).ToString(Texts.Culture);
        _stampPreview.Text = tags.Count == 0 ? Texts.T("tags.quick.dock.stampEmpty") : Texts.T("tags.quick.dock.stamp", preview);
    }

    private void Present(Button button, string icon, bool opensMenu = false)
    {
        if (_layout != MediaStampBarLayout.List) return;
        button.Classes.Add("bar-flat");
        button.Classes.Add("panel-row");
        button.Padding = new Thickness(0, 4);
        button.MinHeight = RowHeight;
        button.ContentTemplate = new FuncDataTemplate<object>((content, _) =>
        {
            TextBlock label = new()
            {
                Text = content?.ToString(), Classes = { "panel-action-label", "compact-action-label" },
                TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2,
                VerticalAlignment = VerticalAlignment.Center,
                [!TextBlock.LineHeightProperty] = new DynamicResourceExtension(DesignTokenKeys.TypeSmallLineHeight)
            };
            Control mark = CommandBindings.ButtonIcon(icon, 16, label, byKey: true);
            mark.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(label, 1);
            Grid row = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = DisclosureButton.IconGap,
                Children = { mark, label } };
            if (opensMenu)
            {
                IconGlyph chevron = WorkspaceIcons.CreateChevron();
                row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
                Grid.SetColumn(chevron, 2);
                row.Children.Add(chevron);
            }
            return row;
        });
    }

    internal void Show(string? scope, int stampTags, string? allReason, string? selectionReason, MediaStampRun? run, bool busy)
    {
        string? stampReason = stampTags == 0 ? Texts.T("tags.quick.archive.emptyStamp") : null;
        SetAction(_tagAll, TagAll, allReason, scope == null ? null : Texts.T("tags.quick.archive.tagAll", scope));
        SetAction(_stampAll, StampAll, allReason ?? stampReason, null, scope == null ? null
            : Texts.T("tags.quick.archive.stampAll", Texts.Count("tags.quick.archive.stampTags", stampTags), scope));
        SetAction(_stampSelection, QuickTagCommands.StampApply, selectionReason ?? stampReason);
        _undo.Content = Texts.T("tags.quick.undo");
        _undo.IsVisible = run?.HasUndo == true;
        _undo.IsEnabled = !busy && run?.CanUndo == true;
        if (_layout == MediaStampBarLayout.List)
        {
            string tip = _undo.IsEnabled ? Texts.T("tags.quick.undo") : Texts.T("tags.unavailable");
            ToolTip.SetTip(_undo, tip);
            AutomationProperties.SetHelpText(_undo, tip);
        }
        _status.Text = run?.StatusText;
        _status.IsVisible = !string.IsNullOrEmpty(_status.Text);
    }

    private void SetAction(Button button, string command, string? reason, string? label = null, string? description = null)
    {
        button.Content = label ?? CommandCatalog.Label(command);
        button.IsEnabled = reason == null;
        string tip = CommandBindings.Tooltip(command, reason, keyContext: _keyContext);
        if (reason == null && description != null) tip = description + " · " + tip;
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetHelpText(button, tip);
    }
}

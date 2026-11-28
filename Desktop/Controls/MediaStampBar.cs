using System;
using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

internal sealed class MediaStampBar : StackPanel
{
    internal const string TagAll = "thread.tag-media";
    internal const string StampAll = "thread.stamp-media";

    private readonly Button _tagAll = new();
    private readonly Button _stampAll = new();
    private readonly Button _stampSelection = new();
    private readonly Button _undo = new();
    private readonly TextBlock _status = new() { Classes = { "muted" }, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly WrapPanel _actions = new() { ItemSpacing = 8, LineSpacing = 4 };
    private readonly string _keyContext;

    internal MediaStampBar(string name, string keyContext, Action<string, Control> invoke, Action undo)
    {
        _keyContext = keyContext;
        Spacing = 4;
        AddAction(_tagAll, "TagAll", TagAll);
        AddAction(_stampAll, "StampAll", StampAll);
        AddAction(_stampSelection, "Apply", QuickTagCommands.StampApply);
        Identify(_undo, "Undo");
        Identify(_status, "Status");
        _undo.Click += (_, _) => undo();
        _actions.Children.Add(_undo);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        Children.Add(_actions);
        Children.Add(_status);
        return;

        void Identify(Control control, string suffix)
        {
            control.Name = name + suffix;
            AutomationProperties.SetAutomationId(control, name + suffix);
        }

        void AddAction(Button button, string suffix, string command)
        {
            Identify(button, suffix);
            button.Click += (_, _) => invoke(command, button);
            _actions.Children.Add(button);
        }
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

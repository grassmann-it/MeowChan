using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Views.Settings;

/// <summary>
/// TS-40: the studio frame of <see cref="ThemeColorsDialog"/>: the tab strip, the draft and the rollback of the non-colour values. Every dimension
/// owns one tab file (<c>ThemeColorsDialog.Tab*.cs</c>) that adds its page through <see cref="AddStudioTab"/>, builds its controls, refreshes them
/// from the draft and sets its texts; nothing else in this file has to change when a dimension package grows its tab.
/// </summary>
internal sealed partial class ThemeColorsDialog
{
    private sealed record StudioTab(string Id, string HeaderKey, TabItem Item, Action Refresh, Action Texts);

    private readonly Button _fixContrast = new() { Name = "ThemeColorsFixContrast" };
    private readonly List<StudioTab> _studioTabs = new();
    private TabControl? _studioTabControl;
    private ThemeStudioHost? _studio;
    private ThemeStudioDraft? _studioDraft;
    private ThemeStudioTrial? _studioTrial;

    /// <summary>The ids of the tabs in order (tests and smokes).</summary>
    internal static readonly string[] StudioTabIds = ["colors", "shape", "type", "depth", "motion", "assets", "reader"];

    internal ThemeStudioDraft? StudioDraft => _studioDraft;
    internal ThemeStudioTrial? StudioTrial => _studioTrial;
    internal TabControl? StudioTabs => _studioTabControl;
    internal Button FixContrastButton => _fixContrast;
    internal bool StudioDirty => _studioDraft?.IsDirty == true;
    private bool StudioCanReset => _studioDraft != null && _studioDraft.Draft != StudioDefaults(_studioDraft.Draft);

    private ThemeStudioDimensions StudioDefaults(ThemeStudioDimensions draft) => ThemeStudioDimensions.Default with
    {
        ShapePercent = _studio!.Capabilities.Shape ? null : draft.ShapePercent,
        DensityPercent = _studio.Capabilities.DensityFactor ? null : draft.DensityPercent,
        Mascot = _studio.AssetConfig == null ? draft.Mascot : null,
        Icons = _studio.AssetConfig == null ? draft.Icons : null
    };

    private void ResetStudioDimensions() => _studioDraft?.Edit(StudioDefaults, ThemeChangeKind.Structural);

    /// <summary>Tests: the studio page of a tab id.</summary>
    internal Control? StudioPage(string id) => _studioTabs.Find(tab => tab.Id == id)?.Item.Content as Control;

    private void InitializeStudioState(ThemeStudioHost? studio)
    {
        _studio = studio;
        if (studio == null) return;
        _studioDraft = new ThemeStudioDraft(studio.Saved);
        _studioDraft.Changed += OnStudioChanged;
        if (_trial != null)
            _studioTrial = new ThemeStudioTrial(() => _studioDraft.Draft, () => _studioDraft.Saved, studio.ApplyLive,
                () => _model.Block == null, ScheduleStudioApply);
    }

    // One timer per interval of the studio trial (250 ms for structural changes); it runs on the UI thread and the trial cancels it on switch-off and close.
    private static Action ScheduleStudioApply(int milliseconds, Action callback)
    {
        DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); callback(); };
        timer.Start();
        return timer.Stop;
    }

    /// <summary>The content of the left column: the colour page alone without a studio host, else the tab strip with all pages.</summary>
    private Control BuildStudioTabs(Control colorPage)
    {
        if (_studioDraft == null) return colorPage;
        _studioTabControl = new TabControl { Name = "ThemeStudioTabs" };
        AddColorsTab(colorPage);
        AddShapeTab();
        AddTypeTab();
        AddDepthTab();
        AddMotionTab();
        if (_studio?.AssetConfig != null) AddAssetsTab();
        AddReaderTab();
        _preview.ShowDimensions(_studioDraft.Draft);
        return _studioTabControl;
    }

    /// <summary>Adds one tab page; called by the tab files in the order of <see cref="StudioTabIds"/>.</summary>
    private void AddStudioTab(string id, string headerKey, Control content, Action refresh, Action texts)
    {
        TabItem item = new() { Name = "ThemeStudioTab_" + id, Content = content };
        _studioTabControl!.Items.Add(item);
        _studioTabs.Add(new StudioTab(id, headerKey, item, refresh, texts));
    }

    /// <summary>A scrolling page of setting rows, the shape every dimension tab uses.</summary>
    private static Control StudioPageOf(string name, params Control[] rows)
    {
        StackPanel stack = new() { Spacing = WorkspaceMetrics.Space16, Margin = new Thickness(0, WorkspaceMetrics.Space12, WorkspaceMetrics.Space8, 0) };
        foreach (Control row in rows) stack.Children.Add(row);
        return new ScrollViewer
        {
            Name = name, Content = stack, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
        };
    }

    private static TextBlock StudioNote(string name) => new() { Name = name, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };

    /// <summary>One labelled choice row: label, a combo box and a hint.</summary>
    private static StackPanel StudioChoiceRow(TextBlock label, ComboBox box, Control hint)
    {
        label.TextWrapping = TextWrapping.Wrap;
        label.Classes.Add("workspace-field-label");
        box.HorizontalAlignment = HorizontalAlignment.Stretch;
        return new StackPanel { Spacing = WorkspaceMetrics.Space4, Children = { label, box, hint } };
    }

    private void OnStudioChanged(ThemeChangeKind kind)
    {
        if (_studioDraft == null) return;
        _studioTrial?.DraftChanged(kind);
        _preview.ShowDimensions(_studioDraft.Draft);
        if (!_closed) RefreshAll();
    }

    private void ApplyStudioTexts()
    {
        _fixContrast.Content = Texts.T("theme.studio.fixContrast");
        AutomationProperties.SetName(_fixContrast, _fixContrast.Content.ToString());
        ToolTip.SetTip(_fixContrast, Texts.T("theme.studio.fixContrast.hint"));
        AutomationProperties.SetHelpText(_fixContrast, Texts.T("theme.studio.fixContrast.hint"));
        foreach (StudioTab tab in _studioTabs)
        {
            tab.Item.Header = Texts.T(tab.HeaderKey);
            tab.Texts();
        }
    }

    private void RefreshStudio()
    {
        _fixContrast.IsEnabled = _model.Block != null && !_busy;
        foreach (StudioTab tab in _studioTabs)
        {
            tab.Refresh();
            if (tab.Item.Content is Control page) page.IsEnabled = !_busy;
        }
    }

    private void OnFixContrast()
    {
        if (_busy || _model.FixContrast() == 0) return;
        _fixContrast.Focus();
    }

    /// <summary>Closing however (Cancel, Escape, ×, owner): the saved dimensions and reader scheme go back on the window.</summary>
    private void CloseStudio()
    {
        if (_studioDraft != null) _studioDraft.Changed -= OnStudioChanged;
        _studioTrial?.Close();
    }
}

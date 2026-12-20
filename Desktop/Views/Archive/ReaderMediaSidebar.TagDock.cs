using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

internal sealed partial class ReaderMediaSidebar
{
    private MediaTagDock? _tagDock;
    private bool _inlinePlanQueued;
    private bool _tagDockPlanWritable;
    private readonly Grid _horizontalMediaTagHost = new();
    private bool _horizontalMediaTagEdit;
    private Control? _tagDockReturnFocus;
    private static readonly MediaTagDockPreferences DefaultTagDockPreferences = new();
    internal Func<MediaTagDockPreferences>? ReadTagDockPreferences { get; set; }
    private MediaTagDockPreferences TagDockPreferences => ReadTagDockPreferences?.Invoke() ?? DefaultTagDockPreferences;

    internal void EnableSideTagDock()
    {
        _tagDock = new MediaTagDock(headerAboveEditor: _keepInlineEditor)
        {
            Requested = OnTagDockRequested, SeparateAssignments = true,
            ShortcutsHint = () => (_bottomTagSlot.Content as QuickTagSurface)?.MediaDockShortcuts
        };
        _tagDock.Localize();
        ContextMenu reset = new();
        reset.Opening += (_, _) =>
        {
            reset.Items.Clear();
            MenuItem automatic = new() { Header = Texts.T(MediaInfoSections.AutomaticKey) };
            automatic.Click += (_, _) =>
            {
                SaveTagDockChoice(null);
            };
            reset.Items.Add(automatic);
        };
        _tagDock.Header.ContextMenu = reset;
    }

    internal void RefreshTagDockLayout()
    {
        PresentSideTagDock();
        _tagsSection?.InvalidateBodyMeasure();
        _sectionLayout?.ResetTagDockFit();
    }

    private bool SideTagDockActive => _tagDock != null && !_isBottomDock && !UsesCompactStage;
    private bool CompactTagDockActive => SideTagDockActive || _horizontalMediaTagEdit;
    private bool SideTagSourceCurrent => _sectionTagPresentationRevision == _mediumRevision
        && _sectionTagsCurrent?.Invoke() != false;

    private void AttachSideTagDock(MediaStageLayout stage)
    {
        if (_tagDock == null) return;
        stage.AttachTagDock(_tagDock, () => TagDockPreferences, () => _sectionPreferences.TagDockExpanded,
            () => _tagDockPlanWritable && _bottomTagsCurrent?.Invoke() != false && CanExposeStageSections && _cancelTagEditor == null,
            OnTagDockPlan);
        MoveTagDockContents();
    }

    private bool AutoTagDockAvailable() => CanExposeStageSections
        && _bottomTagSubject is { } subject && _bottomTagServices is { } services && _bottomTagsCurrent?.Invoke() != false
        && services.AllowsWrite?.Invoke([subject]) != false && _cancelTagEditor == null;

    private void PresentSideTagDock()
    {
        if (_tagDock == null) return;
        bool exposed = SideTagDockActive && SideTagSourceCurrent && CanExposeStageSections;
        if (!exposed)
        {
            if (_tagDock.IsKeyboardFocusWithin && (IsStageSectionProtected || IsStageSectionCovered)) SettingsButton.Focus();
            _tagDock.Present(null, null, false);
            return;
        }
        _tagDock.Present(_tags, _tagsBlocked, true, TagDockPreferences.ReadOnlyTagRows);
    }

    private void OnTagDockRequested(bool open)
    {
        if (open) OpenActions.Start(() => EditTagsAsync(_tagDock!.Header, focusInline: false), "media.tags.edit");
        else CloseSideTagDock();
    }

    private bool TryOpenSideTagDock(Control? origin, bool focusInline)
    {
        if (!AutoTagDockAvailable()) return false;
        if (_sectionLayout?.CanOpenTagDock != true && !(_tagDock!.Expanded && _bottomTagSlot.IsKeyboardFocusWithin))
        {
            _sectionLayout?.ResetTagDockFit();
            TopLevel.GetTopLevel(this)?.UpdateLayout();
            if (_sectionLayout?.CanOpenTagDock != true && !(_tagDock!.Expanded && _bottomTagSlot.IsKeyboardFocusWithin))
                return false;
        }
        _tagDockReturnFocus = origin ?? TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        SaveTagDockChoice(true);
        if (_sections is { SideInfoVisible: true, SideAutomatic: false }) _sections.SelectSideTags();
        _inlineFocusRequested = focusInline;
        _tagDock!.SetExpanded(true);
        _sectionLayout.InvalidateMeasure();
        UpdateBottomTags();
        FocusSideTagDock();
        return true;
    }

    private Func<Control>? _buildHorizontalMediaTagEditor;

    private bool TryOpenHorizontalMediaTagDock(Control? origin)
    {
        if (_tagDock == null || _keepInlineEditor || !UsesCompactStage && (!_isBottomDock || !HorizontalInfoAvailable)
            || _tagsSection is not { IsEffectivelyVisible: true } section || !AutoTagDockAvailable()) return false;
        MediaTagDockPreferences limits = TagDockPreferences;
        double height = UsesCompactStage && _sections?.Horizontal != true ? (_sectionLayout?.Bounds.Height ?? 0) * 0.45
            : (_sections?.Bounds.Height ?? 0) - section.Header.Bounds.Height;
        if (!_horizontalMediaTagEdit && height < limits.InlineHeight) return false;
        _horizontalMediaTagEdit = true;
        _inlineFocusRequested = true;
        _tagDockReturnFocus = origin ?? TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        if (_tagSectionAction != null) _tagSectionAction.IsVisible = false;
        _buildHorizontalMediaTagEditor ??= () => _horizontalMediaTagHost;
        if (UsesCompactStage) _sections!.Select(section, true);
        MoveTagDockContents();
        section.Present(_buildHorizontalMediaTagEditor, _tags?.Count.ToString("N0", Texts.Culture));
        UpdateBottomTags();
        FocusSideTagDock();
        return true;
    }

    private void CloseHorizontalMediaTagDock()
    {
        if (!_horizontalMediaTagEdit) return;
        _horizontalMediaTagEdit = false;
        _inlineFocusRequested = false;
        Control? focus = _tagDockReturnFocus;
        _tagDockReturnFocus = null;
        MoveTagDockContents();
        RefreshStageSections();
        if (focus?.IsEffectivelyVisible == true && focus.IsEffectivelyEnabled) focus.Focus(WorkspaceFocusInput.Current);
    }

    private void FocusSideTagDock()
    {
        if (!_inlineFocusRequested || !(SideTagDockActive && _tagDock!.Expanded || _horizontalMediaTagEdit)
            || _bottomTagSlot.Content is not QuickTagSurface editor) return;
        _inlineFocusRequested = false;
        int revision = _mediumRevision;
        Dispatcher.UIThread.Post(() =>
        {
            if (revision == _mediumRevision && AutoTagDockAvailable() && (SideTagDockActive && _tagDock!.Expanded || _horizontalMediaTagEdit)
                && ReferenceEquals(editor, _bottomTagSlot.Content))
                editor.FocusField(WorkspaceFocusInput.Current);
        }, DispatcherPriority.Loaded);
    }

    private void CloseSideTagDock(bool remember = true)
    {
        if (_tagDock == null) return;
        if (remember) SaveTagDockChoice(false);
        if (_sections is { SideInfoVisible: true, SideAutomatic: false, OpenSection: MediaInfoSectionKind.Tags })
            _sections.SelectSideTags(open: false);
        _inlineFocusRequested = false;
        Control? focus = _tagDockReturnFocus;
        _tagDockReturnFocus = null;
        bool within = _tagDock.IsKeyboardFocusWithin;
        _tagDock.SetExpanded(false);
        _sectionLayout?.InvalidateMeasure();
        if (within && focus?.IsEffectivelyVisible == true && focus.IsEffectivelyEnabled) focus.Focus(WorkspaceFocusInput.Current);
    }

    private void SaveTagDockChoice(bool? choice)
    {
        _sectionLayout?.ResetTagDockFit();
        if (_sectionPreferences.TagDockExpanded == choice) return;
        _sectionPreferences = _sectionPreferences with { TagDockExpanded = choice };
        _saveSections?.Invoke(_sectionPreferences);
    }

    private void OnTagDockPlan(double _)
    {
        if (_inlinePlanQueued) return;
        _inlinePlanQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _inlinePlanQueued = false;
            if (!SideTagDockActive) return;
            if (_bottomTagSlot.Content is QuickTagSurface editor)
            {
                editor.InlineSuggestionRows = TagDockPreferences.SuggestionRows;
            }
            UpdateBottomTags();
            _buildReadOnlyTags = null;
            RefreshStageSections();
            FocusSideTagDock();
        }, DispatcherPriority.Loaded);
    }

    private void MoveTagDockContents()
    {
        if (_tagDock == null) return;
        Panel? host = _bottomTagSlot.Parent as Panel;
        if (SideTagDockActive) _horizontalMediaTagEdit = false;
        Panel destination = SideTagDockActive ? _tagDock.EditorHost : _horizontalMediaTagEdit ? _horizontalMediaTagHost : _bottomDetails;
        if (host != destination)
        {
            host?.Children.Remove(_bottomTagSlot);
            if (destination == _bottomDetails) destination.Children.Insert(Math.Min(3, destination.Children.Count), _bottomTagSlot);
            else destination.Children.Add(_bottomTagSlot);
        }
        if (_bottomTagSlot.Content is QuickTagSurface editor)
        {
            editor.UseMediaDockCompact(CompactTagDockActive);
            editor.UseSeparateMediaAssignments(SideTagDockActive);
        }
        _configureBottomColorLabel?.Invoke();
        PresentSideTagDock();
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Tags;

namespace MeowChan.Desktop;

internal sealed partial class ReaderMediaSidebar
{
    private MediaStageLayout? _sectionLayout;
    private MediaInfoSections? _sections;
    private MediaInfoSection? _tagsSection, _fileSection, _factsSection;
    private Func<Control>? _buildFactsDrawer;
    private MediaSectionPreferences _sectionPreferences = new();
    private Action<MediaSectionPreferences>? _saveSections;
    private bool _sectionsObscured, _sectionRefreshQueued, _sectionTargetInvalidated, _expandFileSectionWhenReady;
    private int _sectionRefreshRevision = -1, _sectionRefreshToken;
    private MediaStageBar? _sectionBar;
    private string? _sectionColor;
    private Func<bool>? _sectionTagsCurrent;
    private Action<bool>? _sectionExposure;
    private int _sectionTagPresentationRevision = -1;
    private string? _sectionTagAnnouncement;
    private (string Dimensions, long? Bytes, TimeSpan? Duration, long? SourceBytes, string File, string? Path, string? Captured)? _sectionFacts;
    private string? _stageFactsPath, _stageFactsCaptured;

    internal void PresentStageFileLocation(string? path, string? captured)
    {
        if (_stageFactsPath == path && _stageFactsCaptured == captured) return;
        _stageFactsPath = path;
        _stageFactsCaptured = captured;
        RefreshStageSections();
    }
    private bool _sectionWasExposed;
    private LocalPreviewScope? _sectionPrivacy;
    private bool _allowAutomaticSections;
    private Control? _tagSectionAction;

    internal MediaInfoSection CreatePostSection() => new(MediaInfoSectionKind.Post, "media.sections.post");

    private MediaInfoSections CreateStageSections(MediaInfoSection? post, bool fileOnly, bool compactTabs)
    {
        _fileSection = new(MediaInfoSectionKind.File, compactTabs || _tagDock == null ? "media.fact.file" : "media.sections.facts");
        _factsSection = compactTabs ? new(MediaInfoSectionKind.Facts, "media.sections.facts") : null;
        _buildFactsDrawer ??= () =>
        {
            FactsFlyout.Hide();
            FactsFlyout.Body.Content = null;
            return _info;
        };
        _tagsSection = fileOnly ? null : new(MediaInfoSectionKind.Tags, "media.sections.tags");
        _tagSectionAction = null;
        if (_tagsSection != null && _sectionBar?.RateAndTag is { } tagButton)
        {
            _tagSectionAction = CreateSectionTagAction(() =>
            {
                if (CanExposeStageSections && tagButton.IsEffectivelyEnabled) tagButton.RaiseEvent(new(Button.ClickEvent));
            });
            _tagSectionAction.IsVisible = false;
            _tagsSection.AttachHeaderAction(_tagSectionAction, fitBesideTitle: true);
        }
        _sections = new MediaInfoSections(compactTabs,
            new[] { _tagsSection, post, _fileSection, _factsSection }.OfType<MediaInfoSection>().ToArray());
        foreach (MediaInfoSection section in _sections.Sections)
        {
            section.ExpandedChanged = expanded =>
            {
                _sections.Select(section, expanded);
            };
            if (_allowAutomaticSections)
            {
                var menu = new ContextMenu();
                menu.Opening += (_, e) =>
                {
                    if (!CanConfigureAutomaticSections) { e.Cancel = true; return; }
                    menu.Items.Clear();
                    menu.Items.Add(_sections.AutomaticMenuItem(() => CanConfigureAutomaticSections, () => SetAutomaticSections(true)));
                };
                section.Header.ContextMenu = menu;
            }
        }
        _sections.PreferencesChanged = () =>
        {
            if (_allowAutomaticSections && !_sections.UsesHorizontalPreference
                && _sectionPreferences.UsesAutomaticSections != _sections.SideAutomatic)
                ResetSideTagDockChoice();
            _sectionPreferences = _sectionPreferences with
            {
                InfoVisible = _sections.UsesHorizontalPreference ? _sectionPreferences.InfoVisible : _sections.SideInfoVisible,
                HorizontalInfoHidden = _sections.HorizontalInfoHidden,
                OpenSection = _sections.OpenSection,
                SectionOverrides = _sections.OverriddenBodies,
                OpenSectionOverrides = _sections.ForcedOpenBodies,
                AutoExpand = _allowAutomaticSections && !_sections.UsesHorizontalPreference
                    ? _sections.SideAutomatic : _sectionPreferences.AutoExpand
            };
            _sectionLayout?.ReleaseSideGeometry();
            _saveSections?.Invoke(_sectionPreferences);
            InfoVisibilityChanged?.Invoke();
        };
        ApplySectionPreferences();
        return _sections;
    }

    internal MediaStageLayout PlaceStageSections(Control picture, MediaStageBar bar, MediaInfoSection? post = null,
        bool horizontalInfo = false, bool fileOnly = false, bool allowAutomatic = true, bool compactTabs = false,
        bool deferHiddenChrome = false)
    {
        _horizontalStageInfo = horizontalInfo;
        _allowAutomaticSections = allowAutomatic;
        _sectionBar = bar;
        var sections = CreateStageSections(post, fileOnly, compactTabs);
        bar.AttachDetails(sections, ToggleInfoPanel, () => CanConfigureAutomaticSections);
        _sectionLayout = new MediaStageLayout(picture, bar, sections, horizontalInfo, deferHiddenChrome)
        {
            SideOnlySections = fileOnly, ClipToBounds = fileOnly, Horizontal = _isBottomDock, PictureAspect = SideStageAspect,
            TransportVisible = () => _videoRow.IsVisible,
            ReadColumnsFrom = () => _infoPreferences.MediaDockColumnsFrom,
            ReadKeepActionsBelow = () => _infoPreferences.MediaDockKeepActionsBelow,
            ReadMinimumStage = () => TagDockPreferences.MinimumStage,
            ReadMaximumStage = () => TagDockPreferences.MaximumStage,
            TagDockPriority = _keepInlineEditor
        };
        _sectionLayout.PictureWidthChanged = width =>
        {
            _sectionPreferences = _sectionPreferences with { PictureWidth = width };
            _saveSections?.Invoke(_sectionPreferences);
            InfoVisibilityChanged?.Invoke();
        };
        _sectionLayout.PictureWidth = _sectionPreferences.PictureWidth;
        if (compactTabs) UseCompactStageChrome(_sectionLayout, externalStage: ReferenceEquals(picture, this));
        else AttachSideTagDock(_sectionLayout);
        AttachedToVisualTree += (_, _) => WatchSectionPrivacy();
        PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) RefreshStageSections(); };
        EffectiveViewportChanged += (_, _) =>
        {
            if (_sectionWasExposed != CanExposeStageSections) RefreshStageSections();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (_sectionPrivacy != null) _sectionPrivacy.Changed -= RefreshStageSections;
            _sectionPrivacy = null;
            ClearStageSectionContent();
        };
        return _sectionLayout;
    }

    private void WatchSectionPrivacy()
    {
        if (_sections == null || !this.IsAttachedToVisualTree()) return;
        LocalPreviewScope? scope = LocalPreviewPolicy.Get(this)?.Scope;
        if (!ReferenceEquals(scope, _sectionPrivacy))
        {
            if (_sectionPrivacy != null) _sectionPrivacy.Changed -= RefreshStageSections;
            _sectionPrivacy = scope;
            if (scope != null) scope.Changed += RefreshStageSections;
        }
        RefreshStageSections();
    }

    internal void ConfigureStageSections(MediaSectionPreferences? preferences, Action<MediaSectionPreferences>? save = null)
    {
        _sectionPreferences = preferences ?? new();
        if (save != null) _saveSections = save;
        ApplySectionPreferences();
    }

    private void ApplySectionPreferences()
    {
        if (_sectionLayout != null) _sectionLayout.PictureWidth = _sectionPreferences.PictureWidth;
        _sections?.Restore(_allowAutomaticSections || UsesCompactStage ? _sectionPreferences.ShowsInfo(false) : _sectionPreferences.InfoVisible,
            _sectionPreferences.OpenSection, _sectionPreferences.HorizontalInfoHidden,
            automatic: _allowAutomaticSections && _sectionPreferences.UsesAutomaticSections);
        _sections?.RestoreOverrides(_sectionPreferences.SectionOverrides, _sectionPreferences.OpenSectionOverrides);
        _sectionLayout?.ReleaseSideGeometry();
    }

    private bool _horizontalStageInfo;
    internal bool HorizontalInfoAvailable => _sectionLayout?.HorizontalInfoAvailable == true;
    internal bool CanConfigureAutomaticSections => _allowAutomaticSections && !_isBottomDock && !UseCompactStageOverlay;
    internal bool AutomaticSections => _sections?.SideAutomatic ?? _sectionPreferences.UsesAutomaticSections;
    internal bool UsingAutomaticSections => !_isBottomDock && _sections?.UsingAutomatic == true;
    internal bool IsMediaControlsOverlay => UseCompactStageOverlay;
    internal void SetAutomaticSections(bool enabled)
    {
        ResetSideTagDockChoice();
        _sections?.SetAutomatic(enabled);
    }

    private void ResetSideTagDockChoice()
    {
        SaveTagDockChoice(null);
        _horizontalMediaTagEdit = false;
        _tagDockReturnFocus = null;
        _sectionLayout?.ResetTagDockFit();
    }
    internal bool InfoVisible => ReadStageInfoColumnVisible?.Invoke() is { } columnVisible
        ? columnVisible || FactsFlyout.IsOpen
        : _sectionLayout != null
            ? _sectionLayout.InfoChecked || FactsFlyout.IsOpen
            : (_sections?.InfoVisible ?? false) || FactsFlyout.IsOpen;

    internal void ToggleInfoPanel()
    {
        if (_sections == null || _isBottomDock && _horizontalStageInfo && !UsesCompactStage) ToggleDetails();
        else
        {
            if (_tagDock != null && _sections.SideInfoVisible && _tagDock.Expanded) CloseSideTagDock(remember: false);
            _sections.ToggleInfo();
            InfoVisibilityChanged?.Invoke();
        }
    }

    private bool TryToggleSideFileSection(bool wasShown)
    {
        if (_sections == null || _fileSection == null || _isBottomDock && !UsesCompactStage) return false;
        RevealBars();
        FactsFlyout.Hide();
        if (!IsEffectivelyVisible) return true;
        if (!wasShown)
        {
            if (!_sections.SideInfoVisible) _sections.ToggleInfo();
            if (_fileSection.HasContent && !IsStageSectionLoading && !IsStageSectionProtected)
            {
                if (!_fileSection.Expanded) _fileSection.Header.IsChecked = true;
                else _sections.Select(_fileSection, true);
            }
            else
            {
                _expandFileSectionWhenReady = true;
            }
            return true;
        }
        if (IsStageSectionCovered || IsStageSectionProtected) return true;
        if (!_sections.SideInfoVisible)
        {
            _sections.ToggleInfo();
            if (_fileSection.HasContent && !IsStageSectionLoading)
            {
                if (!_fileSection.Expanded) _fileSection.Header.IsChecked = true;
                else _sections.Select(_fileSection, true);
            }
            else
            {
                _expandFileSectionWhenReady = true;
            }
            return true;
        }
        if (_fileSection.HasContent && !IsStageSectionLoading)
        {
            bool expand = !_fileSection.Expanded;
            _fileSection.Header.IsChecked = expand;
            if (_fileSection.Expanded != expand) _sections.Select(_fileSection, expand);
        }
        else
        {
            _expandFileSectionWhenReady = !_expandFileSectionWhenReady;
        }
        return true;
    }

    internal Control? SectionFocusTarget => IsStageSectionCovered || IsStageSectionProtected
        || _sections is not { IsEffectivelyVisible: true } sections ? null
        : sections.Sections.FirstOrDefault(section => section.HasContent && section.Header.IsEffectivelyVisible
            && section.Header.IsEffectivelyEnabled && section.Header.IsAttachedToVisualTree())?.Header;
    internal Control? SectionFocusScope => _sections;

    internal bool IsStageSectionSource(object? source) =>
        _sections is { } sections && source is Visual visual && sections.IsVisualAncestorOf(visual);

    internal bool IsStageSectionCovered => _sections is null || _sectionsObscured
        || !IsEffectivelyVisible || !this.IsAttachedToVisualTree()
        || _postWithoutMedia || _fileName.Length == 0;

    internal bool IsStageSectionProtected => !IsPictureVisiblyExposed
        || (!_keepInlineEditor || _tagDock != null) && (LocalPreviewPolicy.Get(this)?.IsActive == true
            || _booruPicturePresentation?.Treatment is BooruPreviewTreatment.Hide or BooruPreviewTreatment.Blur);

    private bool IsStageSectionLoading => !IsStageSectionCovered && !IsStageSectionProtected
        && (!CanExposeStageSections || _readingMetadata || _sectionTargetInvalidated);

    internal bool CanExposeStageSections => !IsStageSectionCovered && !IsStageSectionProtected && CanUseMediaActions
        && (!PictureIsStale && _bitmap != null
            || _verifiedWithoutPicture
            || _localVideo is { Player: { } playing } video && video.IsPlayerFor(playing, _mediumKey));

    private void SyncStageLayoutState()
    {
        if (_sectionLayout == null) return;
        bool covered = IsStageSectionCovered;
        bool isProtected = !covered && IsStageSectionProtected;
        _sectionLayout.Obscured = covered;
        _sectionLayout.Protected = isProtected;
        _sectionLayout.Loading = !covered && !isProtected && IsStageSectionLoading;
    }

    internal void SetSectionExposureCallback(Action<bool> changed)
    {
        _sectionExposure = changed;
        if (_sectionWasExposed && CanExposeStageSections) changed(true);
    }

    internal void SetSectionsObscured(bool obscured)
    {
        _sectionsObscured = obscured;
        RefreshStageSections();
    }

    internal void SetSectionTagTarget(Func<bool> current, string? color)
    {
        if (_tagsSection == null && _tagDock == null) return;
        _sectionTagsCurrent = current;
        _sectionColor = color;
        _sectionTagPresentationRevision = _mediumRevision;
        RefreshStageSections();
    }

    private void InvalidateSectionTagTarget()
    {
        _sectionLayout?.ResetTagDockFit();
        _sectionColor = null;
        _sectionTagsCurrent = null;
        _sectionTargetInvalidated = true;
        ClearStageSectionContent();
    }

    private Func<Control>? _buildReadOnlyTags;
    private IReadOnlyList<string>? _sectionTagNames;
    private string? _sectionTagsBlocked;

    private void RefreshStageSections()
    {
        SyncStageLayoutState();
        _sectionLayout?.InvalidateMeasure();
        if (_sections == null) return;
        if (_keepInlineEditor || _tagDock != null)
        {
            bool covered = _tagDock != null ? IsStageSectionProtected : !IsPictureVisiblyExposed;
            if (_tagLineProtected != covered)
            {
                PresentTagLine();
                if (covered) InvalidateTagEditor();
            }
            UpdateBottomTags();
        }
        if (!CanExposeStageSections)
        {
            if (_tagDock != null) InvalidateTagEditor();
            ClearStageSectionContent();
            return;
        }
        int revision = _mediumRevision;
        if (_sectionRefreshQueued && _sectionRefreshRevision == revision) return;
        _sectionRefreshQueued = true;
        _sectionRefreshRevision = revision;
        int token = ++_sectionRefreshToken;
        Dispatcher.UIThread.Post(() =>
        {
            if (token != _sectionRefreshToken || revision != _mediumRevision) return;
            _sectionRefreshQueued = false;
            PublishStageSections(revision);
        }, DispatcherPriority.Normal);
    }

    private void PublishStageSections(int revision)
    {
        if (_sections == null || revision != _mediumRevision) return;
        if (!CanExposeStageSections)
        {
            ClearStageSectionContent();
            return;
        }
        bool tagsCurrent = _sectionTagPresentationRevision == _mediumRevision && _sectionTagsCurrent?.Invoke() != false;
        IReadOnlyList<string>? currentNames = tagsCurrent ? _tags : null;
        if (tagsCurrent) _sectionBar?.OnTargetReady();
        _sectionBar?.PresentTags(currentNames?.Count, tagsCurrent ? _sectionColor : null);
        string? currentBlock = tagsCurrent ? _tagsBlocked : null;
        if (revision != _mediumRevision) return;
        if (!ReferenceEquals(currentNames, _sectionTagNames) || currentBlock != _sectionTagsBlocked || _buildReadOnlyTags == null)
        {
            var names = _sectionTagNames = currentNames;
            string? blocked = _sectionTagsBlocked = currentBlock;
            _buildReadOnlyTags = () => ReadOnlySectionTags(names, blocked);
        }
        if (_tagSectionAction != null)
            _tagSectionAction.IsVisible = tagsCurrent && currentBlock == null && !SideTagDockActive && !_horizontalMediaTagEdit
                && _sectionBar?.RateAndTag?.IsEnabled == true;
        if (tagsCurrent)
            _tagsSection?.Present(_horizontalMediaTagEdit ? _buildHorizontalMediaTagEditor! : _buildReadOnlyTags, currentNames?.Count.ToString("N0", Texts.Culture));
        else
            _tagsSection?.Clear();
        TimeSpan? duration = _videoDuration;
        if (duration == null && _bottomVideoEntry is { } video && VideoPosterCache.TryGetInfo(video.Asset, out var cached)
            && cached.DurationMs > 0 && cached.DurationMs <= TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerMillisecond)
            duration = TimeSpan.FromMilliseconds(cached.DurationMs);
        var facts = (Dimensions: CurrentDimensions, Bytes: _savedBytes, Duration: duration, SourceBytes: _sourceBytes,
            File: _fileName, Path: _stageFactsPath, Captured: _stageFactsCaptured);
        _factsSection?.Present(_buildFactsDrawer!, autoReady: false);
        if (_sectionFacts != facts)
        {
            _sectionFacts = facts;
            _fileSection!.Present(() => _tagDock is null
                ? BuildFileFacts(facts.Dimensions, facts.Bytes, facts.Duration, facts.SourceBytes, hash: _hash)
                : BuildDockFileFacts(facts.Dimensions, facts.Bytes, facts.File, facts.Path, facts.Captured));
        }
        if (!_sectionWasExposed)
        {
            _sectionWasExposed = true;
            _sectionExposure?.Invoke(true);
        }
        if (revision != _mediumRevision) return;
        _sectionTargetInvalidated = false;
        PresentSideTagDock();
        SyncStageLayoutState();
        if (_expandFileSectionWhenReady)
        {
            _expandFileSectionWhenReady = false;
            if ((!_isBottomDock || UsesCompactStage) && _fileSection is { HasContent: true } && !IsStageSectionProtected)
            {
                if (!_sections.SideInfoVisible) _sections.ToggleInfo();
                if (!_fileSection.Expanded) _fileSection.Header.IsChecked = true;
                else _sections.Select(_fileSection, true);
            }
        }
        _sectionLayout?.InvalidateMeasure();
    }

    private void ClearStageSectionContent()
    {
        if (_sections == null) return;
        _expandFileSectionWhenReady = false;
        _sectionRefreshToken++;
        _sectionRefreshQueued = false;
        _sectionRefreshRevision = -1;
        SyncStageLayoutState();
        if (IsStageSectionCovered || IsStageSectionProtected) FactsFlyout.Hide();
        if (_tagDock != null)
        {
            _horizontalMediaTagEdit = false;
            MoveTagDockContents();
            _tagDock.Present(null, null, false);
        }
        _sectionBar?.PresentTags(null, null);
        foreach (MediaInfoSection section in _sections.Sections) section.Clear();
        if (_sectionTagAnnouncement != null && _live.Text == _sectionTagAnnouncement) _live.Text = null;
        _sectionTagAnnouncement = null;
        _sectionFacts = null;
        _sectionTagNames = null;
        _sectionTagsBlocked = null;
        _buildReadOnlyTags = null;
        if (_sectionWasExposed)
        {
            _sectionWasExposed = false;
            _sectionExposure?.Invoke(false);
        }
    }

    private Control ReadOnlySectionTags(IReadOnlyList<string>? names, string? blocked)
    {
        int revision = _mediumRevision;
        if (SideTagDockActive && _tagDock is { Expanded: true } && _bottomTagSlot.Content is QuickTagSurface editor)
            return editor.BuildMediaAssignments(() => _mediumRevision == revision && CanExposeStageSections && _tagDock.Expanded);
        if (UsesCompactStage && names is { Count: > 0 })
            return new MediaStageTagPreview(names, () => TagDockPreferences.ReadOnlyTagRows, () =>
            {
                if (revision == _mediumRevision && CanExposeStageSections && SideTagSourceCurrent
                    && ReferenceEquals(names, _tags)) ShowAllTags();
            });
        return BuildReadOnlyStageTags(names, blocked);
    }

    internal static Control CreateSectionTagAction(Action openTags)
    {
        string label = Texts.T("gallery.post.tags.tagMedia");
        Button edit = new()
        {
            Name = "MediaSectionTagEdit", Classes = { "panel-action", "media-info-action" },
            Content = new GalleryToolbarActionContent(CommandBindings.NamedIcon("tag"), label)
        };
        AutomationProperties.SetName(edit, label);
        ToolTip.SetTip(edit, label);
        edit.Click += (_, _) => openTags();
        return new ActionLabelRow
        {
            Margin = new Thickness(0, 0, WorkspaceMetrics.Space12, 0),
            Children = { edit }, TrailingActions = [edit]
        };
    }

    internal static Control BuildReadOnlyStageTags(IReadOnlyList<string>? names, string? blocked = null)
    {
        WrapPanel row = new() { ItemSpacing = WorkspaceMetrics.IconTextGap, LineSpacing = WorkspaceMetrics.IconTextGap };
        if (names is { Count: > 0 })
            foreach (string name in names)
            {
                Border badge = WorkspaceChips.CreateBadge("MediaSectionTagBadge", name, compact: true);
                if (badge.Child is TextBlock label) label.TextWrapping = TextWrapping.Wrap;
                row.Children.Add(badge);
            }
        else
            row.Children.Add(new TextBlock { Text = blocked ?? Texts.T("tags.quick.assigned.empty"),
                Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap });
        return row;
    }

    internal static MediaFactGrid BuildDockFileFacts(string dimensions, long? bytes, string? file, string? path, string? captured)
    {
        var facts = new MediaFactGrid("MediaSectionFileFacts") { DockTable = true, WrapValuesFully = true, StackBelowWidth = 0 };
        string? format = System.IO.Path.GetExtension(file)?.TrimStart('.').ToUpperInvariant();
        facts.Add(Texts.T("media.fact.dimensions"), string.Join(" · ", new[] { dimensions, format }.Where(value => !string.IsNullOrWhiteSpace(value))), shortFact: true);
        facts.Add(Texts.T("archive.size"), bytes is { } length ? SizeText.Format(length) : null, shortFact: true);
        facts.Add(Texts.T("media.fact.captured"), captured, shortFact: true);
        if (!string.IsNullOrWhiteSpace(path))
        {
            string caption = Texts.T("media.fact.path");
            var value = MediaFactGrid.CreateValue(caption, path, wrapFully: true);
            value.TextWrapping = TextWrapping.NoWrap;
            value.TextTrimming = TextTrimming.PathSegmentEllipsis;
            var copy = new Button
            {
                Classes = { "ghost", "icon-square" }, Padding = default,
                Width = WorkspaceMetrics.InlineActionSize, Height = WorkspaceMetrics.InlineActionSize,
                MinWidth = WorkspaceMetrics.InlineActionSize, MinHeight = WorkspaceMetrics.InlineActionSize
            };
            CommandBindings.Apply(copy, "diagnostics.copy", iconOnly: true);
            copy.Click += (_, _) => OpenActions.Start(() => MenuClipboard.CopyAsync(copy, path), "diagnostics.copy");
            var pair = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 4, Children = { value, copy } };
            Grid.SetColumn(copy, 1);
            facts.AddControl(caption, pair);
        }
        return facts;
    }

    internal static MediaFactGrid BuildFileFacts(string dimensions, long? bytes, TimeSpan? duration, long? sourceBytes, bool pairShortFacts = false, string? hash = null)
    {
        MediaFactGrid facts = new("MediaSectionFileFacts") { PairShortFacts = pairShortFacts };
        if ((sourceBytes ?? bytes) is long length) facts.Add(Texts.T("archive.size"), SizeText.Format(length), shortFact: true);
        facts.Add(Texts.T("media.fact.dimensions"), dimensions, shortFact: true);
        if (duration is { } time) facts.Add(Texts.T("media.fact.duration"), GalleryVideoPlayer.FormatVideoTime((long)time.TotalMilliseconds), shortFact: true);
        if (bytes is long saved && sourceBytes.HasValue && sourceBytes != bytes)
            facts.Add(Texts.T("media.fact.saved"), SizeText.Format(saved), shortFact: true);
        if (!string.IsNullOrEmpty(hash)) facts.AddControl(Texts.T("media.fact.sha256"), BuildHashValue(hash));
        return facts;
    }
}

using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruMediaSidebar
{
    private const double SectionColumnMinimum = 280;
    private const double SectionColumnMaximum = 440;
    private const double SectionGap = WorkspaceMetrics.Space16;
    private const double VisibleDetailsHeight = 340;

    private readonly ScrollViewer _contentScroll = DetailsScroll("BooruMediaContentScroll");
    private readonly Grid _body = new() { Name = "BooruMediaBody", ColumnDefinitions = new("Auto,Auto,*") };
    private readonly Grid _actionLine = new() { ColumnDefinitions = new("Auto,*") };
    private readonly Grid _detailsColumn = new() { RowDefinitions = new("Auto,*") };
    private readonly Grid _horizontalSections = new();
    private readonly StackPanel _infoSection = new();
    private readonly StackPanel _tagsSection = new();
    private readonly StackPanel _stackedSections = new();
    private readonly ScrollViewer _infoScroll = DetailsScroll("BooruMediaInfoScroll");
    private readonly ScrollViewer _tagsScroll = DetailsScroll("BooruMediaTagsScroll");
    private readonly StackPanel _archive = new() { IsVisible = false, Margin = new Thickness(Inset, WorkspaceMetrics.Space4, Inset, 0) };
    private readonly TextBlock _archiveCount = new()
    {
        Name = "BooruMediaArchiveCount", Classes = { "workspace-meta", "muted", "tnum" }
    };
    private readonly Image _archiveThumbnail = new()
    {
        Name = "BooruMediaArchiveThumbnail", Width = 40, Height = 40, Stretch = Stretch.UniformToFill
    };
    private IImage? _galleryArchiveThumbnail;
    private readonly IconGlyph _infoChevron = WorkspaceIcons.CreateChevron(compact: true);
    private readonly IconGlyph _tagsChevron = WorkspaceIcons.CreateChevron(compact: true);
    private readonly TextBlock _infoHeading = SectionHeading("BooruMediaInfoHeading");
    private readonly TextBlock _tagsHeading = SectionHeading("BooruMediaTagsCount");
    private readonly PanelResizeGrip _stageGrip = new()
    {
        Name = "BooruMediaStageGrip", Orientation = Orientation.Vertical, Width = WorkspaceMetrics.Space8,
        DrawHandleOnly = true
    };
    private readonly SplitMemory _stageWidth = new(new("booru.stage.width", 0, 0,
        Config.BooruMediaStageWidthMaximum, WorkspaceMetrics.Space8));
    private bool _isBottomDock;
    private bool _splitSections;
    private Func<double?>? _readStageWidth;
    private double? _storedStageWidth;
    private int _infoMaximumShare = Config.MediaSidebarInfoMaximumShareDefault;

    internal MediaStageBar Navigation { get; } = new("BooruMediaStageBar")
    {
        NavigationOnly = true,
        VerticalAlignment = VerticalAlignment.Center
    };

    internal ActionLabelRow Actions { get; } = new()
    {
        Name = "BooruMediaActions", FitLabelsBeforeOverflow = true,
        Margin = new Thickness(Inset, Inset, Inset, Inset),
        [!HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl)
    };

    internal DisclosureButton Info { get; } = SectionButton("BooruMediaInfo");
    internal DisclosureButton TagsHeader { get; } = SectionButton("BooruMediaTagsHeader");
    internal ContentControl Facts { get; } = SectionContent("BooruMediaFacts");
    internal ContentControl Tags { get; } = SectionContent("BooruMediaTags");
    internal ScrollViewer ContentScroll => _contentScroll;
    internal Action? FactsToggled { get; set; }
    internal Action? TagsToggled { get; set; }
    internal Func<string, Control?>? CreateSourceLink { get; set; }
    internal bool SourceTagsAvailable => _row?.Post.Post.Fields.HasFlag(BooruFieldPresence.Tags) == true;
    internal bool TagsOpen => TagsHeader.IsChecked == true;
    internal bool ShowsSourceTagContent => Tags.IsVisible;
    internal Control PreviewFrameForTests => _previewFrame;
    internal Control DetailsColumnForTests => _detailsColumn;
    internal bool IsBottomDock
    {
        get => _isBottomDock;
        set
        {
            if (_isBottomDock == value) return;
            _isBottomDock = value;
            ApplyBodyLayout();
        }
    }

    internal int InfoMaximumShare
    {
        get => _infoMaximumShare;
        set
        {
            if (_infoMaximumShare == value) return;
            _infoMaximumShare = value;
            InvalidateMeasure();
        }
    }

    private static ScrollViewer DetailsScroll(string name) => new()
    {
        Name = name, Focusable = false, IsTabStop = false,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };

    private static TextBlock SectionHeading(string name) => new()
    {
        Name = name, Classes = { "section-title", "tnum" }, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1
    };

    private static DisclosureButton SectionButton(string name) => new()
    {
        Name = name, Classes = { "disclosure" }, IsChecked = true, Focusable = true, IsTabStop = true,
        Height = WorkspaceMetrics.InputHeight, HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(Inset, 0)
    };

    private static ContentControl SectionContent(string name) => new()
    {
        Name = name, Focusable = false, IsTabStop = false, Margin = new Thickness(Inset, 0),
        HorizontalContentAlignment = HorizontalAlignment.Stretch
    };

    private void InitializeDetails()
    {
        Info.Content = DisclosureHeading(_infoChevron, _infoHeading);
        TagsHeader.Content = DisclosureHeading(_tagsChevron, _tagsHeading);
        Info.Click += (_, _) => ToggleFacts();
        TagsHeader.Click += (_, _) =>
        {
            UpdateTagsVisibility();
            DescribeTagsHeader();
            TagsToggled?.Invoke();
        };

        _infoSection.Margin = _tagsSection.Margin = new Thickness(0, 0, 0, Inset);
        _infoSection.Children.AddRange([Info, Facts, _archive]);
        _tagsSection.Children.AddRange([TagsHeader, Tags]);
        _contentScroll.Content = _body;
        _actionLine.Children.Add(Actions);
        SetColumn(Actions, 1);
        _detailsColumn.Children.AddRange([_actionLine, _horizontalSections]);
        SetRow(_horizontalSections, 1);
        _body.Children.AddRange([_previewFrame, _detailsColumn]);
        SetRow(_contentScroll, 1);
        Children.Add(_contentScroll);
        foreach (Control control in new Control[]
            { Info, Facts, TagsHeader, Tags, _tagsHeading, Actions, _contentScroll, _archiveCount, _archiveThumbnail })
            AutomationProperties.SetAutomationId(control, control.Name);
        AutomationProperties.SetAccessibilityView(_archiveThumbnail, AccessibilityView.Raw);
        AutomationProperties.SetAutomationId(_stageGrip, _stageGrip.Name);
        AdaptiveMediaDockGrip.Localize(_stageGrip, "media.panel.resize");
        ApplyBodyLayout();
        ShowFacts(true);
        UpdateTagsVisibility();
    }

    private static Grid DisclosureHeading(IconGlyph chevron, TextBlock heading)
    {
        chevron.VerticalAlignment = VerticalAlignment.Center;
        SetColumn(heading, 1);
        return new Grid
        {
            ColumnDefinitions = new("Auto,*"), ColumnSpacing = WorkspaceMetrics.IconTextGap,
            Children = { chevron, heading }
        };
    }

    private void DescribeSections(BooruPostView post)
    {
        _infoHeading.Text = Texts.T("gallery.toolbar.label.info");
        AdaptiveMediaDockGrip.Localize(_stageGrip, "media.panel.resize");
        AutomationProperties.SetName(Info, _infoHeading.Text);
        ToolTip.SetTip(Info, CommandBindings.Tooltip("media.sidebar.info", visibleLabel: _infoHeading.Text, keyContext: "booru"));
        AutomationProperties.SetHelpText(Info, ToolTip.GetTip(Info) as string);
        _tagsHeading.Text = SourceTagsAvailable
            ? Texts.T("booru.tags.sourceCount", post.Tags.Length) : Texts.T("booru.tags.sourceLabel");
        UpdateTagsVisibility();
        DescribeTagsHeader();
    }

    internal void ToggleFacts()
    {
        if (_target is null) return;
        ShowFacts(!Facts.IsVisible);
        FactsToggled?.Invoke();
    }

    internal void ShowFacts(bool visible)
    {
        bool changed = Facts.IsVisible != visible;
        if (!visible && (Facts.IsKeyboardFocusWithin || _archive.IsKeyboardFocusWithin)) Info.Focus();
        Facts.IsVisible = visible;
        Info.IsChecked = visible;
        _archive.IsVisible = visible && _archive.Children.Count > 0;
        _infoChevron.Role = visible ? WorkspaceIcons.ChevronDown : WorkspaceIcons.ChevronRight;
        if (changed) InvalidateMeasure();
    }

    internal void SetTagsOpen(bool open)
    {
        if (!open && Tags.IsKeyboardFocusWithin) TagsHeader.Focus();
        TagsHeader.IsChecked = open;
        UpdateTagsVisibility();
        DescribeTagsHeader();
    }

    private void UpdateTagsVisibility()
    {
        _tagsSection.IsVisible = _row is not null;
        Tags.IsVisible = TagsOpen && _tagsSection.IsVisible;
    }

    private void DescribeTagsHeader()
    {
        _tagsChevron.Role = TagsOpen ? WorkspaceIcons.ChevronDown : WorkspaceIcons.ChevronRight;
        string label = _tagsHeading.Text ?? Texts.T("booru.tags.sourceLabel");
        AutomationProperties.SetName(TagsHeader, label);
        AutomationProperties.SetHelpText(TagsHeader, Texts.T(TagsOpen ? "booru.toolbar.hideTags" : "booru.toolbar.showTags"));
        ToolTip.SetTip(TagsHeader, label);
    }

    internal void PresentArchiveAction(Button? entry, bool showCount = true)
    {
        if (_archive.Children.Count > 0 && _archive.Children[0] is Button { Content: Panel previous })
            previous.Children.Remove(_archiveThumbnail);
        _archive.Children.Clear();
        if (entry?.Content is Panel content)
            content.Children.Insert(0, _archiveThumbnail);
        if (entry != null) _archive.Children.Add(entry);
        else if (showCount)
        {
            _archiveCount.Text = Texts.T("booru.panel.inArchive", 0);
            _archive.Children.Add(_archiveCount);
        }
        _archive.IsVisible = Facts.IsVisible && _archive.Children.Count > 0;
        RefreshArchiveThumbnail();
    }

    internal void PresentArchiveThumbnail(IImage? galleryThumbnail)
    {
        _galleryArchiveThumbnail = galleryThumbnail;
        RefreshArchiveThumbnail();
    }

    private void RefreshArchiveThumbnail()
    {
        _archiveThumbnail.Source = _archiveThumbnail.Parent is null || _presentation.Treatment != BooruPreviewTreatment.Show
            ? null : _showPreview ? _bitmap as IImage : _galleryArchiveThumbnail;
        _archiveThumbnail.IsVisible = _archiveThumbnail.Source is not null;
    }

    private void ApplyBodyLayout()
    {
        UpdateStageGrip();
        if (_isBottomDock && Navigation.Parent == _header)
        {
            _header.Children.Remove(Navigation);
            SetColumn(Navigation, 0);
            _actionLine.Children.Insert(0, Navigation);
        }
        else if (!_isBottomDock && Navigation.Parent == _actionLine)
        {
            _actionLine.Children.Remove(Navigation);
            SetColumn(Navigation, 2);
            _header.Children.Insert(_header.Children.IndexOf(Close), Navigation);
        }
        Actions.Margin = _isBottomDock ? new Thickness(Inset, WorkspaceMetrics.Space4) : new Thickness(Inset);
        _body.RowDefinitions = new RowDefinitions(_isBottomDock ? "*" : "Auto,Auto");
        SetColumnSpan(_previewFrame, _isBottomDock ? 1 : 3);
        SetColumn(_stageGrip, 1);
        SetColumn(_detailsColumn, _isBottomDock ? 2 : 0);
        SetColumnSpan(_detailsColumn, _isBottomDock ? 1 : 3);
        SetRow(_detailsColumn, _isBottomDock ? 0 : 1);
        _previewFrame.Margin = _isBottomDock ? default : new Thickness(Inset, 0);
        _previewFrame.Height = double.NaN;
        _previewFrame.VerticalAlignment = _isBottomDock ? VerticalAlignment.Stretch : VerticalAlignment.Top;
        _contentScroll.VerticalScrollBarVisibility = _isBottomDock ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        ArrangeSectionColumns(split: false);
        InvalidateMeasure();
    }

    private void UpdateStageGrip()
    {
        if (_isBottomDock && _showPreview)
        {
            if (_stageGrip.Parent is null) _body.Children.Insert(1, _stageGrip);
        }
        else
        {
            _stageWidth.CancelDrag();
            _body.Children.Remove(_stageGrip);
        }
    }

    private void ArrangeSectionColumns(bool split)
    {
        _stackedSections.Children.Clear();
        _infoScroll.Content = _tagsScroll.Content = null;
        _horizontalSections.Children.Clear();
        _horizontalSections.ColumnSpacing = split ? SectionGap : 0;
        _infoScroll.VerticalScrollBarVisibility = _isBottomDock ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        _horizontalSections.ColumnDefinitions = split
            ? new ColumnDefinitions
            {
                new(1, GridUnitType.Star) { MaxWidth = SectionColumnMaximum },
                new(1, GridUnitType.Star) { MaxWidth = SectionColumnMaximum }
            }
            : new ColumnDefinitions { new(1, GridUnitType.Star)
                { MaxWidth = _isBottomDock ? SectionColumnMaximum : double.PositiveInfinity } };
        if (split)
        {
            _infoScroll.Content = _infoSection;
            _tagsScroll.Content = _tagsSection;
            SetColumn(_tagsScroll, 1);
            _horizontalSections.Children.AddRange([_infoScroll, _tagsScroll]);
        }
        else
        {
            _stackedSections.Children.AddRange([_infoSection, _tagsSection]);
            if (_isBottomDock)
            {
                _infoScroll.Content = _stackedSections;
                _horizontalSections.Children.Add(_infoScroll);
            }
            else _horizontalSections.Children.Add(_stackedSections);
        }
        _splitSections = split;
    }

    internal void ConfigureStageWidth(Func<double?> read, Func<double?, Task> save)
    {
        _readStageWidth = read;
        _storedStageWidth = read();
        _stageWidth.Attach(_ => _storedStageWidth, (_, width) => save(width));
        SplitMemory.Bind(_stageGrip, () => _stageWidth, () => _stageGrip.IsEffectivelyVisible && _stageGrip.IsEnabled,
            () => StageMaximumWidth(Bounds.Width), invertDelta: () => false, () => InvalidateMeasure(), () => _previewFrame.Bounds.Width);
        InvalidateMeasure();
    }

    internal void RefreshStageWidth()
    {
        if (_readStageWidth is not { } read) return;
        double? stored = read();
        if (stored == _storedStageWidth) return;
        _storedStageWidth = stored;
        _stageWidth.Reload();
        InvalidateMeasure();
    }

    internal void SetStageLayoutLocked(bool locked)
    {
        if (locked) _stageWidth.CancelDrag();
        _stageGrip.IsEnabled = !locked;
        InvalidateMeasure();
    }

    private static double StageMaximumWidth(double width) => Math.Max(0, width - SectionColumnMinimum - WorkspaceMetrics.Space8);

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : Config.MediaPanelWidthDefault;
        double height = double.IsFinite(availableSize.Height) ? availableSize.Height : width;
        _header.Measure(new Size(width, double.PositiveInfinity));
        double bodyHeight = Math.Max(0, height - _header.DesiredSize.Height);
        bool pairedFacts = false;
        _body.Height = _isBottomDock ? bodyHeight : double.NaN;
        if (_isBottomDock)
        {
            double maximum = StageMaximumWidth(width);
            double desired = _stageWidth.Effective(maximum);
            if (desired == 0 && !_stageWidth.IsDragging) desired = Math.Min(bodyHeight * 4 / 3, width / 2);
            double stageWidth = _showPreview ? Math.Min(maximum, Math.Max(Config.BooruMediaStageWidthMinimum, desired)) : 0;
            GridLength next = new(stageWidth);
            if (_body.ColumnDefinitions[0].Width != next)
                _body.ColumnDefinitions[0].Width = next;
            bool split = width - stageWidth - WorkspaceMetrics.Space8 >= 2 * SectionColumnMinimum + SectionGap;
            if (split != _splitSections) ArrangeSectionColumns(split);
        }
        else
        {
            if (_body.ColumnDefinitions[0].Width != new GridLength(0)) _body.ColumnDefinitions[0].Width = new GridLength(0);
            Actions.Measure(new Size(width, double.PositiveInfinity));
            double pictureWidth = Math.Max(0, width - 2 * Inset);
            double aspect = _row?.Post.Original is { Width: > 0, Height: > 0 } original
                ? (double)original.Width.Value / original.Height.Value : PictureAspect() ?? 4d / 3;
            double afterActions = Math.Max(0, bodyHeight - Actions.DesiredSize.Height);
            double reserved = Math.Min(afterActions * 0.75,
                VisibleDetailsHeight * _infoMaximumShare / Config.MediaSidebarInfoMaximumShareDefault);
            double previewLimit = Math.Max(0, afterActions - Math.Max(reserved, 2 * WorkspaceMetrics.InputHeight));
            if (_showPreview)
                _previewFrame.Height = Math.Min(pictureWidth / aspect, Math.Min(pictureWidth, Math.Min(previewLimit, bodyHeight * 0.58)));
            pairedFacts = pictureWidth >= 480;
        }
        if (Facts.Content is MediaFactGrid facts) facts.PairShortFacts = pairedFacts;
        return base.MeasureOverride(availableSize);
    }
}

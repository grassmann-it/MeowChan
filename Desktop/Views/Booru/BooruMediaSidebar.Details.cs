using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruMediaSidebar
{
    private const int TagFilterThreshold = 60;
    private const double TagColumnMinimum = 260;
    private const double HorizontalDetailsMinimum = 320;
    private const double InfoColumnWidth = 340;
    private const double SectionGap = 24;
    private const double InfoMaximumShare = 1d / 3;
    private const double ActionWidth = WorkspaceMetrics.InputHeight;
    private const double SaveWidth = 104;
    private const double CompactSaveWidth = 88;
    private const double DisclosureIconWidth = 16;
    private const double DisclosureIconGap = WorkspaceMetrics.Space4;

    private readonly ScrollViewer _contentScroll = DetailsScroll("BooruMediaContentScroll");
    private readonly ScrollViewer _bottomDetailsScroll = DetailsScroll("BooruMediaBottomDetailsScroll");
    private readonly Grid _body = new() { Name = "BooruMediaBody", ColumnDefinitions = new("Auto,Auto,*") };
    private readonly Grid _actionLine = new()
    {
        Name = "BooruMediaActionLine", ColumnDefinitions = new("Auto,*"),
        Height = MediaStageBar.Height40, Margin = new Thickness(0, 0, WorkspaceMetrics.Space4, 0)
    };
    private readonly Grid _detailsColumn = new() { RowDefinitions = new("Auto,*") };
    private readonly Grid _sections = new();
    private readonly StackPanel _infoSection = new();
    private readonly ScrollViewer _factsScroll = DetailsScroll("BooruMediaFactsScroll");
    private readonly StackPanel _tagsSection = new();
    private readonly StackPanel _archive = new() { IsVisible = false, Margin = new Thickness(12, 4, 12, 0) };
    private readonly TextBlock _archiveCount = SectionHint("BooruMediaArchiveCount");
    private readonly Image _archiveThumbnail = new()
    {
        Name = "BooruMediaArchiveThumbnail", Width = 56, Height = 40, Stretch = Stretch.UniformToFill
    };
    private IImage? _galleryArchiveThumbnail;
    private readonly IconGlyph _infoChevron = WorkspaceIcons.CreateChevron(compact: true);
    private readonly IconGlyph _tagsChevron = WorkspaceIcons.CreateChevron(compact: true);
    private readonly TextBlock _infoHeading = SectionHeading("BooruMediaInfoHeading");
    private readonly TextBlock _bottomInfoHeading = SectionHeading("BooruMediaBottomInfoHeading");
    private readonly TextBlock _tagsHeading = SectionHeading("BooruMediaTagsCount");
    private readonly PanelResizeGrip _stageGrip = new()
    {
        Name = "BooruMediaStageGrip", Orientation = Orientation.Vertical, Width = WorkspaceMetrics.Space8,
        DrawHandleOnly = true
    };
    private readonly SplitMemory _stageWidth = new(new("booru.stage.width", 0, 0,
        Config.BooruMediaStageWidthMaximum, WorkspaceMetrics.Space8));
    private bool _isBottomDock;
    private int _tagColumnsMinimumWidth = Config.BooruDetailTagColumnsMinimumWidthDefault;
    private bool _splitSections;
    private Func<double?>? _readStageWidth;
    private double? _storedStageWidth;

    internal MediaStageBar Navigation { get; } = new("BooruMediaStageBar")
    {
        NavigationOnly = true,
        VerticalAlignment = VerticalAlignment.Center
    };

    internal Grid Actions { get; } = new()
    {
        Name = "BooruMediaActions", ColumnDefinitions = new("Auto,Auto,Auto,Auto,*,Auto")
    };

    internal DisclosureButton Info { get; } = SectionButton("BooruMediaInfo");
    internal DisclosureButton TagsHeader { get; } = SectionButton("BooruMediaTagsHeader");
    internal ContentControl Facts { get; } = SectionContent("BooruMediaFacts");
    internal SearchBox TagFilter { get; } = new()
    {
        Name = "BooruMediaTagFilter",
        Debounce = TimeSpan.FromMilliseconds(150), Height = WorkspaceMetrics.InputHeight
    };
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
    internal int TagColumnsMinimumWidth
    {
        get => _tagColumnsMinimumWidth;
        set
        {
            _tagColumnsMinimumWidth = value;
            if (Tags.Content is BooruSidebarTagGroups groups) groups.Configure(value, _isBottomDock);
        }
    }
    internal bool IsBottomDock
    {
        get => _isBottomDock;
        set
        {
            if (_isBottomDock == value) return;
            _isBottomDock = value;
            if (Tags.Content is BooruSidebarTagGroups groups) groups.Configure(_tagColumnsMinimumWidth, value);
            ApplyBodyLayout();
            UpdateFactsVisibility();
        }
    }

    internal void PresentActions(Button? copy, Button? open, Button more, Button? enlarge, Button save)
    {
        if (copy != null) AddAction(copy, 0);
        if (open != null) AddAction(open, 1);
        AddAction(more, 2);
        if (enlarge != null) AddAction(enlarge, 3);
        AddAction(save, 5);

        void AddAction(Button action, int column)
        {
            SetColumn(action, column);
            Actions.Children.Add(action);
        }
    }

    private void FitActions(double width)
    {
        bool compact = width < 300;
        Navigation.CompactNavigation = compact;
        Actions.Margin = Navigation.IsVisible && width >= 380 ? new Thickness(8, 0, 0, 0) : default;
        foreach (Control action in Actions.Children)
        {
            int column = GetColumn(action);
            action.IsVisible = column switch { 0 => width >= 360, 1 => width >= 328, _ => true };
            action.Width = column == 5 ? (compact ? CompactSaveWidth : SaveWidth) : (compact ? 22 : ActionWidth);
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
        Name = name, Classes = { "muted", "tnum" }, VerticalAlignment = VerticalAlignment.Center,
        [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("Workspace.Type.Small.Size"),
        [!TextBlock.LineHeightProperty] = new DynamicResourceExtension("Workspace.Type.Small.LineHeight"),
        FontWeight = FontWeight.SemiBold,
        TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1
    };

    private static TextBlock SectionHint(string name) => new()
    {
        Name = name, Classes = { "muted" },
        [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("Workspace.Type.Caption.Size"),
        [!TextBlock.LineHeightProperty] = new DynamicResourceExtension("Workspace.Type.Caption.LineHeight"),
        VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right,
        TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1
    };

    private static DisclosureButton SectionButton(string name) => new()
    {
        Name = name, Classes = { "disclosure" }, IsChecked = true, Focusable = true, IsTabStop = true,
        Height = DockStageMetrics.SectionHeaderHeight, HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 0)
    };

    private static ContentControl SectionContent(string name) => new()
    {
        Name = name, Focusable = false, IsTabStop = false, Margin = new Thickness(12, 0),
        HorizontalContentAlignment = HorizontalAlignment.Stretch
    };

    private void InitializeDetails()
    {
        Info.Content = DisclosureHeading(_infoChevron, _infoHeading, _archiveCount);
        TagsHeader.Content = DisclosureHeading(_tagsChevron, _tagsHeading);
        Info.Click += (_, _) => SaveFactsDisclosure();
        TagsHeader.Click += (_, _) =>
        {
            UpdateTagsVisibility();
            DescribeTagsHeader();
            TagsToggled?.Invoke();
        };

        _bottomInfoHeading.Height = WorkspaceMetrics.InputHeight;
        _bottomInfoHeading.Padding = new Thickness(12, 8, 12, 0);
        _factsScroll.Content = new StackPanel { Children = { Facts, _archive } };
        _infoSection.Children.AddRange([Info, _bottomInfoHeading, _factsScroll]);
        _tagsSection.Children.AddRange([new TagHeadingLayout(TagsHeader, _tagsHeading, TagFilter), Tags]);
        _contentScroll.Content = _tagsSection;
        _sections.Children.AddRange([_contentScroll, _infoSection]);
        _actionLine.Children.AddRange([Navigation, Actions]);
        SetColumn(Actions, 1);
        _body.Children.AddRange([_previewFrame, _detailsColumn]);
        SetRow(_body, 1);
        Children.Add(_body);
        foreach (Control control in new Control[]
            { Info, Facts, TagsHeader, TagFilter, Tags, _tagsHeading, Actions, _actionLine, _contentScroll, _bottomDetailsScroll,
                _archiveCount, _archiveThumbnail, _bottomInfoHeading })
            AutomationProperties.SetAutomationId(control, control.Name);
        AutomationProperties.SetAccessibilityView(_archiveThumbnail, AccessibilityView.Raw);
        AutomationProperties.SetAutomationId(_stageGrip, _stageGrip.Name);
        AdaptiveMediaDockGrip.Localize(_stageGrip, "media.panel.resize");
        ApplyBodyLayout();
        ShowFacts(false);
        UpdateTagsVisibility();
    }

    private static Grid DisclosureHeading(IconGlyph chevron, TextBlock heading, TextBlock? hint = null)
    {
        chevron.Width = chevron.Height = DisclosureIconWidth;
        chevron.VerticalAlignment = VerticalAlignment.Center;
        SetColumn(heading, 1);
        Grid content = new()
        {
            ColumnDefinitions = new(hint is null ? "16,*" : "16,Auto,*"), ColumnSpacing = DisclosureIconGap,
            Children = { chevron, heading }
        };
        if (hint is not null)
        {
            SetColumn(hint, 2);
            content.Children.Add(hint);
        }
        return content;
    }

    private sealed class TagHeadingLayout : Panel
    {
        private static readonly FontFeatureCollection TabularFigures = FontFeatureCollection.Parse("tnum");

        private readonly DisclosureButton _heading;
        private readonly TextBlock _label;
        private readonly SearchBox _filter;
        private double _inlineHeadingWidth;

        internal TagHeadingLayout(DisclosureButton heading, TextBlock label, SearchBox filter)
        {
            _heading = heading;
            _label = label;
            _filter = filter;
            Children.AddRange([heading, filter]);
            _label.PropertyChanged += OnLabelPropertyChanged;
            _label.AttachedToVisualTree += (_, _) => InvalidateHeadingMeasure();
            _filter.PropertyChanged += OnFilterPropertyChanged;
            _heading.PropertyChanged += OnHeadingPropertyChanged;
        }

        private void OnLabelPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == TextBlock.TextProperty
                || e.Property == TextBlock.FontFamilyProperty
                || e.Property == TextBlock.FontSizeProperty
                || e.Property == TextBlock.FontWeightProperty
                || e.Property == TextBlock.FontStyleProperty
                || e.Property == TextBlock.FontStretchProperty
                || e.Property == TextBlock.FontFeaturesProperty
                || e.Property == TextBlock.LetterSpacingProperty
                || e.Property == FlowDirectionProperty)
            {
                InvalidateHeadingMeasure();
            }
        }

        private void OnFilterPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == IsVisibleProperty) InvalidateHeadingMeasure();
        }

        private void OnHeadingPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == TemplatedControl.PaddingProperty || e.Property == TemplatedControl.BorderThicknessProperty)
                InvalidateHeadingMeasure();
        }

        private void InvalidateHeadingMeasure()
        {
            _heading.InvalidateMeasure();
            InvalidateMeasure();
        }

        private double MeasureLabelWidth()
        {
            string text = _label.Text ?? string.Empty;
            if (text.Length == 0) return 0;
            Typeface typeface = new(_label.FontFamily, _label.FontStyle, _label.FontWeight, _label.FontStretch);
            FontFeatureCollection features = _label.FontFeatures is { Count: > 0 } current ? current : TabularFigures;
            using TextLayout layout = new(
                text,
                typeface,
                _label.FontSize,
                foreground: null,
                textAlignment: _label.TextAlignment,
                textWrapping: TextWrapping.NoWrap,
                textTrimming: TextTrimming.None,
                flowDirection: _label.FlowDirection,
                letterSpacing: _label.LetterSpacing,
                fontFeatures: features);
            return Math.Ceiling(layout.WidthIncludingTrailingWhitespace);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            const double inlineMinimumWidth = 320;
            const double inputMinimumWidth = 140;
            _inlineHeadingWidth = 0;
            if (_filter.IsVisible && availableSize.Width >= inlineMinimumWidth)
            {
                _heading.ApplyTemplate();
                double chrome = _heading.Padding.Left + _heading.Padding.Right + _heading.BorderThickness.Left
                    + _heading.BorderThickness.Right + DisclosureIconWidth + DisclosureIconGap;
                double headingWidth = Math.Ceiling(MeasureLabelWidth() + chrome) + WorkspaceMetrics.Space4;
                if (availableSize.Width - headingWidth - WorkspaceMetrics.Space12 >= inputMinimumWidth)
                    _inlineHeadingWidth = headingWidth;
            }
            bool inline = _inlineHeadingWidth > 0;
            _heading.Measure(new Size(inline ? _inlineHeadingWidth : availableSize.Width, availableSize.Height));
            Thickness filterMargin = inline ? new Thickness(0, 0, WorkspaceMetrics.Space12, 0)
                : new Thickness(WorkspaceMetrics.Space12, 0, WorkspaceMetrics.Space12, WorkspaceMetrics.Space8);
            if (_filter.Margin != filterMargin) _filter.Margin = filterMargin;
            _filter.Measure(new Size(Math.Max(0, availableSize.Width - _inlineHeadingWidth), availableSize.Height));
            double filterHeight = _filter.IsVisible ? _filter.DesiredSize.Height : 0;
            double filterWidth = _filter.IsVisible ? _filter.DesiredSize.Width : 0;
            double height = inline ? Math.Max(_heading.DesiredSize.Height, filterHeight)
                : _heading.DesiredSize.Height + filterHeight;
            return new Size(Math.Max(_heading.DesiredSize.Width, _inlineHeadingWidth + filterWidth), height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double height = _heading.DesiredSize.Height;
            bool inline = _inlineHeadingWidth > 0 && _filter.IsVisible;
            double headingWidth = inline ? Math.Min(_inlineHeadingWidth, finalSize.Width) : finalSize.Width;
            _heading.Arrange(new Rect(0, 0, headingWidth, height));
            if (_filter.IsVisible)
            {
                double filterLeft = inline ? headingWidth : 0;
                _filter.Arrange(new Rect(filterLeft, inline ? 0 : height,
                    Math.Max(0, finalSize.Width - filterLeft), _filter.DesiredSize.Height));
            }
            return finalSize;
        }
    }

    private void DescribeSections()
    {
        _infoHeading.Text = _bottomInfoHeading.Text = Texts.T("gallery.toolbar.label.info");
        AdaptiveMediaDockGrip.Localize(_stageGrip, "media.panel.resize");
        AutomationProperties.SetName(Info, _infoHeading.Text);
        ToolTip.SetTip(Info, CommandBindings.Tooltip("media.sidebar.info", visibleLabel: _infoHeading.Text, keyContext: "booru"));
        AutomationProperties.SetHelpText(Info, ToolTip.GetTip(Info) as string);
        TagFilter.PlaceholderText = Texts.T("media.tags.search");
        UpdateTagsVisibility();
        DescribeTagsHeader();
    }

    internal void ToggleFacts()
    {
        if (_target is null) return;
        if (_isBottomDock)
        {
            _bottomInfoHeading.BringIntoView();
            return;
        }
        Info.IsChecked = Info.IsChecked != true;
        SaveFactsDisclosure();
    }

    private void SaveFactsDisclosure()
    {
        UpdateFactsVisibility();
        FactsToggled?.Invoke();
    }

    internal void ShowFacts(bool visible)
    {
        Info.IsChecked = visible;
        UpdateFactsVisibility();
    }

    private void UpdateFactsVisibility()
    {
        bool visible = _isBottomDock || Info.IsChecked == true;
        if (!visible && (Facts.IsKeyboardFocusWithin || _archive.IsKeyboardFocusWithin))
            Info.Focus();
        Info.IsVisible = !_isBottomDock;
        _bottomInfoHeading.IsVisible = _isBottomDock;
        bool showInfo = _presentation.IsPictureExposed;
        Facts.IsVisible = visible && showInfo;
        _archive.IsVisible = visible && showInfo && _archive.Children.Count > 0;
        _archiveCount.IsVisible = !visible && showInfo && _archive.Children.Count > 0;
        _infoChevron.Role = visible ? WorkspaceIcons.ChevronDown : WorkspaceIcons.ChevronRight;
    }

    internal void SetTagsOpen(bool open)
    {
        if (!open && (Tags.IsKeyboardFocusWithin || TagFilter.IsKeyboardFocusWithin)) TagsHeader.Focus();
        TagsHeader.IsChecked = open;
        UpdateTagsVisibility();
        DescribeTagsHeader();
    }

    private void UpdateTagsVisibility()
    {
        bool showSection = _row is not null && _presentation.Treatment != BooruPreviewTreatment.Hide;
        bool showTags = TagsOpen && showSection && _presentation.IsPictureExposed;
        if (!showTags && (Tags.IsKeyboardFocusWithin || TagFilter.IsKeyboardFocusWithin))
        {
            if (showSection) TagsHeader.Focus();
            else Close.Focus();
        }
        _tagsSection.IsVisible = showSection;
        Tags.IsVisible = showTags;
        if (!_presentation.IsPictureExposed) Tags.Content = null;
        TagFilter.IsVisible = Tags.IsVisible && _row?.Post.Tags.Length >= TagFilterThreshold;
        if (!TagFilter.IsVisible && (TagFilter.HasText || TagFilter.IsQueryPending)) TagFilter.SetTextSilently(null);
    }

    private void DescribeTagsHeader()
    {
        _tagsChevron.Role = TagsOpen ? WorkspaceIcons.ChevronDown : WorkspaceIcons.ChevronRight;
        string label = _tagsHeading.Text = _presentation.IsPictureExposed && SourceTagsAvailable && _row is { } row
            ? Texts.T("booru.tags.sourceCount", row.Post.Tags.Length) : Texts.T("booru.tags.sourceLabel");
        AutomationProperties.SetName(TagsHeader, label);
        string gestures = Texts.T("booru.panel.tagGestures");
        string toggle = Texts.T(TagsOpen ? "booru.toolbar.hideTags" : "booru.toolbar.showTags");
        AutomationProperties.SetHelpText(TagsHeader, toggle + Environment.NewLine + gestures);
        ToolTip.SetTip(TagsHeader, label + Environment.NewLine + gestures);
    }

    internal void PresentArchiveAction(Button? entry)
    {
        if (_archive.Children.Count > 0 && _archive.Children[0] is Button { Content: Panel previous })
            previous.Children.Remove(_archiveThumbnail);
        _archive.Children.Clear();
        if (entry?.Content is Panel content)
        {
            content.Children.Insert(0, _archiveThumbnail);
            _archive.Children.Add(entry);
            _archiveCount.Text = Texts.T("booru.panel.archiveFile");
        }
        UpdateFactsVisibility();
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
        _detailsColumn.Children.Clear();
        _header.Children.Remove(_actionLine);
        Children.Remove(_header);
        _bottomDetailsScroll.Content = null;
        _header.ColumnDefinitions[2].Width = _isBottomDock ? GridLength.Auto : new GridLength(0);
        if (_isBottomDock)
        {
            SetColumn(_actionLine, 2);
            _header.Children.Insert(_header.Children.IndexOf(Close), _actionLine);
            _detailsColumn.Children.Add(_header);
            _bottomDetailsScroll.Content = _sections;
            SetRow(_bottomDetailsScroll, 1);
            _detailsColumn.Children.Add(_bottomDetailsScroll);
        }
        else
        {
            SetColumn(_actionLine, 0);
            Children.Insert(0, _header);
            _detailsColumn.Children.Add(_actionLine);
            SetRow(_sections, 1);
            _detailsColumn.Children.Add(_sections);
        }
        _body.RowDefinitions = new RowDefinitions(_isBottomDock ? "*" : "Auto,*");
        SetColumnSpan(_previewFrame, _isBottomDock ? 1 : 3);
        SetColumn(_stageGrip, 1);
        SetColumn(_detailsColumn, _isBottomDock ? 2 : 0);
        SetColumnSpan(_detailsColumn, _isBottomDock ? 1 : 3);
        SetRow(_detailsColumn, _isBottomDock ? 0 : 1);
        _previewFrame.Width = _previewFrame.Height = double.NaN;
        _previewFrame.HorizontalAlignment = _isBottomDock ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        _previewFrame.VerticalAlignment = _isBottomDock ? VerticalAlignment.Stretch : VerticalAlignment.Top;
        _factsScroll.VerticalScrollBarVisibility = _isBottomDock ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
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
        _sections.ColumnSpacing = split ? SectionGap : 0;
        _sections.ColumnDefinitions = new ColumnDefinitions("*");
        if (split) _sections.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(InfoColumnWidth)));
        _sections.RowDefinitions = new RowDefinitions(split ? "Auto" : "Auto,Auto");
        SetColumn(_infoSection, split ? 1 : 0);
        SetRow(_infoSection, split ? 0 : 1);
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

    private static double StageMaximumWidth(double width) => Math.Max(0, width - HorizontalDetailsMinimum - WorkspaceMetrics.Space8);

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : Config.MediaPanelWidthDefault;
        double height = double.IsFinite(availableSize.Height) ? availableSize.Height : width;
        if (Facts.Content is MediaFactGrid facts) facts.PairShortFacts = !_isBottomDock && width >= 480;
        _body.Height = _isBottomDock ? height : double.NaN;
        if (_isBottomDock)
        {
            _contentScroll.MaxHeight = _factsScroll.MaxHeight = double.PositiveInfinity;
            double maximum = StageMaximumWidth(width);
            double desired = _stageWidth.Effective(maximum);
            if (desired == 0 && !_stageWidth.IsDragging)
            {
                desired = Math.Min(DockStageMetrics.HorizontalPictureWidth(height), width * 0.4);
            }
            double stageWidth = _showPreview ? Math.Min(maximum, Math.Max(Config.BooruMediaStageWidthMinimum, desired)) : 0;
            GridLength next = new(stageWidth);
            if (_body.ColumnDefinitions[0].Width != next)
                _body.ColumnDefinitions[0].Width = next;
            double detailsWidth = width - stageWidth - (_showPreview ? WorkspaceMetrics.Space8 : 0);
            bool split = detailsWidth >= TagColumnMinimum + InfoColumnWidth + SectionGap;
            if (split != _splitSections) ArrangeSectionColumns(split);
            // Reserve room in the shared header for the checkbox, title and close button.
            FitActions(detailsWidth - 180);
        }
        else
        {
            if (_body.ColumnDefinitions[0].Width != new GridLength(0)) _body.ColumnDefinitions[0].Width = new GridLength(0);
            FitActions(width);
            double remaining = Math.Max(0, height - DockStageMetrics.HeaderHeight - MediaStageBar.Height40);
            double stage = 0;
            if (_showPreview)
            {
                double minimumDetailsHeight = (DockStageMetrics.SectionHeaderHeight + WorkspaceMetrics.Space16) / InfoMaximumShare;
                double stageLimit = Math.Min(DockStageMetrics.InfoSlotHeight(remaining),
                    Math.Max(0, remaining - minimumDetailsHeight));
                Size picture = StageAspect() is { } aspect
                    ? DockStageMetrics.Fit(new Size(width, stageLimit), aspect).Size
                    : new Size(width, Math.Min(stageLimit, DockStageMetrics.StageSlotMinimum));
                _previewFrame.Width = picture.Width;
                stage = picture.Height;
                _previewFrame.Height = stage;
            }

            double details = remaining - stage;
            _factsScroll.MaxHeight = Math.Max(0, Math.Floor(details * InfoMaximumShare) - DockStageMetrics.SectionHeaderHeight);
            // Short tag lists end where the Info section begins. Long lists scroll within the remaining height.
            _infoSection.Measure(new Size(width, double.PositiveInfinity));
            _contentScroll.MaxHeight = Math.Max(0, details - _infoSection.DesiredSize.Height);
        }
        return base.MeasureOverride(availableSize);
    }
}

using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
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
    private const double SectionGap = 24;
    private const double ActionWidth = WorkspaceMetrics.InputHeight;
    private const double SaveWidth = 104;
    private const double CompactSaveWidth = 88;
    private const double DisclosureIconWidth = 16;
    private const double DisclosureIconGap = WorkspaceMetrics.Space4;

    private readonly ScrollViewer _contentScroll = DetailsScroll("BooruMediaContentScroll");
    private readonly Grid _body = new() { Name = "BooruMediaBody", ColumnDefinitions = new("Auto,Auto,*") };
    private readonly Grid _actionLine = new()
    {
        Name = "BooruMediaActionLine", ColumnDefinitions = new("Auto,*"),
        Height = MediaStageBar.Height40, Margin = new Thickness(0, 0, WorkspaceMetrics.Space4, 0)
    };
    private readonly Grid _detailsColumn = new() { RowDefinitions = new("Auto,*,Auto") };
    private readonly Grid _sections = new() { VerticalAlignment = VerticalAlignment.Top };
    internal double GalleryContentHeight { get; private set; } = DockStageMetrics.HeaderHeight + MediaStageBar.Height40;
    private readonly Panel _scrollingTags = new();
    private readonly StackPanel _collapsedSections = new() { Name = "BooruMediaCollapsedSections" };
    private readonly StackPanel _infoSection = new() { Margin = new Thickness(0, WorkspaceMetrics.Space8, 0, 0) };
    private readonly StackPanel _infoBody = new();
    private readonly Popup _infoPopup = new() { IsLightDismissEnabled = true, Placement = PlacementMode.TopEdgeAlignedLeft };
    private readonly Border _infoPopupSurface = new()
    {
        Padding = new Thickness(0, WorkspaceMetrics.Space8), IsVisible = false,
        [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Panel")
    };
    private readonly StackPanel _tagsSection = new() { Spacing = WorkspaceMetrics.Space8 };
    private readonly StackPanel _archive = new() { IsVisible = false, Margin = new Thickness(12, 4, 12, 0) };
    private readonly TextBlock _archiveCount = SectionHint("BooruMediaArchiveCount");
    private readonly Image _archiveThumbnail = new()
    {
        Name = "BooruMediaArchiveThumbnail", Width = 56, Height = 40, Stretch = Stretch.UniformToFill
    };
    private IImage? _galleryArchiveThumbnail;
    private readonly IconGlyph _infoChevron = WorkspaceIcons.CreateChevron(compact: true);
    private readonly IconGlyph _tagsChevron = WorkspaceIcons.CreateChevron(compact: true);
    private readonly TextBlock _infoHeading = SectionHeading("BooruMediaInfoHeading", wrap: true);
    private readonly TextBlock _bottomInfoHeading = SectionHeading("BooruMediaBottomInfoHeading");
    private readonly TextBlock _tagsHeading = SectionHeading("BooruMediaTagsCount", wrap: true);
    private readonly PanelResizeGrip _stageGrip = new()
    {
        Name = "BooruMediaStageGrip", Orientation = Orientation.Vertical, Width = WorkspaceMetrics.Space8,
        DrawHandleOnly = true
    };
    private readonly SplitMemory _stageWidth = new(new("booru.stage.width", 0, 0,
        Config.BooruMediaStageWidthMaximum, WorkspaceMetrics.Space8));
    private bool _isBottomDock;
    private TagHeadingLayout _tagHeadingLayout = null!;
    private int? _tagMatchCount;
    private bool _stackedHorizontalActions;
    private bool _compactInfo;
    private bool _splitSections;
    private BooruDetailSectionChoices? _sectionChoices;
    private double _minimumStage = MediaTagDockPreferences.MinimumStageDefault;
    private double _maximumStage = MediaTagDockPreferences.MaximumStageDefault;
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
    internal DisclosureButton TagsHeader { get; } = SectionButton("BooruMediaTagsHeader", autoHeight: true);
    internal ContentControl Facts { get; } = SectionContent("BooruMediaFacts");
    internal SearchBox TagFilter { get; } = new()
    {
        Name = "BooruMediaTagFilter",
        Debounce = TimeSpan.FromMilliseconds(Config.BooruDetailFilterDelayMsDefault), Height = 28, MinHeight = 28
    };
    internal ContentControl Tags { get; } = SectionContent("BooruMediaTags");
    internal ScrollViewer ContentScroll => _contentScroll;
    internal Action? FactsToggled { get; set; }
    internal Action? TagsToggled { get; set; }
    internal Func<string, Control?>? CreateSourceLink { get; set; }
    internal bool SourceTagsAvailable => _row?.Post.Post.Fields.HasFlag(BooruFieldPresence.Tags) == true;
    internal bool TagsOpen => TagsHeader.IsChecked == true;
    internal bool ShowsSourceTagContent => Tags.IsVisible;
    internal bool NeedsSourceTagContent => CanShowBooruDetails && (TagsOpen || _sectionChoices is { Tags: null });

    internal void ConfigureSectionChoices(BooruDetailSectionChoices choices, int minimumStage,
        int maximumStage = MediaTagDockPreferences.MaximumStageDefault)
    {
        if (_sectionChoices == choices && _minimumStage == minimumStage && _maximumStage == maximumStage) return;
        _sectionChoices = choices;
        _minimumStage = minimumStage;
        _maximumStage = maximumStage;
        if (choices.Info is bool info) ShowFacts(info);
        if (choices.Tags is bool tags) SetTagsOpen(tags);
        InvalidateMeasure();
    }
    internal Control PreviewFrameForTests => _previewFrame;
    internal Control DetailsColumnForTests => _detailsColumn;
    internal Config.BooruDetailOptions DetailOptions { get; private set; } = Config.GetBooruDetailOptions(new());

    internal void ConfigureDetails(Config.BooruDetailOptions options)
    {
        if (DetailOptions == options) return;
        DetailOptions = options;
        TagFilter.Debounce = TimeSpan.FromMilliseconds(options.FilterDelayMs);
        _tagHeadingLayout.Configure(options.FilterInlineWidth, options.FilterMinimumWidth);
        _factsKey = null;
        PresentFacts();
        UpdateTagsVisibility();
        InvalidateMeasure();
    }

    internal string AppliedTagFilter { get; private set; } = string.Empty;

    internal void ApplyTagFilter() => AppliedTagFilter = TagFilter.Text?.Trim() ?? string.Empty;

    internal void SetTagMatchCount(int? count)
    {
        _tagMatchCount = count;
        DescribeTagsHeader();
    }

    internal bool IsBottomDock
    {
        get => _isBottomDock;
        set
        {
            if (_isBottomDock == value) return;
            _isBottomDock = value;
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
        Navigation.Measure(Size.Infinity);
        double room = width - _actionLine.Margin.Left - _actionLine.Margin.Right
            - Navigation.DesiredSize.Width - Actions.Margin.Left - Actions.Margin.Right;
        double iconWidth = compact ? 22 : ActionWidth;
        Control? primary = null;
        foreach (Control action in Actions.Children)
        {
            int column = GetColumn(action);
            action.IsVisible = column switch { 0 => width >= 360, 1 => width >= 328, _ => true };
            if (column == 5)
            {
                primary = action;
                continue;
            }
            action.Width = iconWidth;
            if (action.IsVisible) room -= iconWidth;
        }
        if (primary != null)
            primary.Width = Math.Min(compact ? CompactSaveWidth : SaveWidth, Math.Max(0, room));
    }

    private static ScrollViewer DetailsScroll(string name) => new()
    {
        Name = name, Focusable = false, IsTabStop = false,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };

    private static TextBlock SectionHeading(string name, bool wrap = false) => new()
    {
        Name = name, Classes = { "muted", "tnum" }, VerticalAlignment = VerticalAlignment.Center,
        [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("Workspace.Type.Small.Size"),
        [!TextBlock.LineHeightProperty] = new DynamicResourceExtension("Workspace.Type.Small.LineHeight"),
        FontWeight = FontWeight.SemiBold,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis, MaxLines = wrap ? 0 : 1
    };

    private static TextBlock SectionHint(string name) => new()
    {
        Name = name, Classes = { "muted" },
        [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("Workspace.Type.Caption.Size"),
        [!TextBlock.LineHeightProperty] = new DynamicResourceExtension("Workspace.Type.Caption.LineHeight"),
        VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right,
        TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1
    };

    private static DisclosureButton SectionButton(string name, bool autoHeight = false) => new()
    {
        Name = name, Classes = { "disclosure" }, IsChecked = true, Focusable = true, IsTabStop = true,
        Height = autoHeight ? double.NaN : DockStageMetrics.SectionHeaderHeight,
        MinHeight = DockStageMetrics.SectionHeaderHeight, HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12, autoHeight ? WorkspaceMetrics.Space4 : 0)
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
        _infoHeading.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty) Info.InvalidateMeasure();
        };
        Facts.PropertyChanged += (_, e) =>
        {
            if (e.Property == ContentControl.ContentProperty) InvalidateMeasure();
        };
        Tags.PropertyChanged += (_, e) =>
        {
            if (e.Property == ContentControl.ContentProperty) InvalidateMeasure();
        };
        Info.Click += (_, _) =>
        {
            if (_compactInfo)
            {
                Info.IsChecked = Info.IsChecked != true;
                OpenCompactInfo();
            }
            else SaveFactsDisclosure();
        };
        TagsHeader.Click += (_, _) =>
        {
            UpdateTagsVisibility();
            DescribeTagsHeader();
            TagsToggled?.Invoke();
        };

        _bottomInfoHeading.Height = WorkspaceMetrics.InputHeight;
        _bottomInfoHeading.Padding = new Thickness(12, 8, 12, 0);
        _infoBody.Children.AddRange([Facts, _archive]);
        _infoPopup.Child = _infoPopupSurface;
        _infoPopup.PlacementTarget = Info;
        _infoPopup.Opened += (_, _) =>
        {
            foreach (Control child in _infoBody.GetVisualDescendants().OfType<Control>())
                if (child.IsTabStop && child.Focus(NavigationMethod.Tab)) break;
        };
        _infoPopup.Closed += (_, _) => _infoPopupSurface.IsVisible = false;
        _infoBody.KeyDown += (_, e) =>
        {
            if (!_infoPopup.IsOpen || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return;
            _infoPopup.IsOpen = false;
            Info.Focus();
            e.Handled = true;
        };
        _infoSection.Children.AddRange([Info, _bottomInfoHeading, _infoBody, _infoPopup]);
        _tagHeadingLayout = new TagHeadingLayout(TagsHeader, _tagsHeading, TagFilter);
        _tagsSection.Children.AddRange([_tagHeadingLayout, Tags]);
        _scrollingTags.Children.Add(_tagsSection);
        _contentScroll.Content = _scrollingTags;
        _sections.Children.AddRange([_contentScroll, _infoSection]);
        _actionLine.Children.AddRange([Navigation, Actions]);
        SetColumn(Actions, 1);
        _body.Children.AddRange([_previewFrame, _detailsColumn]);
        SetRow(_body, 1);
        Children.Add(_body);
        foreach (Control control in new Control[]
            { Info, _infoHeading, Facts, TagsHeader, TagFilter, Tags, _tagsHeading, Actions, _actionLine, _contentScroll,
                _archiveCount, _archiveThumbnail, _bottomInfoHeading })
            AutomationProperties.SetAutomationId(control, control.Name);
        AutomationProperties.SetAccessibilityView(_archiveThumbnail, AccessibilityView.Raw);
        AutomationProperties.SetAutomationId(_stageGrip, _stageGrip.Name);
        AutomationProperties.SetAutomationId(_collapsedSections, _collapsedSections.Name);
        DescribeSections();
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
            ColumnDefinitions = new(hint is null ? "16,*" : "16,*,Auto"), ColumnSpacing = DisclosureIconGap,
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
        private int _inlineMinimumWidth = Config.BooruDetailFilterInlineWidthDefault;
        private int _inputMinimumWidth = Config.BooruDetailFilterMinimumWidthDefault;

        internal void Configure(int inlineWidth, int inputWidth)
        {
            _inlineMinimumWidth = inlineWidth;
            _inputMinimumWidth = inputWidth;
            InvalidateHeadingMeasure();
        }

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
            _inlineHeadingWidth = 0;
            if (_filter.IsVisible && availableSize.Width >= _inlineMinimumWidth)
            {
                _heading.ApplyTemplate();
                double chrome = _heading.Padding.Left + _heading.Padding.Right + _heading.BorderThickness.Left
                    + _heading.BorderThickness.Right + DisclosureIconWidth + DisclosureIconGap;
                double headingWidth = Math.Ceiling(MeasureLabelWidth() + chrome) + WorkspaceMetrics.Space4;
                if (availableSize.Width - headingWidth - WorkspaceMetrics.Space12 >= _inputMinimumWidth)
                    _inlineHeadingWidth = headingWidth;
            }
            bool inline = _inlineHeadingWidth > 0;
            _heading.Measure(new Size(inline ? _inlineHeadingWidth : availableSize.Width, availableSize.Height));
            Thickness filterMargin = inline ? new Thickness(0, WorkspaceMetrics.Space4, WorkspaceMetrics.Space12, WorkspaceMetrics.Space4)
                : new Thickness(WorkspaceMetrics.Space12, WorkspaceMetrics.Space4, WorkspaceMetrics.Space12, 0);
            if (_filter.Margin != filterMargin) _filter.Margin = filterMargin;
            double fieldWidth = inline ? Math.Min(Math.Max(0, availableSize.Width - _inlineHeadingWidth), _inputMinimumWidth + filterMargin.Right)
                : availableSize.Width;
            if (double.IsFinite(fieldWidth)) _filter.Width = Math.Max(0, fieldWidth - filterMargin.Left - filterMargin.Right);
            _filter.Measure(new Size(fieldWidth, availableSize.Height));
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
                double filterWidth = Math.Min(finalSize.Width, _filter.DesiredSize.Width);
                double filterLeft = inline ? Math.Max(headingWidth, finalSize.Width - filterWidth) : 0;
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
        if (_compactInfo)
        {
            OpenCompactInfo();
            return;
        }
        if (_isBottomDock && _sectionChoices == null)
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
        InvalidateMeasure();
        FactsToggled?.Invoke();
        if (Info.IsChecked != true || !CanShowBooruDetails) return;
        // The click may have moved the facts to a popup in a very short dock.
        UpdateLayout();
        if (_compactInfo && !_infoPopup.IsOpen) OpenCompactInfo();
    }

    internal void ShowFacts(bool visible)
    {
        if (Info.IsChecked != visible) InvalidateMeasure();
        Info.IsChecked = visible;
        UpdateFactsVisibility();
    }

    private void UpdateFactsVisibility()
    {
        bool visible = _sectionChoices == null && _isBottomDock || Info.IsChecked == true;
        if (!visible && !_compactInfo && (Facts.IsKeyboardFocusWithin || _archive.IsKeyboardFocusWithin))
            Info.Focus();
        Info.IsVisible = _sectionChoices != null || !_isBottomDock || _compactInfo;
        _bottomInfoHeading.IsVisible = _sectionChoices == null && _isBottomDock && !_compactInfo;
        bool showInfo = CanShowBooruDetails;
        if (!showInfo) _infoPopup.IsOpen = false;
        Facts.IsVisible = (visible || _compactInfo) && showInfo;
        _archive.IsVisible = Facts.IsVisible && _archive.Children.Count > 0;
        _archiveCount.IsVisible = (!visible || _compactInfo) && showInfo && _archive.Children.Count > 0;
        _infoChevron.Role = visible && !_compactInfo ? WorkspaceIcons.ChevronDown : WorkspaceIcons.ChevronUp;
    }

    private void OpenCompactInfo()
    {
        if (!CanShowBooruDetails || !Info.IsEffectivelyVisible) return;
        if (!_infoPopup.IsOpen) _infoPopupSurface.IsVisible = true;
        _infoPopup.IsOpen = !_infoPopup.IsOpen;
    }

    private void SetCompactInfo(bool compact)
    {
        if (_compactInfo == compact) return;
        bool hadFocus = _infoBody.IsKeyboardFocusWithin;
        _compactInfo = compact;
        if (compact)
        {
            _infoSection.Children.Remove(_infoBody);
            _infoPopupSurface.Child = _infoBody;
        }
        else
        {
            _infoPopup.IsOpen = false;
            _infoPopupSurface.Child = null;
            _infoSection.Children.Insert(2, _infoBody);
        }
        UpdateFactsVisibility();
        if (hadFocus && Info.IsEffectivelyVisible) Info.Focus();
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
        bool showSection = _row is { } row && AllowsMedia?.Invoke(row.Post) != false
            && _presentation.Treatment != BooruPreviewTreatment.Hide;
        bool showTags = TagsOpen && showSection && CanShowBooruDetails;
        if (!showTags && (Tags.IsKeyboardFocusWithin || TagFilter.IsKeyboardFocusWithin))
        {
            if (showSection) TagsHeader.Focus();
            else Close.Focus();
        }
        _tagsSection.IsVisible = showSection;
        Tags.IsVisible = showTags;
        if (!showSection || !CanShowBooruDetails) Tags.Content = null;
        TagFilter.IsVisible = showTags && _row?.Post.Tags.Length >= DetailOptions.FilterThreshold;
        if (!TagFilter.IsVisible)
        {
            _tagMatchCount = null;
            AppliedTagFilter = string.Empty;
            if (TagFilter.HasText || TagFilter.IsQueryPending) TagFilter.SetTextSilently(null);
        }
    }

    private void DescribeTagsHeader()
    {
        _tagsChevron.Role = TagsOpen ? WorkspaceIcons.ChevronDown : WorkspaceIcons.ChevronUp;
        string label = _tagsHeading.Text = CanShowBooruDetails && SourceTagsAvailable && _row is { } row
            ? Texts.T("booru.tags.sourceCount", FormatTagCount(_tagMatchCount, row.Post.Tags.Length))
            : Texts.T("booru.tags.sourceLabel");
        AutomationProperties.SetName(TagsHeader, label);
        string gestures = Texts.T("booru.panel.tagGestures");
        string toggle = Texts.T(TagsOpen ? "booru.toolbar.hideTags" : "booru.toolbar.showTags");
        AutomationProperties.SetHelpText(TagsHeader, toggle + Environment.NewLine + gestures);
        ToolTip.SetTip(TagsHeader, label + Environment.NewLine + gestures);
    }

    internal static string FormatTagCount(int? matches, int total) => matches is int count
        ? count.ToString(Texts.Culture) + "/" + total.ToString(Texts.Culture)
        : total.ToString(Texts.Culture);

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
        InvalidateMeasure();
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
        _infoPopup.IsOpen = false;
        UpdateStageGrip();
        _detailsColumn.Children.Clear();
        _header.Children.Remove(_actionLine);
        Children.Remove(_header);
        _detailsColumn.RowDefinitions = new RowDefinitions(_isBottomDock ? "Auto,Auto,*,Auto" : "Auto,*,Auto");
        if (_isBottomDock)
        {
            _stackedHorizontalActions = false;
            SetHorizontalActions(stacked: false);
            _detailsColumn.Children.Add(_header);
            SetRow(_sections, 2);
        }
        else
        {
            SetColumn(_actionLine, 0);
            SetRow(_actionLine, 0);
            Children.Insert(0, _header);
            _detailsColumn.Children.Add(_actionLine);
            SetRow(_sections, 1);
        }
        int scrollRow = GetRow(_sections);
        SetRow(_collapsedSections, scrollRow + 1);
        _detailsColumn.Children.AddRange([_sections, _collapsedSections]);
        _body.RowDefinitions = new RowDefinitions(_isBottomDock ? "*" : "Auto,*");
        SetColumnSpan(_previewFrame, _isBottomDock ? 1 : 3);
        SetColumn(_stageGrip, 1);
        SetColumn(_detailsColumn, _isBottomDock ? 2 : 0);
        SetColumnSpan(_detailsColumn, _isBottomDock ? 1 : 3);
        SetRow(_detailsColumn, _isBottomDock ? 0 : 1);
        _previewFrame.Width = _previewFrame.Height = double.NaN;
        _previewFrame.HorizontalAlignment = HorizontalAlignment.Stretch;
        _previewFrame.VerticalAlignment = _isBottomDock ? VerticalAlignment.Stretch : VerticalAlignment.Top;
        ArrangeSectionColumns(split: false);
        InvalidateMeasure();
    }

    private void SetHorizontalActions(bool stacked)
    {
        _stackedHorizontalActions = stacked;
        _header.Children.Remove(_actionLine);
        _detailsColumn.Children.Remove(_actionLine);
        _header.ColumnDefinitions[2].Width = stacked ? new GridLength(0) : GridLength.Auto;
        SetColumn(_actionLine, stacked ? 0 : 2);
        SetRow(_actionLine, stacked ? 1 : 0);
        if (stacked) _detailsColumn.Children.Add(_actionLine);
        else _header.Children.Insert(_header.Children.IndexOf(Close), _actionLine);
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
        if (split) _sections.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(DetailOptions.InfoColumnWidth)));
        _sections.RowDefinitions = new RowDefinitions(split ? "*" : "*,Auto");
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

    private double StageMaximumWidth(double width) =>
        Math.Max(0, width - DetailOptions.HorizontalDetailsMinimumWidth - WorkspaceMetrics.Space8);

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : Config.MediaPanelWidthDefault;
        double height = double.IsFinite(availableSize.Height) ? availableSize.Height : width;
        _body.Height = _isBottomDock ? height : double.NaN;

        if (_isBottomDock)
        {
            double maximum = StageMaximumWidth(width);
            double desired = _stageWidth.Effective(maximum);
            if (desired == 0 && !_stageWidth.IsDragging)
                desired = Math.Min(DockStageMetrics.HorizontalPictureWidth(height), width * 0.4);
            double stageWidth = _showPreview ? Math.Min(maximum, Math.Max(Config.BooruMediaStageWidthMinimum, desired)) : 0;
            SetStageColumnWidth(stageWidth);

            double detailsWidth = width - stageWidth - (_showPreview ? WorkspaceMetrics.Space8 : 0);
            FitActions(detailsWidth);
            _actionLine.Measure(Size.Infinity);
            // The shared header reserves room for the selection control, title and close button.
            bool stacked = _actionLine.DesiredSize.Width + 180 > detailsWidth;
            if (stacked != _stackedHorizontalActions) SetHorizontalActions(stacked);
            double detailsHeight = Math.Max(0, height - DockStageMetrics.HeaderHeight - (stacked ? MediaStageBar.Height40 : 0));
            bool split = detailsWidth >= DetailOptions.HorizontalTagMinimumWidth + DetailOptions.InfoColumnWidth + SectionGap;
            if (split != _splitSections || (split && _sections.ColumnDefinitions[1].Width.Value != DetailOptions.InfoColumnWidth))
                ArrangeSectionColumns(split);

            if (_sectionChoices != null)
            {
                FitSections(detailsWidth, detailsHeight, split);
                MeasureInfo(split ? DetailOptions.InfoColumnWidth : detailsWidth, detailsHeight
                    - (!split && _tagsSection.IsVisible ? _tagHeadingLayout.DesiredSize.Height : 0));
            }
            else MeasureInfo(split ? DetailOptions.InfoColumnWidth : detailsWidth, detailsHeight - MinimumTagsHeight());
            PlaceSectionDisclosures(split);
            Size unconstrainedTags = new(
                split ? Math.Max(0, detailsWidth - DetailOptions.InfoColumnWidth - SectionGap) : detailsWidth,
                double.PositiveInfinity);
            _tagsSection.Measure(unconstrainedTags);
            _infoSection.Measure(new Size(split ? DetailOptions.InfoColumnWidth : detailsWidth, double.PositiveInfinity));
            _collapsedSections.Measure(new Size(detailsWidth, double.PositiveInfinity));
            double openTagsHeight = _contentScroll.IsVisible ? _tagsSection.DesiredSize.Height : 0;
            double openInfoHeight = ReferenceEquals(_infoSection.Parent, _sections) ? _infoSection.DesiredSize.Height : 0;
            double naturalOpen = split ? Math.Max(openTagsHeight, openInfoHeight) : openTagsHeight + openInfoHeight;
            double maxOpen = Math.Max(0, detailsHeight - _collapsedSections.DesiredSize.Height);
            _sections.MaxHeight = Math.Min(maxOpen, naturalOpen);
            GalleryContentHeight = DockStageMetrics.HeaderHeight + (stacked ? MediaStageBar.Height40 : 0)
                + _collapsedSections.DesiredSize.Height + _sections.MaxHeight;
        }
        else
        {
            SetStageColumnWidth(0);
            FitActions(width);
            double remaining = Math.Max(0, height - DockStageMetrics.HeaderHeight - MediaStageBar.Height40);
            double minimum = _showPreview ? Math.Min(_minimumStage, remaining) : 0;
            double maximum = _showPreview ? Math.Clamp(_maximumStage, minimum, remaining) : 0;
            double? aspect = _showPreview ? StageAspect() : null;
            double fullWidthStage = !_showPreview ? 0
                : aspect is > 0
                    ? Math.Clamp(Math.Ceiling(width / aspect.Value), minimum, remaining)
                    : maximum;
            double autoStage = Math.Min(fullWidthStage, maximum);
            double manualRoom = remaining - minimum;
            if (_sectionChoices != null)
            {
                if (CanShowBooruDetails)
                {
                    SectionMeasurements measured = MeasureSections(width, split: false);
                    if (_showPreview && aspect is > 0 && (aspect.Value < 1 || Math.Ceiling(width / aspect.Value) > maximum))
                    {
                        // Tall images keep room for the configured leading tag rows and Info so very tall
                        // pictures do not hide the details even when MaximumStage is large or the dock is short.
                        double minimumVisibleDetails = measured.TagsHead + measured.InfoHead
                            + (_sectionChoices.Tags != false ? measured.LeadingTags : 0)
                            + (_sectionChoices.Info != false ? measured.InfoBody : 0);
                        autoStage = Math.Min(autoStage, Math.Max(minimum, remaining - minimumVisibleDetails));
                    }
                    double fitRoom = _sectionChoices.Info == true ? manualRoom
                        : _showPreview ? Math.Max(0, remaining - autoStage) : remaining;
                    // Explicit Info expansion can share the room above the stage's minimum height with the tags.
                    FitSections(measured, fitRoom, split: false);
                }
                MeasureInfo(width, manualRoom - (_tagsSection.IsVisible ? _tagHeadingLayout.DesiredSize.Height : 0));
            }
            else MeasureInfo(width, remaining - MinimumTagsHeight());
            PlaceSectionDisclosures(split: false);
            if (Tags.Content is BooruSidebarTagGroups groups) ConfigureLeadingTagRows(groups);
            Size unconstrained = new(width, double.PositiveInfinity);
            _tagsSection.Measure(unconstrained);
            _infoSection.Measure(unconstrained);
            _collapsedSections.Measure(new Size(width, double.PositiveInfinity));
            double collapsedHeight = _collapsedSections.DesiredSize.Height;
            double autoRoom = _showPreview ? Math.Max(0, remaining - autoStage) : remaining;
            bool hasManualOpen = _sectionChoices == null
                ? Info.IsChecked == true || TagsOpen
                : _sectionChoices.Tags == true || _sectionChoices.Info == true;
            double openTagsHeight = _contentScroll.IsVisible ? _tagsSection.DesiredSize.Height : 0;
            double openInfoHeight = ReferenceEquals(_infoSection.Parent, _sections) ? _infoSection.DesiredSize.Height : 0;
            double minimumOpenTags = _contentScroll.IsVisible ? Math.Min(openTagsHeight, MinimumTagsHeight()) : 0;
            double detailsCap = !_showPreview ? remaining
                : hasManualOpen ? Math.Min(manualRoom, Math.Max(autoRoom, collapsedHeight + openInfoHeight + minimumOpenTags))
                : Math.Max(collapsedHeight, autoRoom);
            double openHeight = Math.Clamp(detailsCap - collapsedHeight, 0, openTagsHeight + openInfoHeight);
            double detailsHeight = Math.Min(manualRoom, collapsedHeight + openHeight);
            _previewFrame.Height = _showPreview ? Math.Min(fullWidthStage, Math.Max(0, remaining - detailsHeight)) : 0;
            _sections.MaxHeight = openHeight;
            GalleryContentHeight = DockStageMetrics.HeaderHeight + MediaStageBar.Height40 + detailsHeight;
        }
        return base.MeasureOverride(availableSize);
    }

    private void PlaceSectionDisclosures(bool split)
    {
        bool infoOpen = (_sectionChoices == null && _isBottomDock || Info.IsChecked == true) && !_compactInfo;
        bool collapseTags = !split && !TagsOpen;
        bool collapseInfo = !split && !infoOpen;
        MoveSection(_tagsSection, collapseTags ? _collapsedSections : _scrollingTags, collapseTags ? 0 : -1);
        MoveSection(_infoSection, collapseInfo ? _collapsedSections : _sections, -1);
        SetColumn(_infoSection, split ? 1 : 0);
        SetRow(_infoSection, split ? 0 : 1);
        _contentScroll.IsVisible = !collapseTags && _tagsSection.IsVisible;
        _infoSection.Margin = new Thickness(0, !split && !collapseInfo && _contentScroll.IsVisible ? WorkspaceMetrics.Space8 : 0, 0, 0);
        _collapsedSections.IsVisible = _collapsedSections.Children.Count > 0;
    }

    private void MoveSection(Control section, Panel destination, int insertAt)
    {
        if (ReferenceEquals(section.Parent, destination)) return;
        Control? focused = section.IsKeyboardFocusWithin
            ? TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control
            : null;
        (section.Parent as Panel)?.Children.Remove(section);
        if (insertAt >= 0 && insertAt <= destination.Children.Count)
            destination.Children.Insert(insertAt, section);
        else
            destination.Children.Add(section);
        if (focused is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true })
            focused.Focus(WorkspaceFocusInput.Current);
    }

    private readonly record struct SectionMeasurements(double TagsHead, double InfoHead, double TagsBody, double LeadingTags, double InfoBody);

    private SectionMeasurements MeasureSections(double width, bool split)
    {
        double infoWidth = split ? DetailOptions.InfoColumnWidth : width;
        double tagsWidth = split ? Math.Max(0, width - infoWidth - SectionGap) : width;
        if (Facts.Content is MediaFactGrid facts)
        {
            double innerInfoWidth = Math.Max(0, infoWidth - Facts.Margin.Left - Facts.Margin.Right);
            facts.PrepareSectionMeasure(innerInfoWidth, pairShortFacts: innerInfoWidth >= DetailOptions.FactPairWidth);
        }
        if (Facts.Content is Control info)
            info.Measure(new Size(infoWidth, double.PositiveInfinity));
        double archiveHeight = 0;
        if (_archive.Children.Count > 0 && _archive.Children[0] is Control archiveEntry)
        {
            archiveEntry.Measure(new Size(Math.Max(0, infoWidth - _archive.Margin.Left - _archive.Margin.Right), double.PositiveInfinity));
            archiveHeight = archiveEntry.DesiredSize.Height + _archive.Margin.Top + _archive.Margin.Bottom;
        }
        Control? tags = Tags.Content as Control;
        if (tags != null)
        {
            if (tags is BooruSidebarTagGroups groups) ConfigureLeadingTagRows(groups);
            double innerTagsWidth = Math.Max(0, tagsWidth - Tags.Margin.Left - Tags.Margin.Right);
            tags.Measure(new Size(innerTagsWidth, double.PositiveInfinity));
        }
        _tagHeadingLayout.Measure(new Size(tagsWidth, double.PositiveInfinity));
        double tagsHead = _tagsSection.IsVisible ? _tagHeadingLayout.DesiredSize.Height : 0;
        double infoHead = Info.Height + (_tagsSection.IsVisible ? WorkspaceMetrics.Space8 : 0);
        double tagsBody = tags?.DesiredSize.Height + _tagsSection.Spacing ?? 0;
        double leadingTags = tags is BooruSidebarTagGroups tagGroups ? tagGroups.LeadingHeight + _tagsSection.Spacing : tagsBody;
        double infoBody = ((Facts.Content as Control)?.DesiredSize.Height + Facts.Margin.Top + Facts.Margin.Bottom ?? 0) + archiveHeight;
        return new(tagsHead, infoHead, tagsBody, leadingTags, infoBody);
    }

    private void FitSections(double width, double room, bool split)
    {
        if (_sectionChoices is null || !CanShowBooruDetails) return;
        FitSections(MeasureSections(width, split), room, split);
    }

    private void FitSections(SectionMeasurements measured, double room, bool split)
    {
        if (_sectionChoices is not { } choices || !CanShowBooruDetails) return;
        bool showTags;
        bool showInfo;
        if (split)
        {
            showTags = choices.Tags ?? (!_showPreview || measured.LeadingTags <= Math.Max(0, room - measured.TagsHead));
            showInfo = choices.Info ?? (measured.InfoBody <= Math.Max(0, room - measured.InfoHead));
        }
        else
        {
            double budget = Math.Max(0, room - measured.TagsHead - measured.InfoHead);
            if (choices.Tags == true) budget = Math.Max(0, budget - measured.TagsBody);
            if (choices.Info == true) budget = Math.Max(0, budget - measured.InfoBody);
            showTags = choices.Tags ?? (!_showPreview || measured.LeadingTags <= budget);
            if (choices.Tags == null && showTags) budget = Math.Max(0, budget - measured.LeadingTags);
            showInfo = choices.Info ?? (measured.InfoBody <= budget);
        }
        if (TagsOpen != showTags) SetTagsOpen(showTags);
        if ((Info.IsChecked == true) != showInfo) ShowFacts(showInfo);
    }

    private double MinimumTagsHeight()
    {
        if (!_tagsSection.IsVisible) return 0;
        double headerHeight = Math.Max(TagsHeader.MinHeight, _tagHeadingLayout.DesiredSize.Height);
        if (!Tags.IsVisible) return headerHeight;
        if (Tags.Content is BooruSidebarTagGroups groups)
        {
            ConfigureLeadingTagRows(groups);
            return headerHeight + _tagsSection.Spacing + groups.LeadingHeight;
        }
        return Tags.Content is Control content ? headerHeight + _tagsSection.Spacing + content.DesiredSize.Height : headerHeight;
    }

    private void ConfigureLeadingTagRows(BooruSidebarTagGroups groups)
    {
        if (groups.VisibleRows == DetailOptions.VisibleTagRows) return;
        groups.VisibleRows = DetailOptions.VisibleTagRows;
        groups.InvalidateMeasure();
    }

    private double MeasureInfo(double width, double availableHeight)
    {
        double headingHeight = _isBottomDock ? _bottomInfoHeading.Height : Info.Height;
        bool wantsInline = (_isBottomDock && _sectionChoices == null || Info.IsChecked == true) && CanShowBooruDetails;
        if (wantsInline)
        {
            if (Facts.Content is MediaFactGrid facts)
            {
                double innerWidth = Math.Max(0, width - Facts.Margin.Left - Facts.Margin.Right);
                facts.PrepareSectionMeasure(innerWidth, pairShortFacts: innerWidth >= DetailOptions.FactPairWidth);
            }
            _infoBody.Measure(new Size(width, double.PositiveInfinity));
        }

        // At very small dock sizes the natural fact block cannot coexist with the tags.
        // Keep the entire block accessible through Info without putting it in a scroll viewer.
        SetCompactInfo(wantsInline && headingHeight + _infoBody.DesiredSize.Height > availableHeight);
        if (_compactInfo) _infoPopupSurface.Width = Math.Max(width, DetailOptions.InfoColumnWidth);
        _infoSection.Measure(new Size(width, double.PositiveInfinity));
        return _infoSection.DesiredSize.Height;
    }

    private void SetStageColumnWidth(double width)
    {
        GridLength next = new(width);
        if (_body.ColumnDefinitions[0].Width != next) _body.ColumnDefinitions[0].Width = next;
    }
}

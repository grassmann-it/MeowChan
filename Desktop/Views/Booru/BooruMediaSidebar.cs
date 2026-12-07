using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.PluginSdk;
using SkiaSharp;

namespace MeowChan.Desktop.Booru;

internal sealed class BooruMediaSidebar : Grid, IDisposable
{
    private const double Inset = WorkspaceMetrics.Space8;
    internal const double HandleMargin = 2;
    private const double TagRoom = 96;
    private const double FactsHeight = 112;
    /// <summary>Below this panel height the facts start folded (a display state, never saved) and are capped when opened.</summary>
    internal const double ShortPanelHeight = 480;
    private const int PreviewEdge = 512;
    private CancellationTokenSource? _previewDecode;
    internal Task PreviewReady { get; private set; } = Task.CompletedTask;

    private readonly TextBlock _title = new()
    {
        Name = "BooruMediaTitle", Classes = { "card-title" }, VerticalAlignment = VerticalAlignment.Center,
        MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis
    };
    private readonly MediaPositionPill _position = new("BooruMediaPosition");
    // A local favorite has no meaning for a provider hit (Tom, 25.11. 14:48); the header's first slot selects the post instead
    // (Tom, 07.12.: the check box sits next to "Post #…", the target it names).
    internal CheckBox Select { get; } = new()
    {
        Name = "BooruMediaSelect", Width = SelectSlot, Height = SelectSlot, MinWidth = 0, MinHeight = 0, Padding = default,
        Focusable = true, IsTabStop = true, HorizontalAlignment = HorizontalAlignment.Center
    };
    private const double SelectSlot = 24;
    /// <summary>The person toggled the selection of the shown post with the header's check box.</summary>
    internal Action<string>? SelectionToggled { get; set; }
    private readonly MediaCompactHeader _header;
    private readonly TextBlock _ratingStat = StatText("BooruMediaStatRating");
    private readonly TextBlock _scoreStat = StatText("BooruMediaStatScore");
    private readonly TextBlock _tagCount = StatText("BooruMediaStatTagCount");
    private readonly StackPanel _tagStat = new() { Name = "BooruMediaStatTags", Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space4 };
    private readonly WrapPanel _stats = new() { Name = "BooruMediaStats", ItemSpacing = WorkspaceMetrics.Space16, LineSpacing = WorkspaceMetrics.Space4, Margin = new Thickness(Inset, 0) };
    private readonly Image _image = new() { Name = "BooruMediaPreview", Stretch = Stretch.Uniform };
    private readonly SidebarGifPlayback _gif;
    private readonly TextBlock _placeholder = new()
    {
        Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(Inset),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Border _kind = WorkspaceChips.CreateCornerBadge("BooruMediaKind", HorizontalAlignment.Right, VerticalAlignment.Top);
    private readonly ScrollViewer _facts = new()
    {
        Name = "BooruMediaFacts", Margin = new Thickness(Inset, 0),
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private readonly BooruGallerySampleLoader _sample = new();
    private readonly BooruPreviewPresentation _presentation;
    internal Func<BooruPostView, BooruPreviewTreatment>? Treatment { get; set; }
    internal Func<BooruPostView, bool>? AllowsMedia { get; set; }
    private readonly List<Visual> _visibilityAncestors = new();
    private BooruResultTarget? _target;
    private BooruResultRowView? _row;
    private bool _saved;
    private bool _showPreview = true;
    private bool _factsPreferred = true;
    private bool _factsFoldedForHeight;
    private bool _shortPanel;
    private (BooruGalleryPicture Picture, BooruGallerySampleState Sample, BooruGallerySampleLimits Limits)? _stage;
    private (BooruResultRowView Row, BooruGalleryPicture Picture, BooruGallerySampleState Sample, bool Saved, string Language)? _factsKey;
    private readonly BooruAttribution _attribution = new();
    private byte[]? _previewBytes;
    private int _previewMaximumPixels;
    private bool _previewAnimated;
    private IDisposable? _bitmap;
    private BooruGalleryPicture _picture;
    private double _aspect = 1;
    private bool _disposed;

    internal Func<TimeSpan, CancellationToken, Task>? SampleDelayAsync { get; set; }
    internal Task SampleLoad { get; private set; } = Task.CompletedTask;
    internal bool HasDecodedPictureForTests => _bitmap != null || _image.Source != null;

    internal PanelCloseButton Close { get; } = new("BooruMediaClose") { Focusable = true, IsTabStop = true };
    internal ToggleButton Info { get; } = new() { Name = "BooruMediaInfo", IsChecked = true };
    internal Action? FactsToggled { get; set; }
    internal Action? FactsRefreshRequested { get; set; }
    internal Button OpenGallery { get; } = new()
    {
        Name = "BooruMediaOpenGallery", Focusable = true, IsTabStop = true, Classes = { "ghost" },
        Padding = new Thickness(0), MinWidth = 0, MinHeight = 0, ClipToBounds = true,
        HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Center
    };
    internal BooruActionRow Actions { get; } = new() { Name = "BooruMediaActions", Margin = new Thickness(Inset, 0) };
    internal ScrollViewer Tags { get; } = new()
    {
        Name = "BooruMediaTags", Margin = new Thickness(Inset, 0), Focusable = false, IsTabStop = false,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    /// <summary>The heading of the source tags: a section that folds on its own (open by default, kept for the session only).</summary>
    internal DisclosureButton TagsHeader { get; } = new()
    {
        Name = "BooruMediaTagsHeader", Classes = { "disclosure" }, Focusable = true, IsTabStop = true, IsChecked = true,
        HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left
    };
    private readonly TextBlock _tagsHeading = new() { Classes = { "section-title" }, VerticalAlignment = VerticalAlignment.Center };
    internal bool TagsOpen => TagsHeader.IsChecked == true;
    /// <summary>The person folded or opened the source tags; the host builds or releases the chips.</summary>
    internal Action? TagsToggled { get; set; }
    /// <summary>The person asked for the larger version again after it failed (the "Shown" fact).</summary>
    internal Action? RetrySampleRequested { get; set; }
    internal Action<string>? OpenOriginalSource { get => _attribution.OpenSource; set => _attribution.OpenSource = value; }

    /// <summary>
    /// True in the list and the grid: the panel shows its own preview (a click opens the gallery). False in the gallery, where the stage
    /// shows the post: the panel then decodes no picture, requests no sample and lets go of the one it held.
    /// </summary>
    internal bool ShowPreview
    {
        get => _showPreview;
        set
        {
            if (_showPreview == value) return;
            _showPreview = value;
            OpenGallery.IsVisible = value;
            _stage = null;
            if (!value) ReleaseHiddenPicture();
            _factsKey = null;
            InvalidateMeasure();
        }
    }

    internal BooruMediaSidebar()
    {
        _gif = new(_image);
        Name = "BooruMediaSidebar";
        IsVisible = false;
        Margin = new Thickness(HandleMargin, 0, 0, 0); // the 6 DIP handle and this margin keep the former 8 DIP gap to the hits
        // Header, preview, actions, numbers, facts, then the source tags: the facts have a fixed height, only the tags scroll.
        RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,Auto,*");
        RowSpacing = Inset;
        ClipToBounds = true;
        _header = new MediaCompactHeader(_title, _position, Select, Info, open: null, settings: null, close: Close,
            keyboardActions: true, infoKeyContext: "booru")
        {
            Margin = new Thickness(Inset, WorkspaceMetrics.Space4), FileNameReserve = 40
        };
        _header.Meta.Name = "BooruMediaSummary";
        _tagStat.Children.AddRange([CommandBindings.FollowLabel(CommandBindings.IconFromKey("tag", 16), _tagCount), _tagCount]);
        _stats.Children.AddRange([_ratingStat, _scoreStat, _tagStat]);
        Info.Click += (_, _) => ToggleFacts();
        Select.Click += (_, _) => { if (_target is { } shown) SelectionToggled?.Invoke(shown.Post.PostId); };
        TagsHeader.Content = _tagsHeading;
        TagsHeader.Margin = new Thickness(Inset, 0);
        TagsHeader.IsVisible = false;
        TagsHeader.Click += (_, _) =>
        {
            Tags.IsVisible = TagsOpen && TagsHeader.IsVisible;
            DescribeTagsHeader();
            TagsToggled?.Invoke();
        };
        SizeChanged += (_, e) =>
        {
            if (e.HeightChanged) FitFactsToHeight(e.NewSize.Height);
        };
        _kind.Margin = new Thickness(0, WorkspaceMetrics.Space4, WorkspaceMetrics.Space4, 0);
        _sample.AllowsMedia = post => AllowsMedia?.Invoke(post) != false && Treatment?.Invoke(post) != BooruPreviewTreatment.Hide;
        _presentation = new(_image, () => _target is { } target && AllowsMedia?.Invoke(target.Post) != false
            && Treatment?.Invoke(target.Post) != BooruPreviewTreatment.Hide, hint: BooruPreviewHint.Badge);
        OpenGallery.Content = new Border
        {
            ClipToBounds = true,
            [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Elevation.E0"),
            [!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Micro"),
            Child = new Panel { Children = { _presentation, _placeholder, _kind } }
        };
        AutomationProperties.SetAccessibilityView(_image, AccessibilityView.Raw);
        foreach (Control control in new Control[] { this, _title, _header.Meta, Select, Info, Close, OpenGallery, _image, Actions, _stats, _ratingStat, _scoreStat, _tagStat, _tagCount, TagsHeader, Tags, _facts })
            AutomationProperties.SetAutomationId(control, control.Name);
        AutomationProperties.SetAutomationId(_header.Position, _position.Name);
        SetRow(OpenGallery, 1);
        SetRow(Actions, 2);
        SetRow(_stats, 3);
        SetRow(_facts, 4);
        SetRow(TagsHeader, 5);
        SetRow(Tags, 6);
        Children.AddRange([_header, OpenGallery, Actions, _stats, _facts, TagsHeader, Tags]);
        AutomationProperties.SetControlTypeOverride(this, Avalonia.Automation.Peers.AutomationControlType.Group);
        AttachedToVisualTree += (_, _) => ObserveVisibility();
        DetachedFromVisualTree += (_, _) => StopObservingVisibility();
    }

    internal void PresentPosition(int index, int count, bool marked, string? postId = null)
    {
        _position.Show(new GalleryTagPanelPosition(index + 1, count, false), marked);
        Select.IsChecked = marked;
        if (postId is not null)
        {
            string name = Texts.T("booru.panel.select", postId);
            string label = Texts.T("media.tile.selected");
            string? key = CommandCatalog.ShortcutTooltipDisplay(CommandCatalog.BooruSelectResult, "booru")
                ?.Replace("␣", Texts.T("key.space"), StringComparison.Ordinal);
            AutomationProperties.SetName(Select, name);
            AutomationProperties.SetAcceleratorKey(Select, key ?? string.Empty);
            ToolTip.SetTip(Select, key is null ? label : label + " · " + key);
        }
        string? description = AutomationProperties.GetName(_position);
        AutomationProperties.SetName(_header.Position, description);
        ToolTip.SetTip(_header.Position, description);
        _header.Position[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(marked ? "Workspace.Accent" : "Workspace.Text");
        _header.InvalidateMeasure();
    }

    internal void Present(BooruResultTarget target, BooruResultRowView row, bool saved, int maximumPixels, string provider)
    {
        if (AllowsMedia?.Invoke(row.Post) == false)
        {
            Release();
            return;
        }
        if (_target != target)
        {
            Release();
            _target = target;
            _sample.Reset(_showPreview && row.Post.SampleUrl is not null);
            Tags.Offset = default;
        }
        _row = row;
        _saved = saved;
        _presentation.SetTreatment(TreatmentFor(row.Post));
        // In the gallery the stage shows the post: the panel decodes nothing of its own.
        if (_showPreview && _presentation.Treatment == BooruPreviewTreatment.Hide)
            ReleaseHiddenPicture();
        else if (_showPreview && _picture != BooruGalleryPicture.Sample
            && (!ReferenceEquals(_previewBytes, row.PreviewBytes) || _previewMaximumPixels != maximumPixels))
        {
            _previewBytes = row.PreviewBytes;
            _previewMaximumPixels = maximumPixels;
            _previewAnimated = false;
            BooruPreviewWork.Cancel(ref _previewDecode);
            PreviewReady = Task.CompletedTask;
            ReplacePicture(null, BooruGalleryPicture.None);
            if (row.Preview == BooruPreviewState.Ready && _previewBytes is { Length: > 0 } bytes)
                DecodePreviewAsync(target, row.Post, bytes, maximumPixels);
        }

        BooruPostView post = row.Post;
        _title.Text = Texts.T("booru.ui.post.title", post.PostId);
        _header.Localize();
        AutomationProperties.SetName(this, Texts.T("action.details"));
        AutomationProperties.SetName(Tags, Texts.T("booru.tags.sourceLabel"));
        _tagsHeading.Text = Texts.T("booru.tags.sourceLabel");
        TagsHeader.IsVisible = post.Post.Fields.HasFlag(BooruFieldPresence.Tags);
        Tags.IsVisible = TagsOpen && TagsHeader.IsVisible;
        DescribeTagsHeader();
        AutomationProperties.SetName(OpenGallery, CommandCatalog.Label("gallery.open") + " · " + _title.Text);
        ToolTip.SetTip(OpenGallery, AutomationProperties.GetName(OpenGallery));
        Close.Localize(Texts.T("media.panel.close"));
        _placeholder.Text = Texts.T(row.Preview switch
        {
            BooruPreviewState.Loading => "booru.ui.post.previewLoading",
            BooruPreviewState.None => "booru.ui.post.noPreview",
            _ => "booru.ui.post.previewUnavailable"
        });

        string? extension = post.Original?.Extension?.TrimStart('.');
        string? kind = extension?.ToLowerInvariant() switch
        {
            "gif" => Texts.T("media.tile.kind.gif"),
            "mp4" or "webm" or "zip" => Texts.T("media.tile.kind.video"),
            _ => null
        };
        _kind.IsVisible = kind is not null;
        ((TextBlock)_kind.Child!).Text = kind;
        int? width = post.Original?.Width;
        int? height = post.Original?.Height;
        _aspect = width is > 0 && height is > 0 ? (double)width.Value / height.Value : 1;
        string? bytesText = post.Original?.ExpectedSize is { } size ? SizeText.Format(size) : null;
        string? rating = post.Rating != BooruRating.Unknown ? BooruText.Rating(post.Rating)
            : string.IsNullOrWhiteSpace(post.RawRating) ? null : BooruText.Rating(post.Rating) + " (" + post.RawRating + ")";
        string? score = post.Score?.ToString(Texts.Culture);
        string file = post.Original?.Url is { IsAbsoluteUri: true } url
            ? Uri.UnescapeDataString(Path.GetFileName(url.AbsolutePath)) : "";
        _header.Describe(file.Length > 0 ? file : extension?.ToUpperInvariant() ?? "",
            string.Join(" · ", new[] { provider, bytesText }.Where(part => !string.IsNullOrWhiteSpace(part))), hasPostTitle: true);
        string? ratingName = rating is null ? null : Texts.T("booru.rating.badge", rating);
        string? scoreName = score is null ? null : Texts.T("booru.media.provider.score", score);
        PresentStats(post, rating, ratingName, score, scoreName);
        _attribution.Present(post);
        _factsKey = null;
        PresentFacts();
        InvalidateMeasure();
    }

    /// <summary>The stage of the gallery reports its picture and sample here; the panel shows them under "Shown" (it has no picture of its own there).</summary>
    internal void PresentStage(BooruGalleryPicture picture, BooruGallerySampleState sample, BooruGallerySampleLimits limits)
    {
        if (_showPreview) return;
        _stage = (picture, sample, limits);
        PresentFacts();
    }

    /// <summary>Rebuilds the fact grid when the post, the shown picture, the sample state or the language changed.</summary>
    private void PresentFacts()
    {
        if (_row is not { } row) return;
        BooruGalleryPicture picture = _picture;
        BooruGallerySampleState sampleState = _sample.State;
        BooruGallerySampleLimits limits = _sample.Limits;
        if (!_showPreview)
            (picture, sampleState, limits) = _stage ?? (BooruGalleryPicture.None, BooruGallerySampleState.Deferred, default(BooruGallerySampleLimits));
        var key = (row, picture, sampleState, _saved, Texts.Language);
        if (_factsKey == key) return;
        _factsKey = key;
        BooruPostView post = row.Post;
        int? width = post.Original?.Width;
        int? height = post.Original?.Height;
        string? dimensions = width is > 0 && height is > 0 ? MediaFactGrid.FormatDimensions(width.Value, height.Value) : null;
        string? rating = post.Rating != BooruRating.Unknown ? BooruText.Rating(post.Rating)
            : string.IsNullOrWhiteSpace(post.RawRating) ? null : BooruText.Rating(post.Rating) + " (" + post.RawRating + ")";
        string? score = post.Score?.ToString(Texts.Culture);
        string? favorites = post.FavoriteCount?.ToString(Texts.Culture);
        string? ratingName = rating is null ? null : Texts.T("booru.rating.badge", rating);
        string? scoreName = score is null ? null : Texts.T("booru.media.provider.score", score);

        MediaFactGrid facts = new("BooruMediaFactGrid");
        AddFact(Texts.T("booru.facts.providerRating", BooruText.ProviderName(post.SourceId)), rating, ratingName, "BooruMediaRating");
        AddFact(Texts.T("booru.media.provider.score", string.Empty).TrimEnd(), score, scoreName, "BooruMediaScore");
        facts.Add(Texts.T("booru.ui.post.field.favorites"), favorites);
        facts.Add(Texts.T("media.fact.dimensions"), dimensions);
        facts.Add(Texts.T("booru.ui.post.field.created"), TimestampText.Detail(post.CreatedAt));
        BooruGalleryShown shown = BooruGalleryStatus.Shown(row, picture, sampleState, limits);
        if (shown.Failed)
        {
            TextBlock value = new()
            {
                Name = "BooruMediaShown", Text = shown.Text, TextWrapping = TextWrapping.Wrap, Classes = { "workspace-warning", "tnum" },
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetAutomationId(value, value.Name);
            AutomationProperties.SetName(value, shown.Text);
            StackPanel line = new() { Spacing = WorkspaceMetrics.Space4, Children = { value } };
            if (shown.CanRetry)
            {
                Button retry = new() { Name = "BooruMediaShownRetry", Classes = { "subtle" }, HorizontalAlignment = HorizontalAlignment.Left };
                AutomationProperties.SetAutomationId(retry, retry.Name);
                CommandBindings.EnsureIconBeforeText(retry, "refresh-cw", wrapLabel: true);
                retry.Content = Texts.T("media.albums.reload");
                retry.Click += (_, _) => RetrySample();
                line.Children.Add(retry);
            }
            facts.AddControl(Texts.T("booru.facts.shown"), line);
        }
        else facts.Add(Texts.T("booru.facts.shown"), shown.Text, "BooruMediaShown");
        facts.Add(Texts.T("booru.facts.original"), OriginalFact(row, _saved), "BooruMediaOriginal");
        if (_attribution.IsVisible)
        {
            if (_attribution.Parent is Panel previous) previous.Children.Remove(_attribution);
            facts.AddControl(Texts.T("booru.facts.credit"), _attribution);
        }
        else if (_attribution.Parent is Panel previous) previous.Children.Remove(_attribution);
        _facts.Content = facts;

        void AddFact(string label, string? value, string? description, string id)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            facts.Add(label, value, id);
            Control fact = facts.Children[^1];
            AutomationProperties.SetAutomationId(fact, id);
            AutomationProperties.SetName(fact, description);
            ToolTip.SetTip(fact, description);
        }
    }

    /// <summary>
    /// The original's state only when it is not simply available (that is what the active download button says): loading or failed,
    /// already saved, locked or withdrawn, or a local state that is not known yet.
    /// </summary>
    internal static string? OriginalFact(BooruResultRowView row, bool saved)
    {
        if (BooruText.Load(row) is { } load) return load;
        if (saved) return Texts.T("booru.ui.load.AlreadyLoaded");
        BooruPostView post = row.Post;
        bool withdrawn = post.IsDeleted || post.IsBanned;
        if (withdrawn || post.OriginalAccess != BooruOriginalAccess.Available)
            return BooruText.Original(post.OriginalAccess, withdrawn, post.SourceId);
        return BooruText.LocalLoad(row);
    }

    private void RetrySample()
    {
        if (_disposed || _target is null) return;
        if (_showPreview) _sample.Reset(_target.Post.SampleUrl is not null);
        _factsKey = null;
        RetrySampleRequested?.Invoke();
    }

    private void DescribeTagsHeader()
    {
        string tip = Texts.T(TagsOpen ? "booru.toolbar.hideTags" : "booru.toolbar.showTags");
        AutomationProperties.SetName(TagsHeader, _tagsHeading.Text);
        AutomationProperties.SetHelpText(TagsHeader, tip);
        ToolTip.SetTip(TagsHeader, tip);
    }

    /// <summary>
    /// The provider's own numbers for the post, in place of the local rating and tag editor (Tom, 25.11. 14:48): only
    /// what the provider delivered, no empty placeholders.
    /// </summary>
    private void PresentStats(BooruPostView post, string? rating, string? ratingName, string? score, string? scoreName)
    {
        Show(_ratingStat, rating, ratingName);
        Show(_scoreStat, score is null ? null : Texts.T("booru.ui.result.short.score", score), scoreName);
        bool tags = post.Post.Fields.HasFlag(BooruFieldPresence.Tags);
        _tagCount.Text = tags ? post.Tags.Length.ToString(Texts.Culture) : null;
        string tagName = Texts.Count("booru.media.gallery.tags", post.Tags.Length);
        _tagStat.IsVisible = tags;
        AutomationProperties.SetName(_tagStat, tags ? tagName : null);
        ToolTip.SetTip(_tagStat, tags ? tagName : null);
        UpdateCompactStats();

        static void Show(TextBlock stat, string? text, string? name)
        {
            stat.Text = text;
            AutomationProperties.SetName(stat, name);
            ToolTip.SetTip(stat, name);
        }
    }

    private static TextBlock StatText(string name) => new()
    {
        Name = name, Classes = { "workspace-meta", "tnum" }, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center
    };

    internal void ToggleFacts()
    {
        bool visible = !_facts.IsVisible;
        _factsFoldedForHeight = false;
        _factsPreferred = visible;
        ApplyFacts();
        FactsToggled?.Invoke();
    }

    /// <summary>The saved choice (shared with the reader). A short panel may still keep the facts folded until the person opens them.</summary>
    internal void ShowFacts(bool visible)
    {
        _factsPreferred = visible;
        ApplyFacts();
    }

    private void ApplyFacts()
    {
        _facts.IsVisible = _factsPreferred && !_factsFoldedForHeight;
        Info.IsChecked = _facts.IsVisible;
        UpdateCompactStats();
    }

    /// <summary>Below <see cref="ShortPanelHeight"/> the facts start folded and are capped when opened; neither is saved.</summary>
    private void FitFactsToHeight(double height)
    {
        bool shortPanel = height > 0 && height < ShortPanelHeight;
        if (shortPanel == _shortPanel) return;
        _shortPanel = shortPanel;
        _facts.MaxHeight = shortPanel ? FactsHeight : double.PositiveInfinity;
        _factsFoldedForHeight = shortPanel;
        ApplyFacts();
    }

    internal bool FactsFoldedForHeight => _factsFoldedForHeight;

    private void UpdateCompactStats()
    {
        _ratingStat.IsVisible = !_facts.IsVisible && _ratingStat.Text is not null;
        _scoreStat.IsVisible = !_facts.IsVisible && _scoreStat.Text is not null;
        _stats.IsVisible = _ratingStat.IsVisible || _scoreStat.IsVisible || _tagStat.IsVisible;
    }

    private BooruPreviewTreatment TreatmentFor(BooruPostView post) =>
        AllowsMedia?.Invoke(post) == false ? BooruPreviewTreatment.Hide
        : Treatment?.Invoke(post) ?? BooruPreviewTreatment.Show;

    internal void RefreshPreviewTreatment()
    {
        if (_disposed || _target is not { } target) return;
        _presentation.SetTreatment(TreatmentFor(target.Post), resetReveal: true);
        if (_presentation.Treatment == BooruPreviewTreatment.Hide) ReleaseHiddenPicture();
        _placeholder.IsVisible = _image.Source is null && _presentation.Treatment != BooruPreviewTreatment.Hide;
    }

    internal void RequestSample(IBooruSamplePort? port, BooruResultTarget target, Func<BooruGallerySampleLimits> limits,
        Func<bool> current, Action changed)
    {
        if (_disposed || !_showPreview || _target != target || !this.IsAttachedToVisualTree() || !IsEffectivelyVisible) return;
        if (TreatmentFor(target.Post) == BooruPreviewTreatment.Hide) return;
        if (!PreviewReady.IsCompleted && _previewBytes is { } preview && GifFrameDecoder.HasGifHeader(preview))
        {
            SampleLoad = OpenActions.StartObserved(async () =>
            {
                await PreviewReady;
                if (!_disposed && _target == target && current()) RequestSample(port, target, limits, current, changed);
            }, "booru.sidebar.sample-after-preview");
            return;
        }
        SampleLoad = _sample.Start(port, target.Post, limits, BooruGallerySampleLoader.DefaultDelay,
            static (bytes, width, pixels) => BooruGalleryPanel.DecodeBitmap(bytes, width, pixels),
            (image, bytes) =>
            {
                if (_disposed || _target != target || !IsEffectivelyVisible || !current()) return false;
                BooruPreviewTreatment treatment = TreatmentFor(target.Post);
                if (treatment == BooruPreviewTreatment.Hide) return false;
                bool gif = GifFrameDecoder.HasGifHeader(bytes);
                if (!gif && _previewAnimated && _picture == BooruGalleryPicture.Preview)
                {
                    // Keep the available animation when the provider's larger sample is a still.
                    (image as IDisposable)?.Dispose();
                    return true;
                }
                _presentation.SetTreatment(treatment);
                ReplacePicture(image, BooruGalleryPicture.Sample, gif ? bytes : null, _sample.Limits.MaximumPixels);
                return true;
            }, changed, SampleDelayAsync) ?? SampleLoad;
    }

    private void DecodePreviewAsync(BooruResultTarget target, BooruPostView post, byte[] bytes, int maximumPixels)
    {
        _previewDecode = new CancellationTokenSource();
        PreviewReady = OpenActions.StartObserved(() => BooruPreviewWork.RunAsync(Dispatcher,
            () =>
            {
                Bitmap? bitmap = DecodePreview(bytes, maximumPixels, out bool animated);
                return (Bitmap: bitmap, Animated: animated);
            }, decoded =>
            {
                if (_disposed || _target != target || !ReferenceEquals(_previewBytes, bytes)
                    || _picture == BooruGalleryPicture.Sample) return false;
                BooruPreviewTreatment treatment = TreatmentFor(post);
                if (treatment == BooruPreviewTreatment.Hide) return false;
                _previewAnimated = decoded.Animated;
                _presentation.SetTreatment(treatment);
                ReplacePicture(decoded.Bitmap, decoded.Bitmap is null ? BooruGalleryPicture.None : BooruGalleryPicture.Preview,
                    _previewAnimated ? bytes : null, maximumPixels);
                return true;
            }, decoded => decoded.Bitmap?.Dispose(), _previewDecode.Token), "booru.sidebar.preview");
    }

    private static Bitmap? DecodePreview(byte[] bytes, int maximumPixels, out bool animated)
    {
        animated = false;
        try
        {
            using MemoryStream stream = new(bytes, writable: false);
            using SKManagedStream managed = new(stream, disposeManagedStream: false);
            using SKCodec? codec = SKCodec.Create(managed);
            if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0
                || (long)codec.Info.Width * codec.Info.Height > maximumPixels) return null;
            PixelSize display = ImageOrientation.DisplaySize(codec);
            double scale = Math.Min(1, (double)PreviewEdge / Math.Max(display.Width, display.Height));
            PixelSize scaled = new(Math.Max(1, (int)Math.Floor(display.Width * scale)),
                Math.Max(1, (int)Math.Floor(display.Height * scale)));
            animated = codec.EncodedFormat == SKEncodedImageFormat.Gif && (long)display.Width * display.Height <= GifFrameDecoder.MaximumPixels
                && codec.FrameCount is > 1 and <= GifFrameDecoder.MaximumFrames;
            return ImageOrientation.DecodeScaled(codec, scaled);
        }
        catch (Exception error) when (error is not OutOfMemoryException) { return null; }
    }

    private void ReplacePicture(IImage? image, BooruGalleryPicture picture, byte[]? gif = null, int maximumPixels = 0)
    {
        _gif.Clear();
        if (image is Bitmap shown) PreviewPixelBudget.Shared.TryShow(shown, PreviewOwner.BooruSidebar, primary: true, direct: true);
        _image.Source = image;
        _placeholder.IsVisible = image is null && _presentation.Treatment != BooruPreviewTreatment.Hide;
        if (_bitmap is Bitmap previous) PreviewPixelBudget.Shared.Withdraw(previous, PreviewOwner.BooruSidebar, primary: true);
        _bitmap?.Dispose();
        _bitmap = image as IDisposable;
        _picture = picture;
        if (image is Bitmap poster && gif is not null)
        {
            PixelSize viewport = poster.PixelSize;
            _gif.Show(poster, async token => await GifFrameDecoder.OpenPreviewAsync(gif, maximumPixels, viewport, token));
        }
        PresentFacts();
    }

    internal void ClearActions() => Actions.Clear();

    /// <summary>
    /// The primary action takes a line of its own in full width; the quiet actions share the line below, where a labeled one shares the
    /// width with the others and a compact one stays a 32 DIP icon at its place.
    /// </summary>
    internal void AddAction(Button button, string icon, string label, string? shortLabel = null, bool compact = false, bool primary = false) =>
        Actions.Add(button, icon, label, shortLabel, compact, primary);

    protected override Size MeasureOverride(Size availableSize)
    {
        // The column gives the width now (the handle drags it), so an unset Width must not fall back to the default size.
        double width = double.IsFinite(Width) ? Math.Min(Width, availableSize.Width) : availableSize.Width;
        if (!double.IsFinite(width)) width = Config.MediaPanelWidthDefault;
        Size row = new(width, double.PositiveInfinity);
        _header.Measure(row);
        Actions.Measure(row);
        _stats.Measure(row);
        _facts.Measure(row);
        TagsHeader.Measure(row);
        double bars = _header.DesiredSize.Height + Actions.DesiredSize.Height + _stats.DesiredSize.Height
            + _facts.DesiredSize.Height + TagsHeader.DesiredSize.Height + 6 * RowSpacing;
        if (_showPreview)
            OpenGallery.Height = Math.Min(width / _aspect, Math.Max(0, availableSize.Height - bars - (Tags.IsVisible ? TagRoom : 0)));
        return base.MeasureOverride(availableSize);
    }

    private void ObserveVisibility()
    {
        foreach (Visual ancestor in this.GetSelfAndVisualAncestors())
        {
            _visibilityAncestors.Add(ancestor);
            ancestor.PropertyChanged += AncestorVisibilityChanged;
        }
    }

    private void StopObservingVisibility()
    {
        foreach (Visual ancestor in _visibilityAncestors) ancestor.PropertyChanged -= AncestorVisibilityChanged;
        _visibilityAncestors.Clear();
        _sample.Pause();
    }

    private void AncestorVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsVisibleProperty) return;
        if (!e.GetNewValue<bool>()) _sample.Pause();
        else if (IsEffectivelyVisible) FactsRefreshRequested?.Invoke();
    }

    /// <summary>
    /// Releases the decoded sidebar preview/sample bitmap and GIF playback while the Booru page or main window
    /// is hidden, keeping the target post intact so returning re-decodes locally from its in-memory preview bytes.
    /// </summary>
    internal void ReleaseHiddenPicture()
    {
        if (_disposed || _target is null) return;
        BooruPreviewWork.Cancel(ref _previewDecode);
        PreviewReady = Task.CompletedTask;
        if (_sample.State == BooruGallerySampleState.Shown)
            _sample.Reset(_target.Post.SampleUrl is not null);
        else _sample.Pause();
        _previewBytes = null;
        _previewAnimated = false;
        ReplacePicture(null, BooruGalleryPicture.None);
    }

    internal bool HasTarget => _target is not null;

    internal void Release()
    {
        if (_target is null) return;
        BooruPreviewWork.Cancel(ref _previewDecode);
        PreviewReady = Task.CompletedTask;
        _sample.Reset(offered: false);
        SampleLoad = Task.CompletedTask;
        _facts.Content = null;
        _target = null;
        _row = null;
        _stage = null;
        _factsKey = null;
        if (_attribution.Parent is Panel facts) facts.Children.Remove(_attribution);
        _presentation.SetTreatment(BooruPreviewTreatment.Show, resetReveal: true);
        _previewBytes = null;
        _previewAnimated = false;
        ReplacePicture(null, BooruGalleryPicture.None);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopObservingVisibility();
        Release();
    }
}

/// <summary>
/// The Booru sidebar's actions (Tom, 25.11. 14:55; booru-design-final 3.3): the primary action (download, show in Media, retry or cancel)
/// takes the first line in full width, directly under the header. The quiet actions share the line below in equal parts, a compact
/// action stays a square icon in its place, and a hidden action takes no room. A label that does not fit its share falls back to the
/// short label, then to the icon alone; it is never clipped.
/// </summary>
internal sealed class BooruActionRow : Panel
{
    internal const double Gap = WorkspaceMetrics.Space8;
    private const double LabelPadding = WorkspaceMetrics.Space8;
    private const double IconGap = WorkspaceMetrics.Space4;
    private readonly List<Entry> _actions = new();

    private sealed record Entry(Button Button, TextBlock Label, string Full, string? Short, bool Compact, bool Primary);

    private Entry? PrimaryEntry => _actions.Find(action => action.Primary && action.Button.IsVisible);

    internal void Clear()
    {
        Children.Clear();
        _actions.Clear();
    }

    internal void Add(Button button, string icon, string label, string? shortLabel, bool compact, bool primary = false)
    {
        TextBlock text = new()
        {
            Text = label, Classes = { "panel-action-label" }, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center,
            IsVisible = !compact
        };
        AutomationProperties.SetAutomationId(text, button.Name + ":Label");
        StackPanel line = new()
        {
            Orientation = Orientation.Horizontal, Spacing = IconGap, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        line.Children.Add(text);
        button.AttachedToVisualTree += (_, _) =>
        {
            if (line.Children.Count == 1) line.Children.Insert(0, CommandBindings.NamedIcon(icon));
        };
        button.Classes.Set("panel-action", true);
        if (compact) button.Classes.Set(WorkspaceIcons.SquareClass, true);
        button.Height = WorkspaceMetrics.InputHeight;
        button.MinWidth = 0;
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        button.Content = line;
        _actions.Add(new Entry(button, text, label, shortLabel, compact && !primary, primary));
        Children.Add(button);
    }

    /// <summary>The share of each labeled quiet action on the second line, and how many quiet actions are visible.</summary>
    private (double Labeled, int Visible) Shares(double width)
    {
        int visible = 0, compact = 0;
        foreach (Entry action in _actions)
        {
            if (!action.Button.IsVisible || action.Primary) continue;
            visible++;
            if (action.Compact) compact++;
        }
        int labeled = visible - compact;
        double room = width - Math.Max(0, visible - 1) * Gap - compact * WorkspaceMetrics.InputHeight;
        return (labeled == 0 ? 0 : Math.Max(WorkspaceMetrics.InputHeight, room / labeled), visible);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : 0;
        (double share, int visible) = Shares(width);
        Entry? primary = PrimaryEntry;
        foreach (Entry action in _actions)
        {
            if (!action.Button.IsVisible) continue;
            double room = action.Primary ? width : share;
            if (action.Compact)
            {
                action.Button.Padding = default;
                action.Button.Measure(new Size(WorkspaceMetrics.InputHeight, WorkspaceMetrics.InputHeight));
                continue;
            }
            Button button = action.Button;
            double chrome = 2 * LabelPadding + 16 + IconGap + button.BorderThickness.Left + button.BorderThickness.Right;
            string? text = Fits(action.Full) ? action.Full : action.Short is { } brief && Fits(brief) ? brief : null;
            action.Label.Text = text ?? action.Full;
            action.Label.IsVisible = text is not null;
            button.Padding = text is null ? default : new Thickness(LabelPadding, 0);
            button.Measure(new Size(room, WorkspaceMetrics.InputHeight));

            bool Fits(string candidate)
            {
                TextBlock label = action.Label;
                FormattedText measured = new(candidate, Texts.Culture, label.FlowDirection,
                    new Typeface(label.FontFamily, label.FontStyle, label.FontWeight, label.FontStretch), label.FontSize, label.Foreground);
                return Math.Ceiling(measured.WidthIncludingTrailingWhitespace) + chrome <= room;
            }
        }
        int lines = (primary is null ? 0 : 1) + (visible == 0 ? 0 : 1);
        return new Size(width, lines == 0 ? 0 : lines * WorkspaceMetrics.InputHeight + (lines - 1) * Gap);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        (double share, _) = Shares(finalSize.Width);
        Entry? primary = PrimaryEntry;
        double y = 0;
        if (primary is not null)
        {
            primary.Button.Arrange(new Rect(0, 0, finalSize.Width, WorkspaceMetrics.InputHeight));
            y = WorkspaceMetrics.InputHeight + Gap;
        }
        double x = 0;
        foreach (Entry action in _actions)
        {
            if (!action.Button.IsVisible || action.Primary) continue;
            double width = action.Compact ? WorkspaceMetrics.InputHeight : share;
            action.Button.Arrange(new Rect(x, y, width, WorkspaceMetrics.InputHeight));
            x += width + Gap;
        }
        return finalSize;
    }
}

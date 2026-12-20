using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Diagnostics;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.Desktop;

// Viewport eviction releases pixels, but never changes the post's preview geometry: the picture's aspect stays on the row.
public sealed class ArchiveAttachmentView : UserControl
{
    /// <summary>
    /// File line, frame and provenance as one block that is as wide as the drawn picture (the file line keeps a modest minimum). The
    /// frame is measured first; the lines above and below take its width and wrap or trim to it instead of widening the block, so the
    /// text beside a portrait picture starts right after the picture and the star sits at the picture's right edge.
    /// </summary>
    private sealed class AttachmentColumn : Panel
    {
        private const double Spacing = WorkspaceMetrics.Space4;
        internal Control Lead = null!, Frame = null!, Trail = null!;
        /// <summary>The inline video's row (R10: transport at the frame's width, error, live region) under the frame; null until a video plays here.</summary>
        internal ReaderInlineVideoRow? Video;

        /// <summary>The height of everything but the frame (file line, video row, provenance and the gaps between): what a picture's height shares with.</summary>
        internal double NonFrameHeight =>
            Lead.DesiredSize.Height + Spacing + (Video?.IsVisible == true ? Spacing + Video.DesiredSize.Height : 0)
            + (Trail.IsVisible ? Spacing + Trail.DesiredSize.Height : 0);

        protected override Size MeasureOverride(Size availableSize)
        {
            Frame.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            if (!Lead.IsVisible) return Frame.DesiredSize;
            double width = MediaSlotGeometry.BlockWidth(Frame.DesiredSize.Width, availableSize.Width);
            bool video = Video?.IsVisible == true;
            // The video's bar is exactly as wide as the picture's frame (never wider); its error line may use the block's width.
            if (video) Video!.FrameWidth = Frame.DesiredSize.Width;
            Size line = new(width, double.PositiveInfinity);
            Lead.Measure(line); Trail.Measure(line);
            double height = Lead.DesiredSize.Height + Spacing + Frame.DesiredSize.Height;
            if (video) { Video!.Measure(line); height += Spacing + Video.DesiredSize.Height; }
            if (Trail.IsVisible) height += Spacing + Trail.DesiredSize.Height;
            return new Size(width, height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (!Lead.IsVisible)
            {
                Frame.Arrange(new Rect(finalSize));
                return finalSize;
            }
            double width = Math.Min(finalSize.Width, DesiredSize.Width), y = 0;
            Lead.Arrange(new Rect(0, y, width, Lead.DesiredSize.Height)); y += Lead.DesiredSize.Height + Spacing;
            double frameWidth = Math.Min(width, Frame.DesiredSize.Width);
            Frame.Arrange(new Rect(0, y, frameWidth, Frame.DesiredSize.Height)); y += Frame.DesiredSize.Height + Spacing;
            if (Video?.IsVisible == true)
            {
                Video.FrameWidth = Frame.DesiredSize.Width;
                Video.Arrange(new Rect(0, y, width, Video.DesiredSize.Height));
                y += Video.DesiredSize.Height + Spacing;
            }
            if (Trail.IsVisible) Trail.Arrange(new Rect(0, y, width, Trail.DesiredSize.Height));
            return finalSize;
        }
    }

    private readonly MediaFramePanel _slot = new();
    private readonly LetterboxPanel _preview = new() { MarksOnSlot = true };
    // The frame's aspect fixes the picture geometry even when a higher-resolution decode has a different pixel rounding.
    private readonly Image _image = new() { Stretch = Stretch.Fill, IsVisible = false };
    private LocalPreviewPresentation? _localPreview;
    private GalleryEntry? _localPreviewEntry;
    private readonly TextBlock _status = new TextBlock { TextWrapping = TextWrapping.Wrap, IsHitTestVisible = false,
        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center }.MetaText();
    private readonly Button _retry = new() { HorizontalAlignment = HorizontalAlignment.Center, IsVisible = false };
    // MB1b: the shared media badges lie over exactly the shown picture (the frame panel gives the view its size on every layout): the play
    // mark of a video (scaled to the picture, 20 to 44 dip, centred, dark in both themes: the archive-play fix, now drawn by the badge view),
    // the GIF chip and a missing file (no favourite star here: the file line's own toggle is the one star of a reader post). Not hit-testable, not in the accessibility tree: the picture button stays the
    // click target at any size and carries the words (MediaBadgeText.Describe).
    private readonly MediaBadgeView _badges = new() { Name = "ArchiveMediaBadges", Options = MediaBadgeOptions.Archive };
    private bool _missing;
    private bool _inTrash;
    // Imageboard file line above the preview: "name.ext (size)" when the capture knows the size.
    // It wraps to two lines and keeps the full name in a tooltip when trimmed.
    private readonly TrimTipTextBlock _label = new TrimTipTextBlock { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.Wrap, MaxLines = 2,
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, WorkspaceMetrics.Space4, 0), Classes = { "tnum" } }.MetaText();
    // A quiet slot surface only while no thumbnail is shown (loading, missing, unsupported).
    private readonly Border _placeholder = new()
    {
        IsHitTestVisible = false,
        [!Border.CornerRadiusProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Shape.Radius.Control")
    };
    private readonly SavedMediaIntegrityBadge _integrity = new("ArchiveAttachmentIntegrity", "Reader.Muted")
        { Margin = new Thickness(0, 0, WorkspaceMetrics.Space4, 0) };
    private readonly TextBlock _provenance = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false }.MetaText();
    // Let Avalonia produce the native Enter Click. Only its action changes; pointer
    // clicks continue to obey the preview preference, and observers see one Click.
    private sealed class MediumButton(ArchiveAttachmentView owner) : Button
    {
        protected override Type StyleKeyOverride => typeof(Button);

        protected override void OnKeyDown(Avalonia.Input.KeyEventArgs e)
        {
            owner._galleryKeyActivation = ArchivePage.IsMediumGalleryKey(e);
            try { base.OnKeyDown(e); }
            finally { owner._galleryKeyActivation = false; }
        }
        protected override void OnKeyUp(Avalonia.Input.KeyEventArgs e)
        {
            owner._galleryKeyActivation = ArchivePage.IsMediumGalleryKey(e);
            try { base.OnKeyUp(e); }
            finally { owner._galleryKeyActivation = false; }
        }
    }
    private readonly Button _button;
    // The accent edge of an enlarged (focused) picture: the look the media sidebar shares (ReaderFocusedMedia).
    private readonly Border _edge = ReaderFocusedMedia.CreateFrameEdge("Reader.Link");
    private Bitmap? _enlarged;
    private int _enlargedWidth;
    private CancellationTokenSource? _enlarging;
    private int _enlargeRequest;
    private readonly ArchiveFavoriteButton _favorite = new()
    {
        Classes = { "reader-favorite" },
        TintToken = "Reader.Favorite",
        Padding = new Thickness(WorkspaceMetrics.Space8, WorkspaceMetrics.Space2),
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Center
    };

    /// <summary>Bounded placeholder/loaded-preview height retained for the existing reader geometry contract.</summary>
    internal static double PreviewHeight(double width, double maximumHeight, Avalonia.PixelSize? loadedSize)
    {
        if (loadedSize is { Width: > 0, Height: > 0 } size)
            return Math.Min(maximumHeight, width * size.Height / size.Width);
        return width * 9d / 16;
    }
    /// <summary>
    /// Inherited switch set by an owner whose content is covered (for example by the gallery overlay): attachments in
    /// its subtree start no new thumbnail loads while it is true. Waiting work is canceled cooperatively;
    /// an executing native decoder retains ownership until it really returns. Resuming loads visible empty slots once.
    /// </summary>
    public static readonly AttachedProperty<bool> LoadingSuspendedProperty =
        AvaloniaProperty.RegisterAttached<ArchiveAttachmentView, Control, bool>("LoadingSuspended", false, inherits: true);
    public static bool GetLoadingSuspended(Control control) => control.GetValue(LoadingSuspendedProperty);
    public static void SetLoadingSuspended(Control control, bool value) => control.SetValue(LoadingSuspendedProperty, value);
    internal static long LoadsSkippedWhileSuspended;

    internal static readonly AttachedProperty<int> ThreadListPreviewSizeProperty =
        AvaloniaProperty.RegisterAttached<ArchiveAttachmentView, Control, int>("ThreadListPreviewSize", Config.ArchiveThreadPreviewSizeDefault, inherits: true);

    internal const double ThreadStripPreviewAspect = 4d / 3;
    private readonly bool _threadStripPreview;

    /// <summary>
    /// Inherited: the reader's hover preview. An attachment in its subtree offers the enlarged preview while the pointer rests on it,
    /// when the option is on; without one (lists, gallery strips) nothing happens on hover.
    /// </summary>
    internal static readonly AttachedProperty<ReaderHoverEnlarge?> HoverEnlargeProperty =
        AvaloniaProperty.RegisterAttached<ArchiveAttachmentView, Control, ReaderHoverEnlarge?>("HoverEnlarge", null, inherits: true);

    /// <summary>
    /// Inherited: the reader's inline video players (R10). With one whose setting is on, a click or Enter on a video attachment plays
    /// it here instead of opening the gallery; without one (lists, other pages) or with the setting off nothing changes.
    /// </summary>
    internal static readonly AttachedProperty<ReaderInlineVideoController?> InlineVideoProperty =
        AvaloniaProperty.RegisterAttached<ArchiveAttachmentView, Control, ReaderInlineVideoController?>("InlineVideo", null, inherits: true);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LocalPreviewPolicy.ActiveProperty && _button != null)
            RefreshLocalPreview();
        if (change.Property == LoadingSuspendedProperty)
        {
            if (change.NewValue is true)
            {
                GetValue(HoverEnlargeProperty)?.Leave(this);
                if (_loading != null) ClearPreviewStatus();
                CancelPendingLoad();
            }
            else if (_visible) OpenActions.Start(LoadAsync, "reader.preview.resume");
        }
        if (change.Property == IsVisibleProperty && change.NewValue is false) SetViewportVisible(false);
        if (change.Property == ThreadListPreviewSizeProperty && DataContext is ArchiveAttachmentRow { Compact: true })
            RefreshThreadListPreview();
        // The focused card (the list's selected item) and the enlargement percentage arrive by inheritance from the post list.
        if (change.Property == ReaderPostLayout.FocusedProperty || change.Property == ReaderPostLayout.FocusScalePercentProperty)
            RefreshFocus();
        // The reader's visible height caps the enlarged picture; it only matters while this card is enlarged or the picture is expanded in its post.
        if (change.Property == ReaderPostLayout.VisibleHeightProperty && _column != null && (FocusFactor() > 1 || _expanded))
        {
            ApplyFrameLimits(DataContext as ArchiveAttachmentRow, (DataContext as ArchiveAttachmentRow)?.LargePreview == true);
            _slot.InvalidateMeasure();
        }
        // (Inherited values arrive once attached; the guard only covers a property set before the constructor finished.)
        if (change.Property == InlineVideoProperty && _column != null)
        {
            if (change.OldValue is ReaderInlineVideoController old) old.OptionsChanged -= OnInlineOptionsChanged;
            if (change.NewValue is ReaderInlineVideoController current) current.OptionsChanged += OnInlineOptionsChanged;
            RefreshInlineVideo(); UpdateButtonName(DataContext as ArchiveAttachmentRow);
            RestoreExpanded();
        }
        if (change.Property == ReaderPostLayout.FocusedProperty && _column != null)
        {
            if (change.NewValue is false && _inlineVideo is { } slot)
                OpenActions.Start(slot.RetireForHostAsync, "reader.video.selection-left");
            ScheduleInlineAutoplay();
        }
    }

    // The choice "Clicking a medium" changed: a post that no longer opens media in place puts its image back and offers no video.
    private void OnInlineOptionsChanged()
    {
        if (_expanded && GetValue(InlineVideoProperty)?.Options.InPost != true) SetExpanded(false);
        RefreshInlineVideo();
        UpdateButtonName(DataContext as ArchiveAttachmentRow);
        // "Keep images expanded" was switched on: what is expanded now is remembered, and what was remembered expands again.
        if (_expanded) RememberExpanded(); else RestoreExpanded();
    }

    private double FocusFactor() =>
        ReaderPostLayout.FocusFactor(GetValue(ReaderPostLayout.FocusedProperty), GetValue(ReaderPostLayout.FocusScalePercentProperty));

    // The frame limits: the row's own width (textless posts are wider), times the focus factor while this card is focused.
    // Without either the legacy limits stay exactly as they were (no height override).
    private void ApplyFrameLimits(ArchiveAttachmentRow? row, bool large)
    {
        int previewSize = GetValue(ThreadListPreviewSizeProperty);
        _slot.SquareSize = row?.Compact == true && !_threadStripPreview ? previewSize : 0;
        _slot.HeightLimitAtMaximumWidth = double.NaN;
        if (_threadStripPreview)
        {
            _slot.MaximumWidthOverride = previewSize;
            _slot.MaximumHeightOverride = previewSize / ThreadStripPreviewAspect;
            return;
        }
        double factor = FocusFactor();
        double visible = factor > 1 || _expanded ? VisibleFrameHeight() : double.NaN;
        double width = row?.ThumbnailWidth > 0 ? row.ThumbnailWidth : MediaFramePanel.MaximumWidth(large);
        _slot.MaximumWidthOverride = width * factor;
        double height = row?.ThumbnailMaxHeight > 0 ? row.ThumbnailMaxHeight : MediaFramePanel.MaximumHeight(large);
        double cap = row?.ThumbnailMaxHeight > 0 || factor > 1 ? height * factor : double.NaN;
        // An enlarged picture is shown whole: its height is capped by what the visible reader leaves under the post header (ReaderMediaFit).
        if (factor > 1 && double.IsFinite(visible))
        {
            _slot.HeightLimitAtMaximumWidth = height * factor;
            cap = ReaderMediaFit.HeightCap(height, factor, visible, MediaSlotGeometry.Fit(_slot.Aspect, double.PositiveInfinity, width, height).Height);
        }
        _slot.MaximumHeightOverride = cap;
        _slot.ExpandedHeightLimit = _expanded && row != null
            ? (double.IsFinite(visible) ? visible : ExpandedFallbackHeight) : double.NaN;
        _edge.IsVisible = !_expanded && factor > 1 && row != null;
    }

    // ---- "Open in the post": an image expands in its post --------------------------------------------------------------------------

    private bool _expanded;
    private const double ExpandedFallbackHeight = 720;

    /// <summary>Whether the picture is expanded in its post (the choice "Open in the post"; a second click puts it back).</summary>
    internal bool IsExpanded => _expanded;

    /// <summary>The picture expands to the post column's width, or goes back to its thumbnail size.</summary>
    internal void SetExpanded(bool expanded)
    {
        ArchiveAttachmentRow? row = DataContext as ArchiveAttachmentRow;
        if (expanded && !ReaderInlineVideoRules.CanExpand(GetValue(InlineVideoProperty)?.Options ?? default, row)) expanded = false;
        if (_expanded == expanded) return;
        _expanded = expanded;
        RememberExpanded();
        GetValue(HoverEnlargeProperty)?.Leave(this);
        RefreshFocus();
        _column.InvalidateMeasure();
        Avalonia.Automation.AutomationProperties.SetHelpText(_button, expanded ? Texts.T("reader.media.collapseHint") : null);
    }

    private bool WantsEnlarged => _expanded || FocusFactor() > 1;

    // "Keep images expanded": the expanded state of this picture is recorded by the attachment's identity (only while the setting is on), and a
    // recycled or rebuilt post expands its picture again from it. Without the setting nothing is recorded and a picture goes back as before.
    private void RememberExpanded()
    {
        if (DataContext is ArchiveAttachmentRow { ExpandKey: { } key } && GetValue(InlineVideoProperty) is { Options.KeepImagesExpanded: true } controller)
            controller.ExpandedImages.Set(key, _expanded);
    }

    private void RestoreExpanded()
    {
        if (_expanded || DataContext is not ArchiveAttachmentRow { ExpandKey: { } key }
            || GetValue(InlineVideoProperty) is not { Options.KeepImagesExpanded: true } controller || !controller.ExpandedImages.Contains(key)) return;
        SetExpanded(true);
    }

    /// <summary>
    /// The height around this picture inside the reader card: the post header above the media row, the file line (and a video row or
    /// provenance line), this view's margins and the card's bottom padding. A card that was not arranged yet (freshly realized by a
    /// jump) uses what its list's last arranged card measured (<see cref="ReaderMediaFit.ChromeMemo"/>), the header estimate before any.
    /// </summary>
    internal double ChromeHeight()
    {
        double above = double.NaN;
        ReaderMediaFit.ChromeMemo? memo = null;
        if (this.FindAncestorOfType<ReaderPostLayout>() is { } layout && layout.FindAncestorOfType<ListBoxItem>() is { } card)
        {
            if (card.FindAncestorOfType<ListBox>() is { } list) memo = ChromeMemos.GetValue(list, _ => new ReaderMediaFit.ChromeMemo());
            // Before its first arrange the layout sits at the card's origin: that is no measurement (the header is always above it).
            if (layout.TranslatePoint(default, card) is { Y: > 0 } at) above = at.Y;
        }
        double header = memo?.Header(above) ?? (above > 0 ? above : ReaderMediaFit.HeaderEstimate);
        double column = _column.NonFrameHeight;
        // The file line always has a line of text once measured; zero means the column was not measured yet.
        if (memo != null) column = memo.Column(column, _column.Lead.DesiredSize.Height > 0);
        return header + Margin.Top + Margin.Bottom + column + ReaderMediaFit.CardBottomPadding;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ListBox, ReaderMediaFit.ChromeMemo> ChromeMemos = new();

    /// <summary>
    /// The height a picture's frame may use in the visible reader (viewport minus <see cref="ChromeHeight"/> and the air a card aligned by
    /// a jump keeps above and below, <see cref="ReaderMediaFit.AlignedAir"/>); NaN while the viewport is unknown.
    /// </summary>
    internal double VisibleFrameHeight() =>
        ReaderMediaFit.VisibleHeight(GetValue(ReaderPostLayout.VisibleHeightProperty), ChromeHeight(), ReaderMediaFit.AlignedAir);

    /// <summary>Raised (bubbling) when the frame of an enlarged picture changed size, so the reader can keep the whole picture in view.</summary>
    internal static readonly Avalonia.Interactivity.RoutedEvent<Avalonia.Interactivity.RoutedEventArgs> FocusedFrameChangedEvent =
        Avalonia.Interactivity.RoutedEvent.Register<ArchiveAttachmentView, Avalonia.Interactivity.RoutedEventArgs>(nameof(FocusedFrameChangedEvent), Avalonia.Interactivity.RoutingStrategies.Bubble);

    /// <summary>The frame's rectangle in the coordinates of <paramref name="ancestor"/>; null while it cannot be placed.</summary>
    internal Rect? FrameBoundsIn(Visual ancestor) =>
        _slot.TranslatePoint(default, ancestor) is { } at ? new Rect(at, _slot.Bounds.Size) : null;

    private void RefreshFocus()
    {
        ArchiveAttachmentRow? row = DataContext as ArchiveAttachmentRow;
        ApplyFrameLimits(row, row?.LargePreview == true);
        _slot.InvalidateMeasure();
        if (WantsEnlarged) OpenActions.Start(EnlargeAsync, "reader.preview.enlarge");
        else DropEnlarged();
    }

    /// <summary>
    /// What a click (or Enter on the post) does with this medium, by the choice "Clicking a medium": "Open in the post" plays a video or
    /// expands an image here (a second time puts it back); "In the sidebar" shows it there (the gallery while the sidebar is closed); "In the
    /// gallery" opens the gallery. A double click always opens the gallery.
    /// </summary>
    private bool _galleryKeyActivation;

    // Preserve the preview's one Click event (including observers), while keyboard
    // activation opens the gallery instead of applying the mouse preview preference.
    internal void ActivateGalleryByKey()
    {
        _galleryKeyActivation = true;
        try { _button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); }
        finally { _galleryKeyActivation = false; }
    }

    internal void ActivateMedium()
    {
        if (DataContext is not ArchiveAttachmentRow row) return;
        if (row.OpenListPreview is { } openList) { openList(this); return; }
        if (_galleryKeyActivation) { row.OpenPreview?.Invoke(); return; }
        ReaderInlineVideoOptions options = GetValue(InlineVideoProperty)?.Options ?? default;
        // The sidebar is assumed to be shown here; whether it took the tile is answered by the page (TileActivation), else the gallery opens.
        switch (ReaderMediaClickRules.Click(options, InlineVideoOffered, ReaderInlineVideoRules.CanExpand(options, row), sidebarShown: true))
        {
            case ReaderMediaClickRules.Outcome.PlayInPost:
                GetValue(HoverEnlargeProperty)?.Leave(this);
                ReaderInlineVideoSlot slot = EnsureInlineVideo();
                OpenActions.Start(() => slot.IsLive ? slot.ToggleAsync() : slot.PlayAsync(), "reader.video.activate");
                return;
            case ReaderMediaClickRules.Outcome.ExpandInPost:
                SetExpanded(!_expanded);
                return;
            case ReaderMediaClickRules.Outcome.ShowInSidebar when GetValue(TileActivationProperty)?.Invoke(row) == true:
                return;
        }
        row.OpenPreview?.Invoke();
    }

    /// <summary>A key (Space, Enter) plays or pauses this post's own video: the hover enlargement ends first, as with a click.</summary>
    internal void ToggleInlineVideoByKey()
    {
        GetValue(HoverEnlargeProperty)?.Leave(this);
        if (InlineVideoForKeys() is { } slot) OpenActions.Start(() => slot.IsLive ? slot.ToggleAsync() : slot.PlayAsync(), "reader.video.key");
    }

    // The focused card's picture is decoded again at its larger size, only for this card and only when the ordinary decode is smaller.
    // A failure keeps the ordinary picture: enlarging is never an error.
    private async Task EnlargeAsync()
    {
        double factor = FocusFactor();
        if (!WantsEnlarged || !_visible || _bitmap == null || GetLoadingSuspended(this)
            || DataContext is not ArchiveAttachmentRow { LoadSized: { } load } row) return;
        // Expanded: the post column's width (what the frame can get), else the focus factor times the thumbnail width.
        int target = _expanded ? (int)Math.Ceiling(Math.Max(row.ThumbnailWidth, Math.Min(MediaFramePanel.ExpandedMaximumWidth, Bounds.Width > 1 ? Bounds.Width : row.ThumbnailWidth)))
            : (int)Math.Ceiling(Math.Max(1, row.ThumbnailWidth) * factor);
        ReaderDisplayPreferences.ThumbnailDecodeBounds bounds = ReaderDisplayPreferences.DecodeBoundsForWidth(target, row.LargePreview);
        if (ReaderDisplayPreferences.DecodeBoundsForWidth(row.ThumbnailWidth, row.LargePreview).MaximumWidth >= bounds.MaximumWidth
            || _enlarged != null && _enlargedWidth >= bounds.MaximumWidth) return;
        CancelEnlarging();
        int request = ++_enlargeRequest;
        CancellationTokenSource enlarging = new();
        _enlarging = enlarging;
        Task<Bitmap?>? pending = null;
        try
        {
            pending = load(bounds.MaximumWidth, bounds.MaximumHeight, enlarging.Token);
            Bitmap? bitmap = await pending.WaitAsync(LoadTimeout, enlarging.Token);
            if (request != _enlargeRequest || enlarging.IsCancellationRequested || !_visible || !WantsEnlarged)
            { if (bitmap != null) MediaTileThumbnails.Release(bitmap); return; }
            if (bitmap == null) return;
            if (!TryShow(bitmap))
            {
                MediaTileThumbnails.Release(bitmap);
                return;
            }
            Bitmap? previous = _enlarged;
            _enlarged = bitmap; _enlargedWidth = bounds.MaximumWidth;
            _image.Source = bitmap;
            if (previous != null) ReleaseShown(previous);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            enlarging.Cancel();
            if (pending != null) await DisposeLateAsync(pending);
        }
        finally
        {
            if (ReferenceEquals(_enlarging, enlarging)) _enlarging = null;
            enlarging.Dispose();
        }
    }

    private void CancelEnlarging()
    {
        CancellationTokenSource? running = _enlarging;
        _enlarging = null;
        try { running?.Cancel(); } catch (ObjectDisposedException) { }
    }

    // The ordinary picture is shown again before the enlarged one is given back.
    private void DropEnlarged()
    {
        CancelEnlarging();
        ++_enlargeRequest;
        if (_enlarged == null) return;
        _image.Source = _bitmap;
        ReleaseShown(_enlarged);
        _enlarged = null; _enlargedWidth = 0;
    }

    private static int s_textsRevision;

    static ArchiveAttachmentView()
    {
        Texts.Changed += static (_, _) => { Interlocked.Increment(ref s_textsRevision); };
    }

    private readonly record struct CompactLabelState(
        ArchiveAttachmentRow Row,
        CapturedAttachment Shown,
        MediaAttachmentBinding? Binding,
        bool IsPreviewOnly,
        bool IsDifferentSavedVersion,
        bool Missing,
        bool InTrash,
        bool InlineVideo,
        double? KnownAspect,
        int PreviewSize,
        string Language,
        int TextsRevision)
    {
        internal bool Matches(CompactLabelState other) =>
            ReferenceEquals(Row, other.Row)
            && ReferenceEquals(Shown, other.Shown)
            && ReferenceEquals(Binding, other.Binding)
            && IsPreviewOnly == other.IsPreviewOnly
            && IsDifferentSavedVersion == other.IsDifferentSavedVersion
            && Missing == other.Missing
            && InTrash == other.InTrash
            && InlineVideo == other.InlineVideo
            && Nullable.Equals(KnownAspect, other.KnownAspect)
            && PreviewSize == other.PreviewSize
            && string.Equals(Language, other.Language, StringComparison.Ordinal)
            && TextsRevision == other.TextsRevision;
    }

    private CancellationTokenSource? _loading;
    private bool _reloadAfterDrain;
    private Bitmap? _bitmap;
    private bool _visible;
    private bool _wasEffectivelyVisible;
    private bool? _placeholderCompact;
    private int _request;
    private CompactLabelState? _compactLabel;
    private bool _favoriteConfigured;
    internal TimeSpan LoadTimeout { get; set; } = TimeSpan.FromSeconds(15);

    public ArchiveAttachmentView() : this(threadStripPreview: false) { }

    internal ArchiveAttachmentView(bool threadStripPreview)
    {
        _threadStripPreview = threadStripPreview;
        if (threadStripPreview)
        {
            _preview.ClipToBounds = true;
            _image.StretchDirection = StretchDirection.DownOnly;
        }
        Avalonia.Automation.AutomationProperties.SetAutomationId(_image, "ReaderAttachmentPreview");
        _label[!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Reader.Muted");
        _provenance[!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Reader.Muted");
        _placeholder.BorderThickness = new Thickness(1);
        _placeholder[!Border.CornerRadiusProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Shape.Radius.Control");
        ApplyPlaceholderSurface(compact: false);
        _placeholder.Bind(IsVisibleProperty, _status.GetObservable(IsVisibleProperty));
        // Flat: no raised box around the thumbnail. Semi's hover/pressed tint and the shared focus adorner remain the interaction
        // feedback of the native button; the button is the frame, so both run around the drawn picture and nothing else.
        _preview.Children.Add(_placeholder);
        _preview.Children.Add(_image);
        _button = new MediumButton(this) { Content = _preview, Padding = new Thickness(0), Background = Brushes.Transparent,
            BorderThickness = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        _button.Click += (_, _) => ActivateMedium();
        // A double click always opens the gallery, whatever "Clicking a medium" is set to.
        _button.DoubleTapped += (_, e) =>
        {
            if (DataContext is not ArchiveAttachmentRow row) return;
            e.Handled = true;
            if (_expanded) SetExpanded(false);
            if (row.OpenListPreview is { } openList) openList(this);
            else row.OpenPreview?.Invoke();
        };
        // The file name is a click target of the same medium: it does what a click on the thumbnail does (a double click opens the gallery).
        ConfigureFileNameClick();
        // The play mark is not part of the click target; it is arranged on the same rectangle as the picture, so it is centred on it.
        StackPanel status = new() { VerticalAlignment = VerticalAlignment.Center, Spacing = 4, Children = { _status, _retry } };
        _retry.Click += (_, _) =>
        {
            if (!_visible || GetLoadingSuspended(this) || DataContext is not ArchiveAttachmentRow row) return;
            row.RetryMediaRead?.Invoke();
            OpenActions.Start(LoadAsync, "reader.preview.retry");
        };
        _slot.Children.Add(_button); _slot.Children.Add(status); _slot.Children.Add(_badges); _slot.Children.Add(_edge);
        _slot.SizeChanged += (_, e) =>
        {
            if (e.HeightChanged && FocusFactor() > 1) RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(FocusedFrameChangedEvent));
        };
        // The hover preview of the reader (off unless the option is on; the owner supplies it through HoverEnlargeProperty).
        _button.PointerEntered += (_, _) =>
        {
            if (DataContext is ArchiveAttachmentRow row && FocusFactor() <= 1 && !_expanded) GetValue(HoverEnlargeProperty)?.Enter(this, row, _button);
        };
        _button.AddHandler(PointerPressedEvent, (_, _) => GetValue(HoverEnlargeProperty)?.Leave(this), Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        _button.AddHandler(PointerWheelChangedEvent, (_, _) => GetValue(HoverEnlargeProperty)?.Leave(this), Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        // The file line and the star share one row above the thumbnail (the star used to take a row of its own and
        // pushed the picture down); the thumbnail below it is the click target for the preview. The row is as wide as the picture.
        Grid fileLine = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), MinHeight = 0 };
        Grid.SetColumn(_integrity, 1);
        Grid.SetColumn(_favorite, 2);
        fileLine.Children.Add(_label);
        fileLine.Children.Add(_integrity);
        fileLine.Children.Add(_favorite);
        _column = new AttachmentColumn { Lead = fileLine, Frame = _slot, Trail = _provenance,
            Children = { fileLine, _slot, _provenance } };
        Content = _column;
        Rect? lastViewport = null;
        EventHandler<EffectiveViewportChangedEventArgs> viewportChanged = (_, e) =>
        {
            lastViewport = e.EffectiveViewport;
            ApplyViewport(e.EffectiveViewport);
        };
        DataContextChanged += (_, _) =>
        {
            _missing = _inTrash = false;
            _expanded = false;
            WatchAspect(VisualRoot == null ? null : DataContext as ArchiveAttachmentRow);
            if (_visible) SetViewportVisible(false); else Reset();
            // The recycled attachment still has the old row's viewport until
            // its new position has been arranged, even if its size is unchanged.
            lastViewport = null;
            EffectiveViewportChanged -= viewportChanged;
            EffectiveViewportChanged += viewportChanged;
            if (_threadStripPreview && VisualRoot != null)
                Dispatcher.UIThread.Post(RefreshViewport, DispatcherPriority.Loaded);
            UpdateLabel();
            RefreshInlineVideo();
            RestoreExpanded();
        };
        void ApplyViewport(Rect viewport)
        {
            Rect bounds = new(Bounds.Size);
            bool intersects = _windowVisible && IsEffectivelyVisible && bounds.Intersects(viewport);
            SetViewportVisible(intersects);
            _inlineVideo?.ApplyViewport(intersects, intersects && viewport.Contains(bounds));
        }
        EffectiveViewportChanged += viewportChanged;
        DetachedFromVisualTree += (_, _) => lastViewport = null;
        ThumbnailViewport.TrackWindow(this, shown =>
        {
            _windowVisible = shown;
            if (!shown) SetViewportVisible(false);
            else if (lastViewport is { } viewport) ApplyViewport(viewport);
            else RefreshViewport();
        });
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(RefreshViewport, DispatcherPriority.Loaded);
        SizeChanged += (_, _) => RefreshViewport();
        // Ancestor visibility can change without resizing this reserved slot.
        bool subscribed = false;
        void OnVisibilityLayoutUpdated(object? sender, EventArgs e) {
            bool visible = VisualRoot != null && IsEffectivelyVisible;
            if (_wasEffectivelyVisible == visible) return;
            _wasEffectivelyVisible = visible;
            RefreshViewport();
        }
        void SubscribeLayout(object? sender, Avalonia.VisualTreeAttachmentEventArgs e)
        {
            // Mounted thread rows get visibility from the viewport and window/ancestor events.
            if (subscribed || DataContext is ArchiveAttachmentRow { Compact: true }) return;
            this.LayoutUpdated += OnVisibilityLayoutUpdated;
            subscribed = true;
        }
        void UnsubscribeLayout(object? sender, Avalonia.VisualTreeAttachmentEventArgs e)
        {
            if (!subscribed) return;
            this.LayoutUpdated -= OnVisibilityLayoutUpdated;
            subscribed = false;
        }
        this.AttachedToVisualTree += SubscribeLayout;
        TopLevel? scaleOwner = null;
        void OnPreviewScaleChanged(object? sender, EventArgs e)
        {
            if (_visible && DataContext is ArchiveAttachmentRow { Compact: true } row && (row.LoadListPreview != null || row.LoadSized != null || row.TryGetCachedSized != null))
                RefreshThreadListPreview();
        }
        AttachedToVisualTree += (_, _) =>
        {
            if (DataContext is ArchiveAttachmentRow { Compact: true })
            {
                scaleOwner = TopLevel.GetTopLevel(this);
                if (scaleOwner != null) scaleOwner.ScalingChanged += OnPreviewScaleChanged;
            }
            WatchAspect(DataContext as ArchiveAttachmentRow);
            MeowChan.Desktop.Commands.ShortcutService.Changed += UpdateLabel;
            UpdateLabel();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (scaleOwner != null) scaleOwner.ScalingChanged -= OnPreviewScaleChanged;
            scaleOwner = null;
            WatchAspect(null);
            MeowChan.Desktop.Commands.ShortcutService.Changed -= UpdateLabel;
        };
        this.DetachedFromVisualTree += UnsubscribeLayout;
        DetachedFromVisualTree += (_, _) => { _visible = false; Reset(); _autoplay?.Stop(); if (_inlineVideo is { } slot) OpenActions.Start(slot.ReleaseAsync, "reader.video.detach"); };
    }

    // The file name beside the thumbnail: a click is the thumbnail's click (ActivateMedium), a double click its double click. Pointer only: the thumbnail
    // button is the keyboard route. The hand shows over the name.
    private void ConfigureFileNameClick()
    {
        _label.Cursor = PointerCursors.Hand;
        _label.Background = Avalonia.Media.Brushes.Transparent; // the whole box of the name presses, not only its glyphs
        _label.PointerEntered += (_, _) =>
        {
            _label.TextDecorations = TextDecorations.Underline;
            _label[!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Reader.Link");
        };
        _label.PointerExited += (_, _) =>
        {
            _label.TextDecorations = null;
            _label[!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Reader.Muted");
        };
        _label.Tapped += (_, e) =>
        {
            if (DataContext is not ArchiveAttachmentRow || e.Handled) return;
            e.Handled = true;
            ActivateMedium();
        };
        _label.DoubleTapped += (_, e) =>
        {
            if (DataContext is not ArchiveAttachmentRow { OpenPreview: { } open }) return;
            e.Handled = true;
            if (_expanded) SetExpanded(false);
            open();
        };
    }

    private readonly AttachmentColumn _column;
    private ArchiveAttachmentRow? _aspectSource;
    private ReaderInlineVideoSlot? _inlineVideo;

    // A size the reader learns while the row is shown (header read, preload) reserves the frame at once, before the pixels arrive.
    private void WatchAspect(ArchiveAttachmentRow? row)
    {
        if (_aspectSource != null)
        {
            _aspectSource.KnownAspectChanged -= OnKnownAspectChanged;
            _aspectSource.SavedVersionChanged -= OnSavedVersionChanged;
            _aspectSource.DisplayIntegrityChanged -= OnDisplayIntegrityChanged;
        }
        _aspectSource = row;
        if (row != null)
        {
            row.KnownAspectChanged += OnKnownAspectChanged;
            row.SavedVersionChanged += OnSavedVersionChanged;
            row.DisplayIntegrityChanged += OnDisplayIntegrityChanged;
        }
    }

    private void OnSavedVersionChanged()
    {
        Reset();
        UpdateLabel();
        RefreshInlineVideo();
        if (_visible) OpenActions.Start(LoadAsync, "reader.preview.version");
    }

    private void OnDisplayIntegrityChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(OnDisplayIntegrityChanged);
            return;
        }
        if (DataContext is not ArchiveAttachmentRow row || !ReferenceEquals(row, _aspectSource)) return;
        if (row.Compact)
        {
            UpdateLabel();
            return;
        }
        UpdateIntegrity(row);
        UpdateButtonName(row);
        if (row.IsDifferentSavedVersion && InlineVideoOffered) _status.IsVisible = false;
    }

    private void OnKnownAspectChanged()
    {
        if (DataContext is ArchiveAttachmentRow row && ReferenceEquals(row, _aspectSource)) SetFrame(row.LargePreview, row.KnownAspect);
    }
    private DispatcherTimer? _autoplay;

    /// <summary>The inline video of this attachment (smoke seam); null until it was offered once.</summary>
    internal ReaderInlineVideoSlot? InlineVideo => _inlineVideo;

    private bool InlineVideoOffered => (DataContext as ArchiveAttachmentRow)?.IsPreviewOnly != true
        && ReaderInlineVideoRules.CanOfferInPost(GetValue(InlineVideoProperty)?.Options ?? default, DataContext as ArchiveAttachmentRow);

    private bool LocalVideoMayShow => LocalPreviewPolicy.Get(this)?.IsActive != true
        || _bitmap != null && _localPreview?.IsPictureExposed == true;

    private void RefreshLocalPreview()
    {
        LocalPreviewPolicy? privacy = LocalPreviewPolicy.Get(this);
        LocalPreviewBinding? binding = privacy != null && _bitmap != null && DataContext is ArchiveAttachmentRow row
            ? new(LocalPreviewIdentity.FromEntry(_localPreviewEntry), BooruPreviewTreatment.Show,
                () => _visible && ReferenceEquals(DataContext, row) && !row.Shown.IsDeleted
                    && row.AllowsHoverPreview?.Invoke() != false && !GetLoadingSuspended(this))
            : null;
        if (_localPreview is not null) _localPreview.PictureExposureChanged -= OnLocalExposureChanged;
        _localPreview = LocalPreviewPresentation.Bind(_localPreview, privacy, binding, _preview, _image, _button, _button,
            BooruPreviewHint.Badge);
        if (_localPreview is not null) _localPreview.PictureExposureChanged += OnLocalExposureChanged;
        _preview.PictureHost = _localPreview?.PictureHost;
        if (privacy != null || _inlineVideo != null) OnLocalExposureChanged();
    }

    private void OnLocalExposureChanged()
    {
        bool exposed = LocalVideoMayShow;
        if (!exposed)
        {
            _autoplay?.Stop();
            GetValue(HoverEnlargeProperty)?.Leave(this);
            _inlineVideo?.Player?.DismissScrubPreview();
        }
        _inlineVideo?.SetLocalPreviewExposure(exposed);
        if (exposed && _inlineVideo != null) ScheduleInlineAutoplay();
    }

    private ReaderInlineVideoSlot EnsureInlineVideo()
    {
        if (_inlineVideo != null) return _inlineVideo;
        // Posts use their thumbnail button as the initial click target (hover preview and media menu).
        // After playback is retired, the slot offers Play over the poster.
        ReaderInlineVideoSlot slot = _inlineVideo = new ReaderInlineVideoSlot(_slot, activatorWhenIdle: false)
        {
            HostHidden = () => _autoplay?.Stop()
        };
        slot.SetLocalPreviewExposure(LocalVideoMayShow);
        _column.Video = slot.Row;
        _column.Children.Add(slot.Row);
        slot.Row.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) _column.InvalidateMeasure(); };
        RefreshInlineVideo();
        return slot;
    }

    // The key is the attachment, not the row object: a rebuilt page (same thread, same post) keeps a running player.
    private void RefreshInlineVideo()
    {
        if (_inlineVideo == null && !InlineVideoOffered) return;
        ReaderInlineVideoSlot slot = EnsureInlineVideo();
        ArchiveAttachmentRow? row = DataContext as ArchiveAttachmentRow;
        slot.SetLocalPreviewExposure(LocalVideoMayShow);
        bool offered = InlineVideoOffered;
        slot.Offer(offered ? GetValue(InlineVideoProperty) : null, offered ? row!.PlaybackKey : null,
            row?.ResolveEntry is { } resolve ? token => ResolveShownVideoAsync(resolve, token) : null,
            row?.Attachment.OriginalFileName ?? row?.Attachment.MediaId ?? string.Empty, row?.OpenPreview);
    }

    private async Task<GalleryEntry?> ResolveShownVideoAsync(Func<CancellationToken, Task<GalleryEntry?>> resolve,
        CancellationToken token)
    {
        GalleryEntry? shown = _localPreviewEntry;
        GalleryEntry? entry = await resolve(token);
        if (LocalPreviewPolicy.Get(this) != null && (!LocalVideoMayShow || shown is null
            || !ReferenceEquals(shown, _localPreviewEntry) || LocalPreviewIdentity.FromEntry(shown) != LocalPreviewIdentity.FromEntry(entry)))
            return null;
        return entry;
    }

    /// <summary>The inline video of this attachment for the reader's video keys: its slot when the video can play here, else none.</summary>
    internal ReaderInlineVideoSlot? InlineVideoForKeys() => InlineVideoOffered ? EnsureInlineVideo() : null;

    /// <summary>
    /// Inherited: the reader's media sidebar takes a click on a tile of its focused post (the tile is then shown there instead of opening
    /// the gallery or playing in the post). It returns true when it took the click.
    /// </summary>
    internal static readonly AttachedProperty<Func<ArchiveAttachmentRow, bool>?> TileActivationProperty =
        AvaloniaProperty.RegisterAttached<ArchiveAttachmentView, Control, Func<ArchiveAttachmentRow, bool>?>("TileActivation", null, inherits: true);

    // Autoplay (opt-in, muted) of the focused card's first video, once the selection rested; never while the sidebar presents it.
    private void ScheduleInlineAutoplay()
    {
        _autoplay?.Stop();
        if (!GetValue(ReaderPostLayout.FocusedProperty) || GetValue(InlineVideoProperty) is not { AutoplayInPosts: true } controller
            || !ReaderInlineVideoRules.ShouldAutoplay(controller.Options, _visible, presentedElsewhere: false) || !InlineVideoOffered
            || !IsFirstVideoOfPost()) return;
        if (!EnsureInlineVideo().CanAutoplay) return;
        _autoplay ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ReaderInlineVideoRules.AutoplayDelayMs) };
        _autoplay.Tick -= OnAutoplayTick;
        _autoplay.Tick += OnAutoplayTick;
        _autoplay.Start();
    }

    private void OnAutoplayTick(object? sender, EventArgs e)
    {
        _autoplay?.Stop();
        if (GetValue(ReaderPostLayout.FocusedProperty) && _visible && InlineVideoOffered && _inlineVideo?.IsLive != true
            && GetValue(InlineVideoProperty) is { AutoplayInPosts: true })
            OpenActions.Start(() => EnsureInlineVideo().AutoplayAsync(muted: true), "reader.video.autoplay");
    }

    private bool IsFirstVideoOfPost() =>
        this.GetVisualAncestors().OfType<ListBoxItem>().FirstOrDefault()?.DataContext is not ArchivePostRow post
        || ReferenceEquals(post.Attachments.FirstOrDefault(item => ReaderInlineVideoRules.IsVideo(item.Attachment.OriginalFileName ?? item.Attachment.MediaId)), DataContext);

    private void ConfigureFavorite(ArchiveAttachmentRow? row, bool compact)
    {
        bool show = !compact && row != null;
        _favorite.IsVisible = show;
        if (show)
        {
            _favorite.Configure(row);
            _favoriteConfigured = true;
        }
        else if (_favoriteConfigured)
        {
            // A view that was a reader file line must not keep the old row's callbacks while it is a list row or empty.
            _favorite.Configure((ArchiveAttachmentRow?)null);
            _favoriteConfigured = false;
        }
    }

    internal void RefreshFavorite()
    {
        ArchiveAttachmentRow? row = DataContext as ArchiveAttachmentRow;
        ConfigureFavorite(row, row?.Compact == true);
        UpdateBadges(row);
        UpdateButtonName(row);
    }

    /// <summary>The shared badge view over the picture (smokes and tests read its state and plan).</summary>
    internal MediaBadgeView Badges => _badges;

    // The badges follow the row (favourite, kind) and a load that found the file gone. The view is told the shown picture's size; the frame
    // panel repeats that on every layout, so a state change before the first layout is picked up there. Nothing is allocated when the state
    // did not change (the view compares, the sentence is cached).
    private void UpdateBadges(ArchiveAttachmentRow? row)
    {
        if (row == null) { _badges.Clear(); return; }
        _badges.Apply(ArchiveMediaBadges.ForAttachment(row, _missing) with { Rejected = _inTrash }, _slot.PictureSize);
    }

    internal Image Thumbnail => _image;
    internal Button PreviewButton => _button;
    internal string? PreviewStatus => _status.IsVisible ? _status.Text : null;

    private void ApplyPlaceholderSurface(bool compact)
    {
        if (_placeholderCompact == compact) return;
        _placeholderCompact = compact;
        _status[!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(compact ? "Workspace.Text" : "Reader.Text");
        _placeholder[!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(compact ? "Workspace.LoadingPlaceholder" : "Reader.Code");
        _placeholder[!Border.BorderBrushProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(compact ? "Workspace.CardEdge" : "Reader.Edge");
    }

    private CompactLabelState CaptureCompactLabel(ArchiveAttachmentRow row) => new(
        row,
        row.Shown,
        row.Binding,
        row.IsPreviewOnly,
        row.IsDifferentSavedVersion,
        _missing,
        _inTrash,
        InlineVideoOffered,
        row.KnownAspect,
        GetValue(ThreadListPreviewSizeProperty),
        Texts.Language,
        Volatile.Read(ref s_textsRevision));

    private bool NeedsCompactLabelUpdate(ArchiveAttachmentRow? row) =>
        row is not { Compact: true }
        || _compactLabel is not { } labeled
        || !labeled.Matches(CaptureCompactLabel(row));

    private void UpdateLabel()
    {
        ArchiveAttachmentRow? row = DataContext as ArchiveAttachmentRow;
        bool compact = row?.Compact == true;
        ApplyPlaceholderSurface(compact);
        ConfigureFavorite(row, compact);
        bool large = row?.LargePreview == true;
        _column.Lead.IsVisible = !compact;
        _preview.PictureUsesSlot = compact;
        _image.Stretch = _threadStripPreview ? Stretch.UniformToFill : compact ? Stretch.Uniform : Stretch.Fill;
        ApplyFrameLimits(row, large);
        SetFrame(large, row?.KnownAspect);
        _label.Text = row?.FileLine ?? string.Empty;
        bool mismatch;
        if (compact)
        {
            // The file line's integrity badge and star are hidden in a thread-list row; skip updating them.
            mismatch = row?.Binding?.Acceptance.Kind == MediaAcceptanceKind.ExplicitProviderMismatch;
        }
        else
        {
            _slot.InvalidateMeasure();
            mismatch = UpdateIntegrity(row);
        }
        _provenance.Text = MediaProvenanceText.Summary(mismatch ? null : row?.Binding, row?.IsPreviewOnly == true);
        _provenance.IsVisible = !compact && !string.IsNullOrEmpty(_provenance.Text);
        UpdateBadges(row);
        if (row?.IsDifferentSavedVersion == true && InlineVideoOffered) _status.IsVisible = false;
        ToolTip.SetTip(_button, compact ? ArchiveMediaBadges.Append(row!.FileLine, _provenance.Text ?? string.Empty, "\n") : row?.Label);
        UpdateButtonName(row);
        _compactLabel = compact && row != null ? CaptureCompactLabel(row) : null;
    }

    private bool UpdateIntegrity(ArchiveAttachmentRow? row)
    {
        bool mismatch = row?.Binding?.Acceptance.Kind == MediaAcceptanceKind.ExplicitProviderMismatch;
        _integrity.Describe(row?.IsDifferentSavedVersion == true, mismatch ? MediaProvenanceText.Summary(row?.Binding) : null);
        return mismatch;
    }

    // R10: with inline video on, the thumbnail of a video is its play control and says so.
    private void UpdateButtonName(ArchiveAttachmentRow? row)
    {
        bool inline = row != null && InlineVideoOffered;
        // MB1b: what the badges show (video or GIF, file missing; the favourite state is the file-line star's own name) is part of the button's name and help, as one short sentence.
        string badges = row == null ? string.Empty : MediaBadgeSentences.Get(_badges.State, _badges.Options);
        if (row?.IsDifferentSavedVersion == true)
            badges = ArchiveMediaBadges.Append(badges, Texts.T("archive.savedVersionMismatch"), "\n");
        if (row?.Compact == true)
            badges = ArchiveMediaBadges.Append(badges, _provenance.Text ?? string.Empty, "\n");
        Avalonia.Automation.AutomationProperties.SetName(_button, ArchiveMediaBadges.Append(inline
            ? Texts.T("reader.video.play", row!.Shown.OriginalFileName ?? row.Shown.MediaId ?? Texts.T("reader.video.unnamed"))
            : row?.Label ?? string.Empty, badges, "\n"));
        Avalonia.Automation.AutomationProperties.SetHelpText(_button, inline ? ArchiveMediaBadges.Append(MeowChan.Desktop.Commands.ReaderShortcutHelp.PlayHint(), badges, "\n")
            : badges.Length > 0 ? badges : null);
    }

    // The frame follows the drawn picture: the wide-screen reservation until one is known, then its aspect. The row remembers it, so a
    // preview that was scrolled out (pixels released) or a recycled container keeps the geometry and the list does not jump again.
    private void SetFrame(bool large, double? aspect)
    {
        _preview.Aspect = _threadStripPreview || _slot.SquareSize > 0 ? null : aspect;
        if (_threadStripPreview) aspect = ThreadStripPreviewAspect;
        if (_slot.Large == large && _slot.Aspect == aspect) return;
        _slot.Large = large; _slot.Aspect = aspect;
        if (_slot.SquareSize > 0) return;
        // MediaFramePanel is nested in AttachmentColumn. Invalidation of the child
        // alone does not make every Avalonia panel remeasure its parent on all
        // backends, so a late header aspect must invalidate the block itself too.
        _slot.InvalidateMeasure();
        _column.InvalidateMeasure();
        _column.InvalidateArrange();
        InvalidateMeasure();
    }

    private bool _windowVisible;

    private void RefreshViewport()
    {
        if (!_windowVisible || VisualRoot == null || !IsEffectivelyVisible || Bounds.Width <= 0 || Bounds.Height <= 0)
        { SetViewportVisible(false); return; }
        ScrollViewer? scroll = this.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault();
        Point? position = scroll == null ? null : this.TranslatePoint(default, scroll);
        if (scroll != null && position != null)
            SetViewportVisible(new Rect(position.Value, Bounds.Size).Intersects(new Rect(scroll.Bounds.Size)));
    }

    private void SetViewportVisible(bool visible)
    {
        if (_visible == visible) return;
        _visible = visible;
        if (visible)
        {
            // A compact row was fully labeled when it was bound; only relabel when its displayed state or language changed.
            if (NeedsCompactLabelUpdate(DataContext as ArchiveAttachmentRow))
                UpdateLabel();
            OpenActions.Start(LoadAsync, "reader.preview.load");
        }
        else
        {
            Reset();
            // R10: out of view (scrolled away, another tab, a hidden reader) a video pauses, or is released on a native surface.
            _inlineVideo?.ApplyViewport(intersects: false, fullyVisible: false);
        }
    }

    private void RefreshThreadListPreview()
    {
        Reset();
        UpdateLabel();
        if (_visible) OpenActions.Start(LoadAsync, "reader.preview.scale");
    }

    private async Task LoadAsync()
    {
        if (!_visible || !IsEffectivelyVisible || _bitmap != null || DataContext is not ArchiveAttachmentRow row) return;
        var loadList = row.LoadListPreview;
        var loadSized = row.Compact ? row.LoadSized : null;
        var cached = row.Compact && loadList == null ? row.TryGetCachedSized : null;
        if (loadList == null && loadSized == null && row.LoadThumbnail == null && cached == null) return;
        if (GetLoadingSuspended(this))
        {
            Interlocked.Increment(ref LoadsSkippedWhileSuspended);
            PerformanceDiagnostics.Record("gallery.thumbnail", "suppressed");
            return;
        }
        if (_loading != null)
        {
            // The old data context/viewport can have canceled a native operation that has not
            // returned yet. Remember one demand; do not relinquish its ownership early.
            if (_loading.IsCancellationRequested) _reloadAfterDrain = true;
            return;
        }
        _reloadAfterDrain = false;
        int edge = loadList != null || loadSized != null || cached != null
            ? (int)Math.Ceiling(GetValue(ThreadListPreviewSizeProperty) * (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1)) : 0;
        if (cached?.Invoke(edge, edge) is { } hit)
        {
            ScrollWorkProbe.Count(ScrollWorkProbe.Phase.ThumbnailCacheHit);
            PresentBitmap(hit);
            return;
        }
        if (loadList == null && loadSized == null && row.LoadThumbnail == null) return;
        ClearPreviewStatus();
        // The compact slot already shows its loading placeholder; a text line would force a second text layout after Arrange.
        if (!row.Compact) _status.Text = Texts.T("archive.loadingThumbnail");
        int request = _request;
        using CancellationTokenSource loading = new();
        _loading = loading;
        Task<Bitmap?>? pending = null;
        Task? list = null;
        long loadId = PerformanceDiagnostics.NextId();
        using var measurement = PerformanceDiagnostics.Measure("gallery.thumbnail.load", loadId);
        bool Current() => request == _request && !loading.IsCancellationRequested && _visible && IsEffectivelyVisible
            && ReferenceEquals(DataContext, row) && !GetLoadingSuspended(this);

        void PresentBitmap(Bitmap? bitmap)
        {
            if (bitmap != null && !TryShow(bitmap))
            {
                MediaTileThumbnails.Release(bitmap);
                bitmap = null;
            }
            _missing = _inTrash = false;
            // A compact row only needs a relabel when its shown attachment, integrity, error state or language changed.
            if (NeedsCompactLabelUpdate(row))
                UpdateLabel();
            // A reserved size this picture agrees with stays exact (no fractional move); only a different picture changes the frame.
            if (bitmap != null && ReaderPreviewReservation.Settle(row.KnownAspect, bitmap.PixelSize.Width, bitmap.PixelSize.Height) is { } aspect)
            { row.KnownAspect = aspect; SetFrame(row.LargePreview, aspect); }
            _bitmap = bitmap;
            _localPreviewEntry = row.DisplayEntry;
            if (LocalPreviewPolicy.Get(this) != null) RefreshLocalPreview();
            _image.Source = bitmap;
            _image.IsVisible = bitmap != null;
            if (bitmap != null && WantsEnlarged) OpenActions.Start(EnlargeAsync, "reader.preview.enlarge");
            if (bitmap != null && row.Compact)
            {
                _status.IsVisible = false;
                _retry.IsVisible = false;
                return;
            }
            bool video = !row.IsPreviewOnly && MeowChan.Gallery.SavedMediaTypes.Classify(row.Shown.OriginalFileName ?? string.Empty)
                == MeowChan.Gallery.SavedMediaKind.Video;
            _status.IsVisible = bitmap == null && !(video && row.IsDifferentSavedVersion && InlineVideoOffered);
            _status.Text = Texts.T(video ? "reader.video" : "archive.inlineUnsupported");
            if (_status.IsVisible && video && row.RetryMediaRead != null) ShowRetry();
        }

        try
        {
            using (ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.ThumbnailRequest))
            {
                if (loadList != null || loadSized != null)
                {
                    if (loadList != null) list = loadList(edge, edge, Current, PresentBitmap, loading.Token);
                    else pending = loadSized!(edge, edge, loading.Token);
                }
                else pending = row.LoadThumbnail!(loading.Token);
            }
            if (list != null)
            {
                await list.WaitAsync(LoadTimeout, loading.Token);
                return;
            }
            Bitmap? bitmap = await pending!.WaitAsync(LoadTimeout, loading.Token);
            if (Current()) PresentBitmap(bitmap);
            else if (bitmap != null) MediaTileThumbnails.Release(bitmap);
        }
        catch (OperationCanceledException) when (loading.IsCancellationRequested)
        {
            PerformanceDiagnostics.Record("gallery.thumbnail", "canceled", loadId);
            if (list != null) await DrainListPreviewAsync(list);
            else if (pending != null) await DisposeLateAsync(pending);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            loading.Cancel();
            if (request == _request && _visible && ReferenceEquals(DataContext, row))
            {
                // A file that is gone is a safety fact the badges show (a failure to decode is not).
                _inTrash = exception is ArchiveAttachmentNotSavedException { Key: "mediaTrash.inTrash" };
                _missing = !_inTrash && ArchiveMediaBadges.IsMissingFile(exception);
                UpdateLabel();
                // Report the timeout now; draining a noncancelable codec can take longer.
                _status.Text = exception switch
                {
                    OperationCanceledException or TimeoutException => Texts.T("archive.previewLoadFailed"),
                    ArchiveAttachmentNotSavedException => exception.Message,
                    _ when _missing && row.RetryMediaRead != null => Texts.T("archive.notSaved"),
                    _ => Texts.T("archive.previewLoadFailedDetail", exception.Message)
                };
                _status.IsVisible = true;
                if (row.RetryMediaRead != null && (exception is not ArchiveAttachmentNotSavedException
                    || exception is ArchiveAttachmentNotSavedException { Key: "archive.previewMediaReadFailed" })) ShowRetry();
            }
            if (list != null) await DrainListPreviewAsync(list);
            else if (pending != null) await DisposeLateAsync(pending);
        }
        finally
        {
            if (ReferenceEquals(_loading, loading)) _loading = null;
            if (_reloadAfterDrain && _visible && !GetLoadingSuspended(this))
                OpenActions.Start(LoadAsync, "reader.preview.reload");
        }
    }

    private static async Task DrainListPreviewAsync(Task pending)
    {
        try { await pending; }
        catch (Exception) { } // The view already reports the timeout.
    }

    private static async Task DisposeLateAsync(Task<Bitmap?> pending)
    {
        try { if (await pending is { } late) MediaTileThumbnails.Release(late); }
        catch (Exception) { } // The visible request already reports the original failure/cancellation.
    }

    private void CancelPendingLoad()
    {
        if (_loading == null || _loading.IsCancellationRequested) return;
        ++_request;
        _reloadAfterDrain = true;
        _loading.Cancel();
    }

    private void Reset()
    {
        ++_request;
        CancelPendingLoad();
        _image.Source = null; _image.IsVisible = false;
        if (_localPreview is { } preview)
        {
            preview.PictureExposureChanged -= OnLocalExposureChanged;
            preview.Dispose();
            _localPreview = null;
            _preview.PictureHost = null;
        }
        _localPreviewEntry = null;
        CancelEnlarging(); ++_enlargeRequest;
        if (_enlarged != null) ReleaseShown(_enlarged); _enlarged = null; _enlargedWidth = 0;
        if (_bitmap != null) ReleaseShown(_bitmap); _bitmap = null;
        if (LocalPreviewPolicy.Get(this) != null) _inlineVideo?.SetLocalPreviewExposure(false);
        GetValue(HoverEnlargeProperty)?.Leave(this);
        ClearPreviewStatus();
    }

    private static bool TryShow(Bitmap bitmap) => PreviewPixelBudget.Shared.TryShow(bitmap, PreviewOwner.ReaderInline,
        direct: PreviewPixelBudget.IsDirect(bitmap));

    private static void ReleaseShown(Bitmap bitmap)
    {
        PreviewPixelBudget.Shared.Withdraw(bitmap, PreviewOwner.ReaderInline);
        MediaTileThumbnails.Release(bitmap);
    }

    private void ClearPreviewStatus()
    {
        if (_missing || _inTrash) { _missing = _inTrash = false; UpdateLabel(); }
        _status.Text = string.Empty;
        _status.IsVisible = true;
        _retry.IsVisible = false;
    }

    private void ShowRetry()
    {
        _retry.Content = Texts.T("action.retry");
        _retry.IsVisible = true;
    }
}

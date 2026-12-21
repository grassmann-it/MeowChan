using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.Desktop;

/// <summary>
/// The rules of the reader's media sidebar (R8) that need no window: when it is shown, which medium of the focused post it presents,
/// what it announces and how large it decodes. <see cref="ReaderMediaSidebar"/> is the view; <c>ArchivePage.MediaSidebar</c> drives it.
/// </summary>
internal static partial class ReaderMediaSidebarRules
{
    /// <summary>
    /// While ↑/↓ is held the sidebar follows at most once per this many milliseconds (the first change shows at once). A pacing
    /// constant of the decode path, not a user limit.
    /// </summary>
    internal const int FollowIntervalMs = 120;
    /// <summary>The screen reader hears the medium only after the selection rested this long (polite live region).</summary>
    internal const int AnnounceDelayMs = 300;
    /// <summary>A medium that is not ready after this long shows its placeholder (a warm cache answers well before).</summary>
    internal const int PlaceholderDelayMs = 100;
    /// <summary>The posts keep at least this width beside the sidebar.</summary>
    internal const double PostsMinimumWidth = ReaderDisplayPreferences.ContentWidthMinimum;
    internal const double SplitterWidth = PanelResizeGrip.DockGap;
    internal const double MaximumReaderWidthFraction = 0.55;
    private const double WidthHysteresis = 32;

    /// <summary>
    /// D33: <see cref="SplitterWidth"/> already carries <see cref="PanelResizeGrip.DockGap"/> (8 DIP gutter on each side of the
    /// centered 2 DIP handle), so neither view adds extra track margins around the splitter.
    /// </summary>
    internal const double ArchiveViewGap = 0;

    /// <summary>
    /// Switched on for this view: the large reader shows the sidebar when it is on (Large reader only or Always), the archive view only
    /// with Always.
    /// </summary>
    internal static bool IsOn(ReaderMediaPreferences media, bool largeReader) => media.Sidebar && (largeReader || media.SidebarAlways);

    /// <summary>
    /// The text key of the frame while no post is shown in it (RD-03, RD-04): a thread or a view still being read says so, a thread whose
    /// view has no post says that, and only a reader that has posts but none selected asks for a selection.
    /// </summary>
    internal static string EmptyTextKey(bool loading, bool noPosts) =>
        loading ? "reader.sidebar.loading" : noPosts ? "reader.sidebar.noPosts" : "reader.sidebar.empty";

    /// <summary>Whether a single click on an image in the sidebar is explicitly configured to open the gallery.</summary>
    internal static bool OpensGalleryOnPictureClick(ReaderInlineVideoOptions options) =>
        options.Mode == ReaderMediaClickMode.Gallery;

    /// <summary>
    /// Shown when switched on for this view (<see cref="IsOn"/>) and the host's width allows the sidebar.
    /// </summary>
    internal static bool IsShown(ReaderMediaPreferences media, bool largeReader, bool collapsedByWidth) =>
        IsOn(media, largeReader) && !collapsedByWidth;

    internal static bool IsShown(ReaderMediaPreferences media, bool largeReader, double readerWidth) =>
        IsShown(media, largeReader, IsCollapsedByWidth(media, readerWidth, gaps: Gaps(largeReader)));

    internal static double Gaps(bool largeReader) => largeReader ? 0 : 2 * ArchiveViewGap;

    /// <summary>
    /// The sidebar switch (View option, Primary+Shift+M and × in the sidebar) acts on the view it is used in: in the large reader it
    /// turns the sidebar on or off (the archive-view choice is kept for the next time it is on); in the archive view it chooses between
    /// Always (on, also here) and Large reader only, so hiding it beside the posts never takes it from the large reader.
    /// </summary>
    internal static ReaderMediaPreferences Toggled(ReaderMediaPreferences media, bool largeReader)
    {
        if (largeReader) return media with { Sidebar = !media.Sidebar };
        return IsOn(media, largeReader: false) ? media with { SidebarAlways = false } : media with { Sidebar = true, SidebarAlways = true };
    }

    /// <summary>The threshold with hysteresis, bounded by the combined minimum width of posts, sidebar and splitter.</summary>
    internal static double MinimumReaderWidth(ReaderMediaPreferences media, bool? currentlyCollapsed = null, double gaps = 0)
    {
        double minimum = HardMinimumReaderWidth(media, gaps);
        int configuredMinimum = Math.Clamp(media.SidebarMinimumReaderWidth, ReaderDisplayPreferences.MediaSidebarReaderWidthMinimum,
            ReaderDisplayPreferences.MediaSidebarReaderWidthMaximum);
        double nominal = Math.Max(minimum, Math.Min(configuredMinimum, ClampWidth(media.SidebarWidth) / MaximumReaderWidthFraction));
        bool? currentlyOnSide = currentlyCollapsed.HasValue ? !currentlyCollapsed.Value : null;
        return AdaptiveMediaDockRules.SideWidthThreshold(nominal, minimum, currentlyOnSide);
    }

    internal static double HardMinimumReaderWidth(ReaderMediaPreferences media, double gaps = 0) =>
        media.ContentMinimumWidth + SplitterWidth + gaps + ReaderDisplayPreferences.MediaSidebarWidthMinimum;

    internal static AdaptiveMediaDockPlan ResolveDock(
        ReaderMediaPreferences media,
        bool largeReader,
        double readerWidth,
        double availableHeight,
        double? dragBottomHeight = null,
        bool? currentlyCollapsedByWidth = null,
        bool? currentlyAtBottom = null)
    {
        double gaps = Gaps(largeReader);
        double hardMinWidth = HardMinimumReaderWidth(media, gaps);
        double nominalWidth = MinimumReaderWidth(media, currentlyCollapsed: null, gaps);
        bool? currentlyOnSide = currentlyCollapsedByWidth.HasValue ? !currentlyCollapsedByWidth.Value : null;
        return AdaptiveMediaDockRules.Resolve(
            panelEnabled: IsOn(media, largeReader),
            placement: media.SidebarPlacement,
            hostWidth: readerWidth,
            nominalSideWidth: nominalWidth,
            hardMinimumSideWidth: hardMinWidth,
            availableHeight: availableHeight,
            desiredBottomHeight: dragBottomHeight ?? AdaptiveMediaDockRules.PreferredHeight(media.SidebarDockHeight,
                media.SidebarDockHeightManual, availableHeight, media.MediaDockAutoHeightPercent),
            currentlyOnSide: currentlyOnSide,
            currentlyAtBottom: currentlyAtBottom);
    }

    /// <summary>Resolves automatic collapse from the full host width, retaining the current decision inside the band.</summary>
    internal static bool IsCollapsedByWidth(ReaderMediaPreferences media, double readerWidth, bool? currentlyCollapsed = null, double gaps = 0)
    {
        if (!double.IsFinite(readerWidth) || readerWidth <= 0) return currentlyCollapsed ?? false;
        return readerWidth < MinimumReaderWidth(media, currentlyCollapsed, gaps);
    }

    /// <summary>A dragged width as the setting stores it: whole pixels within the setting's bounds.</summary>
    internal static int ClampWidth(double width) => double.IsFinite(width)
        ? (int)Math.Clamp(Math.Round(width), ReaderDisplayPreferences.MediaSidebarWidthMinimum, ReaderDisplayPreferences.MediaSidebarWidthMaximum)
        : ReaderDisplayPreferences.MediaSidebarWidthDefault;

    /// <summary>The width the sidebar gets in a reader this wide: the setting, but never so wide that the posts drop below their minimum
    /// (<paramref name="gaps"/>: the room the archive view keeps beside the splitter).</summary>
    internal static double EffectiveWidth(int configured, double readerWidth, double gaps = 0, double postsMinimumWidth = PostsMinimumWidth) =>
        Math.Min(ClampWidth(configured), MaximumWidth(readerWidth, gaps, postsMinimumWidth));

    internal static double MaximumWidth(double readerWidth, double gaps, double postsMinimumWidth)
    {
        if (!double.IsFinite(readerWidth) || readerWidth <= 0) return ReaderDisplayPreferences.MediaSidebarWidthMaximum;
        double room = readerWidth - SplitterWidth - Math.Max(0, gaps) - postsMinimumWidth;
        return Math.Clamp(room, ReaderDisplayPreferences.MediaSidebarWidthMinimum, ReaderDisplayPreferences.MediaSidebarWidthMaximum);
    }

    /// <summary>
    /// Warms the cache for the neighbouring media: each is resolved and handed to <paramref name="warm"/>. Only the shown medium may
    /// report an error, so a neighbour that cannot be resolved or warmed is skipped without a word (it is simply not ready early);
    /// cancellation still ends the whole run.
    /// </summary>
    internal static async Task PreloadNeighboursAsync<T>(IEnumerable<Func<CancellationToken, Task<T?>>?> neighbours,
        Func<T, CancellationToken, Task> warm, CancellationToken token) where T : class
    {
        foreach (Func<CancellationToken, Task<T?>>? resolve in neighbours)
        {
            token.ThrowIfCancellationRequested();
            if (resolve == null) continue;
            try
            {
                if (await resolve(token) is { } entry) await warm(entry, token);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error) { Serilog.Log.Debug(error, "A media sidebar neighbour could not be preloaded"); }
        }
    }

    /// <summary>The shown medium of a post with <paramref name="count"/> attachments: the index kept within them, 0 without any.</summary>
    internal static int ClampIndex(int index, int count) => count <= 0 ? 0 : Math.Clamp(index, 0, count - 1);

    /// <summary>One step through the post's media; no wrap-around (the keys do nothing at the ends).</summary>
    internal static int Step(int index, int count, int delta) => ClampIndex(ClampIndex(index, count) + Math.Sign(delta), count);

    internal static bool CanStep(int index, int count, int delta) => count > 1 && Step(index, count, delta) != ClampIndex(index, count);

    /// <summary>
    /// The sidebar's file metadata line: "No. 75 · 1745622964284451.mp4 · 880 KiB". Parts that are unknown are left out.
    /// </summary>
    internal static string HeaderText(string postLine, string fileName, string detail) =>
        string.Join(" · ", new[] { postLine, fileName, detail }.Where(part => !string.IsNullOrWhiteSpace(part)));

    /// <summary>"cat.jpg, 1.2 MiB": the file name and, when the capture knows it, the size (binary units).</summary>
    internal static string FileText(CapturedAttachmentText attachment)
    {
        string name = attachment.Name;
        return attachment.Size is > 0 and long size ? (name.Length > 0 ? name + ", " : string.Empty) + SizeText.Format(size) : name;
    }

    /// <summary>The live-region and region name: "Media of post No. 124, 2 of 3, cat.jpg, 1.2 MiB".</summary>
    internal static string RegionText(string postId, int index, int count, CapturedAttachmentText attachment) =>
        Texts.T("reader.sidebar.region", postId, ClampIndex(index, count) + 1, count, FileText(attachment));

    /// <summary>The decode target in physical pixels for a frame of this logical size (DPI-aware, never below one pixel).</summary>
    internal static (double Width, double Height) PhysicalTarget(Size frame, double scaling)
    {
        double scale = double.IsFinite(scaling) && scaling > 0 ? scaling : 1;
        return (Math.Max(1, Math.Ceiling(frame.Width * scale)), Math.Max(1, Math.Ceiling(frame.Height * scale)));
    }

    /// <summary>
    /// Whether a shown picture of <paramref name="shown"/> pixels is still sharp enough for a frame needing <paramref name="needed"/>:
    /// a little smaller is fine (one decode per real resize, not per pixel of a drag); a picture whose source is smaller never asks again.
    /// </summary>
    internal static bool NeedsLargerDecode(PixelSize shown, (double Width, double Height) needed, PixelSize? source)
    {
        if (shown.Width <= 0 || shown.Height <= 0) return true;
        if (source is { } original && shown.Width >= original.Width && shown.Height >= original.Height) return false;
        return shown.Width < needed.Width * 0.9 && shown.Height < needed.Height * 0.9;
    }

    /// <summary>
    /// The largest logical size the picture is drawn at, from the gallery's fit limit: unlimited (fills the frame) unless the gallery
    /// limits enlarging, then the source size times that percentage, as the gallery's Fit does.
    /// </summary>
    internal static double MaximumDisplay(int sourcePixels, GalleryFitPreferences fit) => fit.Limit && sourcePixels > 0
        ? sourcePixels * GalleryFitPreferences.ClampPercent(fit.MaxUpscalePercent) / 100.0 : double.PositiveInfinity;
}

/// <summary>The file facts of one attachment as the sidebar shows them (testable without a capture).</summary>
internal readonly record struct CapturedAttachmentText(string Name, long? Size)
{
    internal static CapturedAttachmentText Of(ArchiveAttachmentRow row) =>
        new(row.Attachment.OriginalFileName ?? row.Attachment.MediaId ?? string.Empty, row.Attachment.ExpectedSize);
}

/// <summary>
/// "Follow the selection, but not on every key repeat": the first change after a quiet moment is shown at once, later ones within
/// <see cref="ReaderMediaSidebarRules.FollowIntervalMs"/> wait for the next tick, and only the latest of them is shown then.
/// Times are in milliseconds of any monotonic clock.
/// </summary>
internal sealed class ReaderMediaFollowThrottle
{
    private readonly long _interval;
    private long _last;
    private bool _shownOnce;

    internal ReaderMediaFollowThrottle(long intervalMs = ReaderMediaSidebarRules.FollowIntervalMs) => _interval = Math.Max(0, intervalMs);

    /// <summary>A change waits for <see cref="Tick"/>.</summary>
    internal bool Pending { get; private set; }

    /// <summary>A new selection: true when it may be shown now, false when it waits (then the caller schedules a tick).</summary>
    internal bool Request(long nowMs)
    {
        if (!_shownOnce || nowMs - _last >= _interval)
        {
            _shownOnce = true;
            _last = nowMs;
            Pending = false;
            return true;
        }
        Pending = true;
        return false;
    }

    /// <summary>A change that should wait for the next tick in any case (a selection that was only cleared).</summary>
    internal void MarkPending() => Pending = true;

    /// <summary>The scheduled tick: true when a waiting change should be shown now.</summary>
    internal bool Tick(long nowMs)
    {
        if (!Pending) return false;
        Pending = false;
        _shownOnce = true;
        _last = nowMs;
        return true;
    }

    /// <summary>Milliseconds until a waiting change may be shown.</summary>
    internal long Remaining(long nowMs) => Math.Max(1, _interval - (nowMs - _last));

    internal void Reset()
    {
        Pending = false;
        _shownOnce = false;
    }
}

/// <summary>
/// The reader's media sidebar (R8): the focused post's media large and at full height beside the posts, with its file line, the
/// thumbnail strip for a post with several media, the favourite star and "Open in gallery". A passive view: <c>ArchivePage</c> tells it what to show and
/// owns the decode, the lease and the timers. It holds at most one bitmap and gives it back through the release it was handed with it.
/// Theme tokens only; the picture frame has the accent edge of <see cref="ReaderFocusedMedia.CreateFrameEdge"/>, as the enlarged card.
/// </summary>
internal sealed partial class ReaderMediaSidebar : Border
{
    private readonly TextBlock _heading = new() { Name = "ReaderMediaSidebarHeading", Classes = { "workspace-panel-title" }, MinWidth = 64,
        VerticalAlignment = VerticalAlignment.Center, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly MediaPositionPill _positionPill = new("ReaderMediaSidebarThreadPosition", announce: false);
    private readonly MediaInfoBar _infoBar;
    private readonly StackPanel _info = new() { Name = "ReaderMediaSidebarInfo", Spacing = 8 };
    private GalleryEntry? _savedVersionInfo;
    private Action<GalleryEntry>? _selectSavedVersion;
    private ComboBox? _savedVersionSelector;
    private bool _savedVersionMismatch;
    private GalleryVideoPlayer? _factPlayer;
    private int _videoFactRevision;
    private GalleryVideoPlayer? _readingTrackDimensions;
    private TimeSpan? _videoDuration;
    private (int Width, int Height)? _videoSize;
    private string? _location, _author, _posted, _provenance, _hash;
    private long? _savedBytes, _sourceBytes;
    private MediaProviderSizeHint? _sourceHint;
    private bool _historical;
    private bool _previewOnly;
    private readonly TextBlock _provenanceNote = new() { Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap };
    private GalleryTagPanelPosition? _threadPosition;
    private Action? _cancelTagEditor;
    private Control? _tagEditorAnchor;
    private string _postLine = string.Empty, _fileName = string.Empty, _detail = string.Empty;
    // The media canvas (E0): the letterbox around a picture is the canvas, not the page behind it.
    private readonly Grid _frame = new() { ClipToBounds = true };
    private readonly VideoFrame? _videoFrame;
    private readonly bool _frameOnly, _stageSurfaceOnly;
    private readonly Image _image = new() { Stretch = Stretch.Uniform, IsVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly SidebarGifPlayback _gif;
    private readonly Border _placeholder = new() { IsHitTestVisible = false };
    private readonly TextBlock _status = new TextBlock
    {
        TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    }.MetaText();
    private readonly Border _statusPill = new()
    {
        Name = "ReaderMediaSidebarStatusPill",
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(WorkspaceMetrics.SectionInset),
        IsHitTestVisible = false, IsVisible = false
    };
    private readonly WorkspaceEmptyState _emptyState = new()
    {
        Name = "ReaderMediaSidebarEmptyState", IconRole = "image", IsVisible = false
    };
    private readonly Button _emptyAction = new() { Name = "ReaderMediaSidebarEmptyAction", HorizontalAlignment = HorizontalAlignment.Center, IsVisible = false };
    private string? _shownEmptyKey, _shownEmptyTitleKey;
    private bool _showingEmptySelection;
    private bool HasStatus => _status.IsVisible || _emptyState.IsVisible && !_showingEmptySelection;
    // Centred on the frame, which is centred on the picture; its size follows the picture that is shown (VideoPlayMark).
    private readonly VideoPlayMarkView _play = new() { Name = "ReaderMediaSidebarPlay", IsVisible = false };
    // The shared media badges over exactly the shown picture. The sidebar keeps its own play button (MediaPlayMarkMode.External) and draws no
    // favorite badge because the decision block supplies the favorite state and control.
    private readonly MediaBadgeView _badges = new() { Name = "ReaderMediaSidebarBadges", Options = MediaBadgeOptions.Sidebar };
    private bool _badgesOn;
    private MediaBadgeKind _pictureKind;
    private readonly Border _edge = ReaderFocusedMedia.CreateFrameEdge();
    // R10: the row under the picture for an inline video's transport, error line and live region (empty unless a video plays here).
    private readonly Panel _videoRow = new() { Name = "ReaderMediaSidebarVideoRow", IsVisible = false };
    // The card (Tom, 15.11.2026): the medium with, inside the same edge, the strip of a post with several files and the video's controls.
    // The medium fills what the rows below it leave; nothing under the card keeps space, so a host can make it flush with a neighbour card.
    private readonly Grid _card = new() { Name = "ReaderMediaSidebarCard", RowDefinitions = new RowDefinitions("*,Auto,Auto") };
    private readonly MediaCompactHeader _header;
    // Polite live region: the page sets its text once the selection rested (AnnounceDelayMs).
    private readonly TextBlock _live = new() { Name = "ReaderMediaSidebarLive", Classes = { "workspace-meta" }, Opacity = 0, IsHitTestVisible = false, Height = 0 };
    private readonly GalleryDecisionRow _decision;
    private readonly TextBlock _decisionError = new()
    {
        Name = "ReaderMediaSidebarDecisionError", Classes = { "workspace-error" }, TextWrapping = TextWrapping.Wrap, IsVisible = false,
        [!MarginProperty] = new DynamicResourceExtension("Workspace.Inset.MediaDecisionError")
    };
    private readonly Button _editTags = new() { Name = "ReaderMediaSidebarEditTags" };
    private readonly Button? _rateAndTag;
    private Func<bool>? _favoriteAvailable;
    private Func<bool>? _isFavorite;
    private Func<string?>? _favoriteError;
    private Func<FavoriteStarHold>? _favoriteHold;
    private Func<bool>? _ratingAvailable;
    private Func<int?>? _readRating;
    private Func<int?, Task>? _writeRating;
    private IReadOnlyList<string>? _tags;
    private string? _tagsBlocked;
    private string? _decisionFailure;
    private readonly HashSet<(string Medium, string? Post)> _pendingWrites = new();
    private (string Medium, string? Post) DecisionTarget => (_mediumKey ?? _fileName, _mediumKey == null ? _postLine : null);
    private event Action? DecisionTargetChanged;
    private string? _mediumKey;
    private int _mediumRevision;
    private bool? _imageVerified = true;
    private bool _verifiedWithoutPicture;
    private GalleryEntry? _verifiedImage;
    private readonly Dictionary<IPointer, int> _decisionPresses = new();
    // R11: shared horizontal filmstrip of all files of the post (single tab stop, ← → move, virtualized thumbnail decode, video play badge).
    private PostMediaFilmstrip? _strip;
    private readonly TextBlock _stripCounter = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap }.MetaText();
    private readonly Grid _stripRow = new() { Name = "ReaderMediaSidebarStripRow", ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, IsVisible = false };
    private PreviewOwner _pixelOwner = PreviewOwner.ReaderSidebar;
    private Bitmap? _bitmap;
    private Action<Bitmap>? _release;

    // The texts and the toggle command of the host: the reader's sidebar says "post", the Media page's panel says "medium" (same view, other words).
    /// <summary>The key of the accessible region name and the Media page panel's empty header.</summary>
    internal string TitleKey { get; set; } = "reader.sidebar.title";
    internal bool ShowPanelHeading { get; init; }
    internal string EmptyTitleKey { get; init; } = "emptyState.readerSidebar.title";
    /// <summary>The key of the text shown while nothing is selected.</summary>
    internal string EmptyKey { get; set; } = "reader.sidebar.empty";
    /// <summary>The optional UIX-15 action key of the themed empty state; null keeps the state without an action.</summary>
    internal string? EmptyActionKey { get; set; }
    /// <summary>Whether the host can currently perform the empty state's action.</summary>
    internal bool EmptyActionEnabled { get; set; } = true;

    internal void UseQuietEmptyState()
    {
        _emptyState.Classes.AddRange(["workspace-empty-icon-state", "workspace-empty-quiet"]);
    }

    /// <summary>Raised by the themed empty state's single action.</summary>
    internal event EventHandler? EmptyActionRequested;
    /// <summary>The key of the cross's name and tip.</summary>
    internal string CloseKey { get; set; } = "reader.sidebar.close";
    /// <summary>The command whose shortcut the cross's tip names; null for a host whose cross has no command.</summary>
    internal string? ToggleCommandId { get; set; } = "reader.sidebar.toggle";

    internal sealed record StripTarget(ResourceId Thread, string PostId, int Index, string AttachmentKey);

    // In the header row, icon only: the words are its tooltip and name.
    internal Button Open { get; } = new() { Name = "ReaderMediaSidebarOpen" };
    internal PanelCloseButton Close { get; } = new("ReaderMediaSidebarClose");

    /// <summary>The picture frame: its size is the decode target (smoke and page seam).</summary>
    internal Control Frame => _frame;
    /// <summary>The picture frame as a panel: an inline video (R10) puts its activator and player over the picture here.</summary>
    internal Panel FrameArea => _frame;
    /// <summary>The row under the picture for the inline video's transport (R10).</summary>
    internal Panel VideoRow => _videoRow;
    /// <summary>The card: the medium, the strip and the video's controls inside one edge (smoke seam for flush layouts).</summary>
    internal Control Card => _card;
    /// <summary>The header line above the card (post, file, size and its buttons).</summary>
    internal MediaCompactHeader HeaderRow => _header;
    internal void InsertLayoutLock(Control indicator) => _header.InsertLayoutLock(indicator);

    internal MediaPositionPill PositionPill => _positionPill;
    internal TextBlock Title => _heading;
    internal Func<Control, CancellationToken, Task>? OpenTagsAsync { get; set; }
    internal string DecisionKeyContext
    {
        set
        {
            _decision.KeyContext = _headerFavorite.KeyContext = value;
            SyncPlacementMenuContext();
        }
    }
    internal GalleryDecisionRow DecisionRow => _decision;
    /// <summary>Space above the header line, included in the vertical budget of the header and card.</summary>
    internal const double HeaderTopInset = WorkspaceMetrics.MediaFirstInset;
    /// <summary>The height of the primary header row, shared with workspace controls.</summary>
    internal const double HeaderLineHeight = 48;
    internal Image Picture => _image;
    internal void RemovePosterPlayMark() => _frame.Children.Remove(_play);

    internal bool IsMediaSurfaceSource(object? source, ReaderInlineVideoSlot? video) => source is Visual visual
        && (InBar(_image, visual) || _localPicture is not null && ReferenceEquals(visual, _frame)
            || InBar(_play, visual)
            || video is not null && InBar(video.Activator, visual)
            || _factPlayer is not null && InBar(_factPlayer, visual));

    internal bool IsShowingStalePicture => _bitmap != null && _image.IsEffectivelyVisible && PictureIsStale;

    internal bool IsCurrentMediaSurface(object? source, Point position, ReaderInlineVideoSlot? video)
    {
        if (source is not Visual visual) return false;
        if (_factPlayer is { } player && InBar(player, visual)) return video?.IsPlayerFor(player, _mediumKey) == true;
        return !PictureIsStale && PictureContains(position) && IsMediaSurfaceSource(source, video);
    }

    // The header and video offer can change before a decode replaces the picture.
    private bool PictureIsStale => IsDimmed || !string.Equals(Load.ShownKey, _mediumKey, StringComparison.Ordinal);

    private (IPointer Pointer, int ClickCount, int Revision, bool Presented, bool CanActivate)? _framePress;

    private void OnFramePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(_frame).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
        if (e.Handled || IsOverlaySource(e.Source) || InStageChrome(e.Source)
            || _dockStage && !PictureContains(e.GetPosition(this)) && _factPlayer == null)
        {
            // A consumed left press (including a Mac context click) cannot turn its release into playback.
            // It also starts no sequence of ordinary picture taps.
            _framePress = (e.Pointer, 0, _mediumRevision, false, false);
            return;
        }
        bool presented = !IsShowingStalePicture;
        // Avalonia can count a second tap at the same position after the medium under it has changed.
        bool crossesMedium = e.ClickCount % 2 == 0 && _framePress is { } previous
            && previous.Pointer.Type == e.Pointer.Type && previous.ClickCount + 1 == e.ClickCount
            && (!previous.Presented || previous.Revision != _mediumRevision);
        _framePress = (e.Pointer, e.ClickCount, _mediumRevision, presented, presented && !crossesMedium);
    }

    private bool IsCurrentFramePress(IPointer pointer) => _framePress is not { } press
        || press.Pointer == pointer && press.CanActivate && press.Revision == _mediumRevision;

    internal bool CanPlayFromFrame(IPointer pointer, string? key) =>
        key != null && key == _mediumKey && !IsShowingStalePicture && IsCurrentFramePress(pointer);

    internal string? DescribedMediumKey => _mediumKey;

    private bool PictureContains(Point position) => _bitmap != null && _image.IsEffectivelyVisible
        && this.TranslatePoint(position, _image) is { } point && new Rect(_image.Bounds.Size).Contains(point);

    internal Func<string, CancellationToken, Task>? BeforePreviewDecodeForTests { get; set; }
    internal Bitmap? Shown => _bitmap;
    internal PreviewOwner PixelOwner
    {
        get => _pixelOwner;
        init { _pixelOwner = value; if (_strip is { } strip) strip.PixelOwner = value; }
    }
    /// <summary>
    /// The load state of the picture (which load is the latest, which medium is shown and how large): the host asks it before it decodes, the view
    /// tells it what it shows, so the picture never flashes back to "Loading…" (<see cref="ReaderMediaSidebarLoadState"/>).
    /// </summary>
    internal ReaderMediaSidebarLoadState Load { get; } = new();
    internal string LiveText => _live.Text ?? string.Empty;
    internal string StatusText => (_emptyState.IsVisible ? _emptyState.Sentence?.Text : _status.IsVisible ? _status.Text : null) ?? string.Empty;
    internal bool IsDimmed => _image.Opacity < 1;

    /// <summary>Raised by a single click on the picture (the host toggles video playback or honours an explicit gallery setting).</summary>
    internal event EventHandler? PictureActivated;
    /// <summary>A double click on the picture: the gallery opens, whatever "Clicking a medium" is set to.</summary>
    internal event EventHandler? GalleryRequested;

    /// <summary>The strip is on screen (a post with several shown files).</summary>
    internal bool StripVisible => _stripRow.IsVisible;
    internal ListBox Strip => Filmstrip;
    internal PostMediaFilmstrip Filmstrip => _strip ??= CreateFilmstrip();
    /// <summary>The counter beside the strip ("2 of 4"); empty while the strip is hidden.</summary>
    internal string StripCounterText => _stripRow.IsVisible ? _stripCounter.Text ?? string.Empty : string.Empty;
    /// <summary>All files (0-based, within the post) in the horizontal filmstrip, in order.</summary>
    internal IReadOnlyList<int> StripIndexes => _strip?.AllIndexes ?? [];
    /// <summary>Indices currently inside the visible horizontal viewport plus preload (for virtualized thumbnail decode).</summary>
    internal IReadOnlyList<int> VisibleStripIndexes => _strip?.VisibleIndexes ?? [];
    /// <summary>The current file as the strip marks it (-1 without a strip).</summary>
    internal int StripCurrent => _stripRow.IsVisible ? _strip?.CurrentIndex ?? -1 : -1;
    /// <summary>Whether the thumbnail of this file already holds a picture.</summary>
    internal bool HasStripPicture(int index) => _strip?.HasPicture(index) == true;

    /// <summary>A thumbnail was chosen (click, Enter, Space or an arrow key): the file's index within the post.</summary>
    internal event EventHandler<int>? StripSelected;
    /// <summary>A thumbnail was opened by a double click (interaction audit 1.1.0): the page shows it and opens it in the gallery.</summary>
    internal event EventHandler<int>? StripActivated;
    /// <summary>The visible horizontal thumbnail window changed (scroll or resize).</summary>
    internal event EventHandler? StripViewportChanged;
    internal Func<StripTarget, bool>? StripTargetIsCurrent { get; set; }

    // The video row shows while one of its parts does. The strip's top margin supplies the 8 dip gap when both rows are visible.
    private void UpdateCardRows()
    {
        _videoRow.IsVisible = _videoRow.MinHeight > 0 || _videoRow.Children.Any(child => child.IsVisible);
        UpdateCardInsets();
        UpdateInfoLayout();
    }

    private void UpdateCardInsets()
    {
        if (_dockStage) return;
        _stripRow.Margin = Padding;
        _videoRow.Margin = new Thickness(Padding.Left, Padding.Top, Padding.Right, _stripRow.IsVisible ? 0 : Padding.Bottom);
    }

    private readonly MediaColorLabelEditor? _inlineColorLabelEditor;
    internal MediaColorLabelEditor? ColorLabelEditor =>
        _usesSectionPostDock ? StageBar?.DirectColorEditor : _inlineColorLabelEditor;

    internal ReaderMediaSidebar(bool keyboardActions = false, bool colorLabelActions = false, bool fitVideoFrame = false, bool frameOnly = false,
        bool stageFacts = false, bool bottomColorLabel = false, Button? rateAndTag = null, bool keepInlineEditor = false, bool stageSurfaceOnly = false)
    {
        _frameOnly = frameOnly;
        _stageSurfaceOnly = stageSurfaceOnly;
        _rateAndTag = rateAndTag;
        _stageFacts = stageFacts;
        _keepInlineEditor = keepInlineEditor;
        if (keepInlineEditor) _bottomRating.Spacing = WorkspaceMetrics.Space4;
        _bottomColorLabelOnly = bottomColorLabel && !colorLabelActions;
        _decision = new("ReaderMediaSidebarDecision", compact: true, favorite: false, sidebar: true, keyboardInSidebar: keyboardActions);
        _gif = new(_image, () => !PictureIsStale && IsPictureVisiblyExposed);
        Name = "ReaderMediaSidebar";
        this[!PaddingProperty] = new DynamicResourceExtension("Workspace.Inset.MediaCard");
        PropertyChanged += (_, change) =>
        {
            if (change.Property == PaddingProperty) UpdateCardInsets();
            if (change.Property == PaddingProperty || change.Property == BorderThicknessProperty) UpdateEmptyStateInset();
        };
        UpdateEmptyStateInset();
        this[!BackgroundProperty] = new DynamicResourceExtension("Workspace.Background");
        // E0: the media stands on the canvas behind it, not on the reader's surface (design language §3).
        _frame[!Panel.BackgroundProperty] = new DynamicResourceExtension("Workspace.Elevation.E0");
        _placeholder[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.LoadingPlaceholder");
        _placeholder[!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control");
        _statusPill.Child = _status;
        _play.VerticalAlignment = VerticalAlignment.Center;
        _image.SizeChanged += (_, e) =>
        {
            _play.Diameter = VideoPlayMark.Diameter(e.NewSize);
            UpdateBadges();
        };
        _frame.Margin = _edge.BorderThickness;
        _badges.VerticalAlignment = VerticalAlignment.Center;
        _edge.IsVisible = false;
        _frame.Children.Add(_placeholder);
        _frame.Children.Add(_image);
        _frame.Children.Add(_play);
        _frame.Children.Add(_badges);
        _frame.Children.Add(_statusPill);
        _emptyState.Children.Add(new TextBlock { Name = "ReaderMediaSidebarEmptyText", Classes = { WorkspaceEmptyState.TextClass } });
        _emptyAction.Click += (_, _) => EmptyActionRequested?.Invoke(this, EventArgs.Empty);
        _frame.AddHandler(PointerPressedEvent, OnFramePointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        _frame.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left || IsOverlaySource(e.Source) || InStageChrome(e.Source)
                || (_emptyState.IsVisible && _showingEmptySelection) || !IsCurrentFramePress(e.Pointer)
                || (_bitmap != null ? PictureIsStale : !HasStatus && !_frameOnly)) return;
            e.Handled = true;
            PictureActivated?.Invoke(this, EventArgs.Empty);
        };

        _frame.DoubleTapped += (_, e) =>
        {
            if (_dockStage || IsOverlaySource(e.Source) || !IsCurrentFramePress(e.Pointer) || (_bitmap != null ? PictureIsStale : !HasStatus)) return;
            e.Handled = true;
            GalleryRequested?.Invoke(this, EventArgs.Empty);
        };

        _frame.Children.CollectionChanged += (_, change) =>
        {
            if (_frameOnly && !_stageFacts) return;
            if (_factPlayer != null && change.OldItems?.Contains(_factPlayer) == true)
            {
                _factPlayer.ViewSurfaceChanged -= RefreshVideoSize;
                _factPlayer.DurationChanged -= RefreshVideoDuration;
                _factPlayer = null;
                if (OperatingSystem.IsWindows()) { PositionBars(); RevealBars(); }
            }
            if (change.NewItems?.OfType<GalleryVideoPlayer>().FirstOrDefault() is { } player)
            {
                _factPlayer = player;
                _videoFactRevision = _mediumRevision;
                player.ViewSurfaceChanged += RefreshVideoSize;
                player.DurationChanged += RefreshVideoDuration;
                if (OperatingSystem.IsWindows()) { PositionBars(); RevealBars(); }
            }
            RefreshStageSections();
        };
        _extraFacts.Children.Add(_provenanceNote);
        if (colorLabelActions || bottomColorLabel)
        {
            _inlineColorLabelEditor = new MediaColorLabelEditor();
            TrackDecisionPress(_inlineColorLabelEditor);
        }
        _decision.CanChange = () => !_readingMetadata && CanUseMediaActions;
        _headerFavorite.CanChange = () => !_readingMetadata;
        _infoBar = new MediaInfoBar(_decision, _editTags, OpenTagEditor, ShowAllTags, keyboardActions, ColorLabelEditor) { TagChipCreated = InstallTagMenu };
        AutomationProperties.SetLiveSetting(_decisionError, AutomationLiveSetting.Assertive);
        _headerFavorite.TargetSaving = () => _pendingWrites.Contains(DecisionTarget);
        _decision.RatingRequested += value =>
        {
            if (_writeRating is { } write)
                OpenActions.Start(() => WriteDecisionAsync(() => write(value), _ratingAvailable, announceRating: true), "media.rating.edit");
        };
        _decision.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!e.Handled && _decision.RouteStarKey(e)) e.Handled = true;
        }, RoutingStrategies.Tunnel);
        foreach (Button button in _infoBar.GetVisualDescendants().OfType<Button>().Append(_headerFavorite).Append(Open))
            TrackDecisionPress(button);
        AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonReleased
                || !_decisionPresses.Remove(e.Pointer, out int revision)
                || revision == _mediumRevision) return;
            // A recycled decision button would otherwise click with the new medium's callbacks.
            e.Handled = true;
            e.Pointer.Capture(null);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        DetachedFromVisualTree += (_, _) => { _decisionPresses.Clear(); InvalidateDecisionTarget(); };
        Open.PropertyChanged += (_, e) => { if (e.Property == IsEnabledProperty) UpdateFrameCursor(); };
        if (rateAndTag != null) TrackDecisionPress(rateAndTag);
        _header = new MediaCompactHeader(_heading, _positionPill, rateAndTag ?? (Control)_headerFavorite, InfoToggle,
            frameOnly ? null : Open, SettingsButton, Close, keyboardActions)
            { Name = "ReaderMediaSidebarHeaderRow", ShowsFileFacts = false };
        _header.ReserveCloseSpace(Close);
        if (stageFacts) _header.RemoveInfoAction(InfoToggle);
        if (!frameOnly && rateAndTag == null && !keepInlineEditor)
        {
            _header.InsertDecisionAction(_rateAndTagButton);
            AutomationProperties.SetAutomationId(_rateAndTagButton, _rateAndTagButton.Name);
            TrackDecisionPress(_rateAndTagButton);
            _rateAndTagButton.Click += (_, _) => OpenTagEditor(_rateAndTagButton);
        }
        foreach (Control control in new Control[] { _header, _heading, _header.Meta, _headerFavorite, InfoToggle, Open, SettingsButton,
            Close, _details, _decision, _decisionError, _infoBar, _card, _videoRow, _stripRow, _play, _badges })
            AutomationProperties.SetAutomationId(control, control.Name);
        AutomationProperties.SetAutomationId(_frame, "ReaderMediaSidebarFrame");
        AutomationProperties.SetAutomationId(_image, "ReaderMediaSidebarPicture");
        AutomationProperties.SetAutomationId(_status, "ReaderMediaSidebarStatus");

        if (fitVideoFrame)
        {
            _videoFrame = new VideoFrame { Child = _frame, Margin = _frame.Margin };
            _frame.Margin = default;
        }
        _card.Children.Add((Control?)_videoFrame ?? _frame);
        Grid.SetRow(_stripRow, 2);
        Grid.SetRow(_videoRow, 1); _card.Children.Add(_videoRow);
        Grid.SetRowSpan(_edge, 3); _edge.ZIndex = 1; _card.Children.Add(_edge);
        _stripRow.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) UpdateCardRows(); };
        _videoRow.Children.CollectionChanged += (_, e) =>
        {
            foreach (Control added in e.NewItems?.OfType<Control>() ?? Enumerable.Empty<Control>())
                added.PropertyChanged += (_, change) => { if (change.Property == IsVisibleProperty) UpdateCardRows(); };
            UpdateCardRows();
        };
        UpdateCardRows();
        Grid.SetRow(_card, 1);
        Grid.SetRow(_live, 1);
        _layout.Children.Add(_card);
        _layout.Children.Add(_live);
        // Centre in the content beneath the dock header, including the space reserved for media controls.
        Grid.SetRow(_emptyState, 1);
        Grid.SetRowSpan(_emptyState, _layout.RowDefinitions.Count - 1);
        _layout.Children.Add(_emptyState);
        Child = _layout;
        if (_stageSurfaceOnly) InitializeFactsFlyout();
        else if (!_frameOnly || _stageFacts) InitializeInfo();
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Continue);
        AutomationProperties.SetLiveSetting(_live, AutomationLiveSetting.Polite);
        AttachedToVisualTree += (_, _) => { Texts.Changed += OnLanguageChanged; Localize(); };
        DetachedFromVisualTree += (_, _) =>
        {
            _hideOverlay.Stop();
            Texts.Changed -= OnLanguageChanged;
            InvalidateTagEditor();
        };
        Localize();
        if (!_stageSurfaceOnly) ShowEmpty();
    }

    private void UpdateEmptyStateInset()
    {
        _emptyState.HostHorizontalInset = Padding.Left + Padding.Right + BorderThickness.Left + BorderThickness.Right;
        _emptyState.InvalidateMeasure();
    }

    internal void SetDockPictureHeight(double availableHeight, int heightPercent) =>
        ((Control?)_videoFrame ?? _frame).MaxHeight = availableHeight > 0
            ? availableHeight * heightPercent / 100
            : double.PositiveInfinity;

    internal void SetVideoFrameAspect(double? aspect, double reservedTransportHeight = 0)
    {
        if (_videoFrame == null) return;
        double transportHeight = !_dockStage && aspect.HasValue ? reservedTransportHeight : 0;
        if (_videoRow.MinHeight != transportHeight)
        {
            _videoRow.MinHeight = transportHeight;
            UpdateCardRows();
        }
        if (_videoFrame.Aspect == aspect) return;
        _videoFrame.Aspect = aspect;
        _stageTransport?.InvalidateMeasure();
        _image.HorizontalAlignment = aspect.HasValue ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        _image.VerticalAlignment = aspect.HasValue ? VerticalAlignment.Stretch : VerticalAlignment.Center;
        _videoFrame.InvalidateMeasure();
    }

    internal sealed class VideoFrame : Decorator
    {
        internal double? Aspect { get; set; }

        protected override Size MeasureOverride(Size availableSize)
        {
            if (Aspect is not { } ratio || Child == null || !double.IsFinite(availableSize.Width))
                return base.MeasureOverride(availableSize);
            Size field = InspectorPostMediaLayout.FitVideo(new Rect(availableSize), ratio).Size;
            Child.Measure(field);
            return field;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (Aspect is not { } ratio || Child == null) return base.ArrangeOverride(finalSize);
            Rect field = InspectorPostMediaLayout.FitVideo(new Rect(finalSize), ratio);
            Child.Arrange(new Rect(field.X, (finalSize.Height - field.Height) / 2, field.Width, field.Height));
            return finalSize;
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) Localize();
        else Avalonia.Threading.Dispatcher.UIThread.Post(Localize);
    }

    internal void Localize()
    {
        string title = Texts.T(TitleKey);
        AutomationProperties.SetName(this, title);
        AutomationProperties.SetName(_frame, title);
        if (_frameOnly && !_stageFacts)
        {
            LocalizeEmptyState();
            return;
        }
        RefreshFacts();
        RefreshSavedVersion();
        LocalizeInfo();
        _infoBar.Localize();
        RefreshTags();
        RefreshDecisions();
        SetThreadPosition(_threadPosition);
        if (_strip is { } strip) LocalizeFilmstrip(strip);
        string close = Texts.T(CloseKey);
        Close.Localize(close, ToggleCommandId == null ? close : CommandBindings.Tooltip(ToggleCommandId, null, close));
        LocalizeEmptyState();
    }

    private void LocalizeEmptyState()
    {
        if (!_emptyState.IsVisible || !_showingEmptySelection) return;
        string? action = EmptyActionKey == null || _emptyState.Classes.Contains("workspace-empty-quiet")
            ? null : Texts.T(EmptyActionKey);
        _emptyState.Show(Texts.T(_shownEmptyKey ?? EmptyKey), action == null ? null : _emptyAction,
            Texts.T(_shownEmptyTitleKey ?? EmptyTitleKey));
        _emptyAction.Content = action;
        _emptyAction.IsVisible = action != null;
        _emptyAction.IsEnabled = EmptyActionEnabled;
        AutomationProperties.SetName(_emptyAction, action ?? string.Empty);
    }

    internal void RefreshEmptyState() => LocalizeEmptyState();

    // Reader hosts retain their single-click/video affordance. The Media preview may opt into a hand for its double-click gallery
    // target; neither cursor option changes activation, and empty/text-only states never get a hand.
    private void UpdateFrameCursor() => _frame.Cursor = FrameClickable ? PointerCursors.Hand : null;

    private bool _singleClickActs;

    /// <summary>
    /// Set by the host: whether a single click on the picture does something (<see cref="PictureActivated"/> plays a video or opens the gallery by an
    /// explicit setting). Off by default: the contract is single click selects, double click opens the gallery.
    /// </summary>
    internal bool SingleClickActs
    {
        get => _singleClickActs;
        set { if (_singleClickActs == value) return; _singleClickActs = value; UpdateFrameCursor(); }
    }

    private bool _useGalleryCursor;

    /// <summary>
    /// The Media page opts into a hand for its double-click gallery target, without changing single-click activation.
    /// Reader hosts leave this off and keep their existing single-click/video cursor behavior.
    /// </summary>
    internal bool UseGalleryCursor
    {
        get => _useGalleryCursor;
        set { if (_useGalleryCursor == value) return; _useGalleryCursor = value; UpdateFrameCursor(); }
    }

    /// <summary>Whether the frame advertises an available activation (tests read it); only Media opts into the double-click affordance.</summary>
    internal bool FrameClickable => (SingleClickActs || UseGalleryCursor) && Open.IsEnabled
        && (_bitmap != null || HasStatus || _frameOnly);

    /// <summary>
    /// Updates the media header, staging it with the other facts when a metadata read is pending.
    /// </summary>
    internal void Describe(string postLine, string fileLine, string detailLine, bool canOpen,
        GalleryTagPanelPosition? threadPosition = null, long? savedBytes = null, string? mediumKey = null)
    {
        bool newMedium = _mediumKey != mediumKey || mediumKey == null && (_fileName != fileLine || _postLine != postLine);
        if (newMedium)
        {
            InvalidateDecisionTarget();
            _mediumKey = mediumKey;
            _verifiedWithoutPicture = false;
            InvalidateSectionTagTarget();
            _dockPosterAspect = null;
            _localPicturePublished = false;
            _localPicture?.Reset();
            _gif.Refresh();
            _videoSize = null;
            _videoDuration = null;
            SetSavedVersion(null);
        }
        bool sameIdentity = !newMedium && _postLine == postLine && _fileName == fileLine;
        if (!sameIdentity)
        {
            _decisionFailure = null;
            _tags = null;
            _tagsBlocked = null;
        }
        _postLine = postLine; _fileName = fileLine; _detail = detailLine;
        _savedBytes = savedBytes;
        if (!sameIdentity || _readingMetadata)
        {
            _location = _author = _posted = _provenance = _hash = null;
            _sourceBytes = null;
            _sourceHint = null;
            _historical = false;
            _previewOnly = false;
        }
        SetThreadPosition(threadPosition);
        RefreshFacts();
        Open.IsEnabled = canOpen;
        if (fileLine.Length == 0)
        {
            ClearMetadataLoad();
            RefreshFacts();
            ConfigureRating(null, null, null);
            ConfigureColorLabel(null, false, null, null);
        }
        RefreshTags();
        UpdateInfoLayout();
        AutomationProperties.SetName(_image, fileLine);
        _localPicture?.UpdateMediaName(fileLine);
        UpdateFrameCursor();
    }

    internal void SetThreadPosition(GalleryTagPanelPosition? position)
    {
        _threadPosition = position;
        if (_readingMetadata) return;
        _positionPill.Show(position);
        _positionPill.IsVisible = false;
        _header.InvalidateMeasure();
    }

    private void TrackDecisionPress(Button button)
    {
        button.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(button).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed)
                _decisionPresses[e.Pointer] = _mediumRevision;
        }, RoutingStrategies.Tunnel);
        button.PointerCaptureLost += (_, e) => _decisionPresses.Remove(e.Pointer);
    }

    private void OpenTagEditor(Control anchor) => OpenActions.Start(() => EditTagsAsync(anchor), "media.tags.edit");

    internal Task EditTagsAsync() => SideTagDockActive ? EditTagsAsync(null) : UsesTagFlyout ? EditTagsAsync(null)
        : _horizontalContentApplied || _bottomTagSlot.Content is QuickTagSurface ? EditTagsFromShortcutAsync()
        : EditTagsAsync(_details.IsVisible ? _infoBar.EditorAnchor : InfoToggle);

    internal Task EditTagsFromShortcutAsync()
    {
        if (SideTagDockActive) return EditTagsAsync(_tagDock!.Header.IsEffectivelyVisible ? _tagDock.Header : null);
        if (_tagDock != null && !_keepInlineEditor && _isBottomDock) return EditTagsAsync(null);
        // Closing the compact drawer parks its editor in the detached bottom panel.
        // A detached editor can still report visible, but cannot take keyboard focus.
        if (_bottomTagSlot.Content is QuickTagSurface { IsEffectivelyVisible: true } editor && editor.IsAttachedToVisualTree())
            editor.FocusField();
        else if (UsesTagFlyout || !_horizontalContentApplied)
            return EditTagsAsync(!UsesTagFlyout && (_mediaPostDock != null || _sectionLayout != null) ? _rateAndTagButton : null);
        else
        {
            _inlineFocusRequested = true;
            UpdateBottomTags();
        }
        return Task.CompletedTask;
    }

    private async Task EditTagsAsync(Control? origin, bool focusInline = true)
    {
        if (!IsEffectivelyVisible || !CanUseMediaActions || IsShowingStalePicture
            || StageBar != null && !IsPictureVisiblyExposed || _fileName.Length == 0
            || _tagDock != null && !CanExposeStageSections || _cancelTagEditor != null) return;
        if (StageBar?.FocusLabel != true && TryOpenHorizontalMediaTagDock(origin)) return;
        if (SideTagDockActive)
        {
            if (StageBar?.FocusLabel != true && TryOpenSideTagDock(origin, focusInline)) return;
            _tagDock!.SetExpanded(false);
            if (!UsesTagFlyout && origin?.IsEffectivelyVisible != true) origin = DockDragHeader ?? _header;
        }
        if (OpenTagsAsync is not { } openTags) return;
        using CancellationTokenSource request = new();
        Action cancel = request.Cancel;
        _cancelTagEditor = cancel;
        int revision = _mediumRevision;
        bool Current() => revision == _mediumRevision && !request.IsCancellationRequested && IsEffectivelyVisible && CanUseMediaActions
            && !IsShowingStalePicture && (StageBar == null || IsPictureVisiblyExposed)
            && (_tagDock == null || CanExposeStageSections);
        Control anchor = origin ?? _infoBar.EditorAnchor;
        Visual[] anchorPath = [];
        void OnAnchorVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
        {
            if (change.Property == IsVisibleProperty && change.NewValue is false && ReferenceEquals(_cancelTagEditor, cancel))
                InvalidateTagEditor();
        }
        void OnAnchorDetached(object? sender, VisualTreeAttachmentEventArgs args)
        {
            if (ReferenceEquals(_cancelTagEditor, cancel)) InvalidateTagEditor();
        }
        try
        {
            if (!await VerifyImageActionAsync(request.Token) || !Current()) return;
            while (_readingMetadata)
            {
                Task pending = MetadataTask;
                await pending.WaitAsync(request.Token);
                if (!Current() || _readingMetadata && ReferenceEquals(pending, MetadataTask)) return;
            }
            if (origin == null && !_details.IsVisible)
            {
                RevealBars();
                TopLevel.GetTopLevel(this)?.UpdateLayout();
            }
            if (origin == null)
            {
                if (UsesTagFlyout) anchor = _rateAndTag is { IsEffectivelyVisible: true } custom ? custom
                    : _rateAndTagButton.IsEffectivelyVisible ? _rateAndTagButton : InfoToggle;
                anchor.BringIntoView();
                TopLevel.GetTopLevel(this)?.UpdateLayout();
            }
            if (ReferenceEquals(anchor, _rateAndTagButton))
                anchor = StageBar?.ActionAnchor(MediaStageSlot.Rate, anchor) ?? anchor;
            if (!Current() || !anchor.IsEffectivelyVisible) return;
            // Tagging's side edit button is hidden when the bottom dock takes over.
            if (!UsesTagFlyout && DockDragHeader is { IsEffectivelyVisible: true } header) anchor = header;
            _tagEditorAnchor = anchor;
            anchor.Classes.Set("dock-stage-active", _mediaPostDock != null || _sectionLayout != null);
            anchorPath = anchor.GetSelfAndVisualAncestors().ToArray();
            foreach (Visual visual in anchorPath) visual.PropertyChanged += OnAnchorVisibilityChanged;
            anchor.DetachedFromVisualTree += OnAnchorDetached;
            await openTags(anchor, request.Token);
            // Blocked editors can be opened synchronously by the host.
            if (ReferenceEquals(_cancelTagEditor, cancel) && QuickTagPopover.Current is { } popover && ReferenceEquals(popover.Anchor, anchor))
                await popover.Result;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            anchor.DetachedFromVisualTree -= OnAnchorDetached;
            anchor.Classes.Remove("dock-stage-active");
            foreach (Visual visual in anchorPath) visual.PropertyChanged -= OnAnchorVisibilityChanged;
            // A light-dismiss can close the popover before the same interaction opens the gallery.
            // A write that is still waiting must also lose its permission when the editor closes.
            request.Cancel();
            if (ReferenceEquals(_cancelTagEditor, cancel))
            {
                _cancelTagEditor = null;
                _tagEditorAnchor = null;
                if (_adaptiveDock != null && this.IsAttachedToVisualTree()) PositionBars();
                UpdateInfoLayout();
            }
        }
    }

    internal int DecisionTargetRevision => _mediumRevision;

    // A post or attachment revision can change even when its decoded picture is reusable.
    internal void InvalidateDecisionTarget()
    {
        FactsFlyout.Hide();
        _mediumRevision++;
        InvalidateSectionTagTarget();
        StageBar?.PresentRating(null, null);
        _header.SetStageCommands(null, null);
        ClearBottomTagEditor();
        _bottomTagSubject = null;
        _bottomTagServices = null;
        _tagDockPlanWritable = false;
        _bottomHandlers = new();
        _bottomPostNumber = null;
        CancelBottomVideoRead();
        _bottomVideoEntry = null;
        CancelMetadataLoad();
        if (_bottomColorLabelOnly) ConfigureColorLabel(null, false, null, null);
        _inlineColorLabelEditor?.InvalidateTarget(preserveAppearance: _readingMetadata);
        var stageEditor = StageBar?.DirectColorEditor;
        var sectionEditor = _sectionBar?.DirectColorEditor;
        stageEditor?.InvalidateTarget(preserveAppearance: _readingMetadata);
        if (sectionEditor != null && !ReferenceEquals(sectionEditor, stageEditor))
            sectionEditor.InvalidateTarget(preserveAppearance: _readingMetadata);
        DecisionTargetChanged?.Invoke();
        _decisionFailure = null;
        InvalidateTagEditor();
    }

    internal bool InvalidateTagEditor()
    {
        if (_cancelTagEditor is not { } cancel) return false;
        _cancelTagEditor = null;
        var anchor = _tagEditorAnchor;
        _tagEditorAnchor = null;
        cancel();
        if (QuickTagPopover.Current is { } popover && ReferenceEquals(popover.Anchor, anchor))
            popover.Close(QuickTagPopoverCloseReason.Stale);
        if (_cancelTagEditor == null)
        {
            if (_adaptiveDock != null && this.IsAttachedToVisualTree()) PositionBars();
            UpdateInfoLayout();
        }
        return true;
    }

    /// <summary>The text of the header line now (smokes and tests read it); the plain title while nothing is known.</summary>
    internal string HeaderLine
    {
        get
        {
            string text = ReaderMediaSidebarRules.HeaderText(_postLine, _fileName, _savedBytes is long bytes ? SizeText.Format(bytes) + " " + _detail : _detail);
            return text.Length > 0 ? text : Texts.T(TitleKey);
        }
    }

    private void RefreshFacts()
    {
        RefreshStageSections();
        if (_readingMetadata || _presentingMetadata) return;
        _heading.Text = !_dockStageHeader && _postLine.Length > 0 ? _postLine : _fileName.Length > 0 ? _fileName : ShowPanelHeading ? Texts.T(TitleKey) : string.Empty;
        _heading.IsVisible = true;
        ToolTip.SetTip(_heading, _horizontalContentApplied ? null : _heading.Text);
        _header.Describe(_fileName, string.Empty, hasPostTitle: _postLine.Length > 0);
        RefreshStageHeaderExposure();
        RefreshAdditionalFacts();
    }

    private void RefreshStageHeaderExposure()
    {
        bool exposed = IsPictureVisiblyExposed && !IsShowingStalePicture && IsEffectivelyVisible;
        _header.SetStageContentExposed(exposed);
        PresentStageFactSummary(exposed);
        _mediaPostDock?.SetContentExposed(exposed);
        StageBar?.SetPositionExposed(exposed);
    }

    private string CurrentDimensions => _videoSize is { } video ? MediaFactGrid.FormatDimensions(video.Width, video.Height) : _detail;

    private void RefreshAdditionalFacts(bool openingFlyout = false)
    {
        PresentStageFactSummary(IsPictureVisiblyExposed && !IsShowingStalePicture && IsEffectivelyVisible);
        if (_stageSurfaceOnly && !openingFlyout && !FactsFlyout.IsOpen) return;
        _extraGrid.ClearFacts();
        string locationLabel = Texts.T("media.fact.location");
        if (!string.IsNullOrEmpty(_location) && _bottomHandlers.Location is { } location)
            _extraGrid.AddControl(locationLabel, BottomFactLink("ReaderMediaSidebarLocationLink", _location, location));
        else _extraGrid.Add(locationLabel, _location, "ReaderMediaSidebarFactLocation");
        AddBottomPostFact();
        _extraGrid.Add(Texts.T("media.fact.author"), _author, "ReaderMediaSidebarFactAuthor");
        _extraGrid.Add(Texts.T("media.fact.posted"), _posted, "ReaderMediaSidebarFactPosted");
        _extraGrid.Add(Texts.T("media.fact.file"), _fileName, "ReaderMediaSidebarFactFile", fileName: true);
        _extraGrid.Add(Texts.T("media.fact.dimensions"), CurrentDimensions, "ReaderMediaSidebarFactDimensions");
        if (_videoDuration is { } duration)
            _extraGrid.Add(Texts.T("media.fact.duration"), GalleryVideoPlayer.FormatVideoTime((long)duration.TotalMilliseconds));
        if (_savedBytes is long saved && _sourceBytes is long source && saved != source)
        {
            _extraGrid.Add(Texts.T("media.fact.saved"), SizeText.Format(saved));
            _extraGrid.Add(Texts.T("media.fact.source"), SizeText.Format(source));
        }
        else if ((_savedBytes ?? _sourceBytes) is long bytes)
            _extraGrid.Add(Texts.T("archive.size"), SizeText.Format(bytes), "ReaderMediaSidebarFactSize");
        if (_sourceHint is { } hint)
            _extraGrid.Add(Texts.T("media.fact.sourceHint"), Texts.T("media.fact.sizeHint", hint.RawValue, hint.UnitLabel, hint.Precision));
        if (_hash is { Length: > 0 } hash) AddBottomHash(hash);
        _provenanceNote.Text = string.Join(Environment.NewLine, new[] { _provenance, _historical ? Texts.T("gallery.viewer8") : null }
            .Where(text => !string.IsNullOrEmpty(text)));
        _provenanceNote.IsVisible = _provenanceNote.Text.Length > 0;
    }

    private void RefreshVideoSize()
    {
        if (_videoFactRevision != _mediumRevision || _videoSize.HasValue || _factPlayer is not { } player ||
            player.SourceSize == null || ReferenceEquals(_readingTrackDimensions, player)) return;
        _readingTrackDimensions = player;
        int revision = _mediumRevision;
        OpenActions.Start(() => ReadVideoSizeAsync(player, revision), "media.sidebar.info");
    }

    private async Task ReadVideoSizeAsync(GalleryVideoPlayer player, int revision)
    {
        try
        {
            if (await player.ReadTrackDimensionsAsync() is not { } size ||
                revision != _mediumRevision || !ReferenceEquals(_factPlayer, player)) return;
            _videoSize = size;
            _sectionLayout?.InvalidateMeasure();
            RefreshFacts();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Serilog.Log.Debug(error, "Could not read the sidebar video's track dimensions");
        }
        finally
        {
            if (ReferenceEquals(_readingTrackDimensions, player)) _readingTrackDimensions = null;
        }
    }

    private void RefreshVideoDuration(TimeSpan? duration)
    {
        if (_videoFactRevision != _mediumRevision || duration == null || _videoDuration == duration) return;
        _videoDuration = duration;
        RefreshVideoSize();
        RefreshFacts();
    }

    internal void SetSourceLocation(string location)
    {
        if (_location == location) return;
        _location = location;
        RefreshFacts();
    }

    internal void SetSourceFacts(string location, string? author, string? posted, long? savedBytes, long? sourceBytes,
        MediaProviderSizeHint? sourceHint, string? provenance = null, bool historical = false, string? hash = null, bool previewOnly = false)
    {
        _location = location;
        _author = author;
        _posted = posted;
        _savedBytes = savedBytes;
        _sourceBytes = sourceBytes;
        _sourceHint = sourceHint;
        _provenance = provenance;
        _historical = historical;
        _previewOnly = previewOnly;
        _hash = hash;
        RefreshFacts();
        UpdateBadges();
    }

    internal void SetSavedVersion(GalleryEntry? entry, Action<GalleryEntry>? select = null, bool differentVersion = false)
    {
        _savedVersionInfo = entry;
        _selectSavedVersion = select;
        _savedVersionMismatch = entry?.IsDifferentSavedVersion ?? differentVersion;
        RefreshSavedVersion();
    }

    private void RefreshSavedVersion()
    {
        _header.Integrity.Describe(_savedVersionMismatch);
        if (_savedVersionSelector != null) _info.Children.Remove(_savedVersionSelector);
        _savedVersionSelector = _selectSavedVersion == null ? null
            : SavedMediaVersionSelector.Create(_savedVersionInfo, _selectSavedVersion);
        if (_savedVersionSelector != null) _info.Children.Insert(0, _savedVersionSelector);
    }

    internal void ConfigureFavorite(ArchiveAttachmentRow? row)
    {
        if (row == null) { ConfigureFavorite(null, null, null); return; }
        var (available, marked, toggle, error) = ArchiveFavoriteButton.Callbacks(row);
        ConfigureFavorite(available, marked, toggle, error, () => row.FavoriteHold?.Invoke() ?? FavoriteStarHold.None);
    }

    internal Avalonia.Controls.Primitives.ToggleButton FavoriteButton => _headerFavorite;

    internal void ConfigureFavorite(Func<bool>? available, Func<bool>? marked, Func<Task>? toggle,
        Func<string?>? error = null, Func<FavoriteStarHold>? hold = null)
    {
        bool Exposed() => StageBar == null || IsPictureVisiblyExposed && !IsShowingStalePicture && IsEffectivelyVisible;
        _favoriteAvailable = available == null ? null : () => CanUseMediaActions && Exposed() && available();
        _isFavorite = marked == null ? null : () => Exposed() && marked();
        _favoriteError = error;
        _favoriteHold = hold;
        var canWrite = _favoriteAvailable;
        int revision = _mediumRevision;
        _headerFavorite.Configure(canWrite, _isFavorite, () => WriteDecisionAsync(toggle,
            () => revision == _mediumRevision && (StageBar == null || IsPictureVisiblyExposed && !IsShowingStalePicture)
                && canWrite?.Invoke() == true), error, hold);
        RefreshFavorite();
    }

    internal void ConfigureColorLabel(Func<bool>? available, bool known, string? color, Func<string?, Task>? write)
    {
        if (_bottomColorLabelOnly) _configureBottomColorLabel = available == null ? null : Present;
        Present();

        void Present()
        {
            Func<bool>? allowed = (!_bottomColorLabelOnly || _horizontalContentApplied || SideTagDockActive) && available != null
                ? () => !_readingMetadata && CanUseMediaActions && available() : null;
            ColorLabelEditor?.Configure(allowed, known, color, write, () => VerifyImageActionAsync());
        }
    }

    private int _stageRatingRevision = -1;

    internal void ConfigureRating(Func<bool>? available, Func<int?>? read, Func<int?, Task>? write, bool readFailed = false)
    {
        _stageRatingRevision = _mediumRevision;
        _ratingReadFailed = readFailed;
        _ratingAvailable = available == null ? null : () => !_readingMetadata && CanUseMediaActions && available();
        _readRating = read;
        _writeRating = write;
        RefreshDecisions();
    }

    internal Func<Control, string, ContextMenuBuilder?>? BuildTagMenu { get; set; }

    // A chip that returns to the tree (the line re-measures, the expansion reopens) gets its menu again.
    private void InstallTagMenu(Button chip, string tag) => chip.AttachedToVisualTree += (_, _) => ContextMenuHost.Install(chip,
        () => BuildTagMenu?.Invoke(chip, tag) ?? OwnTagChipMenu.IdentityActions(chip, tag, null, null));

    internal void SetTags(IReadOnlyList<string>? names, string? blocked)
    {
        _sectionTagPresentationRevision = _mediumRevision;
        if (string.Equals(_tagsBlocked, blocked, StringComparison.Ordinal)
            && (ReferenceEquals(_tags, names) || _tags != null && names != null && _tags.SequenceEqual(names)))
        {
            RefreshStageSections();
            return;
        }
        if (_tags != null && names != null && !_tags.SequenceEqual(names)
            && (_sections == null || CanExposeStageSections))
        {
            string announcement = ReaderMediaSidebarRules.HeaderText(_postLine, Texts.T("tags.media.buttonCount", names.Count),
                string.Join(", ", names));
            if (_sections != null) _sectionTagAnnouncement = announcement;
            _live.Text = announcement;
        }
        _tags = names;
        _tagsBlocked = blocked;
        RefreshTags();
    }

    private void RefreshTags()
    {
        RefreshStageSections();
        if (_readingMetadata || _presentingMetadata) return;
        PresentTagLine();
        UpdateExpansion();
        UpdateBottomTags();
    }

    private bool _tagLineProtected;

    private void PresentTagLine()
    {
        bool protectedTags = _tagLineProtected = _tagDock != null ? IsStageSectionProtected : _keepInlineEditor && !IsPictureVisiblyExposed;
        string? blocked = _imageVerified == false ? Texts.T("reader.sidebar.unavailable") : _tagsBlocked;
        bool canEdit = !protectedTags && CanUseMediaActions && OpenTagsAsync != null;
        if (protectedTags)
        {
            if (_live.Text == _sectionTagAnnouncement) _live.Text = null;
            if (_allTags.IsKeyboardFocusWithin || _infoBar.IsKeyboardFocusWithin) SettingsButton.Focus();
            _allTags.Children.Clear();
        }
        _infoBar.SetTags(protectedTags ? null : _tags, protectedTags ? null : blocked, canEdit);
        _rateAndTagButton.IsEnabled = canEdit;
        if (!UsesTagFlyout && (_expandedRows.IsVisible || _horizontalContentApplied)) PopulateExpandedTags();
    }

    internal void RefreshFavorite() { RefreshDecisions(); UpdateBadges(); }

    internal bool CanUseMediaActions => _imageVerified == true;

    internal void SetImageVerification(bool? verified, GalleryEntry? image = null)
    {
        _verifiedImage = image;
        if (verified == true && image?.Kind == SavedMediaKind.Video && _mediumKey is { } key)
            SetBottomVideoEntry(key, image);
        if (_imageVerified == verified) return;
        _imageVerified = verified;
        if (!CanUseMediaActions)
        {
            _verifiedWithoutPicture = false;
            _editTags.IsEnabled = false;
            _localPicture?.Reset();
            InvalidateTagEditor();
        }
        RefreshTags();
        RefreshDecisions();
    }

    internal Task<bool> VerifyImageActionAsync(CancellationToken token = default) =>
        VerifyTargetAsync(_verifiedImage, displayed: true, _mediumRevision, token);

    internal Func<CancellationToken, Task<bool>> CaptureImageActionGuard(GalleryEntry? target = null, bool displayed = true)
    {
        int revision = _mediumRevision;
        GalleryEntry? entry = target ?? _verifiedImage;
        return token => VerifyTargetAsync(entry, displayed, revision, token);
    }

    private async Task<bool> VerifyTargetAsync(GalleryEntry? entry, bool displayed, int revision, CancellationToken token)
    {
        bool Current() => revision == _mediumRevision && !token.IsCancellationRequested && IsEffectivelyVisible
            && (!displayed || CanUseMediaActions && (_verifiedImage == null || _verifiedImage.Asset == entry?.Asset));
        if (!Current()) return false;
        if (entry == null) return true;
        using CancellationTokenSource checking = CancellationTokenSource.CreateLinkedTokenSource(token);
        DecisionTargetChanged += checking.Cancel;
        try
        {
            await Task.Run(async () =>
            {
                await using var original = await GallerySidebarOriginal.OpenAsync(entry, checking.Token).ConfigureAwait(false);
            }, checking.Token);
            return Current();
        }
        catch (OperationCanceledException) when (checking.IsCancellationRequested) { return false; }
        catch (Exception error) when (error is System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException)
        {
            if (displayed && Current())
            {
                SetImageVerification(false);
                ShowUnavailable(Texts.T("reader.sidebar.unavailable"));
            }
            return false;
        }
        finally { DecisionTargetChanged -= checking.Cancel; }
    }

    private void RefreshDecisions()
    {
        RefreshStageHeaderExposure();
        if (_readingMetadata || _presentingMetadata) return;
        _inlineColorLabelEditor?.Refresh();
        var stageEditor = StageBar?.DirectColorEditor;
        var sectionEditor = _sectionBar?.DirectColorEditor;
        stageEditor?.Refresh();
        if (sectionEditor != null && !ReferenceEquals(sectionEditor, stageEditor))
            sectionEditor.Refresh();
        var favorite = ArchiveFavoriteButton.ReadState(_favoriteAvailable, _isFavorite, _favoriteError);
        bool canRate = !_pendingWrites.Contains(DecisionTarget) && _ratingAvailable?.Invoke() == true;
        GalleryDecisionView updated = new(1, favorite.Marked ? GalleryDecisionCoverage.All : GalleryDecisionCoverage.None,
            _readRating?.Invoke(), false, canRate || _imageVerified == null && _readRating != null && !_ratingReadFailed)
            { ShowUnavailableNotice = _ratingReadFailed };
        if (_decision.View.Available && updated.Available && _decision.View != updated)
            Announce(GalleryDecisionText.Summary(updated));
        _decision.Show(updated, favorite.Available);
        PresentStageRating(updated.Rating, canRate);
        _headerFavorite.Refresh();
        UpdateBadges();
        if (!favorite.Available && _favoriteHold != null)
        {
            ToolTip.SetTip(FavoriteButton, ArchiveFavoriteButton.HoldText(_favoriteHold()));
            ToolTip.SetShowOnDisabled(FavoriteButton, true);
        }
        string? error = _decisionFailure ?? favorite.Error;
        _decisionError.Text = error;
        _decisionError.IsVisible = !string.IsNullOrEmpty(error);
        if (_decisionError.IsVisible) RevealBars();
    }

    private void PresentStageRating(int? rating, bool canRate)
    {
        if (StageBar is not { } bar || bar[MediaStageSlot.Rating] == null) return;
        int revision = _mediumRevision;
        bool Current() => revision == _mediumRevision && revision == _stageRatingRevision && IsEffectivelyVisible
            && IsPictureVisiblyExposed && !IsShowingStalePicture && !_readingMetadata && CanUseMediaActions;
        Func<int?, Task>? write = _writeRating;
        Func<bool>? available = _ratingAvailable;
        bar.PresentRating(Current() ? rating : null, canRate && Current() && write != null && available != null
            ? value => WriteDecisionAsync(() => write(value), () => Current() && available(), announceRating: true)
            : null, revision);
    }

    private async Task WriteDecisionAsync(Func<Task>? write, Func<bool>? available, bool announceRating = false)
    {
        var target = DecisionTarget;
        if (_readingMetadata || write == null || available?.Invoke() != true || !_pendingWrites.Add(target)) return;
        int revision = _mediumRevision;
        int? previousRating = _decision.View.Rating;
        _decisionFailure = null;
        try
        {
            RefreshDecisions();
            if (!await VerifyImageActionAsync() || _readingMetadata || revision != _mediumRevision || !available()) return;
            await write();
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (_mediumRevision == revision) _decisionFailure = error.Message;
            return;
        }
        finally
        {
            _pendingWrites.Remove(target);
            RefreshDecisions();
        }
        if (announceRating && revision == _mediumRevision && _decision.View.Rating != previousRating)
            Announce(GalleryDecisionText.Rating(_decision.View));
    }

    /// <summary>The badges of the shown picture (smokes read it).</summary>
    internal MediaBadgeView Badges => _badges;

    private void UpdateBadges()
    {
        if (_dockStage || !_badgesOn || !_image.IsVisible || _headBar.IsVisible) { _badges.Clear(); return; }
        // No Favorite here: the header's star toggle shows and changes the favourite, a second filled star on the picture only duplicated it.
        _badges.Apply(new MediaBadgeState(Rating: _decision.View.Rating, Kind: _previewOnly ? MediaBadgeKind.Image : _pictureKind, PreviewOnly: _previewOnly), _image.Bounds.Size);
    }

    internal void SetDetail(string detailLine)
    {
        _detail = detailLine;
        RefreshFacts();
    }

    /// <summary>
    /// Shows a decoded picture; the previous one is given back in the same step (a larger decode of the same medium swaps in place, nothing in between).
    /// <paramref name="release"/> gives this one back later. <paramref name="mediumKey"/> names the medium (<see cref="Load"/>: shown again, it is not
    /// decoded again while this picture still covers the frame); <paramref name="source"/> is its source size when known.
    /// </summary>
    internal void ShowPicture(Bitmap bitmap, Action<Bitmap> release, bool playable, double maximumWidth, double maximumHeight,
        string? mediumKey = null, PixelSize? source = null, GalleryEntry? gif = null)
    {
        _verifiedWithoutPicture = false;
        ClearPicture(answered: true, refreshSections: false);
        PreviewPixelBudget.Shared.TryShow(bitmap, PixelOwner, primary: true, direct: PreviewPixelBudget.IsDirect(bitmap));
        _bitmap = bitmap;
        _release = release;
        _localPicturePublished = true;
        _image.Source = bitmap;
        SetPictureLimits(maximumWidth, maximumHeight, playable ? null : source ?? bitmap.PixelSize);
        _image.Opacity = 1;
        _image.IsVisible = true;
        _edge.IsVisible = !_dockStage;
        _play.IsVisible = playable;
        _placeholder.IsVisible = false;
        _status.IsVisible = false;
        _statusPill.IsVisible = false;
        _emptyState.IsVisible = false;
        _badgesOn = true;
        _pictureKind = gif != null ? MediaBadgeKind.Gif : playable ? MediaBadgeKind.Video : MediaBadgeKind.Image;
        UpdateBadges();
        UpdateFrameCursor();
        Load.Showed(mediumKey, bitmap.PixelSize, source);
        RefreshStageSections();
        RefreshDecisions();
        if (_dockStage && _videoFrame?.Aspect != null && DockPosterAspect == null && bitmap.PixelSize.Height > 0)
        {
            double aspect = (double)bitmap.PixelSize.Width / bitmap.PixelSize.Height;
            _dockPosterAspect = (mediumKey, aspect);
            SetVideoFrameAspect(aspect);
        }
        _sectionLayout?.InvalidateMeasure();
        _stageInfo?.InvalidateArrange();
        RefreshStageFocus();
        if (_horizontalContentApplied) _bottomColumns.InvalidateMeasure();
        if (gif != null)
        {
            PixelSize viewport = bitmap.PixelSize;
            _gif.Show(bitmap, async token => await GifFrameDecoder.OpenAsync(gif, token, viewport));
        }
        UpdateInfoLayout();
    }

    private void SetPictureLimits(double maximumWidth, double maximumHeight, PixelSize? original)
    {
        // A responsive dock may stretch an intermediate decode while the larger one is loading.
        // Its final size is bounded by the original, independently of gallery zoom preferences.
        _image.MaxWidth = _dockStage ? original?.Width ?? double.PositiveInfinity : maximumWidth;
        _image.MaxHeight = _dockStage ? original?.Height ?? double.PositiveInfinity : maximumHeight;
    }

    /// <summary>The largest logical size of the shown picture again (the gallery's fit limit changed while the picture itself still fits).</summary>
    internal void LimitPicture(double maximumWidth, double maximumHeight)
    {
        if (_bitmap == null) return;
        SetPictureLimits(maximumWidth, maximumHeight,
            _pictureKind == MediaBadgeKind.Video ? null : Load.ShownSource ?? _bitmap.PixelSize);
        UpdateInfoLayout();
    }

    /// <summary>
    /// A medium that is not ready after <see cref="ReaderMediaSidebarRules.PlaceholderDelayMs"/>, as <see cref="ReaderMediaSidebarLoadState.LoadingLook"/>
    /// decided: the previous picture dims under the text, or the placeholder carries it; <see cref="ReaderMediaLoadingLook.Keep"/> changes nothing.
    /// </summary>
    internal void ShowLoading(ReaderMediaLoadingLook look, string text)
    {
        if (look == ReaderMediaLoadingLook.DimPrevious && _bitmap != null) Dim(text);
        else if (look != ReaderMediaLoadingLook.Keep) SetPlaceholder(text, answered: false, "clock");
    }

    /// <summary>The placeholder with a short text (loading, cannot be shown); the previous picture is given back.</summary>
    internal void ShowPlaceholder(string text) => SetPlaceholder(text, answered: true, "clock");

    internal void ShowUnavailable(string text) => SetPlaceholder(text, answered: true, "image", error: true, verifiedUnavailable: CanUseMediaActions);

    private void SetPlaceholder(string text, bool answered, string iconRole, bool error = false, bool verifiedUnavailable = false)
    {
        _verifiedWithoutPicture = verifiedUnavailable;
        ClearPicture(answered);
        _image.IsVisible = false;
        _image.Opacity = 1; // a dimmed trace of an earlier medium never comes back
        _edge.IsVisible = false;
        _play.IsVisible = false;
        _placeholder.IsVisible = true;
        _showingEmptySelection = false;
        _emptyState.IsHitTestVisible = false;
        _emptyState.IsVisible = text.Length > 0;
        if (_emptyState.IsVisible)
        {
            _emptyState.Title = null;
            _emptyState.IconRole = iconRole;
            _emptyState.IsError = error;
            _emptyState.Show(text);
        }
        SetStatusOverlay(string.Empty, overImage: false);
        _badgesOn = false;
        UpdateInfoLayout();
        UpdateFrameCursor();
    }

    private void SetStatusOverlay(string text, bool overImage)
    {
        bool visible = text.Length > 0;
        _status.Text = text;
        _status.IsVisible = visible;
        _statusPill.IsVisible = visible;
        if (overImage && visible)
        {
            // Keep dimmed loading captions legible (>= 4.5:1) over both light and dark pictures in every theme.
            _statusPill[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.MediaOverlayScrim");
            _statusPill[!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.MediaOverlayBorder");
            _statusPill[!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control");
            _statusPill.BorderThickness = new Thickness(1);
            _statusPill.Padding = new Thickness(WorkspaceMetrics.Space12, WorkspaceMetrics.Space4);
            _status[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.OnMediaOverlayScrim");
        }
        else
        {
            _statusPill.Background = Brushes.Transparent;
            _statusPill.BorderBrush = null;
            _statusPill.BorderThickness = new Thickness(0);
            _statusPill.Padding = new Thickness(0);
            _status.ClearValue(TextBlock.ForegroundProperty);
        }
    }

    /// <summary>
    /// A post without (shown) media, or with its media hidden: a final text, so the frame is empty with the reason (Tom, 16.11.2026: the previous
    /// post's picture dimmed under "No. … has no media" read as that post's medium). The previous picture is given back; only a medium that is
    /// still loading keeps it dimmed (<see cref="ShowLoading"/>).
    /// </summary>
    internal void ShowNoMedia(string text) => SetPlaceholder(text, answered: true, "image");

    /// <summary>
    /// A medium that is still loading: the last picture stays, half transparent, under the text, so stepping to another medium does not make the
    /// column flash. Without a previous picture the placeholder carries the text. Never for a final text (<see cref="ShowNoMedia"/>, <see cref="ShowPlaceholder"/>).
    /// </summary>
    internal void Dim(string text)
    {
        _verifiedWithoutPicture = false;
        _localPicture?.Reset();
        _emptyState.IsVisible = false;
        _play.IsVisible = false;
        _edge.IsVisible = false;
        _badgesOn = false;
        UpdateBadges();
        if (_bitmap != null)
        {
            _image.Opacity = 0.5;
            _placeholder.IsVisible = false;
        }
        else
        {
            SetPlaceholder(text, answered: false, "clock");
            return;
        }
        SetStatusOverlay(text, overImage: true);
        UpdateFrameCursor();
        UpdateInfoLayout();
        Load.Dimmed();
        RefreshStageSections();
        RefreshStageHeaderExposure();
        StageBar?.PresentRating(null, null);
        RefreshStageFocus();
        _gif.Refresh();
    }

    /// <summary>Clears the media and shows the host's localized empty state.</summary>
    internal void ShowEmpty(string? sentenceKey = null, string? titleKey = null)
    {
        ClearMediaSelection();
        _shownEmptyKey = sentenceKey;
        _shownEmptyTitleKey = titleKey;
        _showingEmptySelection = true;
        _emptyState.IsHitTestVisible = true;
        _emptyState.IconRole = "image";
        _emptyState.IsError = false;
        _emptyState.IsVisible = true;
        LocalizeEmptyState();
    }

    internal void ClearMediaSelection()
    {
        ShowPlaceholder(string.Empty);
        ClearStrip();
        DescribeMediaHeader(null);
        Describe(string.Empty, string.Empty, string.Empty, false);
        ConfigureFavorite(null);
    }

    /// <summary>
    /// The thread (or its view) is still being read, so no post is known yet (RD-04): the header and the strip of the previous post go, the
    /// previous picture stays, dimmed, under the text, so a thread switch does not flash the empty frame; without a picture the placeholder carries the text.
    /// </summary>
    internal void ShowThreadLoading(string text)
    {
        ClearStrip();
        Describe(string.Empty, string.Empty, string.Empty, false);
        ConfigureFavorite(null);
        if (_bitmap != null) Dim(text);
        else ShowPlaceholder(text);
        _heading.IsVisible = false;
    }

    // ---- the thumbnail strip (shared PostMediaFilmstrip) -----------------------------------------------------------------------

    private PostMediaFilmstrip CreateFilmstrip()
    {
        PostMediaFilmstrip strip = new()
        {
            Name = "ReaderMediaSidebarStrip", TileNamePrefix = "ReaderMediaSidebarThumbnail", PixelOwner = _pixelOwner
        };
        strip.TargetIsCurrent = tag => tag is not StripTarget target || StripTargetIsCurrent?.Invoke(target) != false;
        strip.ItemSelected += (_, index) => StripSelected?.Invoke(this, index);
        strip.CurrentActivated += (_, index) => StripActivated?.Invoke(this, index);
        strip.ItemDoubleClicked += (_, index) => StripActivated?.Invoke(this, index);
        strip.ViewportWindowChanged += (_, _) => StripViewportChanged?.Invoke(this, EventArgs.Empty);
        LocalizeFilmstrip(strip);
        _stripRow.Children.Add(strip);
        Grid.SetColumn(_stripCounter, 1);
        // Keep the position for the strip's accessible name and tooltip.
        _stripCounter.IsVisible = false;
        _stripRow.Children.Add(_stripCounter);
        _card.Children.Add(_stripRow);
        return strip;
    }

    private static void LocalizeFilmstrip(PostMediaFilmstrip strip)
    {
        string name = Texts.T("reader.sidebar.strip");
        AutomationProperties.SetName(strip, name);
        ToolTip.SetTip(strip, name);
    }

    /// <summary>
    /// Shows the horizontal filmstrip for a post with <paramref name="count"/> files (including the first), marking <paramref name="current"/>.
    /// Returns true when the thumbnails were laid out anew (another post) so the caller can decode the visible thumbnails in
    /// <see cref="VisibleStripIndexes"/>. One file or none hides the strip.
    /// </summary>
    internal bool ShowStrip(int count, int current, int limit, Func<int, string> nameOf, bool samePost,
        Func<int, StripTarget>? targetOf = null, Func<int, bool>? isVideoOf = null)
    {
        _ = limit;
        // r93: a stage with the shared bar has no filmstrip (‹ › step through the files instead).
        if (_stageBar != null || !ReaderMediaMultiRules.ShowsStrip(count)) { ClearStrip(); return false; }
        current = ReaderMediaSidebarRules.ClampIndex(current, count);
        bool wasVisible = _stripRow.IsVisible;
        bool rebuilt = Filmstrip.Show(count, current, nameOf, samePost,
            tagOf: targetOf == null ? null : index => targetOf(index),
            isVideoOf: isVideoOf,
            labelOf: index => ReaderMediaMultiRules.ItemName(index, count, nameOf(index)));
        _stripCounter.Text = ReaderMediaMultiRules.CounterText(current, count);
        _stripRow.IsVisible = true;
        return rebuilt || !wasVisible;
    }

    /// <summary>The picture of one thumbnail; given back at once when that file is outside the visible window or the strip is hidden.</summary>
    internal void SetStripPicture(int index, Bitmap bitmap, Action<Bitmap> release, LocalPreviewIdentity? identity = null)
    {
        if (!_stripRow.IsVisible || _strip is not { } strip)
        {
            release(bitmap);
            return;
        }
        strip.SetPicture(index, bitmap, release, identity);
    }

    /// <summary>Hides the strip and gives every thumbnail back.</summary>
    internal void ClearStrip()
    {
        _strip?.Clear();
        _stripRow.IsVisible = false;
        _stripCounter.Text = string.Empty;
    }

    /// <summary>The polite announcement of the shown medium (and the region's name).</summary>
    internal void Announce(string text, bool includeTitleInName = false)
    {
        _live.Text = text;
        string name = includeTitleInName && text.Length > 0 ? Texts.T(TitleKey) + " · " + text : text;
        AutomationProperties.SetName(this, name.Length > 0 ? name : Texts.T(TitleKey));
    }

    /// <summary>Gives the shown bitmap back (decoded images to the gallery cache, posters to the thumbnail cache).</summary>
    internal void ReleasePicture()
    {
        _verifiedWithoutPicture = false;
        ClearPicture(answered: true);
    }

    private void ClearPicture(bool answered, bool refreshSections = true)
    {
        _localPicturePublished = false;
        _localPicture?.Reset();
        _gif.Clear();
        Bitmap? bitmap = _bitmap;
        Action<Bitmap>? release = _release;
        _bitmap = null;
        _release = null;
        _image.Source = null;
        Load.Cleared(answered);
        if (refreshSections) RefreshStageSections();
        RefreshStageFocus();
        if (bitmap != null)
        {
            PreviewPixelBudget.Shared.Withdraw(bitmap, PixelOwner, primary: true);
            release?.Invoke(bitmap);
        }
    }
}

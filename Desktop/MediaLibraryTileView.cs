using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Diagnostics;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan.Desktop;

/// <summary>Bindable row of the media page grid.</summary>
internal sealed record MediaLibraryTileRow(MediaLibraryTile Tile, int Index, Func<MediaLibraryEntry, MediaLibraryEntryState>? StateOf = null)
{
    private MediaLibraryEntryState? _state;
    internal bool TryGetCachedState(out MediaLibraryEntryState? state)
    {
        state = Volatile.Read(ref _state);
        return state != null;
    }

    internal static MediaLibraryTileRow WithCarriedState(MediaLibraryTile tile, int index,
        Func<MediaLibraryEntry, MediaLibraryEntryState>? stateOf, MediaLibraryEntryState? carriedState) =>
        new(tile, index, stateOf) { _state = carriedState };
    /// <summary>The profile's own state of the shown occurrence, read lazily: only tiles that are actually shown look it up.</summary>
    public MediaLibraryEntryState? State
    {
        get
        {
            if (StateOf == null || Entry.Presence != MediaLibraryPresence.Present) return null;
            if (Volatile.Read(ref _state) is { } current) return current;
            MediaLibraryEntryState computed = StateOf(Entry);
            return Interlocked.CompareExchange(ref _state, computed, null) ?? computed;
        }
    }
    public string StateDescription => State is { } state ? MediaLibraryStateText.Description(state) : string.Empty;

    /// <summary>The occurrence the tile shows; gallery, thumbnail and "show in thread" use it.</summary>
    public MediaLibraryEntry Entry => Tile.Entry;
    public string Name => Entry.Name ?? Entry.MediaId ?? string.Empty;
    /// <summary>True for a downloaded provider medium (Danbooru): it has a post of the provider, not a chan thread.</summary>
    public bool IsProviderMedium => Entry.BooruPostId != null;
    public bool IsImported => Entry.ImportItemId != null;
    /// <summary>True for a file of a read-only folder source.</summary>
    public bool IsFolderFile => Entry.FolderItemId != null;
    public string ThreadLabel => GetThreadLabel();
    internal string GetThreadLabel(string? loadedTitle = null) => Entry.BooruIdentity is { } post ? BooruText.SavedPostLabel(post)
        : Entry.BooruPostId is { } postId ? Texts.T("booru.tabs.post", postId)
        : IsImported ? Texts.T("import.media.tile", Entry.ThreadTitle)
        : IsFolderFile ? Texts.T("folderSource.media.board", Entry.ThreadTitle)
        : Texts.T("media.tile.thread", ThreadTitlePresentation.ForEntry(Entry, loadedTitle));
    public string Detail => Entry.Presence == MediaLibraryPresence.Missing ? Texts.T("media.tile.missing")
        : Entry.Unassigned && !IsProviderMedium && !IsImported && !IsFolderFile ? Texts.T("media.tile.unassigned")
        : Entry.Length is long length ? SizeText.Format(length) : string.Empty;
    public string DetailWithState => State is { } state && MediaLibraryStateText.Compact(state, Tile.IsGroup) is { Length: > 0 } compact
        ? (Detail.Length == 0 ? compact : Detail + " · " + compact) : Detail;
    /// <summary>The own tags the tile offers as filter chips (media tags first, then thread tags); empty when unknown or none.</summary>
    public IReadOnlyList<PrivateTagDefinition> TagChips => State?.CarriedTags ?? Array.Empty<PrivateTagDefinition>();
    /// <summary>True when the chip at this index is a thread tag: media tags come first and every carried tag is listed once.</summary>
    public bool IsThreadTagChip(int index) => State is { } state && index >= state.MediaTags.Count && index < TagChips.Count;
    /// <summary>How many chips fit beside what else the row shows: a grouped tile shares its row with the group favorite.</summary>
    public int ShownTagChips => Math.Min(TagChips.Count, Tile.IsGroup ? 1 : 2);
    /// <summary>I7: the type badge of the preview corner: GIF, video or other file; empty for images.</summary>
    public string KindLabel => MediaLibraryFilterEngine.KindOf(Entry) switch
    {
        MediaLibraryKindFilter.Gif => Texts.T("media.tile.kind.gif"),
        MediaLibraryKindFilter.Video => Texts.T("media.tile.kind.video"),
        MediaLibraryKindFilter.Other => Texts.T("media.tile.kind.other"),
        _ => string.Empty
    };
    /// <summary>I7: a saved occurrence the user can tag that has no media tag yet (thread tags do not count, as in "Without media tags").</summary>
    public bool IsUntagged => State is { CanEditMediaTags: true, MediaTags.Count: 0 };
    /// <summary>Favorite state over every saved occurrence of the bytes; only a grouped tile has one to report.</summary>
    public string FavoriteLabel => Tile.IsGroup ? MediaLibraryStateText.Favorite(Tile.Favorite) : string.Empty;
    /// <summary>The visible short form: a group with no favorite stays quiet; set, mixed and unknown still show. Names and tooltips keep <see cref="FavoriteLabel"/>.</summary>
    public string FavoriteLabelShown => Tile.IsGroup && Tile.Favorite != MediaLibraryFavoriteState.None ? FavoriteLabel : string.Empty;
    /// <summary>"in N threads" for equal bytes found elsewhere; empty for a single occurrence.</summary>
    public string Duplicates => !Tile.IsGroup ? string.Empty
        : Tile.ProviderPostCount > 0 && Tile.ArchivedThreadCount == 0 && Tile.ProviderPostCount > 1 ? Texts.T("booru.media.tile.inPosts", Tile.ProviderPostCount)
        : Tile.ProviderPostCount > 0 && Tile.ArchivedThreadCount > 0 ? Texts.T("booru.media.tile.inMixed", Tile.ArchivedThreadCount, Tile.ProviderPostCount)
        : Tile.ThreadCount > 1 ? Texts.T("media.tile.inThreads", Tile.ThreadCount)
        : Texts.Count("media.tile.sameThread", Tile.Occurrences.Count);
}

/// <summary>
/// One tile: verified thumbnail for saved images and the local poster of saved videos, a placeholder otherwise. Thumbnails load only while
/// visible and never fetch anything from the network.
/// </summary>
internal sealed partial class MediaLibraryTileView : UserControl
{
    private static int _pendingLoads;
    private static long _cancelledThumbnailLoads;
    private static long _completedThumbnailLoads;
    private static long _failedThumbnailLoads;
    private static long _cancelledThumbnailLoadDispatcherPosts;
    private static long _completedThumbnailLoadDispatcherPosts;
    /// <summary>Tile previews waiting for a load slot or being loaded right now, over all media pages (the sound check waits for them).</summary>
    internal static int PendingThumbnailLoads => Volatile.Read(ref _pendingLoads);
    /// <summary>Async thumbnail loads retired after cancellation.</summary>
    internal static long CancelledThumbnailLoads => Volatile.Read(ref _cancelledThumbnailLoads);
    /// <summary>Async thumbnail loads that finished decoding without cancellation or error.</summary>
    internal static long CompletedThumbnailLoads => Volatile.Read(ref _completedThumbnailLoads);
    /// <summary>Async thumbnail loads that failed with a non-cancellation exception.</summary>
    internal static long FailedThumbnailLoads => Volatile.Read(ref _failedThumbnailLoads);
    /// <summary>UI-thread posts issued for cancelled thumbnail loads (must remain zero for tile-cancelled loads).</summary>
    internal static long CancelledThumbnailLoadDispatcherPosts => Volatile.Read(ref _cancelledThumbnailLoadDispatcherPosts);
    /// <summary>UI-thread posts issued for non-cancelled thumbnail load completions.</summary>
    internal static long CompletedThumbnailLoadDispatcherPosts => Volatile.Read(ref _completedThumbnailLoadDispatcherPosts);
    // Four loads at a time: with the file check remembered per session a load is mostly decoding, which spreads over the cores.
    private static readonly SemaphoreSlim ThumbnailGate = new(4, 4);
    private readonly MediaTileView _tile;
    private readonly TextBlock _placeholder = new TextBlock
    {
        IsVisible = false, TextWrapping = TextWrapping.Wrap,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center,
        [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.EmptyStateText")
    }.CaptionText();

    // A successful thumbnail has no overlay text. An empty TextBlock can still
    // resolve a fallback font and shape a blank line for every visible tile.
    private void SetPreviewStatus(string text)
    {
        _placeholder.Text = text;
        _placeholder.IsVisible = text.Length > 0;
    }

    private readonly TextBlock _thread = new TextBlock { MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis }.CaptionText();
    // The thread acts like a meta tag: its label filters the page to that thread.
    private readonly Button _threadLink = new() { Name = "MediaTileThread", Padding = new Thickness(0), Classes = { "link" },
        Focusable = false, IsTabStop = false, HorizontalAlignment = HorizontalAlignment.Left, HorizontalContentAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _detail = new TextBlock { MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis }.CaptionText();
    // Equal bytes in several places: the hint opens the list of all occurrences.
    private readonly TextBlock _duplicates = new TextBlock { MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis }.CaptionText();
    private readonly Button _duplicatesLink = new() { Name = "MediaTileDuplicates", Padding = new Thickness(0), Classes = { "link" }, IsVisible = false,
        Focusable = false, IsTabStop = false, HorizontalAlignment = HorizontalAlignment.Left, HorizontalContentAlignment = HorizontalAlignment.Left };
    private readonly MediaBadgeView _badges = new() { Name = "MediaTileBadges", Options = MediaBadgeOptions.MediaPage, IsTabStop = false, FixedSlot = true };
    private readonly SavedMediaIntegrityBadge _savedIntegrity = new("MediaTileSavedMediaIntegrity")
        { Margin = new Thickness(WorkspaceMetrics.Space4, 0, 0, 0) };
    private readonly WrapPanel _footer;
    private readonly TagRow _tags;
    private readonly bool _deferHiddenCaptionRows;
    private string _sentence = string.Empty;
    private readonly ToggleButton _favoriteToggle = WorkspaceChips.CreateFavoriteToggle("MediaTileFavoriteToggle");
    private readonly TextBlock _favorite = new TextBlock { Name = "MediaTileFavorite", MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis, IsVisible = false }.CaptionText();
    // Own tags act like the thread label beside them: each chip filters the page to that tag. The row is the favorite row of grouped tiles,
    // so the cell keeps its height; what does not fit is summarized as "+N" with the names in its tooltip.
    // C1: filled own-tag chips (chip-own chip-compact); a thread tag carries a small house mark besides (R7).
    private readonly Button[] _tagChips = new Button[2];
    private readonly TextBlock _moreTags = new TextBlock { Name = "MediaTileMoreTags", MaxLines = 1, IsVisible = false, VerticalAlignment = VerticalAlignment.Center }.CaptionText();
    // The "+N" is a link that opens the tag editor of the tile (the tooltip lists the names that did not fit).
    private readonly Button _moreTagsLink = new() { Name = "MediaTileMoreTagsLink", Classes = { "link" }, IsVisible = false, Padding = new Thickness(0), MinHeight = 0,
        Focusable = false, IsTabStop = false, BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
    private Bitmap? _bitmap;
    private MediaTileAppearance _appearance = MediaTileMetrics.Standard;
    private MediaTileCaption _appliedCaption;
    private bool _stretchToCell;
    /// <summary>True while the tile shows a verified thumbnail or video poster.</summary>
    internal bool HasThumbnail => _bitmap != null;
    internal TileLoadingSkeleton LoadingSkeleton => _tile.LoadingSkeleton;
    /// <summary>Where the picture is drawn, in the preview's coordinates.</summary>
    internal Rect PictureBounds => _tile.PictureBounds;
    private ThumbnailLoadRequest? _loading;
    private int _request;
    private bool _visible;
    private bool _thumbnailSuppressed;
    private bool _sourcePresented, _detailsPresented;
    private string? _lastDescription, _lastHelpText;
    private readonly ThreadTitleSlot _threadTitle;
    private string? _loadedThreadTitle;
    private bool _wasHiddenForBoundRow;
    private WindowThumbnailResume? _resumeOwner;
    private readonly Action _resetThumbnailViewport;

    private Func<Bitmap?>? _readHoverThumbnail;
    internal TileHoverPreview? HoverPreview { get; set; }
    private LocalPreviewPresentation? _localThumbnail;
    private MediaLibraryTileRow? _localThumbnailRow;
    private Control? _previousPictureHost;

    /// <summary>Set by the page: loads a verified thumbnail (image, or the local video poster) for a tile, or null when none can be shown.</summary>
    internal Func<MediaLibraryTile, CancellationToken, Task<Bitmap?>>? ThumbnailLoader { get; set; }
    /// <summary>Null means the live permission is busy when the dispatcher asks without waiting.</summary>
    internal Func<MediaLibraryTile, bool, bool?>? ThumbnailAllowed { get; set; }
    internal Func<MediaLibraryTile, BooruPreviewTreatment>? ThumbnailTreatment { get; set; }
    internal BooruPreviewTreatment CurrentThumbnailTreatment => DataContext is MediaLibraryTileRow row
        ? ThumbnailTreatment?.Invoke(row.Tile) ?? BooruPreviewTreatment.Show : BooruPreviewTreatment.Hide;
    /// <summary>Set by the page: a kept image preview leased to this tile, or null. Videos always use the verified asynchronous loader.</summary>
    internal Func<MediaLibraryTile, Bitmap?>? ThumbnailCached { get; set; }
    /// <summary>Set by the page: takes back a bitmap that came from the page's cache instead of disposing it (other tiles may show it).</summary>
    internal Action<Bitmap>? ThumbnailRelease { get; set; }
    /// <summary>
    /// Set by the page: the preview a tile of the same bytes showed right before the page swapped its rows (<see cref="TakeShownThumbnail"/>), handed
    /// to this tile with its lease, or null. It was verified when it was loaded and stood on screen a moment ago, so a re-present that the data asked
    /// for (the index, own state) keeps the picture instead of flashing "Loading image…" over it, for videos too.
    /// </summary>
    internal Func<MediaLibraryTile, Bitmap?>? ThumbnailHandover { get; set; }
    /// <summary>
    /// True when the preview now shown came from the page's cache (it appeared in the same turn the tile was bound), false when it was
    /// loaded asynchronously. A fade-in belongs only to the loaded ones.
    /// </summary>
    internal bool ThumbnailWasCached { get; private set; }
    /// <summary>Set by the page: shows only the media of the tile's thread.</summary>
    internal Action<MediaLibraryEntry>? ThreadFilter { get; set; }
    internal Func<MediaLibraryEntry, CancellationToken, Task<string?>>? ThreadTitleLoader { get; set; }
    /// <summary>Set by the page: shows only the media that carry this own tag.</summary>
    internal Action<Guid>? TagFilter { get; set; }
    /// <summary>Set by the page: hides the media that carry this own tag (Shift+click or the tag's context menu).</summary>
    internal Action<Guid>? TagExclude { get; set; }
    /// <summary>Set by the page: lists every occurrence of the tile's bytes.</summary>
    internal Action<MediaLibraryTile>? ShowOccurrences { get; set; }
    /// <summary>Set by the page: adds or removes the shown occurrence as a favourite (the shared media action). Null hides the star.</summary>
    internal Func<MediaLibraryEntry, Task>? FavoriteToggle { get; set; }
    /// <summary>Set by the page: whether the favourite action is wired at all (a harness page without the shell has none).</summary>
    internal Func<bool>? CanToggleFavorite { get; set; }
    /// <summary>Set by the page: whether the shown occurrence is in the tagging queue (MP1). Null: no queue mark.</summary>
    internal Func<MediaLibraryEntry, bool>? InTagQueue { get; set; }
    /// <summary>Set by the page: whether the shown occurrence is persistently marked for deletion (Q3-C, in-memory index, no file I/O). Null: no mark.</summary>
    internal Func<MediaLibraryEntry, bool>? IsRejected
    {
        get => _isRejected;
        set
        {
            _rejectRow = null; // another source answers now: the known answer is not its
            _isRejected = value;
        }
    }
    private Func<MediaLibraryEntry, bool>? _isRejected;
    // Q3-C (Astra review UIX-13): the deletion-mark answer belongs to the bound row. It is asked at a bind and again when the page reports a
    // change (RefreshRejectBadge: a mark, its revision or the content boundary). A refresh of anything else (the queue, a caption part, the
    // language) keeps it, so an unchanged refresh asks nothing: the page's query projects the entry's identity once per ask, and every realized
    // tile used to pay for it on every refresh. A tile that left the tree may have missed the page's report (it reaches realized containers only)
    // and asks again when it returns.
    private MediaLibraryTileRow? _rejectRow;
    private bool _rejected;
    /// <summary>The shared badge view over the shown picture (tests and smokes read its state and plan).</summary>
    internal MediaBadgeView Badges => _badges;
    /// <summary>True in the Media page's filling grid: the tile and its preview use the whole cell, so half of the configured gap on each side is the exact visual gap.</summary>
    internal bool StretchToCell
    {
        get => _stretchToCell;
        set
        {
            if (_stretchToCell == value) return;
            _stretchToCell = value;
            ApplyAppearance();
        }
    }
    /// <summary>The badge sentence in the tile's name (every fact of the medium, also the ones the Layout menu hides; empty when there is none).</summary>
    internal string BadgeDescription => _sentence;
    /// <summary>The favourite toggle (tests and smokes).</summary>
    internal ToggleButton FavoriteToggleButton => _favoriteToggle;

    /// <summary>
    /// MP5: the size and the caption parts the media page's Layout menu chose. Setting it changes sizes and visibility of this tile's own parts only
    /// (no row is rebuilt, no thumbnail is loaded again); the page sets it on the tiles it has realized and on every tile it makes later.
    /// The tile's name (screen reader and tooltip) keeps every part, shown or not.
    /// </summary>
    internal MediaTileAppearance Appearance
    {
        get => _appearance;
        set
        {
            if (_appearance == value) return;
            _appearance = value;
            ApplyAppearance();
        }
    }

    private void ApplyAppearance()
    {
        MediaTileAppearance a = _appearance;
        MaxWidth = StretchToCell ? double.PositiveInfinity : a.CellWidth;
        Height = StretchToCell ? double.NaN : a.CellHeight;
        _tile.Margin = new Thickness(a.Gap / 2);
        _tile.SetPreviewSize(a.PictureWidth, a.PreviewHeight, StretchToCell);
        _tile.Title.IsVisible = a.Shows(MediaTileCaption.Name);
        _savedIntegrity.Describe(_tile.Title.IsVisible && (DataContext as MediaLibraryTileRow)?.Entry.IsDifferentSavedVersion == true);
        _threadLink.IsVisible = a.Shows(MediaTileCaption.Source);
        _footer.IsVisible = _tags.IsVisible = a.Shows(MediaTileCaption.Details);
        // A hidden child still attaches and resolves styles along with its whole subtree.
        // The raster mounts optional rows when first used and keeps them for layout toggles.
        if ((!_deferHiddenCaptionRows || _threadLink.IsVisible) && _threadLink.Parent is null)
            _tile.Children.Add(_threadLink);
        if ((!_deferHiddenCaptionRows || _footer.IsVisible) && _footer.Parent is null)
        {
            _tile.Children.Add(_footer);
            _tile.Children.Add(_tags);
        }
        // A gap-only change is pure layout: the badge view replans from the new slot, but text, tooltips and the accessible sentence stay untouched.
        if (_appliedCaption == a.Caption) return;
        _appliedCaption = a.Caption;
        if (DataContext is MediaLibraryTileRow) Present(); // the badges and the tile's name follow; the preview and its bitmap stay
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (StretchToCell && double.IsFinite(availableSize.Width))
            _tile.SetPreviewSize(0, MediaTileMetrics.ImageHeight(availableSize.Width - _appearance.Gap), stretchWidth: true);
        return base.MeasureOverride(availableSize);
    }

    /// <summary>Taller than an archive cell: preview, name, thread, footer and the favorite/tag row plus margins. The page's panel uses it as cell height.</summary>
    internal const double TileHeight = MediaTileMetrics.MediumPreviewHeight + MediaTileMetrics.BaseBelowPreview - MediaTileMetrics.DetailsLine;

    public MediaLibraryTileView() : this(MediaTileMetrics.Standard, stretchToCell: false) { }

    internal MediaLibraryTileView(MediaTileAppearance appearance, bool stretchToCell)
    {
        _appearance = appearance;
        _stretchToCell = stretchToCell;
        _deferHiddenCaptionRows = stretchToCell;
        Height = stretchToCell ? double.NaN : _appearance.CellHeight;
        AutomationProperties.SetAutomationId(_placeholder, "MediaTilePreviewStatus");
        _favoriteToggle.IsVisible = false;
        _favoriteToggle.Focusable = false;
        AutomationProperties.SetAutomationId(_favoriteToggle, "MediaTileFavoriteToggle");
        _favoriteToggle.IsTabStop = false;
        // The toggle shares the favourite badge's top-left corner in Media.
        MediaTileView grid = _tile = new(_placeholder, _favoriteToggle, _badges, "MediaTileSelected",
            favoriteAtTopLeft: true, canRevealBooruPreview: () =>
                DataContext is MediaLibraryTileRow row && _bitmap is not null && CurrentThumbnailTreatment == BooruPreviewTreatment.Blur
                && (ThumbnailAllowed is not { } allowed || allowed(row.Tile, false) == true), selectionRing: true, titleBadge: _savedIntegrity)
        {
            Margin = new Thickness(_appearance.Gap / 2), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto"), RowSpacing = WorkspaceMetrics.Space2
        };
        AutomationProperties.SetAutomationId(grid, "MediaLibraryTileContent");
        grid.SetPreviewSize(_appearance.PictureWidth, _appearance.PreviewHeight, StretchToCell);
        _favoriteToggle.Click += async (_, e) =>
        {
            e.Handled = true; // The tile itself is not activated by its star.
            if (DataContext is not MediaLibraryTileRow row || FavoriteToggle is not { } toggle) return;
            bool marked = row.State?.Favorite == MediaLibraryFlag.Yes;
            _favoriteToggle.IsChecked = marked; // The page re-presents with the stored state.
            _favoriteToggle.IsEnabled = false;
            // Pending: the name says the write is under way until the page presents the stored state.
            AutomationProperties.SetName(_favoriteToggle, Texts.T(marked ? "viewer.favorite.remove" : "viewer.favorite.add") + " · " + Texts.T("gallery.saving"));
            try { await toggle(row.Entry); }
            finally { if (ReferenceEquals(DataContext, row)) _favoriteToggle.IsEnabled = true; }
        };
        _threadLink.Content = _thread;
        _threadLink.Click += (_, e) => { e.Handled = true; if (DataContext is MediaLibraryTileRow row) ThreadFilter?.Invoke(row.Entry); };
        Grid.SetRow(_threadLink, 2);
        _duplicatesLink.Content = _duplicates;
        _duplicatesLink.Click += (_, e) => { e.Handled = true; if (DataContext is MediaLibraryTileRow row) ShowOccurrences?.Invoke(row.Tile); };
        // The hint is a link button: with the theme's minimum height and border it centers its text lower than the plain size
        // text beside it. Without them both sit on one baseline; a hint too long for the width puts the size on a clean second line,
        // which needs the room the thread link's minimum height would otherwise take.
        _duplicatesLink.MinHeight = 0; _duplicatesLink.BorderThickness = new Thickness(0);
        // A link, not a chip: no frame (the theme's button outline made it look like a boxed chip of its own).
        _threadLink.MinHeight = 0; _threadLink.BorderThickness = new Thickness(0);
        foreach (Control part in new Control[] { _duplicatesLink, _detail }) part.VerticalAlignment = VerticalAlignment.Center;
        WrapPanel footer = _footer = new() { Name = "MediaTileDetails", ItemSpacing = WorkspaceMetrics.Space8, LineSpacing = 0, Children = { _duplicatesLink, _detail } };
        Grid.SetRow(footer, 3);
        TagRow tags = _tags = new() { Name = "MediaTileTags", ClipToBounds = true, Children = { _favorite } };
        for (int index = 0; index < _tagChips.Length; index++)
        {
            Avalonia.Controls.Shapes.Path mark = WorkspaceChips.CreateThreadMark();
            mark.Name = "MediaTileTagThreadMark"; mark.IsVisible = false;
            TextBlock label = new() { Name = "MediaTileTagName", MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            DockPanel content = new() { Children = { mark, label } };
            DockPanel.SetDock(mark, Dock.Left);
            Button chip = _tagChips[index] = WorkspaceChips.MarkTagPill(WorkspaceChips.MarkOwn(new Button { Name = "MediaTileTag", IsVisible = false, Content = content }, compact: true));
            AutomationProperties.SetAutomationId(chip, "MediaTileTag" + index);
            chip.Focusable = false;
            chip.IsTabStop = false;
            // Shift turns the click into an exclusion.
            bool excludeIntent = false;
            chip.AddHandler(PointerPressedEvent, (_, e) => excludeIntent = e.KeyModifiers.HasFlag(KeyModifiers.Shift), RoutingStrategies.Tunnel);
            chip.Click += (_, e) =>
            {
                e.Handled = true;
                bool exclude = excludeIntent;
                excludeIntent = false;
                if (chip.Tag is not PrivateTagDefinition tag) return;
                if (exclude && TagExclude != null) TagExclude(tag.Id.Value); else TagFilter?.Invoke(tag.Id.Value);
            };
            tags.Children.Add(chip);
        }
        _moreTagsLink.Content = WorkspaceIcons.WithMenuChevron(_moreTags);
        tags.Children.Add(_moreTagsLink);
        _favorite.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetRow(tags, 4);
        foreach (TextBlock text in new[] { _thread, _detail, _duplicates, _favorite, _moreTags }) text.Classes.Add("workspace-meta");
        Content = grid;
        InitializeAffordances(); // the "+N" link, the badge zones, the chips' menus (MediaLibraryTileView.Affordances.cs)
        ApplyAppearance(); // the dense default hides the optional rows before the first bind
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.Source is Visual hit && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
                && hit.GetSelfAndVisualAncestors().TakeWhile(node => !ReferenceEquals(node, this))
                    .Any(node => node is Button || ReferenceEquals(node, _badges)))
                this.FindAncestorOfType<ListBoxItem>()?.Focus(NavigationMethod.Pointer);
        }, RoutingStrategies.Tunnel);
        _tile.PictureSlot.PointerMoved += OnPicturePointerMoved;
        _threadTitle = new(PresentLoadedThreadTitle);
        DataContextChanged += (_, _) => OnRowChanged();
        PropertyChanged += (_, change) =>
        {
            if (change.Property == LocalPreviewPolicy.ActiveProperty) RefreshLocalPreviewPrivacy();
        };
        _resetThumbnailViewport = ThumbnailViewport.Track(this, visible =>
        {
            visible &= !_thumbnailSuppressed;
            if (visible == _visible) return;
            _visible = visible;
            _threadTitle.SetVisible(visible);
            if (visible)
            {
                if (_wasHiddenForBoundRow && DataContext is MediaLibraryTileRow)
                {
                    _wasHiddenForBoundRow = false;
                    EnqueueWindowResume();
                }
                else StartLoad();
            }
            else
            {
                if (DataContext is MediaLibraryTileRow) _wasHiddenForBoundRow = true;
                CancelWindowResume();
                Reset();
            }
        }, resumeAfterInput: true);
    }

    private void StartLoad() => _ = LoadAsync();

    private void EnqueueWindowResume()
    {
        if (TopLevel.GetTopLevel(this) is { } top) WindowResumes.GetOrCreateValue(top).Enqueue(this);
        else StartLoad();
    }

    private void CancelWindowResume()
    {
        _resumeOwner?.Remove(this);
        _resumeOwner = null;
    }

    private static readonly ConditionalWeakTable<TopLevel, WindowThumbnailResume> WindowResumes = new();

    // Coalesces thumbnail restoration per window on taskbar/page restore so input runs first without a per-tile burst.
    private sealed class WindowThumbnailResume
    {
        private readonly List<MediaLibraryTileView> _tiles = new();
        private bool _posted;

        internal void Enqueue(MediaLibraryTileView tile)
        {
            if (ReferenceEquals(tile._resumeOwner, this)) return;
            tile._resumeOwner = this;
            _tiles.Add(tile);
            if (_posted) return;
            _posted = true;
            Dispatcher.UIThread.Post(Flush, DispatcherPriority.Background);
        }

        internal void Remove(MediaLibraryTileView tile)
        {
            if (!ReferenceEquals(tile._resumeOwner, this)) return;
            tile._resumeOwner = null;
            _tiles.Remove(tile);
        }

        private void Flush()
        {
            _posted = false;
            if (_tiles.Count == 0) return;
            using var phase = PerformanceDiagnostics.Measure("media.tile.restore");
            MediaLibraryTileView[] pending = _tiles.ToArray();
            _tiles.Clear();
            for (int i = 0; i < pending.Length; i++)
            {
                MediaLibraryTileView tile = pending[i];
                if (ReferenceEquals(tile._resumeOwner, this)) tile._resumeOwner = null;
                if (tile._visible && tile._bitmap == null && tile._loading == null && tile.DataContext is MediaLibraryTileRow)
                    tile.StartLoad();
            }
        }
    }

    internal void ResetThumbnailViewport() => _resetThumbnailViewport();

    internal void SetThumbnailSuppressed(bool suppressed)
    {
        if (_thumbnailSuppressed == suppressed) return;
        _thumbnailSuppressed = suppressed;
        ResetThumbnailViewport();
    }

    // P-058: the row the tile was last bound to. A container that is bound straight from one row to another of the same occurrence (a kept
    // row after a re-present, or a recycled container that lands on the same medium) keeps its preview and its lease instead of giving the
    // lease back and leasing the same bitmap again; anything else starts over as before.
    private MediaLibraryTileRow? _boundRow;

    /// <summary>How often this tile was bound to another row (tests).</summary>
    internal int RebindCount { get; private set; }
    /// <summary>How often a rebind kept the shown preview and its lease because the new row shows the same occurrence (tests).</summary>
    internal int KeptThumbnailRebinds { get; private set; }

    private void OnRowChanged()
    {
        using var bindPhase = PerformanceDiagnostics.Measure("media.tile.bind");
        MediaLibraryTileRow? before = _boundRow, next = DataContext as MediaLibraryTileRow;
        _boundRow = next;
        RefreshThreadTitle();
        _wasHiddenForBoundRow = false;
        CancelWindowResume();
        RebindCount++;
        if (_bitmap != null && _loading == null && before != null && next != null && SameThumbnailSource(before.Entry, next.Entry)
            && next.Entry.Presence == MediaLibraryPresence.Present && StillAllowed(next))
        {
            KeptThumbnailRebinds++;
            RefreshThumbnailTreatment(resetReveal: false);
            Present();
            return;
        }
        Reset(); RefreshThumbnailTreatment(); Present(); if (_visible) _ = LoadAsync();
    }

    private static bool SameThumbnailSource(MediaLibraryEntry left, MediaLibraryEntry right) =>
        ReferenceEquals(left, right)
        || (left.Directory == right.Directory && left.AssetId == right.AssetId
            && left.Sha256 == right.Sha256 && left.Variant == right.Variant
            && left.Length == right.Length && left.FolderItemId == right.FolderItemId
            && left.ManagedImageId == right.ManagedImageId && left.Kind == right.Kind);

    // The live permission for a kept preview; "busy" (null) does not keep it, the normal load path asks again.
    private bool StillAllowed(MediaLibraryTileRow row)
    {
        try { return ThumbnailAllowed is not { } allowed || allowed(row.Tile, false) == true; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException)
        { return false; }
    }

    private void OnPicturePointerMoved(object? sender, PointerEventArgs e)
    {
        if (_bitmap != null && _localThumbnail is null && _tile.PresentedThumbnailTreatment == BooruPreviewTreatment.Show
            && HoverPreview is { Enabled: true } hover)
            hover.Track(_tile.PictureSlot, e, _readHoverThumbnail ??= ReadHoverThumbnail);
    }

    private Bitmap? ReadHoverThumbnail()
    {
        if (!_visible || _bitmap == null || _localThumbnail is not null || DataContext is not MediaLibraryTileRow row) return null;
        try
        {
            return CurrentThumbnailTreatment == BooruPreviewTreatment.Show
                && (ThumbnailAllowed == null || ThumbnailAllowed(row.Tile, false) == true) ? _bitmap : null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException)
        { return null; }
    }

    private bool ThumbnailMetadataExposed => LocalPreviewPolicy.Get(this)?.IsActive != true
        || _localThumbnail?.IsPictureExposed == true;

    // A data refresh can reuse the same row, so a language change need not
    // trigger a new DataContext. Keep the current thumbnail and its lease.
    internal void RefreshLanguage() => Present();

    private void Present()
    {
        MediaLibraryTileRow? row = DataContext as MediaLibraryTileRow;
        _tile.Title.Text = row is null ? null : ThumbnailMetadataExposed ? row.Name : ProtectedTileName(row);
        _savedIntegrity.Describe(ThumbnailMetadataExposed && _tile.Title.IsVisible && row?.Entry.IsDifferentSavedVersion == true);
        string? thread = PresentThreadLabel(row);
        string? duplicates = null;
        if (_appearance.Shows(MediaTileCaption.Details))
        {
            _detailsPresented = true;
            _detail.Text = row == null ? null : ThumbnailMetadataExposed ? row.DetailWithState : row.Detail;
            duplicates = ThumbnailMetadataExposed ? row?.Duplicates ?? string.Empty : string.Empty;
            _duplicates.Text = duplicates;
            _duplicatesLink.IsVisible = duplicates.Length > 0;
            _favorite.Text = ThumbnailMetadataExposed ? row?.FavoriteLabelShown : null;
            _favorite.IsVisible = !string.IsNullOrEmpty(_favorite.Text);
            PresentTags(ThumbnailMetadataExposed ? row : null);
            string duplicatesHint = row == null || duplicates.Length == 0 ? string.Empty : Texts.T("media.tile.duplicatesHint", row.Tile.Occurrences.Count);
            ToolTip.SetTip(_duplicatesLink, duplicatesHint);
            AutomationProperties.SetName(_duplicatesLink, duplicatesHint);
        }
        else if (_detailsPresented)
        {
            _detailsPresented = false;
            _detail.Text = null;
            _duplicates.Text = string.Empty;
            _duplicatesLink.IsVisible = false;
            _favorite.Text = null;
            _favorite.IsVisible = false;
            PresentTags(null);
            ToolTip.SetTip(_duplicatesLink, string.Empty);
            AutomationProperties.SetName(_duplicatesLink, string.Empty);
        }
        SetPreviewStatus(row?.Entry.Presence == MediaLibraryPresence.Missing ? Texts.T("media.tile.missing") : string.Empty);
        PresentCorners(row);
        UpdateBadges(row);
        UpdateName(row, thread, duplicates);
    }

    private string? PresentThreadLabel(MediaLibraryTileRow? row)
    {
        string? thread = ThumbnailMetadataExposed ? row?.GetThreadLabel(_loadedThreadTitle) : null;
        if (_appearance.Shows(MediaTileCaption.Source))
        {
            _sourcePresented = true;
            _thread.Text = thread;
            string? threadHint = thread is null ? null : Texts.T("media.filter.threadHint", thread);
            ToolTip.SetTip(_threadLink, threadHint);
            AutomationProperties.SetName(_threadLink, threadHint);
        }
        else if (_sourcePresented)
        {
            _sourcePresented = false;
            _thread.Text = null;
            ToolTip.SetTip(_threadLink, null);
            AutomationProperties.SetName(_threadLink, null);
        }
        return thread;
    }

    internal void RefreshThreadTitle()
    {
        var read = ThreadTitleLoader;
        _threadTitle.Bind(DataContext is MediaLibraryTileRow { Entry: { SourceKind: MediaSourceKind.Imageboard } entry }
            && string.IsNullOrWhiteSpace(entry.ThreadTitle) && read != null ? token => read(entry, token) : null);
    }

    private void PresentLoadedThreadTitle(string? title)
    {
        if (_loadedThreadTitle == title) return;
        _loadedThreadTitle = title;
        MediaLibraryTileRow? row = DataContext as MediaLibraryTileRow;
        UpdateName(row, PresentThreadLabel(row));
    }

    // The tile's name (screen reader and tooltip): every fact of the row, shown on the tile or not. GIF and video are said by the badge sentence;
    // only "file" (neither a picture nor a video) is added here.
    private void UpdateName(MediaLibraryTileRow? row, string? thread = null, string? duplicates = null)
    {
        string? description;
        if (row == null) description = null;
        else if (!ThumbnailMetadataExposed) description = ProtectedTileName(row);
        else
        {
            StringBuilder builder = new();
            AppendPart(builder, row.Name);
            if (MediaLibraryFilterEngine.KindOf(row.Entry) == MediaLibraryKindFilter.Other)
                AppendPart(builder, Texts.T("media.tile.kind.other"));
            AppendPart(builder, _sentence);
            AppendPart(builder, thread ?? row.GetThreadLabel(_loadedThreadTitle));
            AppendPart(builder, duplicates ?? row.Duplicates);
            AppendPart(builder, row.FavoriteLabel);
            AppendPart(builder, row.Detail);
            AppendPart(builder, row.StateDescription);
            description = builder.ToString();
        }
        if (!string.Equals(_lastDescription, description, StringComparison.Ordinal))
        {
            _lastDescription = description;
            ToolTip.SetTip(this, description);
            AutomationProperties.SetName(this, description);
        }
        string? help = ThumbnailMetadataExposed ? _sentence : null;
        if (!string.Equals(_lastHelpText, help, StringComparison.Ordinal))
        {
            _lastHelpText = help;
            AutomationProperties.SetHelpText(this, help);
        }

        static void AppendPart(StringBuilder builder, string? part)
        {
            if (string.IsNullOrEmpty(part)) return;
            if (builder.Length > 0) builder.Append(Environment.NewLine);
            builder.Append(part);
        }
    }

    private static string ProtectedTileName(MediaLibraryTileRow row) =>
        row.KindLabel is { Length: > 0 } kind ? kind : Texts.T("import.kind.image");

    // The badges follow the row. The view is told the picture's size; the letterbox panel repeats that on every layout. Nothing is allocated when
    // the state did not change (the view compares, the sentence is cached). The sentence names every fact, also the ones the Layout menu's caption
    // parts hide from the picture.
    private void UpdateBadges(MediaLibraryTileRow? row)
    {
        if (row == null || !ThumbnailMetadataExposed) { Badges.Clear(); _sentence = string.Empty; _rejectRow = null; return; }
        MediaBadgeState full = MediaLibraryBadges.ForRow(row, InTagQueue?.Invoke(row.Entry) == true, RejectedNow(row));
        _sentence = MediaBadgeSentences.Get(full, Badges.Options);
        _tile.ShowBadges(MediaLibraryBadges.Visible(full, _appearance));
    }

    // The known deletion-mark answer of the bound row; asked again only when the row, the source or the page's report says so.
    private bool RejectedNow(MediaLibraryTileRow row)
    {
        if (_isRejected is not { } isRejected) return false;
        if (!ReferenceEquals(_rejectRow, row)) _rejected = isRejected(row.Entry);
        _rejectRow = row;
        return _rejected;
    }

    /// <summary>
    /// MP1: refreshes the queue badge for the occurrence and puts it into the tile's name. Cheap (one set lookup, nothing built when the state
    /// is the same): the page calls it on the realized tiles when the queue changed, without rebuilding them. The deletion mark keeps its known
    /// answer (see <see cref="RefreshRejectBadge"/>).
    /// </summary>
    internal void RefreshQueueBadge()
    {
        MediaLibraryTileRow? row = DataContext as MediaLibraryTileRow;
        string before = _sentence;
        UpdateBadges(row);
        if (!ReferenceEquals(before, _sentence)) UpdateName(row);
    }

    /// <summary>
    /// Q3-C: asks the deletion mark again for the shown occurrence and puts it into the tile's badge and accessible name without rebuilding
    /// rows or reading files. The page calls it for the realized tiles when a mark, its revision or the content boundary changed.
    /// </summary>
    internal void RefreshRejectBadge()
    {
        _rejectRow = null; // the page reports a change: the known answer is void
        RefreshQueueBadge();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // Back in the tree with a row but without a known answer (it left as voided): ask now, before anything shows the old mark.
        if (_rejectRow == null && _isRejected != null && DataContext is MediaLibraryTileRow) RefreshQueueBadge();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _rejectRow = null;
        CancelWindowResume();
        ResetLocalPreviewPrivacy();
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>Sets the favourite toggle (the badges are set by <see cref="UpdateBadges"/>).</summary>
    private void PresentCorners(MediaLibraryTileRow? row)
    {
        bool canFavorite = ThumbnailMetadataExposed && FavoriteToggle != null && CanToggleFavorite?.Invoke() != false && row is { Tile.IsGroup: false, State.Favorite: not MediaLibraryFlag.Unknown };
        bool marked = canFavorite && row!.State!.Favorite == MediaLibraryFlag.Yes;
        _favoriteToggle.IsVisible = canFavorite;
        _favoriteToggle.IsChecked = marked;
        _favoriteToggle.IsEnabled = true;
        string favoriteName = canFavorite ? Texts.T(marked ? "viewer.favorite.remove" : "viewer.favorite.add") : string.Empty;
        ToolTip.SetTip(_favoriteToggle, canFavorite ? FavoriteKeys.Tooltip(marked, "media") : null);
        AutomationProperties.SetName(_favoriteToggle, favoriteName);
    }

    private void PresentTags(MediaLibraryTileRow? row)
    {
        IReadOnlyList<PrivateTagDefinition> tags = row?.TagChips ?? Array.Empty<PrivateTagDefinition>();
        int shown = row?.ShownTagChips ?? 0;
        // Beside the group favorite there is room for one chip; the favorite gives up width before the chip does.
        _favorite.MaxWidth = shown > 0 ? 80 : double.PositiveInfinity;
        for (int index = 0; index < _tagChips.Length; index++)
        {
            Button chip = _tagChips[index];
            PrivateTagDefinition? tag = index < shown ? tags[index] : null;
            bool thread = tag != null && row!.IsThreadTagChip(index);
            chip.Tag = tag;
            chip.IsVisible = tag != null;
            ChipLabel(chip).Text = tag?.Name.Display;
            ChipThreadMark(chip).IsVisible = thread;
            chip.Classes.Set(WorkspaceChips.Thread, thread);
            string hint = tag == null ? string.Empty : Texts.T(thread ? "media.tile.threadTagHint" : "media.tile.tagHint", tag.Name.Display);
            ToolTip.SetTip(chip, tag == null ? null : hint);
            AutomationProperties.SetName(chip, hint);
        }
        int more = tags.Count - shown;
        _moreTags.IsVisible = more > 0;
        _moreTagsLink.IsVisible = more > 0;
        _moreTags.Text = more > 0 ? "+" + more.ToString(Texts.Culture) : null;
        string moreHint = more > 0 ? Texts.T("media.tile.moreTags", string.Join(", ", tags.Skip(shown).Select(tag => tag.Name.Display))) : string.Empty;
        ToolTip.SetTip(_moreTags, more > 0 ? moreHint : null);
        AutomationProperties.SetName(_moreTags, moreHint);
        AutomationProperties.SetName(_moreTagsLink, moreHint);
    }

    /// <summary>The tag name inside a tile chip.</summary>
    internal static TextBlock ChipLabel(Button chip) => (TextBlock)((DockPanel)chip.Content!).Children[1];
    /// <summary>The thread mark inside a tile chip; visible only for a thread tag.</summary>
    internal static Avalonia.Controls.Shapes.Path ChipThreadMark(Button chip) => (Avalonia.Controls.Shapes.Path)((DockPanel)chip.Content!).Children[0];

    /// <summary>
    /// One line: the favorite and the "+N" summary keep their width, the chips share what is left and trim their names, so a long tag
    /// never pushes another part out of the tile.
    /// </summary>
    private sealed class TagRow : Panel
    {
        private const double Spacing = WorkspaceMetrics.Space4;

        // The "+N" link keeps its width like the favourite; only the tag chips share what is left.
        private static bool IsChip(Control child) => child is Button button && !button.Classes.Contains("link");

        protected override Size MeasureOverride(Size availableSize)
        {
            int visible = 0, chips = 0;
            foreach (Control child in Children)
            {
                if (!child.IsVisible) continue;
                visible++;
                if (IsChip(child)) chips++;
            }
            double gaps = Spacing * Math.Max(0, visible - 1);
            double left = Math.Max(0, availableSize.Width - gaps), height = 0, width = gaps;
            foreach (Control child in Children)
            {
                if (!child.IsVisible || IsChip(child)) continue;
                child.Measure(new Size(left, availableSize.Height));
                left = Math.Max(0, left - child.DesiredSize.Width);
                width += child.DesiredSize.Width;
                height = Math.Max(height, child.DesiredSize.Height);
            }
            foreach (Control child in Children)
            {
                if (!child.IsVisible || !IsChip(child)) continue;
                child.Measure(new Size(left / chips--, availableSize.Height));
                left = Math.Max(0, left - child.DesiredSize.Width);
                width += child.DesiredSize.Width;
                height = Math.Max(height, child.DesiredSize.Height);
            }
            return new Size(double.IsInfinity(availableSize.Width) ? width : Math.Min(width, availableSize.Width), height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double x = 0;
            foreach (Control child in Children)
            {
                if (!child.IsVisible) continue;
                child.Arrange(new Rect(x, 0, child.DesiredSize.Width, finalSize.Height));
                x += child.DesiredSize.Width + Spacing;
            }
            return finalSize;
        }
    }

    private async Task LoadAsync()
    {
        if (DataContext is not MediaLibraryTileRow { Entry.Presence: MediaLibraryPresence.Present } row
            || ThumbnailLoader is not { } loader || _loading != null || _bitmap != null) return;
        Func<MediaLibraryTile, bool, bool?>? allowedCheck = ThumbnailAllowed;
        bool? allowed = allowedCheck != null ? allowedCheck(row.Tile, false) : true;
        if (allowed == false) return;
        RefreshThumbnailTreatment(resetReveal: false);
        if (CurrentThumbnailTreatment == BooruPreviewTreatment.Hide) return;
        int request = _request;
        if (allowed == true && (ThumbnailHandover?.Invoke(row.Tile) ?? ThumbnailCached?.Invoke(row.Tile)) is { } cached)
        {
            if (!TryShowThumbnail(cached))
            {
                Discard(cached);
                SetPreviewStatus(Texts.T("archive.previewUnavailable"));
                return;
            }
            ScrollWorkProbe.Count(ScrollWorkProbe.Phase.ThumbnailCacheHit);
            using var phase = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.ThumbnailPresent);
            _bitmap = cached;
            _tile.Thumbnail = cached;
            SetPreviewStatus(string.Empty);
            ThumbnailWasCached = true;
            PerformanceDiagnostics.Record("media.tile.thumbnail", "cache");
            return;
        }
        ThumbnailLoadRequest loading = BeginThumbnailRequest();
        CancellationToken token = loading.Token;
        Action<Bitmap>? release = ThumbnailRelease;
        Exception? error = null;
        bool externalCancel = false;
        try
        {
            try
            {
                loading.HoldBitmap(await RunOffUiAsync(row.Tile, loader, allowedCheck, token).ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                Interlocked.Increment(ref _cancelledThumbnailLoads);
                return;
            }
            catch (OperationCanceledException)
            {
                externalCancel = true;
            }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested)
                {
                    Interlocked.Increment(ref _cancelledThumbnailLoads);
                    return;
                }
                error = ex;
            }

            if (token.IsCancellationRequested)
            {
                Interlocked.Increment(ref _cancelledThumbnailLoads);
                return;
            }

            if (externalCancel) Interlocked.Increment(ref _cancelledThumbnailLoads);
            else if (error != null) Interlocked.Increment(ref _failedThumbnailLoads);
            else Interlocked.Increment(ref _completedThumbnailLoads);

            try
            {
                await PostFinishLoadAsync(request, row, externalCancel, error, loading, release).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
        }
        finally
        {
            Discard(loading.TakeBitmap(), release);
            loading.ReleasePending();
            loading.Release();
        }
    }

    private static async Task<Bitmap?> RunOffUiAsync(MediaLibraryTile tile,
        Func<MediaLibraryTile, CancellationToken, Task<Bitmap?>> loader,
        Func<MediaLibraryTile, bool, bool?>? allowedCheck, CancellationToken token)
    {
        await ThumbnailGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            return await Task.Run(() => allowedCheck == null || allowedCheck(tile, true) == true
                ? loader(tile, token) : Task.FromResult<Bitmap?>(null), token).ConfigureAwait(false);
        }
        finally { ThumbnailGate.Release(); }
    }

    private Task PostFinishLoadAsync(int request, MediaLibraryTileRow row,
        bool cancelled, Exception? error, ThumbnailLoadRequest loading, Action<Bitmap>? release)
    {
        if (cancelled) Interlocked.Increment(ref _cancelledThumbnailLoadDispatcherPosts);
        else Interlocked.Increment(ref _completedThumbnailLoadDispatcherPosts);
        return Dispatcher.UIThread.InvokeAsync(
            () => FinishLoadAsync(request, row, loading.TakeBitmap(), cancelled, error, loading, release));
    }

    private bool IsLoadStillCurrent(int request, MediaLibraryTileRow row) =>
        request == _request && _visible && ReferenceEquals(DataContext, row);

    private async Task FinishLoadAsync(int request, MediaLibraryTileRow row, Bitmap? bitmap,
        bool cancelled, Exception? error, ThumbnailLoadRequest loading, Action<Bitmap>? release)
    {
        try
        {
            if (cancelled) return;
            if (error != null)
            {
                if (request == _request)
                    SetPreviewStatus(Texts.T(error is GalleryPreviewTooLargeException ? "archive.tooLarge" : "archive.previewUnavailable"));
                return;
            }
            if (!IsLoadStillCurrent(request, row)) return;
            // A configuration or catalog write can begin during decoding. Keep
            // the candidate offscreen while waiting, then check live permission
            // again on the dispatcher before assigning it to the tile.
            while (bitmap != null)
            {
                bool? allowed = Permission(waitForProfile: false);
                if (allowed == false) return;
                if (allowed == true) break;
                bool permitted = await Task.Run(() => Permission(waitForProfile: true) == true, loading.Token);
                if (!permitted || !IsLoadStillCurrent(request, row)) return;
            }
            RefreshThumbnailTreatment(resetReveal: false);
            if (CurrentThumbnailTreatment == BooruPreviewTreatment.Hide) return;
            if (bitmap != null && TryShowThumbnail(bitmap))
            {
                _bitmap = bitmap;
                bitmap = null;
            }
            ThumbnailWasCached = false;
            _tile.ShowThumbnail(_bitmap, arrivedAsync: true);
            if (_bitmap != null) PerformanceDiagnostics.Record("media.tile.thumbnail", "decoded");
            SetPreviewStatus(_bitmap == null ? Texts.T("archive.previewUnavailable") : string.Empty);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (request == _request)
                SetPreviewStatus(Texts.T(ex is GalleryPreviewTooLargeException ? "archive.tooLarge" : "archive.previewUnavailable"));
        }
        finally
        {
            Discard(bitmap, release ?? ThumbnailRelease);
            if (ReferenceEquals(_loading, loading))
            {
                _loading = null;
                _tile.SetLoading(false);
                loading.Release();
            }
            loading.ReleasePending();
        }

        bool? Permission(bool waitForProfile) =>
            ThumbnailAllowed is { } check ? check(row.Tile, waitForProfile) : true;
    }

    private ThumbnailLoadRequest BeginThumbnailRequest()
    {
        using var phase = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.ThumbnailRequest);
        ThumbnailLoadRequest loading = new();
        _loading = loading;
        _tile.SetLoading(true);
        SetPreviewStatus(string.Empty);
        Interlocked.Increment(ref _pendingLoads);
        return loading;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Reference-counted: the tile and the async load each hold one reference; Release() disposes the token source when the last one drops.")]
    private sealed class ThumbnailLoadRequest
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly CancellationToken _token;
        private Bitmap? _bitmap;
        private int _refs = 2; // One reference for the tile (_loading / Reset), one for the async load workflow.
        private int _pendingReleased;

        internal ThumbnailLoadRequest() => _token = _cts.Token;

        internal CancellationToken Token => _token;

        internal void HoldBitmap(Bitmap? bitmap) => Interlocked.Exchange(ref _bitmap, bitmap);

        internal Bitmap? TakeBitmap() => Interlocked.Exchange(ref _bitmap, null);

        internal void ReleasePending()
        {
            if (Interlocked.Exchange(ref _pendingReleased, 1) == 0)
                Interlocked.Decrement(ref _pendingLoads);
        }

        // CancelAsync marks the token immediately. Keep the tile's reference until callbacks
        // (including the decoder and semaphore wait) have finished away from scroll layout.
        internal async Task CancelAndReleaseAsync()
        {
            try { await _cts.CancelAsync().ConfigureAwait(false); }
            catch (AggregateException error) { Serilog.Log.Warning(error, "A thumbnail cancellation callback failed"); }
            finally { Release(); }
        }

        internal void Release()
        {
            if (Interlocked.Decrement(ref _refs) == 0) _cts.Dispose();
        }
    }

    private void Discard(Bitmap? bitmap) => Discard(bitmap, ThumbnailRelease);

    private static void Discard(Bitmap? bitmap, Action<Bitmap>? release)
    {
        if (bitmap == null) return;
        if (release != null) release(bitmap); else bitmap.Dispose();
    }

    private static bool TryShowThumbnail(Bitmap bitmap) => PreviewPixelBudget.Shared.TryShow(bitmap, PreviewOwner.MediaGrid,
        direct: MediaTileThumbnails.Cache.LeasesOf(bitmap) == 0);

    internal void RefreshThumbnailTreatment(bool resetReveal = true)
    {
        bool wasHidden = _tile.PresentedThumbnailTreatment == BooruPreviewTreatment.Hide;
        // An unbound container has already released its picture and needs no privacy overlay.
        BooruPreviewTreatment treatment = DataContext is MediaLibraryTileRow ? CurrentThumbnailTreatment : BooruPreviewTreatment.Show;
        if (treatment != BooruPreviewTreatment.Show)
        {
            HoverPreview?.Clear(_tile.PictureSlot);
            ResetLocalPreviewPrivacy();
        }
        _tile.SetPreviewTreatment(treatment, resetReveal);
        BindLocalPreviewPrivacy(treatment);
        if (treatment == BooruPreviewTreatment.Hide)
        {
            if (_bitmap != null || _loading != null) Reset();
        }
        else if (wasHidden && resetReveal && _visible) StartLoad();
    }

    // A grouped thumbnail may have taken a poster or warm handover from a second occurrence.
    // Until the loader reports its source, keep that thumbnail's reveal within its own slot.
    internal static GalleryAssetKey? LocalPreviewAsset(MediaLibraryTile tile) =>
        tile.Occurrences.Count == 1 && tile.Entry is { Directory: { } directory, AssetId: { } assetId } entry
            ? new GalleryAssetKey(entry.Thread, directory, assetId) : null;

    internal void RefreshLocalPreviewPrivacy()
    {
        BooruPreviewTreatment treatment = CurrentThumbnailTreatment;
        if (_localThumbnail is not null && treatment != BooruPreviewTreatment.Show)
            RefreshThumbnailTreatment();
        else BindLocalPreviewPrivacy(treatment);
        Present();
    }

    private void BindLocalPreviewPrivacy(BooruPreviewTreatment treatment)
    {
        if (LocalPreviewPolicy.Get(this) is not { IsActive: true } policy
            || !_visible || DataContext is not MediaLibraryTileRow row || treatment != BooruPreviewTreatment.Show)
        {
            ResetLocalPreviewPrivacy();
            return;
        }
        if (ReferenceEquals(_localThumbnailRow, row)) return;
        ResetLocalPreviewPrivacy();
        if (this.FindAncestorOfType<ListBoxItem>() is not { } focusHost) return;
        LetterboxPanel slot = (LetterboxPanel)_tile.PictureSlot;
        _previousPictureHost = slot.PictureHost;
        Control picture = _previousPictureHost ?? slot.Children.OfType<Image>().First();
        LocalPreviewIdentity identity = new(LocalPreviewAsset(row.Tile),
            row.Entry is { Sha256: { } sha, Length: { } length } ? new LocalPreviewVersion(sha, length) : null);
        LocalPreviewBinding binding = new(identity, BooruPreviewTreatment.Show,
            () => _visible && _bitmap != null && ReferenceEquals(DataContext, row)
                && CurrentThumbnailTreatment == BooruPreviewTreatment.Show && StillAllowed(row));
        _localThumbnail = LocalPreviewPresentation.Bind(null, policy, binding, slot, picture, slot, focusHost,
            hint: BooruPreviewHint.Badge);
        if (_localThumbnail != null) _localThumbnail.PictureExposureChanged += Present;
        _localThumbnailRow = row;
        slot.PictureHost = _localThumbnail?.PictureHost ?? _previousPictureHost;
    }

    private void ResetLocalPreviewPrivacy()
    {
        if (_localThumbnail is not { } preview) return;
        _localThumbnail = null;
        _localThumbnailRow = null;
        preview.PictureExposureChanged -= Present;
        preview.Dispose();
        ((LetterboxPanel)_tile.PictureSlot).PictureHost = _previousPictureHost;
        _previousPictureHost = null;
    }

    /// <summary>
    /// Gives up the preview this tile shows, with its lease, for the page to hand to whichever tile shows the same bytes after a row swap
    /// (<see cref="ThumbnailHandover"/>); the tile is empty afterwards. Null while it shows none.
    /// </summary>
    internal (MediaLibraryTile Tile, Bitmap Bitmap)? TakeShownThumbnail()
    {
        if (_bitmap is not { } bitmap || DataContext is not MediaLibraryTileRow row) return null;
        PreviewPixelBudget.Shared.Withdraw(bitmap, PreviewOwner.MediaGrid);
        _bitmap = null; // not discarded: the lease moves to the caller after Reset closes the hover
        Reset();
        return (row.Tile, bitmap);
    }

    private void Reset()
    {
        HoverPreview?.Clear(_tile.PictureSlot);
        ++_request;
        if (_loading is { } loading)
        {
            _loading = null;
            OpenActions.Start(loading.CancelAndReleaseAsync, "media.thumbnail.cancel");
        }
        _tile.SetLoading(false);
        _tile.Thumbnail = null;
        ResetLocalPreviewPrivacy();
        if (_bitmap is { } bitmap)
        {
            PreviewPixelBudget.Shared.Withdraw(bitmap, PreviewOwner.MediaGrid);
            Discard(bitmap);
        }
        _bitmap = null;
        ThumbnailWasCached = false;
        MediaLibraryTileRow? row = DataContext as MediaLibraryTileRow;
        SetPreviewStatus(row?.Entry.Presence == MediaLibraryPresence.Missing ? Texts.T("media.tile.missing") : string.Empty);
    }
}

using System;
using System.Collections.Generic;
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
using MeowChan.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

internal sealed partial class GalleryViewer
{
    internal const string PostDecisionName = "GalleryPostDecision";
    private int _postTagChipLimit = Config.GalleryPostTagChipLimitDefault;
    /// <summary>The most tags the Post segment lists as chips; the rest is one "+N more" chip (the full list is one click away in Tags).
    /// A setting (<see cref="Config.GalleryPostTagChipLimit"/>, clamped to its range); a changed value rebuilds the open panel.</summary>
    internal int PostTagChipLimit
    {
        get => _postTagChipLimit;
        set
        {
            int limit = Math.Clamp(value, Config.GalleryPostTagChipLimitMinimum, Config.GalleryPostTagChipLimitMaximum);
            if (limit == _postTagChipLimit) return;
            _postTagChipLimit = limit;
            if (_entry != null) UpdateContext(); // an open Post segment lists its tags again
        }
    }

    private MediaInfoSection? _galleryPostSection;
    private MediaInfoSection? _galleryTagsSection;
    internal MediaSectionPreferences PostSectionPreferences { get; set; } = MediaSectionPreferences.GalleryDefaults;
    internal Action<MediaSectionPreferences>? SavePostSectionPreferences { get; init; }
    internal Func<ReaderSpoilerMode>? ReadPostSectionSpoilers { get; init; }

    private MediaInfoSection CreateGalleryPostDisclosure()
    {
        MediaInfoSection section = new(MediaInfoSectionKind.Post, "media.sections.post");
        section.Restore(PostSectionPreferences.PostExpanded);
        section.ExpandedChanged = open =>
        {
            if (!open) ClearGalleryPostBody();
            PostSectionPreferences = PostSectionPreferences with { PostExpanded = open };
            SavePostSectionPreferences?.Invoke(PostSectionPreferences);
        };
        return section;
    }

    private MediaInfoSection GalleryPostFooter(MediaInfoSectionKind kind, string key, Func<Control> build)
    {
        MediaInfoSection section = new(kind, key);
        bool file = kind == MediaInfoSectionKind.File;
        section.Restore(file ? PostSectionPreferences.FileExpanded : PostSectionPreferences.TagsExpanded);
        section.ExpandedChanged = open =>
        {
            PostSectionPreferences = file ? PostSectionPreferences with { FileExpanded = open }
                : PostSectionPreferences with { TagsExpanded = open };
            SavePostSectionPreferences?.Invoke(PostSectionPreferences);
        };
        section.Present(build);
        return section;
    }

    private void ClearGalleryInfoSections()
    {
        if (_postTagsSlot != null) _postTagsSlot.Content = null;
        _galleryPostSection?.Clear();
        _galleryTagsSection?.Clear();
        _galleryTagsSection = null;
        _postLabel?.InvalidateTarget();
    }

    private bool CanExposeGallerySections => _interactionAvailable && !_terminalRetirement && !_viewerInteractionStopped
        && !_detailsPending && !_mediaFailed && !_navigationPending
        && _watcherGalleryTreatment == BooruPreviewTreatment.Show && GalleryPostPrivacy?.IsActive != true && _entry is { } entry && AllowsMedia?.Invoke(entry) != false;

    private void RefreshGallerySectionsPrivacy()
    {
        if (!CanExposeGallerySections)
        {
            ClearPostSections();
            _contextDirty = true;
        }
        else EnsureContextCurrent();
    }

    private MediaPostRepliesView? _galleryPostReplies;
    internal MediaPostReader? GalleryPostReader { get; init; }
    internal Func<MediaPostReadingOptions?>? GalleryPostReadingOptions { get; init; }
    internal LocalPreviewPolicy? GalleryPostPrivacy { get; init; }
    internal Func<ResourceId, bool>? GalleryPostPixelsAllowed { get; init; }
    internal Action<MediaPostCapture>? GalleryReplyReadRequested { get; init; }
    internal Action<GalleryEntry>? GalleryReplyMediaRequested { get; init; }

    private MediaPostRepliesView? BuildGalleryPostReplies(GalleryEntry entry)
    {
        if (GalleryPostReader == null || entry.Post == null) return null;
        MediaPostRepliesView replies = new(includeOpening: false)
        {
            Name = "GalleryIncomingReplies",
            MaxHeight = WorkspaceMetrics.MediaFactStackWidth,
            Reader = GalleryPostReader,
            Options = GalleryPostReadingOptions,
            AllowsMedia = medium => AllowsMedia?.Invoke(medium) != false && GalleryPostPixelsAllowed?.Invoke(medium.Key.Thread) != false,
            ReadRequested = capture => { PauseSlideshow(pauseVideo: false); GalleryReplyReadRequested?.Invoke(capture); },
            MediaRequested = medium => { PauseSlideshow(pauseVideo: false); GalleryReplyMediaRequested?.Invoke(medium); }
        };
        IDisposable? privacy = null;
        replies.AttachedToVisualTree += (_, _) =>
        {
            privacy = GalleryPostPrivacy?.AttachTo(replies);
            RefreshGalleryPostReplies();
        };
        replies.DetachedFromVisualTree += (_, _) =>
        {
            privacy?.Dispose();
            privacy = null;
        };
        return _galleryPostReplies = replies;
    }

    private void RefreshGalleryPostReplies()
    {
        if (_galleryPostReplies is not { } replies) return;
        if (!_interactionAvailable || !PostContextVisible || _entry?.Post is not { } post)
        {
            replies.Clear();
            return;
        }
        replies.Select(new(_entry.Key.Thread, post.PostId));
    }

    internal void InvalidateGalleryPostReplies()
    {
        _galleryPostReplies?.Clear();
        RefreshGalleryPostReplies();
    }

    private GalleryDecisionRow? _postDecision;
    private MediaColorLabelEditor? _postLabel;
    private StackPanel? _postDecisionSection;
    private ScrollViewer? _postTagsSlot;
    private readonly TextBlock _postRatingError = new() { Name = "GalleryPostRatingError", Classes = { "workspace-error" },
        TextWrapping = TextWrapping.Wrap, IsVisible = false };

    /// <summary>The favourite and rating row of the Post segment (null until the segment was first built).</summary>
    internal GalleryDecisionRow? PostDecisionRow => _postDecision;

    // What the Post row shows: the viewer's own state (this medium only; the marked media belong to the Tags segment's row). The row stays usable
    // while a write is under way so the focus is not lost under a keyboard user; its requests are ignored then (OnPostRatingRequested).
    private GalleryDecisionView PostDecisionView() => ReadMediaDetails != null && !_hasPresentedDetails ? GalleryDecisionView.Empty
        : new(1, _favoriteSelected ? GalleryDecisionCoverage.All : GalleryDecisionCoverage.None,
        _ratingValue, false, _entry != null && !_terminalRetirement && _favoriteKnown && (_ratingAvailable || _ratingPending));

    private Control PostDecisionSection()
    {
        if (_postDecision == null)
        {
            _postDecision = new GalleryDecisionRow(PostDecisionName, compact: true)
            { KeyContext = "gallery", ReserveNoticeSpace = ReadMediaDetails != null, CanChange = () => !_detailsPending };
            _postDecision.UseGallerySidebarChrome();
            _postDecision.FavoriteRequested += OnPostFavoriteRequested;
            _postDecision.RatingRequested += OnPostRatingRequested;
            // An assertive live region: a failed write is said at once, the next click on a star tries again (the dialog's retry is gone).
            AutomationProperties.SetLiveSetting(_postRatingError, AutomationLiveSetting.Assertive);
            _postDecisionSection = new StackPanel { Name = "GalleryPostDecisionSection", Spacing = 4,
                Children = { _postDecision, _postRatingError } };
        }
        if (LabelSetRequested != null && _entry is { } entry)
        {
            if (_postLabel == null)
            {
                _postLabel = new("GalleryPostColorLabel");
                _postLabel.UseDotOnly();
                _postDecision.AttachLabelButton(_postLabel);
            }
            int generation = _contextGeneration;
            long association = AssociationRevision;
            bool Current() => generation == _contextGeneration && association == AssociationRevision
                && ReferenceEquals(entry, _entry) && PostContextVisible && CanExposeGallerySections && CanRequestFavorite;
            _postLabel.Configure(Current, _hasPresentedDetails || ReadMediaDetails == null, _labelColor,
                color => { LabelSetRequested?.Invoke(entry, color); return Task.CompletedTask; }, VerifyAsync);

            async Task<bool> VerifyAsync()
            {
                try
                {
                    await using var stream = await GallerySidebarOriginal.OpenAsync(entry, _sessionCancellation);
                    return true;
                }
                catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException
                    || error is OperationCanceledException && _sessionCancellation.IsCancellationRequested) { return false; }
            }
        }
        RefreshPostDecision();
        return _postDecisionSection!;
    }

    /// <summary>Shows the viewer's favourite and rating (and the error of a failed write) in the Post row without rebuilding the segment.</summary>
    internal void RefreshPostDecision()
    {
        if (_postDecision == null || _detailsPending) return;
        // The panel replaces the corner heart as soon as the Post row is shown. Rating reads can fail independently of favourites.
        bool favoriteAvailable = _entry != null && _favoriteKnown && !_terminalRetirement;
        _postDecision.Show(PostDecisionView(), favoriteAvailable: favoriteAvailable);
        string? error = _ratingError;
        string text = string.IsNullOrEmpty(error) ? string.Empty
            : MediaRatingText.FormatError(MediaRatingText.Catalog("media.rating.error.save"), error);
        if (_postRatingError.Text != text) _postRatingError.Text = text;
        _postRatingError.IsVisible = text.Length > 0;
    }

    private void OnPostFavoriteRequested(bool selected)
    {
        if (_favoritePending) { RefreshPostDecision(); return; } // a write is under way: the click is ignored and the focus stays
        ToggleFavorite();
    }

    private void OnPostRatingRequested(int? value)
    {
        if (_entry == null || _ratingPending || !_ratingAvailable) { RefreshPostDecision(); return; }
        RatingSetRequested?.Invoke(_entry, value);
    }

    // ---- the tags of the shown medium ------------------------------------------------------------------------------------------

    private Control BuildPostTagsSection()
    {
        Control tags = BuildPostTagContent();
        if (ReadMediaDetails == null) return tags;
        if (_postTagsSlot == null)
        {
            ScrollViewer slot = _postTagsSlot = new()
            {
                Name = "GalleryPostTagsSlot", MaxHeight = WorkspaceMetrics.InputHeight * 4,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Focusable = false
            };
            slot.SizeChanged += (_, e) =>
            {
                if (e.WidthChanged) slot.ClearValue(HeightProperty);
            };
        }
        // Keep the laid-out chip area when the next medium brings more tags or a
        // notice. Its scroll content can change without shifting the facts below.
        if (double.IsNaN(_postTagsSlot.Height) && _postTagsSlot.Bounds.Height > 0)
            _postTagsSlot.Height = _postTagsSlot.Bounds.Height;
        _postTagsSlot.Content = tags;
        return _postTagsSlot;
    }

    private Control BuildPostTagContent()
    {
        StackPanel section = new() { Name = "GalleryPostTags", Spacing = 4 };
        IReadOnlyList<string>? names = _tagNames;
        int count = names?.Count ?? 0;
        section.Children.Add(new TextBlock { Name = "GalleryPostTagsCaption", Classes = { "workspace-meta" }, FontWeight = FontWeight.SemiBold,
            Text = count > 0 ? Texts.T("tags.media.buttonCount", count) : Texts.T("tags.media.button") });
        if (names == null)
        {
            // Unknown or not taggable: the reason, no link (the Tags segment is not offered either).
            if (!string.IsNullOrWhiteSpace(_tagsUnavailableReason))
                section.Children.Add(new TextBlock { Name = "GalleryPostTagsReason", Classes = { "workspace-meta" }, Text = _tagsUnavailableReason,
                    TextWrapping = TextWrapping.Wrap });
            return section;
        }
        if (count == 0)
            section.Children.Add(new TextBlock { Name = "GalleryPostTagsEmpty", Classes = { "workspace-meta" }, Text = Texts.T("tags.quick.assigned.empty"),
                TextWrapping = TextWrapping.Wrap });
        else
        {
            WrapPanel chips = new() { Name = "GalleryPostTagChips", ItemSpacing = 8, LineSpacing = 8 };
            // The chips are decoration of one line: a screen reader reads "Tags: a, b, c" once, not every chip.
            AutomationProperties.SetName(chips, Texts.T("tags.rowLabel", string.Join(", ", names)));
            AutomationProperties.SetAccessibilityView(chips, AccessibilityView.Content);
            int limit = _postTagChipLimit;
            foreach (string name in names.Take(limit)) chips.Children.Add(TagChip(name, more: false));
            if (count > limit) chips.Children.Add(TagChip(Texts.T("gallery.post.tags.more", count - limit), more: true));
            section.Children.Add(chips);
        }
        return section;
    }

    private static Border TagChip(string text, bool more)
    {
        Border chip = WorkspaceChips.CreateBadge(more ? "GalleryPostTagsMore" : "GalleryPostTag", text, compact: true);
        ((TextBlock)chip.Child!).TextWrapping = TextWrapping.Wrap;
        if (more) WorkspaceChips.MarkTagPill(WorkspaceChips.MarkOffered(chip));
        else WorkspaceChips.MarkTagPill(WorkspaceChips.MarkOwn(chip), WorkspaceChips.TagPillAssigned);
        ToolTip.SetTip(chip, text);
        AutomationProperties.SetAccessibilityView(chip, AccessibilityView.Raw);
        return chip;
    }

    // ---- R and "Rate and tag…": the Tags segment with the tag field focused -------------------------------------------------------

    /// <summary>The medium shown can be rated or tagged now (the "Rate and tag" command and its menu entry are available).</summary>
    internal bool CanRateAndTag => _entry != null && !_terminalRetirement && (_ratingAvailable || CanOpenTagPanel);

    private bool CanOpenTagPanel => _entry != null && _tagNames != null && CanRequestFavorite;

    /// <summary>
    /// R and the menu entry "Rate and tag…" (review 15.11.): the combined surface of the gallery is the Tags segment, favourite and stars on top
    /// and the tag field under them. It opens when it is closed (the Post segment gives way to it), and its tag field takes the focus. A medium
    /// that cannot be tagged has no Tags segment: its Post segment's stars take the focus instead (<see cref="FocusRatingStars"/>).
    /// </summary>
    internal void RequestRateAndTag()
    {
        if (_entry == null || _terminalRetirement) return;
        if (_detailsPending) return;
        NavigationMethod method = WorkspaceFocusInput.Current;
        // Neither the stars nor the tags can open (ratings unreadable or a write pending, no tags): the reason the menu entry shows, never silence.
        if (!CanRateAndTag) { ExplainBlocked(_tagsUnavailableReason ?? MeowChan.Desktop.MediaActions.MediaMenuReasons.Unavailable); return; }
        if (!_tagPanelOpen && CanOpenTagPanel) RequestTags(); // the owner opens the tag panel into the Tags slot (ShowTagPanel), synchronously
        if (_tagPanelOpen && _tagSurface != null) { _tagSurface.FocusField(method); return; }
        if (FocusRatingStars(method)) return;
        // Neither the stars nor the field took the keyboard: once more after the panel that just opened was laid out, then say why instead of a key that
        // did nothing (audit 16.11.2026).
        GalleryEntry? asked = _entry;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_terminalRetirement || _entry == null || _detailsPending || !ReferenceEquals(_entry, asked)) return;
            if (_tagPanelOpen && _tagSurface != null) { _tagSurface.FocusField(method); return; }
            if (FocusRatingStars(method)) return;
            ExplainBlocked(_tagsUnavailableReason ?? MeowChan.Desktop.MediaActions.MediaMenuReasons.Unavailable);
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Moves the focus to the checked star (star 1 while unrated) of the panel. Panel closed: the Post segment opens first.
    /// The Tags segment open: it stays and its row's stars take the focus (switching would drop the marked-media context). False when no
    /// panel can take the focus.
    /// </summary>
    internal bool FocusRatingStars(NavigationMethod method = NavigationMethod.Unspecified)
    {
        if (_entry == null || _terminalRetirement || _detailsPending || !_ratingAvailable) return false;
        if (_tagPanelOpen && _decisionRow is { } tagsRow) return _contextOpen && tagsRow.FocusRating(method);
        if (!_contextOpen) SetContextOpen(true); // notify: R is an explicit open, the saved panel-open preference follows like the Post toggle
        if (!_contextOpen || _tagPanelOpen) return false;
        EnsureContextCurrent();
        return _postDecision is { } row && row.FocusRating(method);
    }

    // Keys of a focused star: Left/Right/Home/End rove along the group (never read as "previous / next medium"), Esc returns the focus to
    // the picture and leaves the panel open. Both rows (Post and Tags) behave alike.
    private bool RouteDecisionRowKey(KeyEventArgs e)
    {
        if (!_contextOpen) return false;
        foreach (GalleryDecisionRow? row in new[] { _postDecision, _decisionRow })
        {
            if (row == null || !row.IsKeyboardFocusWithin || !row.IsRatingFocused) continue;
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None) { FocusGallerySurface(); e.Handled = true; return true; }
            if (row.RouteStarKey(e)) { e.Handled = true; return true; }
        }
        return false;
    }
}

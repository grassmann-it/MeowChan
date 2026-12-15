using System;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Layout;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

/// <summary>Why a favorite star that cannot be used right now is off (the tooltip names it): not known yet, or the favorites file is unreadable.</summary>
internal enum FavoriteStarHold
{
    /// <summary>No specific reason: the medium has no saved version.</summary>
    None,
    /// <summary>The saved files of the thread are still being scanned: dimmed, "checking" instead of a permanent-looking "not saved".</summary>
    Loading,
    /// <summary>The favorites file could not be read: disabled for the session, the reason and where to look in the tooltip.</summary>
    Unreadable
}

internal sealed class ArchiveFavoriteButton : ToggleButton
{
    /// <summary>
    /// The style class that gives the button its own hit surface (WorkspaceStyles: a transparent fill at rest, Hover under the pointer, muted and
    /// without a fill while unavailable). The star drawing is no hit target (<see cref="MeowChan.Desktop.Controls.FavoriteStar"/>), and the
    /// toggle theme leaves the fill unset: without the class a real pointer went through the star to the post card, so the star of a post's
    /// file line and of the sidebar's header did nothing (review 15.11.2026); only a routed Click (the old smokes) reached it.
    /// </summary>
    internal const string StarClass = "favorite-star";
    internal string TintToken { get; init; } = MeowChan.Desktop.Controls.FavoriteStar.Token;
    internal bool UseStarGlyph { get; init; }
    private bool _useOverlayTint;

    internal bool UseOverlayTint
    {
        get => _useOverlayTint;
        set
        {
            if (_useOverlayTint == value) return;
            _useOverlayTint = value;
            Refresh();
        }
    }

    /// <summary>
    /// Styled as a ToggleButton: a style selector names the exact style key, so without this neither "ToggleButton.favorite-star" nor the tiles'
    /// "ToggleButton.tile-favorite" ever matched this subclass, and its fill stayed unset (no hit surface, see <see cref="StarClass"/>).
    /// </summary>
    protected override Type StyleKeyOverride => typeof(ToggleButton);
    private Func<bool>? _available;
    private Func<bool>? _marked;
    private Func<Task>? _toggle;
    private bool _running;
    private bool _displayedMarked;
    internal Func<bool>? CanChange { get; set; }
    // A reusable sidebar star shares the current medium's write state with its rating buttons.
    internal Func<bool>? TargetSaving { get; set; }
    private bool Saving => TargetSaving?.Invoke() ?? _running;
    private string? _caption;
    internal void SetCaption(string? caption)
    {
        if (_caption == caption) return;
        _caption = caption;
        Refresh();
    }

    private Func<string?>? _errorSource;
    private Func<FavoriteStarHold>? _hold;
    private string? _error;
    private bool _failed;
    private string? _shownError;

    /// <summary>
    /// The execution context whose keys the tooltip names (EffectiveShortcutBindings.ExecutionContexts): every star of this kind sits in the reader (a post's
    /// file line, the media sidebar, the Media tab's tiles), whose keys run in "reader".
    /// </summary>
    internal string KeyContext { get; set; } = "reader";

    internal ArchiveFavoriteButton()
    {
        Name = "ArchiveMediaFavorite";
        AutomationProperties.SetAutomationId(this, Name);
        Focusable = false;
        IsTabStop = false;
        Padding = new Avalonia.Thickness(8);
        CommandBindings.Apply(this, "favorites.toggle", iconOnly: true);
        // One tooltip source (Refresh): a rebinding re-runs Refresh instead of the catalog's "Add / remove favorite · F", which used to replace the
        // star's own tip (and its name) until the next refresh.
        CommandBindings.ObservePresentation(this, Refresh);
        Theming.ThemeRuntime.FollowApplied(this, () => { if (_useOverlayTint) Refresh(); });
        Classes.Add(StarClass);
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Assertive);
        Click += async (_, e) =>
        {
            e.Handled = true;
            if (CanChange?.Invoke() == false)
            {
                IsChecked = _displayedMarked;
                return;
            }
            if (Saving || _available?.Invoke() != true || _toggle is not { } toggle) return;
            _error = null;
            IsChecked = _marked?.Invoke() == true;
            _running = true; IsEnabled = false;
            Refresh(); // pending: disabled, named "… · saving" until the write returns
            try { await toggle(); }
            catch (Exception error)
            {
                if (TargetSaving == null || ReferenceEquals(toggle, _toggle)) _error = error.Message;
            }
            finally { _running = false; Refresh(); }
        };
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.Handled && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            this.FindAncestorOfType<ListBoxItem>()?.Focus(NavigationMethod.Pointer);
        base.OnPointerPressed(e);
    }

    internal void Configure(Func<bool>? available, Func<bool>? marked, Func<Task>? toggle, Func<string?>? error = null, Func<FavoriteStarHold>? hold = null)
    { _available = available; _marked = marked; _toggle = toggle; _errorSource = error; _hold = hold; Refresh(); }

    /// <summary>
    /// The star of a reader attachment. It asks the row each time instead of keeping the callbacks the row has now: the page wires (and rewires) a row's
    /// favourite once its saved files are known, often after the star was shown, and a star with copied callbacks then stayed disabled or pointed at
    /// an earlier scan (the "star that does nothing" of the media sidebar, review 15.11.2026).
    /// </summary>
    internal void Configure(ArchiveAttachmentRow? row)
    {
        if (row == null) { Configure(null, null, null); return; }
        var (available, marked, toggle, error) = Callbacks(row);
        Configure(available, marked, toggle, error, () => row.FavoriteHold?.Invoke() ?? FavoriteStarHold.None);
    }

    /// <summary>The star of an archive media tile, read from the row the same way as <see cref="Configure(ArchiveAttachmentRow?)"/>.</summary>
    internal void Configure(ArchiveAssetRow? row)
    {
        if (row == null) { Configure(null, null, null); return; }
        Configure(() => row.FavoriteAvailable?.Invoke() == true, () => row.IsFavorite?.Invoke() == true,
            () => row.ToggleFavoriteAsync?.Invoke() ?? Task.CompletedTask, () => row.FavoriteError?.Invoke(),
            () => row.FavoriteHold?.Invoke() ?? FavoriteStarHold.None);
    }

    /// <summary>The star's callbacks for a reader attachment: each asks the row's callback of the moment (tests read them without a control).</summary>
    internal static (Func<bool> Available, Func<bool> Marked, Func<Task> Toggle, Func<string?> Error) Callbacks(ArchiveAttachmentRow row) =>
        (() => row.FavoriteAvailable?.Invoke() == true, () => row.IsFavorite?.Invoke() == true,
            () => row.ToggleFavoriteAsync?.Invoke() ?? Task.CompletedTask, () => row.FavoriteError?.Invoke());

    // Availability also owns the callbacks' lifetime: a queued layout or toggle completion
    // may refresh a control after its page has ended and released the session.
    internal static (bool Available, bool Marked, string? Error) ReadState(
        Func<bool>? available, Func<bool>? marked, Func<string?>? error)
    {
        if (available?.Invoke() != true) return (false, false, null);
        return (true, marked?.Invoke() == true, error?.Invoke());
    }

    /// <summary>The tooltip and name of a star that is off for <paramref name="hold"/> (the reason, never a permanent-looking "not saved" for a state that is only pending).</summary>
    internal static string HoldText(FavoriteStarHold hold) => hold switch
    {
        FavoriteStarHold.Loading => Texts.T("archive.favoriteLoading"),
        FavoriteStarHold.Unreadable => Texts.T("archive.favoritesUnreadable"),
        _ => Texts.T("archive.notSaved")
    };

    internal void Refresh()
    {
        if (CanChange?.Invoke() == false) return;
        var state = ReadState(_available, _marked, _errorSource);
        bool marked = _displayedMarked = state.Marked;
        // Only a star that is off has a reason; an available one never asks (the callback belongs to the row's wiring, which may already be gone).
        FavoriteStarHold hold = state.Available ? FavoriteStarHold.None : _hold?.Invoke() ?? FavoriteStarHold.None;
        if (!state.Available || _errorSource != null) _error = state.Error;
        IsEnabled = !Saving && state.Available;
        IsChecked = marked;
        Border star = MeowChan.Desktop.Controls.FavoriteStar.Create(marked, tinted: _error == null, token: TintToken, starGlyph: UseStarGlyph,
            overlayColor: _useOverlayTint && _error == null
                ? (UseStarGlyph ? VideoPlayMark.CurrentRatingColor : VideoPlayMark.CurrentFavoriteColor) : null);
        // Dimmed while the saved copy is still being looked up, as the thread star is while its state loads.
        if (hold == FavoriteStarHold.Loading) star.Opacity = 0.5;
        Content = _caption == null ? star : new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center,
            Children = { star, new TextBlock { Text = _caption, VerticalAlignment = VerticalAlignment.Center } }
        };
        // A failed write keeps the star in place: an error edge plus the reason in the tooltip, which
        // opens once for a new error, instead of a text block that pushes the card layout apart.
        bool failed = _error != null;
        if (failed != _failed)
        {
            _failed = failed;
            if (failed)
            {
                this[!BorderBrushProperty] = new DynamicResourceExtension(
                    string.Equals(TintToken, "Reader.Favorite", StringComparison.Ordinal) ? "Reader.Error" : "Workspace.Error");
                BorderThickness = new Avalonia.Thickness(1.5);
            }
            else { ClearValue(BorderBrushProperty); ClearValue(BorderThicknessProperty); }
        }
        // The name says what a click does; the tooltip adds the keys that do the same here (FavoriteKeys.Tooltip, one line). A write in flight
        // ("saving") and a medium that is not saved say so instead of the keys.
        string label = Texts.T(marked ? "viewer.favorite.remove" : "viewer.favorite.add");
        string description = _error != null ? label + ": " + _error : Saving ? label + " · " + Texts.T("gallery.saving")
            : IsEnabled ? label : HoldText(hold);
        string tip = _error == null && IsEnabled ? FavoriteKeys.Tooltip(marked, KeyContext) : description;
        ToolTip.SetShowOnDisabled(this, true);
        ToolTip.SetTip(this, tip);
        AutomationProperties.SetName(this, description);
        AutomationProperties.SetHelpText(this, tip);
        if (_error != null && !string.Equals(_error, _shownError, StringComparison.Ordinal))
        {
            _shownError = _error;
            Dispatcher.UIThread.Post(() =>
            {
                if (_error == _shownError && this.IsAttachedToVisualTree() && IsEffectivelyVisible) ToolTip.SetIsOpen(this, true);
            }, DispatcherPriority.Loaded);
        }
        else if (_error == null) _shownError = null;
    }
}

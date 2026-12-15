using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Favorites;
using MeowChan.Ratings;

namespace MeowChan.DesktopSmoke;

// Ratings group: the ratings manager (the single-asset rating dialog is gone, review 15.11.). Save/remove/load
// failures appear in the local error strip; the action footer stays fixed.
internal static partial class DialogFrameChecks
{
    private static readonly TimeSpan RatingDeadline = TimeSpan.FromSeconds(20);

    private static async partial Task RunRatingsAsync(MainWindow owner)
    {
        string language = Texts.Language;
        try
        {
            if (!DialogGallery.Active) Texts.SetLanguage("en");
            await RatingsManagerFrameAsync(owner);
            await RatingsManagerLoadErrorFrameAsync(owner);
        }
        finally { Texts.SetLanguage(language); }
    }

    private static async Task RatingsManagerFrameAsync(MainWindow owner)
    {
        MediaRatingEntry[] entries = Enumerable.Range(0, 40).Select(index => new MediaRatingEntry(RatingFrameKey("m" + index), 1 + index % 5)).ToArray();
        using MediaRatingsManagerDialog manager = new(RatingFrameHost(entries, disposed: false));
        Task shown = manager.ShowDialog(owner);
        try
        {
            await Program.WaitUntilAsync(() => manager.IsVisible);
            ListBox list = Part<ListBox>(manager, "MediaRatingsList", "ratings manager");
            await Program.WaitUntilAsync(() => list.ItemCount == entries.Length);
            list.SelectedIndex = 0;
            await Settle();
            Require(Find<Control>(manager, DialogFrame.ErrorStripName) is { IsVisible: false },
                "ratings manager: error strip visible without an error.");
            TextBlock identitySummary = Part<TextBlock>(manager, "MediaRatingsIdentitySummary", "ratings manager");
            TextBox identityDetails = Part<TextBox>(manager, "MediaRatingsIdentity", "ratings manager");
            DisclosureButton detailsToggle = Part<DisclosureButton>(manager, "MediaRatingsIdentityDetailsToggle", "ratings manager");
            Require(identitySummary.IsEffectivelyVisible
                && !(identitySummary.Text ?? string.Empty).Contains(entries[0].Key.Sha256, StringComparison.Ordinal)
                && !identityDetails.IsEffectivelyVisible,
                "ratings manager: checksum appeared in the summary before Details was opened.");
            await VerifyFrameAsync(manager, "ratings/manager normal", "ratings-manager-normal");
            await RatingResizeAsync(manager, manager.MinWidth, manager.MinHeight);
            await VerifyFrameAsync(manager, "ratings/manager minimum", "ratings-manager-minimum");
            Require(identitySummary.IsEffectivelyVisible
                && !identityDetails.IsEffectivelyVisible
                && Part<Button>(manager, "MediaRatingsRemove", "ratings manager").IsEffectivelyVisible,
                "ratings manager: identity summary or remove action hidden at minimum size.");
            detailsToggle.IsChecked = true;
            await Settle();
            Require(identityDetails.IsEffectivelyVisible && identityDetails.Text == MediaRatingText.Checksum(entries[0].Key),
                "ratings manager: Details toggle did not reveal the SHA-256 checksum.");
            detailsToggle.IsChecked = false;
            await Settle();
            Require(!identityDetails.IsEffectivelyVisible, "ratings manager: closing Details did not hide the checksum.");
            RatingKey(manager, Key.Escape);
            await shown.WaitAsync(RatingDeadline);
        }
        finally
        {
            if (manager.IsVisible) manager.Close();
            await shown.WaitAsync(RatingDeadline);
        }
    }

    private static async Task RatingsManagerLoadErrorFrameAsync(MainWindow owner)
    {
        // The inert host is marked disposed, so the open-time read fails without touching any store.
        DesktopSessionHost host = RatingFrameHost(Array.Empty<MediaRatingEntry>(), disposed: true);
        using MediaRatingsManagerDialog manager = new(host);
        Task shown = manager.ShowDialog(owner);
        try
        {
            await Program.WaitUntilAsync(() => manager.IsVisible
                && !string.IsNullOrEmpty(Part<TextBlock>(manager, "MediaRatingsError", "ratings manager error").Text));
            string label = Texts.T("media.rating.error.load") + " " + Texts.T("dialog.error.sessionEnding");
            await VerifyErrorStripAsync(manager, "ratings/manager load error normal", label);
            Capture(manager, "ratings-manager-error");
            await RatingResizeAsync(manager, manager.MinWidth, manager.MinHeight);
            await VerifyErrorStripAsync(manager, "ratings/manager load error minimum", label);
            string raw = "ObjectDisposedException: " + new ObjectDisposedException(typeof(DesktopSessionHost).FullName).Message;
            await VerifyErrorDetailsAsync(manager, "ratings/manager load error minimum", raw);
            RatingFrameField(host, "_disposed").SetValue(host, false);
            SmokeActionClick.Execute(Part<Button>(manager, "MediaRatingsReload", "ratings manager load error"));
            await Program.WaitUntilAsync(() => !Part<Control>(manager, DialogFrame.ErrorStripName, "ratings manager").IsEffectivelyVisible
                && Part<Control>(manager, "MediaRatingsSearch", "ratings manager").IsFocused);
            RatingFrameField(host, "_disposed").SetValue(host, true);
            manager.RefreshContentBoundary();
            await Settle();
            ToggleButton details = Part<ToggleButton>(manager, "DialogErrorDetails", "ratings manager load error");
            details.IsChecked = true;
            Require(details.Focus(), "ratings manager: details cannot receive keyboard focus.");
            RatingKey(details, Key.Escape);
            await shown.WaitAsync(RatingDeadline);
        }
        finally
        {
            if (manager.IsVisible) manager.Close();
            await shown.WaitAsync(RatingDeadline);
        }
    }

    // Same inert synthetic host as RatingLanguageRefreshChecks: only GetMediaRatings runs.
    private static DesktopSessionHost RatingFrameHost(IReadOnlyList<MediaRatingEntry> entries, bool disposed)
    {
        DesktopSessionHost host = (DesktopSessionHost)RuntimeHelpers.GetUninitializedObject(typeof(DesktopSessionHost));
        RatingFrameField(host, "_ratingEntries").SetValue(host, entries);
        RatingFrameField(host, "_disposed").SetValue(host, disposed);
        return host;
    }

    private static FieldInfo RatingFrameField(object owner, string name) =>
        owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException(owner.GetType().Name + " field missing: " + name);

    private static FavoriteAssetKey RatingFrameKey(string suffix) =>
        new(new("synthetic", "board", suffix), "media-" + suffix, "original", new string('a', 64));

    private static void RatingKey(Control target, Key key) => target.RaiseEvent(new KeyEventArgs
    {
        RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = KeyModifiers.None
    });

    private static async Task RatingResizeAsync(Window dialog, double width, double height)
    {
        dialog.Width = width; dialog.Height = height;
        await Program.WaitUntilAsync(() => Math.Abs(dialog.ClientSize.Width - width) <= 1 && Math.Abs(dialog.ClientSize.Height - height) <= 1);
        await Settle();
    }
}

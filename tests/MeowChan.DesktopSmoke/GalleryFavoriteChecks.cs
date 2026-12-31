using System.Reflection;
using Avalonia;
using MeowChan.Desktop.Feedback;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Favorites;

namespace MeowChan.DesktopSmoke;

// Real controls, real verified synthetic media and real disposable session store.
// This lane does not assert a Windows native-video overlay or physical keyboard.
internal static class GalleryFavoriteChecks
{
    internal static async Task HideControlsAsync(GalleryViewer viewer)
    {
        viewer.FocusGallerySurface();
        viewer.ConfigurePlayback(new(OverlayControls: false, MediaFocus: true));
        viewer.ConfigurePlayback(new(OverlayControls: true, AutoHideControls: true, MediaFocus: true));
        Control footer = viewer.GetGalleryVisualDescendants().OfType<Control>().Single(c => c.Name == "GalleryOverlayFooter");
        ToggleButton favorite = viewer.GetGalleryVisualDescendants().OfType<ToggleButton>().Single(c => c.Name == "GalleryFavorite");
        // Enabling the overlay starts it visible. Let the ordinary idle rule
        // hide it before exercising the first shortcut on the picture.
        Require(footer.IsEffectivelyVisible, "Enabling the controls must reveal the footer before idle.");
        await Program.WaitUntilAsync(() => !footer.IsVisible && !favorite.IsEffectivelyVisible && viewer.IsFocused,
            () => $"Waiting for idle hiding: footer={footer.IsVisible}, favorite={favorite.IsEffectivelyVisible}, focus={viewer.IsFocused}.");
    }

    internal static async Task RunAsync(MainWindow window, GalleryViewer viewer, GalleryEntry entry)
    {
        // Key routing requires an active window; the window manager grants that asynchronously.
        window.Activate();
        await Program.WaitUntilAsync(() => window.IsActive);
        var oldBindings = window.SessionHost.Config.ShortcutBindings;
        string oldLanguage = Texts.Language;
        ShortcutService.Publish(new());
        var queue = new GalleryFavoriteCommandQueue<FavoriteAssetKey>();
        GalleryEntry current = entry;
        Task latest = Task.CompletedTask;
        TaskCompletionSource? hold = null;
        bool failNext = false;
        int writes = 0;
        var savedIntents = new List<bool>();
        var errors = new List<GalleryDiagnosticNotice>();
        void Refresh() => viewer.SetFavorite(window.SessionHost.IsFavorite(current),
            queue.IsPending(FavoriteAssetKey.From(current.Key.Thread, current.Asset)));
        void Set(GalleryEntry requested, bool desired)
        {
            FavoriteAssetKey key = FavoriteAssetKey.From(requested.Key.Thread, requested.Asset);
            latest = queue.SetAsync(key, desired, async value =>
            {
                writes++;
                savedIntents.Add(value);
                if (hold is { } gate) await gate.Task;
                if (failNext) { failNext = false; throw new IOException("Synthetic favorite persistence failure"); }
                await window.SessionHost.SetFavoriteAsync(requested, value);
            }, Refresh);
        }
        void Toggle(GalleryEntry requested)
        {
            FavoriteAssetKey key = FavoriteAssetKey.From(requested.Key.Thread, requested.Asset);
            Set(requested, !queue.Target(key, window.SessionHost.IsFavorite(requested)));
        }
        int fullscreenRequests = 0;
        void Fullscreen() => fullscreenRequests++;
        viewer.FullscreenRequested += Fullscreen;
        viewer.FavoriteSetRequested += Set;
        viewer.FavoriteToggleRequested += Toggle;
        viewer.DiagnosticNotice += errors.Add;
        try
        {
            await window.SessionHost.SetFavoriteAsync(entry, false);
            Refresh();
            await HideControlsAsync(viewer);
            RequireBadge(false);
            Program.CaptureWindow(window, "smoke-favorite-unmarked-hidden.png");
            hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Press(Key.M); Press(Key.M); Press(Key.M);
            Require(writes == 1 && queue.IsPending(FavoriteAssetKey.From(entry.Key.Thread, entry.Asset)),
                "Repeated explicit marks created parallel saves.");
            RequireBadge(false, pending: true); // persisted state, NOT optimistic success
            Press(Key.U);
            hold.SetResult();
            await latest;
            hold = null;
            Require(savedIntents.SequenceEqual(new[] { true, false }) && !window.SessionHost.IsFavorite(entry),
                "Unmark during a pending mark was lost or inverted.");
            await HideControlsAsync(viewer); RequireBadge(false);
            await ReviewArtifacts.GestureAsync(window, "gallery-mark-favorite", () => Press(Key.M),
                () => Badge().IsChecked == true, async () => await latest);
            await HideControlsAsync(viewer); RequireBadge(true);
            Program.CaptureWindow(window, "smoke-favorite-marked-hidden.png");
            Press(Key.M); await latest; RequireBadge(true); // idempotent repeat
            int markedWrites = writes;
            Press(Key.F);
            Require(fullscreenRequests == 1 && writes == markedWrites && !viewer.IsFavoriteConfirmOpen
                && window.SessionHost.IsFavorite(entry), "F must leave a saved favorite intact when requesting fullscreen.");
            RequireBadge(true);
            Press(Key.U); await latest; RequireBadge(false);
            int beforeFullscreen = writes;
            Press(Key.F);
            Require(fullscreenRequests == 2 && writes == beforeFullscreen && !viewer.IsFavoriteConfirmOpen,
                "Plain F must request fullscreen without writing a favorite.");
            RequireBadge(false);
            // A saved F toggle keeps the old confirmation and held-key behavior.
            ShortcutService.Publish(new ShortcutBindingsSection().Set("favorites.toggle", [ShortcutGesture.Parse("F")]));
            Press(Key.F); await latest; RequireBadge(true);

            // FAV-01: F on a saved favorite only asks; Enter/F keep without a write, U removes exactly once.
            FavoriteAssetKey favoriteKey = FavoriteAssetKey.From(entry.Key.Thread, entry.Asset);
            int baseline = writes;
            await ReviewArtifacts.GestureAsync(window, "gallery-open-favorite-confirm", () => Press(Key.F, release: false),
                () => viewer.IsFavoriteConfirmOpen, () => Task.CompletedTask); // following KeyDowns remain repeats
            Require(viewer.IsFavoriteConfirmOpen && writes == baseline && !queue.IsPending(favoriteKey),
                "F on a saved favorite did not just open the confirmation.");
            Press(Key.F, release: false); Press(Key.F, release: false);
            Require(viewer.IsFavoriteConfirmOpen && writes == baseline, "A held F key closed or acted on the confirmation.");
            Release(Key.F);
            await ReviewArtifacts.GestureAsync(window, "gallery-confirm-keep-enter", () => Press(Key.Enter),
                () => !viewer.IsFavoriteConfirmOpen, () => Task.CompletedTask);
            Require(!viewer.IsFavoriteConfirmOpen && writes == baseline && window.SessionHost.IsFavorite(entry),
                "Enter did not keep the favorite without a write.");
            Press(Key.F); Press(Key.F);
            Require(!viewer.IsFavoriteConfirmOpen && writes == baseline && window.SessionHost.IsFavorite(entry),
                "A second F did not keep the favorite without a write.");
            Press(Key.F); Press(Key.U); await latest;
            Require(writes == baseline + 1 && savedIntents[^1] == false && !window.SessionHost.IsFavorite(entry)
                && !viewer.IsFavoriteConfirmOpen, "U in the confirmation did not remove exactly once.");
            RequireBadge(false);
            Require(fullscreenRequests == 2, "The explicit F toggle also requested fullscreen.");
            ShortcutService.Publish(new());
            // Decision #132 (defaults revision 21, eaafca362): B is no key of "Add favorite" any more, M alone adds; B writes nothing.
            int writesBeforeB = writes;
            var b = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.B, Source = viewer };
            viewer.RaiseEvent(b);
            Release(Key.B);
            await latest;
            Require(writes == writesBeforeB && !window.SessionHost.IsFavorite(entry), "B still adds a favourite in the gallery.");
            RequireBadge(false);
            Press(Key.M); await latest; RequireBadge(true);

            failNext = true;
            Press(Key.U);
            try { await latest; throw new InvalidOperationException("Synthetic persistence failure was swallowed by the queue."); }
            catch (IOException error) { viewer.SetFavoriteError(error.Message); }
            Require(!queue.IsPending(FavoriteAssetKey.From(entry.Key.Thread, entry.Asset)) && window.SessionHost.IsFavorite(entry),
                "Failed favorite save left pending state or changed persisted truth.");
            RequireBadge(true);
            Require(errors.Count == 1 && errors[0].Operation == "favorite", "Failure did not produce exactly one diagnostic.");
            Press(Key.U); await latest; viewer.SetFavoriteError(null); RequireBadge(false);

            // D1 (r354): the menu entry still says "add" while the first mark is saving; it must set true, not invert the pending target.
            Require(!window.SessionHost.IsFavorite(entry), "Menu-while-pending probe needs an unmarked medium.");
            hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Press(Key.M);
            Require(queue.IsPending(FavoriteAssetKey.From(entry.Key.Thread, entry.Asset)), "Menu-while-pending probe: the mark is not pending.");
            Grid menuViewport = viewer.GetVisualDescendants().OfType<Grid>().Single(grid => grid.Name == "GalleryViewport");
            menuViewport.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
            await Program.WaitUntilAsync(() => menuViewport.ContextMenu?.IsOpen == true);
            MenuItem pendingFavorite = menuViewport.ContextMenu!.Items.OfType<MenuItem>().Single(item => item.Tag as string == "favorites.toggle");
            Require(pendingFavorite.Command?.CanExecute(null) == true, "Menu-while-pending probe: the favorite entry is not executable.");
            pendingFavorite.Command!.Execute(null);
            menuViewport.ContextMenu.Close();
            hold.SetResult();
            await latest;
            hold = null;
            Require(window.SessionHost.IsFavorite(entry) && savedIntents[^1],
                "The favorite menu entry labelled 'add' inverted the pending mark and removed the favorite.");
            Press(Key.U); await latest; RequireBadge(false);

            // GA-01: a mouse click on the heart or the favorite menu row gives the keys back to the picture; Space then never un-favourites by pressing it again.
            await GalleryPointerFocusChecks.CheckFavoriteControlsAsync(window, viewer, () => window.SessionHost.IsFavorite(entry), () => latest);
            Refresh();
            viewer.FocusGallerySurface();
            if (window.SessionHost.IsFavorite(entry)) { Press(Key.U); await latest; }
            await HideControlsAsync(viewer); RequireBadge(false);

            await window.SessionHost.SetFavoriteAsync(entry, true);
            Refresh();
            GalleryEntry other = entry with { Key = new GalleryAssetKey(new("4chan", "g", "125"), entry.Key.Directory, entry.Asset.AssetId) };
            current = other;
            await viewer.ShowAsync(other, CancellationToken.None);
            Require(!Badge().IsVisible, "Navigation reused the previous item's favorite indicator before its state was read.");
            Refresh(); await HideControlsAsync(viewer); RequireBadge(false);
            current = entry;
            await viewer.ShowAsync(entry, CancellationToken.None);
            Refresh(); await HideControlsAsync(viewer); RequireBadge(true);
            Texts.SetLanguage("de");
            // Since the badge became a toggle (9eddfaccc, review 15.11.) its name is the thing, "Favorit", and the checked state says saved;
            // the old saved-state name ("Favorisiert") is gone. The German name follows the language with the state kept.
            await Program.WaitUntilAsync(() => AutomationProperties.GetName(Badge()) == Texts.T("gallery.decision.favorite") && Badge().IsChecked == true,
                () => $"badge name '{AutomationProperties.GetName(Badge())}', checked {Badge().IsChecked}");
            RequireBadge(true);
            Program.CaptureWindow(window, "smoke-favorite-marked-hidden-de.png");
            await CheckShellFailureOwnershipAsync(window, entry);
            await CheckBusyAdmissionIsReportedAsync(window, entry);
            await viewer.StopAsync();
            Require(!Badge().IsVisible, "Retired gallery retained the favorite indicator.");
            Console.WriteLine("SMOKE gallery favorites: hidden controls + truthful saved/pending badge, M/U repeat/opposite, F fullscreen, custom F add and F-confirm (Enter/F keep, U remove once), synthetic failure/retry, exact-key navigation and EN/DE passed; disposable session store only.");
        }
        finally
        {
            hold?.TrySetResult();
            viewer.FullscreenRequested -= Fullscreen;
            viewer.FavoriteSetRequested -= Set;
            viewer.FavoriteToggleRequested -= Toggle;
            viewer.DiagnosticNotice -= errors.Add;
            ShortcutService.Publish(oldBindings);
            Texts.SetLanguage(oldLanguage);
        }

        ToggleButton Badge() => viewer.GetGalleryVisualDescendants().OfType<ToggleButton>().Single(c => c.Name == "GalleryFavoriteIndicator");
        void RequireBadge(bool saved, bool pending = false)
        {
            ToggleButton badge = Badge();
            // Review 15.11.: the badge is a real toggle (pointer, Tab, Space/Enter); the checked state is the saved state.
            // With the controls auto-hidden the badge is gone completely (opacity 0, no hit test, no focus) unless a change just flashed it;
            // either way it is laid out and enabled, and its state is the persisted truth.
            bool shown = badge.Opacity == 1 && badge.IsHitTestVisible && badge.Focusable;
            bool clean = badge.Opacity == 0 && !badge.IsHitTestVisible && !badge.Focusable;
            Require(badge.IsEffectivelyVisible && badge.IsEnabled && (shown || clean),
                "Favorite badge is neither operable nor completely hidden.");
            string label = Texts.T("gallery.decision.favorite");
            Require(GalleryViewer.FavoriteBadgeState(badge) == (saved, pending) && badge.IsChecked == saved
                && AutomationProperties.GetName(badge)!.StartsWith(label, StringComparison.Ordinal),
                "Favorite badge misrepresents the saved state or pending write.");
        }
        void Press(Key key, bool release = true)
        {
            var e = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = viewer };
            viewer.RaiseEvent(e);
            Require(e.Handled, "Favorite gallery shortcut not routed: " + key);
            if (release) Release(key);
        }
        void Release(Key key) => viewer.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key, Source = viewer });
    }
    // Actual MainWindow command wiring with a real failed atomic publication, not
    // the local handlers above. MainWindow has no active gallery here, as after close.
    private static async Task CheckShellFailureOwnershipAsync(MainWindow window, GalleryEntry entry)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var host = window.SessionHost;
        var gate = (SemaphoreSlim)typeof(DesktopSessionHost).GetField("_commands", fields)!.GetValue(host)!;
        var feedback = (SessionFeedbackStore)typeof(MainWindow).GetField("_feedback", fields)!.GetValue(window)!;
        MethodInfo set = typeof(MainWindow).GetMethod("SetGalleryFavoriteAsync", fields)!;
        string path = Path.Combine(host.ProfileDirectory, "media-favorites.json");
        string backup = path + ".bak";
        string heldBackup = backup + ".smoke-backup";
        Require(File.Exists(path) && !Directory.Exists(backup) && !File.Exists(heldBackup) && !Directory.Exists(heldBackup),
            "Favorite fault fixture is not fresh.");
        bool hadBackup = File.Exists(backup);
        int before = feedback.Entries.Where(e => e.Operation == "gallery.favorite").Sum(e => e.Count);
        bool saved = host.IsFavorite(entry);
        await gate.WaitAsync();
        Task? first = null, repeated = null;
        bool released = false;
        try
        {
            if (hadBackup) File.Move(backup, heldBackup);
            // Preserve the readable index: replacing it with a directory makes
            // FavoriteStore.Read see an empty store and unmark becomes a no-op.
            // A forbidden backup target instead fails a real attempted write.
            Directory.CreateDirectory(backup);
            first = (Task)set.Invoke(window, new object[] { entry, !saved })!;
            repeated = (Task)set.Invoke(window, new object[] { entry, !saved })!;
            Require(!first.IsCompleted && !repeated.IsCompleted, "Shell fault fixture did not hold the real command.");
            gate.Release(); released = true;
            await Task.WhenAll(first, repeated);
            SessionFeedback[] failures = feedback.Entries.Where(e => e.Operation == "gallery.favorite").ToArray();
            Console.WriteLine($"SMOKE favorite failure ownership: prior={before}, after={failures.Sum(e => e.Count)}, contexts={string.Join(";", failures.Select(e => e.Context))}.");
            Require(failures.Sum(e => e.Count) == before + 1 && failures[^1].Context!.Contains(entry.Asset.AssetId + "@"),
                "Missing or repeated operation-owned favorite failure without an active gallery.");
            Require(host.IsFavorite(entry) == saved, "Failed shell write changed the passive persisted favorite index.");
            Console.WriteLine("SMOKE actual MainWindow favorite failure: two coalesced calls, real invalid backup destination, no active gallery, exactly one attributed diagnostic, saved truth retained.");
        }
        finally
        {
            if (!released) gate.Release();
            if (first != null) try { await first; } catch { }
            if (repeated != null) try { await repeated; } catch { }
            if (Directory.Exists(backup)) Directory.Delete(backup);
            if (File.Exists(heldBackup)) File.Move(heldBackup, backup);
        }
    }
    // D4 (r354): all bounded session slots taken. The refused admission used to escape before the error handling (a key task nobody observed, so
    // nothing was said); now the call completes, nothing is written, and exactly one operation-owned diagnostic is recorded.
    private static async Task CheckBusyAdmissionIsReportedAsync(MainWindow window, GalleryEntry entry)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var host = window.SessionHost;
        var accepted = (HashSet<(string Action, string Target)>)typeof(DesktopSessionHost).GetField("_acceptedCommands", fields)!.GetValue(host)!;
        object admission = typeof(DesktopSessionHost).GetField("_admission", fields)!.GetValue(host)!;
        var feedback = (SessionFeedbackStore)typeof(MainWindow).GetField("_feedback", fields)!.GetValue(window)!;
        MethodInfo set = typeof(MainWindow).GetMethod("SetGalleryFavoriteAsync", fields)!;
        int before = feedback.Entries.Where(e => e.Operation == "gallery.favorite").Sum(e => e.Count);
        bool saved = host.IsFavorite(entry);
        List<(string, string)> fillers = new();
        try
        {
            lock (admission)
                for (int i = 0; accepted.Count < DesktopSessionHost.InteractiveCommandLimit; i++)
                { var filler = ("smoke.busy", "slot" + i); accepted.Add(filler); fillers.Add(filler); }
            await (Task)set.Invoke(window, new object[] { entry, !saved })!;
            int after = feedback.Entries.Where(e => e.Operation == "gallery.favorite").Sum(e => e.Count);
            Require(after == before + 1, "A refused favorite admission was not reported exactly once.");
            Require(host.IsFavorite(entry) == saved, "A refused favorite admission changed the saved favorite.");
            // The notification is posted to the UI thread; it carries the localized words for the user.
            await Program.WaitUntilAsync(() => feedback.Entries.Any(e => e.Operation == "gallery.favorite.busy" && e.Summary == Texts.T("gallery.favorite.busy")));
        }
        finally { lock (admission) foreach (var filler in fillers) accepted.Remove(filler); }
        await CheckTaggingViewSaveFailureIsReportedAsync(window);
        Console.WriteLine("SMOKE favorite busy admission: all session slots taken, no write, exactly one diagnostic, no unobserved fault.");
    }
    // D5 (r354): a failed background save of a tagging-page choice was only logged. One real failed final write is injected; it must be said once in
    // words, the unsaved choice stays a draft, and the next save writes it.
    private static async Task CheckTaggingViewSaveFailureIsReportedAsync(MainWindow window)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var host = window.SessionHost;
        var feedback = (SessionFeedbackStore)typeof(MainWindow).GetField("_feedback", fields)!.GetValue(window)!;
        MethodInfo save = typeof(MainWindow).GetMethod("SaveTaggingViewPreference", fields)!;
        bool wanted = !host.Config.TaggingPreviewColumn;
        bool failed = false;
        host.BeforeFinalWriteIoForTests = unit =>
        {
            if (unit == "view" && !failed) { failed = true; throw new IOException("Synthetic tagging preference failure"); }
        };
        try
        {
            save.Invoke(window, new object[] { (Action<Config>)(config => config.TaggingPreviewColumn = wanted), "preferences.tagging-preview" });
            await Program.WaitUntilAsync(() => feedback.Entries.Any(e => e.Operation == "preferences.tagging-preview"));
            Require(feedback.Entries.Where(e => e.Operation == "preferences.tagging-preview").Sum(e => e.Count) == 1,
                "A failed tagging preference save was not reported exactly once.");
            // The retry: the same choice, saved again, now goes through.
            save.Invoke(window, new object[] { (Action<Config>)(config => config.TaggingPreviewColumn = wanted), "preferences.tagging-preview" });
            await host.FlushPreferencesAsync();
            Require(host.Config.TaggingPreviewColumn == wanted, "The tagging preference was not kept after the failed save was retried.");
        }
        finally
        {
            host.BeforeFinalWriteIoForTests = null;
            await host.SaveViewPreferencesAsync(config => config.TaggingPreviewColumn = !wanted);
        }
    }
    private static void Require(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
}

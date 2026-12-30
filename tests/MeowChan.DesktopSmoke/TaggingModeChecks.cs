using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Commands;
using MeowChan.Favorites;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan.DesktopSmoke;

// Root dispatch only: MEOWCHAN_TAGGING_MODE_ONLY. PT3: the real main window opens the gallery in the tagging mode over a queue of three
// synthetic media (one bound, two loose) in the real host and stores. Stamp & next (Ctrl+Shift+Enter) gives the shared stamp to the shown
// medium and finishes it, Enter finishes, Shift+Space never decides, Space skips, Backspace takes the newest decision back (and returns to
// its medium); the header names the queue position, the strip follows a language switch, paging decides nothing, and closing keeps the
// resume point on the open medium shown last. Managed input only (routed key events), no OS keyboard, no Windows/macOS acceptance.
internal static class TaggingModeChecks
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);

    internal static async Task RunAsync(MainWindow window)
    {
        string root = Path.Combine(window.SessionHost.ProfileDirectory, "tagging-mode-fixture");
        string language = Texts.Language;
        try
        {
            Texts.SetLanguage("en");
            DesktopSessionHost host = window.SessionHost;
            GalleryEntry bound = await GalleryMediaTagChecks.BoundAsync(Path.Combine(root, "bound"));
            GalleryEntry looseA = await GalleryMediaTagChecks.UnboundAsync(Path.Combine(root, "loose-a"));
            GalleryEntry looseB = await GalleryMediaTagChecks.UnboundAsync(Path.Combine(root, "loose-b"));
            GalleryEntry[] entries = { bound, looseA, looseB };
            (IReadOnlyList<TagQueueItem> items, int skipped) = TagQueueActions.ItemsOf(entries, DateTimeOffset.UtcNow);
            Require(items.Count == 3 && skipped == 0, "The fixture media cannot be queued.");
            await host.EnqueueTagQueueAsync(items);
            TagQueueSnapshot queue = await host.LoadTagQueueAsync();

            // The shared stamp (PT5 host glue): one own tag, saved in the settings.
            await host.DefinePrivateTagAsync("stamped");
            Require(PrivateTagName.TryCreate("stamped", out PrivateTagName? stampName, out _) && stampName != null, "The stamp name is invalid.");
            window.QuickTagStampSet.Add(stampName!);
            await UntilAsync(() => host.Config.TagStamp.SequenceEqual(new[] { "stamped" }), "The stamp was not kept in the settings.");

            Require(window.ShowTaggingPage(), "The Tagging page could not open.");
            await window.OpenTaggingWalkAsync(queue, queue.Items, entries, bound.EntryKey);
            await GalleryViewerChecksAccess.WaitForLayoutAsync(window);
            ContentControl galleryHost = window.FindControl<ContentControl>("GalleryHost")!;
            GalleryViewer viewer = (GalleryViewer)galleryHost.Content!;
            TaggingWalk walk = window.GalleryTagging ?? throw new InvalidOperationException("The walk-through did not start the tagging mode.");
            await UntilAsync(() => viewer.IsTaggingMode && viewer.IsTagPanelOpen && viewer.TaggingStrip.IsEffectivelyVisible, "The strip or the tag panel is missing.");
            Require(viewer.PositionText == "Queue 1 of 3", "The header does not name the queue position: " + viewer.PositionText);
            Require(viewer.TaggingProgressText.Text == "Open: 3 · Done: 0 · Skipped: 0", "Wrong progress: " + viewer.TaggingProgressText.Text);
            string doneShortcut = MeowChan.Desktop.Commands.CommandCatalog.ShortcutDisplay("tags.queue.done-next") ?? string.Empty;
            Require(AutomationProperties.GetName(viewer.TaggingDoneButton) == Texts.T("tagging.done")
                && AutomationProperties.GetAcceleratorKey(viewer.TaggingDoneButton) == doneShortcut,
                $"The Done button has no name or current key (expected '{doneShortcut}', got '{AutomationProperties.GetAcceleratorKey(viewer.TaggingDoneButton)}').");
            Require(viewer.TagSurface!.Session.Stamp.Count == 1, "The panel does not share the window's stamp.");
            Require(viewer.TagSurface.Header.Children.Count == 0 && !viewer.Filmstrip.IsPositionShown && !viewer.TaggingStatusText.IsVisible,
                "The Tags editor repeated the counters or the status.");
            MediaPositionPill pill = viewer.SidePanel.Position;
            void CheckPill(int number)
            {
                Require(ReferenceEquals(pill, viewer.SidePanel.Position) && pill.IsEffectivelyVisible
                    && pill.Label.Text == Texts.T("tags.quick.gallery.positionShort", number, 3)
                    && AutomationProperties.GetName(pill) == Texts.T("tagging.position", number, 3),
                    "The shared sidebar pill did not follow the queue position.");
            }
            CheckPill(1);

            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Require(ReferenceEquals(window.FocusManager?.GetFocusedElement(), viewer), "The queue opened with focus outside the gallery surface.");
            await UntilAsync(() => viewer.DecisionRow?.View.Available == true && viewer.TaggingSkipButton.IsEffectivelyEnabled,
                "The first queue entry was not ready for rating and skips.");
            FavoriteAssetKey firstAsset = FavoriteAssetKey.From(bound.Key.Thread, bound.Asset);
            PressFocused(Key.D3);
            await UntilAsync(() => host.GetMediaRating(firstAsset) == 3, "3 did not save the first queue entry's rating.");
            await UntilAsync(() => viewer.DecisionRow?.View.Rating == 3, "The decision row did not show the saved rating.");
            await UntilAsync(() => viewer.TagSurface?.Status.Text == Texts.T("gallery.decision.status.ratingSaved", 3),
                "The Tags panel did not announce the saved rating.");
            Require(Shown(viewer) == bound.EntryKey && State(host, 0) == TagQueueState.Open,
                "Rating should leave the first entry open and selected.");
            PressFocused(Key.S);
            await UntilAsync(() => Shown(viewer) == looseA.EntryKey && State(host, 0) == TagQueueState.Skipped
                && !walk.Busy && viewer.TaggingBackButton.IsEffectivelyEnabled, "S did not skip the first queue entry and advance.");
            PressFocused(Key.Back);
            await UntilAsync(() => Shown(viewer) == bound.EntryKey && State(host, 0) == TagQueueState.Open
                && !walk.Busy && viewer.TaggingBackButton.IsEffectivelyEnabled, "Undo did not restore the first queue entry.");
            PressFocused(Key.Back);
            await UntilAsync(() => host.GetMediaRating(firstAsset) == null && viewer.DecisionRow?.View is { Available: true, Rating: null }
                && !walk.Busy, "Undo did not remove the test rating.");

            void PressFocused(Key key, KeyModifiers modifiers = KeyModifiers.None, string? symbol = null)
            {
                var focused = window.FocusManager?.GetFocusedElement() as Control
                    ?? throw new InvalidOperationException("The queue has no focused control.");
                var args = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, KeySymbol = symbol };
                focused.RaiseEvent(args);
                focused.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key, KeyModifiers = modifiers });
                Require(args.Handled, $"{key} did not reach the queue from {focused.GetType().Name}. "
                    + $"Window active={window.IsActive}, open popup={MeowChan.Desktop.Commands.CommandRouter.HasOpenPopup(window)}.");
            }

            PressFocused(Key.T);
            PressFocused(Key.R);
            PressFocused(Key.I);
            PressFocused(Key.Q);
            CheckOnlyTagsChanged(null);
            Require(viewer.TagSurface!.Status.Text!.Contains(Texts.T("tags.quick.scope.blocked", "T"), StringComparison.Ordinal),
                "The blocked shortcut was not explained.");
            PressFocused(Key.Enter);
            await UntilAsync(() => viewer.TagSurface?.Input.IsKeyboardFocusWithin == true, "Enter did not focus the tag field.");
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await UntilAsync(() => viewer.TagSurface?.Input is { IsKeyboardFocusWithin: true, HasSuggestionList: false, IsComposing: false } input
                && string.IsNullOrEmpty(input.Text), "The empty tag field did not settle with its suggestions closed.");
            PressFocused(Key.D4, KeyModifiers.Shift, "$");
            await UntilAsync(() => host.GetMediaRating(firstAsset) == 4 && viewer.DecisionRow?.View.Rating == 4, "Shift+4 did not rate from the empty field.");
            CheckOnlyTagsChanged(4);
            IdentitySuggestionBox ratingInput = viewer.TagSurface!.Input;
            Require(ratingInput is { IsKeyboardFocusWithin: true, HasSuggestionList: false, IsComposing: false }
                && string.IsNullOrEmpty(ratingInput.Text), "The rating changed focus, draft text or the suggestion list.");
            PressFocused(Key.D0, KeyModifiers.Shift, ")");
            await UntilAsync(() => host.GetMediaRating(firstAsset) == null && viewer.DecisionRow?.View.Rating == null,
                "Shift+0 did not clear the rating from the empty field.");
            CheckOnlyTagsChanged(null);
            Require(ratingInput.IsKeyboardFocusWithin && !ratingInput.HasSuggestionList && !ratingInput.IsComposing
                && string.IsNullOrEmpty(ratingInput.Text), "Clearing the rating changed focus, draft text or the suggestion list.");

            void CheckOnlyTagsChanged(int? rating)
            {
                Require(Shown(viewer) == bound.EntryKey && State(host, 0) == TagQueueState.Open && walk.Steps == 0,
                    "Tagging keys changed the medium or queue state.");
                Require(host.GetMediaRating(firstAsset) == rating && host.GetMediaLabel(firstAsset) == null
                    && host.GetFavorites().All(item => item.Key != firstAsset), "Tagging keys changed stars, labels or favorites unexpectedly.");
                Require(!window.ArchivePage.IsLargeReader && QuickTagPopover.Current == null, "Tagging keys opened another editor or the reader.");
            }

            Program.CaptureWindow(window, "smoke-112-p2-tagging-gallery-tags.png");
            QuickTagSurface tags = viewer.TagSurface!;
            await GalleryPointerFocusChecks.ClickAsync(window, viewer.SidePanel.PostButton);
            await UntilAsync(() => !viewer.IsTagPanelOpen && viewer.SidePanel.Segment == GallerySidePanelSegment.Post,
                "The queue gallery did not switch to Post.");
            Require(ReferenceEquals(viewer.Tagging, walk) && !tags.IsEffectivelyVisible && viewer.IsKeyboardFocusWithin,
                "Switching to Post retired the walk, left the editor visible or lost gallery focus.");
            CheckPill(1);
            Program.CaptureWindow(window, "smoke-112-p2-tagging-gallery-post.png");
            await GalleryPointerFocusChecks.ClickAsync(window, viewer.SidePanel.TagsButton);
            await UntilAsync(() => viewer.IsTagPanelOpen && viewer.SidePanel.Segment == GallerySidePanelSegment.Tags,
                "The queue gallery did not switch back to Tags.");
            Require(ReferenceEquals(viewer.TagSurface, tags), "The Tags segment did not reuse the queue editor.");
            CheckPill(1);

            PrivateMediaTagTarget target = GalleryMediaTagTarget.Resolve(bound, out _) ?? throw new InvalidOperationException("The bound fixture has no tag target.");
            await UntilAsync(() => tags.Input.IsKeyboardFocusWithin, "Explicitly opening Tags did not focus the editor.");
            TextBox editor = tags.Input.GetVisualDescendants().OfType<TextBox>().Single(box => box.IsKeyboardFocusWithin);
            foreach ((Key key, string symbol) in new[] { (Key.D1, "1"), (Key.G, "g"), (Key.I, "i"), (Key.R, "r"), (Key.L, "l"), (Key.T, "t"), (Key.F, "f"), (Key.S, "s") })
            {
                var args = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeySymbol = symbol };
                editor.RaiseEvent(args);
                Require(!args.Handled, $"{symbol} was taken from the focused tag editor.");
                editor.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = symbol });
            }
            var shifted = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.D4, KeyModifiers = KeyModifiers.Shift, KeySymbol = "$" };
            editor.RaiseEvent(shifted);
            Require(!shifted.Handled, "Shift+4 took text from a nonempty field.");
            editor.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = "$" });
            await UntilAsync(() => tags.Input.Text == "1girltfs$", "The tag text did not reach the editor.");
            CheckOnlyTagsChanged(null);

            tags.Input.Dismiss();
            PressFocused(Key.Escape);
            Require(string.IsNullOrEmpty(tags.Input.Text) && tags.Input.IsKeyboardFocusWithin, "Escape did not clear the draft in place.");

            Require(PrivateTagName.TryCreate("music", out PrivateTagName? music, out _), "Invalid suggestion fixture.");
            tags.Suggestions = new DelegateQuickTagSuggestions(_ => [new(music!, null, 1, QuickTagReason.Frequent, 1)]);
            await UntilAsync(() => tags.Shown.Any(item => item.Name.Key == music!.Key), "The music suggestion did not appear.");
            int musicIndex = tags.Shown.ToList().FindIndex(item => item.Name.Key == music!.Key);
            KeyModifiers choose = QuickTagKeys.ChooseModifier(ShortcutService.Current.Platform);
            PressFocused(Key.D1 + musicIndex, choose);
            await UntilAsync(() => !tags.Session.Busy && host.GetPrivateTagSnapshot().Snapshot!.TagsOf(target).Any(tag => tag.Name.Key == music!.Key),
                "The suggestion shortcut did not apply music.");
            CheckOnlyTagsChanged(null);

            KeyModifiers primary = QuickTagKeys.PrimaryModifier(ShortcutService.Current.Platform);
            editor.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = "draft" });
            await UntilAsync(() => tags.Input.Text == "draft", "The draft fixture did not reach the queue field.");
            await GalleryPointerFocusChecks.ClickAsync(window, viewer.SidePanel.PostButton);
            Require(viewer.SidePanel.Segment == GallerySidePanelSegment.Post && !tags.IsKeyboardFocusWithin,
                "The draft's editor still owned focus over Post.");
            await GalleryPointerFocusChecks.ClickAsync(window, viewer.SidePanel.TagsButton);
            await UntilAsync(() => viewer.SidePanel.Segment == GallerySidePanelSegment.Tags && tags.Input.IsKeyboardFocusWithin,
                "Returning from Post did not focus the same editor.");
            Require(ReferenceEquals(viewer.Tagging, walk) && ReferenceEquals(viewer.TagSurface, tags)
                && editor.IsFocused && tags.Input.Text == "draft", "The editor, draft or walk changed during the segment switch.");
            CheckPill(1);
            CheckOnlyTagsChanged(null);
            tags.Input.Dismiss();
            PressFocused(Key.Escape);
            Require(string.IsNullOrEmpty(tags.Input.Text), "Escape did not clear the restored draft.");
            PressFocused(Key.Z, primary);
            await UntilAsync(() => !tags.Session.Busy && host.GetPrivateTagSnapshot().Snapshot!.TagsOf(target).Count == 0,
                "Undo did not take back the suggestion.");
            await UntilAsync(() => tags.SuggestionButtons.Count >= 2 && tags.SuggestionButtons[0].IsEffectivelyVisible, "The suggestion chips did not return.");
            Button firstChip = tags.SuggestionButtons[0];
            Require(firstChip.Focus(), "Could not focus the first suggestion.");
            PressFocused(Key.T, symbol: "t");
            PressFocused(Key.D4, symbol: "4");
            PressFocused(Key.D6, symbol: "6");
            PressFocused(Key.Right);
            Require(tags.SuggestionButtons[1].IsFocused, "Right did not move to the next chip.");
            PressFocused(Key.Home);
            Require(firstChip.IsFocused, "Home did not focus the first chip.");
            CheckOnlyTagsChanged(null);

            PressFocused(Key.Escape);
            Require(ReferenceEquals(window.FocusManager?.GetFocusedElement(), viewer) && viewer.IsTagPanelOpen,
                "Escape from the chips did not return to the picture.");
            PressFocused(Key.Enter);
            await UntilAsync(() => tags.Input.IsKeyboardFocusWithin, "The tag field did not take focus again.");
            PressFocused(Key.Enter, KeyModifiers.Alt);
            await UntilAsync(() => Shown(viewer) == looseA.EntryKey && State(host, 0) == TagQueueState.Skipped && !walk.Busy,
                "Alt+Enter did not skip from the tag field.");
            // The loose file shares its bytes with the bound one, so it cannot be tagged: its field is off and the keys are at the picture.
            await UntilAsync(() => ReferenceEquals(viewer.TagSurface, tags) && !tags.Input.IsEffectivelyEnabled
                && ReferenceEquals(window.FocusManager?.GetFocusedElement(), viewer), "Skipping onto a file that cannot be tagged lost the keys.");
            Require(!tags.Session.Ready && !string.IsNullOrEmpty(viewer.TagPanelController?.UnavailableReason),
                "The file that cannot be tagged did not say why.");
            PressFocused(Key.Back);
            await UntilAsync(() => Shown(viewer) == bound.EntryKey && State(host, 0) == TagQueueState.Open && !walk.Busy,
                "Undo did not restore the Alt+Enter skip.");
            await UntilAsync(() => tags.Session.Ready && tags.Input.IsEffectivelyEnabled, "The writing layer did not rebind to the bound file.");
            PressFocused(Key.Enter);
            await UntilAsync(() => tags.Input.IsKeyboardFocusWithin, "Enter did not focus the tag field after the undo.");
            if (tags.Input.HasSuggestionList)
            {
                PressFocused(Key.Escape);
                Require(!tags.Input.HasSuggestionList && tags.Input.IsKeyboardFocusWithin,
                    "Closing suggestions moved focus away from the editor.");
            }
            PressFocused(Key.Escape);
            Require(ReferenceEquals(window.FocusManager?.GetFocusedElement(), viewer),
                "Escape from the empty tag field did not return to the picture.");
            CheckOnlyTagsChanged(null);
            await tags.Session.AddAsync("undo-after-close", tags.WriteToken);
            Require(host.GetPrivateTagSnapshot().Snapshot!.TagsOf(target).Any(tag => tag.Name.Display == "undo-after-close"),
                "The close-and-undo fixture must actually save its tag.");
            viewer.Focus();
            viewer.SidePanel.CloseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => !viewer.IsTagPanelOpen && viewer.IsTaggingMode, "The panel close button did not close only the Tags panel.");
            Raise(viewer, Key.Back, KeyModifiers.None);
            await UntilAsync(() => host.GetPrivateTagSnapshot().Snapshot!.TagsOf(target).Count == 0,
                "Backspace lost the tag undo when the panel closed.");
            Require(viewer.IsTaggingMode && !viewer.IsTagPanelOpen && viewer.PositionText == "Queue 1 of 3" && walk.Steps == 0,
                "Undo with the panel closed must keep the same medium and queue state.");
            Raise(viewer, Key.T, primary | KeyModifiers.Shift);
            await UntilAsync(() => viewer.IsTagPanelOpen && viewer.TagSurface?.Session.Ready == true,
                "Tags could not be reopened with a ready target after the hidden-panel undo.");
            Console.WriteLine("SMOKE tagging mode: the panel close button closed Tags and Backspace undid its tag without changing the walk.");

            // The tag store can publish the undo before the walk has left its saving state.
            // Send the shortcut when its actual action is available again, without replaying it on failure.
            await UntilAsync(() => viewer.TaggingStampButton.IsEffectivelyEnabled && viewer.IsKeyboardFocusWithin,
                "Stamp & next did not regain availability and gallery focus after the hidden-panel undo.");
            Control stampOrigin = (Control)window.FocusManager!.GetFocusedElement()!;
            var stampKey = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = primary | KeyModifiers.Shift };
            stampOrigin.RaiseEvent(stampKey);
            Require(stampKey.Handled, "Stamp & next did not consume its shortcut from " + stampOrigin.GetType().Name + ".");
            await UntilAsync(() => host.GetPrivateTagSnapshot().Snapshot!.TagsOf(target).Any(tag => tag.Name.Display == "stamped"),
                "Stamp & next consumed its shortcut but did not save the stamp tag.");
            await UntilAsync(() => State(host, 0) == TagQueueState.Done, "Stamp & next saved its tag but did not finish the first medium.");
            await UntilAsync(() => Shown(viewer) == looseA.EntryKey, "Stamp & next finished the first medium but did not show the next one.");
            Require(host.GetPrivateTagSnapshot().Snapshot!.TagsOf(target).Select(tag => tag.Name.Display).SequenceEqual(new[] { "stamped" }),
                "The stamp was not given to the bound medium.");
            Require(viewer.PositionText == "Queue 2 of 3", "The header did not follow: " + viewer.PositionText);
            CheckPill(2);
            Console.WriteLine("SMOKE tagging mode: Stamp & next from settled " + stampOrigin.GetType().Name + " saved the stamp, recorded Done and advanced once.");

            // Primary+Enter on the picture finishes; Shift+Space plays or pauses and never decides; S skips the last open medium and the walk is through.
            viewer.Focus();
            Raise(viewer, Key.Enter, primary);
            await UntilAsync(() => State(host, 1) == TagQueueState.Done && Shown(viewer) == looseB.EntryKey, "Primary+Enter did not finish the medium.");
            viewer.Focus();
            Raise(viewer, Key.Space, KeyModifiers.Shift);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Require(State(host, 2) == TagQueueState.Open, "Shift+Space decided the medium.");
            viewer.Focus();
            Raise(viewer, Key.S, KeyModifiers.None);
            await UntilAsync(() => State(host, 2) == TagQueueState.Skipped, "S did not skip.");
            Require(Shown(viewer) == looseB.EntryKey && viewer.TaggingStatusText.Text!.EndsWith("Every medium of this walk is decided.", StringComparison.Ordinal),
                "The end of the walk was not said: " + viewer.TaggingStatusText.Text);

            // Backspace takes the newest decision back first (the skip, in place), then the one before it and returns to its medium.
            // The undo is offered once the walk's write is over (TaggingUndo.CanUndo; the step is recorded when the write ends, a moment
            // after the queue file shows the state), so the smoke waits for that like a user who sees the strip settle.
            await UntilAsync(() => !walk.Busy && walk.Steps == 3, "The walk's writes did not end.");
            viewer.Focus();
            Raise(viewer, Key.Back, KeyModifiers.None);
            await UntilAsync(() => State(host, 2) == TagQueueState.Open, "Backspace did not take the skip back.");
            await UntilAsync(() => !walk.Busy && walk.Steps == 2, "The undo of the skip did not end.");
            viewer.Focus();
            Raise(viewer, Key.Back, KeyModifiers.None);
            await UntilAsync(() => State(host, 1) == TagQueueState.Open && Shown(viewer) == looseA.EntryKey, "Backspace did not return to the finished medium.");
            Require(viewer.TaggingStatusText.Text == Texts.T("tagging.status.undone.open", walk.Items[1].Name), "The undo was not said: " + viewer.TaggingStatusText.Text);
            Require(host.GetTagQueue()!.Cursor == 1, "The undo did not move the resume point back.");

            // The strip follows a language switch.
            Texts.SetLanguage("de");
            await UntilAsync(() => AutomationProperties.GetName(viewer.TaggingDoneButton) == "Erledigt & weiter", "The strip did not follow the language.");
            Require(viewer.TaggingProgressText.Text == "Offen: 2 · Erledigt: 1 · Übersprungen: 0", "Wrong German progress: " + viewer.TaggingProgressText.Text);
            CheckPill(2);
            Program.CaptureWindow(window, "smoke-tagging-mode-de.png");
            Texts.SetLanguage("en");

            // Paging moves without deciding; closing ends the mode and keeps the resume point on the open medium shown last.
            GalleryViewerChecksAccess.Click(viewer, "GalleryNext");
            await UntilAsync(() => Shown(viewer) == looseB.EntryKey, "Paging did not move on.");
            Require(State(host, 1) == TagQueueState.Open && State(host, 2) == TagQueueState.Open, "Paging decided a medium.");
            GalleryViewerChecksAccess.Click(viewer, "GalleryClose");
            await UntilAsync(() => galleryHost.Content is not GalleryViewer && window.GalleryTagging == null, "The gallery did not close.");
            await UntilAsync(() => host.GetTagQueue()?.Cursor == 2, "The resume point did not move to the medium shown last.");
            Require((await host.LoadTagQueueAsync()).ResumeIndex() == 2, "The next walk would not continue at the medium shown last.");
        }
        finally
        {
            Texts.SetLanguage(language);
            try { await window.SessionHost.ClearTagQueueAsync(); } catch (Exception error) when (error is IOException or InvalidOperationException) { }
        }
    }

    private static TagQueueState? State(DesktopSessionHost host, int index) =>
        host.GetTagQueue() is { } queue && index < queue.Count ? queue.Items[index].State : null;

    private static GalleryEntryKey? Shown(GalleryViewer viewer) => viewer.TagPanelController?.Entry.EntryKey;

    private static void Raise(GalleryViewer viewer, Key key, KeyModifiers modifiers) =>
        viewer.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });

    private static async Task UntilAsync(Func<bool> condition, string message)
    {
        DateTime deadline = DateTime.UtcNow + Deadline;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException(message);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        }
    }

    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Admission;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.PluginHost.Sources;
using MeowChan.PluginSdk;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class AdmissionDialogsUx11Tests
{
    private const string Board = "https://boards.4chan.org/p/";

    [Fact]
    public void BoardAdmissionExplainsInvalidWatcherIntervalDisablesEmptyClearAndTooltipsTruncatedOpeningPost() => Run(() =>
    {
        string longOpeningPost = new string('A', 400);
        BoardCatalogThread thread = new("1", Board + "thread/1", "Photo thread", longOpeningPost);
        using var dialog = new BoardAdmissionWindow([Board], _ => BoardAdmissionPolicy.All,
            (_, _) => Task.FromResult(new BoardAdmissionPreview(Board, "Photography", BoardAdmissionPolicy.All, [thread])),
            showWizard: true, defaultWatcherInterval: 15);
        var owner = new Window();
        owner.Show();
        try
        {
            _ = dialog.ShowDialog<BoardAdmissionSelection?>(owner);
            dialog.PlatformImpl!.Activated?.Invoke();
            Layout(dialog);

            Button add = ByName<Button>(dialog, "BoardAdmissionAddRule");
            Button clear = ByName<Button>(dialog, "BoardAdmissionClearTextRules");
            Button apply = ByName<Button>(dialog, "BoardAdmissionApply");
            TextBlock total = ByName<TextBlock>(dialog, "BoardAdmissionTotal");
            TextBox interval = ByAutomationId<TextBox>(dialog, "BoardAdmissionWatcherInterval");
            ListBox preview = ByName<ListBox>(dialog, "BoardAdmissionPreview");

            // Empty rule list disables Clear and explains its scope on hover.
            Assert.False(clear.IsEnabled);
            Assert.True(ToolTip.GetShowOnDisabled(clear));
            Assert.Equal(Texts.T("wizard.clearTextRulesHint"), ToolTip.GetTip(clear));

            // Truncated opening post carries the full text in its tooltip.
            preview.ScrollIntoView(preview.Items[0]!);
            Layout(dialog);
            TextBlock openingPost = Assert.Single(preview.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text == new string('A', 350) + "…");
            Assert.Equal(longOpeningPost, ToolTip.GetTip(openingPost));

            // Adding a rule enables Clear; clearing while focused moves focus to Add and disables Clear.
            Click(add);
            Layout(dialog);
            Assert.True(clear.IsEnabled);
            TextBox rule = ByAutomationId<TextBox>(dialog, "BoardAdmissionRuleText");
            rule.Text = "photo";
            Layout(dialog);
            Assert.True(apply.IsEnabled);
            Assert.True(clear.Focus(NavigationMethod.Tab));
            Click(clear);
            Layout(dialog);
            Assert.False(clear.IsEnabled);
            Assert.Same(add, dialog.FocusManager!.GetFocusedElement());

            // Invalid watcher interval counts toward invalid boards and is named in footer + Apply tooltip.
            interval.Text = "0";
            Layout(dialog);
            Assert.False(apply.IsEnabled);
            Assert.True(ToolTip.GetShowOnDisabled(apply));
            string expectedIntervalError = Texts.T("wizard.watcher.intervalInvalid",
                Config.BoardWatcherIntervalMinutesMinimum, Config.BoardWatcherIntervalMinutesMaximum);
            Assert.Contains(Texts.T("wizard.batchPending", 1, 1, 1), total.Text);
            Assert.Contains(expectedIntervalError, total.Text);
            Assert.Contains(expectedIntervalError, Assert.IsType<string>(ToolTip.GetTip(apply)));

            Texts.SetLanguage("de");
            Layout(dialog);
            string expectedGermanError = Texts.T("wizard.watcher.intervalInvalid",
                Config.BoardWatcherIntervalMinutesMinimum, Config.BoardWatcherIntervalMinutesMaximum);
            Assert.Contains(Texts.T("wizard.batchPending", 1, 1, 1), total.Text);
            Assert.Contains(expectedGermanError, total.Text);
            Assert.Contains(expectedGermanError, Assert.IsType<string>(ToolTip.GetTip(apply)));
            Assert.Equal(Texts.T("wizard.clearTextRulesHint"), ToolTip.GetTip(clear));

            interval.Text = "15";
            Layout(dialog);
            Assert.True(apply.IsEnabled);
            Assert.Equal(CommandBindings.Tooltip("admission.apply"), ToolTip.GetTip(apply));
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            owner.Close();
        }
    });

    [Fact]
    public void BoardAdmissionUsesSinglePreviewScrollMovesPermanentProseToHelpPopoverAndShowsFourRowsAtDefaultSize() => Run(() =>
    {
        const string board = "https://boards.4chan.org/g/";
        var policy = new BoardAdmissionPolicy([new(ThreadTextField.Title, ThreadTextAction.Include, "cat")]);
        BoardCatalogThread[] threads = Enumerable.Range(1, 12)
            .Select(i => new BoardCatalogThread(i.ToString(), board + "thread/" + i, "cat thread " + i, "Opening post " + i))
            .ToArray();
        using var dialog = new BoardAdmissionWindow([board], _ => policy,
            (url, _) => Task.FromResult(new BoardAdmissionPreview(url, "Technology", policy, threads)),
            showWizard: true);
        var owner = new Window { Width = 1280, Height = 900 };
        owner.Show();
        try
        {
            Task<BoardAdmissionSelection?> selection = dialog.ShowDialog<BoardAdmissionSelection?>(owner);
            dialog.PlatformImpl!.Activated?.Invoke();
            Size preferred = WorkspaceMetrics.DialogPreferredSize(DialogSize.XL);
            dialog.PlatformImpl!.Resize(preferred, WindowResizeReason.Application);
            Layout(dialog);

            foreach (string language in new[] { "en", "de" })
            {
                Texts.SetLanguage(language);
                Layout(dialog);

                // Outer DialogFrameBody is non-scrolling; only BoardAdmissionPreview's inner viewport scrolls vertically.
                ScrollViewer outerBody = ByName<ScrollViewer>(dialog, DialogFrame.BodyName);
                Assert.Equal(ScrollBarVisibility.Disabled, outerBody.VerticalScrollBarVisibility);
                Assert.True(outerBody.Extent.Height <= outerBody.Viewport.Height + 0.5,
                    $"Outer body overflowed in {language}: extent={outerBody.Extent.Height}, viewport={outerBody.Viewport.Height}");

                ListBox preview = ByName<ListBox>(dialog, "BoardAdmissionPreview");
                ScrollViewer[] activeVerticalScrollers = dialog.GetVisualDescendants().OfType<ScrollViewer>()
                    .Where(scroller => scroller.IsEffectivelyVisible && scroller.Extent.Height > scroller.Viewport.Height + 0.5)
                    .ToArray();
                ScrollViewer listScroller = Assert.Single(activeVerticalScrollers);
                Assert.True(preview.IsVisualAncestorOf(listScroller));

                // No duplicate URL line below the tab; the TabItem carries the full URL tooltip.
                Assert.DoesNotContain(dialog.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    block => block.IsEffectivelyVisible && block.Text == board);
                TabItem tab = Assert.Single(dialog.GetVisualDescendants().OfType<TabItem>());
                Assert.Equal("boards.4chan.org/g/", tab.Header);
                Assert.Equal(board, ToolTip.GetTip(tab));

                // Permanent prose is out of the inline layout; field tooltips and the "?" HelpPopover carry the guidance.
                string intervalHint = Texts.T("wizard.watcher.intervalHint",
                    Config.BoardWatcherIntervalMinutesMinimum, Config.BoardWatcherIntervalMinutesMaximum);
                Assert.DoesNotContain(dialog.GetVisualDescendants().OfType<TextBlock>(),
                    block => block.IsEffectivelyVisible && (block.Text == Texts.T("wizard.intro")
                        || block.Text == Texts.T("wizard.clearTextRulesHint")
                        || block.Text == intervalHint));
                TextBox interval = ByAutomationId<TextBox>(dialog, "BoardAdmissionWatcherInterval");
                Assert.Equal(intervalHint, ToolTip.GetTip(interval));
                Assert.Equal(intervalHint, AutomationProperties.GetHelpText(interval));

                HelpButton help = ByName<HelpButton>(dialog, "BoardAdmissionHelpButton");
                Assert.True(help.IsEffectivelyVisible);
                HelpContent content = Assert.IsType<HelpContent>(help.Resolve());
                Assert.Equal(Texts.T("help.admissionRules.p1"), Assert.Single(content.Paragraphs));
                Assert.Equal(2, content.Bullets.Count);
                Assert.Equal(Texts.T("help.admissionRules.li1"), content.Bullets[0]);
                Assert.Equal(Texts.T("help.admissionRules.li2"), content.Bullets[1]);

                // At 980x720, at least 4 complete preview rows are visible inside BoardAdmissionPreview.
                Rect listBounds = BoundsInWindow(preview, dialog);
                int visibleRows = preview.GetVisualDescendants().OfType<CheckBox>()
                    .Where(box => box.Name == "BoardAdmissionInclude" && box.IsEffectivelyVisible)
                    .Select(box => box.FindAncestorOfType<ListBoxItem>() is Control item ? item : box)
                    .Distinct()
                    .Count(row => BoundsInWindow(row, dialog) is Rect rowRect
                        && rowRect.Top >= listBounds.Top - 1 && rowRect.Bottom <= listBounds.Bottom + 1);
                Assert.True(visibleRows >= 4, $"Expected at least 4 visible preview rows at 980x720 in {language}, got {visibleRows}.");
            }

            // Invalid interval reveals the inline error under the row and hides it again once corrected.
            TextBox watcherInterval = ByAutomationId<TextBox>(dialog, "BoardAdmissionWatcherInterval");
            string invalidText = Texts.T("wizard.watcher.intervalInvalid",
                Config.BoardWatcherIntervalMinutesMinimum, Config.BoardWatcherIntervalMinutesMaximum);
            watcherInterval.Text = "0";
            Layout(dialog);
            Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(),
                block => block.IsEffectivelyVisible && block.Text == invalidText);
            watcherInterval.Text = string.Empty;
            Layout(dialog);
            Assert.DoesNotContain(dialog.GetVisualDescendants().OfType<TextBlock>(),
                block => block.IsEffectivelyVisible && block.Text == invalidText);

            // At minimum size (640x560), outer body still does not scroll and fixed controls + preview rows fit cleanly.
            Size minimum = WorkspaceMetrics.DialogMinimumSize(DialogSize.XL);
            dialog.Width = minimum.Width;
            dialog.Height = minimum.Height;
            dialog.PlatformImpl!.Resize(minimum, WindowResizeReason.User);
            Layout(dialog);
            ScrollViewer minBody = ByName<ScrollViewer>(dialog, DialogFrame.BodyName);
            Assert.True(minBody.Extent.Height <= minBody.Viewport.Height + 0.5,
                $"Outer body overflowed at minimum size: extent={minBody.Extent.Height}, viewport={minBody.Viewport.Height}");
            ListBox minPreview = ByName<ListBox>(dialog, "BoardAdmissionPreview");
            Rect minListBounds = BoundsInWindow(minPreview, dialog);
            int minVisibleChecks = minPreview.GetVisualDescendants().OfType<CheckBox>()
                .Count(box => box.Name == "BoardAdmissionInclude" && box.IsEffectivelyVisible
                    && BoundsInWindow(box, dialog) is Rect boxRect
                    && boxRect.Top >= minListBounds.Top - 1 && boxRect.Bottom <= minListBounds.Bottom + 1);
            Assert.True(minVisibleChecks >= 1, "Expected at least 1 visible preview checkbox at minimum size.");
            Assert.True(BoundsInWindow(ByName<CheckBox>(dialog, "BoardAdmissionDirectFuture"), dialog).Bottom <= dialog.ClientSize.Height);
            Assert.True(BoundsInWindow(ByName<Button>(dialog, "BoardAdmissionApply"), dialog).Bottom <= dialog.ClientSize.Height);

            // Esc closes the open HelpPopover first and returns focus to "?"; a second Esc dismisses the dialog without applying.
            HelpButton helpButton = ByName<HelpButton>(dialog, "BoardAdmissionHelpButton");
            helpButton.Popover.ShowAt(helpButton);
            dialog.UpdateLayout();
            Layout(dialog);
            dialog.UpdateLayout();
            Assert.True(helpButton.Popover.IsOpen);
            StackPanel popoverBody = Assert.IsType<StackPanel>(helpButton.Popover.Content);
            Assert.True(popoverBody.IsFocused);

            TopLevel focusRoot = TopLevel.GetTopLevel(popoverBody) ?? dialog;
            focusRoot.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            (focusRoot.PlatformImpl != null ? focusRoot : dialog).KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Layout(dialog);
            Assert.False(helpButton.Popover.IsOpen);
            Assert.True(dialog.IsVisible);
            Assert.False(selection.IsCompleted);
            Assert.True(helpButton.IsFocused);

            dialog.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Layout(dialog);
            Assert.False(dialog.IsVisible);
            Assert.Null(BooruComponentDispatcher.Wait(selection));
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            owner.Close();
        }
    });

    private static Rect BoundsInWindow(Control control, Window window) =>
        new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(window)!.Value);

    [Fact]
    public void BoardArchiveUsesLeadingFooterIconsEmptyStateEllipsisTooltipsAndActivatesRowsWithEnterAndDoubleClick() => Run(() =>
    {
        using IDisposable desktop = PlatformManners.OverrideForTests(PlatformDesktop.LinuxGnome);
        var emptyBoard = new BoardArchiveLocation("empty", new Uri("https://boards.4chan.org/empty/archive"));
        var populatedBoard = new BoardArchiveLocation("g", new Uri("https://boards.4chan.org/g/archive"));
        var existing = new BoardArchiveThread("123", "https://boards.4chan.org/g/thread/123");
        var freshOne = new BoardArchiveThread("124", "https://boards.4chan.org/g/thread/124");
        var freshTwo = new BoardArchiveThread("125", "https://boards.4chan.org/g/thread/125");
        string longTitle = "Archived thread title " + new string('T', 200);
        string longOpeningPost = "Archived opening post " + new string('O', 300);
        List<string> watchRequests = new();

        BoardArchiveWindow dialog = new([emptyBoard, populatedBoard], (board, _) =>
            Task.FromResult<IReadOnlyList<BoardArchiveThread>?>(board == emptyBoard
                ? Array.Empty<BoardArchiveThread>()
                : new[] { existing, freshOne, freshTwo }),
            (thread, _) => Task.FromResult<BoardArchiveThreadDetails?>(
                new BoardArchiveThreadDetails(longTitle, longOpeningPost, SourceThreadState.Archived, thread == existing)),
            thread =>
            {
                watchRequests.Add(thread.Id);
                return Task.FromResult(new DesktopAdmissionResult(AdmissionStatus.Added, 42));
            },
            _ => { });
        dialog.Show();
        dialog.PlatformImpl!.Activated?.Invoke();
        try
        {
            Layout(dialog);

            // Footer splits leading tool actions (Retry, Open) from right-side Close and primary Watch.
            WrapPanel leading = ByName<WrapPanel>(dialog, DialogFooter.LeadingName);
            WrapPanel actions = ByName<WrapPanel>(dialog, DialogFooter.ActionsName);
            Assert.Equal(new[] { "BoardArchiveRetry", "BoardArchiveOpen" }, leading.Children.Select(control => control.Name).ToArray());
            Assert.Equal(new[] { "BoardArchiveClose", "BoardArchiveWatch" }, actions.Children.Select(control => control.Name).ToArray());

            Button refresh = ByName<Button>(dialog, "BoardArchiveRefresh");
            Button retry = ByName<Button>(dialog, "BoardArchiveRetry");
            Button open = ByName<Button>(dialog, "BoardArchiveOpen");
            Button watch = ByName<Button>(dialog, "BoardArchiveWatch");
            ComboBox boards = ByName<ComboBox>(dialog, "BoardArchiveBoards");
            ListBox rows = ByName<ListBox>(dialog, "BoardArchiveThreads");
            TextBlock status = ByName<TextBlock>(dialog, "BoardArchiveStatus");
            WorkspaceEmptyState empty = ByName<WorkspaceEmptyState>(dialog, "BoardArchiveEmpty");

            Assert.Equal("refresh-cw", IconButtons.KeyOf(refresh));
            Assert.Equal("refresh-cw", IconButtons.KeyOf(retry));
            Assert.Equal("external-link", IconButtons.KeyOf(open));
            Assert.True(ToolTip.GetShowOnDisabled(watch));

            // Empty board archive shows centered WorkspaceEmptyState while keeping status text intact.
            Assert.True(empty.IsVisible);
            Assert.False(rows.IsVisible);
            Assert.Equal(Texts.T("boardArchive.empty"), empty.Sentence!.Text);
            Assert.Equal(Texts.T("boardArchive.empty"), status.Text);

            // Switching to populated board hides empty state and reveals rows.
            boards.SelectedIndex = 1;
            Layout(dialog);
            Assert.False(empty.IsVisible);
            Assert.True(rows.IsVisible);
            Assert.Equal(3, rows.ItemCount);

            // Already-watched thread explains disabled Watch action and exposes ellipsis tooltips on Title and OP.
            rows.SelectedIndex = 0;
            Layout(dialog);
            Assert.False(watch.IsEnabled);
            Assert.Equal(Texts.T("admission.alreadyPresent"), ToolTip.GetTip(watch));
            TextBlock titleText = Assert.Single(dialog.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == longTitle);
            TextBlock opText = Assert.Single(dialog.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == longOpeningPost);
            Assert.Equal(longTitle, ToolTip.GetTip(titleText));
            Assert.Equal(longOpeningPost, ToolTip.GetTip(opText));

            // Enter on row 1 starts watching it.
            rows.SelectedIndex = 1;
            Layout(dialog);
            Assert.True(watch.IsEnabled);
            Assert.Null(ToolTip.GetTip(watch));
            Control row1 = rows.ContainerFromIndex(1)!;
            row1.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Layout(dialog);
            Assert.Equal(new[] { "124" }, watchRequests);
            Assert.False(watch.IsEnabled);
            Assert.Equal(Texts.T("admission.alreadyPresent"), ToolTip.GetTip(watch));

            // Double-click on row 2 starts watching it too.
            rows.SelectedIndex = 2;
            Layout(dialog);
            Assert.True(watch.IsEnabled);
            DoubleTap(rows.ContainerFromIndex(2)!);
            Layout(dialog);
            Assert.Equal(new[] { "124", "125" }, watchRequests);
            Assert.False(watch.IsEnabled);

            Texts.SetLanguage("de");
            Layout(dialog);
            Assert.Equal(Texts.T("admission.alreadyPresent"), ToolTip.GetTip(watch));
        }
        finally
        {
            dialog.Close();
            Layout(dialog);
        }
    });

    [Fact]
    public void BoardArchiveQueuesActivationWhileDetailsLoadAndDropsItOnSelectionChange() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.Initialize();
            Texts.SetLanguage("en");
            var board = new BoardArchiveLocation("g", new Uri("https://boards.4chan.org/g/archive"));
            var first = new BoardArchiveThread("201", "https://boards.4chan.org/g/thread/201");
            var second = new BoardArchiveThread("202", "https://boards.4chan.org/g/thread/202");
            var third = new BoardArchiveThread("203", "https://boards.4chan.org/g/thread/203");
            var alreadyWatched = new BoardArchiveThread("204", "https://boards.4chan.org/g/thread/204");
            var gone = new BoardArchiveThread("205", "https://boards.4chan.org/g/thread/205");
            Queue<(BoardArchiveThread Thread, CancellationToken Token, TaskCompletionSource<BoardArchiveThreadDetails?> Source)> detailReads = new();
            List<string> watchRequests = new();

            BoardArchiveWindow dialog = new([board], (_, _) =>
                Task.FromResult<IReadOnlyList<BoardArchiveThread>?>(new[] { first, second, third, alreadyWatched, gone }),
                (thread, token) =>
                {
                    TaskCompletionSource<BoardArchiveThreadDetails?> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    detailReads.Enqueue((thread, token, pending));
                    return pending.Task;
                },
                thread =>
                {
                    watchRequests.Add(thread.Id);
                    return Task.FromResult(new DesktopAdmissionResult(AdmissionStatus.Added, 42));
                },
                _ => { });
            dialog.Show();
            dialog.PlatformImpl!.Activated?.Invoke();
            try
            {
                Layout(dialog);
                ListBox rows = ByName<ListBox>(dialog, "BoardArchiveThreads");
                Button watch = ByName<Button>(dialog, "BoardArchiveWatch");
                TextBlock status = ByName<TextBlock>(dialog, "BoardArchiveStatus");
                Assert.Equal(5, rows.ItemCount);

                // First double-click while details are still loading queues activation for this exact selection.
                rows.SelectedIndex = 0;
                Layout(dialog);
                var firstRead = detailReads.Dequeue();
                Assert.Equal(first, firstRead.Thread);
                Assert.False(firstRead.Token.IsCancellationRequested);
                Assert.False(watch.IsEnabled);
                Assert.Equal(Texts.T("boardArchive.loadingThread"), status.Text);

                DoubleTap(rows.ContainerFromIndex(0)!);
                Layout(dialog);
                Assert.Empty(watchRequests);

                firstRead.Source.SetResult(new BoardArchiveThreadDetails("First", "OP 1", SourceThreadState.Archived, AlreadyWatching: false));
                await BooruTestSupport.WaitAsync(() => status.Text != Texts.T("boardArchive.loadingThread"),
                    "delayed details for first thread");
                Layout(dialog);
                Assert.Equal(new[] { "201" }, watchRequests);
                Assert.Equal(Texts.T("admission.added"), status.Text);
                Assert.False(watch.IsEnabled);
                Assert.Equal(Texts.T("admission.alreadyPresent"), ToolTip.GetTip(watch));

                // Changing selection before delayed details arrive drops the queued activation for both threads.
                rows.SelectedIndex = 1;
                Layout(dialog);
                var secondRead = detailReads.Dequeue();
                Assert.Equal(second, secondRead.Thread);
                DoubleTap(rows.ContainerFromIndex(1)!);
                Layout(dialog);
                Assert.Equal(new[] { "201" }, watchRequests);

                rows.SelectedIndex = 2;
                Layout(dialog);
                var thirdRead = detailReads.Dequeue();
                Assert.Equal(third, thirdRead.Thread);
                Assert.True(secondRead.Token.IsCancellationRequested);
                Assert.False(thirdRead.Token.IsCancellationRequested);
                Assert.Equal(Texts.T("boardArchive.loadingThread"), status.Text);

                // Late response for the superseded thread must neither trigger a watch nor unlock controls.
                secondRead.Source.SetResult(new BoardArchiveThreadDetails("Second", "OP 2", SourceThreadState.Archived, AlreadyWatching: false));
                Layout(dialog);
                Assert.Equal(new[] { "201" }, watchRequests);
                Assert.False(watch.IsEnabled);
                Assert.Equal(Texts.T("boardArchive.loadingThread"), status.Text);

                // Current selection finishes loading without inheriting the dropped activation.
                thirdRead.Source.SetResult(new BoardArchiveThreadDetails("Third", "OP 3", SourceThreadState.Archived, AlreadyWatching: false));
                await BooruTestSupport.WaitAsync(() => status.Text != Texts.T("boardArchive.loadingThread"),
                    "delayed details for third thread after selection change");
                Layout(dialog);
                Assert.Equal(new[] { "201" }, watchRequests);
                Assert.True(watch.IsEnabled);
                Assert.Equal(Texts.T("sources.archived"), status.Text);

                // Returning to the earlier thread with a single selection only previews it.
                rows.SelectedIndex = 1;
                Layout(dialog);
                var secondAgainRead = detailReads.Dequeue();
                Assert.Equal(second, secondAgainRead.Thread);
                secondAgainRead.Source.SetResult(new BoardArchiveThreadDetails("Second", "OP 2", SourceThreadState.Archived, AlreadyWatching: false));
                await BooruTestSupport.WaitAsync(() => status.Text != Texts.T("boardArchive.loadingThread"),
                    "second thread re-selected without activation");
                Layout(dialog);
                Assert.Equal(new[] { "201" }, watchRequests);
                Assert.True(watch.IsEnabled);
                Assert.Equal(Texts.T("sources.archived"), status.Text);

                // Enter on an unselected row selects it and queues activation until its delayed details arrive.
                Control row2 = rows.ContainerFromIndex(2)!;
                row2.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
                Layout(dialog);
                var enterRead = detailReads.Dequeue();
                Assert.Equal(third, enterRead.Thread);
                Assert.Equal(new[] { "201" }, watchRequests);
                enterRead.Source.SetResult(new BoardArchiveThreadDetails("Third", "OP 3", SourceThreadState.Archived, AlreadyWatching: false));
                await BooruTestSupport.WaitAsync(() => status.Text != Texts.T("boardArchive.loadingThread"),
                    "delayed details for Enter-activated thread");
                Layout(dialog);
                Assert.Equal(new[] { "201", "203" }, watchRequests);
                Assert.Equal(Texts.T("admission.added"), status.Text);

                // Queued activation still respects AlreadyWatching and gone detail outcomes.
                rows.SelectedIndex = 3;
                Layout(dialog);
                var watchedRead = detailReads.Dequeue();
                DoubleTap(rows.ContainerFromIndex(3)!);
                watchedRead.Source.SetResult(new BoardArchiveThreadDetails("Watched", "OP 4", SourceThreadState.Archived, AlreadyWatching: true));
                await BooruTestSupport.WaitAsync(() => status.Text != Texts.T("boardArchive.loadingThread"),
                    "already watched delayed details");
                Layout(dialog);
                Assert.Equal(new[] { "201", "203" }, watchRequests);
                Assert.Equal(Texts.T("admission.alreadyPresent"), status.Text);

                rows.SelectedIndex = 4;
                Layout(dialog);
                var goneRead = detailReads.Dequeue();
                DoubleTap(rows.ContainerFromIndex(4)!);
                goneRead.Source.SetResult(null);
                await BooruTestSupport.WaitAsync(() => status.Text != Texts.T("boardArchive.loadingThread"),
                    "gone thread delayed details");
                Layout(dialog);
                Assert.Equal(new[] { "201", "203" }, watchRequests);
                Assert.Equal(Texts.T("boardArchive.gone"), status.Text);
            }
            finally
            {
                if (dialog.IsVisible) dialog.Close();
                while (detailReads.Count > 0) detailReads.Dequeue().Source.TrySetResult(null);
                Layout(dialog);
                Texts.SetLanguage("en");
            }
        });

    [Fact]
    public void DownloadLinkCollectionSupportsPrimaryEnterExplainsDisabledSubmitAndShowsNonBlockingEmptyState() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.Initialize();
            Texts.SetLanguage("en");
            const string entry = "https://boards.4chan.org/g/thread/123";
            int checks = 0;

            // Verify macOS vs Linux/Windows Primary+Enter shortcut mapping and display.
            Assert.Equal("⌘↩", DownloadLinkCollectionWindow.ReviewShortcutDisplay(ShortcutPlatform.MacOS));
            Assert.Equal("Ctrl+Enter", DownloadLinkCollectionWindow.ReviewShortcutDisplay(ShortcutPlatform.Linux));
            Assert.True(DownloadLinkCollectionWindow.IsReviewShortcut(
                new KeyEventArgs { Key = Key.Enter, KeyModifiers = KeyModifiers.Meta }, ShortcutPlatform.MacOS));
            Assert.False(DownloadLinkCollectionWindow.IsReviewShortcut(
                new KeyEventArgs { Key = Key.Enter, KeyModifiers = KeyModifiers.Control }, ShortcutPlatform.MacOS));
            Assert.True(DownloadLinkCollectionWindow.IsReviewShortcut(
                new KeyEventArgs { Key = Key.Enter, KeyModifiers = KeyModifiers.Control }, ShortcutPlatform.Linux));
            Assert.False(DownloadLinkCollectionWindow.IsReviewShortcut(
                new KeyEventArgs { Key = Key.Enter, KeyModifiers = KeyModifiers.None }, ShortcutPlatform.Linux));

            using var dialog = new DownloadLinkCollectionWindow(null, (entries, _) =>
            {
                checks++;
                return Task.FromResult(entries
                    .Select(item => (DownloadLinkResolution?)new DownloadLinkResolution(DownloadLinkState.Ready, new(item, "4chan", "g")))
                    .ToArray());
            }, () => Task.FromResult<string?>(null));
            Window owner = new() { Width = 900, Height = 650 };
            try
            {
                owner.Show();
                _ = dialog.ShowDialog<string[]?>(owner);
                Layout(dialog);

                TextBox editor = ByAutomationId<TextBox>(dialog, "DownloadsLinkCollectionDraft");
                ListBox rows = ByAutomationId<ListBox>(dialog, "DownloadsLinkCollectionRows");
                Button review = ByAutomationId<Button>(dialog, "DownloadsLinkCollectionReview");
                Button submit = ByAutomationId<Button>(dialog, "DownloadsLinkCollectionSubmit");
                WorkspaceEmptyState empty = ByName<WorkspaceEmptyState>(dialog, "DownloadsLinkCollectionEmpty");

                // Empty list displays non-hit-testable empty state so Drag-and-Drop reaches the list.
                Assert.True(empty.IsVisible);
                Assert.False(empty.IsHitTestVisible);
                Assert.Equal(Texts.T("downloads.collectLinks.hint"), empty.Sentence!.Text);
                Assert.True(rows.IsVisible);

                // Disabled Submit explains why; Review advertises the Primary+Enter shortcut.
                Assert.False(submit.IsEnabled);
                Assert.True(ToolTip.GetShowOnDisabled(submit));
                Assert.Equal(Texts.T("downloads.collectLinks.hint"), ToolTip.GetTip(submit));
                Assert.Equal(Texts.T("downloads.collectLinks.review") + " · " + DownloadLinkCollectionWindow.ReviewShortcutDisplay(),
                    ToolTip.GetTip(review));

                // Plain Enter stays a multiline edit key; Primary+Enter triggers link review.
                editor.Text = entry;
                Layout(dialog);
                editor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
                Assert.Equal(0, checks);

                KeyModifiers primary = EffectiveShortcutBindings.CurrentPlatform == ShortcutPlatform.MacOS
                    ? KeyModifiers.Meta : KeyModifiers.Control;
                KeyEventArgs reviewKey = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = primary };
                editor.RaiseEvent(reviewKey);
                Assert.True(reviewKey.Handled);
                await BooruTestSupport.WaitAsync(() => submit.IsEnabled && rows.Items.Count == 1, "Primary+Enter link review");
                Layout(dialog);

                Assert.Equal(1, checks);
                Assert.False(empty.IsVisible);
                Assert.Null(ToolTip.GetTip(submit));

                // Unreviewed leftover draft disables Submit again and explains why via ShowOnDisabled tooltip.
                editor.Text = "https://boards.4chan.org/g/thread/124";
                Layout(dialog);
                Assert.False(submit.IsEnabled);
                Assert.Equal(Texts.T("downloads.collectLinks.hint"), ToolTip.GetTip(submit));

                Texts.SetLanguage("de");
                Layout(dialog);
                Assert.Equal(Texts.T("downloads.collectLinks.hint"), ToolTip.GetTip(submit));
                Assert.Equal(Texts.T("downloads.collectLinks.review") + " · " + DownloadLinkCollectionWindow.ReviewShortcutDisplay(),
                    ToolTip.GetTip(review));
                Assert.Equal(Texts.T("downloads.collectLinks.hint"), empty.Sentence!.Text);
            }
            finally
            {
                if (dialog.IsVisible) dialog.Close();
                owner.Close();
                Texts.SetLanguage("en");
            }
        });

    private static T ByName<T>(Visual root, string name) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => control.Name == name);

    private static T ByAutomationId<T>(Visual root, string id) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void DoubleTap(Control target)
    {
        using Pointer pointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        target.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent,
            new PointerEventArgs(InputElement.PointerReleasedEvent, target, pointer, target, default, 0,
                PointerPointProperties.None, KeyModifiers.None)));
    }

    private static void Layout(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Run(Action test) => BooruComponentDispatcher.Run(() =>
    {
        using var platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        try { test(); }
        finally { Texts.SetLanguage("en"); }
    });
}

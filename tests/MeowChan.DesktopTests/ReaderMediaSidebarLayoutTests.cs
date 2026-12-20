using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform;
using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ReaderMediaSidebarLayoutTests
{
    [Theory]
    [InlineData(1380, 860)]
    [InlineData(1920, 1040)]
    public void FloatingFactsCanUseMoreHeightThanTheEmbeddedInfoLimit(int width, int height)
        => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        const string hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        ReaderMediaSidebar sidebar = new();
        sidebar.ConfigureInfo(ReaderMediaPreferences.Default with { MediaSidebarInfo = "Always",
            MediaSidebarFacts = true, MediaSidebarInfoMaximumShare = 25, MediaSidebarAutoHide = false });
        Window window = new() { Width = width, Height = height,
            Content = new Border { Width = 340, HorizontalAlignment = HorizontalAlignment.Right, Child = sidebar } };
        try
        {
            window.Show();
            sidebar.Describe("No. 42", "medium.png", "1280 × 720", true, mediumKey: "medium");
            sidebar.SetSourceFacts("4chan /g/ · 42", "Demo artist", "2026-12-10", 123, 364, null, hash: hash);
            ContextGestures.Settle(window);
            ContextGestures.Click(sidebar.InfoToggle);
            ContextGestures.Settle(window);

            var popup = sidebar.FactsFlyout;
            Assert.True(popup.IsOpen);
            var frame = Assert.IsType<Border>(popup.Content);
            DockedMediaFlyoutTests.AssertDockPopup(frame, sidebar.InfoToggle, sidebar, sidebar.PopupHeader, 280);
            Assert.True(frame.MaxHeight > sidebar.Bounds.Height * .25);
            Assert.InRange(popup.Body.Extent.Height - popup.Body.Viewport.Height, -1, 1);
            var hashField = Assert.Single(popup.Body.GetVisualDescendants().OfType<SelectableTextBlock>(),
                field => field.Name == "ReaderMediaSidebarHash");
            Assert.Equal(hash[..12] + "…" + hash[^4..], hashField.Text);
            Assert.Equal(hash, ToolTip.GetTip(hashField));
            Assert.True(hashField.IsEffectivelyVisible);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void FactsUpdateInTheOpenPopupWithoutResizingTheFrame() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ReaderMediaSidebar sidebar = new() { DecisionKeyContext = "reader" };
        sidebar.ConfigureInfo(ReaderMediaPreferences.Default with { MediaSidebarInfo = "Always",
            MediaSidebarFacts = true, MediaSidebarAutoHide = false });
        Window window = new() { Width = 340, Height = 720, Content = sidebar };
        try
        {
            window.Show();
            sidebar.Describe("No. 42", "medium.png", "", true, mediumKey: "medium");
            ContextGestures.Settle(window);
            Assert.False(sidebar.FactsFlyout.IsOpen);
            ContextGestures.Click(sidebar.InfoToggle);
            ScrollViewer slot = sidebar.FactsFlyout.Body;
            Assert.True(sidebar.FactsFlyout.IsOpen);
            double originalFrame = sidebar.Frame.Bounds.Height;
            TaskCompletionSource<string> author = new(TaskCreationOptions.RunContinuationsAsynchronously);
            sidebar.LoadMetadata(token => author.Task.WaitAsync(token), _ => true, () => true,
                result => sidebar.SetSourceFacts("4chan /g/ · 42", result, "2026-12-10", 123, null, null));
            ContextGestures.Settle(window);
            Assert.Equal(originalFrame, sidebar.Frame.Bounds.Height);

            author.SetResult("Demo artist");
            await sidebar.MetadataTask;
            ContextGestures.Settle(window);
            Assert.Equal(originalFrame, sidebar.Frame.Bounds.Height);
            Assert.InRange(slot.Extent.Height - slot.Viewport.Height, -1, 1);
            Assert.Contains(slot.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == "Demo artist");
        }
        finally
        {
            sidebar.CancelMetadataLoad();
            window.Close();
        }
    });

    [Theory]
    [InlineData(120, 400, false)]
    [InlineData(800, 200, true)]
    public void TaggingBottomDockFitsThePreviewAndShowsFactsWithoutMovingTheFrame(int width, int height, bool reachesCap) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ReaderMediaSidebar sidebar = new(keyboardActions: true, colorLabelActions: true, keepInlineEditor: true);
            Window window = new() { Content = sidebar, Width = 952, Height = 500 };
            string hash = new string('a', 60) + "bcde";
            int detachments = 0;
            int postActivations = 0;
            sidebar.Frame.DetachedFromVisualTree += (_, _) => detachments++;
            try
            {
                window.Show();
                sidebar.Describe("No. 42", "medium.png", $"{width} × {height}", true, mediumKey: "medium");
                sidebar.SetSourceFacts("4chan /g/ · 1", null, "2026-12-10", 123, null, null, hash: hash);
                sidebar.SetBottomActions(new(Location: () => Task.CompletedTask,
                    Post: () => { postActivations++; return Task.CompletedTask; }), "42");
                WriteableBitmap image = new(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
                sidebar.ShowPicture(image, bitmap => bitmap.Dispose(), false, double.PositiveInfinity, double.PositiveInfinity,
                    "medium", image.PixelSize);

                sidebar.SetDockPlacement(atBottom: true, width: window.Width);
                ContextGestures.Settle(window);
                ContextGestures.Settle(window);
                Assert.True(sidebar.UsesHorizontalContentLayout);
                Assert.True(sidebar.Frame.Bounds.Height > 350);
                double cap = (sidebar.Bounds.Width - sidebar.Padding.Left - sidebar.Padding.Right - WorkspaceMetrics.Space12) * 0.55;
                Assert.InRange(sidebar.Card.Bounds.Width, reachesCap ? cap - 2 : 96, reachesCap ? cap + 2 : cap / 2);
                var header = Assert.IsType<MediaCompactHeader>(sidebar.HeaderRow);
                Assert.False(header.Meta.IsVisible);
                Assert.Null(ToolTip.GetTip(header.Meta));
                Rect frame = sidebar.Frame.Bounds;
                ContextGestures.Click(sidebar.InfoToggle);
                Assert.True(sidebar.FactsFlyout.IsOpen);
                Assert.Equal(frame, sidebar.Frame.Bounds);
                var hashValue = Assert.Single(sidebar.FactsFlyout.Body.GetVisualDescendants().OfType<SelectableTextBlock>(), item => item.Name == "ReaderMediaSidebarHash");
                Assert.Equal("aaaaaaaaaaaa…bcde", hashValue.Text);
                Assert.True(hashValue.IsEffectivelyVisible);
                Button copy = Assert.Single(sidebar.FactsFlyout.Body.GetVisualDescendants().OfType<Button>(), item => item.Name == "ReaderMediaSidebarCopyHash");
                Assert.True(copy.IsEffectivelyVisible);
                var clipboard = window.Clipboard!;
                copy.Command!.Execute(null);
                Assert.Equal(hash, BooruComponentDispatcher.Wait(clipboard.TryGetTextAsync()));
                Button post = Assert.Single(sidebar.FactsFlyout.Body.GetVisualDescendants().OfType<Button>(), item => item.Name == "ReaderMediaSidebarPostLink");
                post.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, postActivations);

                sidebar.SetDockPlacement(atBottom: false);
                ContextGestures.Settle(window);
                Assert.False(sidebar.UsesHorizontalContentLayout);
                Assert.False(sidebar.FactsFlyout.IsOpen);
                Assert.False(header.Meta.IsEffectivelyVisible);
                Assert.DoesNotContain(sidebar.GetVisualDescendants().OfType<Button>(),
                    item => item.Name == "ReaderMediaSidebarCopyHash" && item.IsEffectivelyVisible);
                Assert.Equal(0, detachments);
            }
            finally
            {
                sidebar.ReleasePicture();
                window.Close();
            }
        });

    [Fact]
    public void ConfirmedTaggingStageWidthFollowsAnImportedValueAndThenAReset() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ReaderMediaSidebar sidebar = new(keyboardActions: true, colorLabelActions: true, keepInlineEditor: true);
        int saved = 220;
        sidebar.ConfigureBottomStageWidth(() => saved, width => { saved = width; return Task.CompletedTask; });
        Window window = new() { Content = sidebar, Width = 1080, Height = 500 };
        try
        {
            window.Show();
            sidebar.Describe("No. 42", "medium.png", "160 × 120", true, mediumKey: "medium");
            sidebar.SetDockPlacement(atBottom: true, width: window.Width);
            ContextGestures.Settle(window);
            Assert.True(sidebar.UsesHorizontalContentLayout);
            var grip = Assert.IsAssignableFrom<Control>(sidebar.BottomStageGrip);
            Assert.Equal(220, sidebar.BottomStageWidth);
            grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
            BooruComponentDispatcher.WaitUntil(() => saved > 220, "stage width saved after resizing");
            Assert.Equal(saved, sidebar.BottomStageWidth);

            saved = 360;
            sidebar.RefreshBottomStageWidth();
            ContextGestures.Settle(window);
            Assert.Equal(360, sidebar.BottomStageWidth);
            double importedGripX = grip.Bounds.X;

            saved = 0;
            sidebar.RefreshBottomStageWidth();
            ContextGestures.Settle(window);
            Assert.InRange(sidebar.BottomStageWidth, 270, 310);
            Assert.True(grip.Bounds.X < importedGripX);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void TaggingBottomDockActionsLeaveWorkspaceShortcutsWithTheirOwners() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ShortcutBindingsSection saved = ShortcutService.CurrentSection;
        ShortcutService.Publish(new());
        int folderOpens = 0, linkCopies = 0, dockClicks = 0;
        ReaderMediaSidebar sidebar = new(keyboardActions: true, keepInlineEditor: true);
        // r93: the Tagging sidebar is the shared stage; its actions are the bar's ⤢ and "…", no row of text buttons.
        MediaStageBar stageBar = sidebar.AttachStageBar("TaggingStageBar", _ => true, rate: false);
        Button folder = CommandBindings.CreateButton("location.open-folder", () => folderOpens++);
        Button copyLink = CommandBindings.CreateButton("post.copy-link", () => linkCopies++);
        Window window = new() { Content = new DockPanel { Children = { folder, copyLink, sidebar } }, Width = 1200, Height = 500 };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            sidebar.Describe("No. 42", "medium.png", "", true, mediumKey: "medium");
            sidebar.SetSourceFacts("4chan /g/ · 1", null, "2026-12-10", 123, null, null, hash: new string('a', 64));
            sidebar.SetBottomActions(new(Post: ClickDock, Folder: ClickDock, CopyLink: ClickDock, Gallery: ClickDock), "42");
            sidebar.SetDockPlacement(atBottom: true, width: window.Width);
            ContextGestures.Settle(window);
            Assert.True(sidebar.UsesHorizontalContentLayout);

            Assert.DoesNotContain(sidebar.GetVisualDescendants().OfType<ActionToolBar>(), _ => true);
            Assert.Same(sidebar.Open, stageBar.Gallery);
            Assert.NotNull(stageBar.More);
            // r93: ⓘ sits at the picture corner of the stage and shows with the picture.
            RenderTargetBitmap picture = new(new PixelSize(64, 48));
            sidebar.ShowPicture(picture, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity, "medium");
            ContextGestures.Settle(window);
            ContextGestures.Click(sidebar.InfoToggle);
            Button hash = Assert.Single(sidebar.FactsFlyout.Body.GetVisualDescendants().OfType<Button>(),
                button => button.Name == "ReaderMediaSidebarCopyHash" && button.IsEffectivelyVisible);
            Assert.Null(CommandBindings.ActionId(hash));
            Assert.Equal(Texts.T("media.fact.copyHash"), ToolTip.GetTip(hash));
            sidebar.FactsFlyout.Hide();

            KeyModifiers primary = ShortcutService.Current.Platform == ShortcutPlatform.MacOS ? KeyModifiers.Meta : KeyModifiers.Control;
            Assert.False(Route(Key.C, primary));
            Assert.False(Route(Key.T));
            Assert.True(Route(Key.O, primary));
            Assert.True(Route(Key.C, primary | KeyModifiers.Shift));
            Assert.Equal(1, folderOpens);
            Assert.Equal(1, linkCopies);
            Assert.Equal(0, dockClicks);

        }
        finally
        {
            window.Close();
            ShortcutService.Publish(saved);
        }

        Task ClickDock() { dockClicks++; return Task.CompletedTask; }
        bool Route(Key key, KeyModifiers modifiers = KeyModifiers.None)
        {
            var press = new KeyEventArgs { Key = key, KeyModifiers = modifiers, Source = window };
            bool routed = CommandBindings.RouteVisibleActions(window, press);
            Assert.Equal(routed, press.Handled);
            return routed;
        }
    });

    [Fact]
    public void TaggingBottomDockTagsUseTheInlineEditorAndRetireItWhenTheMediumChanges() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        PrivateTagStore store = new(profile.Path, lease);
        string hash = new('a', 64);
        MediaLibraryEntry entry = new(new ResourceId("4chan", "g", "1"), "Thread", 1, DateTimeOffset.UtcNow, null,
            "1", 1, null, 0, "att-v1:" + hash, "/dir", "asset", hash, 1, "m1", "original", "one.png",
            SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);
        var subject = Assert.IsType<MediaTagSubject.Bound>(MediaTagSubjects.Of(entry));
        MediaSelectionTagServices services = new(
            () => new PrivateTagLoadSnapshot(PrivateTagLoadState.Ready, store.ReadSnapshot(), null),
            (name, subjects, revision, token) => Task.FromResult(store.DefineAndSetMediaSubjects(name, subjects, revision, token)),
            (tag, subjects, assigned, revision, token) => Task.FromResult(store.SetMediaSubjects(tag, subjects, assigned, revision, token)));
        ReaderMediaSidebar sidebar = new(keyboardActions: true, keepInlineEditor: true);
        Window window = new() { Content = sidebar, Width = 952, Height = 500 };
        try
        {
            window.Show();
            sidebar.SetDockPlacement(atBottom: true, width: window.Width);
            sidebar.Describe("No. 1", "one.png", "", true, mediumKey: "one");
            sidebar.SetBottomTagTarget(subject, services);
            BooruComponentDispatcher.WaitUntil(() => InlineEditor() != null, "inline tag input for the selected file");
            QuickTagSurface editor = InlineEditor()!;
            editor.Input.Text = "portrait";
            Assert.True(BooruComponentDispatcher.Wait(editor.CommitTypedAsync()));
            Assert.Null(QuickTagPopover.Current);
            Assert.Equal("portrait", Assert.Single(store.ReadSnapshot().TagsOf(subject)).Name.Display);

            sidebar.Describe("No. 2", "two.png", "", true, mediumKey: "two");
            Assert.Null(InlineEditor());
            Assert.False(BooruComponentDispatcher.Wait(editor.CommitTypedAsync()));
        }
        finally { window.Close(); }

        QuickTagSurface? InlineEditor() => sidebar.GetVisualDescendants().OfType<QuickTagSurface>().SingleOrDefault();
    });

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void DockedActionsStayVisibleWhenTheOverlayTimesOut(bool pinned, bool hasTags, bool autoHide) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ReaderMediaSidebar panel = new(keyboardActions: true, colorLabelActions: true, keepInlineEditor: true);
            panel.ConfigureInfo(ReaderMediaPreferences.Default with { MediaSidebarPinned = pinned, MediaSidebarAutoHide = autoHide });
            panel.Describe("No. 7", "portrait.png", "", true);
            panel.SetTags(hasTags ? ["portrait"] : [], null);
            MediaColorLabelEditor editor = panel.ColorLabelEditor!;
            editor.Configure(() => true, true, "red", _ => Task.CompletedTask);
            Window window = new() { Content = panel, Width = 480, Height = 720, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                ContextGestures.Settle(window);
                Assert.True(panel.Frame.Focus());
                Rect footer = panel.Details.Bounds;
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                long expiry = now + 60 * System.Diagnostics.Stopwatch.Frequency;
                panel.ObserveIdle(expiry);
                // Complete an optional surface fade using the same clock as the idle observation.
                expiry += 10 * System.Diagnostics.Stopwatch.Frequency;
                panel.ObserveIdle(expiry);
                window.UpdateLayout();
                bool footerVisible = pinned || !autoHide;
                Assert.Equal(!autoHide, panel.HeaderRow.IsEffectivelyVisible);
                Assert.Equal(footerVisible, editor.IsEffectivelyVisible);
                if (!footerVisible) return;
                Assert.Equal(1, panel.Details.Opacity);
                Assert.Equal(footer, panel.Details.Bounds);

                Assert.True(editor.Focus(NavigationMethod.Tab));
                panel.ObserveIdle(expiry);
                Assert.True(panel.HeaderRow.IsEffectivelyVisible);
                MenuFlyout menu = Assert.IsType<MenuFlyout>(editor.Flyout);
                menu.ShowAt(editor);
                Dispatcher.UIThread.RunJobs();
                Assert.True(menu.IsOpen);
                panel.ObserveIdle(expiry);
                Assert.True(panel.HeaderRow.IsEffectivelyVisible);
                Assert.True(menu.IsOpen);
                menu.Hide();
                Assert.True(editor.Focus(NavigationMethod.Tab));
                panel.ObserveIdle(expiry);
                Assert.True(editor.IsFocused);
                Assert.True(editor.IsEffectivelyVisible);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void LargeHeaderTextUsesItsMeasuredHeightAndKeepsTheSameActionsOnRelayout() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ReaderMediaSidebar panel = new();
        panel.Describe("No. 7", "portrait.png", "", true, new(2, 8, false));
        MediaCompactHeader header = Assert.IsType<MediaCompactHeader>(panel.HeaderRow);
        panel.Title.FontSize = header.Meta.FontSize = header.Position.FontSize = 38;
        Size size = new(720, 640);
        Window window = new() { Content = panel, Width = size.Width, Height = size.Height };
        try
        {
            window.Show();
            foreach ((int width, bool single) in new[] { (720, true), (360, false) })
            {
                BooruReviewTestPlatform.Resize(window, width);
                ContextGestures.Settle(window);
                Assert.Equal(single, header.UsesSingleRow);
                Button[] actions = [panel.FavoriteButton, panel.InfoToggle, panel.Open, panel.SettingsButton, panel.Close];
                Rect[] bounds = actions.Select(action => action.Bounds).ToArray();
                for (int pass = 0; pass < 3; pass++)
                {
                    header.InvalidateMeasure();
                    ContextGestures.Settle(window);
                    Assert.Equal(single, header.UsesSingleRow);
                    Assert.Equal(bounds, actions.Select(action => action.Bounds));
                    Assert.All(new[] { panel.Title, header.Position }, text =>
                    {
                        Assert.True(text.IsEffectivelyVisible && text.Bounds.Height > 32);
                        Assert.True(text.Bounds.Height + 1 >= text.TextLayout.Height);
                    });
                }
            }
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VideoRowKeepsEightDipAboveAndBelowTheTransport(bool dark) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ReaderMediaSidebar sidebar = new();
        sidebar.VideoRow.Children.Add(new TextBlock { Text = "Transport" });
        Window window = new() { Width = 360, Height = 720, Content = sidebar, RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light };
        try
        {
            window.Show();
            window.UpdateLayout();
            Control card = SidePanelDesignTests.ById<Control>(sidebar, "ReaderMediaSidebarCard");
            Control frame = SidePanelDesignTests.ById<Control>(sidebar, "ReaderMediaSidebarFrame");
            Control video = SidePanelDesignTests.ById<Control>(sidebar, "ReaderMediaSidebarVideoRow");
            double Top(Control control) => control.TranslatePoint(default, card)!.Value.Y;
            double Bottom(Control control) => Top(control) + control.Bounds.Height;

            // Padding audit §2, rank 8: the space between video and strip is shared, and the last row keeps 8 dip at the card edge.
            Assert.True(video.IsEffectivelyVisible);
            Assert.Equal(8, Top(video) - Bottom(frame) - frame.Margin.Bottom);
            Assert.Equal(8, card.Bounds.Height - Bottom(video));

            sidebar.ShowStrip(3, 0, 3, index => "file" + index, samePost: false);
            window.UpdateLayout();
            Control strip = SidePanelDesignTests.ById<Control>(sidebar, "ReaderMediaSidebarStripRow");
            Assert.True(strip.IsEffectivelyVisible);
            Assert.Equal(8, Top(video) - Bottom(frame) - frame.Margin.Bottom);
            Assert.Equal(8, Top(strip) - Bottom(video));
            Assert.Equal(8, card.Bounds.Height - Bottom(strip));

            sidebar.ClearStrip();
            window.UpdateLayout();
            Assert.Equal(8, card.Bounds.Height - Bottom(video));
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DecisionErrorKeepsClearOfTheInfoBarEdges(bool dark) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ReaderMediaSidebar sidebar = new();
        sidebar.Describe("No. 42", "picture.png", "640×480", true);
        const string message = "Could not save the favorite.";
        sidebar.ConfigureFavorite(() => true, () => false, () => Task.CompletedTask, error: () => message);
        Window window = new() { Width = 360, Height = 720, Content = sidebar, RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light };
        try
        {
            window.Show();
            window.UpdateLayout();

            // Padding audit §2, rank 7: the error row keeps 8 dip at both sides and below, with 4 dip above.
            var error = SidePanelDesignTests.ById<TextBlock>(sidebar, "ReaderMediaSidebarDecisionError");
            // The tag flyout moved errors onto the picture overlay, outside the legacy info bar.
            var details = Assert.IsAssignableFrom<Panel>(error.GetVisualParent());
            Assert.True(error.IsEffectivelyVisible);
            Assert.Equal(message, error.Text);
            Point topLeft = error.TranslatePoint(default, details)!.Value;
            Assert.Equal(8, topLeft.X);
            Assert.Equal(8, details.Bounds.Width - topLeft.X - error.Bounds.Width);
            Assert.Equal(8, details.Bounds.Height - topLeft.Y - error.Bounds.Height);
            Assert.Equal(4, error.Margin.Top);
        }
        finally { window.Close(); }
    });

    internal static void OnDispatcher(Action test)
    {
        using IDisposable platform = AvaloniaTestPlatform.EnterSkia();
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable scope = AvaloniaLocator.EnterScope();
            AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
            TokenApplication.Bind();
            Texts.Initialize();
            Texts.SetLanguage("en");
            try { test(); }
            finally { Texts.SetLanguage("en"); }
        });
    }

    internal static ArchivePage Page() => new(_ => Task.FromResult<ArchiveReader>(null!), (_, _) => Task.CompletedTask, _ => { });

    internal static void Layout(Control root, Size size)
    {
        // No window/layout manager in this fixture: settle the real visual tree.
        for (int pass = 0; pass < 4; pass++)
        {
            foreach (Layoutable child in root.GetVisualDescendants().OfType<Layoutable>().Reverse()) child.InvalidateMeasure();
            root.InvalidateMeasure();
            root.Measure(size);
            root.Arrange(new Rect(size));
            BooruComponentDispatcher.DrainJobs();
        }
    }

    [Fact]
    public void WideSidebarWaitsForTheSplitterEvenWhenOnlyTheReaderPaneGainsRoom() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        GridSplitter splitter = new() { ResizeDirection = GridResizeDirection.Columns, Width = 6 };
        Grid.SetColumn(splitter, 1);
        Grid page = new() { ColumnDefinitions = new("*,6,*"), Children = { splitter } };
        int updates = 0;
        WideSidebarLayout tracker = new(page, () => (true, 1600), () => updates++);
        Window window = new() { Width = 1920, Height = 900, Content = page };
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            Assert.False(tracker.UsesWideChoice(MediaSidebarPlacement.Auto, fitsOnSide: false));
            int before = updates;
            splitter.RaiseEvent(new VectorEventArgs { RoutedEvent = Thumb.DragStartedEvent, Vector = default });
            Assert.False(tracker.UsesWideChoice(MediaSidebarPlacement.Auto, fitsOnSide: true));
            ContextGestures.Settle(window);
            Assert.Equal(before, updates);
            splitter.RaiseEvent(new VectorEventArgs { RoutedEvent = Thumb.DragCompletedEvent, Vector = default });
            ContextGestures.Settle(window);
            Assert.Equal(before + 1, updates);
            Assert.True(tracker.UsesWideChoice(MediaSidebarPlacement.Auto, fitsOnSide: true));
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WideSidebarFollowsItsOwnPageAndLeavesTheNarrowSwitchAlone(bool largeReader) =>
        BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ArchivePage page = Page();
        Config saved = new() { ReaderMediaSidebar = false };
        page.ApplyReaderMediaPreferences(ReaderMediaPreferences.From(saved));
        page.SaveReaderMediaSwitches = (update, _) => { update(saved); return Task.CompletedTask; };
        Control root = page;
        if (largeReader)
        {
            Grid pane = page.FindControl<Grid>("ArchiveReaderPane")!;
            ((Grid)pane.Parent!).Children.Remove(pane);
            typeof(ArchivePage).GetField("_largeReader", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(page, true);
            root = (Control)typeof(ArchivePage).GetMethod("WrapLargeReader", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(page, [pane])!;
        }
        root.Width = 1599;
        Window window = new() { Width = 2000, Height = 900, Content = root };
        try
        {
            window.Show();
            Check(1599, false);
            root.SetValue(WideSidebarLayout.CoveredProperty, true);
            Check(1600, false);
            root.SetValue(WideSidebarLayout.CoveredProperty, false);
            Check(1600, true);
            Check(1568, true);
            Check(1567, false);
            Check(1600, true);
            page.CloseMediaSidebar();
            Check(1600, false);
            Assert.True(saved.ReaderMediaSidebarClosedWide);
            Assert.False(saved.ReaderMediaSidebar);
            Config restored = JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(saved))!;
            page.ApplyReaderMediaPreferences(ReaderMediaPreferences.From(restored) with { WideSidebarAutoOpen = false });
            Check(1600, false);
            page.ApplyReaderMediaPreferences(ReaderMediaPreferences.From(restored));
            Check(1400, false);
            Check(1600, false);
            page.ToggleMediaSidebar();
            Assert.False(saved.ReaderMediaSidebarClosedWide);
            Assert.False(saved.ReaderMediaSidebar);
            Check(1600, true);
            page.ApplyMediaSidebarPlacement(MediaSidebarPlacement.Bottom, save: false);
            Check(1600, false);
        }
        finally
        {
            if (largeReader)
            {
                window.Content = null;
                page.AttachReader(root);
            }
            window.Close();
            page.EndLifetime();
        }

        void Check(int width, bool visible)
        {
            root.Width = width;
            ContextGestures.Settle(window);
            Assert.Equal(width, root.Bounds.Width);
            Assert.Equal(visible, page.IsMediaSidebarShown);
            Assert.Equal(visible, page.FindControl<ToggleButton>("ReaderMediaSidebarToggle")!.IsChecked);
        }
    });

    [Fact]
    public void DefaultToolbarStateMatchesTheDefaultScopeWithoutChangingPreferences() => OnDispatcher(() =>
    {
        ArchivePage page = Page();
        try
        {
            ToggleButton button = page.FindControl<ToggleButton>("ReaderMediaSidebarToggle")!;
            Assert.True(button.IsVisible);
            Assert.True(button.IsEnabled);
            Assert.False(button.IsChecked);
            Assert.Equal("Media", button.Content);
            Assert.Equal("panel-right", IconButtons.KeyOf(button));
            Assert.Equal("Media sidebar: Off", AutomationProperties.GetName(button));
            Assert.StartsWith("Media sidebar", Assert.IsType<string>(ToolTip.GetTip(button)));
            ToggleButton threads = page.FindControl<ToggleButton>("ArchiveThreadListToggle")!;
            Assert.Equal("Threads", threads.Content);
            Assert.Equal("panel-left", IconButtons.KeyOf(threads));
            Assert.Equal("Thread list: On", AutomationProperties.GetName(threads));
            Assert.StartsWith("Hide the thread list", Assert.IsType<string>(ToolTip.GetTip(threads)));
            var group = Assert.IsType<SidebarToggleGroup>(button.Parent);
            Assert.Same(group, threads.Parent);
            Assert.Equal(Ursa.Controls.OverflowMode.Never, Ursa.Controls.ToolBar.GetOverflowMode(group));
            Assert.Equal(ReaderMediaPreferences.From(new Config()), page.ReaderMedia);
            Assert.True(ReaderMediaSidebarRules.IsOn(page.ReaderMedia, largeReader: true));
            Assert.False(ReaderMediaSidebarRules.IsOn(page.ReaderMedia, largeReader: false));
            Assert.False(page.IsMediaSidebarShown);
            Texts.SetLanguage("pl");
            Assert.Equal("Multimedia", button.Content);
            Assert.Equal("Wątki", threads.Content);
            Assert.StartsWith("Panel boczny mediów", AutomationProperties.GetName(button));
        }
        finally { page.EndLifetime(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ToolbarShortcutAndCloseShareThePersistedPerHostToggle(bool largeReader) => OnDispatcher(() =>
    {
        ArchivePage page = Page();
        ArchivePage restored = Page();
        FieldInfo large = typeof(ArchivePage).GetField("_largeReader", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Config saved = new() { ReaderMediaSidebarSide = "Right", ReaderMediaSidebarWidth = 620 };
        int writes = 0;
        try
        {
            large.SetValue(page, largeReader);
            page.ApplyReaderMediaPreferences(ReaderMediaPreferences.From(saved));
            page.SaveReaderMediaSwitches = (update, fields) =>
            {
                Assert.Equal(new[] { SettingsFieldId.ReaderMediaSidebar, SettingsFieldId.ReaderMediaSidebarScope }, fields);
                update(saved);
                writes++;
                return Task.CompletedTask;
            };
            ToggleButton button = page.FindControl<ToggleButton>("ReaderMediaSidebarToggle")!;
            Assert.Equal("panel-right", IconButtons.KeyOf(button));
            bool initial = largeReader;
            Assert.Equal(initial, button.IsChecked);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(!initial, button.IsChecked);
            Assert.Equal("Media sidebar: " + (!initial ? "On" : "Off"), AutomationProperties.GetName(button));
            Assert.Equal(1, writes);
            Assert.Equal(page.ReaderMedia.Sidebar, saved.ReaderMediaSidebar);
            Assert.Equal(page.ReaderMedia.SidebarAlways, saved.ReaderMediaSidebarScope == Config.ReaderMediaSidebarScopeAlways);
            // Reload a serialized preference snapshot, not just the in-memory value.
            restored.ApplyReaderMediaPreferences(ReaderMediaPreferences.From(JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(saved))!));
            Assert.Equal(page.ReaderMedia, restored.ReaderMedia);
            Assert.True(page.ToggleReaderViewOption("reader.sidebar.toggle"));
            Assert.Equal(initial, button.IsChecked);
            Assert.Equal(2, writes);
            if (!initial) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            page.CloseMediaSidebar();
            Assert.False(button.IsChecked);
            Assert.False(ReaderMediaSidebarRules.IsOn(ReaderMediaPreferences.From(saved), largeReader));
            Assert.Equal("Right", saved.ReaderMediaSidebarSide);
            Assert.Equal(620, saved.ReaderMediaSidebarWidth);
            Assert.True(saved.ReaderMediaSidebar || largeReader); // Embedded Off preserves the large reader's choice.
        }
        finally { large.SetValue(page, false); page.EndLifetime(); restored.EndLifetime(); }
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void SidebarUsesItsHostHeightIndependentlyOfPosts(bool largeReader, bool right) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.SetLanguage("en");
        ArchivePage page = Page();
        FieldInfo large = typeof(ArchivePage).GetField("_largeReader", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Grid pane = page.FindControl<Grid>("ArchiveReaderPane")!;
        Control root = page;
        Window window = new() { Width = 1440, Height = 720 };
        try
        {
            page.ApplyReaderMediaPreferences(ReaderMediaPreferences.From(new Config
            {
                ReaderMediaSidebar = true,
                ReaderMediaSidebarScope = Config.ReaderMediaSidebarScopeAlways,
                ReaderMediaSidebarSide = right ? "Right" : "Left",
                ReaderMediaSidebarMinimumWidth = Config.ReaderMediaSidebarMinimumWidthMinimum
            }));
            if (largeReader)
            {
                ((Grid)pane.Parent!).Children.Remove(pane);
                large.SetValue(page, true);
                root = (Control)typeof(ArchivePage).GetMethod("WrapLargeReader", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(page, new object[] { pane })!;
            }
            Size[] geometries = { new(1440, 720), new(1440, 900), new(1920, 1080) };
            window.Content = root;
            window.Show();
            LayoutHost(geometries[0]);
            Assert.True(page.IsMediaSidebarShown);
            ReaderMediaSidebar sidebar = page.MediaSidebar!;
            WorkspaceEmptyState empty = Assert.Single(sidebar.GetVisualDescendants().OfType<WorkspaceEmptyState>());
            Assert.True(empty.IsVisible);
            Assert.NotNull(empty.Mascot);
            Assert.Equal(Texts.T("emptyState.readerSidebar.title"), empty.Title);
            Assert.Equal(Texts.T("reader.sidebar.empty"), empty.Sentence!.Text);
            Grid host = (Grid)sidebar.Parent!;
            Border content = page.FindControl<Border>("ArchiveReaderContent")!;
            WrapPanel selection = page.FindControl<WrapPanel>("ArchiveMediaStampResult")!;
            Assert.True(content.IsVisualAncestorOf(selection));
            ToggleButton toggle = page.FindControl<ToggleButton>("ReaderMediaSidebarToggle")!;
            Assert.Equal("panel-right", IconButtons.KeyOf(toggle));
            Assert.Equal(right ? 2 : 0, Grid.GetColumn(sidebar));
            GridSplitter splitter = Assert.Single(host.Children.OfType<GridSplitter>(), item => item.Name == "ReaderMediaSidebarSplitter");
            Assert.All(new Control[] { sidebar, splitter }, control =>
            {
                Assert.Equal(0, Grid.GetRow(control));
                Assert.Equal(Math.Max(1, host.RowDefinitions.Count), Grid.GetRowSpan(control));
            });
            foreach (bool withChrome in new[] { false, true })
            {
                if (withChrome)
                {
                    selection.IsVisible = true;
                    sidebar.ShowStrip(3, 0, 3, index => "file" + index, samePost: false);
                    sidebar.VideoRow.Children.Add(new TextBlock { Text = "Transport" });
                }
                double previousRatio = 0, previousFrameHeight = 0, previousHostHeight = 0;
                double? chromeHeight = null;
                foreach (Size size in geometries)
                {
                    // First measure the normal stretching neighbour, then make it short.
                    // Its content, scroll extent and header rows must not size the media.
                    page.ReaderBox.MaxHeight = double.PositiveInfinity;
                    page.ReaderBox.VerticalAlignment = VerticalAlignment.Stretch;
                    LayoutHost(size);
                    double independentFrameHeight = sidebar.Frame.Bounds.Height;
                    page.ReaderBox.MaxHeight = size.Height / 2;
                    page.ReaderBox.VerticalAlignment = VerticalAlignment.Top;
                    LayoutHost(size);
                    Assert.True(page.ReaderBox.Bounds.Height < host.Bounds.Height / 2);
                    Assert.Equal(independentFrameHeight, sidebar.Frame.Bounds.Height);
                    Assert.True(host.Bounds.Height > 0);
                    Assert.Equal(host.Bounds.Height, sidebar.Bounds.Height);
                    Assert.Equal(0, sidebar.TranslatePoint(default, host)!.Value.Y);
                    Assert.Equal(default, sidebar.Padding);
                    Assert.Equal(sidebar.HeaderRow.Bounds.Width >= 504 ? 40 : 48, sidebar.HeaderRow.Bounds.Height);
                    Assert.Equal(0, sidebar.HeaderRow.TranslatePoint(default, sidebar)!.Value.Y);
                    MediaStageBar bar = Assert.Single(sidebar.GetVisualDescendants().OfType<MediaStageBar>());
                    Assert.False(bar.IsVisible); // The shared bar appears with a selected medium.
                    Assert.Equal(sidebar.Bounds.Height, sidebar.Card.Bounds.Height, 0);
                    Assert.Equal(sidebar.Bounds.Height, sidebar.Card.TranslatePoint(default, sidebar)!.Value.Y + sidebar.Card.Bounds.Height);
                    double chrome = sidebar.Bounds.Height - sidebar.Frame.Bounds.Height;
                    chromeHeight ??= chrome;
                    Assert.Equal(chromeHeight.Value, chrome);
                    double ratio = sidebar.Frame.Bounds.Width * sidebar.Frame.Bounds.Height / (sidebar.Bounds.Width * sidebar.Bounds.Height);
                    Assert.True(ratio >= previousRatio, $"Media/pane area fell from {previousRatio} to {ratio} at {size}");
                    if (previousHostHeight > 0)
                        Assert.Equal(host.Bounds.Height - previousHostHeight, sidebar.Frame.Bounds.Height - previousFrameHeight);
                    Console.WriteLine($"HEIGHT large={largeReader} right={right} chrome={withChrome} size={size} host={host.Bounds.Height} sidebar={sidebar.Bounds.Height} frame={sidebar.Frame.Bounds.Height} ratio={ratio:F6}");
                    previousRatio = ratio;
                    previousFrameHeight = sidebar.Frame.Bounds.Height;
                    previousHostHeight = host.Bounds.Height;
                }
            }
            ReaderMediaPreferences saved = page.ReaderMedia;
            page.ApplyReaderMediaPreferences(saved with
            {
                SidebarWidth = ReaderDisplayPreferences.MediaSidebarWidthMaximum,
                SidebarMinimumReaderWidth = ReaderDisplayPreferences.MediaSidebarReaderWidthMaximum
            });
            LayoutHost(geometries[0]);
            Assert.True(page.IsMediaSidebarShown);
            Assert.True(page.IsMediaSidebarAtBottom);
            Assert.Equal(Texts.T("reader.sidebar.title"), sidebar.Title.Text);
            Assert.Equal(sidebar.HeaderRow.Bounds.Width >= 504 ? 40 : 48, sidebar.HeaderRow.Bounds.Height);
            Assert.True(sidebar.Title.IsEffectivelyVisible);
            Assert.True(sidebar.Title.Bounds.Width > 0);
            Assert.Equal(Texts.T("reader.sidebar.title"), ToolTip.GetTip(sidebar.Title));
            Assert.True(sidebar.SettingsButton.IsEffectivelyVisible);
            Assert.True(sidebar.Close.IsEffectivelyVisible);
            Assert.True(toggle.IsVisible);
            Assert.True(toggle.IsEnabled);
            var group = Assert.IsType<SidebarToggleGroup>(toggle.Parent);
            Assert.Equal(Ursa.Controls.OverflowMode.Never, Ursa.Controls.ToolBar.GetOverflowMode(group));
            Assert.True(toggle.IsChecked);
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(toggle.IsChecked);
            Assert.False(page.IsMediaSidebarShown);
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            page.ApplyReaderMediaPreferences(saved with { SidebarWidth = 620 });
            LayoutHost(geometries[0]);
            Assert.True(page.IsMediaSidebarShown);
            Assert.False(page.IsMediaSidebarAtBottom);
            Assert.True(toggle.IsEnabled);
            Assert.Same(group, toggle.Parent);
            Assert.Equal(Ursa.Controls.OverflowMode.Never, Ursa.Controls.ToolBar.GetOverflowMode(group));
            Assert.Equal(right ? 2 : 0, Grid.GetColumn(sidebar));
            Assert.Equal(ReaderMediaSidebarRules.EffectiveWidth(620, host.Bounds.Width, largeReader ? 0 : 2 * ReaderMediaSidebarRules.ArchiveViewGap), sidebar.Bounds.Width);
            Assert.Equal(host.Bounds.Height, sidebar.Bounds.Height);
        }
        finally
        {
            window.Close();
            large.SetValue(page, false);
            page.EndLifetime();
            Texts.SetLanguage(previousLanguage);
        }

        void LayoutHost(Size size)
        {
            if (window.ClientSize != size) window.PlatformImpl!.Resize(size, WindowResizeReason.User);
            ContextGestures.Settle(window);
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheReaderHostCrossesEachMediaSidebarBoundaryOnce(bool largeReader) => OnDispatcher(() =>
    {
        ArchivePage page = Page();
        FieldInfo large = typeof(ArchivePage).GetField("_largeReader", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Grid pane = page.FindControl<Grid>("ArchiveReaderPane")!;
        Control root = page.FindControl<Grid>("ArchiveRoot")!;
        Grid host = pane;
        try
        {
            page.ApplyReaderMediaPreferences(page.ReaderMedia with
            {
                Sidebar = true, SidebarAlways = true, SidebarWidth = 550, SidebarMinimumReaderWidth = 900
            });
            if (largeReader)
            {
                ((Grid)pane.Parent!).Children.Remove(pane);
                large.SetValue(page, true);
                host = (Grid)typeof(ArchivePage).GetMethod("WrapLargeReader", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(page, [pane])!;
                root = host;
            }
            host.Width = 960;
            Layout(root, new Size(1600, 820));
            Assert.True(page.IsMediaSidebarShown);
            Assert.False(page.IsMediaSidebarAtBottom);
            ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar);
            ActionToolBar toolbar = page.FindControl<ActionToolBar>("ReaderToolbar")!;
            ToggleButton toggle = page.FindControl<ToggleButton>("ReaderMediaSidebarToggle")!;
            int placementChanges = 0;
            bool lastAtBottom = page.IsMediaSidebarAtBottom;
            void TrackPlacement()
            {
                if (page.IsMediaSidebarShown && page.IsMediaSidebarAtBottom != lastAtBottom)
                {
                    lastAtBottom = page.IsMediaSidebarAtBottom;
                    placementChanges++;
                }
            }

            AtAutoWidth(900, atBottom: false, changes: 0);
            AtAutoWidth(899, atBottom: false, changes: 0);
            AtAutoWidth(901, atBottom: false, changes: 0);
            AtAutoWidth(868, atBottom: false, changes: 0);
            AtAutoWidth(867, atBottom: true, changes: 1);
            AtAutoWidth(899, atBottom: true, changes: 1);
            AtAutoWidth(901, atBottom: true, changes: 1);
            AtAutoWidth(931, atBottom: true, changes: 1);
            AtAutoWidth(932, atBottom: false, changes: 2);
            AtAutoWidth(931, atBottom: false, changes: 2);
            AtAutoWidth(899, atBottom: false, changes: 2);

            // Turning the panel off inside the band must preserve its width decision for the next explicit toggle.
            page.ToggleMediaSidebar();
            Layout(root, new Size(1600, 820));
            Assert.False(page.IsMediaSidebarShown);
            Assert.False(toggle.IsChecked);
            page.ToggleMediaSidebar();
            AtAutoWidth(899, atBottom: false, changes: 2);
            Assert.True(page.ReaderMedia.Sidebar && page.ReaderMedia.SidebarAlways);

            // With explicit Right placement, crossing the same hysteresis band hides and restores once.
            page.ApplyMediaSidebarPlacement(MediaSidebarPlacement.Right, save: false);
            host.Width = 960;
            Layout(root, new Size(1600, 820));
            int visibilityChanges = 0;
            sidebar.PropertyChanged += (_, e) => { if (e.Property == Visual.IsVisibleProperty) visibilityChanges++; };

            AtRightWidth(900, shown: true, changes: 0);
            AtRightWidth(868, shown: true, changes: 0);
            AtRightWidth(867, shown: false, changes: 1);
            AtRightWidth(931, shown: false, changes: 1);
            AtRightWidth(932, shown: true, changes: 2);
            AtRightWidth(899, shown: true, changes: 2);

            void AtAutoWidth(int width, bool atBottom, int changes)
            {
                host.Width = width;
                Layout(root, new Size(1600, 820));
                TrackPlacement();
                int step = toolbar.SpaceStep;
                Control[] overflow = toolbar.OverflowHost?.Children.ToArray() ?? [];
                Layout(root, new Size(1600, 820));
                TrackPlacement();
                Assert.Equal(width, host.Bounds.Width);
                Assert.True(page.IsMediaSidebarShown);
                Assert.True(sidebar.IsVisible);
                Assert.Equal(atBottom, page.IsMediaSidebarAtBottom);
                Assert.Equal(changes, placementChanges);
                Assert.Equal(step, toolbar.SpaceStep);
                Assert.Equal(overflow, toolbar.OverflowHost?.Children.ToArray() ?? []);
                Assert.True(toggle.IsChecked);
            }

            void AtRightWidth(int width, bool shown, int changes)
            {
                host.Width = width;
                Layout(root, new Size(1600, 820));
                int step = toolbar.SpaceStep;
                Control[] overflow = toolbar.OverflowHost?.Children.ToArray() ?? [];
                Layout(root, new Size(1600, 820));
                Assert.Equal(width, host.Bounds.Width);
                Assert.Equal(shown, page.IsMediaSidebarShown);
                Assert.Equal(shown, sidebar.IsVisible);
                Assert.Equal(changes, visibilityChanges);
                Assert.Equal(step, toolbar.SpaceStep);
                Assert.Equal(overflow, toolbar.OverflowHost?.Children.ToArray() ?? []);
                Assert.True(toggle.IsChecked);
                string collapsedHint = Texts.T("reader.sidebar.collapsed", 932);
                string tip = Assert.IsType<string>(ToolTip.GetTip(toggle));
                Assert.Equal(!shown, tip.Contains(collapsedHint, StringComparison.Ordinal));
            }
        }
        finally { large.SetValue(page, false); page.EndLifetime(); }
    });

    [Theory]
    [InlineData(280)]
    [InlineData(360)]
    [InlineData(480)]
    public void SidebarTitlePillAndCloseShareTheHeaderRow(int width) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        ReaderMediaSidebar sidebar = new()
        {
            OpenTagsAsync = (_, _) => Task.CompletedTask
        };
        sidebar.Describe("No. 123", "example.png", "100 KiB", true, new(16, 23, false));
        Window window = new() { Content = sidebar, Width = width, Height = 480 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            SidePanelDesignTests.AssertCompactHeader(sidebar);
            if (sidebar.PositionPill.IsVisible) Assert.Contains("16 / 23", sidebar.PositionPill.Label.Text);
            Assert.Equal("Medium 16 of 23", ToolTip.GetTip(sidebar.PositionPill));
            // Tom 20:05 / Fable §12: the gear also reflects whether its menu is open.
            Assert.Equal(new[] { sidebar.FavoriteButton, sidebar.InfoToggle, sidebar.SettingsButton },
                sidebar.HeaderRow.GetVisualDescendants().OfType<ToggleButton>().ToArray());
            Assert.Equal("No. 123", sidebar.Title.Text);
            Assert.Equal("No. 123", AutomationProperties.GetName(sidebar.Title));
            // 19:55: position in the filename line, without a pill or an opening action.
            Assert.Empty(sidebar.HeaderRow.GetVisualDescendants().OfType<MediaPositionPill>());
            Assert.Equal("16 / 23", SidePanelDesignTests.ById<TextBlock>(sidebar, "ReaderMediaSidebarPosition").Text);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(8, 512, 240, 720)]
    [InlineData(8, 512, 280, 720)]
    [InlineData(8, 512, 360, 720)]
    [InlineData(512, 8, 360, 720)]
    [InlineData(64, 64, 480, 900)]
    public void FileDetailsOpenWithoutChangingTheCardHeight(int pixelWidth, int pixelHeight, int width, int height) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ReaderMediaSidebar view = new();
        view.ConfigureInfo(ReaderMediaPreferences.Default with { MediaSidebarAutoHide = false });
        Window window = new() { Width = width, Height = height, Content = view };
        using WriteableBitmap picture = new(new PixelSize(pixelWidth, pixelHeight), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        void Layout()
        {
            ContextGestures.Settle(window);
            double headerHeight = SidePanelDesignTests.ExpectedCompactHeaderHeight((MediaCompactHeader)view.HeaderRow);
            Assert.Equal(headerHeight, view.HeaderRow.Bounds.Height);
            Assert.Equal(height, view.Bounds.Height);
            // Fable §2.1: 4 DIP above and below the header, plus the 8 DIP gap to the card.
            Assert.Equal(view.BorderThickness.Top + view.Padding.Top + 4, view.HeaderRow.TranslatePoint(default, view)!.Value.Y);
            Control details = view.Details;
            double detailsHeight = details.IsVisible ? details.Bounds.Height + details.Margin.Top : 0;
            Assert.Equal(height - view.BorderThickness.Top - view.BorderThickness.Bottom - view.Padding.Top - view.Padding.Bottom - headerHeight - 16 - detailsHeight, view.Card.Bounds.Height, 1);
        }
        try
        {
            window.Show();
            Layout();
            Rect emptyHeader = view.HeaderRow.Bounds;
            Rect emptyCard = view.Card.Bounds;
            // Tom 19:55: “Der Kopf ist einzeilig, solange es passt.”
            Assert.Equal(32, emptyHeader.Height);
            GalleryTagPanelPosition mediaPosition = new(1234567890, 1234567891, false);
            string positionText = MediaPositionText.Long(mediaPosition)!;
            view.Describe("No. 123", new string('x', 500) + ".png", "50000×100", true,
                mediaPosition, 100L * 1024 * 1024);
            view.ConfigureFavorite(() => true, () => true, () => Task.CompletedTask);
            view.ShowPicture(picture, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity);
            Layout();
            SidePanelDesignTests.AssertCompactHeader(view);
            TextBlock metadata = ((MediaCompactHeader)view.HeaderRow).Meta;
            Assert.False(metadata.IsEffectivelyVisible);
            Assert.Equal(view.PositionPill.Bare, SidePanelDesignTests.ById<TextBlock>(view, "ReaderMediaSidebarPosition").Text);
            Assert.Equal(positionText, ToolTip.GetTip(view.PositionPill));
            Assert.True(view.Open.IsEffectivelyVisible);
            Assert.False(view.DecisionRow.IsEffectivelyVisible);
            Rect beforeFacts = view.Card.Bounds;
            ContextGestures.Click(view.InfoToggle);
            Assert.True(view.FactsFlyout.IsOpen);
            var facts = view.FactsFlyout.Body.GetVisualDescendants().OfType<SelectableTextBlock>().ToArray();
            Assert.Contains(facts, fact => fact.Text == "50000×100" && fact.IsEffectivelyVisible);
            Assert.Contains(facts, fact => fact.Text == "100 MiB");
            Assert.Contains(facts, fact => AutomationProperties.GetName(fact)?.Contains(new string('x', 500) + ".png", StringComparison.Ordinal) == true);
            Assert.Equal(beforeFacts, view.Card.Bounds);
            ContextGestures.Click(view.InfoToggle);
            Rect header = view.HeaderRow.Bounds;
            Rect card = view.Card.Bounds;
            Assert.Equal(view.Card.Bounds.Height - 2, view.Frame.Bounds.Height);
            view.ShowStrip(3, 0, 3, index => "file" + index, samePost: false);
            Layout();
            Assert.Equal(header, view.HeaderRow.Bounds);
            Assert.Equal(card, view.Card.Bounds);
            Assert.True(view.Frame.Bounds.Height > 0);
            Assert.True(view.Frame.Bounds.Height < view.Card.Bounds.Height);
            view.ShowEmpty();
            Layout();
            Assert.Equal(emptyHeader, view.HeaderRow.Bounds);
            Assert.Equal(emptyCard, view.Card.Bounds);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void LargeReaderSplitterUsesSingleHandleDockGapAndPostScrollGutter() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ArchivePage page = Page();
        page.IsReadable = true;
        page.ApplyReaderMediaPreferences(ReaderMediaPreferences.From(new Config
        {
            ReaderMediaSidebar = true,
            ReaderMediaSidebarScope = Config.ReaderMediaSidebarScopeAlways,
            ReaderMediaSidebarSide = Config.ReaderMediaSidebarSideRight,
            ReaderMediaSidebarWidth = 480
        }));

        ResourceId threadId = new("4chan", "an", "5179475");
        ArchivedThreadView view = new(
            new ArchiveThreadSummary(threadId, "https://boards.4chan.org/an/thread/5179475", "Splitter gutter test", "",
                ThreadSourceState.Archived, true, DateTimeOffset.UnixEpoch, null, 2, 1),
            [
                new CapturedPost("5179475", 0, PostFieldPresence.All, Html: "OP body", Author: "anon",
                    Attachments: [new CapturedAttachment(0, "m0", OriginalFileName: "cat.jpg")]),
                new CapturedPost("5179476", 1, PostFieldPresence.All, Html: "Reply body", Author: "anon")
            ],
            decimalPostOrder: true);

        ContentControl host = new();
        Window window = new() { Content = new Grid { Children = { page, host } }, Width = 1920, Height = 1080 };
        try
        {
            window.Show();
            await page.LoadThreadAsync(view.Summary.Id, true, view);
            await page.MediaLoadTask;
            page.HostLargeReader(host, () => page.IsVisible = false, () => page.SetReaderScope([threadId]));
            ContextGestures.Settle(window);

            ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar);
            PanelResizeGrip splitter = Assert.IsType<PanelResizeGrip>(page.MediaSidebarResizeGrip);
            ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;
            ReaderPostScrollContentPresenter presenter = Assert.Single(posts.GetVisualDescendants().OfType<ReaderPostScrollContentPresenter>());

            Assert.Equal(PanelResizeGrip.DockGap, ReaderMediaSidebarRules.SplitterWidth);
            Assert.Equal(0, ReaderMediaSidebarRules.Gaps(largeReader: true));
            Assert.Equal(0, ReaderMediaSidebarRules.Gaps(largeReader: false));
            Assert.True(splitter.DrawHandleOnly);
            Assert.Equal(PanelResizeGrip.DockGap, splitter.Bounds.Width, precision: 1);
            Assert.Equal(default, sidebar.BorderThickness);
            Assert.Equal(new Thickness(0, 0, 10, 0), presenter.Margin);

            // Handle sits centered inside DockGap with >= 8 DIP clear space on both sides (posts scrollbar <-> handle <-> sidebar).
            Rect handle = PanelResizeGrip.HandleBounds(splitter.Bounds.Size, splitter.Orientation);
            double postsRight = posts.TranslatePoint(new Point(posts.Bounds.Width, 0), window)!.Value.X;
            double splitterLeft = splitter.TranslatePoint(default, window)!.Value.X;
            double sidebarLeft = sidebar.TranslatePoint(default, window)!.Value.X;
            Assert.True(splitterLeft + handle.Left - postsRight >= PanelResizeGrip.Gutter - 0.5);
            Assert.True(sidebarLeft - (splitterLeft + handle.Right) >= PanelResizeGrip.Gutter - 0.5);
        }
        finally
        {
            if (host.Content is Control hosted)
            {
                host.Content = null;
                page.AttachReader(hosted);
            }
            window.Content = null;
            window.Close();
            page.EndLifetime();
        }
    });
}

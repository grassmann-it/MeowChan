using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class GalleryPanelPresentationTests
{
    private static readonly string[] BuiltInLanguages = ["en", "de"];
    private static readonly int[] PanelWidths = [280, 320, 480];
    private static readonly bool[] Modes = [false, true];

    public static IEnumerable<object[]> ActionCases() =>
        from language in BuiltInLanguages.Concat(Texts.BundledPackCodes())
        from width in PanelWidths
        from queue in Modes
        select new object[] { language, width, queue };

    [Theory, MemberData(nameof(ActionCases))]
    public void SavedPostActionsFitAndOpenTheDisplayedThread(string language, int width, bool queue) =>
        WithViewer(language, 1200, width, (window, viewer, owner) =>
        {
            using TaggingWalk walk = new(owner.Entries.Select(e => new TaggingWalkItem(e.EntryKey,
                TagQueueKey.From(e.Key.Thread, e.Key.Directory, e.Key.AssetId, e.Post?.PostId, null, null, null),
                e.Asset.OriginalFileName!)).ToArray(),
                0, TagQueueSnapshot.Empty, new TaggingDecisionLogTests.FakeWriter());
            if (queue)
            {
                viewer.StartTaggingMode(walk, owner);
                viewer.SidePanel.PostButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            viewer.TagsRequested += _ => viewer.ShowTagPanel(owner);
            List<GalleryEntry> opened = [];
            viewer.ReadPostRequested += opened.Add;
            foreach (bool returningFromTags in Modes)
            {
                Settle(window);
                if (returningFromTags)
                {
                    Assert.True(viewer.IsTagPanelOpen);
                    AssertDockedFrame(viewer, width);
                    QuickTagSurface editor = Assert.IsType<QuickTagSurface>(viewer.SidePanel.TagContent);
                    Assert.True(editor.Input.IsEffectivelyVisible && editor.Input.IsKeyboardFocusWithin);
                    Assert.False(viewer.SidePanel.PostSlot.IsEffectivelyVisible);
                    ContextGestures.Click(viewer.SidePanel.PostButton);
                    Settle(window);
                }
                Assert.False(viewer.IsTagPanelOpen);
                AssertDockedFrame(viewer, width);
                var actions = Assert.Single(viewer.SidePanel.GetVisualDescendants().OfType<PanelActionStack>(),
                    p => p.IsEffectivelyVisible && p.Name == "GalleryPostActions");
                Button[] pair = actions.Children.OfType<Button>().ToArray();
                Assert.Equal(new[] { "GalleryReadPost", "GalleryPostTagsEdit" }, pair.Select(button => button.Name));
                Control[] content = viewer.SidePanel.GetVisualDescendants().OfType<Control>()
                    .Where(control => control.IsEffectivelyVisible && control.Name is
                        ("GalleryPostDecisionSection" or "GalleryPostFileFacts" or "MediaSectionPost" or "GalleryPostTags")).ToArray();
                Assert.Equal(new[] { "GalleryPostDecisionSection", "MediaSectionPost", "GalleryPostFileFacts", "GalleryPostTags" },
                    content.Select(control => control.Name));
                Assert.DoesNotContain(viewer.SidePanel.GetVisualDescendants().OfType<QuickTagSurface>(), editor => editor.IsEffectivelyVisible);
                Assert.Equal(Texts.T("gallery.post.tags.tagMedia"), pair[1].Content);
                double rowWidth = actions.Bounds.Width;
                bool sideBySide = Math.Abs(pair[0].Bounds.Y - pair[1].Bounds.Y) < 0.5;
                if (rowWidth < WorkspaceMetrics.MediaFactStackWidth) Assert.False(sideBySide);
                if (width >= 480 || width >= 320 && language == "en") Assert.True(sideBySide);
                AssertActionWidths(pair, rowWidth, sideBySide);
                foreach (Button button in pair)
                {
                    var label = Assert.Single(button.GetVisualDescendants().OfType<TextBlock>(), t => t.Classes.Contains("panel-action-label"));
                    Assert.True(label.IsEffectivelyVisible);
                    Assert.Equal(Assert.IsType<string>(button.Content), label.Text);
                    Assert.DoesNotContain(label.TextLayout.TextLines, line => line.HasCollapsed);
                    Assert.InRange(label.TextLayout.Width, 1, label.Bounds.Width + 0.5);
                    Assert.InRange(label.TextLayout.Height, 1, label.Bounds.Height + 0.5);
                    button.BringIntoView();
                    Assert.True(button.IsEffectivelyEnabled && button.IsTabStop && button.Focus(NavigationMethod.Tab), button.Name);
                    Settle(window);
                    Assert.True(button.IsFocused);
                    Point labelOrigin = Assert.IsType<Point>(label.TranslatePoint(default, window));
                    Rect labelBounds = new(labelOrigin, label.Bounds.Size);
                    foreach (Visual clip in label.GetVisualAncestors().Where(v => v.ClipToBounds || v is ScrollContentPresenter).Prepend(button))
                    {
                        Point clipOrigin = Assert.IsType<Point>(clip.TranslatePoint(default, window));
                        Assert.True(new Rect(clipOrigin, clip.Bounds.Size).Inflate(0.5).Contains(labelBounds),
                            $"{button.Name}: label {labelBounds} exceeds {clip.GetType().Name} at {clipOrigin}.");
                    }
                    var ring = Assert.Single(window.GetVisualDescendants().OfType<WorkspaceFocusRing>(),
                        candidate => candidate.IsEffectivelyVisible
                            && AdornerLayer.GetAdornedElement(candidate) is Visual target
                            && target.GetSelfAndVisualAncestors().Contains(button));
                    Assert.True(ring.Opacity > 0 && ring.Bounds.Width >= button.Bounds.Width - 1
                        && ring.Bounds.Height >= button.Bounds.Height - 1, button.Name);
                    Assert.True(Assert.IsAssignableFrom<ISolidColorBrush>(ring.BorderBrush).Color.A > 0);
                    Point center = Assert.IsType<Point>(button.TranslatePoint(new Rect(button.Bounds.Size).Center, window));
                    var hit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(center));
                    Assert.Contains(button, hit.GetSelfAndVisualAncestors());
                }
                string name = CommandCatalog.Label("gallery.show-in-thread");
                Assert.Equal(name, AutomationProperties.GetName(pair[0]));
                Assert.Contains(name, ToolTip.GetTip(pair[0])?.ToString());
                ContextGestures.Click(pair[0]);
                Assert.Same(owner.Entries[0], Assert.Single(opened));
                opened.Clear();
                if (!returningFromTags) ContextGestures.Click(pair[1]);
            }
        });

    [Theory]
    [InlineData("en", 280, false)]
    [InlineData("en", 320, true)]
    [InlineData("en", 360, true)]
    [InlineData("en", 480, true)]
    [InlineData("de", 280, false)]
    [InlineData("de", 360, true)]
    [InlineData("de", 480, true)]
    public void PostActionsSwitchBetweenEqualColumnsAndFullWidthRows(string language, int width, bool expectedSideBySide) =>
        WithViewer(language, 1200, width, (window, viewer, _) =>
        {
            var frame = AssertDockedFrame(viewer, width);
            var actions = Assert.Single(viewer.SidePanel.GetVisualDescendants().OfType<PanelActionStack>(),
                p => p.IsEffectivelyVisible && p.Name == "GalleryPostActions");
            Button[] pair = actions.Children.OfType<Button>().ToArray();
            Assert.Equal(2, pair.Length);
            double rowWidth = actions.Bounds.Width;
            var scroll = Assert.IsType<ScrollViewer>(viewer.SidePanel.PostContent);
            var sections = Assert.IsType<MediaPanelSections>(scroll.Content);
            Assert.Equal(sections.Bounds.Width, rowWidth, 0.5);
            Assert.InRange(scroll.Viewport.Width - rowWidth, 0, WorkspaceMetrics.PanelScrollGutter + 0.5);
            Assert.Equal(frame.BorderThickness.Left + frame.Padding.Left, actions.TranslatePoint(default, frame)!.Value.X, 0.5);
            AssertActionWidths(pair, rowWidth, expectedSideBySide);
        });

    private static Border AssertDockedFrame(GalleryViewer viewer, double width)
    {
        Assert.False(viewer.IsContextOverPicture);
        var frame = Assert.IsType<Border>(viewer.SidePanel.Parent);
        var body = Assert.IsType<Grid>(frame.GetVisualParent());
        int column = Grid.GetColumn(frame);
        Assert.Equal(2, column);
        Assert.Equal(width, body.ColumnDefinitions[column].ActualWidth, 0.5);
        double gap = WorkspaceMetrics.GalleryChromeGap;
        Assert.True(viewer.PanelSplitter.IsEffectivelyVisible);
        Assert.Equal(GalleryViewer.PanelSplitterWidth, viewer.PanelSplitter.Bounds.Width, 0.5);
        Assert.Equal(viewer.PanelSplitter.Bounds.Right, frame.Bounds.Left, 0.5);
        Assert.Equal(gap, body.Bounds.Width - frame.Bounds.Right, 0.5);
        Assert.Equal(width - gap, frame.Bounds.Width, 0.5);
        return frame;
    }

    private static void AssertActionWidths(Button[] pair, double rowWidth, bool sideBySide)
    {
        const double gap = WorkspaceMetrics.Space8;
        Assert.Equal(0, pair[0].Bounds.Left, 0.5);
        if (sideBySide)
        {
            double columnWidth = (rowWidth - gap) / 2;
            Assert.Equal(pair[0].Bounds.Y, pair[1].Bounds.Y, 0.5);
            Assert.Equal(pair[0].Bounds.Right + gap, pair[1].Bounds.Left, 0.5);
            Assert.Equal(rowWidth, pair[1].Bounds.Right, 0.5);
            Assert.All(pair, button => Assert.Equal(columnWidth, button.Bounds.Width, 0.5));
        }
        else
        {
            Assert.Equal(0, pair[1].Bounds.Left, 0.5);
            Assert.All(pair, button => Assert.Equal(rowWidth, button.Bounds.Width, 0.5));
            Assert.Equal(pair[0].Bounds.Bottom + gap, pair[1].Bounds.Top, 0.5);
        }
    }

    [Fact]
    public void CardKeysStayWithTheFocusedTagField() =>
        WithViewer("en", 1200, 320, (window, viewer, owner) =>
        {
            using TaggingWalk walk = new(owner.Entries.Select(entry => new TaggingWalkItem(entry.EntryKey,
                TagQueueKey.From(entry.Key.Thread, entry.Key.Directory, entry.Key.AssetId, entry.Post?.PostId, null, null, null),
                entry.Asset.OriginalFileName!)).ToArray(), 0, TagQueueSnapshot.Empty, new TaggingDecisionLogTests.FakeWriter());
            viewer.StartTaggingMode(walk, owner);
            viewer.ShowTagPanel(owner);
            Settle(window);
            QuickTagSurface editor = Assert.IsType<QuickTagSurface>(viewer.SidePanel.TagContent);

            var toggle = new KeyEventArgs { Key = Key.K, KeyModifiers = KeyModifiers.Shift, Source = viewer };
            Assert.True(viewer.Focus());
            viewer.RouteKeyForTests(toggle);
            Assert.True(toggle.Handled);
            Assert.True(viewer.TaggingCardsRow.IsVisible);

            editor.FocusField();
            Assert.True(editor.Input.IsKeyboardFocusWithin);
            var digit = new KeyEventArgs { Key = Key.D2, Source = editor.Input };
            var letter = new KeyEventArgs { Key = Key.K, KeyModifiers = KeyModifiers.Shift, Source = editor.Input };
            viewer.RouteKeyForTests(digit);
            viewer.RouteKeyForTests(letter);
            Assert.False(digit.Handled);
            Assert.False(letter.Handled);
            window.KeyTextInput("2K");
            Assert.Equal("2K", editor.Input.Text);
            Assert.True(viewer.TaggingCardsRow.IsVisible);
        });

    [Fact]
    public void SinglePostActionFillsTheFullRowWidth() =>
        WithViewer("en", 1200, 320, (window, viewer, _) =>
        {
            viewer.SetMediaTags(null, "Not taggable");
            Settle(window);
            var actions = Assert.Single(viewer.SidePanel.GetVisualDescendants().OfType<PanelActionStack>(),
                p => p.IsEffectivelyVisible && p.Name == "GalleryPostActions");
            Button only = Assert.Single(actions.Children.OfType<Button>());
            Assert.Equal(0, only.Bounds.Left, 0.5);
            Assert.Equal(actions.Bounds.Width, only.Bounds.Width, 0.5);
        });

    [Theory]
    [InlineData(1200, false, false)]
    [InlineData(800, true, false)]
    [InlineData(1200, false, true)]
    [InlineData(800, true, true)]
    public void MountedPostPanelAndFooterFollowTheWindowTheme(int viewerWidth, bool overlay, bool highContrast) =>
        WithViewer("de", viewerWidth, 320, (window, viewer, _) =>
        {
            window.Classes.Set("high-contrast", highContrast);
            viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: true, AutoHideControls: true));
            Settle(window);
            var frame = Assert.IsType<Border>(viewer.SidePanel.Parent);
            Assert.True(viewer.IsVisualAncestorOf(frame));
            Assert.Equal(overlay, viewer.IsContextOverPicture);
            var chrome = Assert.Single(viewer.GetVisualDescendants().OfType<Border>(), b => b.Name == "GalleryOverlayControls");
            var info = Assert.Single(viewer.GetVisualDescendants().OfType<Border>(), b => b.Name == "GalleryOverlayInfo");
            Color dark = AssertTheme(ThemeVariant.Dark, overlay && !highContrast ? (byte)232 : (byte)255);
            window.RequestedThemeVariant = ThemeVariant.Light;
            Settle(window);
            Assert.NotEqual(dark, AssertTheme(ThemeVariant.Light, overlay && !highContrast ? (byte)238 : (byte)255));
            viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: false, AutoHideControls: false));
            Settle(window);
            Assert.DoesNotContain(chrome.GetVisualAncestors().OfType<Control>(), control => control.Name == "GalleryOverlayFooter");
            Assert.Equal(Colors.Transparent, ColorOf(info.Background));

            Color AssertTheme(ThemeVariant theme, byte footerAlpha)
            {
                Assert.Equal(theme, viewer.ActualThemeVariant);
                Assert.Equal(theme, frame.ActualThemeVariant);
                Color Token(string key) => ColorOf(frame.FindResource(theme, key));
                Color panel = Token(overlay ? "Workspace.Overlay" : "Workspace.Panel");
                Color tone = Token("Workspace.Overlay");
                Color footer = Color.FromArgb(footerAlpha, tone.R, tone.G, tone.B);
                Assert.True(frame.IsEffectivelyVisible);
                Assert.Equal(1, frame.Opacity);
                Assert.Equal(255, ColorOf(frame.Background).A);
                Assert.Equal(panel, ColorOf(frame.Background));
                Assert.Contains(chrome.GetVisualAncestors().OfType<Control>(), control => control.Name == "GalleryOverlayFooter");
                Assert.Equal(footer, ColorOf(chrome.Background));
                Assert.Equal(footer, ColorOf(info.Background));
                MediaFactGrid[] facts = frame.GetVisualDescendants().OfType<MediaFactGrid>()
                    .Where(grid => grid.IsEffectivelyVisible).ToArray();
                Assert.Equal(new[] { "GalleryPostOriginFacts", "GalleryPostFacts" }, facts.Select(grid => grid.Name));
                foreach (MediaFactGrid grid in facts)
                {
                    var caption = Assert.IsType<TextBlock>(grid.Children[0]);
                    var value = Assert.IsAssignableFrom<TextBlock>(grid.Children[1]);
                    Assert.Equal(1, caption.Opacity);
                    Assert.Equal(1, value.Opacity);
                    Assert.Equal(Token("Workspace.Muted"), ColorOf(caption.Foreground));
                    Assert.Equal(Token("Workspace.Text"), ColorOf(value.Foreground));
                }
                return ColorOf(frame.Background);
            }
        });

    private static Color ColorOf(object? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

    [Theory]
    [InlineData(520, false)]
    [InlineData(760, true)]
    public void NativeTransparencyFallbackKeepsThePostBesideThePictureInANarrowGallery(int width, bool overlayPost) =>
        WithViewer("de", width, 320, (window, viewer, _) =>
        {
            viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayPostContext: overlayPost));
            Settle(window);
            Assert.True(viewer.IsContextOverPicture);
            Border frame = Assert.IsType<Border>(viewer.SidePanel.Parent);
            Control picture = Assert.Single(viewer.GetVisualDescendants().OfType<Control>(), control => control.Name == "GalleryViewport");
            SetNativeTransparencyFallback(viewer, true);
            Settle(window);
            Assert.False(viewer.IsContextOverPicture);
            Assert.True(frame.IsEffectivelyVisible && viewer.PanelSplitter.IsEffectivelyVisible);
            Assert.Same(picture.GetVisualParent(), frame.GetVisualParent());
            Assert.Equal(2, Grid.GetColumn(frame));
            Assert.True(picture.Bounds.Width > 0);
            Assert.True(picture.Bounds.Right <= frame.Bounds.Left);
            Assert.True(frame.Bounds.Right <= viewer.Bounds.Width + 0.5);

            SetNativeTransparencyFallback(viewer, false);
            Settle(window);
            Assert.True(viewer.IsContextOverPicture);
            Assert.Same(frame, viewer.SidePanel.Parent);
        });

    [Fact]
    public void NativeTransparencyFallbackPlacesBackAndFavoriteConfirmationAboveThePicture() =>
        WithViewer("de", 760, 320, (window, viewer, _) =>
        {
            SetNativeTransparencyFallback(viewer, true);
            Settle(window);
            Control picture = Assert.Single(viewer.GetVisualDescendants().OfType<Control>(), control => control.Name == "GalleryViewport");
            Button back = Assert.Single(viewer.GetVisualDescendants().OfType<Button>(), button => button.Name == "GalleryClose");
            Assert.True(back.IsEffectivelyVisible && BoundsIn(back).Bottom <= BoundsIn(picture).Top + 0.5);
            int closes = 0;
            viewer.CloseRequested += () => closes++;
            ContextGestures.Click(back);
            Assert.Equal(1, closes);

            viewer.SetFavorite(true);
            viewer.FocusGallerySurface();
            ShortcutBindingsSection previous = ShortcutService.CurrentSection;
            try
            {
                ShortcutService.Publish(previous.Set("favorites.toggle", [ShortcutGesture.Parse("G")]));
                ContextGestures.KeyStroke(viewer, Key.G, PhysicalKey.G);
                Settle(window);
                Assert.True(viewer.IsFavoriteConfirmOpen);
                Button keep = Assert.Single(viewer.GetVisualDescendants().OfType<Button>(), button => button.Name == "GalleryFavoriteConfirmKeep");
                Assert.True(keep.IsEffectivelyVisible && BoundsIn(keep).Bottom <= BoundsIn(picture).Top + 0.5);
                ContextGestures.Click(keep);
                Assert.False(viewer.IsFavoriteConfirmOpen);
            }
            finally { ShortcutService.Publish(previous); }

            Rect BoundsIn(Control control) => new(Assert.IsType<Point>(control.TranslatePoint(default, window)), control.Bounds.Size);
        });

    private static void SetNativeTransparencyFallback(GalleryViewer viewer, bool active)
    {
        // Exercise the real layout transition without opening a native VideoView in the headless test.
        var fallback = typeof(GalleryViewer).GetMethod("SetVideoFallbackLayout", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(fallback);
        fallback.Invoke(viewer, [active]);
    }

    [Fact]
    public void ResizingTheTagPanelKeepsTheFieldFocusedAndEscapeReturnsToThePicture() =>
        WithViewer("de", 1200, 320, (window, viewer, owner) =>
        {
            viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: true, OverlayPostContext: true));
            viewer.ShowTagPanel(owner);
            Settle(window);
            QuickTagSurface editor = Assert.IsType<QuickTagSurface>(viewer.TagSurface);
            Assert.True(viewer.IsContextOverPicture);
            Assert.True(editor.Input.IsKeyboardFocusWithin);

            foreach ((Size size, bool overlay) in new[]
            {
                (new Size(1200, 500), false), (new Size(1200, 600), true), (new Size(760, 600), false)
            })
            {
                window.PlatformImpl!.Resize(size, WindowResizeReason.User);
                Settle(window);
                Assert.Equal(overlay, viewer.IsContextOverPicture);
                Assert.Same(editor, viewer.TagSurface);
                Assert.True(editor.Input.IsKeyboardFocusWithin);
                Assert.True(viewer.IsMeasureValid && viewer.IsArrangeValid);
            }

            viewer.FocusGallerySurface();
            window.PlatformImpl!.Resize(new Size(1200, 600), WindowResizeReason.User);
            Settle(window);
            Assert.True(viewer.IsContextOverPicture && viewer.IsFocused);

            window.PlatformImpl!.Resize(new Size(760, 500), WindowResizeReason.User);
            Settle(window);
            Assert.False(viewer.IsContextOverPicture);
            Assert.True(viewer.IsFocused);
            editor.FocusField();
            editor.Input.Dismiss();
            var input = Assert.IsType<TextBox>(window.FocusManager?.GetFocusedElement());
            ContextGestures.KeyStroke(input, Key.Escape, PhysicalKey.Escape);
            Assert.True(viewer.IsFocused && viewer.IsTagPanelOpen);
            ContextGestures.KeyStroke(viewer, Key.Escape, PhysicalKey.Escape);
            Assert.True(viewer.IsFocused);
            Assert.False(viewer.IsTagPanelOpen);
        }, viewerHeight: 600);

    [Theory]
    [InlineData("en", 280, false)]
    [InlineData("de", 320, true)]
    [InlineData("de", 480, false)]
    public void CompactTaggingKeepsTheEditorAndActionsWithinTheirOwnColumns(string language, int panelWidth, bool overlayControls) =>
        WithViewer(language, 760, panelWidth, (window, viewer, owner) =>
        {
            viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: overlayControls, OverlayPostContext: true));
            Assert.True(viewer.IsContextOverPicture);
            TagQueueItem[] queued = owner.Entries.Select(entry =>
                Assert.IsType<TagQueueItem>(TagQueueItem.From(entry, DateTimeOffset.UnixEpoch))).ToArray();
            TagQueueSnapshot snapshot = new(1, 0, [], queued, TagQueueLoadState.Ready);
            using TaggingWalk walk = new(owner.Entries.Select((entry, index) => new TaggingWalkItem(entry.EntryKey,
                queued[index].Key, entry.Asset.OriginalFileName!)).ToArray(),
                0, snapshot, new TaggingDecisionLogTests.FakeWriter());
            viewer.StartTaggingMode(walk, owner, focusTagField: false);

            foreach (bool cards in Modes)
            {
                viewer.SetCardMode(cards, persist: false);
                Settle(window);
                Border frame = Assert.IsType<Border>(viewer.SidePanel.Parent);
                Assert.False(viewer.IsContextOverPicture);
                Assert.True(viewer.PanelSplitter.IsEffectivelyVisible);
                Assert.True(BoundsIn(viewer.TaggingStrip).Right <= BoundsIn(frame).Left + 0.5);

                QuickTagSurface editor = Assert.IsType<QuickTagSurface>(viewer.TagSurface);
                var scroll = Assert.Single(editor.GetVisualDescendants().OfType<ScrollViewer>(), v => v.Name == "GalleryTagPanelScroll");
                GalleryDecisionRow decisions = Assert.IsType<GalleryDecisionRow>(viewer.DecisionRow);
                foreach (Control target in decisions.StarButtons.Cast<Control>().Append(decisions.FavoriteButton).Append(editor.Input))
                {
                    Rect bounds = BoundsIn(target);
                    Assert.True(bounds.Height >= 32 && BoundsIn(scroll).Inflate(0.5).Contains(bounds), target.Name);
                    AssertHit(target);
                }

                if (cards)
                {
                    Assert.Equal(5, viewer.TaggingCardButtons.Count);
                    foreach (Button card in viewer.TaggingCardButtons)
                    {
                        Assert.True(BoundsIn(viewer.TaggingStrip).Inflate(0.5).Contains(BoundsIn(card)),
                            $"{card.Name} {BoundsIn(card)} outside {BoundsIn(viewer.TaggingStrip)}");
                        if (card.IsEffectivelyEnabled) AssertHit(card);
                    }
                }
                else
                {
                    Rect done = BoundsIn(viewer.TaggingDoneButton);
                    Assert.Equal(done.Top, BoundsIn(viewer.TaggingBackButton).Top, 0.5);
                    Assert.Equal(done.Top, BoundsIn(viewer.TaggingSkipButton).Top, 0.5);
                    Assert.True(BoundsIn(viewer.TaggingProgressText).Top >= done.Bottom - 0.5);
                    Assert.True(viewer.TaggingDoneButton.IsEffectivelyEnabled);
                    AssertHit(viewer.TaggingDoneButton);
                }
            }

            Rect BoundsIn(Control control) => new(Assert.IsType<Point>(control.TranslatePoint(default, window)), control.Bounds.Size);

            void AssertHit(Control control)
            {
                ContextGestures.CommitRender(window);
                var hit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(BoundsIn(control).Center));
                Assert.True(hit.GetSelfAndVisualAncestors().Contains(control),
                    $"{control.Name} at {BoundsIn(control)} hit {hit.GetType().Name} {hit.Name}.");
            }
        }, viewerHeight: 500);

    [Fact]
    public void SelectingAndCopyingTheGalleryFileNameIncludesItsHiddenMiddle() =>
        WithViewer("en", 800, 280, (window, viewer, owner) =>
        {
            const string name = "gallery-file-name-with-a-long-middle-that-does-not-fit-in-the-panel.png";
            GalleryEntry entry = owner.Entries[0];
            BooruComponentDispatcher.Wait(viewer.ShowAsync(entry with { Asset = entry.Asset with { OriginalFileName = name } },
                CancellationToken.None));
            Settle(window);
            var value = SidePanelDesignTests.ById<SelectableTextBlock>(viewer, "GalleryPostFile");
            MediaFactGridTests.AssertFullSelectionAndCopy(window, value, name);
        });

    private static void WithViewer(string language, int viewerWidth, int panelWidth, Action<Window, GalleryViewer, IGalleryTagPanelOwner> inspect,
        int viewerHeight = 900) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.Initialize();
            string previous = Texts.Language;
            using TempDirectory temp = new();
            using ProfileLease lease = ProfileLease.Acquire(temp.Path);
            var owner = GalleryRatingKeyTests.LayoutOwner(new PrivateTagStore(temp.Path, lease));
            GalleryViewer viewer = new() { PanelWidth = panelWidth, DecodeImageAsync = (_, _, _) =>
                Task.FromResult<(Bitmap, GalleryImageInfo)>((new RenderTargetBitmap(new PixelSize(64, 64)), new(64, 64, "PNG", false))) };
            Window window = new() { Width = viewerWidth, Height = viewerHeight, Content = viewer,
                RequestedThemeVariant = ThemeVariant.Dark, Classes = { "motion-off" } };
            try
            {
                Texts.SetLanguage(language);
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                window.UpdateLayout();
                viewer.SetInteractionAvailable(true);
                BooruComponentDispatcher.Wait(viewer.ShowAsync(owner.Entries[0], CancellationToken.None));
                viewer.SetMediaTags([]);
                viewer.SetFavorite(false);
                viewer.SetRating(3, null);
                viewer.Configure(true, false, false, true, 0);
                Settle(window);
                inspect(window, viewer, owner);
            }
            finally
            {
                BooruComponentDispatcher.Wait(viewer.StopAsync());
                window.Close();
                Texts.SetLanguage(previous);
            }
        });

    private static void Settle(Window window)
    {
        ContextGestures.Settle(window);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }
}

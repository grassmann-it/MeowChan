using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Updates;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BooruPreviewPrivacyTests
{
    [Fact]
    public void PreviewPrivacyLeavesTheHardFilterUnchanged()
    {
        BooruContentSettings rules = new(BooruPostClaimRating.Sensitive, string.Empty, []);
        BooruContentProfileSnapshot snapshot = new(BooruContentProfileState.Ready, rules, new(3, rules));
        BooruWorkspaceContent first = new(snapshot);
        BooruWorkspaceContent second = new(snapshot);
        BooruPostClaim explicitPost = new("danbooru", "42", BooruPostClaimPresence.Rating,
            Rating: BooruPostClaimRating.Explicit, RawRating: "e");

        Assert.Equal(BooruPreviewTreatment.Show, first.PreviewTreatmentForAllowed(sensitive: true));
        Assert.False(first.Allows(explicitPost));
        first.SetPreviewPrivacy(true);
        Assert.Equal(BooruPreviewTreatment.Blur, first.PreviewTreatmentForAllowed(sensitive: false));
        Assert.False(first.Allows(explicitPost));
        Assert.False(second.PreviewPrivacyEnabled);
        Assert.Same(snapshot, first.Snapshot);

        rules = rules with { SensitivePreviewTreatment = BooruPreviewTreatment.Hide };
        first.Publish(new(BooruContentProfileState.Ready, rules, new(4, rules)));
        Assert.Equal(BooruPreviewTreatment.Hide, first.PreviewTreatmentForAllowed(sensitive: true));
        Assert.Equal(BooruPreviewTreatment.Blur, first.PreviewTreatmentForAllowed(sensitive: false));
        first.SetPreviewPrivacy(false);
        Assert.Equal(BooruPreviewTreatment.Hide, first.PreviewTreatmentForAllowed(sensitive: true));
        Assert.Equal(BooruPreviewTreatment.Show, first.PreviewTreatmentForAllowed(sensitive: false));
    }

    [Fact]
    public async Task ProfileRestoresBothPreferencesAndAppliesPrivacyAtSessionCreation()
    {
        Config legacy = JsonSerializer.Deserialize("""{"SchemaVersion":1}""", ConfigJsonContext.Default.Config)!;
        Assert.False(legacy.BooruPreviewPrivacy);
        Assert.True(legacy.BooruSourceTagsExpanded);

        using TempDirectory profile = new();
        ShortcutBindingsSection previous = ShortcutService.CurrentSection;
        Config original = new() { DownloadPath = Path.Combine(profile.Path, "media"), FirstRunSetupVersion = 1 };
        original.SaveConfig(profile.Path);
        try
        {
            await using (DesktopSessionHost host = Open())
            {
                Assert.False(host.LocalMediaContent.PreviewPrivacyEnabled);
                await host.StartAsync();
                await host.SaveViewPreferencesAsync(config =>
                {
                    config.BooruPreviewPrivacy = true;
                    config.BooruSourceTagsExpanded = false;
                });
            }

            await using DesktopSessionHost reopened = Open();
            Assert.True(reopened.LocalMediaContent.PreviewPrivacyEnabled);
            Assert.False(reopened.Config.BooruSourceTagsExpanded);
            var imported = SettingsTransfer.TryImport(SettingsTransfer.Export(reopened.Config).ToJsonString());
            Config portable = Assert.IsType<Config>(imported.Settings);
            Assert.True(portable.BooruPreviewPrivacy);
            Assert.False(portable.BooruSourceTagsExpanded);
        }
        finally { ShortcutService.Publish(previous); }

        DesktopSessionHost Open() => new(profile.Path, [],
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
    }

    [Fact]
    public void MaskedPicturesCanRenderOnEachOwningDispatcher()
    {
        for (int i = 0; i < 2; i++)
            BooruComponentDispatcher.Run(() =>
            {
                using IDisposable platform = BooruReviewTestPlatform.Enter();
                BooruPreviewPresentation preview = new(new Border());
                preview.SetTreatment(BooruPreviewTreatment.Blur);
                Border picture = Assert.IsType<Border>(preview.Children[0]);
                Assert.Equal(22d, Assert.IsType<BlurEffect>(picture.Effect).Radius);
            });
    }

    [Fact]
    public void PreviewRevealIsMomentaryAndRechecksAuthorization() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        bool mayReveal = true;
        BooruPreviewPresentation preview = new(new Border { Background = Brushes.Blue }, () => mayReveal);
        Border picture = Assert.IsType<Border>(preview.Children[0]);
        Window window = new() { Content = preview, Width = 400, Height = 300 };
        window.Show();
        try
        {
            preview.SetTreatment(BooruPreviewTreatment.Blur);
            Dispatcher.UIThread.RunJobs();
            Assert.IsType<BlurEffect>(picture.Effect);
            Assert.True(preview.Focus());
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Assert.IsType<BlurEffect>(picture.Effect);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Meta);
            Assert.IsType<BlurEffect>(picture.Effect);
            window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.Meta);
            window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
            Assert.Null(picture.Effect);
            window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);
            Assert.IsType<BlurEffect>(picture.Effect);
            mayReveal = false;
            window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
            Assert.IsType<BlurEffect>(picture.Effect);
            window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);
            preview.SetTreatment(BooruPreviewTreatment.Hide);
            Assert.Equal(0d, picture.Opacity);
            Assert.False(preview.Focusable);
            preview.SetTreatment(BooruPreviewTreatment.Show);
            Assert.Equal(1d, picture.Opacity);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(ShortcutPlatform.Windows)]
    [InlineData(ShortcutPlatform.Linux)]
    [InlineData(ShortcutPlatform.MacOS)]
    public void DefaultsRevisionKeepsSavedBindingsAndYieldsToAnExistingV(ShortcutPlatform platform)
    {
        Assert.True(EffectiveShortcutBindings.DefaultsRevision >= 43);
        var space = new KeyEventArgs { Key = Key.Space };
        var v = new KeyEventArgs { Key = Key.V };
        var defaults = EffectiveShortcutBindings.Build(platform: platform);
        Assert.True(defaults.Matches(space, CommandCatalog.BooruSelectResult, "booru"));
        Assert.False(defaults.Matches(space, CommandCatalog.BooruRevealPreview, "booru"));
        Assert.True(defaults.Matches(v, CommandCatalog.BooruRevealPreview, "booru"));
        Assert.False(defaults.Matches(v, CommandCatalog.BooruSelectResult, "booru"));
        Assert.False(defaults.Matches(new() { Key = Key.V, KeyModifiers = KeyModifiers.Meta }, CommandCatalog.BooruRevealPreview, "booru"));

        foreach (var (id, context) in new[]
        {
            ("booru.preview-privacy", "booru"), ("gallery.previous", CommandCatalog.BooruInlineGallery),
            ("gallery.rotate", CommandCatalog.BooruViewer)
        })
        {
            var saved = new ShortcutBindingsSection().Set(id, [ShortcutGesture.Parse("V")]).Set("booru.tabs.new", []);
            string before = saved.Raw.GetRawText();
            var migrated = EffectiveShortcutBindings.Build(saved, platform);
            Assert.Equal(before, saved.Raw.GetRawText());
            Assert.True(migrated.Matches(v, id, context));
            Assert.Empty(migrated.For("booru.tabs.new"));
            ShortcutIssue issue = Assert.Single(migrated.Issues);
            Assert.Equal("defaultYields", issue.Reason?.Code);
            Assert.False(issue.BlocksSave);
            Assert.True(migrated.Matches(space, CommandCatalog.BooruSelectResult, context));
            Assert.False(migrated.Matches(v, CommandCatalog.BooruRevealPreview, context));
            Assert.True(migrated.Matches(v, CommandCatalog.BooruRevealPreview, "tagging"));
            if (context == "booru")
                Assert.False(migrated.Matches(v, CommandCatalog.BooruRevealPreview, CommandCatalog.BooruInlineGallery));
            else
                Assert.True(migrated.Matches(v, CommandCatalog.BooruRevealPreview, "booru"));
        }

        var savedArrow = new ShortcutBindingsSection().Set("booru.preview-privacy", [ShortcutGesture.Parse("Left")]);
        var arrow = new KeyEventArgs { Key = Key.Left };
        var withArrow = EffectiveShortcutBindings.Build(savedArrow, platform);
        Assert.Empty(withArrow.Issues);
        Assert.True(withArrow.Matches(arrow, "booru.preview-privacy", "booru"));
        Assert.True(withArrow.Matches(arrow, "gallery.previous", CommandCatalog.BooruInlineGallery));
    }

    [Theory]
    [InlineData("List")]
    [InlineData("Grid")]
    [InlineData("Gallery")]
    public void MaskedResultSelectionAndRevealAreIndependentInEveryResultView(string viewName) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruUiHarness harness = new();
            harness.Serve(perPage: 1);
            using BooruPage page = new(MaskedServices(harness));
            Window window = new() { Content = page, Width = 1280, Height = 720 };
            window.Show();
            try
            {
                page.ShowQuery("cat");
                await page.Model.Search.SubmitAsync();
                await BooruTestSupport.SettleAsync(page.Model.Search);
                var resultView = Enum.Parse<BooruResultView>(viewName);
                bool gallery = resultView == BooruResultView.Gallery;
                if (gallery) Assert.True(page.View.OpenGallery("101"));
                else page.View.SetResultView(resultView, save: false);
                ContextGestures.Settle(window);

                TextBlock hint = Assert.Single(page.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.Name == "BooruPreviewPrivacyHint");
                Assert.True(hint.IsEffectivelyVisible);
                string context = gallery ? CommandCatalog.BooruInlineGallery : "booru";
                string? reveal = CommandCatalog.ShortcutTooltipDisplay(CommandCatalog.BooruRevealPreview, context);
                Assert.Equal(reveal is null ? Texts.T("booru.previewPrivacy.activePointerHint")
                    : Texts.T("booru.previewPrivacy.activeHint", reveal), hint.Text);

                var status = SidePanelDesignTests.ById<Button>(page, "BooruSelectionBar");
                Assert.False(status.IsEffectivelyVisible);
                ContextGestures.KeyStroke(Hit(), Key.Space, PhysicalKey.Space);
                Assert.True(status.IsEffectivelyVisible);
                Assert.Equal(1.ToString("N0", Texts.Culture), SidePanelDesignTests.ById<TextBlock>(page, "BooruSelectionCount").Text);
                var preview = await PreviewAsync();
                var picture = Assert.IsType<Border>(preview.Children[0]);
                Assert.IsType<BlurEffect>(picture.Effect);

                Assert.True(Hit().Focus());
                window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
                Assert.Null(picture.Effect);
                Assert.True(status.IsEffectivelyVisible);
                window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);
                Assert.IsType<BlurEffect>(picture.Effect);
                Assert.True(status.IsEffectivelyVisible);

                ContextGestures.KeyStroke(preview, Key.Space, PhysicalKey.Space);
                Assert.False(status.IsEffectivelyVisible);
                Assert.IsType<BlurEffect>(Assert.IsType<Border>((await PreviewAsync()).Children[0]).Effect);
                Assert.Empty(harness.Queue.Loads);
                page.Services.Content!.SetPreviewPrivacy(false);
                Assert.False(hint.IsEffectivelyVisible);

                Control Hit() => gallery ? page.View.Gallery.Stage
                    : Assert.Single(page.GetVisualDescendants().OfType<Border>(), card => card.Name == "BooruResult:101");
                async Task<BooruPreviewPresentation> PreviewAsync()
                {
                    await BooruTestSupport.WaitAsync(() => Hit().GetVisualDescendants().OfType<BooruPreviewPresentation>().Any(), "the masked preview");
                    return Assert.Single(Hit().GetVisualDescendants().OfType<BooruPreviewPresentation>());
                }
            }
            finally { window.Close(); }
        });

    [Theory]
    [InlineData("Grid")]
    [InlineData("List")]
    [InlineData("Gallery")]
    public void HoverSharesTheRevealWithTheOtherPreviewOfTheSameHit(string viewName) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruUiHarness harness = new();
            harness.Serve(pages: 1, perPage: 2);
            using BooruPage page = new(MaskedServices(harness));
            Window window = new() { Content = page, Width = 1600, Height = 1000 };
            window.Show();
            try
            {
                var view = Enum.Parse<BooruResultView>(viewName);
                bool gallery = view == BooruResultView.Gallery;
                page.View.RestoreMediaSidebar(open: true);
                if (!gallery) page.View.SetResultView(view, save: false);
                page.ShowQuery("cat");
                await page.Model.Search.SubmitAsync();
                if (gallery) Assert.True(page.View.OpenGallery("101"));
                BooruMediaSidebar sidebar = page.View.MediaSidebarForTests;
                BooruPreviewPresentation? FindLargePreview() => gallery ? page.View.Gallery.Presentation
                    : sidebar.GetVisualDescendants().OfType<BooruPreviewPresentation>().SingleOrDefault();
                string hitPrefix = gallery ? "BooruGalleryHit:" : "BooruResult:";
                await BooruTestSupport.WaitAsync(() =>
                {
                    ContextGestures.Settle(window);
                    return HitPreview("101") is { Bounds.Width: > 4, Bounds.Height: > 4 }
                        && HitPreview("102") is { Bounds.Width: > 4, Bounds.Height: > 4 }
                        && FindLargePreview() is { IsEffectivelyVisible: true, Bounds.Width: > 4, Bounds.Height: > 4 };
                }, "both hits and the larger preview");
                var large = Assert.IsType<BooruPreviewPresentation>(FindLargePreview());
                Assert.Equal(Texts.T("booru.ui.post.title", "101"), SidePanelDesignTests.ById<TextBlock>(sidebar, "BooruMediaTitle").Text);
                var hit = Assert.IsType<BooruPreviewPresentation>(HitPreview("101"));
                var otherHit = Assert.IsType<BooruPreviewPresentation>(HitPreview("102"));
                Control largePointerArea = gallery ? large : sidebar.PreviewContextAnchor;
                Point away = new(0, 0);

                AssertPairRevealed(false);
                Hover(hit, () => AssertPairRevealed(false));
                AssertPairRevealed(true);
                window.MouseMove(away);
                AssertPairRevealed(false);
                Hover(largePointerArea, () => AssertPairRevealed(false));
                AssertPairRevealed(true);
                window.MouseMove(away);
                AssertPairRevealed(false);

                Control keyTarget = gallery ? page.View.Gallery.Stage : Assert.IsAssignableFrom<Control>(FindHit("101"));
                VerifyHeldReveal(keyTarget);
                if (gallery)
                    VerifyHeldReveal(Assert.Single(page.GetVisualDescendants().OfType<Control>(), control => control.Name == "BooruGalleryHits"));

                Control? FindHit(string id) => page.GetVisualDescendants().OfType<Control>()
                    .SingleOrDefault(control => AutomationProperties.GetAutomationId(control) == hitPrefix + id);

                BooruPreviewPresentation? HitPreview(string id) =>
                    FindHit(id)?.GetVisualDescendants().OfType<BooruPreviewPresentation>().SingleOrDefault();

                void Hover(Control area, Action afterEntering)
                {
                    Point position = Assert.IsType<Point>(area.TranslatePoint(new Rect(area.Bounds.Size).Center, window));
                    window.MouseMove(position);
                    afterEntering();
                    window.MouseMove(position + new Point(2, 0));
                }

                void AssertPairRevealed(bool revealed)
                {
                    AssertExposure(hit, revealed);
                    AssertExposure(large, revealed);
                    AssertExposure(otherHit, false);
                }

                void VerifyHeldReveal(Control control)
                {
                    Assert.True(control.Focus());
                    window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
                    AssertPairRevealed(true);
                    window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);
                    AssertPairRevealed(false);
                }
            }
            finally { window.Close(); }
        });

    [Fact]
    public void BlurredSidebarKeepsItsHeadingAndWithdrawsAllSourceTagMetadata() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        string[] names = Enumerable.Range(1, 121).Select(index => $"private_fixture_tag_{index:D3}").ToArray();
        BooruPostView post = BooruPostView.From(BooruUiFixtures.Post("101").Post with
        {
            Tags = names.Select(name => new BooruTag(name, BooruTagCategory.General)).ToArray()
        });
        harness.Search.OnSearch = (query, number, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, number, true, post)));
        using BooruPage page = new(MaskedServices(harness));
        Window window = new() { Content = page, Width = 1380, Height = 860 };
        window.Show();
        try
        {
            page.View.RestoreMediaSidebar(open: true);
            page.View.SetResultView(BooruResultView.Grid, save: false);
            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            ContextGestures.Settle(window);
            var sidebar = page.View.MediaSidebarForTests;
            Assert.True(sidebar.TagsHeader.IsEffectivelyVisible);
            Assert.Equal(Texts.T("booru.tags.sourceLabel"), AutomationProperties.GetName(sidebar.TagsHeader));
            Assert.False(sidebar.TagFilter.IsVisible);
            Assert.Null(sidebar.Tags.Content);
            Assert.False(SidePanelDesignTests.ById<Border>(sidebar, "BooruMediaSummaryRating").IsVisible);
            Assert.DoesNotContain(sidebar.GetVisualDescendants().OfType<Control>(), child => child.Name == "BooruMediaRating");
            foreach (Control control in sidebar.GetVisualDescendants().OfType<Control>())
            {
                string metadata = string.Join(" ", AutomationProperties.GetName(control),
                    AutomationProperties.GetHelpText(control), ToolTip.GetTip(control) as string);
                Assert.DoesNotContain(names, metadata.Contains);
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void SeparateViewerKeepsSpaceForSelectionAndClearsRevealWhenPictureLosesFocus() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruUiHarness harness = new();
            harness.Serve(perPage: 2);
            using BooruPage page = new(MaskedServices(harness));
            Window owner = new() { Content = page, Width = 1280, Height = 720 };
            owner.Show();
            try
            {
                page.View.RestoreMediaSidebar(open: true);
                page.View.SetResultView(BooruResultView.Grid, save: false);
                page.ShowQuery("cat");
                await page.Model.Search.SubmitAsync();
                await BooruTestSupport.SettleAsync(page.Model.Search);
                Assert.True(page.View.OpenResultViewer("101"));
                var viewer = Assert.Single(owner.OwnedWindows.OfType<BooruResultViewerWindow>());
                try
                {
                    viewer.PlatformImpl!.Activated?.Invoke();
                    ContextGestures.Settle(viewer);
                    var stage = Assert.Single(viewer.GetVisualDescendants().OfType<GalleryViewer>());
                    var preview = Assert.Single(viewer.GetVisualDescendants().OfType<BooruPreviewPresentation>());
                    var picture = Assert.IsType<Border>(preview.Children[0]);
                    var selection = Assert.Single(viewer.GetVisualDescendants().OfType<CheckBox>(), box => box.Name == "BooruViewerSelect");

                    ContextGestures.KeyStroke(stage, Key.Space, PhysicalKey.Space);
                    Assert.True(selection.IsChecked);
                    Assert.IsType<BlurEffect>(picture.Effect);
                    await BooruTestSupport.WaitAsync(() =>
                    {
                        ContextGestures.Settle(owner);
                        return HitPreview("101") is not null && HitPreview("102") is not null;
                    }, "both masked grid previews");
                    var hit = Assert.IsType<BooruPreviewPresentation>(HitPreview("101"));
                    var otherHit = Assert.IsType<BooruPreviewPresentation>(HitPreview("102"));
                    var details = Assert.Single(page.View.MediaSidebarForTests.GetVisualDescendants().OfType<BooruPreviewPresentation>());
                    viewer.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
                    Assert.Null(picture.Effect);
                    AssertExposure(hit, true);
                    AssertExposure(details, true);
                    AssertExposure(otherHit, false);
                    Assert.True(selection.IsChecked);
                    Assert.True(selection.Focus());
                    Assert.IsType<BlurEffect>(picture.Effect);
                    AssertExposure(hit, false);
                    AssertExposure(details, false);
                    viewer.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);
                    Assert.True(selection.IsChecked);
                }
                finally
                {
                    viewer.Close();
                    await viewer.Cleanup;
                }

                BooruPreviewPresentation? HitPreview(string id) => SidePanelDesignTests.ById<Border>(page, "BooruResult:" + id)
                    .GetVisualDescendants().OfType<BooruPreviewPresentation>().SingleOrDefault();
            }
            finally { owner.Close(); }
        });

    private static void AssertExposure(BooruPreviewPresentation preview, bool revealed)
    {
        Border picture = Assert.IsType<Border>(preview.Children[0]);
        if (revealed) Assert.Null(picture.Effect);
        else Assert.IsType<BlurEffect>(picture.Effect);
    }

    // booru-design-final 3.4 (commit 6): the stage's chip names reason and key; the edge zones move posts with the pointer only, leave
    // the automation tree alone, and both entering a zone and a move under a standing pointer leave the shown preview blurred.
    [Fact]
    public void StageEdgeZonesMovePostsKeepTheBlurAndStayOutOfTheAutomationTree() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 1, perPage: 3);
        using BooruPage page = new(MaskedServices(harness));
        Window window = new() { Content = page, Width = 1280, Height = 720 };
        window.Show();
        try
        {
            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            Assert.True(page.View.OpenGallery("101"));
            ContextGestures.Settle(window);
            BooruGalleryPanel gallery = page.View.Gallery;
            BooruPreviewPresentation stage = gallery.Presentation;
            Border picture = Assert.IsType<Border>(stage.Children[0]);
            Assert.Equal(BooruPreviewHint.Full, stage.Hint);
            Assert.IsType<BlurEffect>(picture.Effect);
            Control chip = Assert.Single(stage.GetVisualDescendants().OfType<Control>(), control => control.Name == "BooruPreviewChip");
            Assert.True(chip.IsEffectivelyVisible);
            Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(chip));
            Assert.StartsWith(Texts.T("booru.previewPrivacy.toggle") + " · ", stage.HintText);

            Control previous = gallery.PreviousEdgeZone, next = gallery.NextEdgeZone;
            Assert.False(previous.IsVisible);
            Assert.True(next.IsVisible);
            foreach (Control zone in new[] { previous, next })
            {
                Assert.False(zone.Focusable);
                Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(zone));
            }

            Point center = stage.TranslatePoint(new Point(stage.Bounds.Width / 2, stage.Bounds.Height / 2), window)!.Value;
            window.MouseMove(center);
            window.MouseMove(center + new Point(10, 0));
            Assert.Null(picture.Effect);
            Assert.False(chip.IsEffectivelyVisible);
            Point inNext = next.TranslatePoint(new Point(next.Bounds.Width / 2, next.Bounds.Height / 2), window)!.Value;
            window.MouseMove(inNext);
            Assert.IsType<BlurEffect>(picture.Effect);

            window.MouseDown(inNext, MouseButton.Left);
            window.MouseUp(inNext, MouseButton.Left);
            ContextGestures.Settle(window);
            Assert.Equal("102", gallery.CurrentPostId);
            Assert.IsType<BlurEffect>(picture.Effect);
            Assert.True(previous.IsVisible);
            Assert.Single(harness.Search.Searches);

            // Reveal on the picture, then move by key with the pointer standing still: the next post stays blurred.
            window.MouseMove(center);
            window.MouseMove(center + new Point(10, 0));
            Assert.Null(picture.Effect);
            Assert.True(gallery.Stage.Focus());
            gallery.Stage.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right, Source = gallery.Stage });
            ContextGestures.Settle(window);
            Assert.Equal("103", gallery.CurrentPostId);
            Assert.IsType<BlurEffect>(picture.Effect);
            Assert.True(next.IsVisible);
            window.MouseDown(inNext, MouseButton.Left);
            window.MouseUp(inNext, MouseButton.Left);
            ContextGestures.Settle(window);
            Assert.True(SidePanelDesignTests.ById<Control>(page, "BooruGalleryEndCard").IsEffectivelyVisible);
            Assert.False(SidePanelDesignTests.ById<Button>(page, "BooruGalleryEndPage").IsEffectivelyVisible);
            Assert.IsType<BlurEffect>(picture.Effect);
            Assert.Single(harness.Search.Searches);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void AHiddenStagePreviewShowsNoPictureAndOffersTheContentRules() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Search.OnSearch = (query, number, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, number, true, BooruUiFixtures.Post("101", rating: MeowChan.PluginSdk.BooruRating.Questionable))));
        BooruContentSettings rules = new BooruContentSettings(BooruPostClaimRating.Explicit, string.Empty, [])
            { SensitivePreviewTreatment = BooruPreviewTreatment.Hide };
        BooruWorkspaceContent content = new(new(BooruContentProfileState.Ready, rules, new BooruContentFilter(1, rules)));
        using BooruPage page = new(new BooruWorkbenchServices(harness.Search, harness.Queue, harness.Watchers, harness.Previews,
            harness.Clock) { Content = content });
        int opened = 0;
        page.View.EditContent = () => opened++;
        Window window = new() { Content = page, Width = 1280, Height = 720 };
        window.Show();
        try
        {
            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            Assert.True(page.View.OpenGallery("101"));
            ContextGestures.Settle(window);
            BooruPreviewPresentation stage = page.View.Gallery.Presentation;
            Assert.Equal(BooruPreviewTreatment.Hide, stage.Treatment);
            Assert.False(Assert.IsType<Border>(stage.Children[0]).IsVisible);
            Control hidden = Assert.Single(stage.GetVisualDescendants().OfType<Control>(), control => control.Name == "BooruPreviewHidden");
            Assert.True(hidden.IsEffectivelyVisible);
            Assert.Contains(hidden.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == Texts.T("booru.previewPrivacy.hidden"));
            Button rulesButton = Assert.Single(stage.GetVisualDescendants().OfType<Button>(), button => button.Name == "BooruPreviewOpenRules");
            Assert.True(rulesButton.IsEffectivelyVisible);
            ContextGestures.Click(rulesButton);
            Assert.Equal(1, opened);
            Assert.False(page.View.Gallery.HasDecodedPictureForTests);
        }
        finally { window.Close(); }
    });

    // booru-design-final 3.4: a masked tile shows the eye badge only; its sentence is the tooltip and the name, never text on the picture.
    [Fact]
    public void TwentyBlurredTilesShowNoHintTextOnTheirPictures() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 1, perPage: 20);
        using BooruPage page = new(MaskedServices(harness));
        Window window = new() { Content = page, Width = 1600, Height = 900 };
        window.Show();
        try
        {
            page.View.SetResultView(BooruResultView.Grid, save: false);
            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            BooruComponentDispatcher.WaitUntil(() =>
            {
                ContextGestures.Settle(window);
                return page.GetVisualDescendants().OfType<BooruPreviewPresentation>().Count(p => p.Treatment == BooruPreviewTreatment.Blur) == 20;
            }, "twenty masked tiles");
            BooruPreviewPresentation[] tiles = page.GetVisualDescendants().OfType<BooruPreviewPresentation>()
                .Where(preview => preview.Treatment == BooruPreviewTreatment.Blur).ToArray();
            Assert.All(tiles, tile =>
            {
                Assert.Equal(BooruPreviewHint.Badge, tile.Hint);
                Assert.DoesNotContain(tile.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && !string.IsNullOrEmpty(text.Text));
                Assert.True(Assert.Single(tile.GetVisualDescendants().OfType<Control>(), control => control.Name == "BooruPreviewBadge").IsEffectivelyVisible);
                Assert.False(string.IsNullOrEmpty(Assert.IsType<string>(ToolTip.GetTip(tile))));
                Assert.Equal(ToolTip.GetTip(tile), AutomationProperties.GetName(tile));
            });
        }
        finally { window.Close(); }
    });

    private static BooruWorkbenchServices MaskedServices(BooruUiHarness harness)
    {
        BooruContentSettings rules = new(BooruPostClaimRating.Sensitive, string.Empty, []);
        BooruWorkspaceContent content = new(new(BooruContentProfileState.Ready, rules, new BooruContentFilter(1, rules)));
        content.SetPreviewPrivacy(true);
        return new(harness.Search, harness.Queue, harness.Watchers, harness.Previews, harness.Clock) { Content = content };
    }

    [Fact]
    public void PreviewFollowsRebindingAndAnUnboundPreviewShowsOnlyPointerHelp() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ShortcutBindingsSection before = ShortcutService.CurrentSection;
        var preview = new BooruPreviewPresentation(new Border()) { Width = 200, HorizontalAlignment = HorizontalAlignment.Left };
        var picture = Assert.IsType<Border>(preview.Children[0]);
        Window window = new()
        {
            Content = new Grid { Background = Brushes.Transparent, Children = { preview } },
            Width = 400, Height = 300
        };
        window.Show();
        try
        {
            ShortcutService.Publish(before.Set(CommandCatalog.BooruRevealPreview, [ShortcutGesture.Parse("J")]));
            preview.SetTreatment(BooruPreviewTreatment.Blur);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Texts.T("booru.previewPrivacy.reveal", "J"), ToolTip.GetTip(preview));
            Assert.True(preview.Focus());
            window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
            Assert.IsType<BlurEffect>(picture.Effect);
            window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.J, RawInputModifiers.None);
            Assert.Null(picture.Effect);
            window.KeyReleaseQwerty(PhysicalKey.J, RawInputModifiers.None);
            Assert.IsType<BlurEffect>(picture.Effect);

            ShortcutService.Publish(before.Set(CommandCatalog.BooruRevealPreview, []));
            preview.SetTreatment(BooruPreviewTreatment.Blur);
            Assert.Equal(Texts.T("booru.previewPrivacy.revealPointer"), ToolTip.GetTip(preview));
            Assert.Equal(ToolTip.GetTip(preview), AutomationProperties.GetName(preview));
            window.MouseMove(new Point(50, 50));
            window.MouseMove(new Point(60, 50));
            Assert.Null(picture.Effect);
            window.MouseMove(new Point(300, 50));
            Assert.IsType<BlurEffect>(picture.Effect);
        }
        finally
        {
            window.Close();
            ShortcutService.Publish(before);
        }
        return Task.CompletedTask;
    });
}

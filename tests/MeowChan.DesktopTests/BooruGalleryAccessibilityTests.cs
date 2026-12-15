using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BooruGalleryAccessibilityTests : IDisposable
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";

    public BooruGalleryAccessibilityTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    [Fact]
    public void PreviewPresentationUsesHighContrastPillFocusClassAndRefreshesOnLanguageChange() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruPreviewPresentation preview = new(new Border());
        Assert.Contains("booru-preview-blur", preview.Classes);
        Assert.IsType<Border>(Assert.Single(preview.Children));
        preview.SetTreatment(BooruPreviewTreatment.Blur);
        Border pill = Assert.IsType<Border>(preview.Children[1]);
        Assert.Contains("booru-preview-notice", pill.Classes);
        TextBlock notice = Assert.IsType<TextBlock>(pill.Child);

        Assert.True(preview.Focusable);
        Assert.True(preview.IsTabStop);
        Assert.True(pill.IsVisible);
        Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(pill));
        Assert.Equal(Texts.T("booru.previewPrivacy.reveal", "V"), notice.Text);
        Assert.Equal(notice.Text, AutomationProperties.GetName(preview));
        Assert.Equal(notice.Text, ToolTip.GetTip(preview));

        Texts.SetLanguage("de");
        preview.SetTreatment(BooruPreviewTreatment.Blur);
        Assert.Equal(Texts.T("booru.previewPrivacy.reveal", "V"), notice.Text);
        Assert.Equal(notice.Text, AutomationProperties.GetName(preview));
        Assert.Equal(notice.Text, ToolTip.GetTip(preview));

        preview.SetTreatment(BooruPreviewTreatment.Hide);
        Assert.False(preview.Focusable);
        Assert.True(pill.IsVisible);
        Assert.Equal(AccessibilityView.Content, AutomationProperties.GetAccessibilityView(pill));
        Assert.Equal(Texts.T("booru.previewPrivacy.hidden"), notice.Text);
    });

    [Fact]
    public void GalleryToolbarSetsHelpTextOnOpenPostAndShortcutButtons() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruResultRowView row = new(BooruUiFixtures.Post("102"), Preview: BooruPreviewState.Ready);
        BooruGalleryToolbar toolbar = new("BooruGallery");
        toolbar.Present(row, index: 1, count: 3, selected: false);

        Button openPost = Assert.Single(toolbar.GetLogicalDescendants().OfType<Button>(), b => b.Name == "BooruGalleryOpenPost");
        Button close = Assert.Single(toolbar.GetLogicalDescendants().OfType<Button>(), b => b.Name == "BooruGalleryClose");

        string openTip = Assert.IsType<string>(ToolTip.GetTip(openPost));
        Assert.Equal(openTip, AutomationProperties.GetHelpText(openPost));
        Assert.Contains("/posts/102", openTip, StringComparison.Ordinal);

        string closeHelp = AutomationProperties.GetHelpText(close) ?? string.Empty;
        Assert.Contains(Texts.T("key.escape"), closeHelp, StringComparison.Ordinal);
    });

    [Fact]
    public void GalleryPanelStageHasDoubleRingFocusIndicatorAndExposesStatusHelpText() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using BooruGalleryPanel panel = new();
        Border focusOuter = Assert.Single(panel.GetLogicalDescendants().OfType<Border>(), b => b.Classes.Contains("booru-stage-focus"));
        Border focusInner = Assert.IsType<Border>(focusOuter.Child);
        Assert.Contains("booru-stage-focus-inner", focusInner.Classes);
        Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(focusOuter));
        Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(focusInner));

        BooruUiHarness harness = new();
        harness.Serve();
        using BooruPage page = new(harness.Services);
        page.ShowQuery("cat");
        BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
        panel.Show(page.Model.Search.View, "102");

        string help = Assert.IsType<string>(AutomationProperties.GetHelpText(panel.Stage));
        Assert.Contains(Texts.T("booru.ui.post.title", "102"), help, StringComparison.Ordinal);
        Assert.Contains(Texts.T("booru.gallery.sample.none").TrimEnd('.', '。'), help, StringComparison.Ordinal);
    });

    [Fact]
    // booru-design-final 3.4: with the Details panel closed, the selection is one check box at the top left of the stage.
    public void InlineSelectionIsOneCheckboxOnTheStageAndSpaceTogglesItOnce() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve();
        using BooruPage page = new(harness.Services);
        Window host = new() { Content = page, Width = 1280, Height = 680 };
        try
        {
            host.Show();
            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            Assert.True(page.View.OpenGallery("101"));
            ContextGestures.Settle(host);

            BooruGalleryPanel gallery = page.View.Gallery;
            CheckBox selection = Assert.Single(page.GetVisualDescendants().OfType<CheckBox>(), control => control.IsEffectivelyVisible);
            Assert.Same(gallery.SelectBox, selection);
            Point inStage = selection.TranslatePoint(default, gallery.Stage)!.Value;
            Assert.InRange(inStage.X, 0, 24);
            Assert.InRange(inStage.Y, 0, 24);
            Assert.False(selection.IsChecked);
            Assert.Equal(Texts.T("key.space"), AutomationProperties.GetAcceleratorKey(selection));
            Assert.True(gallery.Stage.Focus());
            ContextGestures.KeyStroke(gallery.Stage, Key.Space, PhysicalKey.Space);
            Assert.True(selection.IsChecked);
            TextBlock count = SidePanelDesignTests.ById<TextBlock>(page, "BooruSelectionCount");
            Assert.True(count.IsEffectivelyVisible);
            Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(count));

            Assert.True(selection.Focus());
            ContextGestures.KeyStroke(selection, Key.Space, PhysicalKey.Space);
            Assert.False(selection.IsChecked);
            Assert.False(count.IsEffectivelyVisible);
            Assert.Empty(harness.Queue.Loads);
        }
        finally { host.Close(); }
    });

    // booru-design-final 3.4 (commit 5): nothing stands under the stage any more. The screen reader hears post, position, rating,
    // selection and a failure in one polite sentence per change; the full status sentence is the stage's help text.
    [Fact]
    public void TheStageAnnouncesEachChangeOnceAndNothingStandsUnderIt() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, page, true,
            BooruUiFixtures.Post("101", rating: BooruRating.Questionable), BooruUiFixtures.Post("102"), BooruUiFixtures.Post("103"))));
        using BooruPage page = new(harness.Services);
        Window host = new() { Content = page, Width = 1280, Height = 680 };
        try
        {
            host.Show();
            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            Assert.True(page.View.OpenGallery("101"));
            ContextGestures.Settle(host);

            BooruGalleryPanel gallery = page.View.Gallery;
            TextBlock announcement = Assert.Single(gallery.GetLogicalDescendants().OfType<TextBlock>(), block => block.Name == "BooruGalleryStatus");
            Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(announcement));
            Assert.Equal(0, announcement.Bounds.Width);
            Assert.Equal(0, announcement.Bounds.Height);
            Assert.Equal(Texts.T("booru.gallery.announce", "101", 1, 3, BooruText.Rating(BooruRating.Questionable)), announcement.Text);
            Assert.Contains(Texts.T("booru.ui.post.title", "101"), AutomationProperties.GetHelpText(gallery.Stage));

            // Nothing under the stage: no status row, no footer, no band without a notice.
            ScrollViewer results = SidePanelDesignTests.ById<ScrollViewer>(page, "BooruResultScroll");
            Assert.Equal(0, gallery.StageChromeHeight);
            Assert.False(SidePanelDesignTests.ById<Control>(page, BooruWorkbenchView.NoticeBandName).IsVisible);
            double stageBottom = gallery.Stage.TranslatePoint(new Point(0, gallery.Stage.Bounds.Height), page)!.Value.Y;
            double resultsBottom = results.TranslatePoint(new Point(0, results.Bounds.Height), page)!.Value.Y;
            // The stage reaches down to the end of the results: no row (24 DIP or more) fits under it.
            Assert.InRange(resultsBottom - stageBottom, -1, 23);

            // A selection change is said once; a render of the same state says nothing new.
            Assert.True(gallery.Stage.Focus());
            ContextGestures.KeyStroke(gallery.Stage, Key.Space, PhysicalKey.Space);
            string selected = Texts.T("booru.gallery.announce", "101", 1, 3,
                BooruText.Rating(BooruRating.Questionable) + ", " + Texts.T("media.tile.selected"));
            Assert.Equal(selected, announcement.Text);
            string? said = announcement.Text;
            gallery.RefreshPreviewTreatment();
            Assert.Same(said, announcement.Text);

            // Another post: its own sentence.
            gallery.Move(1);
            ContextGestures.Settle(host);
            Assert.Equal(Texts.T("booru.gallery.announce", "102", 2, 3, BooruText.Rating(BooruRating.General)), announcement.Text);
        }
        finally { host.Close(); }
    });

    [Fact]
    public void BooruContrastStylesMeetWcagAcrossDarkLightAndSepia()
    {
        XElement styles = XDocument.Load(Root("Desktop/WorkspaceStyles.axaml")).Root!;
        Assert.Single(styles.Elements(A + "Style"), s => (string?)s.Attribute("Selector") == ":is(Panel).booru-preview-blur");
        Assert.Single(styles.Elements(A + "Style"), s => (string?)s.Attribute("Selector") == "Border.booru-preview-notice");
        Assert.Single(styles.Elements(A + "Style"), s => (string?)s.Attribute("Selector") == "Border.booru-stage-focus-inner");

        string toolbarSource = File.ReadAllText(Root("Desktop/Views/Booru/BooruWorkbenchView.SearchToolbar.cs"));
        Assert.Contains("Opacity = 0.75", toolbarSource);
        Assert.DoesNotContain("Opacity = 0.65", toolbarSource);

        foreach (ThemeTokenTheme theme in Enum.GetValues<ThemeTokenTheme>())
        {
            ThemePaletteBase basis = ThemePaletteTests.Base(theme);
            CheckPalette(ThemePalette.Build(basis).ToContrastPalette().Values, theme.ToString());
            if (theme == ThemeTokenTheme.Light)
                CheckPalette(WorkspaceThemePresets.BuildSepia(basis).ToContrastPalette().Values, "Sepia");
        }

        static void CheckPalette(IReadOnlyDictionary<string, string> colors, string themeName)
        {
            // Preview notice pill (Text on Overlay) must clear 4.5:1 regardless of blurred image behind it.
            double pillRatio = ContrastRules.Contrast(colors["Workspace.Text"], colors["Workspace.Overlay"]);
            Assert.True(pillRatio >= 4.5, $"{themeName} preview notice pill: {pillRatio:F2}:1");

            // Double stage focus ring (Accent outer + Background inner) guarantees >= 3:1 on both pure black and pure white images.
            foreach (string edge in new[] { "#000000", "#FFFFFF" })
            {
                double ringRatio = Math.Max(
                    ContrastRules.Contrast(colors["Workspace.Accent"], edge),
                    ContrastRules.Contrast(colors["Workspace.Background"], edge));
                Assert.True(ringRatio >= 3.0, $"{themeName} double stage focus ring on {edge}: {ringRatio:F2}:1");
            }

            // Disabled Booru source picker item (Opacity = 0.75) clears 4.5:1 on every dropdown surface.
            foreach (string surface in new[] { "Workspace.Overlay", "Workspace.Hover", "Workspace.AccentSurface", "Workspace.Raised" })
            {
                string blended = ContrastRules.Blend(colors["Workspace.Text"], colors[surface], 0.75);
                double ratio = ContrastRules.Contrast(blended, colors[surface]);
                Assert.True(ratio >= 4.5, $"{themeName} disabled source on {surface}: {ratio:F2}:1");
            }
        }
    }

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}

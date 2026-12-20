using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Legal;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Updates;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class AboutQuickWinTests : IDisposable
{
    private readonly string _language = Texts.Language;

    public AboutQuickWinTests() => Texts.Initialize();
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage(_language); }

    [Theory]
    [InlineData(InstallChannel.None, "1.2.0 · local · a1b2c3d")]
    [InlineData(InstallChannel.AppImage, "1.2.0 · appimage · local · a1b2c3d")]
    public void AboutVersionOmitsOnlyTheUnspecifiedChannel(string channel, string expected)
    {
        InstallIdentity install = new(channel, "local", "a1b2c3d", false, "", null, null);
        Assert.Equal(expected, install.FormatVersion("1.2.0", showUnspecifiedChannel: false));
    }

    [Fact]
    public void AboutChromeUsesNormalTypeTabularFiguresAndBalancedActions() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.SetLanguage("de");
        AboutWindow? window = null;
        try
        {
            window = new AboutWindow(null, informationalVersion: "1.2.0", getLogDirectory: () => "/logs");
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            TextBlock description = window.FindControl<TextBlock>("DescriptionText")!;
            SelectableTextBlock version = window.FindControl<SelectableTextBlock>("VersionText")!;
            Button openLogFolder = window.FindControl<Button>("OpenLogFolderButton")!;
            TextBox licenseText = window.FindControl<TextBox>("LicenseFullText")!;
            Assert.Equal(FontStyle.Normal, description.FontStyle);
            Assert.Equal(Texts.T("shell.subtitle"), ToolTip.GetTip(description));
            Assert.Null(window.FindControl<TextBlock>("TaglineText"));
            Assert.Contains("tnum", version.Classes);
            Assert.Equal("folder", IconButtons.KeyOf(openLogFolder));
            Assert.Equal(TextWrapping.Wrap, licenseText.TextWrapping);
            Assert.Equal(ScrollBarVisibility.Disabled, ScrollViewer.GetHorizontalScrollBarVisibility(licenseText));
            Assert.Contains("THIRD‑PARTY‑NOTICES.md", window.FindControl<TextBlock>("LicenseText")!.Text);
            Border linksCard = window.FindControl<Border>("ProjectLinksCard")!;
            Border communityCard = window.FindControl<Border>("CommunitySection")!;
            Assert.Contains("dialog-section-card", linksCard.Classes);
            Assert.Contains("dialog-section-card", communityCard.Classes);
            Assert.Equal(communityCard.Bounds.Width, linksCard.Bounds.Width, 0);
            Assert.Equal(communityCard.Padding, linksCard.Padding);
            Assert.Contains("mono", licenseText.Classes);

            Border header = window.FindControl<Border>("DialogFrameHeader")!;
            Border errorStrip = window.FindControl<Border>("DialogFrameErrorStrip")!;
            Border bodyFrame = window.FindControl<Border>("DialogFrameBodyFrame")!;
            Assert.Equal(Inset(window, "Workspace.Inset.DialogHeader"), header.Padding);
            Assert.Equal(Inset(window, "Workspace.Inset.DialogError"), errorStrip.Padding);
            Assert.Equal(Inset(window, "Workspace.Inset.DialogBody"), bodyFrame.Padding);
            Assert.Equal(default, bodyFrame.BorderThickness);

            TabControl tabs = window.FindControl<TabControl>("AboutTabs")!;
            Assert.Equal(new Thickness(0, WorkspaceMetrics.Space12, 0, 0), tabs.Padding);
            StackPanel overview = Assert.IsType<StackPanel>(window.FindControl<ScrollViewer>("AboutScrollViewer")!.Content);
            Assert.Equal(default, overview.Margin);
            Point tabOrigin = tabs.TranslatePoint(default, window)!.Value;
            Point contentOrigin = overview.TranslatePoint(default, window)!.Value;
            Assert.Equal(tabOrigin.X, contentOrigin.X, 6);

            double openingHeight = window.ClientSize.Height;
            Assert.True(openingHeight < WorkspaceMetrics.DialogPreferredSize(DialogSize.L).Height);
            foreach (int index in new[] { 1, 3, 0, 2 })
            {
                tabs.SelectedIndex = index;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                if (index == 1) Assert.Equal(openingHeight, window.ClientSize.Height);
                else Assert.Equal(WorkspaceMetrics.DialogPreferredSize(DialogSize.XL), window.ClientSize);
            }
            Assert.True(Avalonia.Application.Current!.TryGetResource("Workspace.Font.Mono", window.ActualThemeVariant, out object? monoResource));
            Assert.Equal(Assert.IsType<FontFamily>(monoResource), licenseText.FontFamily);
        }
        finally { window?.Close(); }
    });

    [Fact]
    public void AboutPutsSupportFirstInTheOnlyCommunityCard() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.SetLanguage("de");
        AboutWindow window = new(null, informationalVersion: "1.2.0");
        try
        {
            window.Show();
            window.Activate();
            BooruReviewTestPlatform.Resize(window, window.MinWidth);

            StackPanel overview = Assert.IsType<StackPanel>(window.FindControl<ScrollViewer>("AboutScrollViewer")!.Content);
            Border community = Assert.Single(overview.Children.OfType<Border>().Where(card => card.IsVisible),
                card => card.Name != "ProjectLinksCard");
            Assert.Equal("CommunitySection", community.Name);
            StackPanel section = Assert.IsType<StackPanel>(community.Child);
            WrapPanel row = Assert.Single(section.Children.OfType<WrapPanel>());
            Button[] links = row.Children.Select(child => Assert.IsType<Button>(child)).ToArray();
            Assert.Equal(new[] { "DonationLink", "ContributeLink", "ReportIssueLink", "TranslationLink" },
                links.Select(link => link.Name));
            Assert.Equal(AboutWindow.DonationUrl, links[0].Tag);
            Assert.True(links[^1].Bounds.Y > links[0].Bounds.Y);

            string[] labels = ["Entwicklung unterstützen", "Auf GitHub mitmachen", "Problem oder Idee melden", "Bei der Übersetzung helfen"];
            Assert.True(window.FindControl<Button>("AuthorLink")!.Focus(NavigationMethod.Tab));
            for (int index = 0; index < links.Length; index++)
            {
                window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");
                window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                Assert.True(links[index].IsFocused);
                Assert.Equal(labels[index], ControlAutomationPeer.CreatePeerForElement(links[index]).GetName());
            }
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void LicenseListKeepsReadableMinimumAtDialogMinimumSize(bool withError, bool dark) => BooruComponentDispatcher.Run(async () =>
    {
        using TempDirectory fixture = new();
        File.WriteAllText(Path.Combine(fixture.Path, "LICENSE"), "Artistic License 2.0\nFixture license text.\n");
        File.WriteAllText(Path.Combine(fixture.Path, "THIRD-PARTY-NOTICES.md"), """
            | [Fixture component](https://example.invalid) | 1.0 | MIT | Fixture authors |

            ## Feather Icons — MIT
            MIT License

            THE SOFTWARE IS PROVIDED "AS IS".
            """);
        OfflineLegalCatalog catalog = OfflineLegalCatalog.Load(fixture.Path);
        Assert.Null(catalog.Error);

        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.SetLanguage("de");
        AboutWindow? window = null;
        try
        {
            window = new AboutWindow(null, loadLegal: () => Task.FromResult(catalog))
            {
                RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light
            };
            window.Show();
            window.FindControl<TabControl>("AboutTabs")!.SelectedIndex = 2;
            if (withError)
                window.FindControl<SelectableTextBlock>("LinkErrorText")!.Text = "Retained error for the minimum-size About layout";

            window.PlatformImpl!.Resize(new Size(480, 400), WindowResizeReason.User);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            ListBox list = window.FindControl<ListBox>("LicenseList")!;
            TextBox fullText = window.FindControl<TextBox>("LicenseFullText")!;
            ScrollViewer scroll = window.FindControl<ScrollViewer>("LicenseTabScrollViewer")!;
            Assert.True(list.Bounds.Height >= 96, $"LicenseList collapsed to {list.Bounds.Height} dip.");
            Assert.True(fullText.Bounds.Height >= 120, $"LicenseFullText collapsed to {fullText.Bounds.Height} dip.");
            var entry = Assert.IsType<OfflineLegalCatalog.Entry>(list.SelectedItem);
            Assert.Contains('\n', entry.FullText);
            fullText.SelectAll();
            Assert.Equal(entry.FullText, fullText.SelectedText);
            Assert.Equal(1, Grid.GetRow(window.FindControl<Grid>("LicenseDetail")!));
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height, "The minimum-size license tab must remain scrollable.");
            if (withError)
                Assert.True(window.FindControl<Border>("DialogFrameErrorStrip")!.IsVisible);
        }
        finally { window?.Close(); }
    });

    [Fact]
    public void LicenseSearchPlaceholderStaysCompactInAllTwelveLanguages()
    {
        string[] languages = new[] { "en", "de" }.Concat(Texts.BundledPackCodes()).ToArray();
        Assert.Equal(12, languages.Length);
        foreach (string language in languages)
        {
            Texts.SetLanguage(language);
            string? placeholder = Texts.Own("about.licenseSearch");
            Assert.False(string.IsNullOrWhiteSpace(placeholder), $"Missing about.licenseSearch in {language}.");
            Assert.InRange(placeholder!.Length, 1, 42);
        }
    }

    private static Thickness Inset(Window window, string key)
    {
        Assert.True(Avalonia.Application.Current!.TryGetResource(key, window.ActualThemeVariant, out object? value));
        return Assert.IsType<Thickness>(value);
    }
}

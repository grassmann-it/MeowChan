using MeowChan.Desktop;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using Ursa.Controls;

namespace MeowChan.DesktopTests;

/// <summary>
/// UIX-11 (design direction "Ein Seitenkopf-Muster"): Archive, Media, Plugins and Status share one head row: title (18/24 SemiBold), one
/// primary action and an overflow. The pure layout rules (inline overflow before stacking, the configurable title room with default,
/// minimum and maximum) and the page wiring are checked without a running application, like <see cref="PageHeaderContractTests"/>.
/// </summary>
[Collection("Avalonia global state")]
public sealed class PageHeaderToolbarTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>An overflow-capable bar: it needs <see cref="MinimumInline"/> dip (primary action plus More) and shows what it is given.</summary>
    private sealed class FakeOverflowBar : Border, IPageHeaderOverflowActions
    {
        internal double MinimumInline { get; init; } = 120;
        internal double NaturalWidth { get; init; } = 520;

        public double MeasureMinimumInlineWidth() => MinimumInline;

        protected override Size MeasureOverride(Size availableSize) =>
            new(Math.Min(NaturalWidth, double.IsInfinity(availableSize.Width) ? NaturalWidth : availableSize.Width), 32);
    }

    private static Border Box(double width, double height = 24) => new() { Width = width, Height = height, HorizontalAlignment = HorizontalAlignment.Left };

    private static PageHeader Header(out FakeOverflowBar bar, bool inline = true)
    {
        PageHeader header = new() { InlineOverflow = inline };
        Border title = Box(180, 28);
        bar = new FakeOverflowBar();
        PageHeader.SetRole(bar, PageHeaderRole.Actions);
        header.Children.Add(title);
        header.Children.Add(bar);
        return header;
    }

    private static void Layout(PageHeader header, double width)
    {
        header.Measure(new Size(width, double.PositiveInfinity));
        header.Arrange(new Rect(0, 0, width, header.DesiredSize.Height));
    }

    [Fact]
    public void TheTitleRoomHasDefaultMinimumAndMaximumAndClamps()
    {
        Assert.Equal(PageHeader.DefaultTitleMinWidth, Config.PageHeaderTitleMinWidthDefault);
        Assert.Equal(PageHeader.MinimumTitleMinWidth, Config.PageHeaderTitleMinWidthMinimum);
        Assert.Equal(PageHeader.MaximumTitleMinWidth, Config.PageHeaderTitleMinWidthMaximum);
        Assert.Equal(Config.PageHeaderTitleMinWidthDefault, new Config().PageHeaderTitleMinWidth);
        Assert.Equal(PageHeader.MinimumTitleMinWidth, PageHeader.ClampTitleMinWidth(0));
        Assert.Equal(PageHeader.MinimumTitleMinWidth, PageHeader.ClampTitleMinWidth(-50));
        Assert.Equal(PageHeader.MaximumTitleMinWidth, PageHeader.ClampTitleMinWidth(5000));
        Assert.Equal(300, PageHeader.ClampTitleMinWidth(300));
        Assert.Equal(PageHeader.DefaultTitleMinWidth, PageHeader.ClampTitleMinWidth(double.NaN));
        Assert.Equal(PageHeader.DefaultTitleMinWidth, PageHeader.ClampTitleMinWidth(double.PositiveInfinity));
    }

    [Fact]
    public void InlineOverflowKeepsTheBarBesideTheTitleWhereTheFullBarWouldStack()
    {
        // Natural bar 520 + title 180 + gap 12 needs 712; the title room is 180 (its natural width), so the minimum bar (120) fits down to ~312.
        PageHeader plain = Header(out _, inline: false);
        Layout(plain, 600);
        Assert.True(plain.IsStacked, "without inline overflow the full 520 dip bar stacks under the title");

        PageHeader inline = Header(out FakeOverflowBar bar, inline: true);
        Layout(inline, 600);
        Assert.False(inline.IsStacked);
        Assert.Equal(0, Grid.GetRow(bar));
        Assert.True(bar.Bounds.Width >= 120 - 0.5, $"the bar keeps its minimum, got {bar.Bounds.Width}");
        Assert.True(bar.Bounds.Right <= 600 + 0.5);
        Assert.True(bar.Bounds.Left >= inline.Children[0].Bounds.Right - 0.5, "the bar never overlaps the title");
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void TheRealArchiveHeaderKeepsRefreshInlineUntilTheWorkViewMovesIt(string language) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        ArchivePage? page = null;
        Window? window = null;
        try
        {
            Texts.SetLanguage(language);
            page = new ArchivePage(_ => Task.FromResult<ArchiveReader>(null!), (_, _) => Task.CompletedTask, _ => { })
            {
                IsAvailable = true,
                ArchiveColumnModePreference = WorkViewSetting.AdvancedName
            };
            window = new Window { Width = 1400, Height = 800, Content = page };
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            Layout();

            PageHeader header = Assert.IsType<PageHeader>(page.FindControl<Control>("ArchivePageHeader"));
            ActionToolBar bar = Assert.IsType<ActionToolBar>(page.FindControl<Control>("ArchiveHeaderActions"));
            Button refresh = Assert.IsType<Button>(page.FindControl<Control>("RefreshArchiveButton"));
            Button secondary = Assert.IsType<Button>(page.FindControl<Control>("ArchiveTransferPreview"));
            StackPanel title = Assert.Single(header.Children.OfType<StackPanel>(), panel => panel.Classes.Contains("workspace-page-header"));
            double minimum = bar.MeasureMinimumInlineWidth();
            double insets = page.Bounds.Width - header.Bounds.Width;
            // Leave enough room for the natural title and the measured primary+More slot, plus one secondary action.
            // The old planner spent that extra slot on the earlier action and pushed the last primary into More.
            double width = insets + title.DesiredSize.Width + PageHeader.DefaultSpacing + minimum + secondary.DesiredSize.Width - 0.5;
            BooruReviewTestPlatform.Resize(window, width);
            Layout();
            Layout();

            Assert.False(header.IsStacked);
            Assert.True(bar.More!.IsVisible);
            Assert.Contains(refresh, bar.DirectHost!.Children);
            Assert.DoesNotContain(refresh, bar.OverflowHost!.Children);
            Assert.True(refresh.Bounds.Width > 0 && refresh.Bounds.Height > 0);
            Assert.True(refresh.Bounds.Left >= header.Bounds.Left - 0.5 && refresh.Bounds.Right <= header.Bounds.Right + 0.5);

            page.ArchiveColumnModePreference = WorkViewSetting.SimpleName;
            Layout();
            Assert.Contains(refresh, bar.OverflowHost.Children);
        }
        finally
        {
            window?.Close();
            page?.EndLifetime();
            Texts.SetLanguage(previousLanguage);
        }

        void Layout()
        {
            Window target = window!;
            target.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            target.UpdateLayout();
        }
    });

    [Fact]
    public void WhenEvenTheMinimumBarDoesNotFitTheHeaderStacksAsBefore()
    {
        PageHeader header = Header(out FakeOverflowBar bar);
        Layout(header, 250);
        Assert.True(header.IsStacked);
        Assert.Equal(2, Grid.GetRow(bar));
        Assert.Equal(HorizontalAlignment.Left, bar.HorizontalAlignment);
    }

    [Fact]
    public void TheConfiguredTitleRoomMovesTheStackingThresholdWithinItsBounds()
    {
        try
        {
            Border title = Box(400, 28); // longer than every allowed room, so the room is the limit
            PageHeader narrowRoom = new() { InlineOverflow = true };
            FakeOverflowBar bar = new() { MinimumInline = 120 };
            PageHeader.SetRole(bar, PageHeaderRole.Actions);
            narrowRoom.Children.Add(title);
            narrowRoom.Children.Add(bar);

            PageHeader.Configure(PageHeader.MinimumTitleMinWidth); // 160 + 120 + 12 = 292
            Layout(narrowRoom, 300);
            Assert.False(narrowRoom.IsStacked);

            PageHeader.Configure(PageHeader.MaximumTitleMinWidth); // 480 + 120 + 12 = 612
            Layout(narrowRoom, 600);
            Assert.True(narrowRoom.IsStacked);
            Layout(narrowRoom, 620);
            Assert.False(narrowRoom.IsStacked);

            PageHeader.Configure(99999); // clamped to the maximum
            Layout(narrowRoom, 600);
            Assert.True(narrowRoom.IsStacked);

            // A header with its own TitleMinWidth (the tagging stamp editor) ignores the setting.
            PageHeader own = new() { InlineOverflow = true, TitleMinWidth = 160 };
            own.Children.Add(Box(400, 28));
            FakeOverflowBar ownBar = new() { MinimumInline = 120 };
            PageHeader.SetRole(ownBar, PageHeaderRole.Actions);
            own.Children.Add(ownBar);
            Layout(own, 300);
            Assert.False(own.IsStacked);
        }
        finally
        {
            PageHeader.Configure(PageHeader.DefaultTitleMinWidth);
        }
    }

    [Theory]
    [InlineData("Desktop/Views/Archive/ArchivePage.axaml", "ArchivePageHeader")]
    [InlineData("Desktop/Views/Plugins/PluginsPage.axaml", "PluginsPageHeader")]
    [InlineData("Desktop/Views/Status/StatusPage.axaml", "StatusPageHeader")]
    public void ArchivePluginsAndStatusUseTheToolbarHeaderPattern(string file, string name)
    {
        XElement header = Assert.Single(XDocument.Load(Root(file)).Descendants(), e => (string?)e.Attribute(X + "Name") == name);
        Assert.Contains(PageHeader.ToolbarHeaderClass, ((string?)header.Attribute("Classes") ?? "").Split(' '));
        Assert.Equal("True", (string?)header.Attribute("InlineOverflow"));
    }

    [Fact]
    public void ArchiveAndPluginsNameExactlyOnePrimaryActionAtATime()
    {
        XElement archive = Assert.Single(XDocument.Load(Root("Desktop/Views/Archive/ArchivePage.axaml")).Descendants(),
            e => (string?)e.Attribute(X + "Name") == "ArchiveHeaderActions");
        XElement[] primary = archive.Elements().Where(e => ((string?)e.Attribute("Classes") ?? "").Split(' ').Contains("primary")).ToArray();
        Assert.Equal("RefreshArchiveButton", (string?)Assert.Single(primary).Attribute(X + "Name"));

        string plugins = File.ReadAllText(Root("Desktop/Views/Plugins/PluginsPage.Actions.cs"));
        Assert.Contains("selectCandidate.IsVisible = view.CandidateChoiceRequired && !view.NeedsRepairReview && !view.HasAutomaticSdkTransition", plugins);
        Assert.Contains("sdkTransition.IsVisible = view.HasAutomaticSdkTransition && !view.NeedsRepairReview;", plugins);
        Assert.Contains("reviewRepair.IsVisible = view.NeedsRepairReview;", plugins);
        Assert.Contains("""bool saveIsPrimary = C<Border>("PluginDraftFooter").IsVisible && C<Button>("PluginSave").Classes.Contains("primary");""", plugins);
        foreach (string action in new[] { "selectCandidate", "sdkTransition", "reviewRepair" })
            Assert.Contains($"""{action}.Classes.Set("primary", !saveIsPrimary && {action}.IsEnabled);""", plugins);
        Assert.Contains("""C<Button>("PluginEnabled").Classes.Set("primary", !saveIsPrimary && !C<WrapPanel>("PluginStatusActions").IsVisible""", plugins);
        Assert.Contains("IPageHeaderOverflowActions", File.ReadAllText(Root("Desktop/Views/Plugins/PluginHeaderActions.cs")));
        Assert.Contains("IPageHeaderOverflowActions", File.ReadAllText(Root("Desktop/ActionToolBar.cs")));
    }

    [Fact]
    public void TheMediaTitleRowUsesTheSharedPageHeaderAndOnePageMenu() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaPage page = new(_ => throw new InvalidOperationException("The header does not need archive data."));
        try
        {
            page.AttachManagedImages(() => Task.CompletedTask,
                (_, _, _) => throw new InvalidOperationException("This test only inspects the header."));
            page.AttachMediaTrash(() => Task.CompletedTask, (_, _, _) => Task.CompletedTask);
            page.IsAvailable = true;
            PageHeader header = Assert.IsType<PageHeader>(page.FindControl<Control>("MediaTitleBar"));
            Assert.Contains(PageHeader.ToolbarHeaderClass, header.Classes);
            StackPanel title = Assert.Single(header.Children.OfType<StackPanel>(), panel => panel.Classes.Contains("workspace-page-header"));
            Assert.Equal(PageHeaderRole.Title, PageHeader.GetRole(title));
            Assert.Contains(title.Children.OfType<TextBlock>(), text => text.Text == Texts.T("media.title"));
            Assert.Contains(title.Children.OfType<TextBlock>(), text => text.Text == Texts.T("media.subtitle"));

            StackPanel actions = Assert.IsType<StackPanel>(page.FindControl<Control>("MediaHeaderActions"));
            Assert.Equal(PageHeaderRole.Actions, PageHeader.GetRole(actions));
            Assert.Equal("MediaMore", Assert.Single(actions.Children.Where(control => control.IsVisible)).Name);
            Button managed = page.FindControl<Button>("MediaManagedImages")!;
            Assert.Contains(managed, actions.Children);
            Assert.False(managed.IsVisible);
            Assert.Contains("media.toolbar.managed-images", page.HeaderMoreIds);
            Button trash = page.FindControl<Button>("OpenMediaTrash")!;
            Assert.Contains(trash, actions.Children);
            Assert.False(trash.IsVisible);
            Assert.Equal(Texts.T("legacyTrash.title"), trash.Content);
            Assert.Contains("media.toolbar.trash", page.HeaderMoreIds);
        }
        finally { page.EndLifetime(); }
    });

    [Fact]
    public void TheStatusStripIsAnAsideRatherThanTheHeaderAction() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        StatusPage page = new();
        try
        {
            PageHeader header = Assert.IsType<PageHeader>(page.FindControl<Control>("StatusPageHeader"));
            TextBlock strip = Assert.IsType<TextBlock>(page.FindControl<Control>("StatusStrip"));
            Assert.Equal(PageHeaderRole.Aside, PageHeader.GetRole(strip));
        }
        finally { page.EndLifetime(); }
    });

    [Fact]
    public void TheTitleRoomSettingIsInEveryLanguagePackAndReachesTheSettingsAndTheSession()
    {
        foreach (string code in Texts.BundledPackCodes())
        {
            using Stream stream = Texts.OpenBundledPack(code);
            using JsonDocument pack = JsonDocument.Parse(stream);
            JsonElement strings = pack.RootElement.GetProperty("strings");
            foreach ((string key, string english, string german) in PageHeaderCatalog.Entries)
            {
                Assert.True(strings.TryGetProperty(key, out JsonElement value), $"{code} lacks {key}");
                string translated = value.GetString() ?? string.Empty;
                Assert.False(string.IsNullOrWhiteSpace(translated));
                Assert.False(string.IsNullOrWhiteSpace(english) || string.IsNullOrWhiteSpace(german));
                Assert.NotEqual(english, translated);
                foreach (string placeholder in new[] { "{0}", "{1}", "{2}" })
                    if (english.Contains(placeholder, StringComparison.Ordinal)) Assert.Contains(placeholder, translated);
            }
        }
        Assert.Contains("PageHeaderTitleMinWidth", File.ReadAllText(Root("Desktop/Settings/SettingsTransfer.cs")));
        Assert.Contains("PageHeader.Configure(Config.PageHeaderTitleMinWidth)", File.ReadAllText(Root("Desktop/DesktopSessionHost.Favorites.cs")));
        Assert.Contains("Config.PageHeaderTitleMinWidthDefault", File.ReadAllText(Root("Desktop/Views/Settings/SettingsEditor.Limits.cs")));
    }

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}

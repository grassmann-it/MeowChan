using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Archive;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;
using MeowChan.Desktop;
using MeowChan.Desktop.Legal;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Updates;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopSmoke;

internal static class R08dPresentationChecks
{
    internal static async Task RunAsync(MainWindow window)
    {
        await CheckSettingsAndAboutAsync(window);
        await CheckArchivePresentationAsync(window);
    }

    private static async Task CheckSettingsAndAboutAsync(MainWindow window)
    {
        Click(window.FindControl<MenuItem>("SettingsMenuItem")!);
        await Program.WaitUntilAsync(() => window.SettingsPageVisible);
        SettingsEditor settings = window.SettingsEditor;
        await SettingsSectionChecks.OpenAsync(settings, "settings.reading-media");
        ComboBox font = settings.FindControl<ComboBox>("ReadingFontSizeInput")!;
        Require(font.IsEnabled && font.SelectedItem != null && font.ItemCount >= 3,
            "The reading font size setting is unavailable in the real settings page.");
        font.BringIntoView();
        await Program.WaitUntilAsync(() => font.IsEffectivelyVisible && font.Bounds.Width > 0);
        Program.CaptureWindow(window, "smoke-r08d-settings-font.png");

        await SettingsSectionChecks.OpenAsync(settings, "settings.behavior");
        Button aboutButton = settings.FindControl<Button>("AboutSettingsButton")!;
        string aboutLabel = Texts.T("r08d.settings.about");
        Require(aboutButton.Content is IconLabel { Icon: not null } content && content.Text == aboutLabel
            && Avalonia.Automation.AutomationProperties.GetName(aboutButton) == aboutLabel,
            "Settings About lost its icon, translated label, or accessibility name.");
        aboutButton.BringIntoView();
        await Program.WaitUntilAsync(() => aboutButton.IsEffectivelyVisible && aboutButton.Bounds.Width > 0);
        Click(aboutButton);
        await Program.WaitUntilAsync(() => window.OwnedWindows.OfType<AboutWindow>().Any(about => about.IsVisible));
        AboutWindow about = window.OwnedWindows.OfType<AboutWindow>().Single();
        try
        {
            TabControl tabs = about.FindControl<TabControl>("AboutTabs")!;
            TabItem overview = about.FindControl<TabItem>("AboutTab")!;
            TabItem credits = about.FindControl<TabItem>("CreditsTab")!;
            TabItem licenses = about.FindControl<TabItem>("LicensesTab")!;
            TabItem whatsNew = about.FindControl<TabItem>("WhatsNewTab")!;
            Require(tabs.Items.SequenceEqual(new[] { overview, credits, licenses, whatsNew }) && tabs.SelectedItem == overview,
                "About did not open on the overview with About, Credits, Licenses and What's new in order.");

            string version = typeof(AboutWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
                .InformationalVersion.Split('+', 2)[0];
            SelectableTextBlock versionText = about.FindControl<SelectableTextBlock>("VersionText")!;
            await Program.WaitUntilAsync(() => versionText.IsEffectivelyVisible && versionText.Bounds.Height > 0);
            var install = InstallChannelDetector.Current;
            string identity = install.Channel == InstallChannel.None
                ? $"{version} · {install.Origin} · {install.Commit}"
                : $"{version} · {install.Channel} · {install.Origin} · {install.Commit}";
            Require(versionText.Text == Texts.T("shell.version", identity),
                $"About displayed '{versionText.Text}', expected the installed identity '{identity}'.");
            Program.CaptureWindow(about, "smoke-r08d-about-overview.png");

            tabs.SelectedItem = credits;
            await Program.WaitUntilAsync(() => about.FindControl<TextBlock>("VideoCreditsText")!.IsEffectivelyVisible);
            Require(about.FindControl<TextBlock>("IconsText")!.Text?.Contains("Cole Bemis") == true,
                "Credits omitted the named Feather author.");
            Program.CaptureWindow(about, "smoke-r08d-about-credits.png");

            tabs.SelectedItem = licenses;
            TextBox search = about.FindControl<TextBox>("LicenseSearchBox")!;
            await Program.WaitUntilAsync(() => search.IsEffectivelyVisible);
            search.Text = "Cole Bemis";
            ListBox list = about.FindControl<ListBox>("LicenseList")!;
            await Program.WaitUntilAsync(() => list.Items.OfType<OfflineLegalCatalog.Entry>()
                .Any(entry => entry.Name == "Feather Icons"));
            list.SelectedItem = list.Items.OfType<OfflineLegalCatalog.Entry>().Single(entry => entry.Name == "Feather Icons");
            Require(about.FindControl<TextBox>("LicenseFullText")!.Text?.Contains("THE SOFTWARE IS PROVIDED") == true
                && about.FindControl<SelectableTextBlock>("LicenseMetadataText")!.Text?.Contains("v4.29.2") == true,
                "Offline Feather search did not expose its complete local MIT text and revision.");
            Program.CaptureWindow(about, "smoke-r08d-about-licenses.png");

            IReadOnlyList<AboutReleaseNoteSection>? expectedNotes = AboutReleaseNotes.ReadBundled(version);
            Require(expectedNotes is { Count: > 0 }, $"No bundled release notes for installed version {version}.");
            await Program.WaitUntilAsync(() => whatsNew.IsEffectivelyVisible && whatsNew.Bounds.Width > 0);
            Require(Equals(whatsNew.Header, Texts.T("about.tab.whatsNew")), "About did not label the What's new tab.");
            tabs.SelectedItem = whatsNew;
            StackPanel sections = about.FindControl<StackPanel>("WhatsNewSections")!;
            // The window builds the cards asynchronously, yielding after every eight entries.
            await Program.WaitUntilAsync(() => TopLevel.GetTopLevel(sections) == about && sections.IsEffectivelyVisible
                && sections.Bounds.Width > 0 && sections.Bounds.Height > 0 && sections.Children.Count == expectedNotes!.Count,
                () => $"What's new for {version} loaded {sections.Children.Count} of {expectedNotes!.Count} sections.");
            bool sawBold = false;
            static string Rendered(TextBlock paragraph) => string.Concat(paragraph.Inlines!.Select(inline => inline switch
            {
                Run run => run.Text,
                InlineUIContainer { Child: HyperlinkButton { Content: TextBlock label } } => label.Text,
                _ => throw new InvalidOperationException("Unexpected release note inline.")
            }));
            static string Plain(IReadOnlyList<AboutReleaseNoteSpan> spans) => string.Concat(spans.Select(span => span.Text));
            foreach (var (section, card) in expectedNotes!.Zip(sections.Children.Cast<Border>()))
            {
                Panel rows = (Panel)((StackPanel)card.Child!).Children[^1];
                Require(card.Classes.Contains("dialog-section-card") && rows.Children.Count == section.Entries.Count,
                    $"What's new for {version} did not show all entries in {section.Heading}.");
                foreach (var (entry, row) in section.Entries.Zip(rows.Children.Cast<Border>()))
                {
                    var toggle = row.Child is StackPanel expandable ? (DisclosureButton)expandable.Children[0] : null;
                    Grid header = (Grid)(toggle?.Content ?? row.Child!);
                    StackPanel text = (StackPanel)header.Children[^1];
                    Require(text.Children.Count == (entry.Title != null ? 1 : 0) + (entry.Summary.Count > 0 ? 1 : 0)
                        && (entry.Title == null || ((TextBlock)text.Children[0]).Text == entry.Title),
                        $"What's new for {version} changed the entry title or summary count in {section.Heading}.");
                    if (entry.Summary.Count > 0)
                    {
                        var summary = (TextBlock)text.Children[^1];
                        string bullet = entry.IsListItem && entry.Title == null ? "• " : "";
                        Require(Rendered(summary) == bullet + Plain(entry.Summary), $"Missing summary for {entry.Title}.");
                        sawBold |= summary.Inlines!.OfType<Run>().Any(run => run.FontWeight == FontWeight.SemiBold);
                    }
                    Require((toggle != null) == (entry.Details.Count > 0), $"Wrong disclosure for {entry.Title}.");
                    if (toggle == null) continue;
                    Border details = (Border)((StackPanel)row.Child!).Children[1];
                    Require(toggle.IsChecked == false && !details.IsVisible, $"Details started open for {entry.Title}.");
                    toggle.IsChecked = true;
                    Require(details.IsVisible && details.Child is StackPanel paragraphs
                        && paragraphs.Children.Cast<TextBlock>().Select(Rendered).SequenceEqual(entry.Details.Select(Plain)),
                        $"What's new omitted part of the details for {entry.Title}.");
                    toggle.IsChecked = false;
                }
            }
            Require(sawBold, $"What's new did not render formatted Markdown spans for {version}.");
            about.UpdateLayout();
            Program.CaptureWindow(about, "smoke-r08d-about-whats-new.png");
            Console.WriteLine($"SMOKE About: four tabs and bundled release notes visible for installed version {version}.");
        }
        finally { about.Close(); }
        await Program.WaitUntilAsync(() => !about.IsVisible);
        Click(window.FindControl<Button>("DownloadsNavigationButton")!);
        await Program.WaitUntilAsync(() => !window.SettingsPageVisible);
    }

    private static async Task CheckArchivePresentationAsync(MainWindow window)
    {
        string profile = Path.Combine(Path.GetTempPath(), "meowchan-r08d-presentation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        ResourceId id = new("4chan", "g", "808");
        double originalWidth = window.Width;
        double originalHeight = window.Height;
        WindowState originalState = window.WindowState;
        try
        {
            using (ProfileLease lease = ProfileLease.Acquire(profile))
            await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease))
                await catalog.CaptureAsync(new CapturedThreadSnapshot(id,
                    "https://boards.4chan.org/g/thread/808", "Offline presentation fixture",
                    ThreadSourceState.Archived, DateTimeOffset.UtcNow, profile,
                    new[] { new CapturedPost("808", 0, PostFieldPresence.All, Html: "<p>Offline reader fixture</p>") }));

            SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Archive);
            ContentControl host = window.FindControl<ContentControl>("ArchivePageHost")!;
            await Program.WaitUntilAsync(() => host.IsEffectivelyVisible);
            object? retained = host.Content;
            ArchivePage fixture = new(token => ArchiveReader.OpenAsync(profile, token), (_, _) => Task.CompletedTask, _ => { });
            host.Content = fixture;
            try
            {
                window.WindowState = WindowState.Normal;
                await Program.WaitUntilAsync(() => window.WindowState == WindowState.Normal);
                Size desired = new(1360, 820);
                Size client = window.Bounds.Size;
                Size frame = window.FrameSize ?? client;
                Avalonia.Platform.Screen screen = window.Screens.ScreenFromWindow(window)
                    ?? throw new InvalidOperationException("The archive fixture has no native screen.");
                // Hosted macOS desktops can be shorter than the intended wide
                // viewport. Request a real client size that fits this desktop,
                // reserving measured native frame insets; keep the size assertion
                // exact rather than accepting an OS-clamped 820-DIP request.
                WindowStartupFit wide = WindowStartupGeometry.Fit(desired,
                    new Size(desired.Width + Math.Max(0, frame.Width - client.Width),
                        desired.Height + Math.Max(0, frame.Height - client.Height)),
                    new Size(window.MinWidth, window.MinHeight), screen.WorkingArea,
                    window.RenderScaling, window.Position, WindowStartupGeometry.NormalFrameInsetPixels);
                window.Width = wide.Client.Width;
                window.Height = wide.Client.Height;
                window.Position = wide.Position;
                await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(window,
                    wide.Client.Width, wide.Client.Height));
                fixture.IsAvailable = true;
                await fixture.ActivateAsync();
                ListBox threads = fixture.FindControl<ListBox>("ArchiveThreads")!;
                await Program.WaitUntilAsync(() => !fixture.IsBusy && threads.ItemCount == 1);
                ItemsControl menu = SmokeActionClick.OpenArchiveMenu(fixture);
                MenuItem list = SmokeActionClick.ArchiveViewChoice(fixture, "List");
                MenuItem table = SmokeActionClick.ArchiveViewChoice(fixture, "Table");
                MenuItem favorites = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "favorites.open"));
                await Program.WaitUntilAsync(() => favorites.IsEffectivelyVisible && favorites.IsEffectivelyEnabled
                    && favorites.Bounds.Width > 0 && favorites.Bounds.Height > 0);
                Require(favorites.Focus(NavigationMethod.Tab), "The archive favorites entry could not receive real focus.");
                await Program.WaitUntilAsync(() => favorites.IsFocused);
                Require(threads.IsEffectivelyVisible && list.IsChecked && !table.IsChecked,
                    "The initial list layout did not match the page menu.");
                favorites.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                await Program.WaitUntilAsync(() => !SmokeActionClick.IsOpen(menu));
                Program.CaptureWindow(window, "smoke-r08d-archive-list.png");
                SmokeActionClick.SetArchiveView(fixture, "Table");
                await Program.WaitUntilAsync(() => fixture.FindControl<DataGrid>("ArchiveThreadTable")!.IsEffectivelyVisible);
                Program.CaptureWindow(window, "smoke-r08d-archive-table.png");
                SmokeActionClick.SetArchiveView(fixture, "List");
                await Program.WaitUntilAsync(() => threads.IsEffectivelyVisible);
                threads.SelectedIndex = 0;
                Button read = fixture.FindControl<Button>("ArchiveReadPosts")!;
                await Program.WaitUntilAsync(() => read.IsEffectivelyEnabled);
                Click(read);
                await Program.WaitUntilAsync(() => fixture.CurrentThread?.Summary.Id == id);
                Button full = fixture.FindControl<Button>("ArchiveReaderFullscreen")!;
                ActionToolBar readerBar = fixture.FindControl<ActionToolBar>("ReaderToolbar")!;
                await Program.WaitUntilAsync(() => { window.UpdateLayout(); return full.IsAttachedToVisualTree() && full.Bounds.Width > 0; },
                    () => "Full screen is missing from the reader bar.");
                Require(full.IsEnabled && FitsWindow(window, full) && readerBar.DirectHost?.Children.Contains(full) == true
                    && Math.Abs(full.Bounds.Width - full.Bounds.Height) <= 0.5
                    && full.Content is Border { OpacityMask: ImageBrush }
                    && !string.IsNullOrWhiteSpace(Avalonia.Automation.AutomationProperties.GetName(full)),
                    "The reader's inline OS full-screen icon or its accessible name is missing.");
                await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(window,
                    wide.Client.Width, wide.Client.Height));
                Button back = fixture.FindControl<Button>("ArchiveBackButton")!;
                Require(FitsWindowOrNoOverflow(window, readerBar) && (!back.IsVisible || FitsWindow(window, back)),
                    "The reader's native full-screen or back action overflows the fitted wide viewport.");
                Console.WriteLine($"SMOKE archive native viewport: requested={wide.Client}; actual={window.Bounds.Size}; "
                    + $"workingArea={screen.WorkingArea}; scale={window.RenderScaling}; "
                    + $"readerLayout={(fixture.FindControl<GridSplitter>("ArchiveSplitter")!.IsEffectivelyVisible ? "split" : "narrow on this desktop")}.");
                Program.CaptureWindow(window, "smoke-r08d-reader-wide.png");

                window.Width = 760;
                window.Height = 500;
                await Program.WaitUntilAsync(() =>
                {
                    window.UpdateLayout();
                    return PresentationChecks.MatchesRequestedSize(window, 760, 500)
                        && FitsWindowOrNoOverflow(window, readerBar) && FitsWindow(window, back);
                }, () => $"Narrow reader: client {window.ClientSize}, toolbar {readerBar.Bounds}, "
                    + $"More {readerBar.More?.Bounds}, Back {back.Bounds} (visible {back.IsEffectivelyVisible}).");
                Program.CaptureWindow(window, "smoke-r08d-reader-narrow.png");
                Click(fixture.FindControl<Button>("ArchiveBackButton")!);
                await Program.WaitUntilAsync(() => threads.IsEffectivelyVisible);
                Program.CaptureWindow(window, "smoke-r08d-archive-narrow-list.png");
            }
            finally
            {
                fixture.EndLifetime(); host.Content = retained;
                window.Width = originalWidth;
                window.Height = originalHeight;
                window.WindowState = originalState;
            }
            Click(window.FindControl<Button>("DownloadsNavigationButton")!);
        }
        finally { Directory.Delete(profile, recursive: true); }
    }

    private static void Click(Button button) => SmokeActionClick.Execute(button);
    private static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    private static bool FitsWindowOrNoOverflow(Window window, ActionToolBar toolbar)
    {
        // ActionToolBar hides More when no action was reduced. On a wide reader the
        // fullscreen action is deliberately direct, so requiring the hidden toggle
        // to fit would assert a control that has no viewport contract. When More is
        // present, keep the strict physical viewport assertion.
        if (toolbar.More?.IsEffectivelyVisible != true)
            return toolbar.OverflowHost?.Children.Count == 0;
        return FitsWindow(window, toolbar.More);
    }

    private static bool FitsWindow(Window window, Control control)
    {
        Point? origin = control.TranslatePoint(default, window);
        return control.IsEffectivelyVisible && origin.HasValue && control.Bounds.Width > 0 && control.Bounds.Height > 0
            && origin.Value.X >= -1 && origin.Value.Y >= -1
            && origin.Value.X + control.Bounds.Width <= window.Bounds.Width + 1
            && origin.Value.Y + control.Bounds.Height <= window.Bounds.Height + 1;
    }
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

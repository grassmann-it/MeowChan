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
        Require(aboutButton.Content is StackPanel panel && panel.Children.Count == 2
            && panel.Children[0] is Control
            && panel.Children[1] is TextBlock label && label.Text == aboutLabel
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
            Require(versionText.Text == Texts.T("shell.version", InstallChannelDetector.Current.FormatVersion(version)),
                "About did not display the installed version identity.");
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

            string? expectedNotes = AboutReleaseNotes.ReadBundled(version);
            Require(!string.IsNullOrWhiteSpace(expectedNotes), $"No bundled release notes for installed version {version}.");
            await Program.WaitUntilAsync(() => whatsNew.IsEffectivelyVisible && whatsNew.Bounds.Width > 0);
            Require(Equals(whatsNew.Header, Texts.T("about.tab.whatsNew")), "About did not label the What's new tab.");
            tabs.SelectedItem = whatsNew;
            SelectableTextBlock notes = about.FindControl<SelectableTextBlock>("WhatsNewText")!;
            await Program.WaitUntilAsync(() => TopLevel.GetTopLevel(notes) == about && notes.IsEffectivelyVisible
                && notes.Bounds.Width > 0 && notes.Bounds.Height > 0);
            string? displayedNotes = notes.Inlines is { Count: > 0 } inlines
                ? string.Concat(inlines.OfType<Run>().Select(run => run.Text))
                : notes.Text;
            Require(displayedNotes == expectedNotes, $"What's new did not display the bundled release notes for {version}.");
            Require(notes.Inlines is { Count: > 0 } formatted && formatted.OfType<Run>().Any(run => run.FontWeight == FontWeight.SemiBold),
                $"What's new did not render formatted Markdown spans for {version}.");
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
                Button list = fixture.FindControl<Button>("ArchiveLayoutList")!;
                Button table = fixture.FindControl<Button>("ArchiveLayoutTable")!;
                Button favorites = fixture.FindControl<Button>("ArchiveFavoritesOverview")!;
                ActionToolBar actions = fixture.FindControl<ActionToolBar>("ArchiveResultActions")!;
                // Archive view toggle on the 8-dip rhythm: 8 below "Filters and sorting", 8 above the first card, one control size.
                if (actions.Margin.Top != 8 || fixture.FindControl<Grid>("ArchiveListPane")!.RowSpacing != 8
                    || list.MinHeight != 32 || table.MinHeight != 32 || list.Padding != table.Padding)
                    throw new InvalidOperationException("The archive view toggle is off the 8-dip rhythm: " + actions.Margin + " " + list.Padding + " " + table.Padding);
                bool ActionHit(Button button)
                {
                    TopLevel? root = TopLevel.GetTopLevel(button);
                    Point? center = root == null ? null : button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), root);
                    return root?.IsVisible == true && center.HasValue && root.InputHitTest(center.Value) is Visual hit
                        && hit.GetSelfAndVisualAncestors().Contains(button);
                }
                void TraceActions(string stage) => Console.WriteLine("SMOKE r08d archive actions: " + System.Text.Json.JsonSerializer.Serialize(new
                {
                    stage, columnMode = fixture.ArchiveColumnModePreference,
                    moreVisible = actions.More?.IsEffectivelyVisible, moreOpen = actions.More?.IsChecked,
                    entries = new[] { list, table, favorites }.Select(button => new
                    {
                        button.Name, inOverflow = actions.OverflowHost?.Children.Contains(button),
                        button.IsEffectivelyVisible, button.IsEffectivelyEnabled, bounds = button.Bounds.ToString(),
                        root = TopLevel.GetTopLevel(button)?.GetType().Name, hit = ActionHit(button),
                        focused = ReferenceEquals(TopLevel.GetTopLevel(button)?.FocusManager?.GetFocusedElement(), button),
                        ancestors = button.GetVisualAncestors().OfType<Control>().Select(control => new
                        { type = control.GetType().Name, control.Name, control.ClipToBounds, bounds = control.Bounds.ToString() }).ToArray()
                    }).ToArray()
                }));
                window.UpdateLayout();
                TraceActions("before favorites reveal");
                await Program.WaitUntilAsync(() =>
                {
                    // End-docked toolbar items can require a second native arrange pass after
                    // the hosted archive fixture is activated. Drive that pass while polling;
                    // otherwise a slow CI compositor can observe the old detached presentation
                    // for the whole wait even though no product state is wrong.
                    window.UpdateLayout();
                    return FitsWindow(window, list) && FitsWindow(window, table)
                        && ReferenceEquals(TopLevel.GetTopLevel(list), window)
                        && ReferenceEquals(TopLevel.GetTopLevel(table), window);
                }, () => $"list={list.Bounds}/{list.IsEffectivelyVisible}/{TopLevel.GetTopLevel(list)?.GetType().Name}; "
                    + $"table={table.Bounds}/{table.IsEffectivelyVisible}/{TopLevel.GetTopLevel(table)?.GetType().Name}; "
                    + $"overflow={actions.OverflowHost?.Children.Count}");
                Require(actions.OverflowHost?.Children.Contains(list) != true && actions.OverflowHost?.Children.Contains(table) != true,
                    "The archive layout choices were not direct toolbar actions.");
                bool favoritesOverflow = actions.OverflowHost?.Children.Contains(favorites) == true;
                if (favoritesOverflow)
                {
                    Require(actions.More?.IsEffectivelyVisible == true, "The archive favorites overflow is not reachable.");
                    actions.More!.IsChecked = true;
                }
                try
                {
                    await Program.WaitUntilAsync(() => favorites.IsEffectivelyVisible && favorites.IsEffectivelyEnabled
                        && favorites.Bounds.Width > 0 && favorites.Bounds.Height > 0 && ActionHit(favorites));
                    Require(favorites.Focus(NavigationMethod.Tab), "The archive favorites entry could not receive real focus.");
                    await Program.WaitUntilAsync(() => ReferenceEquals(TopLevel.GetTopLevel(favorites)?.FocusManager?.GetFocusedElement(), favorites));
                    TraceActions("favorites reachable and focused");
                    Require(threads.IsEffectivelyVisible && list.IsEffectivelyVisible && table.IsEffectivelyVisible
                        && favorites.IsEffectivelyVisible && favorites.Bounds.Width > 0,
                        "Archive layout choices or favorites entry were absent from the real page.");
                    if (favoritesOverflow)
                    {
                        var escape = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
                        favorites.RaiseEvent(escape);
                        Require(escape.Handled, "The actual favorites overflow did not handle Escape.");
                        await Program.WaitUntilAsync(() => actions.More!.IsChecked != true
                            && ReferenceEquals(window.FocusManager?.GetFocusedElement(), actions.More));
                    }
                }
                catch { TraceActions("favorites reveal failed"); throw; }
                finally { if (favoritesOverflow && actions.More != null) actions.More.IsChecked = false; }
                TraceActions("favorites inspection complete");
                Program.CaptureWindow(window, "smoke-r08d-archive-list.png");
                await Program.WaitUntilAsync(() => table.IsEffectivelyEnabled && FitsWindow(window, table) && ActionHit(table));
                Click(table);
                await Program.WaitUntilAsync(() => fixture.FindControl<DataGrid>("ArchiveThreadTable")!.IsEffectivelyVisible);
                Program.CaptureWindow(window, "smoke-r08d-archive-table.png");
                await Program.WaitUntilAsync(() => list.IsEffectivelyEnabled && FitsWindow(window, list) && ActionHit(list));
                Click(list);
                await Program.WaitUntilAsync(() => threads.IsEffectivelyVisible);
                threads.SelectedIndex = 0;
                Button read = fixture.FindControl<Button>("ArchiveReadPosts")!;
                await Program.WaitUntilAsync(() => read.IsEffectivelyEnabled);
                Click(read);
                await Program.WaitUntilAsync(() => fixture.CurrentThread?.Summary.Id == id);
                Button full = fixture.FindControl<Button>("ArchiveReaderFullscreen")!;
                ActionToolBar readerBar = fixture.FindControl<ActionToolBar>("ReaderToolbar")!;
                // Review 15.11.: full screen ends the reader bar while it fits and is the first action to move under More; the action
                // is checked where the user finds it, on the bar or in the opened More popup.
                bool fullUnderMore = readerBar.OverflowHost?.Children.Contains(full) == true;
                if (fullUnderMore) readerBar.More!.IsChecked = true;
                await Program.WaitUntilAsync(() => { window.UpdateLayout(); return full.IsAttachedToVisualTree() && full.Bounds.Width > 0; },
                    () => "Full screen is shown neither on the reader bar nor in the opened More popup.");
                Require(full.IsEnabled && full.Bounds.Width > 0
                    && full.Content is StackPanel fullPanel && fullPanel.Children.Count == 2
                    && fullPanel.Children[0] is Control
                    && fullPanel.Children[1] is TextBlock fullLabel && !string.IsNullOrWhiteSpace(fullLabel.Text)
                    && !string.IsNullOrWhiteSpace(Avalonia.Automation.AutomationProperties.GetName(full)),
                    "The reader's visible OS full-screen action is missing.");
                if (fullUnderMore) readerBar.More!.IsChecked = false;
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
                });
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

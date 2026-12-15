using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Testing;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopSmoke;

// Native host, production ArchivePage dialog and templates; managed actions, not OS keyboard input.
internal static class HtmlExportActionLayoutChecks
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(20);
    private static readonly (string Name, string Key)[] Actions =
    [
        ("ArchiveExportLegacyFind", "export.legacyFind"),
        ("ArchiveExportLegacyAssociate", "export.legacyAssociate"),
        ("ArchiveExportPrevious", "export.previous"),
        ("ArchiveExportAssociate", "export.associate")
    ];
    // Failed settlement must not abandon the lease or its page to GC.
    private static readonly List<object> RetainedOwnership = new();

    internal static async Task RunAsync(MainWindow owner)
    {
        Dispatcher.UIThread.VerifyAccess();
        Require(owner.IsVisible, "Visible native owner required.");
        string language = Texts.Language;
        string root = TemporaryWorkspacePaths.CreateDirectory("html-export-action-layout-");
        string profile = Path.Combine(root, "profile");
        string exports = Path.Combine(root, "exports");
        string media = Path.Combine(root, "synthetic-media");
        Directory.CreateDirectory(exports);
        Directory.CreateDirectory(media);
        ProfileLease? lease = null;
        ArchivePage? page = null;
        Window? host = null;
        Task? pendingOpen = null;
        Exception? failure = null;
        Console.WriteLine("SMOKE HTML action layout fixture: " + root);
        try
        {
            lease = ProfileLease.Acquire(profile);
            ResourceId first = new("html-action-layout", "local", "101");
            ResourceId second = new("html-action-layout", "local", "202");
            string legacyDestination = Directory.CreateDirectory(Path.Combine(exports, "ochan-legacy")).FullName;
            await File.WriteAllTextAsync(Path.Combine(legacyDestination, "index.html"), "<p>html-action-layout /local/ 101</p>");
            await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease))
                foreach (ResourceId id in new[] { first, second })
                    await catalog.CaptureAsync(new CapturedThreadSnapshot(id,
                        "https://offline.invalid/local/" + id.Thread, "Synthetic text-only layout fixture",
                        ThreadSourceState.Archived, DateTimeOffset.UtcNow, media,
                        [new CapturedPost(id.Thread!, 0, PostFieldPresence.All, Html: "<p>Local synthetic text only.</p>")]));
            ExportHistoryStore singleHistory = new(profile, lease);
            CollectionExportHistoryStore collectionHistory = new(profile, lease);
            string singleDestination = Path.Combine(exports, "prior-single");
            string collectionDestination = Path.Combine(exports, "prior-collection");
            // Supported exporters publish genuine identity-bearing markers. Await every writer
            // and history association before opening UI; no forged history JSON or visibility.
            await using (ArchiveReader reader = await ArchiveReader.OpenAsync(profile))
            {
                var single = await ArchiveHtmlExporter.ExportAsync(reader, first, singleDestination,
                    new ArchiveHtmlExportOptions(IncludeMedia: false));
                var singleEntry = await singleHistory.AssociateAsync(single.Directory, first);
                Require(single.Metadata != null && single.Metadata.Thread == first
                    && singleEntry.Thread == first && singleEntry.ExportId == single.Metadata.ExportId
                    && singleEntry.Generation == single.Metadata.Generation,
                    "Single history seed identity mismatch.");
                var group = await ArchiveCollectionHtmlExporter.ExportAsync(reader, [first, second], collectionDestination,
                    new ArchiveHtmlExportOptions(IncludeMedia: false));
                var groupEntry = await collectionHistory.AssociateAsync(group.Directory, [first, second]);
                Require(group.Metadata != null && groupEntry.Members.SequenceEqual(new[] { first, second })
                    && group.Metadata.Members.Select(member => member.Thread).SequenceEqual(new[] { first, second })
                    && groupEntry.ExportId == group.Metadata.ExportId && groupEntry.Generation == group.Metadata.Generation,
                    "Collection history seed member/marker identity mismatch.");
            }
            Require((await singleHistory.ListVerifiedAsync(first)).Single().Inspection != null,
                "Single prior export did not verify.");
            Require((await collectionHistory.ListVerifiedAsync([first, second])).Single().Inspection != null,
                "Collection prior export did not verify.");
            // No activation/load/media fetch; only the real local export-dialog opening paths.
            page = new ArchivePage(token => ArchiveReader.OpenAsync(profile, token),
                (_, _) => throw new InvalidOperationException("Unexpected settings mutation."),
                _ => throw new InvalidOperationException("External navigation forbidden."))
            {
                IsAvailable = true,
                LastExportDirectoryPreference = exports,
                ExportHistory = singleHistory,
                CollectionExportHistory = collectionHistory
            };
            host = new Window { Title = "HTML action layout — synthetic offline", Width = 640, Height = 800, Content = page };
            host.Show(owner);
            foreach (bool collection in new[] { false, true })
            {
                await ApplyFixtureLanguageAsync(page, "de");
                pendingOpen = collection ? page.OpenExportForThreadsAsync([first, second], null)
                    : page.OpenExportForThreadAsync(first, null);
                await pendingOpen.WaitAsync(Deadline);
                pendingOpen = null;
                Require(Need<Border>(page, "ArchiveExportDialog").IsVisible, "Production dialog did not open.");
                Need<CheckBox>(page, "ArchiveExportMedia").IsChecked = false;
                var sceneActions = collection ? Actions.Where(action => action.Name is
                    "ArchiveExportPrevious" or "ArchiveExportAssociate").ToArray() : Actions;
                string priorDestination = collection ? collectionDestination : singleDestination;
                Need<Expander>(page, "ArchiveExportMoreOptions").IsExpanded = true;
                Expander legacy = Need<Expander>(page, "ArchiveExportLegacySection");
                Require(!legacy.IsExpanded && !Need<ComboBox>(page, "ArchiveExportLegacy").IsVisible,
                    "Legacy choices were visible before a candidate search.");
                if (!collection)
                {
                    legacy.IsExpanded = true;
                    SmokeActionClick.Execute(Need<Button>(page, "ArchiveExportLegacyFind"));
                    await Program.WaitUntilAsync(() => Need<ComboBox>(page, "ArchiveExportLegacy").SelectedItem as string == legacyDestination);
                }
                await SettleAsync(host);
                CheckVisibleHeader(page, collection, "de");
                CheckScene(page, collection, priorDestination);
                var labels = sceneActions.ToDictionary(action => action.Name, action =>
                    Need<Button>(page, action.Name).Content as TextBlock
                    ?? throw new InvalidOperationException(action.Name + ": production TextBlock missing."));
                foreach (double width in new[] { 640d, 480d })
                {
                    host.Width = width;
                    await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(host, width, 800));
                    await SettleAsync(host);
                    // Never silently measure a wider/clamped host as the requested narrow scene.
                    Require(Math.Abs(host.ClientSize.Width - width) <= 1,
                        $"Native host did not support requested {width} DIP; actual {host.ClientSize.Width}. No layout PASS.");
                    foreach (string code in new[] { "es", "fr", "ru", "es" })
                    {
                        await ApplyFixtureLanguageAsync(page, code);
                        Require(Texts.Language == code && Texts.Warnings.Count == 0, "Bundled locale unavailable: " + code);
                        await SettleAsync(host);
                        CheckScene(page, collection, priorDestination);
                        foreach (var action in sceneActions)
                        {
                            Button button = Need<Button>(page, action.Name);
                            Require(ReferenceEquals(button.Content, labels[action.Name]), action.Name + ": language refresh replaced presenter.");
                            button.BringIntoView();
                            await SettleAsync(host);
                            Check(button, labels[action.Name], host, Texts.T(action.Key),
                                $"{(collection ? "collection" : "single")}/{width}/{code}/{action.Name}");
                        }
                    }
                }
                if (Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_XVFB") == "1")
                    await CheckSmallWebCopyAsync(page, host, collection);
                SmokeActionClick.Execute(Need<Button>(page, "ArchiveExportClose"));
                Require(!Need<Border>(page, "ArchiveExportDialog").IsVisible, "Dialog did not close.");
            }
        }
        catch (Exception error) { failure = error; }
        finally
        {
            try
            {
                page?.EndLifetime();
                if (pendingOpen != null) await pendingOpen.WaitAsync(Deadline);
                if (page != null)
                {
                    await page.ReaderLocalizationTask.WaitAsync(Deadline);
                    Require(!page.IsExportRunning, "Unexpected export writer still active; retain ownership.");
                }
                if (host != null) { host.Content = null; host.Close(); }
                lease?.Dispose();
                // Root owns filesystem cleanup. Retain only this synthetic fixture, never delete unrelated data.
            }
            catch (Exception cleanup)
            {
                RetainedOwnership.Add(new { root, page, host, lease, pendingOpen });
                failure = failure == null ? cleanup : new AggregateException(failure, cleanup);
            }
            Texts.SetLanguage(language);
            owner.Activate();
            Console.WriteLine("SMOKE HTML action layout retained synthetic fixture: " + root);
        }
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        Console.WriteLine("SMOKE HTML action layout PASS: single four actions/collection two history actions with legacy hidden, 640/480 DIP, ES/FR/RU; managed actions only.");
    }

    private static async Task ApplyFixtureLanguageAsync(ArchivePage page, string language)
    {
        // This page belongs to the fixture window. Mirror ApplySettingsAsync's readiness
        // changes around ApplyAppearance; the shell only updates its own ArchivePage.
        page.IsAvailable = false;
        try { Texts.SetLanguage(language); }
        finally { page.IsAvailable = true; }
        await page.ReaderLocalizationTask.WaitAsync(Deadline);
    }

    private static void CheckVisibleHeader(ArchivePage page, bool collection, string language)
    {
        bool german = language == "de";
        string format = german ? "HTML-Seite" : "HTML page";
        string scope = collection ? (german ? "Ausgewählte Threads (2)" : "Selected threads (2)")
            : (german ? "Dieser Thread" : "This thread");
        string scene = $"{language}/{(collection ? "collection" : "single")}";
        void CheckText(string name, string expected)
        {
            TextBlock label = Need<TextBlock>(page, name);
            Require(label.IsEffectivelyVisible && label.Bounds.Width > 0 && label.Bounds.Height > 0 && label.Text == expected,
                $"{scene}/{name}: expected visible '{expected}', got '{label.Text}'.");
        }

        CheckText("ArchiveExportFormatLabel", "Format");
        CheckText("ArchiveExportScopeLabel", german ? "Umfang" : "Scope");
        CheckText("ArchiveExportScopeFixed", scope);
        if (collection)
        {
            CheckText("ArchiveExportFormatFixed", format);
            CheckText("ArchiveExportScopeCompact", Texts.Count("export.collectionSelection", 2));
        }
        else
        {
            ComboBox box = Need<ComboBox>(page, "ArchiveExportFormat");
            Require(!box.IsDropDownOpen && box.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                label.IsEffectivelyVisible && label.Bounds.Width > 0 && label.Bounds.Height > 0 && label.Text == format),
                $"{scene}: the closed format selector did not show '{format}'.");
        }
        Require(page.CurrentExportFormat == ArchivePage.ExportFormat.Html && page.CurrentExportScope == ArchivePage.ExportScope.Selection,
            scene + ": the selected export format or scope changed.");
    }

    private static async Task CheckSmallWebCopyAsync(ArchivePage page, Window host, bool collection)
    {
        host.Width = 640;
        host.Height = 480;
        await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(host, 640, 480));
        Need<Expander>(page, "ArchiveExportMoreOptions").IsExpanded = false;
        Need<Expander>(page, "ArchiveExportLegacySection").IsExpanded = false;
        Button help = Need<Button>(page, "ArchiveExportWebCopy");
        CheckBox media = Need<CheckBox>(page, "ArchiveExportMedia");
        Button close = Need<Button>(page, "ArchiveExportClose");
        Button start = Need<Button>(page, "ArchiveExportStart");
        string? destination = Need<TextBox>(page, "ArchiveExportDestination").Text;
        ComboBox history = Need<ComboBox>(page, "ArchiveExportHistory");
        object? previousExport = history.SelectedItem;
        ThemeVariant? previousTheme = host.RequestedThemeVariant;
        using MediaNativeInput native = new(host);
        Exception? failure = null;
        try
        {
            foreach (string language in new[] { "de", "en" })
            {
                await ApplyFixtureLanguageAsync(page, language);
                foreach (ThemeVariant theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
                {
                    host.RequestedThemeVariant = theme;
                    help.BringIntoView();
                    await SettleAsync(host);
                    CheckVisibleHeader(page, collection, language);
                    Require(Need<TextBox>(page, "ArchiveExportDestination").Text == destination && media.IsChecked == false
                        && ReferenceEquals(history.SelectedItem, previousExport),
                        "Language refresh changed the destination, media option or selected export history.");
                    Control viewport = help.GetVisualAncestors().OfType<ScrollContentPresenter>().First();
                    Require(Fits(help, viewport) && help.Focus(NavigationMethod.Tab), "The web-copy help is outside the dialog body.");
                    await native.KeyAsync(MediaNativeInput.Space);
                    await SettleAsync(host);
                    Require(ToolTip.GetIsOpen(help) && ToolTip.GetTip(help) is ToolTip tip
                        && tip.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == Texts.T("export.webCopy")
                            && label.TextLayout.TextLines.Count > 1 && label.TextLayout.TextLines.All(line => !line.HasCollapsed)
                            && Fits(label, tip)), "The complete wrapped copy instructions did not fit the tooltip.");
                    ToolTip.SetIsOpen(help, false);
                    Require(Fits(close, host) && Fits(start, host) && close.IsEffectivelyEnabled && start.IsEffectivelyEnabled,
                        "The fixed export actions are not accessible in the smaller window.");
                    Program.CaptureWindow(host, $"smoke-r1c-html-{(collection ? "collection" : "single")}-640-{language}-{theme.ToString().ToLowerInvariant()}.png");
                    Require(close.Focus(NavigationMethod.Tab), "The export footer could not take initial keyboard focus.");
                    bool reachedStart = false;
                    for (int step = 0; step < 24 && !(media.IsFocused && reachedStart); step++)
                    {
                        await native.KeyAsync(MediaNativeInput.Tab);
                        await SettleAsync(host);
                        reachedStart |= start.IsFocused;
                    }
                    Require(reachedStart && media.IsFocused && Fits(media, viewport),
                        "Native Tab navigation did not reach both the enabled export action and the media option.");
                    bool? wasChecked = media.IsChecked;
                    await native.KeyAsync(MediaNativeInput.Space);
                    await Program.WaitUntilAsync(() => media.IsChecked != wasChecked);
                    await native.KeyAsync(MediaNativeInput.Space);
                    await Program.WaitUntilAsync(() => media.IsChecked == wasChecked);
                }
            }
            Console.WriteLine($"SMOKE HTML export header passed: {(collection ? "collection (2)" : "single")}, 640 × 480, DE/EN, Light/Dark.");
        }
        catch (Exception error) { failure = error; throw; }
        finally
        {
            await SmokeCleanup.RunAsync(failure, async () =>
            {
                host.RequestedThemeVariant = previousTheme;
                host.Height = 800;
                await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(host, 640, 800));
            }, error => Console.Error.WriteLine("SMOKE HTML small web copy cleanup failed: " + error));
        }

        static bool Fits(Control control, Control container) =>
            control.IsEffectivelyVisible && control.Bounds.Width > 0 && control.Bounds.Height > 0
            && control.TranslatePoint(default, container) is { } origin
            && origin.X >= -1 && origin.Y >= -1
            && origin.X + control.Bounds.Width <= container.Bounds.Width + 1
            && origin.Y + control.Bounds.Height <= container.Bounds.Height + 1;
    }

    private static void CheckScene(ArchivePage page, bool collection, string priorDestination)
    {
        ComboBox history = Need<ComboBox>(page, "ArchiveExportHistory");
        Require(history.IsEffectivelyVisible && history.SelectedIndex == 0 && history.SelectedItem != null
            && history.SelectedItem.ToString()!.EndsWith(" · " + priorDestination, StringComparison.Ordinal),
            "Expected verified prior export is not selected in the production history control.");
        Button previous = Need<Button>(page, "ArchiveExportPrevious");
        Require(previous.IsEffectivelyVisible && previous.IsEffectivelyEnabled,
            "Verified history must expose an enabled Previous action.");
        Require(Need<Button>(page, "ArchiveExportAssociate").IsEffectivelyVisible,
            "History association action unexpectedly hidden.");
        Expander legacy = Need<Expander>(page, "ArchiveExportLegacySection");
        Require(legacy.IsVisible == !collection, "Legacy section visibility differs from production scene policy.");
        foreach (string name in new[] { "ArchiveExportLegacyFind", "ArchiveExportLegacyAssociate" })
            Require(Need<Button>(page, name).IsEffectivelyVisible == !collection,
                name + ": unexpected single/collection visibility.");
    }

    private static void Check(Button button, TextBlock label, Window host, string expected, string scene)
    {
        ContentPresenter presenter = label.GetVisualAncestors().OfType<ContentPresenter>()
            .FirstOrDefault() ?? throw new InvalidOperationException(scene + ": missing actual button content presenter");
        Require(presenter.GetVisualAncestors().Contains(button), scene + ": presenter is not inside button");
        var layout = label.TextLayout;
        string rendered = string.Concat(layout.TextLines.SelectMany(line => line.TextRuns)
            .Where(run => run is not TextEndOfLine).Select(run => run.Text.ToString()));
        Console.WriteLine("SMOKE HTML action geometry " + JsonSerializer.Serialize(new
        {
            scene, expected, rendered, hostWidth = host.ClientSize.Width, scale = host.RenderScaling,
            button = button.Bounds.ToString(), label = label.Bounds.ToString(), presenter = presenter.Bounds.ToString(),
            layout.MaxWidth, layout.MaxHeight, layout.Height, layout.WidthIncludingTrailingWhitespace,
            collapsed = layout.TextLines.Any(line => line.HasCollapsed)
        }));
        Require(button.IsEffectivelyVisible && label.IsEffectivelyVisible, scene + ": not realized/visible");
        // Legacy association may be disabled without a selected legacy candidate; never fake enablement.
        Require(label.Text == expected && AutomationProperties.GetName(button) == expected, scene + ": full text/name mismatch");
        Require(label.TextWrapping == TextWrapping.Wrap && label.TextTrimming == TextTrimming.None,
            scene + ": production text is not wrapping/untrimmed");
        Require(rendered == expected && layout.TextLines.All(line => !line.HasCollapsed), scene + ": shortened text runs");
        double contentWidth = presenter.Bounds.Width - presenter.Padding.Left - presenter.Padding.Right;
        Require(double.IsFinite(layout.MaxWidth) && layout.MaxWidth > 0 && layout.MaxWidth <= contentWidth + 1,
            scene + ": TextLayout not constrained to actual button content width");
        Require(layout.WidthIncludingTrailingWhitespace <= label.Bounds.Width + 1 && layout.Height <= label.Bounds.Height + 1,
            scene + ": glyph layout exceeds label bounds");
        Require(Fits(label, presenter, presenter.Padding) && Fits(label, button, button.Padding) && Fits(button, host, default),
            scene + ": label/button exceeds content bounds or native viewport");
        foreach (Control ancestor in label.GetVisualAncestors().OfType<Control>())
            if (ancestor.ClipToBounds || ancestor is ScrollViewer)
                Require(Fits(label, ancestor, default), scene + ": clipped by " + ancestor.GetType().Name);
    }

    private static bool Fits(Control child, Control container, Thickness inset)
    {
        Point? p = child.TranslatePoint(default, container);
        return p.HasValue && child.Bounds.Width > 0 && child.Bounds.Height > 0
            && p.Value.X >= inset.Left - 1 && p.Value.Y >= inset.Top - 1
            && p.Value.X + child.Bounds.Width <= container.Bounds.Width - inset.Right + 1
            && p.Value.Y + child.Bounds.Height <= container.Bounds.Height - inset.Bottom + 1;
    }
    private static async Task SettleAsync(Window host)
    {
        await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
        await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Render);
        await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
    }
    private static T Need<T>(ArchivePage page, string name) where T : Control =>
        page.FindControl<T>(name) ?? throw new InvalidOperationException("Missing production control: " + name);
    private static void Require(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
}

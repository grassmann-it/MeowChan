using System.Security.Cryptography;
using MeowChan.Boards.FourChan;
using MeowChan.Downloader;
using MeowChan.Storage;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Commands;
using MeowChan.Favorites;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopSmoke;

internal static class ArchiveResultsExportChecks
{
    internal static async Task RunAsync(MainWindow window, ArchivePage page, string profile, ProfileLease lease,
        string root, Action<TaskCompletionSource?> setGate)
    {
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        List<ThreadWorkSnapshot> work = new();
        CapturedThreadSnapshot Snapshot(int index, string html = "resultneedle") => new(
            new ResourceId("exportfixture", "a", index.ToString()), "https://fixture.test/" + index,
            "Result " + index.ToString("D3"), ThreadSourceState.Archived, DateTimeOffset.UtcNow, root,
            new[] { new CapturedPost(index.ToString(), 0, PostFieldPresence.All, Html: html) });
        for (int index = 0; index < 120; index++)
        {
            CapturedThreadSnapshot snapshot = Snapshot(index);
            await catalog.CaptureAsync(snapshot);
            work.Add(new ThreadWorkSnapshot(snapshot.Url, index % 2 == 0 ? WorkIntent.Completed : WorkIntent.Suppressed,
                ThreadSourceStateValue.Archived, null, false, Array.Empty<MediaWork>()));
        }
        page.GetWorkSnapshots = () => work;
        page.FindControl<TextBox>("ArchiveSearchText")!.Text = "resultneedle";
        page.FindControl<ComboBox>("ArchiveSort")!.SelectedIndex = 2;
        page.FindControl<ComboBox>("ArchiveWorkFilter")!.SelectedIndex = 4;
        await page.ApplySearchSpecAsync(new ArchiveSearchSpec("resultneedle", ["exportfixture"],
            sort: ArchiveThreadSort.Title, workFilter: ArchiveWorkFilter.Completed));
        DataGrid table = page.FindControl<DataGrid>("ArchiveThreadTable")!;
        Check(table.ItemsSource.Cast<object>().Count() == 50, "Result export fixture must span multiple pages.");
        Button origin = page.FindControl<Button>("ArchiveResultsExport")!;
        Button Button(string name) => page.FindControl<Button>(name)!;
        void Click(string name) => SmokeActionClick.Execute(Button(name));
        string Summary() => page.FindControl<TextBlock>("ArchiveExportSummary")!.Text!;
        string Status() => page.FindControl<TextBlock>("ArchiveExportStatus")!.Text!;
        string Error() => page.FindControl<TextBlock>("ArchiveExportError")!.Text ?? string.Empty;
        bool ErrorVisible() => page.FindControl<MeowChan.Desktop.Controls.WorkspaceBanner>("ArchiveExportErrorBanner") is { IsVisible: true, IsEffectivelyVisible: true };
        await CheckFormatAndScopeAsync(page, origin, Summary);
        await page.OpenExportForAllResultsAsync(origin);
        window.UpdateLayout();
        TextBlock fixedScope = page.FindControl<TextBlock>("ArchiveExportFixedScope")!;
        Check(fixedScope.IsEffectivelyVisible && fixedScope.Bounds.Height > 0 && fixedScope.Text == Texts.Count("export.resultsFrozen", 60),
            "The fixed target count scrolled out of the export dialog.");
        Program.CaptureWindow(window, "smoke-all-results-export-ready.png");
        string frozen = Summary();
        Check(frozen.StartsWith(Texts.Count("export.resultsFrozen", 60), StringComparison.Ordinal)
            && frozen.Split('\n').Length == 61, "All-results export did not resolve the real filtered 60 targets across pages.");
        work.Clear();
        await catalog.CaptureAsync(Snapshot(0, "late content after dialog"));
        await catalog.CaptureAsync(Snapshot(120));
        page.FindControl<TextBox>("ArchiveSearchText")!.Text = "absent";
        await page.ApplySearchAsync();
        await page.OpenExportForAllResultsAsync(origin);
        Check(Summary() == frozen, "A later search, work change, new match, or repeated command replaced frozen targets.");
        string output = Path.Combine(root, "all-results");
        page.FindControl<TextBox>("ArchiveExportDestination")!.Text = output;
        page.FindControl<CheckBox>("ArchiveExportMedia")!.IsChecked = false;
        Click("ArchiveExportStart");
        await Program.WaitUntilAsync(() => !page.IsExportRunning);
        ArchiveCollectionHtmlExportResult result = page.LastCollectionExport ?? throw new InvalidOperationException(Status());
        Check(result.ThreadCount == 60 && result.Metadata!.Members.Select(member => member.Thread.Thread)
            .SequenceEqual(Enumerable.Range(0, 60).Select(index => (index * 2).ToString())),
            "Result export changed the captured membership or ordering at Start.");
        Check(Directory.GetFiles(output, "*.html", SearchOption.AllDirectories)
            .Any(path => File.ReadAllText(path).Contains("late content after dialog", StringComparison.Ordinal)),
            "Result export incorrectly froze thread content when opening the dialog.");
        Program.CaptureWindow(window, "smoke-all-results-export.png");
        // AP7: after a success Close is the primary action; Export stays available for another target.
        Check(Button("ArchiveExportClose").Classes.Contains("primary") && !Button("ArchiveExportStart").Classes.Contains("primary")
            && Button("ArchiveExportStart").IsEnabled && page.ExportPrimaryIsClose, "A successful export kept Export as the primary action.");
        Click("ArchiveExportClose");

        // A zero-result resolution stays visible and cannot start an empty export.
        await page.OpenExportForAllResultsAsync(origin);
        Check(Status() == Texts.T("export.resultsEmpty") && !Button("ArchiveExportStart").IsEnabled,
            "Empty search was not explained or enabled an empty export.");
        Click("ArchiveExportClose");
        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        setGate(gate);
        Task resolving = page.OpenExportForAllResultsAsync(origin);
        await page.OpenExportForAllResultsAsync(origin);
        Check(!Button("ArchiveExportStart").IsEnabled, "Resolving a result scope enabled Start.");
        Button("ArchiveExportClose").RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        await resolving;
        gate.TrySetResult(); setGate(null);
        Check(!page.FindControl<Border>("ArchiveExportDialog")!.IsVisible, "Cancelled resolution reopened a stale export dialog.");
        gate = new(TaskCreationOptions.RunContinuationsAsynchronously); setGate(gate);
        resolving = page.OpenExportForAllResultsAsync(origin);
        gate.SetException(new IOException("fixture result lookup failure"));
        await resolving; setGate(null);
        Check(ErrorVisible() && Error() == Texts.T("export.resultsFailed", "fixture result lookup failure")
            && !Button("ArchiveExportStart").IsEnabled,
            "Lookup failure was hidden or allowed an unresolved export.");
        Click("ArchiveExportClose");

        page.FindControl<TextBox>("ArchiveSearchText")!.Text = "Result 000";
        page.FindControl<ComboBox>("ArchiveWorkFilter")!.SelectedIndex = 0;
        await page.ApplySearchAsync();
        await page.OpenExportForAllResultsAsync(origin);
        Check(Summary().StartsWith(Texts.Count("export.resultsFrozen", 1), StringComparison.Ordinal), "Singleton all-results export lost its fixed count.");
        await catalog.DeleteThreadsAsync(new[] { new ResourceId("exportfixture", "a", "0") });
        output = Path.Combine(root, "removed-target");
        page.FindControl<TextBox>("ArchiveExportDestination")!.Text = output;
        Click("ArchiveExportStart"); await Program.WaitUntilAsync(() => !page.IsExportRunning);
        Check(page.LastExport == null && !Directory.Exists(output) && ErrorVisible()
            && Error().StartsWith(Texts.T("export.failed"), StringComparison.Ordinal),
            "Deleted target was skipped, replaced or published as success.");
        Click("ArchiveExportClose");
        Console.WriteLine("SMOKE all-result export assertions completed; checking original-export dialog states.");
        await CheckOriginalCloseAsync(window, page, root);
        Console.WriteLine("SMOKE all-result export: 60 filtered ordered targets across pages, frozen query/work/IDs, late content, null/error/cancel/duplicate lookup and missing-target failure passed.");
    }

    // AP7: one dialog, format × scope. A single-thread entry on the results offers "all matches" as a
    // switchable scope and the link list as a second format; switching scope resolves the targets anew,
    // and choosing the link list returns to the one thread the entry froze.
    private static async Task CheckFormatAndScopeAsync(ArchivePage page, Control origin, Func<string> summary)
    {
        ResourceId first = new("exportfixture", "a", "0");
        await page.OpenExportForThreadsAsync(new[] { first }, origin, offerResults: true);
        ComboBox scope = page.FindControl<ComboBox>("ArchiveExportScope")!;
        ComboBox format = page.FindControl<ComboBox>("ArchiveExportFormat")!;
        Button start = page.FindControl<Button>("ArchiveExportStart")!;
        await Program.WaitUntilAsync(() => start.IsEnabled);
        Check(page.FindControl<TextBlock>("ArchiveExportTitle")!.Text == Texts.T("export.dialog.title")
            && scope.IsVisible && scope.ItemCount == 2 && format.IsVisible && format.ItemCount == 2
            && page.CurrentExportScope == ArchivePage.ExportScope.Selection && page.CurrentExportFormat == ArchivePage.ExportFormat.Html,
            "The Export dialog did not offer format and scope for a single result thread.");
        scope.SelectedIndex = 1;
        await Program.WaitUntilAsync(() => page.CurrentExportScope == ArchivePage.ExportScope.AllResults && start.IsEnabled);
        Check(summary().StartsWith(Texts.Count("export.resultsFrozen", 60), StringComparison.Ordinal) && scope.IsVisible,
            "Switching to all matches did not resolve the 60 filtered targets in the open dialog.");
        format.SelectedIndex = 1;
        await Program.WaitUntilAsync(() => page.CurrentExportFormat == ArchivePage.ExportFormat.LinkList
            && page.CurrentExportScope == ArchivePage.ExportScope.Selection && start.IsEnabled);
        Check(!scope.IsVisible && page.FindControl<TextBlock>("ArchiveExportScopeFixed")!.Text == Texts.T("export.scope.thread")
            && !page.FindControl<TextBox>("ArchiveExportDestination")!.IsVisible && !page.FindControl<CheckBox>("ArchiveExportMedia")!.IsVisible
            && Equals(start.Content, Texts.T("export.link.review")) && summary().Contains(first.Thread!, StringComparison.Ordinal),
            "The link list did not return to the frozen thread or kept the HTML options.");
        Program.CaptureWindow((Window)TopLevel.GetTopLevel(page)!, "smoke-export-link-list.png");
        format.SelectedIndex = 0;
        await Program.WaitUntilAsync(() => page.CurrentExportFormat == ArchivePage.ExportFormat.Html && start.IsEnabled);
        Check(page.FindControl<TextBox>("ArchiveExportDestination")!.IsVisible && scope.IsVisible && scope.ItemCount == 2,
            "Returning to the HTML page did not restore its options and scopes.");
        SmokeActionClick.Execute(page.FindControl<Button>("ArchiveExportClose")!);
        await Program.WaitUntilAsync(() => !page.FindControl<Border>("ArchiveExportDialog")!.IsVisible);
    }

    private static async Task CheckOriginalCloseAsync(Window owner, ArchivePage page, string root)
    {
        byte[] bytes = new byte[16 * 1024 * 1024];
        using HttpClient client = new();
        FourChanImageBoard provider = new(client);
        IThread thread = provider.GetThread(new Uri("https://boards.4chan.org/g/thread/123"));
        DownloadItem item = new(new Uri("https://fixture.invalid/large.bin"), Path.Combine(root, "original-source", "large.bin"),
            provider, thread, "original-fixture", bytes.Length, Convert.ToBase64String(MD5.HashData(bytes)), "large.bin");
        using MemoryStream stream = new(bytes, writable: false);
        MediaCommitResult committed = await new MediaStore().CommitAsync(item, stream, CancellationToken.None);
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(Path.GetDirectoryName(committed.Path)!);
        FavoriteExportAsset asset = FavoriteExportAsset.From(new ResourceId("4chan", "g", "123"), manifest, manifest.FindById(committed.AssetId!)!);
        string originalDestination = Path.Combine(root, "original-target");
        Directory.CreateDirectory(originalDestination);
        page.LastExportDirectoryPreference = originalDestination;
        foreach ((string language, string scenario) in new[] { ("en", "cancel"), ("de", "cancel"), ("en", "success"), ("de", "error") })
        {
            Texts.SetLanguage(language);
            Task shown = page.OpenOriginalExportAsync(new[] { asset });
            await Program.WaitUntilAsync(() => owner.OwnedWindows.Any(window => window.GetVisualDescendants()
                .OfType<Button>().Any(button => button.Name == "OriginalExportClose")));
            Window dialog = owner.OwnedWindows.Single(window => window.GetVisualDescendants()
                .OfType<Button>().Any(button => button.Name == "OriginalExportClose"));
            Button close = dialog.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "OriginalExportClose");
            Exception? failureBeforeCleanup = null;
            try
            {
            Console.WriteLine("SMOKE original-export idle: language=" + language + "; content=" + close.Content + "; automation=" + AutomationProperties.GetName(close) + "; tooltip=" + ToolTip.GetTip(close));
            Check(Equals(close.Content, Texts.T("action.close")) && AutomationProperties.GetName(close) == Texts.T("action.close")
                && Equals(ToolTip.GetTip(close), Texts.T("action.close")), "Idle original-export close label, tooltip or automation is incorrect.");
            Button start = dialog.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "OriginalExportStart");
            if (scenario == "error")
            {
                string invalidTarget = Path.Combine(root, "original-target-replaced-by-file");
                File.WriteAllText(invalidTarget, "unrelated file");
                dialog.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "OriginalExportDestination").Text = invalidTarget;
            }
            start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Console.WriteLine("SMOKE original-export after Start: " + close.Content + "; expected=" + CommandCatalog.Label("export.cancel"));
            if (scenario == "cancel")
            {
                Check(Equals(close.Content, CommandCatalog.Label("export.cancel")) && AutomationProperties.GetName(close) == CommandCatalog.Label("export.cancel"),
                    "Running original export did not expose Cancel export.");
                close.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            }
            await Program.WaitUntilAsync(() => Equals(close.Content, Texts.T("action.close")));
            Check(dialog.IsVisible && AutomationProperties.GetName(close) == Texts.T("action.close"),
                "Original copy closed early or did not restore Close after " + scenario + ".");
            if (scenario == "success") Check(Directory.GetFiles(originalDestination, "*", SearchOption.AllDirectories).Any()
                && close.Classes.Contains("primary") && !start.Classes.Contains("primary"),
                "Successful original export wrote no file or kept Start as the primary action.");
            close.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            await shown;
            }
            catch (Exception exception) { failureBeforeCleanup = exception; Console.WriteLine("SMOKE original-export assertion: " + exception); throw; }
            finally
            {
                await SmokeCleanup.RunAsync(failureBeforeCleanup, async () =>
                {
                    if (dialog.IsVisible)
                    {
                        close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await Program.WaitUntilAsync(() => Equals(close.Content, Texts.T("action.close")));
                        dialog.Close();
                    }
                    await shown;
                }, exception => Console.Error.WriteLine("SMOKE cleanup failed in ArchiveResultsExportChecks: " + exception));
            }
        }
        Texts.SetLanguage("en");
        await CheckOriginalFolderPickerRetryAsync(owner, asset, originalDestination);
    }

    private static async Task CheckOriginalFolderPickerRetryAsync(Window owner, FavoriteExportAsset asset, string originalDestination)
    {
        const string pickerFailure = "fixture denied folder picker access";
        const string saveFailure = "fixture could not save export directory";
        const string scopeLabel = "Picker retry fixture";
        string target = Directory.CreateDirectory(Path.Combine(originalDestination, "picker-retry")).FullName;
        using IDisposable scope = AvaloniaLocator.EnterScope();
        var provider = new SettingsChecks.FixtureStorageProvider();
        AvaloniaLocator.CurrentMutable.Bind<IStorageProviderFactory>().ToConstant(new SettingsChecks.FixtureStorageProviderFactory(provider));
        List<string> saves = new();
        ArchivePage page = new()
        {
            LastExportDirectoryPreference = originalDestination,
            SaveExportDirectory = async path =>
            {
                saves.Add(path);
                await Task.Yield();
                if (saves.Count == 1) throw new IOException(saveFailure);
            }
        };
        Window host = new() { Content = page };
        host.Show(owner);
        Task shown = page.OpenOriginalExportAsync([asset], scopeLabel: scopeLabel);
        try
        {
            await Program.WaitUntilAsync(() => host.OwnedWindows.Any(window => window.IsVisible));
            Window dialog = host.OwnedWindows.Single(window => window.IsVisible);
            T Find<T>(string name) where T : Control => dialog.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
            Button browse = Find<Button>("OriginalExportBrowse");
            Button start = Find<Button>("OriginalExportStart");
            TextBox destination = Find<TextBox>("OriginalExportDestination");
            TextBlock selection = Find<TextBlock>("OriginalExportScopeFixed");
            CheckBox xmp = dialog.GetVisualDescendants().OfType<CheckBox>()
                .Single(box => AutomationProperties.GetAutomationId(box) == "OriginalExportDigiKamXmp");
            xmp.IsChecked = true;
            dialog.UpdateLayout();
            SettingsNumberInput pairLimit = dialog.GetVisualDescendants().OfType<SettingsNumberInput>()
                .Single(input => AutomationProperties.GetAutomationId(input) == "OriginalExportSidecarPairLimit");
            pairLimit.Value = 42;

            async Task Pick(int attempt, Task<IReadOnlyList<IStorageFolder>> result, string? expectedError, string expectedTarget)
            {
                Check(browse.IsEffectivelyEnabled, "Original export did not allow a folder retry.");
                provider.Result = result;
                browse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                string? actualError = null;
                await Program.WaitUntilAsync(() =>
                {
                    if (provider.PickerCalls != attempt || !browse.IsEnabled) return false;
                    actualError = dialog.GetVisualDescendants().OfType<TextBlock>()
                        .SingleOrDefault(control => control.Name == "OriginalExportError" && control.IsEffectivelyVisible)?.Text;
                    return expectedError == null ? string.IsNullOrEmpty(actualError) : actualError == expectedError;
                }, () => $"Original export folder picker {attempt} reported '{actualError}', expected '{expectedError}'.");
                Check(dialog.IsVisible && destination.Text == expectedTarget
                    && page.LastExportDirectoryPreference == expectedTarget && start.IsEnabled,
                    "Original export did not preserve or update the destination and its error strip as expected.");
                Check(selection.Text == Texts.Count("viewer.export.scope", 1, scopeLabel, 1) && xmp.IsChecked == true && pairLimit.Value == 42,
                    "Folder selection changed the frozen export scope or export options.");
            }

            await Pick(1, Task.FromException<IReadOnlyList<IStorageFolder>>(new UnauthorizedAccessException(pickerFailure)),
                Texts.T("settings.pickerFailed", pickerFailure), originalDestination);
            Check(saves.Count == 0, "A failed picker attempted to save a destination.");
            using var failedFolder = new SettingsChecks.FixtureStorageFolder(new Uri(target));
            await Pick(2, Task.FromResult<IReadOnlyList<IStorageFolder>>([failedFolder]),
                Texts.T("export.rememberDirectoryFailed", saveFailure), originalDestination);
            Check(failedFolder.Disposed && saves.SequenceEqual([target]), "The save failure did not dispose the folder or save exactly once.");
            using var selectedFolder = new SettingsChecks.FixtureStorageFolder(new Uri(target));
            await Pick(3, Task.FromResult<IReadOnlyList<IStorageFolder>>([selectedFolder]), null, target);
            Check(selectedFolder.Disposed && saves.SequenceEqual([target, target]), "The retry did not dispose the folder or save exactly once.");
        }
        finally
        {
            host.Close();
            await shown;
        }
    }

    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
}

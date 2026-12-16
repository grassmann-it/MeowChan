using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaWorkspaceParkingTests
{
    [Fact]
    public void ParkedMediaKeepsItsOptionsAndSelectionAndReadsFolderChangesOnReturn() =>
        HiddenShellAndPreferenceFlushTests.RunWithShell(async (host, shell) =>
        {
            string folder = Path.Combine(Path.GetDirectoryName(host.ProfileDirectory)!, "source");
            Directory.CreateDirectory(folder);
            await File.WriteAllBytesAsync(Path.Combine(folder, "old.png"), [1, 2, 3, 4]);
            var catalog = host.FolderSourceCatalogForTests;
            var root = catalog.AddRoot(folder, "Source", false, DateTimeOffset.UnixEpoch);
            catalog.ApplyScan(root.Id, FolderSources.FolderSourceScanner.Scan(folder, false, 10, []), DateTimeOffset.UtcNow);

            Click("MediaNavigationButton");
            MediaPage page = Assert.IsType<MediaPage>(shell.MediaPageForTests);
            await page.BuildTask;
            await page.PresentTask;
            var filters = Find<ToggleButton>("MediaFilters");
            filters.IsChecked = true;
            var source = Find<ComboBox>("MediaSourceFilter");
            var board = Find<ComboBox>("MediaBoardFilter");
            Assert.Contains(board.Items, item => item?.ToString()?.Contains("Source", StringComparison.Ordinal) == true);
            page.Grid.SelectedIndex = 0;
            object? rows = page.Grid.ItemsSource;
            object? choices = source.ItemsSource;
            var archiveIndex = Assert.IsType<Gallery.ArchiveIndexSession>(shell.ArchiveIndexForTests);
            long fullBuilds = archiveIndex.Work.FullBuilds;
            int sourcesReplaced = 0;
            source.PropertyChanged += (_, e) =>
            {
                if (e.Property == ItemsControl.ItemsSourceProperty) sourcesReplaced++;
            };

            Click("DownloadsNavigationButton");
            int hiddenReplacements = sourcesReplaced;
            Click("MediaNavigationButton");
            // Opening the already visited surface on the same turn uses the warm choices.
            filters.IsChecked = false;
            filters.IsChecked = true;
            await page.BuildTask;
            await page.PresentTask;
            Assert.Equal((0, 0), (hiddenReplacements, sourcesReplaced));
            Assert.Same(choices, source.ItemsSource);
            Assert.Same(rows, page.Grid.ItemsSource);
            Assert.Equal(0, page.Grid.SelectedIndex);
            Assert.Equal(fullBuilds, archiveIndex.Work.FullBuilds);

            Click("DownloadsNavigationButton");
            await File.WriteAllBytesAsync(Path.Combine(folder, "new.png"), [5, 6, 7, 8]);
            await host.RescanFolderSourceAsync(root.Id);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Equal(0, sourcesReplaced);
            Assert.DoesNotContain(page.Snapshot!.Entries, entry => entry.Name == "new.png");

            Click("MediaNavigationButton");
            await page.BuildTask;
            await page.PresentTask;
            Assert.Contains(page.Snapshot!.Entries, entry => entry.Name == "new.png");
            Assert.NotSame(choices, source.ItemsSource);
            Assert.Equal("old.png", Assert.Single(page.SelectedTiles).Entry.Name);

            // Multiple label changes while parked are painted once, with the current language.
            board.SelectedIndex = 1;
            await page.PresentTask;
            int beforeLanguageChanges = sourcesReplaced;
            string language = Texts.Language;
            try
            {
                Click("DownloadsNavigationButton");
                Texts.SetLanguage("de");
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                Texts.SetLanguage("fr");
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                Assert.Equal(beforeLanguageChanges, sourcesReplaced);

                Click("MediaNavigationButton");
                await page.BuildTask;
                await page.PresentTask;
                Assert.Equal(beforeLanguageChanges + 1, sourcesReplaced);
                Assert.Equal(Texts.T("media.filter.anyBoard"), board.Items[0]?.ToString());
                Assert.Equal(1, board.SelectedIndex);
            }
            finally { Texts.SetLanguage(language); }

            T Find<T>(string name) where T : Control => page.GetLogicalDescendants().OfType<T>().Single(control => control.Name == name);
            void Click(string name) => shell.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }, configure: config =>
        {
            config.FolderSourceBackgroundHashing = false;
            config.FolderSourceRescanMinutes = 0;
        });
    [Fact]
    public void ParkedFolderChangesInvalidateAReadAlreadyInFlight() =>
        HiddenShellAndPreferenceFlushTests.RunWithShell(async (host, shell) =>
        {
            string folder = Path.Combine(Path.GetDirectoryName(host.ProfileDirectory)!, "source");
            Directory.CreateDirectory(folder);
            await File.WriteAllBytesAsync(Path.Combine(folder, "file.png"), [1, 2, 3, 4]);
            var catalog = host.FolderSourceCatalogForTests;
            var root = catalog.AddRoot(folder, "Before rename", false, DateTimeOffset.UnixEpoch);
            catalog.ApplyScan(root.Id, FolderSources.FolderSourceScanner.Scan(folder, false, 10, []), DateTimeOffset.UtcNow);
            Click("Media");
            MediaPage page = Assert.IsType<MediaPage>(shell.MediaPageForTests);
            await page.BuildTask;
            await page.PresentTask;
            page.GetLogicalDescendants().OfType<ToggleButton>().Single(control => control.Name == "MediaFilters").IsChecked = true;
            var board = page.GetLogicalDescendants().OfType<ComboBox>().Single(control => control.Name == "MediaBoardFilter");
            Assert.Contains(board.Items, item => item?.ToString()?.Contains("Before rename", StringComparison.Ordinal) == true);

            var read = page.ReadFolderSources!;
            var captured = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int reads = 0;
            page.ReadFolderSources = () =>
            {
                var snapshot = read();
                if (Interlocked.Increment(ref reads) == 1)
                {
                    captured.SetResult();
                    release.Task.GetAwaiter().GetResult();
                }
                return snapshot;
            };
            Task refreshing = page.ActivateAsync();
            try
            {
                await captured.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Click("Downloads");
                await host.RenameFolderSourceAsync(root.Id, "After rename");
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                Click("Media");
                Assert.False(board.IsEnabled);
                Assert.DoesNotContain(board.Items, item => item?.ToString()?.Contains("Before rename", StringComparison.Ordinal) == true);
            }
            finally { release.TrySetResult(); }
            await refreshing;
            await page.BuildTask;
            await page.PresentTask;
            Assert.True(board.IsEnabled);
            Assert.Contains(board.Items, item => item?.ToString()?.Contains("After rename", StringComparison.Ordinal) == true);
            Assert.Equal(2, reads);

            void Click(string pageName) => shell.FindControl<Button>(pageName + "NavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }, configure: config =>
        {
            config.FolderSourceBackgroundHashing = false;
            config.FolderSourceRescanMinutes = 0;
        });

}

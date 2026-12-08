using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.DesktopSmoke;

internal static partial class MediaPageChecks
{
    internal static async Task RunEarlyMediaChecksAsync(MainWindow owner, string profile)
    {
        Directory.CreateDirectory(profile);
        await SeedAsync(profile);
        using CancellationTokenSource lifetime = new();
        Task<ArchiveReader> OpenReader(CancellationToken token) => ArchiveReader.OpenAsync(profile, token);
        ArchiveIndexSession OpenIndex(Action<CancellationToken>? beforeBody = null) =>
            new(profile, OpenReader, () => profile,
                () => (MediaLibraryIndexCache.DefaultLimitBytes, MediaLibraryIndexCache.DefaultEntryLimit, MediaLibraryIndexCache.DefaultThreadLimit),
                lifetime.Token, beforeCacheBody: beforeBody);
        Require((await OpenIndex().RefreshAsync().WaitAsync(Deadline)).Entries.Count > 0, "Media prefix fixture did not index its files.");

        StartupPreviewBarrier body = new();
        ArchiveIndexSession index = OpenIndex(token => body.HoldAsync(token).GetAwaiter().GetResult());
        List<MediaLibraryEntry> opened = new();
        int tileCommands = 0;
        MediaPage page = new(OpenReader, profileDirectory: profile)
        {
            ArchiveIndex = index,
            IsAvailable = false,
            OpenGallery = (entries, start) => { opened.Add(entries[start]); return Task.CompletedTask; },
            ExecuteMediaMenuActionAsync = (_, _, _) => { tileCommands++; return Task.CompletedTask; }
        };
        Window window = new() { Content = page, ShowInTaskbar = false, Width = 900, Height = 670 };
        try
        {
            window.Show(owner);
            long started = Stopwatch.GetTimestamp();
            Task build = page.ActivateAsync();
            await body.Entered.Task.WaitAsync(Deadline);
            Control? firstTile = null;
            await Program.WaitUntilAsync(() => (firstTile = page.Grid.ContainerFromIndex(0)) is
                { IsEffectivelyVisible: true, Bounds.Width: > 0, DataContext: MediaLibraryTileRow { Index: 0 } }
                && firstTile.GetVisualDescendants().OfType<MediaLibraryTileView>()
                    .Any(tile => tile.IsEffectivelyVisible && tile.DataContext is MediaLibraryTileRow { Index: 0 }));
            double tileMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            MediaLibraryTileRow prefix = (MediaLibraryTileRow)firstTile!.DataContext!;
            Require(!build.IsCompleted && index.Current == null, "The fixture missed the prefix interval.");
            await DoubleClickAsync(firstTile!, window);
            await page.RunMediaCommandOnTileAsync("media.open-external", prefix);
            Require(opened.Count == 0 && tileCommands == 0 && page.GetVisualDescendants().OfType<TextBlock>()
                .Any(note => note.Name == "MediaSelectionNote" && note.IsEffectivelyVisible
                    && note.Text == Texts.T("media.selection.reason.building")),
                "A provisional tile ran an action or a double click silently disappeared.");

            body.Release.TrySetResult();
            page.IsAvailable = true;
            await build.WaitAsync(Deadline);
            await page.PresentTask.WaitAsync(Deadline);
            MediaLibraryTileRow live = page.Grid.ItemsSource!.Cast<MediaLibraryTileRow>().First();
            await page.OpenTileAsync(live);
            Require(opened.Count == 1 && opened[0] == live.Entry, "The verified tile did not open its own gallery target.");
            Console.WriteLine(FormattableString.Invariant($"SMOKE early-media: activation to first visible tile\t{tileMs:F1}\tms\tsmall fixture"));
        }
        finally
        {
            page.EndLifetime();
            window.Close();
            body.Release.TrySetResult();
            await index.DrainAsync().WaitAsync(Deadline);
        }
    }

    // Called with startup held by the shell smoke once its early Media navigation is wired.
    internal static async Task RunEarlyMediaShellCheckAsync(MainWindow window)
    {
        Require(window.SessionHost.State == DesktopSessionState.Starting, "The Media shell check requires held startup.");
        Button media = window.FindControl<Button>("MediaNavigationButton")!;
        ContentControl host = window.FindControl<ContentControl>("MediaPageHost")!;
        Require(media.IsEnabled, "Media cannot be selected before Ready.");
        long clicked = Stopwatch.GetTimestamp();
        media.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Program.WaitUntilAsync(() => host.Content is Control { IsEffectivelyVisible: true, Bounds.Height: > 0 } && host.IsEffectivelyVisible);
        Require(host.Content is not MediaPage && window.SessionHost.State == DesktopSessionState.Starting,
            "The real Media page was created while startup was held.");
        double elapsed = Stopwatch.GetElapsedTime(clicked).TotalMilliseconds;
        Console.WriteLine(FormattableString.Invariant($"SMOKE early-media: click to visible shell\t{elapsed:F1}\tms\theld startup"));
    }
}

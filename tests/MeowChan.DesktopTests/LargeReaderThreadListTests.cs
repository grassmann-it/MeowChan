using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class LargeReaderThreadListTests
{
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"ArchiveThreadListHidden\":false}")]
    [InlineData("{\"ArchiveThreadListHidden\":true}")]
    [InlineData("{\"ArchiveThreadListRight\":\"Top\"}")]
    [InlineData("{\"ArchiveThreadListRight\":\"Bottom\"}")]
    public void TheDefaultDoesNotMountOrLoadTheList(string profile)
    {
        Config config = JsonSerializer.Deserialize(profile, ConfigJsonContext.Default.Config)!;
        Assert.False(config.ReaderLargeThreadListShown);
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            int catalogOpens = 0;
            ArchivePage page = new(_ =>
            {
                catalogOpens++;
                throw new InvalidOperationException("The hidden list must not open the catalog.");
            }, (_, _) => Task.CompletedTask, _ => { });
            page.IsReadable = true;
            page.ArchiveThreadListHiddenPreference = config.ArchiveThreadListHidden;
            page.ArchiveThreadListEdgePreference = config.ArchiveThreadListEdge;
            Window window = new() { Width = 1600, Height = 900 };
            Control reader = page.DetachReader();
            try
            {
                window.Content = reader;
                window.Show();
                ContextGestures.Settle(window);
                BooruComponentDispatcher.Wait(page.ActivateAsync());
                Grid list = page.FindControl<Grid>("ArchiveListPane")!;
                ListBox rows = page.FindControl<ListBox>("ArchiveThreads")!;
                Assert.Same(page.FindControl<Grid>("ArchiveSplit"), list.Parent);
                Assert.False(page.IsThreadListVisible);
                Assert.False(page.IsThreadListStrip);
                Assert.Null(rows.ItemsSource);
                Assert.Null(rows.ItemsPanelRoot);
                Assert.True(ArchiveAttachmentView.GetLoadingSuspended(list));
                Assert.Equal(0, catalogOpens);
                Assert.Equal(0, page.ArchiveMediaCountScanStarts);
                page.ToggleFilterSurfaceByShortcut();
                Assert.False(page.IsFilterSurfaceOpen);
            }
            finally
            {
                window.Content = null;
                page.AttachReader(reader);
                window.Close();
                page.EndLifetime();
            }
        });
    }

    [Fact]
    public void TheHiddenListDoesNotRequestAPreviewAndHidingCancelsAnInFlightRequest() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ArchivePage page = new();
        ListBox rows = page.FindControl<ListBox>("ArchiveThreads")!;
        CancellationToken? previewToken = null;
        TaskCompletionSource<Bitmap?> preview = new(TaskCreationOptions.RunContinuationsAsynchronously);
        rows.ItemsSource = new[]
        {
            new ArchiveThreadRow(new(new("offline", "reader", "1"), "https://example.invalid/thread/1", "List preview", "",
                ThreadSourceState.Archived, true, DateTimeOffset.UnixEpoch, null, 1, 1))
            {
                PreviewAttachment = new(new CapturedAttachment(0, "image"))
                {
                    Compact = true,
                    LoadSized = (_, _, token) => { previewToken = token; return preview.Task.WaitAsync(token); }
                }
            }
        };
        Control reader = page.DetachReader();
        Window window = new() { Content = reader, Width = 1600, Height = 900 };
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            Assert.Null(previewToken);
            Assert.Null(rows.ContainerFromIndex(0));

            page.ToggleThreadList();
            BooruComponentDispatcher.WaitUntil(() =>
            {
                window.UpdateLayout();
                return previewToken.HasValue;
            }, "the visible thread preview request");
            Assert.False(previewToken!.Value.IsCancellationRequested);

            page.ToggleThreadList();
            ContextGestures.Settle(window);
            Assert.True(previewToken.Value.IsCancellationRequested);
            Assert.False(reader.IsVisualAncestorOf(rows));
        }
        finally
        {
            preview.TrySetResult(null);
            window.Content = null;
            page.AttachReader(reader);
            window.Close();
            page.EndLifetime();
        }
    });

    [Theory]
    [InlineData(ThreadListEdge.Left)]
    [InlineData(ThreadListEdge.Bottom)]
    public async Task TheSwitchLoadsAndRevealsTheThreadWithPrivacyThenRemembersOnlyTheReaderChoice(ThreadListEdge edge)
    {
        using ReaderArchiveTestFixture archive = new();
        ArchivedThreadView first = await archive.CaptureAsync(new("offline", "reader", "1"), "First", [new("1", 0, PostFieldPresence.All)]);
        ArchivedThreadView next = await archive.CaptureAsync(new("offline", "reader", "2"), "Next", [new("2", 0, PostFieldPresence.All)]);
        archive.Run(page =>
        {
            Config saved = new() { ArchiveThreadListHidden = true };
            page.ArchiveThreadListHiddenPreference = saved.ArchiveThreadListHidden;
            page.ArchiveThreadListEdgePreference = edge;
            page.SaveLargeReaderThreadListShownAsync = shown => { saved.ReaderLargeThreadListShown = shown; return Task.CompletedTask; };
            page.SaveThreadListHiddenAsync = hidden => { saved.ArchiveThreadListHidden = hidden; return Task.CompletedTask; };
            using LocalPreviewScope privacy = new();
            privacy.Apply(new Config { LocalMediaPreviewPrivacyEnabled = true, LocalMediaPreviewPrivacyArchive = true });
            page.InstallLocalPreviewPrivacy(privacy);
            ReaderArchiveTestFixture.Load(page, first);
            page.SetReaderScope([first.Summary.Id, next.Summary.Id]);

            Window window = new() { Width = 1600, Height = 900 };
            Control reader = page.DetachReader();
            try
            {
                window.Content = reader;
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                ListBox rows = page.FindControl<ListBox>("ArchiveThreads")!;
                Assert.Null(rows.ItemsSource);
                BooruComponentDispatcher.Wait(page.NavigateReaderAsync(0, 1));
                Assert.Equal(next.Summary.Id, page.CurrentThread?.Summary.Id);
                Assert.Null(rows.ItemsSource);
                BooruComponentDispatcher.Wait(page.NavigateReaderAsync(0, -1));
                Assert.Equal(first.Summary.Id, page.CurrentThread?.Summary.Id);

                page.ToggleThreadList();
                Assert.True(saved.ReaderLargeThreadListShown);
                Assert.True(saved.ArchiveThreadListHidden);
                Assert.True(LocalPreviewPolicy.Get(rows)?.IsActive);
                BooruComponentDispatcher.WaitUntil(() =>
                {
                    window.UpdateLayout();
                    return rows.SelectedItem is ArchiveThreadRow row && row.Summary.Id == first.Summary.Id
                        && rows.ContainerFromItem(row) is { IsEffectivelyVisible: true };
                }, "the current thread in the reader list");

                window.Content = null;
                page.AttachReader(reader);
                window.Content = page;
                ContextGestures.Settle(window);
                Assert.False(page.IsThreadListVisible);
                page.ToggleThreadList();
                Assert.False(saved.ArchiveThreadListHidden);
                Assert.True(saved.ReaderLargeThreadListShown);
                Assert.True(page.IsThreadListVisible);

                window.Content = reader = page.DetachReader();
                ContextGestures.Settle(window);
                Assert.True(page.IsThreadListVisible);
                Assert.True(reader.IsVisualAncestorOf(rows));
                page.ToggleThreadList();
                Assert.False(saved.ReaderLargeThreadListShown);
                Assert.False(saved.ArchiveThreadListHidden);
                Assert.False(reader.IsVisualAncestorOf(rows));
            }
            finally { window.Close(); }
        }, hosted: true);
    }
}

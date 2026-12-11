using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MeowChan.Archive;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ArchiveExportLookupTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancelledLookupsLeaveHistoryAndPublishedExportsAvailable(bool collection) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory workspace = new();
            using var media = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false);
            string profile = Path.Combine(workspace.Path, "profile");
            string destination = Path.Combine(workspace.Path, "export");
            ArchivedThreadView thread = RateAndTagWindowFixture.View(media);
            ResourceId id = thread.Summary.Id;
            ResourceId second = id with { Thread = "51" };
            await RateAndTagWindowFixture.SeedAsync(profile, thread);
            if (collection)
                await RateAndTagWindowFixture.SeedAsync(profile, new ArchivedThreadView(
                    thread.Summary with { Id = second, Url = "https://offline.invalid/thread/51" },
                    [new CapturedPost("51", 0, PostFieldPresence.All, Html: "Second thread")]));

            using ProfileLease lease = ProfileLease.Acquire(profile);
            List<string> opened = [];
            ArchivePage page = new(token => ArchiveReader.OpenAsync(profile, token), (_, _) => Task.CompletedTask, opened.Add)
            {
                IsAvailable = true,
                LastExportDirectoryPreference = workspace.Path,
                ExportHistory = new ExportHistoryStore(profile, lease),
                CollectionExportHistory = new CollectionExportHistoryStore(profile, lease)
            };
            Window window = new() { Content = page };
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                window.Show();
                if (collection) await page.OpenExportForThreadsAsync([id, second], null);
                else await page.OpenExportForThreadAsync(id, null);
                Find<TextBox>("Destination").Text = destination;
                if (!collection)
                {
                    page.FindLegacyExportCandidatesAsync = async (_, _, token) =>
                    {
                        await Task.Delay(Timeout.Infinite, token);
                        return [];
                    };
                    Click("LegacyFind");
                    Assert.False(Find<Button>("Start").IsEnabled);
                    Click("Close");
                    await BooruTestSupport.WaitAsync(() => Find<Button>("Start").IsEnabled, "lookup cancellation");
                    Assert.Equal(Texts.T("archive.exportCancelled"), Find<TextBlock>("Status").Text);
                }
                Click("Start");
                await BooruTestSupport.WaitAsync(() => !page.IsExportRunning, "direct HTML export");
                Assert.True(string.IsNullOrEmpty(Find<TextBlock>("Error").Text));
                Assert.Equal(destination, page.LastCollectionExport?.Directory ?? page.LastExport?.Directory);
                Assert.EndsWith(destination, Find<ComboBox>("History").SelectedItem?.ToString());
                Assert.True(Find<Button>("Previous").IsEnabled);

                // Hold a valid inspection result until Escape has cancelled the operation.
                CancellationToken inspection = default;
                page.ExportInspectionCompletedForTests = token => { inspection = token; return release.Task; };
                Click("Previous");
                await BooruTestSupport.WaitAsync(() => inspection.CanBeCanceled, "folder inspection");
                Find<Button>("Close").RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                Assert.True(inspection.IsCancellationRequested);
                release.SetResult();
                await BooruTestSupport.WaitAsync(() => Find<Button>("Previous").IsEnabled, "inspection cancellation");
                Assert.Empty(opened);
                Assert.Equal(Texts.T("archive.exportCancelled"), Find<TextBlock>("Status").Text);
                Assert.True(string.IsNullOrEmpty(Find<TextBlock>("Error").Text));
                Assert.True(Find<Border>("Dialog").IsVisible);
                Assert.Equal(destination, page.LastCollectionExport?.Directory ?? page.LastExport?.Directory);

                page.ExportInspectionCompletedForTests = null;
                Click("Previous");
                await BooruTestSupport.WaitAsync(() => Find<Button>("Previous").IsEnabled, "folder retry");
                Assert.Equal(destination, Assert.Single(opened));
            }
            finally
            {
                release.TrySetResult();
                page.EndLifetime();
                window.Close();
            }

            T Find<T>(string suffix) where T : Control => Assert.IsType<T>(page.FindControl<T>("ArchiveExport" + suffix));
            void Click(string suffix) => Find<Button>(suffix).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });
}

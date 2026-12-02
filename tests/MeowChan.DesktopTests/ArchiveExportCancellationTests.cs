using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MeowChan.Archive;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ArchiveExportCancellationTests
{
    [Theory]
    [InlineData(false, false, "Close")]
    [InlineData(false, true, "HeaderClose")]
    [InlineData(true, false, "Escape")]
    [InlineData(true, true, "Close")]
    public void UpdateCancellationRespectsPublicationBoundary(bool collection, bool afterSwap, string cancelAction) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory workspace = new();
            using var media = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false);
            string profile = Path.Combine(workspace.Path, "profile");
            string destination = Path.Combine(workspace.Path, "export");
            ArchivedThreadView thread = RateAndTagWindowFixture.View(media);
            ResourceId id = thread.Summary.Id;
            ResourceId secondId = id with { Thread = "51" };
            ResourceId[] members = [id, secondId];
            await RateAndTagWindowFixture.SeedAsync(profile, thread);
            if (collection)
                await RateAndTagWindowFixture.SeedAsync(profile, new ArchivedThreadView(
                    thread.Summary with { Id = secondId, Url = "https://offline.invalid/thread/51" },
                    [new CapturedPost("51", 0, PostFieldPresence.All, Html: "Second thread")]));

            using ProfileLease lease = ProfileLease.Acquire(profile);
            ExportHistoryStore history = new(profile, lease);
            CollectionExportHistoryStore collectionHistory = new(profile, lease);
            ArchivePage page = new(token => ArchiveReader.OpenAsync(profile, token), (_, _) => Task.CompletedTask, _ => { })
            {
                IsAvailable = true,
                LastExportDirectoryPreference = workspace.Path,
                ExportHistory = history,
                CollectionExportHistory = collectionHistory
            };
            Window window = new() { Content = page };
            try
            {
                window.Show();
                if (collection) await page.OpenExportForThreadsAsync(members, null);
                else await page.OpenExportForThreadAsync(id, null);
                AssertCloseLabels("action.close");
                Find<TextBox>("Destination").Text = destination;
                Find<CheckBox>("Media").IsChecked = true;
                Click("Start");
                await BooruTestSupport.WaitAsync(() => !page.IsExportRunning, "the initial HTML export");
                var before = await InspectAsync(destination);
                Assert.Equal(1, before.Generation);
                Assert.Equal(before, await InspectHistoryAsync());
                Assert.Single(Directory.GetFiles(Path.Combine(destination, "media")));

                Find<RadioButton>("Update").IsChecked = true;
                Find<CheckBox>("Backup").IsChecked = true;
                // Removing media changes the observed fingerprint and requires preserving generation 1.
                Find<CheckBox>("Media").IsChecked = false;
                string journalPrefix = collection ? ".meowchan-collection-export-journal-" : ".meowchan-export-journal-";
                TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
                CancellationToken deadline = BooruComponentDispatcher.Cancellation;
                Action checkpoint = () =>
                {
                    reached.SetResult();
                    resume.Task.WaitAsync(deadline).GetAwaiter().GetResult();
                };
                Button cross = Find<Button>("HeaderClose");
                Button footer = Find<Button>("Close");
                bool finalizationProtected = false;
                cross.PropertyChanged += (_, change) =>
                {
                    if (change.Property != InputElement.IsEnabledProperty || cross.IsEnabled) return;
                    string? status = Find<TextBlock>("Status").Text;
                    KeyEventArgs escape = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
                    window.RaiseEvent(escape);
                    finalizationProtected = !footer.IsEnabled && page.IsExportRunning && escape.Handled
                        && Find<Border>("Dialog").IsVisible && Find<TextBlock>("Status").Text == status;
                };
                SetCheckpoint(checkpoint);
                try
                {
                    Click("Start");
                    await BooruTestSupport.WaitAsync(() => reached.Task.IsCompleted || !page.IsExportRunning, "the replacement checkpoint");
                    Assert.True(reached.Task.IsCompleted, Find<TextBlock>("Error").Text);
                    Assert.Single(Directory.GetFiles(workspace.Path, journalPrefix + (afterSwap ? "*.json" : "*.pending-*")));
                    var atCheckpoint = await InspectAsync(destination);
                    Assert.Equal(afterSwap ? 2 : 1, atCheckpoint.Generation);
                    if (!afterSwap) Assert.Equal(before, atCheckpoint);
                    Assert.True(cross.IsEnabled && footer.IsEnabled);
                    AssertCloseLabels("archive.exportCancel");
                    if (cancelAction == "Escape")
                    {
                        KeyEventArgs escape = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
                        footer.RaiseEvent(escape);
                        Assert.True(escape.Handled);
                    }
                    else Click(cancelAction);
                    Assert.Equal(Texts.T("archive.exportCancelling"), Find<TextBlock>("Status").Text);
                    resume.SetResult();
                    await BooruTestSupport.WaitAsync(() => !page.IsExportRunning, "the cancelled update to settle");

                    var after = await InspectAsync(destination);
                    Assert.Equal(atCheckpoint, after);
                    Assert.Equal(after, await InspectHistoryAsync());
                    Assert.Empty(Directory.GetFiles(workspace.Path, journalPrefix + "*"));
                    Assert.True(Find<Border>("Dialog").IsVisible);
                    Assert.True(Find<Button>("Previous").IsEnabled);
                    Assert.True(cross.IsEnabled && footer.IsEnabled);
                    AssertCloseLabels("action.close");
                    Assert.Equal(afterSwap, finalizationProtected);
                    Assert.True(string.IsNullOrEmpty(Find<TextBlock>("Error").Text));
                    Assert.Equal(afterSwap, Find<Button>("Open").IsEnabled);
                    Assert.Equal(afterSwap, page.ExportPrimaryIsClose);
                    if (afterSwap)
                    {
                        Assert.Equal(before.Id, after.Id);
                        Assert.NotEqual(before.Fingerprint, after.Fingerprint);
                        Assert.Empty(Directory.GetFiles(Path.Combine(destination, "media")));
                        string status;
                        string? backup;
                        if (collection)
                        {
                            var result = Assert.IsType<ArchiveCollectionHtmlExportResult>(page.LastCollectionExport);
                            Assert.Equal((after.Id, after.Generation), (result.Metadata!.ExportId, result.Metadata.Generation));
                            backup = result.BackupDirectory;
                            status = ArchivePage.ArchiveExportStatusText.CollectionResult(result).Render();
                        }
                        else
                        {
                            var result = Assert.IsType<ArchiveHtmlExportResult>(page.LastExport);
                            Assert.Equal((after.Id, after.Generation), (result.Metadata!.ExportId, result.Metadata.Generation));
                            backup = result.BackupDirectory;
                            status = ArchivePage.ArchiveExportStatusText.SingleResult(result).Render();
                        }
                        Assert.Equal(status, Find<TextBlock>("Status").Text);
                        Assert.Equal(before, await InspectAsync(Assert.IsType<string>(backup)));
                    }
                    else
                    {
                        Assert.Null(page.LastCollectionExport);
                        Assert.Null(page.LastExport);
                        Assert.Equal(Texts.T("archive.exportCancelled"), Find<TextBlock>("Status").Text);
                    }
                }
                finally
                {
                    resume.TrySetResult();
                    try { await BooruTestSupport.WaitAsync(() => !page.IsExportRunning, "replacement cleanup"); }
                    finally { SetCheckpoint(null); }
                }
            }
            finally
            {
                page.EndLifetime();
                window.Close();
            }

            T Find<T>(string suffix) where T : Control => Assert.IsType<T>(page.FindControl<T>("ArchiveExport" + suffix));
            void Click(string suffix) => Find<Button>(suffix).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void AssertCloseLabels(string key)
            {
                string label = Texts.T(key);
                Assert.Equal(label, Find<Button>("Close").Content);
                Assert.Equal(label, AutomationProperties.GetName(Find<Button>("HeaderClose")));
            }

            void SetCheckpoint(Action? callback)
            {
                if (collection && afterSwap) ArchiveCollectionExportFaults.AfterNewRename = callback;
                else if (collection) ArchiveCollectionExportFaults.BeforeJournalPublish = callback;
                else if (afterSwap) ArchiveExportFaults.AfterNewRename = callback;
                else ArchiveExportFaults.BeforeJournalPublish = callback;
            }

            async Task<(Guid Id, int Generation, string Fingerprint)> InspectAsync(string path)
            {
                if (collection)
                {
                    var inspection = await ArchiveCollectionHtmlExporter.InspectAsync(path, members);
                    Assert.False(inspection.RequiresBackup);
                    return (inspection.Metadata.ExportId, inspection.Metadata.Generation, inspection.ObservedFingerprint);
                }
                var single = await ArchiveHtmlExporter.InspectAsync(path, id);
                Assert.False(single.RequiresBackup);
                return (single.Metadata.ExportId, single.Metadata.Generation, single.ObservedFingerprint);
            }

            async Task<(Guid Id, int Generation, string Fingerprint)> InspectHistoryAsync()
            {
                if (collection)
                {
                    var (entry, inspection) = Assert.Single(await collectionHistory.ListVerifiedAsync(members));
                    Assert.Equal(destination, entry.Destination);
                    return (entry.ExportId, entry.Generation,
                        Assert.IsType<ArchiveCollectionExportInspection>(inspection).ObservedFingerprint);
                }
                var (single, verified) = Assert.Single(await history.ListVerifiedAsync(id));
                Assert.Equal(destination, single.Destination);
                return (single.ExportId, single.Generation, Assert.IsType<ArchiveExportInspection>(verified).ObservedFingerprint);
            }
        });
}

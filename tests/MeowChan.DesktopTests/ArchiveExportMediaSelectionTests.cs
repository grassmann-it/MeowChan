using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Archive;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ArchiveExportMediaSelectionTests
{
    [Fact]
    public void DetachedExportDialogsKeepTheirModeSelectionsIndependent() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory workspace = new();
        ArchivePage first = CreatePage();
        ArchivePage second = CreatePage();
        try
        {
            ResourceId id = new("4chan", "g", "42");
            await first.OpenExportForThreadAsync(id, null);
            RadioButton firstNew = Find<RadioButton>(first, "New");
            RadioButton firstUpdate = Find<RadioButton>(first, "Update");
            Assert.True(firstNew.IsChecked);
            firstUpdate.IsChecked = true;
            Assert.False(firstNew.IsChecked);

            await second.OpenExportForThreadAsync(id, null);
            RadioButton secondNew = Find<RadioButton>(second, "New");
            RadioButton secondUpdate = Find<RadioButton>(second, "Update");
            Assert.True(secondNew.IsChecked);
            Assert.True(firstUpdate.IsChecked);
            secondUpdate.IsChecked = true;
            Assert.False(secondNew.IsChecked);
            Assert.True(firstUpdate.IsChecked);

            firstNew.IsChecked = true;
            Assert.False(firstUpdate.IsChecked);
            Assert.True(secondUpdate.IsChecked);
        }
        finally
        {
            first.EndLifetime();
            second.EndLifetime();
        }

        ArchivePage CreatePage() => new(_ => throw new InvalidOperationException("The mode controls do not need an archive."),
            (_, _) => Task.CompletedTask, _ => { }) { IsAvailable = true, LastExportDirectoryPreference = workspace.Path };
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReopenedDialogUsesTheSelectedExportsMediaChoice(bool collection) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory workspace = new();
            using var media = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false);
            string profile = Path.Combine(workspace.Path, "profile");
            ArchivedThreadView thread = RateAndTagWindowFixture.View(media);
            ResourceId id = thread.Summary.Id;
            ResourceId secondId = id with { Thread = "51" };
            await RateAndTagWindowFixture.SeedAsync(profile, thread);
            if (collection)
            {
                var second = new ArchivedThreadView(thread.Summary with { Id = secondId, Url = "https://offline.invalid/thread/51" },
                    [new CapturedPost("51", 0, PostFieldPresence.All, Html: "Second thread")]);
                await RateAndTagWindowFixture.SeedAsync(profile, second);
            }

            string text = Path.Combine(workspace.Path, "text");
            string withMedia = Path.Combine(workspace.Path, "with-media");
            string noMediaChoice = Path.Combine(workspace.Path, "no-media-choice");
            string noOptions = Path.Combine(workspace.Path, "no-options");
            string markerName = collection ? ArchiveCollectionExportMetadataFile.Name : ArchiveExportMetadataFile.Name;
            await InSessionAsync(async page =>
            {
                await CreateAsync(page, text, includeMedia: false);
                await CreateAsync(page, noMediaChoice, includeMedia: false);
                await CreateAsync(page, noOptions, includeMedia: false);
                await CreateAsync(page, withMedia, includeMedia: true);
            });

            await RemoveMarkerPropertyAsync(noMediaChoice, "IncludeMedia");
            await RemoveMarkerPropertyAsync(noOptions, "Options");
            // The profile index is a destination hint. Its option can disagree with the inspected manifest.
            string indexPath = Path.Combine(profile, collection ? "collection-export-history.json" : "export-history.json");
            JsonNode index = JsonNode.Parse(await File.ReadAllTextAsync(indexPath))!;
            foreach (JsonNode? entry in index["Entries"]!.AsArray())
                entry!["Options"]!["IncludeMedia"] = true;
            await File.WriteAllTextAsync(indexPath, index.ToJsonString());

            await InSessionAsync(async page =>
            {
                CheckBox mediaOption = Find<CheckBox>(page, "Media");
                Assert.True(mediaOption.IsChecked);
                Assert.True(Find<RadioButton>(page, "New").IsChecked);
                Select(text);
                Find<RadioButton>(page, "Update").IsChecked = true;
                Find<CheckBox>(page, "Backup").IsChecked = true;
                Assert.False(mediaOption.IsChecked);
                await PublishAsync(page, text, 2, includeMedia: false);

                Select(withMedia);
                Assert.True(mediaOption.IsChecked);
                await PublishAsync(page, withMedia, 2, includeMedia: true);
                Select(noMediaChoice);
                Assert.False(mediaOption.IsChecked);
                await PublishAsync(page, noMediaChoice, 2, includeMedia: false);
                Select(noOptions);
                Assert.False(mediaOption.IsChecked);
                await PublishAsync(page, noOptions, 2, includeMedia: false);

                Select(text);
                Assert.False(mediaOption.IsChecked);
                mediaOption.IsChecked = true;
                await PublishAsync(page, text, 3, includeMedia: true);
                Select(noOptions);
                Assert.False(mediaOption.IsChecked);
                Select(text);
                Assert.True(mediaOption.IsChecked);

                void Select(string destination)
                {
                    ComboBox history = Find<ComboBox>(page, "History");
                    history.SelectedItem = Assert.Single(history.Items.Cast<object>(), item =>
                        item.ToString()!.EndsWith(destination, StringComparison.Ordinal));
                }
            });

            async Task InSessionAsync(Func<ArchivePage, Task> exercise)
            {
                using ProfileLease lease = ProfileLease.Acquire(profile);
                ArchivePage page = new(token => ArchiveReader.OpenAsync(profile, token), (_, _) => Task.CompletedTask, _ => { })
                {
                    IsAvailable = true,
                    LastExportDirectoryPreference = workspace.Path,
                    ExportHistory = new ExportHistoryStore(profile, lease),
                    CollectionExportHistory = new CollectionExportHistoryStore(profile, lease)
                };
                Window window = new() { Content = page };
                try
                {
                    window.Show();
                    if (collection) await page.OpenExportForThreadsAsync([id, secondId], null);
                    else await page.OpenExportForThreadAsync(id, null);
                    await exercise(page);
                }
                finally
                {
                    page.EndLifetime();
                    window.Close();
                }
            }

            async Task CreateAsync(ArchivePage page, string destination, bool includeMedia)
            {
                Find<TextBox>(page, "Destination").Text = destination;
                Find<CheckBox>(page, "Media").IsChecked = includeMedia;
                await PublishAsync(page, destination, 1, includeMedia);
            }

            async Task PublishAsync(ArchivePage page, string destination, int generation, bool includeMedia)
            {
                Assert.Equal(destination, Find<TextBox>(page, "Destination").Text);
                Find<Button>(page, "Start").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => !page.IsExportRunning, "the export to finish");
                string? published = page.LastCollectionExport?.Directory ?? page.LastExport?.Directory;
                Assert.True(destination == published, Find<TextBlock>(page, "Error").Text);

                string marker = Path.Combine(destination, markerName);
                JsonNode manifest = JsonNode.Parse(await File.ReadAllTextAsync(marker))!;
                Assert.Equal(generation, manifest["Generation"]!.GetValue<int>());
                Assert.Equal(includeMedia, manifest["Options"]!["IncludeMedia"]!.GetValue<bool>());
                string[] files = Directory.GetFiles(Path.Combine(destination, "media"));
                if (includeMedia)
                    Assert.Equal(await File.ReadAllBytesAsync(media.Asset.Path), await File.ReadAllBytesAsync(Assert.Single(files)));
                else Assert.Empty(files);
            }

            async Task RemoveMarkerPropertyAsync(string destination, string property)
            {
                string marker = Path.Combine(destination, markerName);
                JsonObject manifest = JsonNode.Parse(await File.ReadAllTextAsync(marker))!.AsObject();
                JsonObject owner = property == "Options" ? manifest : manifest["Options"]!.AsObject();
                Assert.True(owner.Remove(property));
                await File.WriteAllTextAsync(marker, manifest.ToJsonString());
            }
        });

    private static T Find<T>(ArchivePage page, string suffix) where T : Control =>
        Assert.IsType<T>(page.FindControl<T>("ArchiveExport" + suffix));
}

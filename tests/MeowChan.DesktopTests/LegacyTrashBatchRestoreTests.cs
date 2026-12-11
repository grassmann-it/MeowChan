using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class LegacyTrashBatchRestoreTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void RestoreSelectedRefreshesJournalAndReportsConflictsOrCancellation(bool cancel, bool conflict) =>
        BooruComponentDispatcher.Run(async () =>
        {
            if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) return;
            using var platform = BooruReviewTestPlatform.Enter();
            using var temp = new TempDirectory();
            var (profile, _) = await ArchiveCleanupTrashTests.SeedAsync(temp.Path);
            await using var host = new DesktopSessionHost(profile, []) { ReadKnownTrashProfiles = null };
            await host.StartAsync();
            var inventory = await host.PrepareArchiveCleanupTrashAsync([], default);
            var files = inventory.Files.Values.SelectMany(items => items).Where(file => file.Protections.Count == 0).ToArray();
            Assert.Equal(3, files.Length);
            var moved = await host.MoveArchiveCleanupToTrashAsync(inventory, files, [], [], false, null, default);
            Assert.Empty(moved.Errors);
            Assert.Equal(3, moved.Moved.Count);
            var firstRestored = new TaskCompletionSource<LegacyTrashEntry>(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            List<Guid> attempts = new();

            var actions = new LegacyTrashWindow.Actions(host.ReadLegacyTrashAsync, host.RecoverLegacyTrashAsync,
                async (entry, token) =>
                {
                    attempts.Add(entry.Id);
                    await host.RestoreLegacyTrashAsync(entry, token);
                    if (cancel && firstRestored.TrySetResult(entry)) await resume.Task;
                },
                (entry, protection, token) => throw new InvalidOperationException("The restore path must never purge."),
                host.PrepareLegacyTrashReturnAsync, host.ReturnLegacyTrashConflictAsync,
                host.PrepareLegacyTrashReleaseOriginalAsync, host.ReleaseLegacyTrashOriginalAsync,
                false, host.InspectLegacyTrashConflictAsync, host.FilterVisibleLegacyTrashAsync);
            var owner = new Window { Width = 1100, Height = 750 };
            using var bin = new LegacyTrashWindow(actions);
            owner.Show();
            Task completion = bin.ShowDialog(owner);
            try
            {
                var entries = Find<ListBox>("LegacyTrashEntries");
                Button restore = Find<Button>("LegacyTrashRestore");
                await BooruTestSupport.WaitAsync(() => entries.ItemCount == 3 && restore.IsEffectivelyEnabled, "trash loaded");

                if (!cancel)
                {
                    // Single restore first, then a batch that can include an occupied original path.
                    var entry = (LegacyTrashEntry)entries.Items[0]!;
                    Click(restore);
                    await BooruTestSupport.WaitAsync(() => entries.ItemCount == 2 && restore.IsEffectivelyEnabled, "single restore");
                    Assert.True(File.Exists(entry.OriginalPath));
                    var blocked = (LegacyTrashEntry)entries.Items[0]!;
                    if (conflict) File.WriteAllBytes(blocked.OriginalPath, [123, 45]);
                    SelectAll(entries);
                    Click(restore);
                    await BooruTestSupport.WaitAsync(() => entries.ItemCount == (conflict ? 1 : 0)
                        && Find<Button>("LegacyTrashClose").IsEffectivelyEnabled, "batch restore completed");
                    Assert.Equal(Texts.T("legacyTrash.restore.result", conflict ? 1 : 2, conflict ? 1 : 0, 0),
                        Find<TextBlock>("LegacyTrashStatus").Text);
                    var current = await host.ReadLegacyTrashAsync();
                    if (conflict)
                    {
                        Assert.Equal(Texts.T("legacyTrash.restore.conflicts", 1), Find<TextBlock>("LegacyTrashError").Text);
                        Assert.Equal(blocked.Id, Assert.Single(current).Id);
                        Assert.Equal(new byte[] { 123, 45 }, File.ReadAllBytes(blocked.OriginalPath));
                    }
                    else
                    {
                        Assert.Empty(current);
                        Assert.All(moved.Moved, restored => Assert.True(File.Exists(restored.OriginalPath)));
                    }
                    Assert.Equal(3, attempts.Distinct().Count());
                }
                else
                {
                    SelectAll(entries);
                    Click(restore);
                    var entry = await firstRestored.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    var cancelButton = Find<Button>("LegacyTrashCancelRestore");
                    Assert.True(cancelButton.IsEffectivelyVisible && cancelButton.IsEffectivelyEnabled);
                    Assert.Equal(Texts.T("legacyTrash.restore.progress", 1, 3), Find<TextBlock>("LegacyTrashStatus").Text);
                    Click(cancelButton);
                    resume.TrySetResult();
                    await BooruTestSupport.WaitAsync(() => entries.ItemCount == 2 && restore.IsEffectivelyEnabled, "canceled batch refreshed");
                    Assert.Equal(Texts.T("legacyTrash.restore.canceled", 1, 0, 2), Find<TextBlock>("LegacyTrashStatus").Text);
                    Assert.Equal(entry.Id, Assert.Single(attempts));
                    Assert.True(File.Exists(entry.OriginalPath));
                    Assert.Equal(2, (await host.ReadLegacyTrashAsync()).Count);
                }
            }
            finally
            {
                resume.TrySetResult();
                owner.Close();
                await completion;
            }

            T Find<T>(string id) where T : Control => Assert.Single(bin.GetVisualDescendants().OfType<T>(),
                control => control.Name == id || AutomationProperties.GetAutomationId(control) == id);
        });

    private static void SelectAll(ListBox list)
    {
        list.SelectedItems!.Clear();
        foreach (var entry in list.Items.OfType<LegacyTrashEntry>().ToArray()) list.SelectedItems!.Add(entry);
        Assert.Equal(list.ItemCount, list.SelectedItems!.Count);
    }

    private static void Click(Button button)
    {
        Assert.True(button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}

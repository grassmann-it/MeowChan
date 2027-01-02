using MeowChan.Desktop;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Transfer;
using static MeowChan.DesktopTests.ArchiveCleanupFixtures;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaPersonCleanupTests
{
    [Theory]
    [InlineData("")]
    [InlineData(".bak")]
    public void AssignedOwnersAreProtectedAndCorruptEvidenceInvalidatesConfirmation(string damagedCopy) =>
        BooruComponentDispatcher.Run(() => CheckCleanupAsync(damagedCopy));

    private static async Task CheckCleanupAsync(string damagedCopy)
    {
        // DesktopSessionHost publishes the profile's shortcut bindings on the UI
        // dispatcher. Keep that dispatcher alive across the asynchronous setup.
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string root = Path.Combine(temp.Path, "downloads");
        Config(profile, root);
        ResourceId bound = Id("100"), loose = Id("101"), unassigned = Id("102");
        foreach (ResourceId id in new[] { bound, loose, unassigned })
            Directory.CreateDirectory(DirectoryFor(root, id));
        await RegisterAsync(profile, root, bound, loose, unassigned);
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            MediaPersonStore people = new(profile, lease);
            MediaPerson person = new(Guid.NewGuid(), "Alex", null, []);
            Assert.True(PrivateMediaTagTarget.TryCreate(new AttachmentRevisionReference(bound, "100", 0,
                "att-v2:" + new string('a', 64)), "image", "original", TransferMediaRole.Original,
                new string('d', 64), out var target, out _));
            Assert.True(LocalMediaObservation.TryCreate(loose, DirectoryFor(root, loose), "image.png",
                new string('b', 64), 100, new string('e', 64), out var observation));
            using ProfileAdmissionToken writer = lease.Admission.EnterStoreWriter();
            people.SetAdmitted(person.PersonId, person, [new MediaTagSubject.Bound(target!)], true, 0, writer);
            people.SetAdmitted(person.PersonId, null, [new MediaTagSubject.Local(observation!, null)], true, 1, writer);
        }

        Assert.True(Avalonia.Threading.Dispatcher.UIThread.CheckAccess());
        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync();
        var preview = await host.PrepareArchiveCleanupAsync();
        Assert.True(preview.Complete);
        foreach (ResourceId protectedId in new[] { bound, loose })
        {
            var row = Assert.Single(preview.Rows, row => row.Id == protectedId);
            Assert.Equal(ArchiveCleanupEligibility.Protected, row.Eligibility);
            Assert.Contains(ArchiveCleanupReason.MediaPerson, row.Reasons);
        }
        var execution = await host.PrepareArchiveCleanupExecutionAsync(preview, [unassigned]);
        Assert.True(execution.CanExecute);
        string file = Path.Combine(profile, MediaPersonStore.FileName + damagedCopy);
        Assert.True(File.Exists(file));
        await File.WriteAllTextAsync(file, "{broken");
        var result = await host.ExecuteArchiveCleanupAsync(execution);
        Assert.Empty(result.DeletedThreads);
        Assert.False((await host.PrepareArchiveCleanupAsync()).Complete);
        Assert.Equal("{broken", await File.ReadAllTextAsync(file));
    }
}

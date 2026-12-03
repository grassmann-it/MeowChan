using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Transfer;

namespace MeowChan.Tests.GoalFixtures;

internal static class MediaPersonTransferFixture
{
    internal static readonly MediaPerson Person = new(Guid.Parse("0be5dd3c-801d-4c36-a604-1f3005a84342"),
        "FixturePrivatePerson", "FixturePrivateQualifier", ["FixturePrivateAlias"]);

    internal static void Assign(string profile, ProfileLease lease, MediaTagSubject subject)
    {
        MediaPersonStore store = new(profile, lease);
        using var admission = lease.Admission.EnterStoreWriter();
        Assert.Single(store.SetAdmitted(Person.PersonId, Person, [subject], true, 0, admission).Added);
        Assert.True(store.ReadSnapshot().Carries(Person.PersonId, subject));
    }

    internal static void Assign(NativeTransferArchiveFixture archive)
    {
        MediaAttachmentBinding binding = archive.StrictBinding;
        Assert.True(PrivateMediaTagTarget.TryCreate(binding.Reference, binding.Provider.MediaId, binding.Provider.Variant,
            TransferMediaRole.Original, binding.Actual.Sha256, out var target, out _));

        using ProfileLease lease = ProfileLease.Acquire(archive.ProfilePath);
        Assign(archive.ProfilePath, lease, new MediaTagSubject.Bound(target!));
    }

    internal static void AssertNoPersonDetails(string output)
    {
        Assert.DoesNotContain(MediaPersonStore.FileName, output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Person.PersonId.ToString("D"), output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Person.DisplayName, output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Person.Qualifier!, output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Assert.Single(Person.Aliases), output, StringComparison.OrdinalIgnoreCase);
    }
}

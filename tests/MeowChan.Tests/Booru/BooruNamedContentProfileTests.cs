using System.Text.Json;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Persistence;

namespace MeowChan.Tests;

public sealed class BooruNamedContentProfileTests
{
    [Fact]
    public void LegacyRulesSurviveNamedUpgradeAndSwitchAfterReopen()
    {
        using TempDirectory directory = new();
        string file = Path.Combine(directory.Path, BooruContentProfileStore.FileName);
        const string legacy = """
            {"schemaVersion":1,"revision":7,"settings":{"maximumRating":"sensitive","globalBlacklist":"cat",
              "sourceBlacklists":[{"sourceId":"danbooru","instanceId":"default","blacklist":"dog"}]}}
            """;
        File.WriteAllText(file, legacy);
        Guid work = Guid.NewGuid();
        using (ProfileLease lease = ProfileLease.Acquire(directory.Path))
        {
            BooruContentProfileStore store = new(lease);
            BooruContentProfileSnapshot initial = store.Load();
            BooruNamedContentProfile original = Assert.Single(initial.Profiles);
            Assert.Equal(BooruContentProfileStore.DefaultProfileId, original.Id);
            Assert.Equal(BooruPreviewTreatment.Show, original.Settings.SensitivePreviewTreatment);
            Assert.Equal(legacy, File.ReadAllText(file));
            using ProfileAdmissionToken writer = lease.Admission.EnterStoreWriter();
            BooruContentProfileSnapshot scalar = store.SaveEditAdmitted(new(initial, null, "kitten"), writer);
            Assert.Equal(1, Version(file));
            var alternate = new BooruNamedContentProfile(work, "Work", original.Settings with
            {
                MaximumRating = BooruPostClaimRating.General, SensitivePreviewTreatment = BooruPreviewTreatment.Hide
            });
            BooruContentProfileSnapshot upgraded = store.SaveProfilesAdmitted(new(scalar, work, [scalar.Profiles[0], alternate]), writer);
            Assert.Equal(2, Version(file));
            Assert.Equal(2, ProfileManifest.Inspect(directory.Path)[BooruContentProfileStore.FileName].Version);
            Assert.Equal(work, upgraded.ActiveProfileId);
            Assert.Equal(BooruContentReason.AboveRatingCeiling, upgraded.Filter.Evaluate(SensitivePost()).Reason);
        }

        using ProfileLease reopened = ProfileLease.Acquire(directory.Path);
        BooruContentProfileStore reloadedStore = new(reopened);
        BooruContentProfileSnapshot reloaded = reloadedStore.Load();
        Assert.Equal(work, reloaded.ActiveProfileId);
        Assert.Equal(BooruPreviewTreatment.Hide, reloaded.Settings.SensitivePreviewTreatment);
        using ProfileAdmissionToken change = reopened.Admission.EnterStoreWriter();
        BooruContentProfileSnapshot switched = reloadedStore.SwitchProfileAdmitted(
            BooruContentProfileStore.DefaultProfileId, reloaded.Revision, change);
        Assert.Equal("kitten", switched.Settings.GlobalBlacklist);
        Assert.Equal("dog", Assert.Single(switched.Settings.SourceBlacklists).Blacklist);
        Assert.True(switched.Filter.Evaluate(SensitivePost()).IsAllowed);
        Assert.Equal(BooruPreviewTreatment.Show, switched.Settings.SensitivePreviewTreatment);
        Assert.Throws<BooruContentRevisionException>(() => reloadedStore.SaveEditAdmitted(new(reloaded, null, "obsolete"), change));
        Assert.Equal("kitten", reloadedStore.Load().Settings.GlobalBlacklist);
    }

    [Fact]
    public void NamedMutationsRejectMissingChoiceAndInvalidProfilesWithoutChangingBytes()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        using ProfileAdmissionToken writer = lease.Admission.EnterStoreWriter();
        BooruContentProfileStore store = new(lease);
        string file = Path.Combine(directory.Path, BooruContentProfileStore.FileName);
        BooruNamedContentProfile first = new(Guid.NewGuid(), "Work",
            new(BooruPostClaimRating.General, "", []));
        Assert.Throws<BooruContentRevisionException>(() => store.SaveProfilesAdmitted(new(store.Load(), first.Id, [first]), writer));
        Assert.False(File.Exists(file));
        BooruContentProfileSnapshot chosen = store.SaveAdmitted(first.Settings, 0, writer);
        byte[] before = File.ReadAllBytes(file);
        Assert.Throws<ArgumentException>(() =>
            store.SaveProfilesAdmitted(new(chosen, first.Id, [first, first with { Id = Guid.NewGuid(), Name = "work" }]), writer));
        Assert.Throws<ArgumentException>(() =>
            store.SaveProfilesAdmitted(new(chosen, first.Id, [first with { Settings = first.Settings with
            { SensitivePreviewTreatment = (BooruPreviewTreatment)99 } }]), writer));
        Assert.Throws<ArgumentException>(() => store.SwitchProfileAdmitted(first.Id, chosen.Revision, writer));
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(99, true)]
    public void MalformedOrFutureNamedDocumentNeverReplacesRules(int version, bool future)
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        using ProfileAdmissionToken writer = lease.Admission.EnterStoreWriter();
        string file = Path.Combine(directory.Path, BooruContentProfileStore.FileName);
        string invalid = JsonSerializer.Serialize(new { schemaVersion = version, revision = 2, activeProfileId = Guid.NewGuid(), profiles = Array.Empty<object>() });
        File.WriteAllText(file, invalid);
        BooruContentProfileStore store = new(lease);
        Assert.Equal(future ? BooruContentProfileState.Unsupported : BooruContentProfileState.Unreadable, store.Load().State);
        Assert.False(store.Load().Filter.Evaluate(SensitivePost()).IsAllowed);
        Assert.Throws<BooruContentRevisionException>(() => store.SwitchProfileAdmitted(Guid.NewGuid(), 2, writer));
        Assert.Equal(invalid, File.ReadAllText(file));
    }

    private static BooruPostClaim SensitivePost() =>
        new("danbooru", "31", BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags, Rating: BooruPostClaimRating.Sensitive);

    private static int Version(string file)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(file));
        return document.RootElement.GetProperty("schemaVersion").GetInt32();
    }
}

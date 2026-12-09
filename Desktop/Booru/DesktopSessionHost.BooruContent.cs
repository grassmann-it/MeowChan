using System;
using System.Threading.Tasks;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Persistence;

namespace MeowChan.Desktop;

internal sealed partial class DesktopSessionHost
{
    internal BooruWorkspaceContent? BooruContent => (BooruServices ?? DisabledBooruWorkbenchServices)?.Content;

    /// <summary>The document for the content editor only.</summary>
    internal Task<BooruContentProfileSnapshot> ReadBooruContentForEditAsync() =>
        Task.Run(() => new BooruContentProfileStore(_profileLease).Load());

    internal Task<BooruContentProfileSnapshot> SaveBooruContentAsync(BooruContentEdit edit) =>
        ChangeBooruContentAsync((store, admission) => store.SaveEditAdmitted(edit, admission));

    internal Task<BooruContentProfileSnapshot> SaveBooruContentProfilesAsync(BooruContentProfilesEdit edit) =>
        ChangeBooruContentAsync((store, admission) => store.SaveProfilesAdmitted(edit, admission));

    internal Task<BooruContentProfileSnapshot> SwitchBooruContentProfileAsync(Guid id, long revision) =>
        ChangeBooruContentAsync((store, admission) => store.SwitchProfileAdmitted(id, revision, admission));

    private Task<BooruContentProfileSnapshot> ChangeBooruContentAsync(
        Func<BooruContentProfileStore, ProfileAdmissionToken, BooruContentProfileSnapshot> change) =>
        RunInteractiveWithAdmissionAsync(nameof(SaveBooruContentAsync), "profile", admission =>
        {
            // The profile also governs saved media when no Booru connector is running.
            BooruWorkspaceContent content = LocalMediaContent;
            BooruContentProfileSnapshot snapshot = change(new BooruContentProfileStore(_profileLease), admission);
            if (content.Snapshot.Revision != snapshot.Revision) content.Publish(snapshot);
            return Task.FromResult(snapshot);
        }, captureAfter: false);
}

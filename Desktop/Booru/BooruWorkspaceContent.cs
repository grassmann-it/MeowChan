using System;
using System.IO;
using System.Threading;
using System.Runtime.CompilerServices;
using MeowChan.Persistence;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruWorkspaceContent(BooruContentProfileSnapshot initial)
{
    private static readonly ConditionalWeakTable<ProfileLease, BooruWorkspaceContent> Profiles = new();

    internal static BooruWorkspaceContent ForProfile(ProfileLease lease) =>
        Profiles.GetValue(lease, static profile => new BooruWorkspaceContent(new BooruContentProfileStore(profile).Load()));

    private BooruContentProfileSnapshot _snapshot = initial;

    internal BooruContentProfileSnapshot Snapshot => Volatile.Read(ref _snapshot);
    internal bool HasChoice => Snapshot.State == BooruContentProfileState.Ready && Snapshot.Settings.MaximumRating.HasValue;
    internal bool HasGeneralOnlyCeiling => Snapshot is { State: BooruContentProfileState.Ready,
        Settings.MaximumRating: BooruPostClaimRating.General };
    internal event Action? Changed;

    internal void Publish(BooruContentProfileSnapshot snapshot)
    {
        Volatile.Write(ref _snapshot, snapshot);
        Changed?.Invoke();
        PreviewPresentationChanged?.Invoke();
    }

    internal bool Allows(BooruPostClaim post) => Snapshot.Filter.Evaluate(post).IsAllowed;
    internal bool Allows(BooruPostView post) => Allows(Snapshot.Filter, post);

    internal static bool Allows(BooruContentFilter? filter, BooruPostView post) =>
        Allows(filter, post.Post, post.Identity.InstanceId);

    internal static bool Allows(BooruContentFilter? filter, BooruPost metadata, string instanceId,
        BooruCatalogSnapshot? catalog = null)
    {
        try
        {
            // Signed scores cannot be represented by the backwards-compatible claim store.
            if (metadata.Score is < 0)
                metadata = metadata with { Score = null, Fields = metadata.Fields & ~BooruFieldPresence.Score };
            BooruPostClaim claim = BooruClaimMapper.MapContentProjection(metadata, metadata.Id.SourceId, instanceId);
            return catalog?.AllowsCachedClaim(claim, filter) ?? BooruContentFilter.Check(claim, filter).IsAllowed;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException or FormatException or OverflowException)
        {
            return false;
        }
    }
}

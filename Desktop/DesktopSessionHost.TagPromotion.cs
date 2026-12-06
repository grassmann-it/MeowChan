using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.Desktop;

internal sealed partial class DesktopSessionHost
{
    private static readonly TagRuleSet DirectTagMapping = new([]);

    internal Task<TagRulePreview> PreviewTagPromotionAsync(IReadOnlyList<TagRuleInput> inputs, long revision,
        Func<bool> current, CancellationToken token)
        => RunInteractiveAsync(nameof(PreviewTagPromotionAsync), "selected tags", () =>
        {
            EnsureReady();
            var store = EnsurePrivateTagStore();
            return Task.FromResult(_profileLease.RunExclusive(() =>
            {
                RequirePromotionTarget(current);
                CheckPromotionEvidence(inputs);
                return store.PreviewTagRules(DirectTagMapping, inputs, revision, token, promoteKinds: true);
            }));
        }, captureAfter: false);

    internal Task<TagRuleCommit> ApplyTagPromotionAsync(TagRulePreview preview, Func<bool> current, CancellationToken token)
    {
        MediaTagSubject[] subjects = preview.Projections.Select(row => row.Input.Subject).Distinct().ToArray();
        return WriteTagPromotionAsync(nameof(ApplyTagPromotionAsync), current, subjects, (store, admission) =>
        {
            CheckPromotionEvidence(preview.Projections.Select(row => row.Input));
            TagRuleCommit write = store.ApplyTagRulesAdmitted(preview, admission, token);
            return (write, write.Commit.Snapshot);
        }, token);
    }

    internal Task<PrivateTagCommit> UndoTagPromotionAsync(TagRuleUndo undo, Func<bool> current, CancellationToken token)
        => WriteTagPromotionAsync(nameof(UndoTagPromotionAsync), current, [], (store, admission) =>
        {
            PrivateTagCommit write = store.UndoTagRulesAdmitted(undo, admission, token);
            return (write, write.Snapshot);
        }, token);

    internal Task<TagRuleCommit> AddMediaTagEntryAsync(IReadOnlyList<string> names, IReadOnlyList<MediaTagSubject> subjects,
        long revision, Func<bool> current, CancellationToken token)
        => WriteTagPromotionAsync(nameof(AddMediaTagEntryAsync), current, subjects, (store, admission) =>
        {
            TagRuleInput[] inputs = subjects.SelectMany(subject => names.Select(name =>
                new TagRuleInput(name, subject, new TagRuleOrigin.Entered()))).ToArray();
            var preview = store.PreviewTagRules(DirectTagMapping, inputs, revision, token);
            TagRuleCommit write = store.ApplyTagRulesAdmitted(preview, admission, token, () => RequirePromotionTarget(current));
            return (write, write.Commit.Snapshot);
        }, token);

    internal Task<PrivateTagCommit> UndoMediaTagEntryAsync(TagRuleCommit entry, Func<bool> current, CancellationToken token)
        => WriteTagPromotionAsync(nameof(UndoMediaTagEntryAsync), current, [], (store, admission) =>
        {
            PrivateTagCommit write = store.UndoTagEntryAdmitted(entry, admission, token, () => RequirePromotionTarget(current));
            return (write, write.Snapshot);
        }, token);

    internal Task<TagReviewResult> AcceptTagPromotionAsync(TagRulePreview preview, MediaLibraryEntry entry,
        Func<bool> current, CancellationToken token)
        => WriteTagPromotionAsync(nameof(AcceptTagPromotionAsync), current,
            preview.Projections.Select(row => row.Input.Subject).Distinct().ToArray(), (store, admission) =>
            {
                if (MediaTagSubjects.Of(entry) is not { } target || preview.Projections.Any(row =>
                    MediaTagSubjects.WithoutRegistration(row.Input.Subject) != target))
                    throw new PrivateTagStoreException(PrivateTagStoreError.StaleTarget);
                CheckPromotionEvidence(preview.Projections.Select(row => row.Input));
                TagReviewResult result = SuggestionReviewStore(store).AcceptReviewAdmitted(Guid.NewGuid(), preview, admission, token);
                return (result, store.ReadSnapshot());
            }, token, ct => VerifyBoundPromotionAsync(entry, ct));

    internal Task<TagReviewResult> UndoTagReviewAsync(Guid decision, long revision, Func<bool> current, CancellationToken token)
        => WriteTagPromotionAsync(nameof(UndoTagReviewAsync), current, [], (store, admission) =>
        {
            TagReviewResult result = SuggestionReviewStore(store).UndoReviewAdmitted(Guid.NewGuid(), decision, revision, admission, token);
            return (result, store.ReadSnapshot());
        }, token);

    internal Task<TagReviewResult> RejectTagReviewAsync(StoredTagSuggestion row, long revision, Func<bool> current, CancellationToken token)
        => WriteTagPromotionAsync(nameof(RejectTagReviewAsync), current, [], (store, admission) =>
        {
            if (row.Confidence < Config.TagSuggestionConfidencePercent / 100.0)
                throw new TagSuggestionStoreException(TagSuggestionStoreError.StaleRevision);
            TagReviewResult result = SuggestionReviewStore(store).RejectReviewAdmitted(Guid.NewGuid(), row.Id, revision, admission, token);
            return (result, store.ReadSnapshot());
        }, token);

    private TagSuggestionStore SuggestionReviewStore(PrivateTagStore store) => new(_profileLease, privateTags: store)
    {
        Settings = new TagSuggestionSettings
        {
            ConfidenceThresholdPercent = Config.TagSuggestionConfidencePercent,
            StoreLimitMiB = Config.TagSuggestionStoreMiB
        }
    };

    private async Task VerifyBoundPromotionAsync(MediaLibraryEntry entry, CancellationToken token)
    {
        if (MediaTagSubjects.Of(entry) is not MediaTagSubject.Bound bound) return;
        var manifest = await OpenMediaManifestAsync(entry.Directory, token).ConfigureAwait(false);
        if (manifest.FindAttachmentBinding(bound.Target.Reference.RevisionKey) is not { } binding
            || binding.Reference != bound.Target.Reference || binding.AssetId != entry.AssetId
            || binding.Actual.Sha256 != entry.Sha256 || binding.Actual.Length != entry.Length)
            throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);
    }

    private Task<T> WriteTagPromotionAsync<T>(string action, Func<bool> current, IReadOnlyList<MediaTagSubject> subjects,
        Func<PrivateTagStore, ProfileAdmissionToken, (T Result, PrivateTagStoreSnapshot Snapshot)> change,
        CancellationToken token, Func<CancellationToken, Task>? verifyBound = null)
        => RunInteractiveWithAdmissionAsync(action, "selected tags", async admission =>
        {
            await _commands.WaitAsync(token).ConfigureAwait(false);
            try
            {
                EnsureReady();
                RequirePromotionTarget(current);
                await RevalidateLocalSubjectsAsync(subjects, token).ConfigureAwait(false);
                if (verifyBound is not null) await verifyBound(token).ConfigureAwait(false);
                T result;
                lock (_privateTagsSync)
                {
                    var store = EnsurePrivateTagStore();
                    result = _profileLease.RunExclusive(() =>
                    {
                        token.ThrowIfCancellationRequested();
                        RequirePromotionTarget(current);
                        var written = change(store, admission);
                        Volatile.Write(ref _publishedPrivateTags, new(PrivateTagLoadState.Ready, written.Snapshot, null));
                        return written.Result;
                    });
                }
                SignalChanged();
                return result;
            }
            finally { _commands.Release(); }
        });

    private static void RequirePromotionTarget(Func<bool> current)
    {
        if (!current()) throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);
    }

    private void CheckPromotionEvidence(IEnumerable<TagRuleInput> inputs)
    {
        MediaContentBoundary? boundary = null;
        HashSet<ResourceId> checkedResources = new();
        BooruCatalogSnapshot? catalog = null;
        Dictionary<BooruPostKey, (string? Asset, HashSet<BooruPostClaimTag> Tags)> tags = new();
        foreach (TagRuleInput input in inputs)
        {
            ResourceId resource = input.Resource;
            if (BooruMediaIdentity.IsBooruThread(resource) && checkedResources.Add(resource)
                && !(boundary ??= ReadLocalMediaBoundary()).Allows(resource))
                throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);
            if (input.Origin is TagRuleOrigin.Model model && model.Suggestion.Confidence < Config.TagSuggestionConfidencePercent / 100.0)
                throw new TagSuggestionStoreException(TagSuggestionStoreError.StaleRevision);
            if (input.Origin is not TagRuleOrigin.Booru source) continue;
            if (!BooruMediaIdentity.TryGetPostKey(resource, out var post))
                throw new PrivateTagStoreException(PrivateTagStoreError.InvalidTarget);
            if (!tags.TryGetValue(post, out var evidence))
            {
                catalog ??= ReadBooruCatalog();
                var record = catalog?.TryGetPost(post);
                if (record is null)
                    throw new PrivateTagStoreException(PrivateTagStoreError.StaleTarget);
                tags.Add(post, evidence = (record.LocalAssetId, record.Post.Tags.ToHashSet()));
            }
            if (input.Subject is not MediaTagSubject.Local local || evidence.Asset != local.Observation.AssetId
                || !evidence.Tags.Contains(new(input.OriginalName, source.Category)) || source.GeneralIsExplicit != HasExplicitBooruGeneral(post))
                throw new PrivateTagStoreException(PrivateTagStoreError.StaleTarget);
        }
    }

    // The Danbooru and Moebooru adapters fall back to Unknown, not General. Mixed/flat providers cannot prove General.
    internal static bool HasExplicitBooruGeneral(BooruPostKey post) => post.SourceId is "danbooru" or "aibooru" or "konachan" or "yandere";
}

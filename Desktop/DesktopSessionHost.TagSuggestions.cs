using System.Collections.Generic;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Tags;

namespace MeowChan.Desktop;

internal sealed partial class DesktopSessionHost
{
    internal Task<TagSuggestionAvailability> LoadTagSuggestionAvailabilityAsync(CancellationToken token)
        => RunInteractiveAsync(nameof(LoadTagSuggestionAvailabilityAsync), "profile", () =>
        {
            token.ThrowIfCancellationRequested();
            EnsureReady();
            return Task.FromResult(new TagSuggestionStore(_profileLease).GetAvailability());
        }, captureAfter: false);

    internal Task<(long Revision, int ThresholdPercent, IReadOnlyList<StoredTagSuggestion> Rows, Guid? Undo)> LoadTagSuggestionsAsync(
        string sha256, long length, CancellationToken token, MediaTagSubject? subject = null)
        => RunInteractiveWithAdmissionAsync(nameof(LoadTagSuggestionsAsync), "profile", async admission =>
        {
            await _commands.WaitAsync(token).ConfigureAwait(false);
            try
            {
                EnsureReady();
                lock (_privateTagsSync)
                {
                    _privateTagStore ??= new(_profileLease.ProfileDirectory, _profileLease, _privateTagLimits);
                    TagSuggestionStore store = SuggestionReviewStore(_privateTagStore);
                    TagSuggestionSettings settings = store.Settings;
                    TagSuggestionSnapshot snapshot = store.RecoverReviewAdmitted(admission, token);
                    Guid? undo = null;
                    if (subject is not null)
                    {
                        var latest = snapshot.Events.GroupBy(item => item.SuggestionId).ToDictionary(group => group.Key, group => group.Last().OperationId);
                        undo = snapshot.Reviews.LastOrDefault(review => review is { Kind: TagReviewKind.Accept, Status: TagReviewStatus.Completed }
                            && review.PrivateChange?.Target.MatchesOccurrence(subject) == true
                            && review.SuggestionIds().All(id => latest.GetValueOrDefault(id) == review.OperationId))?.OperationId;
                    }
                    return (snapshot.Revision, settings.ConfidenceThresholdPercent, snapshot.ReviewFor(sha256, length, settings.ConfidenceThreshold), undo);
                }
            }
            finally { _commands.Release(); }
        }, captureAfter: false);
}

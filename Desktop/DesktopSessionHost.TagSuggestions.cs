using System.Collections.Generic;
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

    internal Task<(long Revision, int ThresholdPercent, IReadOnlyList<StoredTagSuggestion> Rows)> LoadTagSuggestionsAsync(
        string sha256, long length, CancellationToken token)
        => RunInteractiveWithAdmissionAsync(nameof(LoadTagSuggestionsAsync), "profile", async admission =>
        {
            await _commands.WaitAsync(token).ConfigureAwait(false);
            try
            {
                EnsureReady();
                lock (_privateTagsSync)
                {
                    _privateTagStore ??= new(_profileLease.ProfileDirectory, _profileLease, _privateTagLimits);
                    TagSuggestionSettings settings = new()
                    {
                        ConfidenceThresholdPercent = Config.TagSuggestionConfidencePercent,
                        StoreLimitMiB = Config.TagSuggestionStoreMiB
                    };
                    TagSuggestionStore store = new(_profileLease, privateTags: _privateTagStore) { Settings = settings };
                    TagSuggestionSnapshot snapshot = store.RecoverReviewAdmitted(admission, token);
                    return (snapshot.Revision, settings.ConfidenceThresholdPercent, snapshot.ReviewFor(sha256, length, settings.ConfidenceThreshold));
                }
            }
            finally { _commands.Release(); }
        }, captureAfter: false);
}

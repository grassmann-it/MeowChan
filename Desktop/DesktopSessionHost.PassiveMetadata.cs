using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Ratings;

namespace MeowChan.Desktop;

internal sealed partial class DesktopSessionHost
{
    private readonly TaskCompletionSource _passiveMetadataReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    // Optional corrupt indexes stay feature-local. Destructive commands still revalidate their complete
    // on-disk protection sets; these passive indexes are never authority for deletion or file consumption.
    private void InitializePassiveMetadata()
    {
        try { lock (_favoritesSync) LoadFavoritesIfNeeded(); }
        catch (Exception error) when (MetadataReadError(error))
        {
            _favoriteReadError = error;
            _logger.Warning(error, "The passive favorite index is unavailable.");
        }
        try
        {
            lock (_ratingsSync)
            {
                _ratingsStore = new(_profileLease.ProfileDirectory, _profileLease);
                PublishMediaRatingIndexes(_ratingsStore);
            }
        }
        catch (Exception error) when (MetadataReadError(error))
        {
            // Do not poison the authoritative loader: the first destructive command still gets the exact
            // disk validation error and must refuse deletion before touching files.
            _ratingReadError = error;
            _logger.Warning(error, "The passive rating index is unavailable.");
        }
        // Passive first view for the archive; a damaged index publishes Unavailable, never an empty list.
        GetPrivateTagSnapshot();
        ReadAndPublishMediaPersons(notify: false);
        Volatile.Write(ref _passiveMetadataInitialized, true);
        _passiveMetadataReady.TrySetResult();
    }

    internal async Task WaitForPassiveMetadataAsync(CancellationToken token)
    {
        if (Volatile.Read(ref _passiveMetadataInitialized)) return;
        Task completed = await Task.WhenAny(_passiveMetadataReady.Task, StartAsync()).WaitAsync(token).ConfigureAwait(false);
        await completed.ConfigureAwait(false);
    }

    private static bool MetadataReadError(Exception error)
        => error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException;
}

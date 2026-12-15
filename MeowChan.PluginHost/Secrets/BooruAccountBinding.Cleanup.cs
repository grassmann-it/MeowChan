using MeowChan.Secrets;

namespace MeowChan.PluginHost.Secrets;

internal readonly record struct BooruAccountCleanupStatus(int PendingSlots, bool Unavailable);

internal sealed partial class BooruAccountBinding
{
    internal Task<BooruAccountCleanupStatus> GetCleanupStatusAsync(CancellationToken token) =>
        Task.Run(() => InspectCleanup(retry: false, token), token);

    internal Task<BooruAccountCleanupStatus> RetryCleanupAsync(CancellationToken token) =>
        Task.Run(() => InspectCleanup(retry: true, token), token);

    private BooruAccountCleanupStatus InspectCleanup(bool retry, CancellationToken token)
    {
        string[] slots;
        try { slots = BooruAccountSelection.ListSlots(_lease); }
        catch (Exception error) when (IsProfileFailure(error)) { return new(0, true); }

        int pendingSlots = 0;
        bool unavailable = false;
        foreach (string slot in slots)
        {
            token.ThrowIfCancellationRequested();
            bool pending = false;
            try
            {
                pending = BooruAccountSelection.Read(_lease, slot).PendingDeletion.Length != 0;
                if (retry && pending) pending = ForSlot(slot).RetrySlotCleanup();
            }
            catch (Exception error) when (IsProfileFailure(error)) { unavailable = true; }
            if (pending) pendingSlots++;
        }
        return new(pendingSlots, unavailable);
    }

    private bool RetrySlotCleanup()
    {
        // Share the slot's mutation lock with save and revoke. A retry only touches detached keys.
        lock (_mutations)
        {
            BooruAccountSelection selection;
            lock (_gate)
            {
                if (!_active || !_lease.IsHeld)
                    throw new InvalidOperationException("The profile account is unavailable.");
                ForgetSelection();
                if (!TryReadReference(out selection))
                    throw new InvalidOperationException("The profile account is unavailable.");
            }

            if (selection.PendingDeletion.Length == 0) return false;
            // A previous session may have stopped between recording the deletion and removing the legacy reference.
            if (_slot == BooruAccountScope.LegacyDanbooruSlot && BooruSecretReference.Read(_lease) is Guid legacy
                && selection.PendingDeletion.Contains(legacy))
                ChangeLegacyReference(legacy, null);
            return Clean(selection) is not null;
        }
    }
}

using MeowChan.PluginHost.Secrets;

namespace MeowChan.Desktop.Booru;

internal static class BooruWatcherPresentation
{
    internal static bool PausedBySession(BooruWatcherView watcher, bool sessionPaused) =>
        sessionPaused && watcher.Status is BooruWatcherStatus.Active or BooruWatcherStatus.Cooldown;

    internal static string? AccountProblem(BooruAccountStatus? status, string? errorCode)
    {
        if (status is { } account)
        {
            switch (account.State)
            {
                case BooruAccountState.StoreLocked:
                    return "booru.accounts.locked";
                case BooruAccountState.StoreUnavailable:
                case BooruAccountState.StoreDisabled:
                    return "booru.accounts.storeUnavailable";
                case BooruAccountState.ProfileUnavailable:
                    return "booru.accounts.unavailable";
                case BooruAccountState.Ready when account.Grants.HasFlag(BooruAccountGrant.Watcher):
                    break;
                default:
                    return "downloads.watcher.accountRequired";
            }
        }
        return errorCode switch
        {
            "account_required" => "downloads.watcher.accountRequired",
            BooruCodes.AccountUnavailable => "booru.failure.booru-account-unavailable",
            "http-401" or "http-403" => "booru.accounts.rejected",
            _ => null
        };
    }
}

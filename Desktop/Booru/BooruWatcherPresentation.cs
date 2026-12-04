using MeowChan.PluginHost.Secrets;

namespace MeowChan.Desktop.Booru;

internal static class BooruWatcherPresentation
{
    internal static BooruWatcherStatus Status(BooruWatcherStatus status, bool blocked, bool sessionPaused) => status switch
    {
        BooruWatcherStatus.Active or BooruWatcherStatus.Cooldown when blocked => BooruWatcherStatus.Error,
        BooruWatcherStatus.Active or BooruWatcherStatus.Cooldown when sessionPaused => BooruWatcherStatus.Paused,
        _ => status
    };

    internal static string? AccountProblem(BooruWatcherView watcher, string? grantProblem) =>
        grantProblem ?? AccountProblem(status: null, watcher.ErrorCode);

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

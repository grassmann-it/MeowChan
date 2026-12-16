namespace MeowChan.Desktop.Feedback;

public enum ToastPosition { BottomRight, TopRight, BottomCenter }
public enum ToastLevel { Important, IncludeSuccesses, All }

internal enum ToastTopic { Downloads, Library, Sources, Application }
internal enum ToastImportance { Important, Success, Information }
internal enum FeedbackChannel { Toast, Banner }

internal static class ToastPolicy
{
    /// <summary>
    /// One visible channel per event: one-time information, success and short undo notices use toasts;
    /// warnings, errors and repeated/multi-message notices use the top shell banner.
    /// </summary>
    internal static FeedbackChannel SelectChannel(FeedbackCategory category, int occurrenceCount = 1) =>
        category is FeedbackCategory.Error or FeedbackCategory.Warning || occurrenceCount > 1
            ? FeedbackChannel.Banner
            : FeedbackChannel.Toast;

    /// <summary>
    /// One-time important decisions with an explicit action (such as an available update or "What's new") stay
    /// visible until dismissed or acted on; short undo/restore actions and routine completions expire normally.
    /// </summary>
    internal static bool PersistsActionToast(string operation, FeedbackCategory category, bool hasAction, bool essential = false)
    {
        if (category == FeedbackCategory.Error) return true;
        if (!hasAction || essential || operation == "archive.reveal") return false;
        return Classify(operation, category, hasAction) == ToastImportance.Important;
    }

    internal static bool Allows(Config config, string operation, FeedbackCategory category, bool hasAction,
        bool essential = false)
    {
        if (essential) return true;
        if (!SessionFeedbackStore.AllowsPopup(config, category)) return false;
        ToastLevel level = TopicFor(operation) switch
        {
            ToastTopic.Downloads => config.DownloadToastLevel,
            ToastTopic.Library => config.LibraryToastLevel,
            ToastTopic.Sources => config.SourceToastLevel,
            _ => config.ApplicationToastLevel
        };
        ToastImportance classification = Classify(operation, category, hasAction);
        return classification == ToastImportance.Important || level == ToastLevel.All
            || (classification == ToastImportance.Success && level == ToastLevel.IncludeSuccesses);
    }

    internal static ToastImportance Classify(string operation, FeedbackCategory category, bool hasAction)
    {
        if (category is FeedbackCategory.Error or FeedbackCategory.Warning) return ToastImportance.Important;
        if (operation is "about.whatsNew" or "profile.upgrade.completed" or "setup.done") return ToastImportance.Important;
        if (category == FeedbackCategory.Success) return ToastImportance.Success;
        return hasAction ? ToastImportance.Important : ToastImportance.Information;
    }

    internal static ToastTopic TopicFor(string operation)
    {
        if (operation == "media.retry") return ToastTopic.Downloads;
        int separator = operation.IndexOf('.');
        string prefix = separator < 0 ? operation : operation[..separator];
        return prefix switch
        {
            "downloads" or "download" or "watch" or "selection" or "admission" or "board" or "boardAdmission" or "archiveOnce"
                or "drop" or "targets" => ToastTopic.Downloads,
            "archive" or "gallery" or "reader" or "video" or "media" or "tagging" or "phash" or "import"
                or "favorites" => ToastTopic.Library,
            "booru" or "plugins" => ToastTopic.Sources,
            _ => ToastTopic.Application
        };
    }
}

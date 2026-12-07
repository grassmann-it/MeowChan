namespace MeowChan.Desktop.Feedback;

public enum ToastPosition { BottomRight, TopRight, BottomCenter }
public enum ToastLevel { Important, IncludeSuccesses, All }

internal enum ToastTopic { Downloads, Library, Sources, Application }
internal enum ToastImportance { Important, Success, Information }

internal static class ToastPolicy
{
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
        // Release notes are optional reading even when the toast offers a button to open them.
        if (operation == "about.whatsNew") return ToastImportance.Information;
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

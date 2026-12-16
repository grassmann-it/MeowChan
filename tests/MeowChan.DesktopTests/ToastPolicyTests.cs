using Avalonia.Controls.Notifications;
using MeowChan.Desktop;
using MeowChan.Desktop.Feedback;

namespace MeowChan.DesktopTests;

public sealed class ToastPolicyTests
{
    [Theory]
    [InlineData("about.whatsNew", false, true)]
    [InlineData("profile.upgrade.completed", true, false)]
    [InlineData("setup.done", true, false)]
    public void FirstRunAndUpgradeToastsAppearAtTheDefaultLevel(string operation, bool success, bool hasAction)
    {
        Config config = new();
        FeedbackCategory category = success ? FeedbackCategory.Success : FeedbackCategory.Information;
        Assert.Equal(ToastLevel.Important, config.ApplicationToastLevel);
        Assert.True(ToastPolicy.Allows(config, operation, category, hasAction));
        config.ShowInformationNotifications = false;
        Assert.False(ToastPolicy.Allows(config, operation, category, hasAction));
    }

    [Theory]
    [InlineData(ToastLevel.Important, false, false)]
    [InlineData(ToastLevel.IncludeSuccesses, true, false)]
    [InlineData(ToastLevel.All, true, true)]
    public void LevelsAreIndependentAndACompletionLinkDoesNotMakeRoutineWorkImportant(ToastLevel level, bool success, bool information)
    {
        Config config = new() { DownloadToastLevel = level };
        Assert.Equal(success, ToastPolicy.Allows(config, "downloads.completed", FeedbackCategory.Success, hasAction: true));
        Assert.Equal(success, ToastPolicy.Allows(config, "watch.copy-all-links", FeedbackCategory.Success, hasAction: false));
        Assert.Equal(information, ToastPolicy.Allows(config, "drop.empty", FeedbackCategory.Information, hasAction: false));
        Assert.False(ToastPolicy.Allows(config, "media.queue.add", FeedbackCategory.Success, hasAction: true));
        Assert.False(ToastPolicy.Allows(config, "booru.watcher.queued", FeedbackCategory.Success, hasAction: false));
        Assert.True(ToastPolicy.Allows(config, "targets.check", FeedbackCategory.Error, hasAction: false));
        Assert.True(ToastPolicy.Allows(config, "downloads.confirmLocation.progress", FeedbackCategory.Information, hasAction: true));
        config.ShowInformationNotifications = false;
        Assert.True(ToastPolicy.Allows(config, "watch.removal", FeedbackCategory.Information, hasAction: true, essential: true));
        Assert.False(ToastPolicy.Allows(config, "downloads.confirmLocation.progress", FeedbackCategory.Information, hasAction: true));
    }

    [Fact]
    public void LegacyProfileMigratesEveryLevelOnceAndKeepsExplicitSystemPreferences()
    {
        using TempDirectory directory = new();
        File.WriteAllText(Path.Combine(directory.Path, "settings.json"), """
            {"PreferenceDefaultsRevision":3,"DownloadToastLevel":2,"LibraryToastLevel":1,"SourceToastLevel":2,
             "ApplicationToastLevel":1,"SystemNotificationDefaultsVersion":1,"SystemNotifyDownloads":true}
            """);
        Config config = Config.LoadConfig(directory.Path);
        Assert.Equal(Config.CurrentPreferenceDefaultsRevision, config.PreferenceDefaultsRevision);
        Assert.Equal(ToastLevel.Important, config.DownloadToastLevel);
        Assert.Equal(ToastLevel.Important, config.LibraryToastLevel);
        Assert.Equal(ToastLevel.Important, config.SourceToastLevel);
        Assert.Equal(ToastLevel.Important, config.ApplicationToastLevel);
        Assert.True(config.SystemNotifyDownloads);
        Assert.Equal(ToastPosition.BottomRight, config.ToastPosition);
        Assert.Equal(3, config.ToastVisibleCount);

        config.LibraryToastLevel = ToastLevel.IncludeSuccesses;
        config.ToastPosition = ToastPosition.BottomCenter;
        config.ToastVisibleCount = 6;
        config.ToastMinimumWidth = 250;
        config.ToastMaximumWidth = 520;
        Config copy = new();
        copy.CopyFrom(config.Clone());
        copy.SaveConfig(directory.Path);
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Equal(config.LibraryToastLevel, loaded.LibraryToastLevel);
        Assert.Equal(config.ToastPosition, loaded.ToastPosition);
        Assert.Equal(config.ToastVisibleCount, loaded.ToastVisibleCount);
        Assert.Equal(config.ToastMinimumWidth, loaded.ToastMinimumWidth);
        Assert.Equal(config.ToastMaximumWidth, loaded.ToastMaximumWidth);
        Assert.True(loaded.SystemNotifyDownloads);
    }

    [Theory]
    [InlineData((int)FeedbackCategory.Information, 1, (int)FeedbackChannel.Toast)]
    [InlineData((int)FeedbackCategory.Success, 1, (int)FeedbackChannel.Toast)]
    [InlineData((int)FeedbackCategory.Warning, 1, (int)FeedbackChannel.Banner)]
    [InlineData((int)FeedbackCategory.Error, 1, (int)FeedbackChannel.Banner)]
    [InlineData((int)FeedbackCategory.Warning, 3, (int)FeedbackChannel.Banner)]
    [InlineData((int)FeedbackCategory.Error, 2, (int)FeedbackChannel.Banner)]
    [InlineData((int)FeedbackCategory.Information, 2, (int)FeedbackChannel.Banner)]
    public void SelectChannelRoutesOneTimeInfoAndSuccessToToastAndWarningsErrorsOrRepeatsToBanner(
        int categoryValue, int count, int expectedValue)
    {
        Assert.Equal((FeedbackChannel)expectedValue, ToastPolicy.SelectChannel((FeedbackCategory)categoryValue, count));
    }

    [Theory]
    [InlineData("update.available", (int)FeedbackCategory.Information, true, false, true)]
    [InlineData("about.whatsNew", (int)FeedbackCategory.Information, true, false, true)]
    [InlineData("update.available", (int)FeedbackCategory.Information, false, false, false)]
    [InlineData("watch.removed", (int)FeedbackCategory.Information, true, true, false)]
    [InlineData("media.trash.undo", (int)FeedbackCategory.Success, true, true, false)]
    [InlineData("archive.reveal", (int)FeedbackCategory.Information, true, false, false)]
    [InlineData("downloads.completed", (int)FeedbackCategory.Success, true, false, false)]
    [InlineData("media.queue.add", (int)FeedbackCategory.Success, true, false, false)]
    [InlineData("target.open", (int)FeedbackCategory.Error, true, false, true)]
    public void PersistentActionPolicyKeepsImportantDecisionsOpenAndExpiresShortUndosAndCompletions(
        string operation, int categoryValue, bool hasAction, bool essential, bool expected)
    {
        Assert.Equal(expected, ToastPolicy.PersistsActionToast(operation, (FeedbackCategory)categoryValue, hasAction, essential));
    }

    [Fact]
    public void ToastDurationChecksErrorBeforeActionAndSupportsPersistentActionToasts()
    {
        Config.FeedbackLimitOptions options = new(15, 6, 3, 8, 400, 480);
        Assert.Null(ToastDuration.For(NotificationType.Error, 20, hasAction: true));
        Assert.Null(ToastDuration.For(NotificationType.Error, 20, hasAction: true, options));
        Assert.Null(ToastDuration.For(NotificationType.Information, 20, hasAction: true, persistAction: true));
        Assert.Null(ToastDuration.For(NotificationType.Information, 20, hasAction: true, options, persistAction: true));
        Assert.Equal(ToastDuration.Action, ToastDuration.For(NotificationType.Information, 20, hasAction: true, persistAction: false));
        Assert.Equal(TimeSpan.FromSeconds(15), ToastDuration.For(NotificationType.Information, 20, hasAction: true, options, persistAction: false));
    }
}

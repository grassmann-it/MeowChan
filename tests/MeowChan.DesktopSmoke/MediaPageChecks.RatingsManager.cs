using Avalonia.Controls;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;

namespace MeowChan.DesktopSmoke;

internal static partial class MediaPageChecks
{
    private static async Task RatingsManagerEntryAsync(MainWindow owner, string profile)
    {
        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await using MainWindow shell = new(host);
        shell.Show(owner);
        await UntilAsync(() => host.State == DesktopSessionState.Ready && shell.FindControl<Button>("AddUrlButton")!.IsEnabled);
        SmokeNavigation.GoTo(shell, MainWindow.WorkspacePage.Archive);
        ArchivePage page = shell.ArchivePage;
        await UntilAsync(() => page.IsEffectivelyVisible && page.FindControl<Button>("ArchiveTagManage")?.IsEnabled == true);
        Task tagsClosed = page.OpenTagManagerAsync();
        string before = Texts.Language;
        try
        {
            await UntilAsync(() => page.TagManagerWindow?.IsVisible == true);
            TagManagerDialog tags = page.TagManagerWindow!;
            Button manage = tags.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "TagManagerManageRatings");
            await UntilAsync(() => manage.IsEffectivelyVisible && manage.IsEnabled);
            Require(CommandCatalog.Get("media.rating.manage").Scope == CommandScope.Dialog,
                "Saved ratings maintenance must be scoped to the tag manager dialog.");
            Texts.SetLanguage(before == "de" ? "en" : "de");
            await UntilAsync(() => ToolTip.GetTip(manage)?.ToString()?.StartsWith(CommandCatalog.Label("media.rating.manage"), StringComparison.Ordinal) == true);
            manage.Focus();
            SmokeActionClick.Execute(manage);
            await UntilAsync(() => tags.OwnedWindows.OfType<MediaRatingsManagerDialog>().Any(dialog => dialog.IsVisible));
            MediaRatingsManagerDialog ratings = tags.OwnedWindows.OfType<MediaRatingsManagerDialog>().Single(dialog => dialog.IsVisible);
            try
            {
                Require(ReferenceEquals(ratings.Owner, tags) && tags.IsVisible,
                    "Saved ratings must open over the tag manager.");
                Require(ratings.Title == CommandCatalog.Label("media.rating.manage"), "The ratings dialog kept its previous language.");
            }
            finally { ratings.Close(); }
            await UntilAsync(() => manage.IsFocused);
        }
        finally
        {
            Texts.SetLanguage(before);
            page.TagManagerWindow?.Close();
            await tagsClosed.WaitAsync(Deadline);
        }
    }
}

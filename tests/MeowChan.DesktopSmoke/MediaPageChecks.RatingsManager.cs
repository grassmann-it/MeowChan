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
        await UntilAsync(() => page.IsEffectivelyVisible && !page.IsBusy && page.FindControl<ListBox>("ArchiveThreads")?.ItemCount == 2
            && page.FindControl<Button>("ArchiveTagManage")?.IsEffectivelyEnabled == true);
        Button origin = page.FindControl<Button>("ArchiveTagManage")!;
        Require(ReferenceEquals(page.ResolveTagManagerOwner(origin), shell) && !shell.OwnedWindows.Any(child => child.IsVisible),
            "The archive must own the tag manager without another dialog in front: "
            + string.Join(", ", shell.OwnedWindows.Where(child => child.IsVisible).Select(child => child.GetType().Name)));
        Task tagsClosed = page.OpenTagManagerAsync(origin);
        Require(!tagsClosed.IsCompleted, "The ready archive refused to open the tag manager.");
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
                string title = CommandCatalog.Label("media.rating.manage").TrimEnd('…', '.');
                Require(ratings.Title == title, $"The ratings dialog must show '{title}', got '{ratings.Title}'.");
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

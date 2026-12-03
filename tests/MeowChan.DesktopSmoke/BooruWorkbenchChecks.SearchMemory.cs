using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Persistence;
using MeowChan.Testing;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopSmoke;

internal static partial class BooruWorkbenchChecks
{
    private static async Task SearchMemoryJourneyAsync(MainWindow owner)
    {
        string profile = TemporaryWorkspacePaths.CreateDirectory("booru-search-memory-");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        BooruSearchMemoryStore store = new(lease);
        BooruUiHarness fixture = new();
        fixture.Serve(pages: 1);
        BooruContentSettings settings = new(BooruPostClaimRating.Sensitive, string.Empty, []);
        BooruWorkspaceContent content = new(new(BooruContentProfileState.Ready, settings, new BooruContentFilter(1, settings)));
        BooruWorkbenchServices services = new(fixture.Search, fixture.Queue, fixture.Watchers, fixture.Previews, fixture.Clock) { Content = content };
        using BooruPage page = new(services);
        page.View.AttachSearchMemory(store);
        Window window = new() { Content = page, Width = 1280, Height = 750, MinWidth = 340, ShowInTaskbar = false };
        try
        {
            window.Show(owner);
            await SettleAsync(window);
            await page.ActivateAsync();
            TextBox search = FindById<TextBox>(page, BooruWorkbenchView.InputName);
            Button submit = FindById<Button>(page, BooruWorkbenchView.SubmitName);
            Button history = FindById<Button>(page, "BooruSearchHistory");
            Button pins = FindById<Button>(page, "BooruPinnedSearchTags");
            search.Text = "landscape";
            await Program.WaitUntilAsync(() => submit.IsEnabled && history.IsEffectivelyVisible && pins.IsEffectivelyVisible);
            SmokeActionClick.Execute(submit);
            await Program.WaitUntilAsync(() => page.Model.Search.View.ExecutedQuery == "landscape" && !page.Model.Search.View.IsBusy);
            int requests = fixture.ProviderRequests;

            SmokeActionClick.Execute(pins);
            Window pinDialog = await DialogAsync("BooruPinnedSearchTagsDialog");
            TextBox tag = FindById<TextBox>(pinDialog, "BooruPinnedSearchTagsTag");
            tag.Text = "red_fox";
            Button pin = FindById<Button>(pinDialog, "BooruPinnedSearchTagsPin");
            await Program.WaitUntilAsync(() => tag.IsKeyboardFocusWithin && pin.IsEnabled);
            SmokeActionClick.Execute(pin);
            ListBox pinned = FindById<ListBox>(pinDialog, "BooruPinnedSearchTagsList");
            await Program.WaitUntilAsync(() => Equals(pinned.SelectedItem, "red_fox"));
            Button useTag = FindById<Button>(pinDialog, "BooruPinnedSearchTagsUse");
            await NativeFeatureCheckpoint.HoldAsync("booru-pinned-search-tags", pinDialog, null, tag, pinned, useTag);
            SmokeActionClick.Execute(useTag);
            await Program.WaitUntilAsync(() => !pinDialog.IsVisible && search.Text == "landscape red_fox");
            Require(fixture.ProviderRequests == requests, "Pin management or using a pin dispatched a provider request.");

            SmokeActionClick.Execute(history);
            Window historyDialog = await DialogAsync("BooruSearchHistoryDialog");
            ListBox entries = FindById<ListBox>(historyDialog, "BooruSearchHistoryList");
            await Program.WaitUntilAsync(() => Equals(entries.SelectedItem, "landscape"));
            await NativeFeatureCheckpoint.HoldAsync("booru-search-history", historyDialog, null, entries,
                FindById<Button>(historyDialog, "BooruSearchHistoryUse"), FindById<Button>(historyDialog, "BooruSearchHistoryClear"));
            content.SetPreviewPrivacy(true);
            await Program.WaitUntilAsync(() => !historyDialog.IsVisible && !history.IsEffectivelyVisible && !pins.IsEffectivelyVisible);
            search.Text = "private_fixture";
            await Program.WaitUntilAsync(() => submit.IsEnabled);
            SmokeActionClick.Execute(submit);
            await Program.WaitUntilAsync(() => page.Model.Search.View.ExecutedQuery == "private_fixture" && !page.Model.Search.View.IsBusy);
            Require(fixture.ProviderRequests == requests + 1, "Preview privacy did not keep the ordinary explicit source request.");
            content.SetPreviewPrivacy(false);
            window.Width = 400;
            await SettleAsync(window);
            Button overflow = FindById<Button>(page, BooruWorkbenchView.SearchOverflowName);
            await Program.WaitUntilAsync(() => overflow.IsEffectivelyVisible && !history.IsEffectivelyVisible);
            MenuFlyout menu = (MenuFlyout)overflow.Flyout!;
            menu.ShowAt(overflow);
            MenuItem localHistory = menu.Items.OfType<MenuItem>().Single(item => item.Name == "BooruSearchHistoryOverflow");
            await Program.WaitUntilAsync(() => localHistory.IsEffectivelyVisible);
            SmokeActionClick.Execute(localHistory);
            menu.Hide();
            historyDialog = await DialogAsync("BooruSearchHistoryDialog");
            entries = FindById<ListBox>(historyDialog, "BooruSearchHistoryList");
            await Program.WaitUntilAsync(() => entries.ItemsSource is string[]);
            Require(entries.ItemCount == 1 && Equals(entries.SelectedItem, "landscape"), "The narrowed toolbar exposed a private query or lost ordinary history.");
            entries.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            await Program.WaitUntilAsync(() => !historyDialog.IsVisible && search.Text == "landscape" && search.IsKeyboardFocusWithin);
            Require(fixture.ProviderRequests == requests + 1, "History selection submitted a source request.");
        }
        finally { window.Close(); }
        Console.WriteLine("SMOKE Booru search memory: ordinary completion, draft-only pinned tag, privacy hides and skips history, compact overflow and Enter restore the public draft.");

        async Task<Window> DialogAsync(string id)
        {
            await Program.WaitUntilAsync(() => window.OwnedWindows.Any(dialog => dialog.IsVisible && AutomationProperties.GetAutomationId(dialog) == id));
            return window.OwnedWindows.Single(dialog => dialog.IsVisible && AutomationProperties.GetAutomationId(dialog) == id);
        }
    }
}

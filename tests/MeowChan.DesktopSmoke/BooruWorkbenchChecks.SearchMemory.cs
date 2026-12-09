using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Persistence;
using MeowChan.PluginSdk;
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
        fixture.Search.OnSearch = (query, number, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, number, true, BooruUiFixtures.Post("101"),
                BooruUiFixtures.Post("102", rating: BooruRating.Sensitive))));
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
            Button options = FindById<Button>(page, BooruWorkbenchView.SearchOverflowName);
            MenuFlyout menu = (MenuFlyout)options.Flyout!;
            search.Text = "landscape";
            await Program.WaitUntilAsync(() => submit.IsEnabled && options.IsEffectivelyVisible);
            SmokeActionClick.Execute(submit);
            await Program.WaitUntilAsync(() => page.Model.Search.View.ExecutedQuery == "landscape" && !page.Model.Search.View.IsBusy);
            int requests = fixture.ProviderRequests;

            await OpenMemoryAsync("BooruPinnedSearchTagsOverflow");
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

            await OpenMemoryAsync("BooruSearchHistoryOverflow");
            Window historyDialog = await DialogAsync("BooruSearchHistoryDialog");
            ListBox entries = FindById<ListBox>(historyDialog, "BooruSearchHistoryList");
            await Program.WaitUntilAsync(() => Equals(entries.SelectedItem, "landscape"));
            await NativeFeatureCheckpoint.HoldAsync("booru-search-history", historyDialog, null, entries,
                FindById<Button>(historyDialog, "BooruSearchHistoryUse"), FindById<Button>(historyDialog, "BooruSearchHistoryClear"));
            content.SetPreviewPrivacy(true);
            await Program.WaitUntilAsync(() => !historyDialog.IsVisible);
            menu.ShowAt(options);
            try
            {
                Require(!menu.Items.OfType<MenuItem>().Any(item => item.Name is "BooruSearchHistoryOverflow" or "BooruPinnedSearchTagsOverflow"),
                    "The search options exposed memory actions in privacy mode.");
            }
            finally { menu.Hide(); }
            search.Text = "private_fixture";
            await Program.WaitUntilAsync(() => submit.IsEnabled);
            SmokeActionClick.Execute(submit);
            await Program.WaitUntilAsync(() => page.Model.Search.View.ExecutedQuery == "private_fixture" && !page.Model.Search.View.IsBusy);
            Require(fixture.ProviderRequests == requests + 1, "Preview privacy did not keep the ordinary explicit source request.");
            content.SetPreviewPrivacy(false);
            window.Width = 400;
            await SettleAsync(window);
            await OpenMemoryAsync("BooruSearchHistoryOverflow");
            historyDialog = await DialogAsync("BooruSearchHistoryDialog");
            entries = FindById<ListBox>(historyDialog, "BooruSearchHistoryList");
            await Program.WaitUntilAsync(() => entries.ItemsSource is string[]);
            Require(entries.ItemCount == 1 && Equals(entries.SelectedItem, "landscape"), "The narrowed toolbar exposed a private query or lost ordinary history.");
            entries.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            await Program.WaitUntilAsync(() => !historyDialog.IsVisible && search.Text == "landscape" && search.IsKeyboardFocusWithin);
            Require(fixture.ProviderRequests == requests + 1, "History selection submitted a source request.");

            window.Width = 1280;
            page.View.SetResultView(BooruResultView.Grid, save: false);
            await SettleAsync(window);
            await RequirePreviewAsync("102", BooruPreviewTreatment.Show);
            Program.CaptureWindow(window, "smoke-booru-preview-shown.png");

            var privacy = FindById<ToggleButton>(page, "BooruPreviewPrivacy");
            SmokeActionClick.Execute(privacy);
            await RequirePreviewAsync("102", BooruPreviewTreatment.Blur);
            Program.CaptureWindow(window, "smoke-booru-preview-blurred.png");
            SmokeActionClick.Execute(privacy);
            await RequirePreviewAsync("102", BooruPreviewTreatment.Show);

            BooruContentSettings hidden = settings with { SensitivePreviewTreatment = BooruPreviewTreatment.Hide };
            content.Publish(new(BooruContentProfileState.Ready, hidden, new BooruContentFilter(2, hidden)));
            await RequirePreviewAsync("101", BooruPreviewTreatment.Show);
            await RequirePreviewAsync("102", BooruPreviewTreatment.Hide);
            Program.CaptureWindow(window, "smoke-booru-preview-hidden.png");
            Require(page.Model.Search.View.Rows.Length == 2 && fixture.ProviderRequests == requests + 1,
                "Preview treatments changed the rating permission or submitted another source request.");

            async Task OpenMemoryAsync(string itemName)
            {
                menu.ShowAt(options);
                try
                {
                    MenuItem? item = null;
                    await Program.WaitUntilAsync(() =>
                    {
                        item = menu.Items.OfType<MenuItem>().SingleOrDefault(entry => entry.Name == itemName);
                        return item is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true };
                    }, () => $"The search options did not expose {itemName}.");
                    SmokeActionClick.Execute(item!);
                }
                finally { menu.Hide(); }
            }
        }
        finally { window.Close(); }
        Console.WriteLine("SMOKE Booru search memory: ordinary completion, draft-only pinned tag, privacy hides and skips history, compact overflow and Enter restore the public draft.");
        Console.WriteLine("SMOKE Booru preview treatments: authorized fixture pictures shown, blurred under session privacy, and selectively hidden by the content profile.");

        Task RequirePreviewAsync(string postId, BooruPreviewTreatment treatment) => Program.WaitUntilAsync(() =>
        {
            Image? image = Controls(page).OfType<Image>().SingleOrDefault(control =>
                AutomationProperties.GetAutomationId(control) == "BooruPreview:" + postId);
            if (image?.GetVisualParent() is not Border picture
                || image.GetVisualAncestors().OfType<BooruPreviewPresentation>().SingleOrDefault()?.Treatment != treatment)
                return false;
            if (treatment == BooruPreviewTreatment.Hide)
                return image.Source == null && !image.IsEffectivelyVisible && picture.Opacity == 0;
            if (!image.IsEffectivelyVisible || image.Bounds.Width <= 0 || image.Source == null) return false;
            return treatment switch
            {
                BooruPreviewTreatment.Show => picture.Effect is null && picture.Opacity == 1,
                BooruPreviewTreatment.Blur => picture.Effect is BlurEffect && picture.Opacity < 1,
                _ => false
            };
        }, () => $"Post {postId} did not get its {treatment} preview presentation.");

        async Task<Window> DialogAsync(string id)
        {
            await Program.WaitUntilAsync(() => window.OwnedWindows.Any(dialog => dialog.IsVisible && AutomationProperties.GetAutomationId(dialog) == id));
            return window.OwnedWindows.Single(dialog => dialog.IsVisible && AutomationProperties.GetAutomationId(dialog) == id);
        }
    }
}

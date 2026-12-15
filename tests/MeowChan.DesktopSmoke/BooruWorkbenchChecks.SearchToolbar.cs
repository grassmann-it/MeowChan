using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Styling;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.Desktop.WorkViews;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopSmoke;

internal static partial class BooruWorkbenchChecks
{
    internal static async Task RunSearchToolbarAsync(MainWindow owner)
    {
        if (Environment.GetEnvironmentVariable("MEOWCHAN_BOORU_SEARCH_MEMORY_ONLY") == "1")
        {
            await SearchMemoryJourneyAsync(owner);
            return;
        }
        string shots = Environment.GetEnvironmentVariable("MEOWCHAN_BOORU_SHOTS") ?? AppContext.BaseDirectory;
        Directory.CreateDirectory(shots);
        await CheckSixSourceToolbarAsync(owner, shots);
        await CaptureToolbarReferencesAsync(owner, shots);
        await CheckSearchRowResizeAsync(owner, shots);
    }

    private static async Task CheckSixSourceToolbarAsync(MainWindow owner, string shots)
    {
        string language = Texts.Language;
        BooruUiHarness h = new();
        BooruContentSettings settings = new(BooruPostClaimRating.Sensitive, string.Empty, []);
        BooruWorkspaceContent content = new(new(BooruContentProfileState.Ready, settings, new BooruContentFilter(1, settings)));
        BooruWorkbenchServices primary = new(h.Search, h.Queue, h.Watchers, h.Previews, h.Clock) { Content = content };
        h.Watchers.CatalogUsage = new(80, 2, 100);
        BooruWorkbenchServices[] sources =
        [
            primary, Source("e621", "e621", "e621.net"), Source("e926", "e926", "e926.net"),
            Source("konachan", "Konachan (konachan.com)", "konachan.com"), Source("yandere", "yande.re", "yande.re"),
            Source("safebooruorg", "Safebooru (safebooru.org) · A deliberately long source instance", "safebooru.org")
        ];
        using BooruPage page = new(primary, sources);
        Window window = new() { Width = 1380, Height = 850, MinWidth = 340, Content = page, ShowInTaskbar = false };
        try
        {
            window.Show(owner);
            window.Activate();
            await SettleAsync(window);
            await page.ActivateAsync();
            await SettleAsync(window);
            ComboBox picker = FindById<ComboBox>(page, "BooruSourcePicker");
            ComboBox mode = FindById<ComboBox>(page, BooruWorkbenchView.ModeName);
            TextBox input = FindById<TextBox>(page, BooruWorkbenchView.InputName);
            Button submit = FindById<Button>(page, BooruWorkbenchView.SubmitName);
            Button cancel = FindById<Button>(page, BooruWorkbenchView.CancelName);
            Button overflow = FindById<Button>(page, BooruWorkbenchView.SearchOverflowName);
            Control row = FindById<Control>(page, "BooruSearchToolbar");
            MenuFlyout menu = (MenuFlyout)overflow.Flyout!;
            ComboBoxItem[] items = picker.Items.OfType<ComboBoxItem>().ToArray();
            ComboBoxItem e926 = items.Single(item => Equals(item.Content, "e926"));
            ComboBoxItem longSource = items.Single(item => item.Content is string { Length: > 40 });
            Require(items.Length == 6 && input.IsFocused, "The six-source toolbar did not open with search input focus.");
            int searches = 0;
            foreach (ThemeVariant theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                string prefix = "toolbar-" + theme.Key.ToString()!.ToLowerInvariant();
                window.RequestedThemeVariant = theme;
                Texts.SetLanguage("en");
                await ResizeAsync(1920);
                picker.SelectedItem = e926;
                input.Text = "landscape rating:s";
                await SettleAsync(window);
                CheckRow(picker, mode, input, submit, overflow);
                Require(input.Bounds.Width >= 320, "The wide search row did not reserve 320 DIP for the query.");
                await ResizeAsync(1380);
                CheckRow(picker, input, submit, overflow);
                Require(!mode.IsEffectivelyVisible, "The mode must move into Filter before the field gets narrower.");
                Require(input.Bounds.Width >= 320 && overflow.IsEffectivelyVisible
                    && AutomationProperties.GetName(overflow) == Texts.T("booru.toolbar.filterActive"),
                    "The e926 filter lost its active rating.");
                foreach (WorkView view in new[] { WorkView.Barebones, WorkView.Simple, WorkView.Advanced })
                {
                    page.ApplyWorkView(view, viewChanged: true);
                    await SettleAsync(window);
                    Require(picker.IsEffectivelyVisible && overflow.IsEffectivelyVisible,
                        "The source picker or filter disappeared: " + view);
                }
                Require(input.Focus(NavigationMethod.Tab), "The search field could not take keyboard focus.");
                Capture(window, shots, prefix + "-1380-e926");
                picker.IsDropDownOpen = true;
                await Program.WaitUntilAsync(() => picker.IsDropDownOpen && items.All(item => item.IsEffectivelyVisible && item.Bounds.Width > 0));
                Require(longSource.Bounds.Width > picker.Bounds.Width, "The open source list clipped its long entry to the closed picker width.");
                Require(longSource.PointToScreen(default).X >= window.PointToScreen(default).X,
                    "The wide source popup extends to the left of the Booru window.");
                await CaptureOpenToolbarPopupAsync(window, shots, prefix + "-1380-sources");
                picker.IsDropDownOpen = false;
                await Program.WaitUntilAsync(() => !picker.IsDropDownOpen && page.Model.Search.View.Input == "landscape rating:s");

                foreach (int width in new[] { 760, 640, 420 })
                {
                    input.Text = width == 760 ? string.Empty : "landscape rating:s";
                    await ResizeAsync(width);
                    CheckRow(picker, input, submit, overflow);
                    Require(input.Bounds.Width >= 160 && !mode.IsEffectivelyVisible,
                        "The Booru search row did not preserve the input and the expected search mode control.");
                    Require(overflow.Focus(NavigationMethod.Tab), "The overflow button could not take keyboard focus.");
                    menu.ShowAt(overflow);
                    await Program.WaitUntilAsync(() => menu.IsOpen);
                    Require(menu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, Texts.T("booru.ui.mode.tags"))),
                        "The filter must offer mode choices when the picker is hidden.");
                    if (width == 760)
                        Require(!menu.Items.OfType<MenuItem>().Any(item => ((string?)AutomationProperties.GetAutomationId(item)) == "booru.search.download-all"),
                            "The empty query offered a download of the entire search.");
                    await CaptureOpenToolbarPopupAsync(window, shots, prefix + $"-{width}-overflow");
                    menu.Hide();
                    await Program.WaitUntilAsync(() => !menu.IsOpen && overflow.IsFocused);
                }

                await ResizeAsync(340);
                picker.SelectedItem = longSource;
                input.Text = "landscape";
                await SettleAsync(window);
                CheckRow(picker, input, submit, overflow);
                Require(SearchLayoutBounds(page.View.Tabs, window).Bottom < SearchLayoutBounds(input, window).Top && input.Bounds.Width >= 160,
                    "At 340 DIP the search must stay below the tab strip and keep its editable width.");
                Capture(window, shots, prefix + "-340-wrap");
                Require(sources.Sum(source => ((FakeBooruSearchPort)source.Search).Requests) == searches && h.Watchers.Checks == 0,
                    "Resize, source selection or menu use called a provider before search.");

                Texts.SetLanguage("de");
                FakeBooruSearchPort search = (FakeBooruSearchPort)((ComboBoxItem)picker.SelectedItem!).Tag!;
                search.OnSearch = (_, _, token) => new TaskCompletionSource<BooruCallResult<BooruResultPage>>().Task.WaitAsync(token);
                Task pending = page.Model.Search.SubmitAsync();
                await Program.WaitUntilAsync(() => cancel.IsEffectivelyVisible && page.Model.Search.View.IsBusy);
                await SettleAsync(window);
                CheckRow(picker, input, cancel, overflow);
                Require(!submit.IsEffectivelyVisible, "Cancel must use the search action slot.");
                Capture(window, shots, prefix + "-340-de-busy");
                page.Model.Search.Cancel();
                await pending;
                searches++;

                Texts.SetLanguage("en");
                picker.SelectedItem = e926;
                await ResizeAsync(1920);
                CheckRow(picker, mode, input, submit, overflow);
                Require(overflow.IsEffectivelyVisible && !cancel.IsEffectivelyVisible && input.Bounds.Width >= 320,
                    "The wide toolbar did not recover after resizing and canceling.");
            }

            void CheckRow(params Control[] controls)
            {
                Rect toolbar = SearchLayoutBounds(row, window).Inflate(0.5);
                Rect? previous = null;
                foreach (Control control in controls)
                {
                    Rect box = SearchLayoutBounds(control, window);
                    Require(control.IsEffectivelyVisible && box.Width > 0 && toolbar.Contains(box), $"{control.Name} {box} falls outside {toolbar}.");
                    if (previous is { } left)
                        Require(Math.Abs(box.Left - left.Right - 6) <= 1 && Math.Abs(box.Center.Y - left.Center.Y) <= 1,
                            $"{control.Name} {box} does not follow {left} in the search row.");
                    previous = box;
                }
                Require(previous is { } end && Math.Abs(end.Right - toolbar.Right) <= 1,
                    "The search row does not use all available width.");
            }

            async Task ResizeAsync(int width)
            {
                window.Width = width;
                await Program.WaitUntilAsync(() => Math.Abs(window.ClientSize.Width - width) <= 1);
                await SettleAsync(window);
            }
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(language);
            await SettleAsync(owner);
        }

        BooruWorkbenchServices Source(string id, string name, string host) =>
            new(new FakeBooruSearchPort { ProviderId = id, ProviderName = name }, h.Queue, h.Watchers, h.Previews, h.Clock)
            {
                Content = content,
                Source = new(id, name, new Uri("https://" + host), SourceCapabilities.PostSearch, [], [], new("1", []))
                {
                    BooruProfile = new([], new(4, ["s"]), [], [], 750, 75)
                }
            };
    }

    private static async Task CaptureOpenToolbarPopupAsync(Window window, string shots, string name)
    {
        // Native X11 popup windows sit above the Avalonia visual tree. Capture the client rectangle from the private display.
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_XVFB") != "1"
            || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MEOWCHAN_BOORU_SHOTS"))) return;
        TaskCompletionSource frame = new(TaskCreationOptions.RunContinuationsAsynchronously);
        window.RequestAnimationFrame(_ => window.RequestAnimationFrame(_ => frame.TrySetResult()));
        await frame.Task.WaitAsync(TimeSpan.FromSeconds(5));
        PixelPoint position = window.PointToScreen(default);
        PixelSize pixels = PixelSize.FromSize(window.ClientSize, window.RenderScaling);
        string path = Path.Combine(shots, "booru-" + name + ".png");
        ProcessStartInfo info = new("import") { UseShellExecute = false };
        foreach (string arg in new[] { "-window", "root", "-crop", $"{pixels.Width}x{pixels.Height}+{position.X}+{position.Y}", "+repage", path })
            info.ArgumentList.Add(arg);
        using Process capture = Process.Start(info)!;
        await capture.WaitForExitAsync();
        Require(capture.ExitCode == 0, "Private Xvfb toolbar capture failed: " + name);
        Console.WriteLine("SMOKE booru screenshot: " + path);
    }

    private static async Task CaptureToolbarReferencesAsync(MainWindow window, string shots)
    {
        string initialTheme = window.SessionHost.Config.Theme;
        try
        {
            await WorkViewCaptures.ResizeAsync(window, 1380, 850);
            foreach (string theme in new[] { "Light", "Dark" })
            {
                await WorkViewCaptures.SetThemeAsync(window, theme);
                string prefix = "toolbar-" + theme.ToLowerInvariant();
                await SmokeNavigation.GoToAsync(window, MainWindow.WorkspacePage.Sources);
                SourcesPage sources = (SourcesPage)window.FindControl<ContentControl>("SourcesPageHost")!.Content!;
                await sources.ActivateAsync(SourcesPluginsFilter.Sources);
                await SettleAsync(window);
                Capture(window, shots, prefix + "-sources-reference");
                await sources.ActivateAsync(SourcesPluginsFilter.AllPlugins);
                await SettleAsync(window);
                Capture(window, shots, prefix + "-plugins-reference");
                await SmokeNavigation.GoToAsync(window, MainWindow.WorkspacePage.Archive);
                await SettleAsync(window);
                await Program.WaitUntilAsync(() => !window.ArchivePage.IsBusy);
                Capture(window, shots, prefix + "-archive-reference");
            }
        }
        finally
        {
            await WorkViewCaptures.SetThemeAsync(window, initialTheme);
        }
    }
}

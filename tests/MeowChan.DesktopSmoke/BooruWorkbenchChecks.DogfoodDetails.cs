using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.PluginHost.Http;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopSmoke;

internal static partial class BooruWorkbenchChecks
{
    private static async Task CaptureDogfoodDetailsAsync(MainWindow owner, string shots)
    {
        Directory.CreateDirectory(shots);
        Texts.SetLanguage("en");
        string[] names = ["mountains", "lake", "clouds", "pine_tree", "sunset", "scenery", "reflection", "wildflowers",
            "hiking_trail", "rocky_shore", "blue_sky", "outdoors", "backlighting", "orange_sky", "water", "wide_angle",
            "evergreen", "golden_hour", "snow_peak", "wind", "late_summer", "alpine_meadow"];
        BooruPostView[] posts = new[] { 10, 120 }.Select(count =>
        {
            string id = count.ToString();
            BooruPost original = BooruUiFixtures.Post(id, rating: BooruRating.Questionable, score: 35).Post;
            BooruTag[] tags = new[] {
                new BooruTag("northwind_studio", BooruTagCategory.Artist),
                new BooruTag("alpine_field_notes", BooruTagCategory.Copyright),
                new BooruTag("juniper", BooruTagCategory.Character),
                new BooruTag("hand_painted", BooruTagCategory.Unknown),
                new BooruTag("highres", BooruTagCategory.Meta)
            }.Concat(Enumerable.Range(0, count - 5).Select(i => new BooruTag(
                i < names.Length ? names[i] : names[i % names.Length] + "_" + (i / names.Length + 1),
                BooruTagCategory.General))).ToArray();
            return BooruPostView.From(new BooruPost(original.Id, BooruFieldPresence.All, original.PostUrl,
                new DateTimeOffset(2026, 12, 13, 15, 30, 0, TimeSpan.Zero), BooruRating.Questionable, "q", 35, 3,
                tags, [new(BooruMediaRole.Preview, original.Media!.First().Url, ".png", null, 640, 482),
                    new(BooruMediaRole.Original, original.Media!.Last().Url, ".png", 1_234_567, 2048, 1543)],
                "https://example.org/alpine-field-notes", false, false));
        }).ToArray();
        Dictionary<Uri, byte[]> images = posts.ToDictionary(post => post.PreviewUrl!,
            _ => DanbooruStub.Png(640, 482, 0xFF4A90D9, 102));
        SourceDescription source = new(BooruUiFixtures.Source, "Danbooru", new Uri("https://danbooru.donmai.us/"),
            SourceCapabilities.PostSearch | SourceCapabilities.Previews, [],
            [new("cdn.donmai.us", HttpHostPurpose.PreviewMedia)], new("1", []));
        using BooruSidebarMediaTransport handler = new(images);
        using HttpClient transport = new(handler, disposeHandler: false);
        using BooruPreviewHttp media = new(transport, source);
        BooruUiHarness harness = new(new BooruHostPreviewPort(media, source.SourceId));
        harness.Search.OnSearch = (query, number, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, number, true, posts)));
        using BooruPage page = new(harness.Services);
        Window window = new() { Width = 1380, Height = 860, Content = page, ShowInTaskbar = false,
            RequestedThemeVariant = ThemeVariant.Dark, Title = "MeowChan – Booru" };
        try
        {
            page.View.ReadMediaSidebarWidth = () => window.Width >= 1900 ? 840 : 680;
            page.View.RestoreMediaSidebar(open: true);
            window.Show(owner);
            await SettleAsync(window);
            FindById<TextBox>(page, BooruWorkbenchView.InputName).Text = "mountains";
            Button submit = FindById<Button>(page, BooruWorkbenchView.SubmitName);
            await Program.WaitUntilAsync(() => submit.IsEnabled);
            Click(submit);
            await Program.WaitUntilAsync(() => Previews(page) == 2, () => "The two offline previews did not arrive.");
            BooruMediaSidebar sidebar = page.View.MediaSidebarForTests;
            foreach ((int width, int height) in new[] { (1380, 860), (1920, 1040) })
            {
                window.Width = width;
                window.Height = height;
                await Program.WaitUntilAsync(() => Math.Abs(window.ClientSize.Width - width) <= 1
                    && Math.Abs(window.ClientSize.Height - height) <= 1,
                    () => $"Waiting for {width} × {height}, window is {window.ClientSize}");
                foreach ((string scene, BooruResultView mode, MediaSidebarPlacement placement) in new[] {
                    ("seitendock", BooruResultView.Grid, MediaSidebarPlacement.Right),
                    ("dock-unten", BooruResultView.Grid, MediaSidebarPlacement.Bottom),
                    ("listenansicht", BooruResultView.List, MediaSidebarPlacement.Right) })
                {
                    page.View.SetResultView(mode, save: false);
                    page.View.RestoreMediaSidebarDock(placement, 340);
                    page.View.RestoreMediaSidebar(open: true);
                    foreach (BooruPostView post in posts)
                    {
                        string id = post.Post.Id.PostId;
                        sidebar.SetTagsOpen(true);
                        page.View.SetCursor(id);
                        sidebar.ShowFacts(true);
                        await SettleAsync(window);
                        Image image = FindById<Image>(page, "BooruMediaPreview");
                        await Program.WaitUntilAsync(() => image.Source != null && sidebar.CurrentTarget?.Post.PostId == id);
                        await sidebar.PreviewReady;
                        await SettleAsync(window);
                        Require(Math.Abs(window.ClientSize.Width - width) <= 1, $"Unexpected window size {window.ClientSize}");
                        string stem = $"{scene}-{width}-{id}";
                        Capture(window, shots, stem);
                        ReportGeometry(stem, sidebar, image);
                        Require(sidebar.Facts.IsEffectivelyVisible, stem + ": expected open Info");
                        Require(!sidebar.GetVisualDescendants().OfType<ScrollViewer>().Any(scroll => scroll.IsVisualAncestorOf(sidebar.Facts)),
                            stem + ": Info was inside a scroll viewer");
                        if (mode == BooruResultView.List)
                        {
                            sidebar.SetTagsOpen(false);
                            sidebar.ShowFacts(false);
                            await SettleAsync(window);
                            Capture(window, shots, stem + "-eingeklappt");
                            ReportGeometry(stem + "-eingeklappt", sidebar, image);
                        }
                    }
                }
            }
        }
        finally { window.Close(); }

        static void ReportGeometry(string name, BooruMediaSidebar sidebar, Image image)
        {
            Size stage = sidebar.PreviewFrameForTests.Bounds.Size;
            Size source = image.Source!.Size;
            Size picture = DockStageMetrics.Fit(stage, source.Width / source.Height).Size;
            Console.WriteLine($"P3 {name}: dock {sidebar.Bounds.Size}, stage {stage}, picture {picture}, info {sidebar.Facts.Bounds.Size}");
        }
    }
}

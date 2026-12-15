using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.PluginHost.Http;
using MeowChan.Tests.Shared;
using SkiaSharp;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BooruGallerySettingsTests
{
    [Fact]
    public void TheLoaderUsesSettingsAtAccessAndDiscardsAnOlderResponse() => BooruComponentDispatcher.Run(async () =>
    {
        FakeBooruPreviewPort port = new();
        BooruPostView post = BooruUiFixtures.Post("101", sample: true);
        BooruGallerySampleLoader loader = new();
        BooruGallerySampleLimits limits = BooruGallerySampleLimits.FromSettings();
        TaskCompletionSource<byte[]?> response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource access = new(TaskCreationOptions.RunContinuationsAsynchronously);
        port.OnSample = (_, _) => response.Task;
        int changes = 0, decoded = 0;
        Task Start(Func<TimeSpan, CancellationToken, Task> delay) => Assert.IsAssignableFrom<Task>(
            loader.Start(port, post, () => limits, TimeSpan.Zero, (_, _, _) =>
            {
                decoded++;
                return (null, BooruGallerySampleState.Failed);
            }, _ => false, () => changes++, delay));

        loader.Reset(offered: true);
        Task older = Start((_, _) => Task.CompletedTask);
        Assert.Single(port.SampleRequests);
        loader.Reset(offered: true);
        Task newer = Start((_, _) => access.Task);
        try
        {
            limits = BooruGallerySampleLimits.FromSettings(cacheMiB: 16, maximumWidth: 300, timeoutSeconds: 3);
            port.SampleResult = timeout =>
            {
                Assert.Equal(TimeSpan.FromSeconds(3), timeout);
                return new BooruSampleResult(null, TimedOut: true);
            };
            Assert.Single(port.SampleRequests);
            access.SetResult();
            await newer;
            Assert.Equal((8 * 1024 * 1024, 16L * 1024 * 1024), port.SampleLimits[1]);
            Assert.Equal(limits, loader.Limits);

            response.SetResult([1, 2, 3]);
            await older;
            Assert.Equal(BooruGallerySampleState.TimedOut, loader.State);
            Assert.Equal(1, changes);
            Assert.Equal(0, decoded);
        }
        finally
        {
            access.TrySetCanceled();
            response.TrySetResult(null);
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AppliedLimitsReplaceTheCurrentPictureWithoutUnmaskingIt(bool popout) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        BooruContentSettings rules = new(BooruPostClaimRating.Sensitive, string.Empty, []);
        BooruWorkspaceContent content = new(new(BooruContentProfileState.Ready, rules, new BooruContentFilter(1, rules)));
        BooruWorkbenchServices services = new(harness.Search, harness.Queue, harness.Watchers, harness.Previews, harness.Clock)
        {
            Content = content
        };
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("101", sample: true), BooruUiFixtures.Post("102"))));

        using SKBitmap pixels = new(1200, 1000);
        using SKImage encodedImage = SKImage.FromBitmap(pixels);
        using SKData png = encodedImage.Encode(SKEncodedImageFormat.Png, 100);
        byte[] sample = png.ToArray();
        TaskCompletionSource<byte[]?> first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<byte[]?> departing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<byte[]?> closing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken firstToken = default, departureToken = default, closingToken = default;
        harness.Previews.OnSample = (_, token) => { firstToken = token; return first.Task; };
        Config config = new() { BooruGalleryMaximumWidth = 600, BooruGalleryMaximumPixels = 2_000_000 };
        using BooruWorkbenchModel model = new(services);
        await using BooruWorkbenchView view = new(model, ownsModel: false)
        {
            GalleryMaximumWidth = () => config.BooruGalleryMaximumWidth,
            GalleryMaximumPixels = () => config.BooruGalleryMaximumPixels,
            GallerySampleMiB = () => config.BooruGallerySampleMiB,
            GalleryCacheMiB = () => config.BooruGalleryCacheMiB,
            GalleryTimeoutSeconds = () => config.BooruGalleryTimeoutSeconds
        };
        Window owner = new() { Content = view, Width = 1100, Height = 800 };
        BooruResultViewerWindow? viewer = null;
        try
        {
            owner.Show();
            await BooruTestSupport.SearchAsync(model.Search, "cat");
            await BooruTestSupport.WaitAsync(() => model.Search.View.Rows.Length == 2
                && model.Search.View.Rows.All(row => row.Preview == BooruPreviewState.Ready), "the search previews");
            if (popout)
            {
                Assert.True(view.OpenResultViewer("101"));
                viewer = Assert.Single(owner.OwnedWindows.OfType<BooruResultViewerWindow>());
            }
            else Assert.True(view.OpenGallery("101"));

            Control host = viewer is not null ? viewer : view.Gallery;
            Image image = Find<Image>(popout ? "GalleryImage" : BooruGalleryPanel.ImageName);
            // The inline stage carries the full status sentence as its help text (booru-design-final 3.4); the popout keeps its caption.
            TextBlock? caption = popout ? Find<TextBlock>("BooruViewerCaption") : null;
            BooruPreviewPresentation presentation = Assert.Single(image.GetVisualAncestors().OfType<BooruPreviewPresentation>());
            Border picture = presentation.Children.OfType<Border>().First();
            await BooruTestSupport.WaitAsync(() => image.Source != null && firstToken.CanBeCanceled, "the preview and first sample request");

            config.BooruGalleryCacheMiB = 16;
            config.BooruGalleryTimeoutSeconds = 3;
            view.RefreshTabTitles();
            Texts.SetLanguage("de");
            await BooruTestSupport.WaitAsync(() => Says("booru.gallery.sample.loading"), "the localized loading status");
            Assert.False(firstToken.IsCancellationRequested);
            Assert.Single(harness.Previews.SampleRequests);

            content.SetPreviewPrivacy(true);
            AssertMasked();
            harness.Previews.SampleResult = timeout =>
            {
                Assert.Equal(TimeSpan.FromSeconds(3), timeout);
                return new BooruSampleResult(sample);
            };
            config.BooruGalleryMaximumWidth = 300;
            view.RefreshTabTitles();
            Assert.True(firstToken.IsCancellationRequested);
            await BooruTestSupport.WaitAsync(() => Says("booru.gallery.shown.sample"), "the resized sample for post 101");
            Bitmap bounded = Assert.IsType<Bitmap>(image.Source);
            Assert.Equal(300, bounded.PixelSize.Width);
            Assert.Equal(new[] { "101", "101" }, harness.Previews.SampleRequests);
            Assert.Equal((8 * 1024 * 1024, 16L * 1024 * 1024), harness.Previews.SampleLimits[1]);
            first.SetResult(sample);
            AssertMasked();

            config.BooruGalleryMaximumPixels = 1_000_000;
            view.RefreshTabTitles();
            Assert.NotSame(bounded, image.Source);
            await BooruTestSupport.WaitAsync(() => Says("booru.gallery.sample.pixelLimit", 1_000_000) && image.Source is Bitmap,
                "the pixel limit and the fallback preview of post 101");
            Assert.False(Says("booru.gallery.shown.sample"));
            AssertMasked();

            harness.Previews.SampleResult = null;
            harness.Previews.OnSample = (_, token) => { departureToken = token; return departing.Task; };
            config.BooruGallerySampleMiB = 1;
            view.RefreshTabTitles();
            await BooruTestSupport.WaitAsync(() => departureToken.CanBeCanceled, "the request with the new byte limit");
            Assert.Equal((1024 * 1024, 16L * 1024 * 1024), harness.Previews.SampleLimits[3]);
            Navigate("Next");
            Assert.True(departureToken.IsCancellationRequested);
            departing.SetResult(sample);
            await BooruTestSupport.WaitAsync(() => Says("booru.ui.post.title", "102") && image.Source is Bitmap, "the next post's preview");
            Assert.True(Says("booru.gallery.sample.none"));
            AssertMasked();

            harness.Previews.OnSample = (_, token) => { closingToken = token; return closing.Task; };
            Navigate("Previous");
            await BooruTestSupport.WaitAsync(() => closingToken.CanBeCanceled, "the revisited post's sample request");
            if (viewer is not null) viewer.Close();
            else view.SetResultView(BooruResultView.List, save: false);
            Assert.True(closingToken.IsCancellationRequested);
            closing.SetResult(sample);
            if (viewer is not null) await viewer.Cleanup;
            Dispatcher.UIThread.RunJobs();
            Assert.Null(image.Source);

            T Find<T>(string name) where T : Control =>
                Assert.Single(host.GetVisualDescendants().OfType<T>(), control => control.Name == name);
            bool Says(string key, params object[] args) => (caption is not null ? caption.Text
                : AutomationProperties.GetHelpText(view.Gallery.Stage))?.Contains(Texts.T(key, args).TrimEnd('.', '。')) == true;
            void AssertMasked()
            {
                Assert.Equal(BooruPreviewTreatment.Blur, presentation.Treatment);
                Assert.IsType<BlurEffect>(picture.Effect);
            }
            void Navigate(string direction)
            {
                if (popout)
                    Find<Button>("BooruViewer" + direction).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else
                    view.Gallery.Stage.RaiseEvent(new KeyEventArgs
                    {
                        RoutedEvent = InputElement.KeyDownEvent, Source = view.Gallery.Stage,
                        Key = direction == "Next" ? Key.Right : Key.Left
                    });
            }
        }
        finally
        {
            first.TrySetResult(null);
            departing.TrySetResult(null);
            closing.TrySetResult(null);
            if (viewer?.IsVisible == true) viewer.Close();
            if (viewer is not null) await viewer.Cleanup;
            owner.Close();
        }
    });

    [Theory]
    [InlineData(nameof(Config.BooruGalleryMaximumPixels), 40_000_000, 1_000_000, 80_000_000)]
    [InlineData(nameof(Config.BooruGalleryMaximumWidth), 2048, 256, 4096)]
    [InlineData(nameof(Config.BooruGalleryTimeoutSeconds), 60, 1, 90)]
    [InlineData(nameof(Config.BooruVideoAutoplayMaxMiB), 16, 1, 128)]
    public void NewLimitsValidateAndSurviveCopyAndSettingsTransfer(string name, int defaultValue, int min, int max)
    {
        var setting = typeof(Config).GetProperty(name)!;
        Config oldProfile = JsonSerializer.Deserialize("{}", ConfigJsonContext.Default.Config)!;
        Assert.Equal(defaultValue, setting.GetValue(oldProfile));
        Config source = new();
        foreach (int invalid in new[] { min - 1, max + 1 })
        {
            setting.SetValue(source, invalid);
            Assert.Equal(name, Assert.Throws<ArgumentOutOfRangeException>(source.Validate).ParamName);
        }
        foreach (int valid in new[] { min, max })
        {
            setting.SetValue(source, valid);
            source.Validate();
        }

        Config copy = new();
        copy.CopyFrom(source);
        Assert.Equal(max, setting.GetValue(copy));
        Assert.Equal(max, setting.GetValue(source.Clone()));
        Config imported = new();
        Config exported = SettingsTransfer.Export(source).Deserialize(ConfigJsonContext.Default.Config)!;
        imported.CopySettingsFieldsFrom(exported);
        Assert.Equal(max, setting.GetValue(imported));
    }

    [Theory]
    [InlineData("BooruSearchTabs", 5, 9)]
    [InlineData("BooruGallerySampleMiB", 3, 8)]
    [InlineData("BooruVideoAutoplayMaxMiB", 24, 16)]
    [InlineData("BooruGalleryCacheMiB", 16, 32)]
    [InlineData("BooruGalleryMaximumPixels", 20_000_000, 40_000_000)]
    [InlineData("BooruGalleryMaximumWidth", 1024, 2048)]
    [InlineData("BooruGalleryTimeoutSeconds", 15, 60)]
    public void EachBooruNumberCanBeResetFromItsOwnRow(string name, int edited, int defaultValue) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        SettingsEditor editor = new(new Config());
        try
        {
            NumericUpDown field = editor.FindControl<NumericUpDown>(name + "Input")!;
            var draft = typeof(SettingsEditor).GetProperty(name)!;
            draft.SetValue(editor, (decimal)edited);
            field.Value = edited;

            ContextMenuEntry ResetEntry() => editor.ComposeRowMenu(field)!.ToModel().Entries.Single(entry => entry.CommandId == "settings.reset-default");
            ContextMenuEntry reset = ResetEntry();
            Assert.True(reset.Available, reset.Reason);
            reset.Invoke!();
            Assert.Equal((decimal?)defaultValue, field.Value);
            Assert.Equal((decimal)defaultValue, draft.GetValue(editor));
            Assert.False(ResetEntry().Available);
            Assert.Equal(Texts.T("ctxmenu.setting.atDefault"), ResetEntry().Reason);

            draft.SetValue(editor, (decimal)edited);
            field.Value = edited;
            editor.ResetDraft(SettingsEditor.SettingsResetScope.WorkerBudgets);
            Assert.Equal((decimal?)defaultValue, field.Value);
        }
        finally { editor.Dispose(); }
    });
}

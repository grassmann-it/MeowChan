using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;
using SkiaSharp;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class PillGeometryTests
{
    [Theory, InlineData(1), InlineData(1.25), InlineData(1.5), InlineData(2)]
    public void RenderedCapsulesHaveFlatEdgesAndCircularEnds(double scale) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Button suggestion = WorkspaceChips.MarkTagPill(WorkspaceChips.MarkOffered(new Button { Content = "1 solofemale" }));
        suggestion.Classes.Add("chip-keyed");
        Button shortSuggestion = WorkspaceChips.MarkTagPill(WorkspaceChips.MarkOffered(new Button { Content = "anal" }));
        Button assigned = WorkspaceChips.MarkTagPill(WorkspaceChips.MarkOwn(new Button { Content = "Assigned tag", FontSize = 32 }), WorkspaceChips.TagPillAssigned);
        assigned.Classes.Add("tag-pill-joined");
        Button remove = new() { Classes = { "icon-square", "tag-pill-remove", WorkspaceChips.TagPillAssigned }, Content = WorkspaceIcons.Create(WorkspaceIcons.CloseSmall) };
        Grid pair = WorkspaceChips.JoinTagPill(assigned, remove);
        ChipOutline source = WorkspaceChips.MarkTagPill(WorkspaceChips.CreateSourceTag("danbooru_source_tag", Category.General, compact: false));
        Control filter = WorkspaceChips.CreateTermChip("Excluded filter", negatable: true, exclude: true, remove: () => { }, toggle: () => { });
        Border watching = new() { Classes = { "workspace-status-chip", "status-pill", "status-watching" }, Child = new TextBlock { Text = Texts.T("work.watching") } };
        Border counter = WorkspaceChips.CreateBadge("Counter", "1,234", compact: true);
        Button rejected = new() { Classes = { "subtle", "intake-status" }, Content = CountPhrases.AdmissionSummary(0, 0, 2) };
        NotificationCard toast = new()
        {
            [!StyledElement.ThemeProperty] = new DynamicResourceExtension("Workspace.ToastCard"),
            Content = new TextBlock { Text = CountPhrases.AdmissionSummary(0, 0, 2) }, NotificationType = NotificationType.Warning
        };

        (string Name, Control Control)[] capsules =
        [
            ("keyed suggestion", suggestion), ("short suggestion", shortSuggestion), ("joined assigned tag", pair),
            ("Booru source tag", source), ("excluded filter", filter), ("Watching status", watching), ("counter", counter)
        ];
        StackPanel samples = new() { Spacing = 8, Margin = new Thickness(8) };
        foreach (var (_, control) in capsules)
        {
            control.HorizontalAlignment = HorizontalAlignment.Left;
            samples.Children.Add(control);
        }
        samples.Children.Add(rejected);
        samples.Children.Add(toast);
        Border surface = new() { Child = samples };
        Window window = new() { Width = 400, Height = 490, Content = surface, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            window.SetRenderScaling(scale);
            Settle();
            Assert.Equal(scale, window.RenderScaling);
            Assert.True(assigned.Bounds.Height > remove.MinHeight);
            Assert.Equal(assigned.Bounds.Height, remove.Bounds.Height);
            Assert.Equal(assigned.Bounds.Right, remove.Bounds.Left);

            VerifyEdges();
            suggestion.MinHeight = 42;
            Settle();
            Assert.True(suggestion.Bounds.Height >= 42);
            VerifyEdges();

            // These production styles use the regular control and overlay roles.
            Assert.Equal(new CornerRadius(4), rejected.CornerRadius);
            Border toastFrame = Assert.IsType<Border>(toast.GetVisualChildren().Single());
            Assert.Equal(new CornerRadius(8), toastFrame.CornerRadius);

            window.Resources[DesignTokenKeys.ShapeRadiusPill] = new CornerRadius(0);
            Settle();
            Assert.Equal(new CornerRadius(0), suggestion.CornerRadius);
        }
        finally { window.Close(); }

        void Settle()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }

        void VerifyEdges()
        {
            using SKBitmap pixels = Capture();
            Assert.True(source.IsDashed);
            Assert.NotNull(source.Stroke);
            source.Stroke = null;
            using SKBitmap sourceFill = Capture();
            source.ClearValue(ChipOutline.StrokeProperty);

            foreach (var (name, control) in capsules)
            {
                Control frame = ReferenceEquals(control, filter)
                    ? Assert.Single(filter.GetVisualDescendants().OfType<Border>(), border => ReferenceEquals(border.TemplatedParent, filter))
                    : control;
                Point origin = frame.TranslatePoint(default, surface)!.Value;
                Rect box = new(origin.X * scale, origin.Y * scale, frame.Bounds.Width * scale, frame.Bounds.Height * scale);
                if (ReferenceEquals(control, source))
                {
                    // Measure the solid fill without mixing in the intermittent overhanging dashes.
                    Rect fillBox = box.Deflate(source.StrokeThickness * scale / 2);
                    AssertCapsule(sourceFill, fillBox, name);
                    int row = (int)Math.Floor(fillBox.Top);
                    int first = (int)Math.Ceiling(fillBox.Left + fillBox.Height / 2);
                    int last = (int)Math.Floor(fillBox.Right - fillBox.Height / 2);
                    Assert.True(last > first);
                    int dashPixels = Enumerable.Range(first, last - first)
                        .Count(x => pixels.GetPixel(x, row) != sourceFill.GetPixel(x, row));
                    Assert.InRange(dashPixels, 1, last - first - 1);
                }
                else AssertCapsule(pixels, box, name);
            }
        }

        SKBitmap Capture()
        {
            using var bitmap = new RenderTargetBitmap(PixelSize.FromSize(surface.Bounds.Size, scale), new Vector(96 * scale, 96 * scale));
            bitmap.Render(surface);
            using MemoryStream stream = new();
            bitmap.Save(stream, PngBitmapEncoderOptions.Default);
            stream.Position = 0;
            return SKBitmap.Decode(stream);
        }
    });

    private static void AssertCapsule(SKBitmap pixels, Rect box, string name)
    {
        Assert.True(box.Width > box.Height, $"{name} needs a non-square sample: {box}");
        double radius = box.Height / 2;
        int top = (int)Math.Ceiling(box.Top);
        int bottom = (int)Math.Floor(box.Bottom) - 1;
        foreach (int y in new[] { top, (int)Math.Floor(box.Top + radius / 2), (int)Math.Floor(box.Center.Y), bottom })
        {
            int first = int.MaxValue, last = -1, run = 0, longest = 0;
            for (int x = (int)Math.Floor(box.Left); x < Math.Ceiling(box.Right); x++)
            {
                if (pixels.GetPixel(x, y).Alpha < 128) { run = 0; continue; }
                first = Math.Min(x, first);
                last = x;
                longest = Math.Max(longest, ++run);
            }

            if (y == top || y == bottom)
                Assert.True(longest >= Math.Floor(box.Width - box.Height) - 1, $"{name}: edge run {longest}px at row {y} in {box}");

            // Compare the rendered chord with a circle at the centre of the sampled pixel row.
            double dy = y + 0.5 - box.Center.Y;
            double inset = radius - Math.Sqrt(Math.Max(0, radius * radius - dy * dy));
            Assert.True(Math.Abs(first + 0.5 - (box.Left + inset)) <= 2, $"{name}: left end at row {y} in {box}");
            Assert.True(Math.Abs(last + 0.5 - (box.Right - inset)) <= 2, $"{name}: right end at row {y} in {box}");
        }
    }

    private enum Category { General }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopSmoke;

internal static class DensityScrollBenchmark
{
    internal static bool Enabled => Environment.GetEnvironmentVariable("MEOWCHAN_DENSITY_PERF") == "1";

    internal static async Task CheckWorkspaceAsync(MainWindow window)
    {
        SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Downloads);
        Config saved = window.SessionHost.Config;
        Config draft = saved.Clone();
        draft.CompactDensity = false;
        using var import = new MemoryStream("""
            {"format":"meowchan-theme","version":2,"tokens":1,
             "meta":{"id":"fixture.scroll-reference","name":"Scroll reference","version":"1.0.0"},
             "variants":{
               "Light":{"shape":{"scale":1.1},"density":{"scale":1},"type":{"ui":{"scale":1.05}}},
               "Dark":{"shape":{"scale":1.1},"density":{"scale":1},"type":{"ui":{"scale":1.05}}}
             }}
            """u8.ToArray());
        ThemeFileData reference = await ThemeFile.ReadAsync(import, "scroll-reference.meowtheme.json");
        if (saved.UserThemes.TryAdd(reference.Name, reference.BaseTheme, reference.Overrides,
                out UserThemeLibrary library, out UserTheme? selected, reference.Document) != UserThemeError.None || selected == null)
            throw new InvalidOperationException("The reference theme did not import into the theme library.");
        var body = window.FindControl<Grid>("WorkspaceBody")!;
        var table = window.FindControl<DataGrid>("ThreadsDataGrid")!;
        var title = window.FindControl<Border>("WorkspaceTitleBarFrame")!;
        var footer = window.FindControl<Border>("WorkspaceNavigation")!;
        var intake = window.FindControl<TextBox>("UrlInput")!;
        var add = window.FindControl<Button>("AddUrlButton")!;
        var footerButtons = window.FindControl<StackPanel>("WorkspaceNavigationButtons")!;
        var captionButtons = window.FindControl<StackPanel>("WindowCaptionButtons")!;
        double widthBefore = window.Width;
        double heightBefore = window.Height;
        var app = Application.Current!;
        ThemeVariant? variantBefore = app.RequestedThemeVariant;
        try
        {
            window.Height = 640;
            // TS-70 matrix: Light/Dark x theme profile x three widths at 150 % display. Every cell is captured, none may clip,
            // and the outer form (title bar 40, square caption, fixed footer) is identical in all of them.
            foreach ((ThemeVariant variant, string variantName) in new[] { (ThemeVariant.Dark, "dark"), (ThemeVariant.Light, "light") })
            foreach ((string profile, int? shape, int? density, double height) in new (string, int?, int?, double)[]
                     { ("imported-reference", null, null, 44), ("square-compact", 0, 80, 35), ("round-roomy", 150, 125, 55) })
            foreach (double width in new[] { 860d, 900d, 1440d })
            {
                app.RequestedThemeVariant = variant;
                window.Width = width;
                await Program.WaitUntilAsync(() => window.ActualThemeVariant == variant && PresentationChecks.MatchesRequestedSize(window, width, 640));
                if (Math.Abs(window.RenderScaling - 1.5) > 0.025)
                    throw new InvalidOperationException($"The density layout matrix needs a 150% display. Current scale {window.RenderScaling}.");

                bool imported = shape == null;
                draft.UserThemes = imported ? library : saved.UserThemes;
                draft.Theme = imported ? selected.Preference : saved.Theme;
                draft.PersonalAppearance = saved.PersonalAppearance with { DensityPercent = density, ShapePercent = shape };
                if (!ThemeRuntime.TryApplyConfiguration(draft, out _))
                    throw new InvalidOperationException("Could not apply the density layout settings.");
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                ResolvedDesignTokens tokens = DesignTokenRuntime.Current(window.ActualThemeVariant);
                if (imported && (draft.ActiveUserTheme?.Document?.Meta.Id != "fixture.scroll-reference"
                    || tokens.Shape.Scale != 1.1 || tokens.Typography.EffectiveScale != 1.05))
                    throw new InvalidOperationException("The imported v2 theme did not publish its reference tokens.");
                LayoutTokens layout = tokens.Layout;
                string scene = $"{variantName}-{profile}-{width:0}";
                if (Math.Abs(title.Bounds.Height - 40) > 1 || Math.Abs(footer.Bounds.Height - 40) > 1
                    || table.RowHeight != height || body.Margin != layout.PageInset)
                    throw new InvalidOperationException($"Unexpected table, page or chrome geometry in {scene}.");
                if (title.CornerRadius != default || captionButtons.Children.OfType<Button>().Any(button => button.CornerRadius != default))
                    throw new InvalidOperationException($"The title bar or a caption button is rounded in {scene}.");
                foreach (Control control in new Control[] { intake, add })
                {
                    if (!Fits(control, body) || control.Bounds.Height < 27.5 || control.Bounds.Width < 27.5)
                        throw new InvalidOperationException($"{control.Name} is clipped or too small in {scene}.");
                }
                foreach (Button button in footerButtons.Children.OfType<Button>().Where(button => button.IsVisible))
                {
                    if (!Fits(button, footer))
                        throw new InvalidOperationException($"{button.Name} is clipped in {scene}.");
                }
                Program.CaptureWindow(window, $"smoke-density-{scene}.png");
            }
        }
        finally
        {
            app.RequestedThemeVariant = variantBefore;
            ThemeRuntime.TryApplyConfiguration(saved, out _);
            window.Width = widthBefore;
            window.Height = heightBefore;
        }

        static bool Fits(Control control, Control parent) => control.TranslatePoint(default, parent) is { } at
            && at.X >= -1 && at.Y >= -1 && at.X + control.Bounds.Width <= parent.Bounds.Width + 1
            && at.Y + control.Bounds.Height <= parent.Bounds.Height + 1;
    }

    internal static async Task RunAsync(MainWindow window, string surface, double stepDip, Action<double> scrollTo, Func<double> offset)
    {
        Config saved = window.SessionHost.Config;
        Config draft = saved.Clone();
        ArchivePage? reader = surface == "reader" ? window.ArchivePage : null;
        try
        {
            await ScrollComparisonProbe.MeasureAsync(window, surface, "standard", stepDip, scrollTo, offset);
            foreach ((string profile, int? shape, int? density) in new (string, int?, int?)[]
                     { ("density-80", null, 80), ("density-125", null, 125), ("shape-0", 0, null), ("shape-150", 150, null) })
            {
                draft.PersonalAppearance = saved.PersonalAppearance with { ShapePercent = shape, DensityPercent = density };
                await ApplyAndMeasureAsync(profile);
            }
            if (reader == null) return;
            foreach ((string profile, int ui, int font, int line) in new[]
                     { ("typography-min", 90, 11, 115), ("typography-max", 150, 24, 185) })
            {
                draft.UiTextPercent = ui;
                draft.PersonalAppearance = saved.PersonalAppearance with { ReaderFontDip = font, ReaderLineHeightPercent = line };
                reader.ApplyReaderTypography(font, line);
                await ApplyAndMeasureAsync(profile);
            }
        }
        finally
        {
            ThemeRuntime.TryApplyConfiguration(saved, out _);
            reader?.ApplyReaderTypography(saved.EffectiveReaderFontDip, saved.EffectiveReaderLineHeightPercent);
        }

        async Task ApplyAndMeasureAsync(string profile)
        {
            if (!ThemeRuntime.TryApplyConfiguration(draft, out _))
                throw new InvalidOperationException("Could not apply the " + profile + " benchmark settings.");
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            await ScrollComparisonProbe.MeasureAsync(window, surface, profile, stepDip, scrollTo, offset);
        }
    }
}

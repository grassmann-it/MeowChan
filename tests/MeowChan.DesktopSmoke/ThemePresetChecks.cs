using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Theming;
using MeowChan.Persistence;

namespace MeowChan.DesktopSmoke;

internal static class ThemePresetChecks
{
    internal static bool ExtraEvidence => Environment.GetEnvironmentVariable("MEOWCHAN_PALETTE_EVIDENCE") == "1";
    internal static ThemeVariant[] WorkspaceVariants => [ThemePreference.OledVariant, ThemePreference.SepiaVariant];

    internal static async Task RunAsync(MainWindow window)
    {
        SettingsEditor editor = window.SettingsEditor;
        await SelectAsync("Oled", "Yotsuba");
        await SelectAsync("Sepia", "Tomorrow");

        async Task SelectAsync(string theme, string scheme)
        {
            ThemeVariant variant = ThemePreference.Variant(theme);
            WorkViewCaptures.Click(window.FindControl<Button>("SettingsNavigationButton")!);
            await Program.WaitUntilAsync(() => editor.IsEffectivelyVisible && editor.IsEditable);
            await SettingsSectionChecks.OpenAsync(editor, "settings.interface");
            editor.FindControl<ComboBox>("ThemeInput")!.SelectedItem = editor.ThemeChoices.Single(choice => choice.Value == theme);
            await SettingsSectionChecks.OpenAsync(editor, "settings.reading-media");
            editor.FindControl<ComboBox>("ReaderColorSchemeInput")!.SelectedItem =
                editor.ReaderColorSchemeChoices.Single(choice => choice.Value == scheme);
            WorkViewCaptures.Click(editor.FindControl<Button>("SaveSettingsButton")!);
            await Program.WaitUntilAsync(() => !editor.IsBusy && window.ActualThemeVariant == variant
                && window.SessionHost.Config.Theme == theme && window.SessionHost.Config.ReaderColorScheme == scheme);

            string tag = theme.ToLowerInvariant();
            await SettingsSectionChecks.OpenAsync(editor, "settings.interface");
            WorkViewCaptures.Click(editor.FindControl<Button>("ThemeColorsButton")!);
            await Program.WaitUntilAsync(() => editor.ThemeColorsWindow is { IsVisible: true, ActualThemeVariant: var actual } && actual == variant);
            var dialog = editor.ThemeColorsWindow!;
            await Dispatcher.UIThread.InvokeAsync(dialog.UpdateLayout, DispatcherPriority.Background);
            TextBlock intro = dialog.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "ThemeColorsIntro");
            Readable(intro.Foreground, Backdrop(intro), "theme dialog introduction");
            Program.CaptureWindow(dialog, $"smoke-r1d-{tag}-dialog.png");
            dialog.TryCheckBox.IsChecked = true;
            await Program.WaitUntilAsync(() => window.ActualThemeVariant == variant.InheritVariant);
            dialog.Close();
            await Program.WaitUntilAsync(() => window.ActualThemeVariant == variant && editor.ThemeColorsWindow == null);

            WorkViewCaptures.Click(window.FindControl<Button>("DownloadsNavigationButton")!);
            await Program.WaitUntilAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Downloads);
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Color expected = Color.Parse(theme == "Oled" ? "#000000" : "#EBD8AE");
            Grid canvas = window.FindControl<Grid>("WorkspaceRoot")!;
            if (Solid(canvas.Background) != expected)
                throw new InvalidOperationException($"The live Downloads window did not use {theme}'s canvas.");
            Readable(window.Foreground, canvas.Background, "Downloads window foreground");
            Program.CaptureWindow(window, $"smoke-r1d-{tag}-downloads.png");
            await ReaderIdeaChecks.CheckPalettesAsync(window, scheme, tag);
        }
    }

    internal static void VerifyAfterClose(string profile, ProfileLease lease)
    {
        Config restored = Config.LoadConfig(profile, lease);
        if (restored.Theme != "Sepia" || restored.ReaderColorScheme != "Tomorrow")
            throw new InvalidOperationException("The private profile did not retain both color preferences after close.");
    }

    internal static Color Solid(IBrush? brush) => brush is ISolidColorBrush { Opacity: 1 } solid
        ? solid.Color : throw new InvalidOperationException("Expected a visible solid palette brush.");

    internal static IBrush Backdrop(TextBlock text)
    {
        foreach (Visual visual in text.GetSelfAndVisualAncestors())
        {
            IBrush? brush = visual switch
            {
                TextBlock block => block.Background,
                ContentPresenter presenter => presenter.Background,
                Border border => border.Background,
                Panel panel => panel.Background,
                TemplatedControl control => control.Background,
                _ => null
            };
            if (brush is ISolidColorBrush { Opacity: 1, Color.A: 255 }) return brush;
        }
        throw new InvalidOperationException("No opaque backdrop for " + text.Text);
    }

    internal static void Readable(IBrush? foreground, IBrush? background, string state, double minimum = 4.5)
    {
        string text = ThemePalette.Hex(Solid(foreground)), surface = ThemePalette.Hex(Solid(background));
        double ratio = ContrastRules.Contrast(text, surface);
        Console.WriteLine($"SMOKE palette contrast {state}: {text} on {surface} = {ratio:F2}:1");
        if (ratio < minimum) throw new InvalidOperationException($"{state}: {ratio:F2}:1 is below {minimum:F1}:1.");
    }
}

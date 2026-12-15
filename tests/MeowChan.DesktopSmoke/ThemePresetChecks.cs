using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Persistence;

namespace MeowChan.DesktopSmoke;

internal static class ThemePresetChecks
{
    internal static bool ExtraEvidence => Environment.GetEnvironmentVariable("MEOWCHAN_PALETTE_EVIDENCE") == "1";
    internal static ThemeVariant[] WorkspaceVariants => [ThemeVariant.Dark, ThemePreference.SepiaVariant];

    internal static async Task RunAsync(MainWindow window)
    {
        SettingsEditor editor = window.SettingsEditor;
        await SelectAsync("Dark", "Yotsuba");
        await SelectAsync("Light", "Tomorrow");
        await SelectAsync("Sepia", "Tomorrow");

        async Task SelectAsync(string theme, string scheme)
        {
            ThemeVariant variant = ThemePreference.Variant(theme);
            bool previewsChosenVariantInOwner = variant == ThemePreference.SepiaVariant;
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
            var readerScheme = ReaderPalette.Find(scheme)!;
            Grid readerSurface = window.ArchivePage.FindControl<Grid>("ReaderPostSurface")!;
            if (SmokeThemeResources.Color(readerSurface, "Reader.Card") != Color.Parse(readerScheme.Card))
                throw new InvalidOperationException("Saving Settings did not apply the selected palette to the workspace reader.");

            string tag = theme.ToLowerInvariant();
            await SettingsSectionChecks.OpenAsync(editor, "settings.interface");
            Button themeColors = editor.FindControl<Button>("ThemeColorsButton")!;
            if (ThemePreference.IsFixedPalette(theme))
            {
                if (themeColors.IsEnabled || editor.CanEditAccentColor || editor.CanUseSystemAccent)
                    throw new InvalidOperationException("Sepia exposed editable palette controls.");
                await CheckDownloadsAsync(window, theme, tag);
                return;
            }
            WorkViewCaptures.Click(themeColors);
            await Program.WaitUntilAsync(() => editor.ThemeColorsWindow is { IsVisible: true, ActualThemeVariant: var actual } && actual == variant);
            var dialog = editor.ThemeColorsWindow!;
            await Dispatcher.UIThread.InvokeAsync(dialog.UpdateLayout, DispatcherPriority.Background);
            TextBlock intro = dialog.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "ThemeColorsIntro");
            IBrush savedBackdrop = Backdrop(intro);
            Color savedDialogColor = Solid(savedBackdrop);
            Readable(intro.Foreground, savedBackdrop, "theme dialog introduction");
            Program.CaptureWindow(dialog, $"smoke-r1d-{tag}-dialog.png");
            ThemeColorOverrides saved = window.SessionHost.Config.ThemeOverrides;
            Color savedLink = SmokeThemeResources.Color(window, "Reader.Link");
            Color savedLightLink = ThemeRuntime.Current(ThemeVariant.Light)!.Colors["Reader.Link"];
            Color savedDarkLink = ThemeRuntime.Current(ThemeVariant.Dark)!.Colors["Reader.Link"];
            ThemeTokenTheme initial = ThemeRuntime.Base(variant);
            if (dialog.Variant != initial)
                throw new InvalidOperationException($"The {theme} dialog did not open on its {initial} editing variant.");
            ThemeTokenTheme other = initial == ThemeTokenTheme.Light ? ThemeTokenTheme.Dark : ThemeTokenTheme.Light;
            var preset = ThemeAccentPresets.Find("green")!;
            dialog.Model.ApplyPreset(preset);
            if (!dialog.Model.CanApply) throw new InvalidOperationException("The private dialog fixture needs a readable unsaved draft.");
            dialog.TryCheckBox.IsChecked = true;
            await WaitForTrialAsync(initial);
            dialog.TryCheckBox.IsChecked = false;
            await Program.WaitUntilAsync(() => window.ActualThemeVariant == variant && dialog.ActualThemeVariant == variant
                && SmokeThemeResources.Color(window, "Reader.Link") == savedLink && Solid(Backdrop(intro)) == savedDialogColor);
            dialog.TryCheckBox.IsChecked = true;
            await WaitForTrialAsync(initial);
            dialog.ShowVariant(other);
            await WaitForTrialAsync(other);
            await Dispatcher.UIThread.InvokeAsync(dialog.UpdateLayout, DispatcherPriority.Background);
            Program.CaptureWindow(dialog, $"smoke-r1d-{tag}-dialog-trial.png");
            WorkViewCaptures.Click(dialog.CancelButton);
            await Program.WaitUntilAsync(() => dialog.IsAsking && dialog.OwnedWindows.Count == 1);
            ThemeVariant trialOwnerVariant = previewsChosenVariantInOwner ? ThemeRuntime.Variant(other) : variant;
            if (!dialog.IsVisible || dialog.ActualThemeVariant != trialOwnerVariant
                || SmokeThemeResources.Color(window, "Reader.Link") != preset.For(ThemeRuntime.Base(trialOwnerVariant)))
                throw new InvalidOperationException("The trial ended before the discard was confirmed.");
            Button discard = dialog.OwnedWindows.Single().GetVisualDescendants().OfType<Button>()
                .Single(button => Equals(button.Content, Texts.T("dialog.discardChanges")));
            WorkViewCaptures.Click(discard);
            await Program.WaitUntilAsync(() => window.ActualThemeVariant == variant && !dialog.IsVisible && editor.ThemeColorsWindow == null
                && SmokeThemeResources.Color(window, "Reader.Link") == savedLink);
            if (!window.SessionHost.Config.ThemeOverrides.Equals(saved)
                || ThemeRuntime.Current(ThemeVariant.Light)!.Colors["Reader.Link"] != savedLightLink
                || ThemeRuntime.Current(ThemeVariant.Dark)!.Colors["Reader.Link"] != savedDarkLink)
                throw new InvalidOperationException("Cancel did not restore the saved reader palette overrides.");
            Program.CaptureWindow(window, $"smoke-r1d-{tag}-dialog-cancel.png");

            await CheckDownloadsAsync(window, theme, tag);

            async Task WaitForTrialAsync(ThemeTokenTheme baseTheme)
            {
                ThemeVariant trialVariant = previewsChosenVariantInOwner ? ThemeRuntime.Variant(baseTheme) : variant;
                Color trialAccent = preset.For(baseTheme) ?? throw new InvalidOperationException("The trial preset needs an explicit accent.");
                Color? appliedAccent = preset.For(ThemeRuntime.Base(trialVariant));
                await Program.WaitUntilAsync(() => window.ActualThemeVariant == trialVariant && dialog.IsVisible
                    && dialog.ActualThemeVariant == trialVariant && dialog.Variant == baseTheme
                    && intro.IsEffectivelyVisible && dialog.ApplyButton.IsEffectivelyVisible
                    && SmokeThemeResources.Color(window, "Reader.Link") == appliedAccent
                    && dialog.ApplyButton.Background is ISolidColorBrush { Opacity: 1 } brush && brush.Color == appliedAccent,
                    () => $"{theme} trial for {baseTheme}: window {window.ActualThemeVariant}, dialog {dialog.ActualThemeVariant}, "
                        + $"editor {dialog.Variant}, Apply background {dialog.ApplyButton.Background}, expected accent {appliedAccent}");
                IBrush backdrop = Backdrop(intro);
                if (Solid(backdrop) != ThemeRuntime.Current(trialVariant)!.Colors["Workspace.Background"]
                    || Solid(dialog.Preview.AccentButton.Background) != trialAccent)
                    throw new InvalidOperationException($"The {theme} dialog did not paint its {baseTheme} trial colors.");
                Readable(intro.Foreground, backdrop, $"{theme} dialog introduction during {baseTheme} trial");
            }
        }
    }

    private static async Task CheckDownloadsAsync(MainWindow window, string theme, string tag)
    {
        WorkViewCaptures.Click(window.FindControl<Button>("DownloadsNavigationButton")!);
        await Program.WaitUntilAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Downloads);
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        Color expected = Color.Parse(theme switch { "Dark" => "#000000", "Light" => "#F6F5F2", _ => "#EBD8AE" });
        Grid canvas = window.FindControl<Grid>("WorkspaceRoot")!;
        if (Solid(canvas.Background) != expected)
            throw new InvalidOperationException($"The live Downloads window did not use {theme}'s canvas.");
        Readable(window.Foreground, canvas.Background, "Downloads window foreground");
        Program.CaptureWindow(window, $"smoke-r1d-{tag}-downloads.png");
        await ReaderIdeaChecks.CheckPalettesAsync(window, window.SessionHost.Config.ReaderColorScheme, tag);

    }

    internal static void VerifyAfterClose(string profile, ProfileLease lease)
    {
        Config restored = Config.LoadConfig(profile, lease);
        if (restored.Theme != "Sepia" || restored.ReaderColorScheme != "Tomorrow")
            throw new InvalidOperationException("The private profile did not retain both color preferences after close.");
    }

    internal static Color Solid(IBrush? brush) => brush is ISolidColorBrush { Opacity: 1 } solid
        ? solid.Color : throw new InvalidOperationException("Expected a visible solid palette brush.");

    internal static IBrush Backdrop(Control control)
    {
        foreach (Visual visual in control.GetSelfAndVisualAncestors())
        {
            IBrush? brush = visual switch
            {
                TextBlock block => block.Background,
                ContentPresenter presenter => presenter.Background,
                Border border => border.Background,
                Panel panel => panel.Background,
                TemplatedControl templated => templated.Background,
                _ => null
            };
            if (brush is ISolidColorBrush { Opacity: 1, Color.A: 255 }) return brush;
        }
        throw new InvalidOperationException("No opaque backdrop for " + (control.Name ?? control.GetType().Name));
    }

    internal static IBrush Composite(IBrush? foreground, IBrush background, double opacity) =>
        new SolidColorBrush(Color.Parse(ContrastRules.Blend(ThemePalette.Hex(Solid(foreground)), ThemePalette.Hex(Solid(background)), opacity)));

    internal static void Readable(IBrush? foreground, IBrush? background, string state, double minimum = 4.5)
    {
        string text = ThemePalette.Hex(Solid(foreground)), surface = ThemePalette.Hex(Solid(background));
        double ratio = ContrastRules.Contrast(text, surface);
        Console.WriteLine($"SMOKE palette contrast {state}: {text} on {surface} = {ratio:F2}:1");
        if (ratio < minimum) throw new InvalidOperationException($"{state}: {ratio:F2}:1 is below {minimum:F1}:1.");
    }
}

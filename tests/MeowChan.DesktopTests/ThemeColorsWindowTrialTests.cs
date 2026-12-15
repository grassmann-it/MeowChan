using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Styling;
using MeowChan.Desktop;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.Updates;
using MeowChan.Desktop.Views.Settings;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

[Collection("Theme runtime")]
public sealed class ThemeColorsWindowTrialTests
{
    [Theory]
    [InlineData(ThemePreference.Dark)]
    [InlineData(ThemePreference.System)]
    public void KeyboardVariantChangePreviewsInTheMainWindowAndRestoresTheSavedPreference(string preference) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            Application app = Application.Current!;
            var runtimeHost = typeof(ThemeRuntime).GetField("s_host", BindingFlags.Static | BindingFlags.NonPublic)!;
            object? previousHost = runtimeHost.GetValue(null);
            runtimeHost.SetValue(null, null);
            try
            {
                ThemeRuntime.Install(app);
                Assert.True(ThemeRuntime.IsInstalled);
                new Config
                {
                    Theme = preference, Language = "en", FirstRunSetupVersion = 1, DownloadsPaused = true,
                    WorkspaceMode = "Advanced", Animations = "Off",
                    DownloadPath = Path.Combine(profile.Path, "downloads")
                }.SaveConfig(profile.Path);
                await using DesktopSessionHost session = new(profile.Path, Array.Empty<IImageBoard>(),
                    updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
                await using MainWindow window = new(session) { Width = 1440, Height = 900 };
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await window.StartupTimingRestoreTask;

                ThemeVariant savedRequest = ThemePreference.Variant(preference);
                ThemeVariant original = window.ActualThemeVariant;
                ThemeTokenTheme initial = ThemeRuntime.Base(original);
                ThemeVariant alternate = initial == ThemeTokenTheme.Dark ? ThemeVariant.Light : ThemeVariant.Dark;
                Button settings = window.FindControl<Button>("SettingsNavigationButton")!;
                await BooruTestSupport.WaitAsync(() => settings.IsEffectivelyEnabled && settings.IsEffectivelyVisible, "the Settings navigation button");
                Activate(window, settings);
                SettingsEditor editor = window.SettingsEditor;
                window.UpdateLayout();
                Activate(window, editor.FindControl<Button>("ThemeColorsButton")!);
                ThemeColorsDialog dialog = Assert.IsType<ThemeColorsDialog>(editor.ThemeColorsWindow);
                window.PlatformImpl.Deactivated?.Invoke();
                dialog.PlatformImpl!.Activated?.Invoke();
                try
                {
                    Assert.Equal(initial, dialog.Variant);
                    Activate(dialog, dialog.TryCheckBox);
                    Assert.True(dialog.TryCheckBox.IsChecked);
                    Assert.Equal(original, window.ActualThemeVariant);

                    Control selectedVariant = initial == ThemeTokenTheme.Dark ? dialog.VariantToggle.Second : dialog.VariantToggle.First;
                    Assert.True(selectedVariant.Focus(NavigationMethod.Tab));
                    Press(dialog, initial == ThemeTokenTheme.Dark ? PhysicalKey.ArrowLeft : PhysicalKey.ArrowRight);
                    Assert.Equal(alternate, ThemeRuntime.Variant(dialog.Variant));
                    Assert.True((initial == ThemeTokenTheme.Dark ? dialog.VariantToggle.First : dialog.VariantToggle.Second).IsFocused);
                    await BooruTestSupport.WaitAsync(() => window.ActualThemeVariant == alternate, "the owner to show the trial variant");

                    Activate(dialog, dialog.TryCheckBox);
                    Assert.Equal(original, window.ActualThemeVariant);
                    Assert.Equal(savedRequest, app.RequestedThemeVariant);

                    Activate(dialog, dialog.TryCheckBox);
                    Assert.Equal(alternate, window.ActualThemeVariant);
                    dialog.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                    await BooruTestSupport.WaitAsync(() => editor.ThemeColorsWindow == null, "Escape to close the color dialog");
                    window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                    Assert.Equal(original, window.ActualThemeVariant);
                    Assert.Equal(savedRequest, app.RequestedThemeVariant);
                    Assert.Equal(preference, Config.LoadConfig(profile.Path).Theme);
                }
                finally
                {
                    if (dialog.IsVisible) dialog.CloseWithOwner();
                }
            }
            finally { runtimeHost.SetValue(null, previousHost); }
        });

    private static void Activate(Window window, Control control)
    {
        control.Focus(NavigationMethod.Tab);
        Assert.True(control.IsFocused);
        Press(window, PhysicalKey.Space);
    }

    private static void Press(Window window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
    }
}

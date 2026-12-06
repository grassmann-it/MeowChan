using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.Views.Settings;

namespace MeowChan.DesktopTests;

[Collection("Theme runtime")]
public sealed class ThemePackPreviewTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyApplyInstallsAndSelectsThePreviewedPackage(bool apply) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            Application app = Application.Current!;
            var host = typeof(ThemeRuntime).GetField("s_host", BindingFlags.Static | BindingFlags.NonPublic)!;
            object? previousHost = host.GetValue(null);
            var requestedVariant = app.RequestedThemeVariant;
            host.SetValue(null, null);
            try
            {
                ThemeRuntime.Install(app);
                Config config = new() { Theme = ThemePreference.Light, DownloadPath = Path.Combine(profile.Path, "media") };
                config.SaveConfig(profile.Path);
                byte[] original = File.ReadAllBytes(Path.Combine(profile.Path, "settings.json"));
                using SettingsEditor editor = new(config);
                Window owner = new() { Content = editor, Width = 1200, Height = 820 };
                owner.Show();
                try
                {
                    using var input = new MemoryStream(ThemePackArchiveTests.Zip());
                    ThemePack pack = await ThemePackArchive.ReadAsync(input, "paper.meowpack", config.ThemeLimits);
                    Task review = editor.ReviewImportedThemeAsync(owner, pack.Theme with { Pack = pack });
                    ThemeColorsDialog dialog = Assert.IsType<ThemeColorsDialog>(editor.ThemeColorsWindow);
                    dialog.UpdateLayout();
                    Assert.Null(dialog.Trial);
                    Assert.Equal(2, dialog.GetVisualDescendants().OfType<ThemeColorPreviewCard>().Count());
                    Assert.Equal(original, File.ReadAllBytes(Path.Combine(profile.Path, "settings.json")));
                    Assert.False(Directory.Exists(Path.Combine(profile.Path, "distribution")));
                    Assert.Null(config.ActiveUserTheme);
                    Assert.Equal(requestedVariant, app.RequestedThemeVariant);

                    if (apply) await dialog.ApplyNowAsync();
                    else dialog.Close();
                    await review.WaitAsync(TimeSpan.FromSeconds(5));

                    Config saved = Config.LoadConfig(profile.Path);
                    if (apply)
                    {
                        UserTheme selected = Assert.IsType<UserTheme>(saved.ActiveUserTheme);
                        Assert.Equal("Paper", selected.Name);
                        Guid id = Assert.IsType<Guid>(selected.PackageId);
                        string installed = Path.Combine(profile.Path, "distribution", "themes", id.ToString("N"));
                        Assert.Equal(pack.Files["theme.json"], File.ReadAllBytes(Path.Combine(installed, "theme.json")));
                    }
                    else
                    {
                        Assert.Empty(saved.UserThemes.Themes);
                        Assert.False(Directory.Exists(Path.Combine(profile.Path, "distribution")));
                        Assert.Equal(original, File.ReadAllBytes(Path.Combine(profile.Path, "settings.json")));
                        Assert.Equal(requestedVariant, app.RequestedThemeVariant);
                    }
                }
                finally
                {
                    editor.ThemeColorsWindow?.CloseWithOwner();
                    owner.Close();
                }
            }
            finally
            {
                host.SetValue(null, previousHost);
                app.RequestedThemeVariant = requestedVariant;
            }
        });
}

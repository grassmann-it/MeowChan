using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;

namespace MeowChan.DesktopTests;

/// <summary>
/// BD-08 settings, profile persistence, portable transfer and localization tests for
/// <see cref="Config.GalleryMinPictureHeight"/> (default 240, range 160-480 DIP) and the
/// gallery's per-view remembered bottom dock state (<see cref="Config.BottomDockViews"/>).
/// </summary>
[Collection("Localization")]
public sealed class GalleryBottomDockSettingsTests : IDisposable
{
    public GalleryBottomDockSettingsTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static readonly string[] GalleryBottomDockTextKeys =
    [
        "settings.bottomDock.galleryMinPictureHeight",
        "settings.bottomDock.galleryMinPictureHeightHint",
        "bottomDock.gallery.name",
        "bottomDock.gallery.tab.media",
        "bottomDock.gallery.tab.posts",
        "bottomDock.gallery.media.filmstripHidden",
        "bottomDock.gallery.media.showFilmstrip",
        "bottomDock.gallery.media.singleMedium",
        "bottomDock.gallery.posts.listName",
        "bottomDock.gallery.posts.loading",
        "bottomDock.gallery.posts.empty",
        "bottomDock.gallery.posts.noThread",
        "bottomDock.gallery.posts.loadFailed",
        "bottomDock.gallery.posts.openInThread",
        "bottomDock.gallery.posts.rowAccessible",
        "bottomDock.gallery.overlayHint"
    ];

    [Fact]
    public void GalleryMinPictureHeightDefaultsValidatesClampsCopiesAndTransfers()
    {
        Config defaults = new();
        Assert.Equal(240, defaults.GalleryMinPictureHeight);
        defaults.Validate();

        foreach (int valid in new[] { 160, 240, 480 })
        {
            Config candidate = new() { GalleryMinPictureHeight = valid };
            candidate.Validate();
        }

        foreach (int invalid in new[] { -1, 0, 159, 481, 960 })
        {
            Config candidate = new() { GalleryMinPictureHeight = invalid };
            Assert.Throws<ArgumentOutOfRangeException>(() => candidate.Validate());
        }

        // Old profile JSON without GalleryMinPictureHeight receives default 240.
        using TempDirectory legacyProfile = new();
        File.WriteAllText(Path.Combine(legacyProfile.Path, "settings.json"),
            $$"""{ "DownloadPath": {{JsonSerializer.Serialize(Path.Combine(legacyProfile.Path, "media"))}} }""");
        Config loadedLegacy = Config.LoadConfig(legacyProfile.Path);
        Assert.Null(loadedLegacy.LoadWarning);
        Assert.Equal(240, loadedLegacy.GalleryMinPictureHeight);

        // Hand-edited stored values outside 160..480 load clamped instead of rejecting the profile.
        using TempDirectory lowProfile = new();
        File.WriteAllText(Path.Combine(lowProfile.Path, "settings.json"),
            $$"""{ "DownloadPath": {{JsonSerializer.Serialize(Path.Combine(lowProfile.Path, "media"))}}, "GalleryMinPictureHeight": 40 }""");
        Config loadedLow = Config.LoadConfig(lowProfile.Path);
        Assert.Null(loadedLow.LoadWarning);
        Assert.Equal(160, loadedLow.GalleryMinPictureHeight);

        using TempDirectory highProfile = new();
        File.WriteAllText(Path.Combine(highProfile.Path, "settings.json"),
            $$"""{ "DownloadPath": {{JsonSerializer.Serialize(Path.Combine(highProfile.Path, "media"))}}, "GalleryMinPictureHeight": 900 }""");
        Config loadedHigh = Config.LoadConfig(highProfile.Path);
        Assert.Null(loadedHigh.LoadWarning);
        Assert.Equal(480, loadedHigh.GalleryMinPictureHeight);

        // Clone, CopyFrom, CopySettingsFieldsFrom and portable export/import preserve GalleryMinPictureHeight
        // while keeping profile-local BottomDockViews out of the portable snapshot.
        Config source = new() { GalleryMinPictureHeight = 320 };
        source.SetBottomDockState(BottomDockViewKind.Gallery, new BottomDockViewState(DockMode.Pinned, 312, "posts"));

        Config cloned = source.Clone();
        Assert.Equal(320, cloned.GalleryMinPictureHeight);
        Assert.Equal(new BottomDockViewState(DockMode.Pinned, 312, "posts"), cloned.GetBottomDockState(BottomDockViewKind.Gallery));

        Config copied = new();
        copied.CopyFrom(source);
        Assert.Equal(320, copied.GalleryMinPictureHeight);
        Assert.Equal(new BottomDockViewState(DockMode.Pinned, 312, "posts"), copied.GetBottomDockState(BottomDockViewKind.Gallery));

        JsonObject exported = SettingsTransfer.Export(source, "1.2.0");
        Assert.Equal(320, exported[nameof(Config.GalleryMinPictureHeight)]!.GetValue<int>());
        Assert.False(exported.ContainsKey(nameof(Config.BottomDockViews)));

        Config imported = exported.Deserialize(ConfigJsonContext.Default.Config)!;
        Assert.Equal(320, imported.GalleryMinPictureHeight);
        Assert.Empty(imported.BottomDockViews);

        Config live = new() { GalleryMinPictureHeight = 180 };
        live.SetBottomDockState(BottomDockViewKind.Gallery, new BottomDockViewState(DockMode.Rail, 296, "media"));
        live.CopySettingsFieldsFrom(imported);
        Assert.Equal(320, live.GalleryMinPictureHeight);
        Assert.Equal(new BottomDockViewState(DockMode.Rail, 296, "media"), live.GetBottomDockState(BottomDockViewKind.Gallery));
    }

    [Fact]
    public void GalleryViewPreferenceStartsOnRailRoundTripsAndNormalizesTransientOverlay()
    {
        using TempDirectory profile = new();
        Config fresh = new() { DownloadPath = Path.Combine(profile.Path, "media") };
        BottomDockViewState start = fresh.GetBottomDockState(BottomDockViewKind.Gallery);
        Assert.Equal(DockMode.Rail, start.Mode);
        Assert.Equal(280, start.Height);
        Assert.Null(start.ActiveTabId);

        // Transient overlay (AutoHide) is never persisted as its own state: it rests on the rail while keeping wish height and tab.
        fresh.SetBottomDockState(BottomDockViewKind.Gallery, new BottomDockViewState(DockMode.AutoHide, 332, "posts"));
        Assert.Equal("Rail", fresh.BottomDockViews["Gallery"].Mode);
        Assert.Equal(new BottomDockViewState(DockMode.Rail, 332, "posts"), fresh.GetBottomDockState(BottomDockViewKind.Gallery));

        // Pinned half wish height and tab survive save/load round-trip.
        fresh.SetBottomDockState(BottomDockViewKind.Gallery, new BottomDockViewState(DockMode.Pinned, 332, "posts"));
        fresh.GalleryMinPictureHeight = 192;
        fresh.SaveConfig(profile.Path);

        Config loaded = Config.LoadConfig(profile.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal(192, loaded.GalleryMinPictureHeight);
        Assert.Equal(new BottomDockViewState(DockMode.Pinned, 332, "posts"), loaded.GetBottomDockState(BottomDockViewKind.Gallery));
    }

    [Fact]
    public void SettingsEditorValidatesSavesResetsSearchesAndRefreshesGalleryMinPictureHeight() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        Config config = new()
        {
            WorkspaceMode = "Advanced",
            DownloadPath = profile.Path,
            GalleryMinPictureHeight = 260
        };
        config.SetBottomDockState(BottomDockViewKind.Gallery, new BottomDockViewState(DockMode.Pinned, 312, "posts"));
        Config? saved = null;
        (SettingsEditor editor, Window window) = Open(config, candidate => saved = candidate.Clone());
        try
        {
            NumericUpDown input = FindGalleryMinPictureHeightInput(editor);
            TextBlock error = Find<TextBlock>(editor, input.Name! + "Error");
            Button save = Find<Button>(editor, "SaveSettingsButton");

            Assert.Equal((160m, (decimal?)260m, 480m), (input.Minimum, input.Value, input.Maximum));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(input)));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(input)));
            Assert.NotNull(ToolTip.GetTip(input));
            Assert.Contains(input.Name!, editor.ResettableInputNames);

            // Below 160 blocks save with field error.
            input.Text = "100";
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(editor.HasError, "GalleryMinPictureHeight below 160 must block save.");
            Assert.True(error.IsVisible);
            Assert.Null(saved);

            editor.CancelChanges();
            Assert.Equal((decimal?)260m, input.Value);
            Assert.False(editor.HasError);
            Assert.False(error.IsVisible);

            // Above 480 blocks save with field error.
            input.Text = "600";
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(editor.HasError, "GalleryMinPictureHeight above 480 must block save.");
            Assert.True(error.IsVisible);
            Assert.Null(saved);

            editor.CancelChanges();
            Assert.False(editor.HasError);

            // Valid save updates Config.GalleryMinPictureHeight and leaves per-view Gallery dock state untouched.
            input.Value = 180;
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BooruComponentDispatcher.WaitUntil(() => saved != null, "valid GalleryMinPictureHeight saved");
            Assert.False(editor.HasError, editor.ErrorMessage);
            Assert.Equal(180, saved!.GalleryMinPictureHeight);
            Assert.Equal(180, config.GalleryMinPictureHeight);
            Assert.Equal(new BottomDockViewState(DockMode.Pinned, 312, "posts"), config.GetBottomDockState(BottomDockViewKind.Gallery));
            Assert.Equal(new BottomDockViewState(DockMode.Pinned, 312, "posts"), saved.GetBottomDockState(BottomDockViewKind.Gallery));

            // Interface section reset returns draft to 240.
            editor.ResetDraft(SettingsEditor.SettingsResetScope.Interface);
            Assert.Equal((decimal?)240m, input.Value);

            // Row menu resets only this field back to 240 without changing other bottom dock fields.
            NumericUpDown defaultHeight = Find<NumericUpDown>(editor, "BottomDockDefaultHeightInput");
            defaultHeight.Value = 360;
            input.Value = 420;
            ContextMenuEntry reset = Assert.Single(editor.ComposeRowMenu(input)!.ToModel().Entries,
                entry => entry.CommandId == SettingsRowMenu.Reset);
            Assert.True(reset.Available, reset.Reason);
            reset.Invoke!();
            Assert.Equal((decimal?)240m, input.Value);
            Assert.Equal((decimal?)360m, defaultHeight.Value);

            // Search knows the setting and reveals it live across languages.
            Assert.True(editor.HasSetting("GalleryMinPictureHeight"));
            Assert.True(editor.RevealSetting("GalleryMinPictureHeight"));
            ContextGestures.Settle(window);
            Assert.True(input.IsEffectivelyVisible);

            Texts.SetLanguage("de");
            ContextGestures.Settle(window);
            string deName = AutomationProperties.GetName(input)!;
            Texts.SetLanguage("en");
            ContextGestures.Settle(window);
            string enName = AutomationProperties.GetName(input)!;
            Assert.NotEqual(enName, deName);
        }
        finally { window.Close(); editor.Dispose(); }
    });

    [Fact]
    public void AllTwelveLanguagesCarryEveryGalleryBottomDockKeyWithIdenticalPlaceholders()
    {
        string[] codes = ["en", "de", .. Texts.BundledPackCodes()];
        Assert.Equal(12, codes.Length);

        Texts.SetLanguage("en");
        Dictionary<string, string[]> expectedPlaceholders = GalleryBottomDockTextKeys.ToDictionary(
            key => key,
            key => PlaceholdersOf(Texts.Own(key) ?? throw new InvalidOperationException("Missing English key: " + key)),
            StringComparer.Ordinal);

        foreach (string code in codes)
        {
            Texts.SetLanguage(code);
            Assert.Equal(code, Texts.Language);
            Assert.Empty(Texts.Warnings);

            foreach (string key in GalleryBottomDockTextKeys)
            {
                string? value = Texts.Own(key);
                Assert.False(string.IsNullOrWhiteSpace(value), $"{code}: missing or blank {key}");
                Assert.Equal(value!.TrimEnd(), value);
                Assert.Equal(expectedPlaceholders[key], PlaceholdersOf(value));
            }

            // Hint for GalleryMinPictureHeight formats default 240, min 160, max 480.
            string pictureHint = Texts.T("settings.bottomDock.galleryMinPictureHeightHint", 240, 160, 480);
            Assert.Matches(@"\b240\b.*\b160\b.*\b480\b", pictureHint);

            // Updated maxHeightPercentHint still carries default 70 / min 40 / max 85 and no longer hardcodes "240 px".
            string maxHint = Texts.T("settings.bottomDock.maxHeightPercentHint", 70, 40, 85);
            Assert.Matches(@"\b70\b.*\b40\b.*\b85\b", maxHint);
            Assert.DoesNotContain("240", maxHint, StringComparison.Ordinal);
        }
    }

    private static string[] PlaceholdersOf(string text) =>
        Regex.Matches(text, @"\{\d+(?:[^}]*)\}")
            .Select(match => match.Value)
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static NumericUpDown FindGalleryMinPictureHeightInput(SettingsEditor editor) =>
        editor.FindControl<NumericUpDown>("GalleryMinPictureHeightInput")
        ?? editor.FindControl<NumericUpDown>("BottomDockGalleryMinPictureHeightInput")
        ?? throw new InvalidOperationException("The settings page has no GalleryMinPictureHeight NumericUpDown.");

    private static T Find<T>(SettingsEditor editor, string name) where T : Control =>
        editor.FindControl<T>(name) ?? throw new InvalidOperationException("The settings page has no " + name + ".");

    private static (SettingsEditor Editor, Window Window) Open(Config config, Action<Config> onCandidate)
    {
        SettingsEditor editor = new(config, candidate => { onCandidate(candidate); return Task.CompletedTask; }) { IsAvailable = true };
        Window window = new() { Width = 1100, Height = 850, Content = editor, Classes = { MotionPolicy.OffClass } };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        ContextGestures.Settle(window);
        return (editor, window);
    }
}

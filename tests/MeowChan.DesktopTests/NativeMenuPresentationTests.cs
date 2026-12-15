using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using SkiaSharp;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class NativeMenuPresentationTests
{
    private static void WithApplication(Action<Application> test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        Application app = TokenApplication.Bind();
        app.RequestedThemeVariant = ThemeVariant.Light;
        ShortcutBindingsSection previous = ShortcutService.CurrentSection;
        try { test(app); }
        finally { ShortcutService.Publish(previous); }
    });

    [Fact]
    public void StatefulMenuRefreshKeepsTheLabelAndIconOfTheNextTheme() => WithApplication(app =>
    {
        var item = new MenuItem();
        string State() => app.ActualThemeVariant == ThemeVariant.Dark ? "choose_light" : "choose_dark";
        string Label() => Texts.T(State() == "choose_light" ? "shell.switchToLight" : "shell.switchToDark");
        CommandBindings.ApplyStateful(item, "appearance.theme", State, Label);
        Assert.Equal("moon", MenuIcons.KeyOf(item));
        Assert.Equal(Label(), item.Header);

        app.RequestedThemeVariant = ThemeVariant.Dark;
        Texts.SetLanguage("de");
        ShortcutService.Publish(new ShortcutBindingsSection());
        Assert.Equal("sun", MenuIcons.KeyOf(item));
        Assert.Equal(Texts.T("shell.switchToLight"), item.Header);
    });

    [Fact]
    public void ReapplyAndShortcutPublishReuseIconButRefreshLabelsAndShortcuts() => WithApplication(app =>
    {
        string label = "First", shortcut = "F8";
        NativeMenuItem item = CommandBindings.CreateNativeMenuItem("media.export-original", () => { },
            label: () => label, shortcut: () => shortcut);
        object icon = item.Icon!;
        int iconChanges = 0;
        item.PropertyChanged += (_, e) => { if (e.Property == NativeMenuItem.IconProperty) iconChanges++; };
        int observers = CommandBindings.ObserverCount;
        for (int i = 0; i < 1000; i++)
            CommandBindings.Apply(item, "media.export-original", () => label, () => shortcut);
        Assert.Same(icon, item.Icon);
        Assert.Equal(0, iconChanges);
        Assert.Equal(observers, CommandBindings.ObserverCount);
        label = "Second";
        shortcut = "F9";
        ShortcutService.Publish(new ShortcutBindingsSection());
        Assert.Equal("Second  F9", item.Header);
        Assert.Same(icon, item.Icon);
        Assert.Equal(0, iconChanges);
        Assert.Null(item.Gesture);

        // The normal catalog presentation also updates on rebinding and language re-apply.
        CommandBindings.Apply(item, "media.export-original");
        ShortcutService.Publish(new ShortcutBindingsSection().Set("media.export-original", [ShortcutGesture.Parse("F9")]));
        Assert.Equal(CommandCatalog.Label("media.export-original") + "  " + CommandCatalog.ShortcutDisplay("media.export-original"), item.Header);
        Texts.SetLanguage("de");
        CommandBindings.Apply(item, "media.export-original");
        Assert.StartsWith("Exportieren", item.Header);
        Assert.Same(icon, item.Icon);
        Assert.Equal(0, iconChanges);
    });

    [Fact]
    public void ThemeAndMaskChangesReplaceIconAndReturningReusesOriginal() => WithApplication(app =>
    {
        NativeMenuItem item = new();
        CommandBindings.Apply(item, "media.export-original");
        Bitmap light = Assert.IsType<Bitmap>(item.Icon);
        AssertToneAndAlpha(light, "media.export-original", 30);
        int changes = 0;
        item.PropertyChanged += (_, e) => { if (e.Property == NativeMenuItem.IconProperty) changes++; };
        app.RequestedThemeVariant = ThemeVariant.Dark;
        Assert.Equal(ThemeVariant.Dark, app.ActualThemeVariant);
        CommandBindings.Apply(item, "media.export-original");
        Bitmap dark = Assert.IsType<Bitmap>(item.Icon);
        Assert.NotSame(light, dark);
        AssertToneAndAlpha(dark, "media.export-original", 240);
        app.RequestedThemeVariant = ThemeVariant.Light;
        CommandBindings.Apply(item, "media.export-original");
        Assert.Same(light, item.Icon);
        CommandBindings.Apply(item, "media.copy-path");
        Assert.NotSame(light, item.Icon);
        CommandBindings.Apply(item, "media.export-original");
        Assert.Same(light, item.Icon);
        Assert.Equal(4, changes);

        // ApplyNativeIcon updates submenu/standalone native items on theme change without adding custom headers.
        NativeMenuItem submenu = new("Profile");
        CommandBindings.ApplyNativeIcon(submenu, "profile.open-folder");
        Assert.Equal("Profile", submenu.Header);
        Bitmap folderLight = Assert.IsType<Bitmap>(submenu.Icon);
        AssertToneAndAlpha(folderLight, "profile.open-folder", 30);
        app.RequestedThemeVariant = ThemeVariant.Dark;
        ShortcutService.Publish(new ShortcutBindingsSection());
        Bitmap folderDark = Assert.IsType<Bitmap>(submenu.Icon);
        Assert.NotSame(folderLight, folderDark);
        AssertToneAndAlpha(folderDark, "profile.open-folder", 240);
    });

    [Fact]
    public void CacheIsBoundedByDistinctCatalogMasksAndTwoTonesNotItemOrCommandCount() => WithApplication(app =>
    {
        var observed = new Dictionary<(string Role, bool Dark), Bitmap>();
        for (int pass = 0; pass < 3; pass++)
        {
            foreach (bool dark in new[] { false, true })
            {
                app.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                foreach (CommandDefinition command in CommandCatalog.All)
                {
                    NativeMenuItem item = new();
                    CommandBindings.RefreshNativeIcon(item, command.Id);
                    Bitmap icon = Assert.IsType<Bitmap>(item.Icon);
                    var key = (IconCatalog.Role(command.Icon), dark);
                    if (observed.TryGetValue(key, out Bitmap? prior)) Assert.Same(prior, icon);
                    else observed.Add(key, icon);
                }
            }
        }
        int bound = 2 * CommandCatalog.All.Select(c => IconCatalog.Role(c.Icon))
            .Distinct(StringComparer.Ordinal).Count();
        Assert.Equal(bound, observed.Count);
        Assert.Equal(bound, observed.Values.Distinct(ReferenceEqualityComparer.Instance).Count());

        NativeMenuItem invalid = new();
        CommandBindings.Apply(invalid, "media.export-original");
        Bitmap priorIcon = Assert.IsType<Bitmap>(invalid.Icon);
        int observers = CommandBindings.ObserverCount;
        for (int i = 0; i < 10; i++)
        {
            Assert.Throws<KeyNotFoundException>(() => CommandBindings.Apply(new NativeMenuItem(), "not-a-catalog-command-" + i));
            Assert.Throws<KeyNotFoundException>(() => CommandBindings.Apply(invalid, "not-a-catalog-command-" + i));
        }
        Assert.Equal(observers, CommandBindings.ObserverCount);
        ShortcutService.Publish(new ShortcutBindingsSection());
        Assert.Same(priorIcon, invalid.Icon);
    });

    [Fact]
    public void RemovingOneMenuConsumerDoesNotInvalidateSharedBitmap() => WithApplication(app =>
    {
        NativeMenu menu = new();
        NativeMenuItem first = CommandBindings.CreateNativeMenuItem("media.export-original", () => { });
        NativeMenuItem second = CommandBindings.CreateNativeMenuItem("media.export-original", () => { });
        menu.Items.Add(first);
        Bitmap shared = Assert.IsType<Bitmap>(first.Icon);
        Assert.Same(shared, second.Icon);
        menu.Items.Clear();
        first.Icon = null; // Detach the borrowed image; the application cache owns its lifetime.
        AssertToneAndAlpha(Assert.IsType<Bitmap>(second.Icon), "media.export-original", 30);
        CommandBindings.Apply(new NativeMenuItem(), "media.export-original");
        AssertToneAndAlpha(shared, "media.export-original", 30);
    });

    [Fact]
    public void CallerOwnedTrayIconIsNotReplacedByApplyOrShortcutPublication() => WithApplication(app =>
    {
        using Stream source = AssetLoader.Open(new Uri(CommandBindings.IconUri("download")));
        using Bitmap owned = new(source);
        NativeMenuItem item = new();
        CommandBindings.Apply(item, "media.export-original");
        Assert.NotSame(owned, item.Icon);
        item.Icon = owned;
        int iconChanges = 0;
        item.PropertyChanged += (_, e) => { if (e.Property == NativeMenuItem.IconProperty) iconChanges++; };
        string label = "First";
        CommandBindings.Apply(item, "media.export-original", () => label, applyIcon: false);
        Assert.Same(owned, item.Icon);
        label = "Changed";
        app.RequestedThemeVariant = ThemeVariant.Dark;
        ShortcutService.Publish(new ShortcutBindingsSection().Set("media.export-original", [ShortcutGesture.Parse("F9")]));
        Assert.Same(owned, item.Icon);
        Assert.Equal(0, iconChanges);
        Assert.Equal("Changed  " + CommandCatalog.ShortcutDisplay("media.export-original"), item.Header);
        Assert.Null(item.Gesture);
        NativeMenuItem shared = new();
        CommandBindings.ApplyNativeIcon(shared, "media.export-original");
        Bitmap original = Assert.IsType<Bitmap>(shared.Icon);
        Assert.NotSame(owned, original);
        string role = CommandCatalog.Get("media.export-original").Icon;
        NativeMenuItem tray = new();
        CommandBindings.Apply(tray, "media.export-original", applyIcon: false);
        IconRuntime.FollowNative(tray, role, () => true);
        Assert.Same(original, tray.Icon);
        ShortcutService.Publish(new ShortcutBindingsSection());
        Assert.Same(original, tray.Icon);

        byte[] replacement = new byte[IconPack.MaskSize * IconPack.MaskSize];
        Array.Fill(replacement, byte.MaxValue, 0, replacement.Length / 2);
        IconPack? previousPack = IconRuntime.ActivePack;
        try
        {
            IconRuntime.Publish(new IconPack("Test", "Test", "CC0-1.0", new Dictionary<string, byte[]> { [role] = replacement }), 32);
            Bitmap replaced = Assert.IsType<Bitmap>(shared.Icon);
            Assert.NotSame(original, replaced);
            Assert.Same(replaced, tray.Icon);
            Assert.Same(owned, item.Icon);
            Assert.Equal(0, iconChanges);
            using MemoryStream encoded = new();
            replaced.Save(encoded);
            using SKBitmap mask = SKBitmap.Decode(encoded.ToArray());
            Assert.Equal(new SKColor(240, 240, 240), mask.GetPixel(0, 0));
            Assert.Equal(0, mask.GetPixel(0, mask.Height - 1).Alpha);
        }
        finally { IconRuntime.Publish(previousPack, 32); }
        AssertToneAndAlpha(Assert.IsType<Bitmap>(shared.Icon), "media.export-original", 240);
        Assert.Same(owned, item.Icon);
        Assert.Equal(0, iconChanges);
        using MemoryStream pixels = new();
        owned.Save(pixels); // Apply/Publish did not dispose the caller-owned image either.
        Assert.True(pixels.Length > 0);
        item.Icon = null; // Only this caller owns and disposes its source; no shared icon was handed to it.
    });

    [Fact]
    public void MacNativeIconsFollowSystemAppearanceOverAppTheme() => WithApplication(app =>
    {
        Assert.True(CommandBindings.UseDarkNativeIcons(isMacOS: true, PlatformThemeVariant.Dark, ThemeVariant.Light));
        Assert.False(CommandBindings.UseDarkNativeIcons(isMacOS: true, PlatformThemeVariant.Light, ThemeVariant.Dark));
        Assert.True(CommandBindings.UseDarkNativeIcons(isMacOS: true, platformTheme: null, ThemeVariant.Dark));
        Assert.False(CommandBindings.UseDarkNativeIcons(isMacOS: true, platformTheme: null, ThemeVariant.Light));

        Assert.False(CommandBindings.UseDarkNativeIcons(isMacOS: false, PlatformThemeVariant.Dark, ThemeVariant.Light));
        Assert.True(CommandBindings.UseDarkNativeIcons(isMacOS: false, PlatformThemeVariant.Light, ThemeVariant.Dark));

        NativeMenuItem item = new();
        CommandBindings.RefreshNativeIcon(item, "media.export-original");
        Bitmap light = Assert.IsType<Bitmap>(item.Icon);
        int changes = 0;
        item.PropertyChanged += (_, e) => { if (e.Property == NativeMenuItem.IconProperty) changes++; };
        CommandBindings.RefreshNativeIcon(item, "media.export-original");
        Assert.Equal(0, changes);
        app.RequestedThemeVariant = ThemeVariant.Dark;
        CommandBindings.RefreshNativeIcon(item, "media.export-original");
        Assert.NotSame(light, item.Icon);
        Assert.Equal(1, changes);
    });

    private static void AssertToneAndAlpha(Bitmap bitmap, string id, byte tone)
    {
        using Stream source = AssetLoader.Open(new Uri(CommandBindings.IconUri(CommandCatalog.Get(id).Icon)));
        using SKBitmap mask = SKBitmap.Decode(source);
        using MemoryStream encoded = new();
        bitmap.Save(encoded);
        using SKBitmap actual = SKBitmap.Decode(encoded.ToArray());
        Assert.Equal(24, actual.Width);
        Assert.Equal(24, actual.Height);
        Assert.Equal(actual.Width * 2, mask.Width);
        Assert.Equal(actual.Height * 2, mask.Height);
        int opaque = 0;
        for (int y = 0; y < actual.Height; y++)
            for (int x = 0; x < actual.Width; x++)
            {
                SKColor pixel = actual.GetPixel(x, y);
                int sx = 2 * x, sy = 2 * y;
                int alpha = mask.GetPixel(sx, sy).Alpha + mask.GetPixel(sx + 1, sy).Alpha
                    + mask.GetPixel(sx, sy + 1).Alpha + mask.GetPixel(sx + 1, sy + 1).Alpha;
                Assert.Equal((alpha + 2) / 4, pixel.Alpha);
                if (pixel.Alpha != 255) continue; // Avoid RGB rounding from premultiplication on antialiased edges.
                opaque++;
                Assert.Equal(tone, pixel.Red);
                Assert.Equal(tone, pixel.Green);
                Assert.Equal(tone, pixel.Blue);
            }
        Assert.True(opaque > 0);
    }
}

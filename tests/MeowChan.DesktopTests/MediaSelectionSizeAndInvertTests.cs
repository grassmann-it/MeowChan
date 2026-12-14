using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Platform;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaSelectionSizeAndInvertTests : IDisposable
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private readonly string _previousLanguage = Texts.Language;

    public MediaSelectionSizeAndInvertTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_previousLanguage);
    }

    [Fact]
    public void SelectionStatusFormatsCountAndTotalSizeInEnglishAndGerman() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        TokenApplication.Bind();
        MediaPage page = new(_ => throw new InvalidOperationException("No archive access in the selection status test."));
        try
        {
            // Three saved entries summing to 3.5 MiB (3,670,016 bytes) plus one missing entry whose length must not count.
            MediaLibraryEntry[] entries =
            [
                Entry(0, 1_048_576, MediaLibraryPresence.Present),
                Entry(1, 1_572_864, MediaLibraryPresence.Present),
                Entry(2, 1_048_576, MediaLibraryPresence.Present),
                Entry(3, 5_000_000, MediaLibraryPresence.Missing)
            ];
            Populate(page, entries);
            ReservedTextBlock counter = Get<ReservedTextBlock>(page, "_selectionText");

            page.Grid.Selection.SelectRange(0, 2);
            Texts.SetLanguage("en");
            Invoke(page, "LocalizeSelection");
            Assert.Equal("3 selected · 3.5 MiB", counter.Text);

            Texts.SetLanguage("de");
            Invoke(page, "LocalizeSelection");
            Assert.Equal("3 ausgewählt · 3,5 MiB", counter.Text);

            page.Grid.Selection.SelectAll();
            Texts.SetLanguage("en");
            Invoke(page, "LocalizeSelection");
            Assert.Equal("4 selected, 1 of them not saved · 3.5 MiB", counter.Text);

            Texts.SetLanguage("de");
            Invoke(page, "LocalizeSelection");
            Assert.Equal("4 ausgewählt, davon 1 nicht gespeichert · 3,5 MiB", counter.Text);

            page.Grid.Selection.Clear();
            page.Grid.Selection.Select(3);
            Texts.SetLanguage("en");
            Invoke(page, "LocalizeSelection");
            Assert.Equal("1 selected · not saved", counter.Text);

            Texts.SetLanguage("de");
            Invoke(page, "LocalizeSelection");
            Assert.Equal("1 ausgewählt · nicht gespeichert", counter.Text);
        }
        finally { page.EndLifetime(); }
    });

    [Fact]
    public void InvertSelectionTogglesTilesViaMethodButtonAndShortcut() => MediaTileEnterTests.Run(fixture =>
    {
        fixture.Grid.Selection.Select(0);
        fixture.Grid.Selection.Select(2);
        Assert.Equal([0, 2], fixture.Grid.Selection.SelectedIndexes.Order().ToArray());

        fixture.Page.InvertSelection();
        Assert.Equal([1, 3], fixture.Grid.Selection.SelectedIndexes.Order().ToArray());

        KeyGesture gesture = ShortcutGesture.Parse(CommandCatalog.Get("media.select-invert").Shortcut!)
            .Resolve(EffectiveShortcutBindings.CurrentPlatform);
        fixture.Press(fixture.Container(1), gesture.Key, gesture.KeyModifiers);
        Assert.True(fixture.LastHandled);
        Assert.Equal([0, 2], fixture.Grid.Selection.SelectedIndexes.Order().ToArray());

        Button invert = fixture.Page.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "MediaSelectionInvert");
        Assert.True(invert.IsEnabled);
        invert.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal([1, 3], fixture.Grid.Selection.SelectedIndexes.Order().ToArray());

        fixture.Grid.Selection.SelectAll();
        Assert.Equal(4, fixture.Grid.Selection.Count);
        fixture.Page.InvertSelection();
        Assert.Equal(0, fixture.Grid.Selection.Count);

        fixture.Page.InvertSelection();
        Assert.Equal([0, 1, 2, 3], fixture.Grid.Selection.SelectedIndexes.Order().ToArray());
    });

    [Fact]
    public void SelectAllSummarizeAndInvertScaleToTwoHundredThousandTiles() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        TokenApplication.Bind();
        MediaPage page = new(_ => throw new InvalidOperationException("No archive access in the scale test."));
        try
        {
            const int count = 200_000;
            MediaLibraryEntry sharedEntry = Entry(0, 1024, MediaLibraryPresence.Present);
            MediaLibraryTile sharedTile = new(sharedEntry, [sharedEntry]);
            MediaLibraryTile[] tiles = new MediaLibraryTile[count];
            MediaLibraryTileRow[] rows = new MediaLibraryTileRow[count];
            for (int i = 0; i < count; i++)
            {
                tiles[i] = sharedTile;
                rows[i] = new MediaLibraryTileRow(sharedTile, i);
            }
            Set(page, "_tiles", tiles);
            Set(page, "_shown", new[] { sharedEntry });
            page.Grid.ItemsSource = rows;
            ReservedTextBlock counter = Get<ReservedTextBlock>(page, "_selectionText");

            page.Grid.Selection.SelectAll();
            Assert.Equal(count, page.Grid.Selection.Count);
            Assert.Equal("200,000 selected · 195.3 MiB", counter.Text);

            page.InvertSelection();
            Assert.Equal(0, page.Grid.Selection.Count);
            Assert.Equal(string.Empty, counter.Text);

            page.Grid.Selection.Select(0);
            page.Grid.Selection.Select(count - 1);
            page.InvertSelection();
            Assert.Equal(count - 2, page.Grid.Selection.Count);
            Assert.False(page.Grid.Selection.IsSelected(0));
            Assert.True(page.Grid.Selection.IsSelected(1));
            Assert.True(page.Grid.Selection.IsSelected(count - 2));
            Assert.False(page.Grid.Selection.IsSelected(count - 1));
        }
        finally { page.EndLifetime(); }
    });

    [Fact]
    public void ContactSheetTileLimitGatesSelectionActionAndTooltip() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        TokenApplication.Bind();
        MediaPage page = new(_ => throw new InvalidOperationException("No archive access in the contact sheet limit test."));
        try
        {
            MediaLibraryEntry[] entries = Enumerable.Range(0, 12).Select(i => Entry(i, 4096, MediaLibraryPresence.Present)).ToArray();
            Populate(page, entries);
            Button contactSheet = Get<Button>(page, "_selContactSheet");

            page.ContactSheetMaxTiles = 10;
            page.Grid.Selection.SelectRange(0, 10);
            Assert.Equal(11, page.Grid.Selection.Count);
            Assert.False(contactSheet.IsEnabled);
            Assert.Equal(Texts.T("media.selection.contactSheet.limit", 10), ToolTip.GetTip(contactSheet));

            page.ContactSheetMaxTiles = 15;
            Assert.NotEqual(Texts.T("media.selection.contactSheet.limit", 10), ToolTip.GetTip(contactSheet));
            Assert.Equal(15, page.ContactSheetMaxTiles);

            page.ContactSheetMaxTiles = 999;
            Assert.Equal(Config.ContactSheetMaxTilesMaximum, page.ContactSheetMaxTiles);
            page.ContactSheetMaxTiles = 0;
            Assert.Equal(Config.ContactSheetMaxTilesMinimum, page.ContactSheetMaxTiles);
        }
        finally { page.EndLifetime(); }
    });

    [Theory]
    [InlineData(ShortcutPlatform.Windows, "Ctrl+Shift+V")]
    [InlineData(ShortcutPlatform.Linux, "Ctrl+Shift+V")]
    [InlineData(ShortcutPlatform.MacOS, "⇧⌘V")]
    public void InvertSelectionShortcutSatisfiesCrossPlatformDefaultAndYieldInvariants(ShortcutPlatform platform, string expectedDisplay)
    {
        const string id = "media.select-invert";
        EffectiveShortcutBindings defaults = EffectiveShortcutBindings.Build(null, platform);
        Assert.Empty(defaults.Issues);
        Assert.Equal(expectedDisplay, defaults.Display(id));
        Assert.Contains(id, EffectiveShortcutBindings.YieldingDefaultCommandIds);
        Assert.True(EffectiveShortcutBindings.YieldsOn(id, platform));
        Assert.True(EffectiveShortcutBindings.DefaultsRevision >= 38);

        ShortcutGesture gesture = Assert.Single(defaults.For(id));
        Assert.Null(EffectiveShortcutBindings.InvalidReason(gesture, platform));
        Assert.False(EffectiveShortcutBindings.IsSingleCharacterKey(gesture));
        if (platform == ShortcutPlatform.MacOS)
        {
            KeyGesture resolved = gesture.Resolve(platform);
            Assert.False(EffectiveShortcutBindings.IsMacSystemKey(resolved.Key, resolved.KeyModifiers));
        }

        ShortcutBindingsSection saved = new ShortcutBindingsSection().Set("navigation.about", [gesture]);
        EffectiveShortcutBindings overridden = EffectiveShortcutBindings.Build(saved, platform);
        Assert.DoesNotContain(overridden.Issues, issue => issue.BlocksSave);
        Assert.Single(overridden.For("navigation.about"));
        Assert.Empty(overridden.For(id));
    }

    [Fact]
    public void NewMediaSelectionAndContactSheetKeysExistInBuiltInsAndAllBundledPacks()
    {
        string[] keys =
        [
            "command.media.select-invert",
            "media.selection.invert.hint",
            "budgets.contactSheetMaxTiles",
            "budgets.contactSheetMaxTilesHint"
        ];
        foreach (string key in keys)
        {
            Assert.True(BuiltInCatalog.English.TryGetValue(key, out string? en) && !string.IsNullOrWhiteSpace(en), key);
            Assert.True(BuiltInCatalog.German.TryGetValue(key, out string? de) && !string.IsNullOrWhiteSpace(de), key);
        }
        foreach (string code in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
        {
            Texts.SetLanguage(code);
            Assert.Equal(code, Texts.Language);
            Assert.Empty(Texts.Warnings);
            foreach (string key in keys)
            {
                string? own = Texts.Own(key);
                Assert.False(string.IsNullOrWhiteSpace(own), $"{code}: missing {key}");
                if (code != "en")
                    Assert.NotEqual(BuiltInCatalog.English[key], own);
            }
            string formattedHint = Texts.T("budgets.contactSheetMaxTilesHint", 100, 1, 500);
            Assert.Contains("100", formattedHint);
            Assert.Contains("1", formattedHint);
            Assert.Contains("500", formattedHint);
            Assert.DoesNotContain("{0}", formattedHint);
            Assert.DoesNotContain("{1}", formattedHint);
            Assert.DoesNotContain("{2}", formattedHint);
        }
    }

    [Fact]
    public void SettingsEditorExposesValidatesSavesAndResetsContactSheetMaxTiles() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory directory = new();
        Config? saved = null;
        Config config = new()
        {
            DownloadPath = Path.Combine(directory.Path, "media"),
            ContactSheetMaxTiles = 150
        };
        SettingsEditor editor = new(config, candidate => { saved = candidate; return Task.CompletedTask; }) { IsAvailable = true };
        try
        {
            Assert.True(editor.RevealSetting(nameof(Config.ContactSheetMaxTiles)));
            NumericUpDown input = Assert.Single(editor.GetLogicalDescendants().OfType<NumericUpDown>(),
                control => AutomationProperties.GetAutomationId(control) == "ContactSheetMaxTilesInput");
            Assert.Equal((1m, 500m, (decimal?)150m), (input.Minimum, input.Maximum, input.Value));
            Assert.Equal(Texts.T("budgets.contactSheetMaxTiles"), AutomationProperties.GetName(input));

            input.Text = "501";
            ClickSave(editor);
            Assert.True(editor.HasError);
            Assert.Null(saved);

            editor.ComposeRowMenu(input)!.ToModel().Entries
                .Single(entry => entry.CommandId == SettingsRowMenu.Reset).Invoke!();
            Assert.Equal(100m, input.Value);

            input.Value = 220;
            ClickSave(editor);
            BooruComponentDispatcher.Wait(BooruTestSupport.WaitAsync(() => !editor.IsBusy, "contact sheet limit save"));
            Assert.False(editor.HasError, editor.ErrorMessage);
            Assert.Equal(220, Assert.IsType<Config>(saved).ContactSheetMaxTiles);

            editor.ResetDraft(SettingsEditor.SettingsResetScope.LimitsArchiveIndex);
            Assert.Equal(100m, input.Value);
        }
        finally { editor.EndLifetime(); }
    });

    private static void ClickSave(SettingsEditor editor)
    {
        Button save = Assert.Single(editor.GetLogicalDescendants().OfType<Button>(), button =>
            ControlAutomationPeer.CreatePeerForElement(button)?.GetAutomationId() == "SaveSettingsButton");
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static MediaLibraryEntry Entry(int index, long? length, MediaLibraryPresence presence) => new(
        BooruMediaIdentity.Thread(index.ToString()), "Fixture " + index, 0, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch,
        null, null, null, null, null, "/synthetic/not-opened", "asset-" + index, new string('b', 64), length,
        BooruMediaIdentity.MediaIdentifier(index.ToString()), "original", index + ".png", SavedMediaKind.Image,
        presence, true, false);

    private static void Populate(MediaPage page, MediaLibraryEntry[] entries)
    {
        MediaLibraryTile[] tiles = entries.Select(entry => new MediaLibraryTile(entry, [entry])).ToArray();
        Set(page, "_tiles", tiles);
        Set(page, "_shown", entries);
        page.Grid.ItemsSource = tiles.Select((tile, index) => new MediaLibraryTileRow(tile, index)).ToArray();
    }

    private static void Set(MediaPage page, string name, object value) =>
        typeof(MediaPage).GetField(name, Private)!.SetValue(page, value);

    private static T Get<T>(MediaPage page, string name) =>
        (T)typeof(MediaPage).GetField(name, Private)!.GetValue(page)!;

    private static void Invoke(MediaPage page, string name) =>
        typeof(MediaPage).GetMethod(name, Private)!.Invoke(page, null);
}

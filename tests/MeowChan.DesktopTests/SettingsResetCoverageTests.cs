using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.PluginHost.Taggers;
using MeowChan.PluginSdk;

namespace MeowChan.DesktopTests;

/// <summary>
/// ST-02 (final review 17.11.2026): "Reset all editable settings" and the section "Reset" buttons said "Defaults loaded into the draft", but the tag
/// queue limits, the media widths, the tagging group, the folder-source limits and the header tagline stayed as they were. These tests run the real
/// editor (no window): they enumerate the inputs from the control tree under the seven resettable pages, move every one of them away from its default,
/// run the reset and compare each input with a second editor that was loaded from <c>new Config()</c>, so a new input that no reset reaches fails
/// here by name. The default is read from that editor and not from a list in the test, because several inputs show a derived value (the bandwidth in
/// MiB, the language, the tagline quip that the language has).
/// </summary>
[Collection("Gallery viewer construction")]
public sealed class SettingsResetCoverageTests : IDisposable
{
    public SettingsResetCoverageTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    // The pages the section Resets and Reset all are responsible for, and the scope of the Reset button each one carries. The work-views page and the
    // shortcut editor are not here on purpose: they have no Reset (the shortcut bindings are never reset by this surface).
    private static readonly (string Page, SettingsEditor.SettingsResetScope Scope)[] Sections =
    [
        ("SettingsInterfacePage", SettingsEditor.SettingsResetScope.Interface),
        ("SettingsReadingMediaPage", SettingsEditor.SettingsResetScope.ReadingMedia),
        ("SettingsDownloadsPage", SettingsEditor.SettingsResetScope.Downloads),
        ("SettingsWorkerBudgetsPage", SettingsEditor.SettingsResetScope.WorkerBudgets),
        ("SettingsUpdatesPage", SettingsEditor.SettingsResetScope.Updates),
        ("SettingsNotificationsSection", SettingsEditor.SettingsResetScope.Notifications),
        ("SettingsBehaviorPage", SettingsEditor.SettingsResetScope.Behavior),
    ];

    // The one input that is hidden on purpose: the compatibility switch of the gallery overlay is the same stored value as the visible
    // "overlay controls" switch (Gallery auto-hide is one choice), so it has no reset of its own.
    private static readonly string[] HiddenAliases = ["GalleryAutoHideControlsInput"];

    private sealed record Probe(Control Control, string Name, SettingsEditor.SettingsResetScope Scope);

    /// <summary>Builds two editors over <c>new Config()</c>: the one the test moves and an untouched one that shows the defaults.</summary>
    private static void WithEditors(Action<SettingsEditor, SettingsEditor> test) => WithEditors(new Config(), test);

    private static void WithEditors(Config config, Action<SettingsEditor, SettingsEditor> test, bool localTagger = false) =>
        ReaderSettingsEditorTests.RunWithSettingsResources(() =>
    {
        using IDisposable? features = localTagger ? DesktopFeatureFlags.OverrideForTests(marketplace: false, localTagger: true) : null;
        using SettingsEditor editor = new(config);
        using SettingsEditor defaults = new(new Config());
        test(editor, defaults);
    });

    [Fact]
    public void BehaviorResetReturnsSubmitOnPasteToOff()
    {
        WithEditors(new Config { SubmitUrlsOnPaste = true }, (editor, _) =>
        {
            editor.IsAvailable = true;
            var toggle = editor.FindControl<ToggleSwitch>("SubmitUrlsOnPasteInput")!;
            Assert.True(toggle.IsChecked);
            editor.ResetDraft(SettingsEditor.SettingsResetScope.Behavior);
            Assert.False(editor.SubmitUrlsOnPaste);
            Assert.False(toggle.IsChecked);
        });
    }

    [Fact]
    public void InterfaceResetReturnsWindowMaterialToOff()
    {
        var config = new Config { WindowMaterial = "Automatic" };
        WithEditors(config, (editor, _) =>
        {
            editor.IsAvailable = true;
            Assert.Equal(WindowMaterialMode.Automatic, editor.WindowMaterialDraft.Mode);
            editor.ResetDraft(SettingsEditor.SettingsResetScope.Interface);
            Assert.Equal(WindowMaterialMode.Off, editor.WindowMaterialDraft.Mode);
            Assert.Equal("Automatic", config.WindowMaterial);
        });
    }

    [Fact]
    public void TheResetStatusIsRetiredByTheNextEditAndByDiscard()
    {
        // "Defaults loaded into the draft. Save to apply them." is only true right after the reset. An edit or a discard
        // replaces those defaults, so the footer must reflect the current draft.
        WithEditors((editor, _) =>
        {
            editor.IsAvailable = true;
            TextBlock status = editor.FindControl<TextBlock>("SettingsFooterStatusText")!;
            editor.ResetDraft(SettingsEditor.SettingsResetScope.Downloads);
            Assert.True(status.IsVisible);
            Assert.Equal(Texts.T("settings.reset.done"), status.Text);

            editor.RecheckTimer = 90;
            Assert.True(status.IsVisible);
            Assert.Equal(Texts.T("settings.unsaved"), status.Text);
            Assert.Equal(status.Text, editor.StatusMessage);

            editor.ResetDraft(SettingsEditor.SettingsResetScope.Downloads);
            Assert.True(status.IsVisible);
            editor.CancelChanges();
            Assert.NotEqual(Texts.T("settings.reset.done"), status.Text);
            Assert.Null(editor.StatusMessage);
        });
    }

    [Fact]
    public void MediaVerificationInputsValidateSaveDiscardAndResetTheDownloadDraft()
    {
        using TempDirectory profile = new();
        new Config
        {
            WorkspaceMode = "Advanced", DownloadPath = profile.Path,
            CompletedMediaVerificationHours = 120, CompletedMediaVerificationsPerMinute = 30
        }.SaveConfig(profile.Path);
        Config config = Config.LoadConfig(profile.Path);
        WithEditors(config, (editor, _) =>
        {
            editor.IsAvailable = true;
            NumericUpDown hours = ById<NumericUpDown>(editor, "CompletedMediaVerificationHoursInput");
            NumericUpDown rate = ById<NumericUpDown>(editor, "CompletedMediaVerificationsPerMinuteInput");
            ToggleSwitch onlyOnChange = ById<ToggleSwitch>(editor, "CheckInactiveMediaOnlyOnChangeInput");
            Button save = editor.FindControl<Button>("SaveSettingsButton")!;
            Assert.Equal((1m, (decimal?)120m, 720m), (hours.Minimum, hours.Value, hours.Maximum));
            Assert.Equal((1m, (decimal?)30m, 600m), (rate.Minimum, rate.Value, rate.Maximum));
            Assert.Equal(editor.CompletedMediaVerificationHoursHint, Assert.IsType<TextBlock>(ToolTip.GetTip(hours)).Text);
            Assert.Equal(editor.CompletedMediaVerificationsPerMinuteHint, Assert.IsType<TextBlock>(ToolTip.GetTip(rate)).Text);
            Assert.Equal(editor.CheckInactiveMediaOnlyOnChangeLabel, AutomationProperties.GetName(onlyOnChange));
            Assert.Equal(editor.CheckInactiveMediaOnlyOnChangeHint, AutomationProperties.GetHelpText(onlyOnChange));
            Assert.Contains("CheckInactiveMediaOnlyOnChangeInput", editor.ResettableInputNames);
            Assert.True(onlyOnChange.IsChecked);

            hours.Text = "721";
            rate.Text = "0";
            onlyOnChange.IsChecked = false;
            Save();
            Assert.True(editor.HasError);
            Assert.True(editor.FindControl<TextBlock>("CompletedMediaVerificationHoursInputError")!.IsVisible);
            Assert.True(editor.FindControl<TextBlock>("CompletedMediaVerificationsPerMinuteInputError")!.IsVisible);
            AssertStored(120, 30, true);

            editor.CancelChanges();
            Assert.Equal(120m, hours.Value);
            Assert.Equal(30m, rate.Value);
            Assert.True(onlyOnChange.IsChecked);
            hours.Value = 24;
            rate.Value = 125;
            onlyOnChange.IsChecked = false;
            Assert.Equal(24m, editor.CompletedMediaVerificationHours);
            Assert.Equal(125m, editor.CompletedMediaVerificationsPerMinute);
            Save();
            Assert.False(editor.HasError, editor.ErrorMessage);
            AssertStored(24, 125, false);

            editor.ResetDraft(SettingsEditor.SettingsResetScope.Downloads);
            editor.DownloadPath = profile.Path;
            Assert.Equal(72m, hours.Value);
            Assert.Equal(60m, rate.Value);
            Assert.True(onlyOnChange.IsChecked);
            AssertStored(24, 125, false);
            Save();
            Assert.False(editor.HasError, editor.ErrorMessage);
            AssertStored(72, 60, true);

            void Save()
            {
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                BooruComponentDispatcher.Wait(WaitForSaveAsync(editor));
            }
        });

        void AssertStored(int expectedHours, int expectedRate, bool expectedOnlyOnChange)
        {
            Config stored = Config.LoadConfig(profile.Path);
            Assert.Equal(expectedHours, stored.CompletedMediaVerificationHours);
            Assert.Equal(expectedRate, stored.CompletedMediaVerificationsPerMinute);
            Assert.Equal(expectedOnlyOnChange, stored.CheckInactiveMediaOnlyOnChange);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResetPersistsTheDefaultSidebarPreviewPixelLimit(bool all)
    {
        using TempDirectory profile = new();
        new Config { SidebarPreviewMaximumPixels = 2_000_000, DownloadPath = profile.Path }.SaveConfig(profile.Path);
        Config config = Config.LoadConfig(profile.Path);
        WithEditors(config, (editor, _) =>
        {
            editor.IsAvailable = true;
            editor.ResetDraft(all ? SettingsEditor.SettingsResetScope.All : SettingsEditor.SettingsResetScope.ReadingMedia);
            // Reset all also resets the download destination. Save against this fixture directory.
            editor.DownloadPath = profile.Path;
            editor.FindControl<Button>("SaveSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BooruComponentDispatcher.Wait(WaitForSaveAsync(editor));
            Assert.False(editor.HasError, editor.ErrorMessage);
            Assert.Equal(Config.SidebarPreviewMaximumPixelsDefault, Config.LoadConfig(profile.Path).SidebarPreviewMaximumPixels);
        });
    }

    [Fact]
    public void LegacySidebarPreviewLimitSurvivesDiscardAndUnrelatedSaveUntilEditedInMegapixels()
    {
        using TempDirectory profile = new();
        const int legacyPixels = 2_345_678;
        new Config { SidebarPreviewMaximumPixels = legacyPixels, DownloadPath = profile.Path }.SaveConfig(profile.Path);
        string settings = Path.Combine(profile.Path, "settings.json");
        string original = File.ReadAllText(settings);
        Config config = Config.LoadConfig(profile.Path);
        WithEditors(config, (editor, _) =>
        {
            editor.IsAvailable = true;
            NumericUpDown limit = ById<NumericUpDown>(editor, "SidebarPreviewMaximumPixelsInput");
            Button save = Assert.IsType<Button>(editor.FindControl<Button>("SaveSettingsButton"));
            Assert.Equal(1m, limit.Minimum);
            Assert.Equal(80m, limit.Maximum);
            Assert.Equal(1m, limit.Increment);
            Assert.Equal(2m, limit.Value);
            Assert.Contains("MP", ControlAutomationPeer.CreatePeerForElement(limit)!.GetName());
            Assert.Contains("80 MP", ControlAutomationPeer.CreatePeerForElement(limit)!.GetHelpText());

            limit.Value = 6;
            editor.CancelChanges();
            Assert.Equal(2m, limit.Value);
            Assert.Equal(legacyPixels, config.SidebarPreviewMaximumPixels);
            Assert.Equal(original, File.ReadAllText(settings));

            editor.ReaderFocusedPostTopPaddingPercent = 12;
            Save();
            Config stored = Config.LoadConfig(profile.Path);
            Assert.Equal(12, stored.ReaderFocusedPostTopPaddingPercent);
            Assert.Equal(legacyPixels, stored.SidebarPreviewMaximumPixels);

            limit.Value = 3;
            Save();
            Assert.Equal(3_000_000, Config.LoadConfig(profile.Path).SidebarPreviewMaximumPixels);

            void Save()
            {
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                BooruComponentDispatcher.Wait(WaitForSaveAsync(editor));
                Assert.False(editor.HasError, editor.ErrorMessage);
            }
        });
    }

    [Theory]
    [InlineData("SidebarPreviewMaximumPixelsInput")]
    [InlineData("ReaderFocusedPostTopPaddingPercentInput")]
    [InlineData("MediaSidebarInfoInput")]
    public void EachReaderRowResetsOnlyItsOwnDraft(string id)
    {
        string[] ids = ["SidebarPreviewMaximumPixelsInput", "ReaderFocusedPostTopPaddingPercentInput", "MediaSidebarInfoInput"];
        Config config = new() { SidebarPreviewMaximumPixels = 2_345_678, ReaderFocusedPostTopPaddingPercent = 19, MediaSidebarFacts = false };
        WithEditors(config, (editor, defaults) =>
        {
            Control[] inputs = ids.Select(id => ById<Control>(editor, id)).ToArray();
            object?[] previous = inputs.Select(ValueOf).ToArray();
            Control input = ById<Control>(editor, id);
            Assert.Contains(id, editor.ResettableInputNames);
            ContextMenuEntry ResetEntry() => Assert.Single(editor.ComposeRowMenu(input)!.ToModel().Entries,
                entry => entry.CommandId == SettingsRowMenu.Reset);
            ContextMenuEntry reset = ResetEntry();
            Assert.True(reset.Available, reset.Reason);
            reset.Invoke!();
            Assert.Equal(ValueOf(ById<Control>(defaults, id)), ValueOf(input));
            for (int i = 0; i < inputs.Length; i++)
                if (inputs[i] != input) Assert.Equal(previous[i], ValueOf(inputs[i]));
            Assert.False(ResetEntry().Available);
            Assert.Equal(2_345_678, config.SidebarPreviewMaximumPixels);
            Assert.Equal(19, config.ReaderFocusedPostTopPaddingPercent);
            Assert.False(config.MediaSidebarFacts);
        });

        static object? ValueOf(Control control) => control switch
        {
            NumericUpDown number => number.Value,
            ComboBox choice => ((SettingsChoice?)choice.SelectedItem)?.Value,
            _ => throw new InvalidOperationException("Unexpected reader setting control.")
        };
    }

    private static T ById<T>(SettingsEditor editor, string id) where T : Control =>
        Assert.Single(editor.SettingsFormControls().OfType<T>(),
            control => ControlAutomationPeer.CreatePeerForElement(control)?.GetAutomationId() == id);

    [Fact]
    public void CompatibilityEditorKeepsReadingDataUntilTheSettingsCommitSucceeds()
    {
        using TempDirectory profile = new();
        new Config { RememberReadingPosition = true, SaveUrlsOnExit = false }.SaveConfig(profile.Path);
        Config config = Config.LoadConfig(profile.Path);
        string backup = Path.Combine(profile.Path, "settings.json.bak");
        string[] readingPaths = ["reading-position.json", "reading-history.json", "reading-history.json.corrupt"];
        foreach (string file in readingPaths) File.WriteAllText(Path.Combine(profile.Path, file), file);
        File.WriteAllText(backup, """{"SchemaVersion":2}""");

        WithEditors(config, (editor, _) =>
        {
            editor.IsAvailable = true;
            editor.RememberReadingPosition = false;
            Button save = editor.FindControl<Button>("SaveSettingsButton")!;
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BooruComponentDispatcher.Wait(WaitForSaveAsync(editor));
            Assert.True(editor.HasError);
            Assert.True(config.RememberReadingPosition);
            Assert.All(readingPaths, file => Assert.Equal(file, File.ReadAllText(Path.Combine(profile.Path, file))));

            File.Delete(backup);
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BooruComponentDispatcher.Wait(WaitForSaveAsync(editor));
            Assert.False(editor.HasError, editor.ErrorMessage);
            Assert.False(config.RememberReadingPosition);
            Assert.False(Config.LoadConfig(profile.Path).RememberReadingPosition);
            Assert.Empty(Directory.GetFiles(profile.Path, "reading-*"));
        });
    }

    [Fact]
    public async Task LocalModelImportEnforcesLimitsSavedByTheEditorAfterProfileRestart()
    {
        using TempDirectory directory = new();
        string profile = Path.Combine(directory.Path, "profile");
        new Config().SaveConfig(profile);
        Config config = Config.LoadConfig(profile);
        WithEditors(config, (editor, _) =>
        {
            editor.IsAvailable = true;
            var manifest = editor.FindControl<NumericUpDown>("LocalTaggerManifestKiBInput")!;
            var weights = editor.FindControl<NumericUpDown>("LocalTaggerWeightsMiBInput")!;
            var tensor = editor.FindControl<NumericUpDown>("LocalTaggerInputTensorMiBInput")!;
            Assert.Equal((64m, (decimal?)1024m, 8192m), (manifest.Minimum, manifest.Value, manifest.Maximum));
            Assert.Equal((64m, (decimal?)1024m, 2048m), (weights.Minimum, weights.Value, weights.Maximum));
            Assert.Equal((1m, (decimal?)64m, 256m), (tensor.Minimum, tensor.Value, tensor.Maximum));
            manifest.Value = 64;
            weights.Value = 64;
            tensor.Value = 1;
            editor.FindControl<Button>("SaveSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BooruComponentDispatcher.Wait(WaitForSaveAsync(editor));
            Assert.False(editor.HasError, editor.ErrorMessage);
        });

        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using DownloadQueue queue = new(1, 1024 * 1024);
        try
        {
            await using PluginSession restarted = new(profile, lease, Config.LoadConfig(profile), queue, Serilog.Core.Logger.None);
            LocalTaggerModelStore store = restarted.LocalTaggerModels;
            Assert.Equal(64, store.Settings.MaximumManifestKiB);
            Assert.Equal(64, store.Settings.MaximumWeightsMiB);
            Assert.Equal(1, store.Settings.MaximumInputTensorMiB);
            LocalTaggerModelStore permissive = new(lease);
            string path = Path.Combine(directory.Path, LocalTaggerModelManifest.FileName);
            LocalTaggerModelManifest model = new(LocalTaggerModelManifest.FormatId, 1, "Test", "test", "1", 1,
                new string('a', 64), "MIT", [new("cat", TaggerTagCategory.General)],
                new("input", "scores", "NCHW", 1, 1, "RGB", "stretch", "nearest", null, 1, [0, 0, 0], [1, 1, 1], "identity"));
            foreach ((LocalTaggerModelManifest candidate, int padding) in new[]
            {
                (model, 64 * 1024),
                (model with { SizeBytes = 64 * 1024 * 1024 + 1 }, 0),
                (model with { Preprocessing = model.Preprocessing with { Width = 1024, Height = 1024 } }, 0),
            })
            {
                string manifest = System.Text.Json.JsonSerializer.Serialize(candidate, LocalTaggerModelManifest.JsonOptions);
                await File.WriteAllTextAsync(path, manifest + new string(' ', padding));
                LocalTaggerModelPreview preview = await permissive.PreviewAsync(path, CancellationToken.None);
                LocalTaggerModelException error = await Assert.ThrowsAsync<LocalTaggerModelException>(
                    () => store.ImportAsync(preview, CancellationToken.None));
                Assert.Equal(LocalTaggerModelIssue.Limit, error.Issue);
            }
        }
        finally { await queue.StopAllAsync(); }
    }

    private static async Task<bool> WaitForSaveAsync(SettingsEditor editor)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        while (editor.IsBusy) await Task.Delay(1, timeout.Token);
        return true;
    }

    // ---- the control tree ------------------------------------------------------------------------------------------------

    /// <summary>Every control named "...Input" below one of the resettable pages (the control tree, not a list of names).</summary>
    private static List<Probe> Probes(SettingsEditor editor)
    {
        List<Probe> probes = [];
        foreach ((string page, SettingsEditor.SettingsResetScope scope) in Sections)
        {
            Control root = editor.FindControl<Control>(page) ?? throw new InvalidOperationException("The settings page " + page + " is missing.");
            foreach (Control control in SettingsEditor.SettingsControls(root))
                if (control.Name is { } name && name.EndsWith("Input", StringComparison.Ordinal))
                    probes.Add(new Probe(control, name, scope));
        }
        return probes;
    }

    private static IEnumerable<Probe> Movable(IEnumerable<Probe> probes) =>
        probes.Where(probe => !HiddenAliases.Contains(probe.Name, StringComparer.Ordinal));

    private static Control Twin(SettingsEditor defaults, string name) =>
        defaults.FindControl<Control>(name)
        ?? defaults.SettingsFormControls().SingleOrDefault(control => control.Name == name)
        ?? defaults.FindControl<StackPanel>("BooruDetailLimitRows")?.GetLogicalDescendants()
            .OfType<Control>().SingleOrDefault(control => control.Name == name)
        ?? throw new InvalidOperationException("The default editor has no input " + name + ".");

    private static string StateOf(Control input) => input switch
    {
        NumericUpDown number => number.Value?.ToString(CultureInfo.InvariantCulture) ?? "(empty)",
        Slider slider => slider.Value.ToString(CultureInfo.InvariantCulture),
        ToggleButton toggle => toggle.IsChecked == true ? "on" : "off",
        ComboBox box => "item " + box.SelectedIndex.ToString(CultureInfo.InvariantCulture) + (box.SelectedItem is { } item ? " (" + item + ")" : string.Empty),
        TextBox text => "\"" + text.Text + "\"",
        _ => throw new InvalidOperationException(input.GetType().Name + " " + input.Name + " is an input type this test does not know; teach StateOf and Perturb about it."),
    };

    // A comparison key without the label of a combo item, which can differ in text between two editors only by the instance.
    private static string KeyOf(Control input) => input is ComboBox box ? "item " + box.SelectedIndex.ToString(CultureInfo.InvariantCulture) : StateOf(input);

    /// <summary>Moves the input to a value other than the one the default editor shows. False when it cannot be moved (so the test would prove nothing).</summary>
    private static bool Perturb(Control input, Control twin)
    {
        switch (input)
        {
            case NumericUpDown number:
            {
                decimal? shown = ((NumericUpDown)twin).Value;
                foreach (decimal candidate in new[] { number.Maximum, number.Minimum, (shown ?? 0m) + 1m, (shown ?? 0m) - 1m })
                {
                    if (candidate == shown || candidate < number.Minimum || candidate > number.Maximum) continue;
                    number.SetCurrentValue(NumericUpDown.ValueProperty, candidate);
                    // A detached spinner can accept Value before its template synchronizes the editable text.
                    number.SetCurrentValue(NumericUpDown.TextProperty, candidate.ToString(number.NumberFormat));
                    if (number.Value != shown) return true;
                }
                return false;
            }
            case ToggleButton toggle:
            {
                bool wanted = ((ToggleButton)twin).IsChecked != true;
                toggle.IsChecked = wanted;
                return (toggle.IsChecked == true) == wanted;
            }
            case ComboBox box:
            {
                int shown = ((ComboBox)twin).SelectedIndex;
                if (box.ItemCount < 2) return false;
                int wanted = shown == 0 ? 1 : 0;
                box.SelectedIndex = wanted;
                return box.SelectedIndex == wanted;
            }
            case Slider slider:
            {
                double shown = ((Slider)twin).Value;
                foreach (double candidate in new[] { slider.Maximum, slider.Minimum, shown + 10d, shown - 10d })
                {
                    if (Math.Abs(candidate - shown) < 1e-9 || candidate < slider.Minimum || candidate > slider.Maximum) continue;
                    slider.Value = candidate;
                    if (Math.Abs(slider.Value - shown) > 1e-9) return true;
                }
                return false;
            }
            case TextBox text:
                text.Text = "meowchan-reset-probe";
                return text.Text != ((TextBox)twin).Text;
            default:
                throw new InvalidOperationException(input.GetType().Name + " " + input.Name + " is an input type this test does not know; teach StateOf and Perturb about it.");
        }
    }

    /// <summary>The inputs are bound to the draft; without that the whole comparison below would be about nothing.</summary>
    private static void AssertBindingsFlow(SettingsEditor editor)
    {
        ToggleSwitch shrink = editor.FindControl<ToggleSwitch>("ShrinkWindowForBarebonesInput")!;
        bool before = editor.ShrinkWindowForBarebones;
        shrink.IsChecked = !before;
        Assert.True(editor.ShrinkWindowForBarebones == !before,
            "The inputs of the settings editor are not bound to its draft in this test host, so the reset coverage cannot be read from them.");
        shrink.IsChecked = before;
    }

    // ---- the tests -----------------------------------------------------------------------------------------------------

    [Fact]
    public void EveryInputOfTheEditorIsFoundOnOneOfTheResettablePages() => WithEditors((editor, _) =>
    {
        Probe[] probes = Probes(editor).ToArray();
        string[] duplicates = probes.GroupBy(probe => probe.Name).Where(group => group.Count() > 1).Select(group => group.Key).ToArray();
        Assert.True(duplicates.Length == 0, "Inputs found twice: " + string.Join(", ", duplicates));

        // The markup is the second witness: an input that sits outside the seven pages (or in a page without a Reset) would have no reset.
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        string[] declared = XDocument.Load(Root("Desktop/Views/Settings/SettingsEditor.axaml")).Descendants()
            .Select(element => (string?)element.Attribute(x + "Name")).OfType<string>()
            .Where(name => name.EndsWith("Input", StringComparison.Ordinal)).ToArray();
        string[] outside = declared.Except(probes.Select(probe => probe.Name), StringComparer.Ordinal).ToArray();
        Assert.True(outside.Length == 0, "Inputs declared in SettingsEditor.axaml that are not below a page with a Reset button: " + string.Join(", ", outside));
        Assert.True(declared.Length >= 190, "The editor has about 195 inputs; only " + declared.Length + " were declared.");

        // The one input the tests skip really is the hidden compatibility switch, and it is bound to the same value as the visible one.
        foreach (string name in HiddenAliases)
            Assert.False(probes.Single(probe => probe.Name == name).Control.IsVisible, name + " is skipped because it is hidden, but it is shown.");
    });

    [Fact]
    public void PostFilterLimitHintCountsEnabledSupportedRulesAcrossResetAndLanguageChange() => WithEditors((editor, _) =>
    {
        var hint = Assert.Single(editor.SettingsFormControls().OfType<TextBlock>(), text => text.Text == editor.PostFilterRuleLimitHint);
        PostFilterRule enabled = new(Guid.NewGuid(), true, PostFilterField.Text, PostFilterMatch.Contains, "visible",
            PostFilterAction.Hide, false, null, null);
        PostFilterRule disabled = enabled with { Enabled = false };
        PostFilterRule unsupported = enabled with { UnsupportedReason = "Unknown match" };
        PostFilterSnapshot ready = new(1, HiddenPostsAction.Stub, [disabled, unsupported], [], PostFilterStoreState.Ready);
        Assert.DoesNotContain("Active rules", hint.Text);
        editor.UpdatePostFilterRules(ready);
        Assert.StartsWith("Active rules: 0.", hint.Text);
        editor.UpdatePostFilterRules(ready with { Rules = [enabled, disabled, unsupported] });
        Assert.StartsWith("Active rules: 1.", hint.Text);
        editor.UpdatePostFilterRules(ready with { Rules = [enabled, enabled with { Pattern = "another" }] });
        editor.PostFilterRuleLimit = Config.PostFilterRuleLimitMinimum;
        editor.ResetDraft(SettingsEditor.SettingsResetScope.WorkerBudgets);
        Assert.Equal(Config.PostFilterRuleLimitDefault, editor.PostFilterRuleLimit);
        Assert.StartsWith("Active rules: 2.", hint.Text);
        Texts.SetLanguage("de");
        Assert.StartsWith("Aktive Regeln: 2.", hint.Text);
        editor.UpdatePostFilterRules(ready with { State = PostFilterStoreState.RecoveryAvailable });
        Assert.DoesNotContain("Aktive Regeln", hint.Text);
    });

    [Fact]
    public void ResetAllPutsEveryInputBackToTheValueOfANewConfig() => WithEditors((editor, defaults) =>
    {
        AssertBindingsFlow(editor);
        Probe[] probes = Movable(Probes(editor)).ToArray();

        string[] unmovable = probes.Where(probe => !Perturb(probe.Control, Twin(defaults, probe.Name))).Select(probe => probe.Name).ToArray();
        Assert.True(unmovable.Length == 0,
            "These inputs could not be moved away from their default, so the test cannot tell whether a reset reaches them: " + string.Join(", ", unmovable));

        editor.ResetDraft(SettingsEditor.SettingsResetScope.All);

        string[] left = probes
            .Where(probe => KeyOf(probe.Control) != KeyOf(Twin(defaults, probe.Name)))
            .Select(probe => probe.Name + " (" + probe.Scope + "): shows " + StateOf(probe.Control) + ", default is " + StateOf(Twin(defaults, probe.Name))).ToArray();
        Assert.True(left.Length == 0, "Reset all left " + left.Length + " input(s) as they were:\n" + string.Join("\n", left));
    });

    public static IEnumerable<object[]> ResetPages() => Sections.Select(section => new object[] { section.Page });

    [Theory, MemberData(nameof(ResetPages))]
    public void EachSectionResetPutsTheInputsOfItsOwnSectionBackToTheDefault(string page) => WithEditors((editor, defaults) =>
    {
        AssertBindingsFlow(editor);
        SettingsEditor.SettingsResetScope scope = Sections.Single(section => section.Page == page).Scope;
        Probe[] probes = Movable(Probes(editor)).Where(probe => probe.Scope == scope).ToArray();
        Assert.NotEmpty(probes);
        List<string> left = [];
        foreach (Probe probe in probes)
        {
            Control twin = Twin(defaults, probe.Name);
            Assert.True(Perturb(probe.Control, twin), probe.Name + " could not be moved away from its default, so the test cannot tell whether its section reset reaches it.");
            editor.ResetDraft(scope);
            if (KeyOf(probe.Control) != KeyOf(twin))
                left.Add(probe.Name + ": the " + scope + " reset left " + StateOf(probe.Control) + ", default is " + StateOf(twin));
        }
        Assert.True(left.Count == 0, "A section Reset must reset what its section shows:\n" + string.Join("\n", left));
    });

    [Fact]
    public void ASectionResetAlsoReplacesTheRejectedRawTextOfANumericInput() => WithEditors((editor, defaults) =>
    {
        // A number box keeps text that was typed and rejected until it is corrected or discarded; a reset that only sets the bound value would leave
        // that text standing next to a default it does not show (this is why every reset calls ResetNumber for its inputs).
        AssertBindingsFlow(editor);
        List<string> left = [];
        foreach (Probe probe in Movable(Probes(editor)).Where(probe => probe.Control is NumericUpDown))
        {
            NumericUpDown number = (NumericUpDown)probe.Control;
            number.Text = "not a number";
            editor.ResetDraft(probe.Scope);
            decimal? expected = ((NumericUpDown)Twin(defaults, probe.Name)).Value;
            bool readable = decimal.TryParse(number.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out decimal shown);
            if (!readable || shown != expected || number.Value != expected)
                left.Add(probe.Name + ": the " + probe.Scope + " reset left the text \"" + number.Text + "\" and the value " + number.Value + ", default is " + expected);
        }
        Assert.True(left.Count == 0, string.Join("\n", left));
    });

    [Fact]
    public void EveryVisibleSettingRowHasARowResetDefaultMatchingNewConfig() => WithEditors(new Config(), (editor, defaults) =>
    {
        editor.IsAvailable = true;
        AssertBindingsFlow(editor);

        Probe[] probes = Movable(Probes(editor)).ToArray();
        Assert.True(probes.Length >= 280, "Expected every visible setting input across the seven resettable pages, found " + probes.Length);

        // No visible setting input on the seven resettable pages may silently sit without an "...Input" name:
        // the source-selector combo inside the Booru tab source-prefix row shares its row with BooruTabSourcePrefixInput,
        // and FooterLayoutHost/MediaFoldersHost are managed sub-editors outside the row-reset surface.
        List<string> unnamed = [];
        foreach ((string page, _) in Sections)
        {
            Control root = editor.FindControl<Control>(page)!;
            foreach (Control control in SettingsEditor.SettingsControls(root))
            {
                if (control.TemplatedParent != null || control is not (TextBox or ComboBox or CheckBox or NumericUpDown or ToggleSwitch or Slider or RadioButton))
                    continue;
                if (control.GetLogicalAncestors().OfType<Control>().Any(ancestor => ancestor.Name is "FooterLayoutHost" or "MediaFoldersHost"))
                    continue;
                if (control.Name is { } name && name.EndsWith("Input", StringComparison.Ordinal))
                    continue;
                if (control is ComboBox && control.Parent is Panel parent
                    && SettingsEditor.SettingsControls(parent).Any(sibling => sibling.Name == "BooruTabSourcePrefixInput"))
                    continue;
                unnamed.Add(page + "/" + control.GetType().Name + " (Name=" + (control.Name ?? "<null>") + ")");
            }
        }
        Assert.True(unnamed.Count == 0, "Unnamed setting inputs without row-reset coverage:\n" + string.Join("\n", unnamed));

        // The registered DefaultSettings table matches the visible probes 1-to-1: no gap and no stale entry.
        HashSet<string> probeNames = probes.Select(probe => probe.Name).ToHashSet(StringComparer.Ordinal);
        string[] unregistered = probeNames.Except(editor.ResettableInputNames, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        string[] stale = editor.ResettableInputNames.Except(probeNames, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        Assert.True(unregistered.Length == 0, "Visible inputs missing from row-reset defaults: " + string.Join(", ", unregistered));
        Assert.True(stale.Length == 0, "Stale row-reset defaults with no matching input: " + string.Join(", ", stale));

        string atDefaultReason = Texts.T("ctxmenu.setting.atDefault");
        List<string> problems = [];
        foreach (Probe probe in probes)
        {
            Control twin = Twin(defaults, probe.Name);
            ContextMenuBuilder? initialMenu = editor.ComposeRowMenu(probe.Control);
            if (probe.Name == "MinimizeToTrayInput" && !WindowChrome.ShowsOwnCaptionButtons(WindowChrome.Mode))
            {
                // Native window controls do not expose this row. Its saved value
                // still participates in the Behavior section reset.
                Assert.False(editor.FindControl<Border>("MinimizeToTrayRow")!.IsVisible);
                Assert.False(editor.HasSetting(nameof(Config.MinimizeToTray)));
                Assert.Null(initialMenu);
                Assert.Equal(KeyOf(twin), KeyOf(probe.Control));
                Assert.True(Perturb(probe.Control, twin));
                Assert.NotEqual(KeyOf(twin), KeyOf(probe.Control));
                editor.ResetDraft(SettingsEditor.SettingsResetScope.Behavior);
                Assert.Equal(KeyOf(twin), KeyOf(probe.Control));
                Assert.Null(editor.ComposeRowMenu(probe.Control));
                continue;
            }
            if (initialMenu == null)
            {
                problems.Add(probe.Name + ": ComposeRowMenu returned null");
                continue;
            }
            ContextMenuEntry initialReset = Assert.Single(initialMenu.ToModel().Entries, entry => entry.CommandId == SettingsRowMenu.Reset);
            if (initialReset.Available || initialReset.Reason != atDefaultReason)
            {
                problems.Add(probe.Name + ": at startup expected AtDefault, got Available=" + initialReset.Available + ", Reason=\"" + initialReset.Reason + "\"");
                continue;
            }

            if (!Perturb(probe.Control, twin))
            {
                problems.Add(probe.Name + ": could not be moved away from its default");
                continue;
            }

            ContextMenuEntry dirtyReset = Assert.Single(editor.ComposeRowMenu(probe.Control)!.ToModel().Entries,
                entry => entry.CommandId == SettingsRowMenu.Reset);
            if (!dirtyReset.Available || dirtyReset.Reason != null)
            {
                problems.Add(probe.Name + ": after edit expected Resettable, got Available=" + dirtyReset.Available + ", Reason=\"" + dirtyReset.Reason + "\"");
                continue;
            }

            dirtyReset.Invoke!();
            if (KeyOf(probe.Control) != KeyOf(twin))
                problems.Add(probe.Name + ": row reset left " + StateOf(probe.Control) + ", default is " + StateOf(twin));

            ContextMenuEntry restoredReset = Assert.Single(editor.ComposeRowMenu(probe.Control)!.ToModel().Entries,
                entry => entry.CommandId == SettingsRowMenu.Reset);
            if (restoredReset.Available || restoredReset.Reason != atDefaultReason)
                problems.Add(probe.Name + ": after row reset expected AtDefault, got Available=" + restoredReset.Available + ", Reason=\"" + restoredReset.Reason + "\"");

            if (probe.Control is NumericUpDown number)
            {
                number.Text = "not a number";
                ContextMenuEntry rejectedReset = Assert.Single(editor.ComposeRowMenu(number)!.ToModel().Entries,
                    entry => entry.CommandId == SettingsRowMenu.Reset);
                if (!rejectedReset.Available || rejectedReset.Reason != null)
                {
                    problems.Add(probe.Name + ": with rejected raw text expected Resettable, got Available=" + rejectedReset.Available + ", Reason=\"" + rejectedReset.Reason + "\"");
                    continue;
                }
                rejectedReset.Invoke!();
                decimal? expected = ((NumericUpDown)twin).Value;
                bool readable = decimal.TryParse(number.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out decimal shown);
                if (!readable || shown != expected || number.Value != expected)
                    problems.Add(probe.Name + ": row reset left rejected text \"" + number.Text + "\" and value " + number.Value + ", default is " + expected);
            }
        }
        Assert.True(problems.Count == 0, "Row-reset coverage failures (" + problems.Count + "):\n" + string.Join("\n", problems));
    }, localTagger: true);

    // One representative of each group that the final review found untouched (tag queue limits, media widths, tagging group, folder-source limits,
    // header tagline, header monitor), named, so a regression reads as "the tagging group is not reset" and not as one of 195 lines.
    private static readonly (string Input, SettingsEditor.SettingsResetScope Scope)[] FormerlyMissing =
    [
        ("TagQueueLimitInput", SettingsEditor.SettingsResetScope.WorkerBudgets),
        ("TagQueueConfirmAboveInput", SettingsEditor.SettingsResetScope.WorkerBudgets),
        ("MediaTagListTopInput", SettingsEditor.SettingsResetScope.WorkerBudgets),
        ("BooruResultTagsShownInput", SettingsEditor.SettingsResetScope.WorkerBudgets),
        ("BooruSearchTabsInput", SettingsEditor.SettingsResetScope.WorkerBudgets),
        ("BooruGallerySampleMiBInput", SettingsEditor.SettingsResetScope.WorkerBudgets),
        ("BooruGalleryCacheMiBInput", SettingsEditor.SettingsResetScope.WorkerBudgets),
        ("BooruPreviewCacheMiBInput", SettingsEditor.SettingsResetScope.WorkerBudgets),
        ("BooruDetailMainTagLimitInput", SettingsEditor.SettingsResetScope.WorkerBudgets),
        ("MediaTagListWidthInput", SettingsEditor.SettingsResetScope.WorkerBudgets),
        ("MediaPanelWidthInput", SettingsEditor.SettingsResetScope.WorkerBudgets),
        ("MediaTileGapInput", SettingsEditor.SettingsResetScope.WorkerBudgets),
        ("MediaPanelMinimumPageWidthInput", SettingsEditor.SettingsResetScope.WorkerBudgets),
        ("TagStampSizeInput", SettingsEditor.SettingsResetScope.ReadingMedia),
        ("TagQueueWalkWindowInput", SettingsEditor.SettingsResetScope.ReadingMedia),
        ("TagQueueUndoDepthInput", SettingsEditor.SettingsResetScope.ReadingMedia),
        ("TaggingCardCountInput", SettingsEditor.SettingsResetScope.ReadingMedia),
        ("TaggingCardsDefaultInput", SettingsEditor.SettingsResetScope.ReadingMedia),
        ("TaggingCard3Input", SettingsEditor.SettingsResetScope.ReadingMedia),
        ("FolderSourceMaxFilesInput", SettingsEditor.SettingsResetScope.WorkerBudgets),
        ("FolderSourceHashMaxFileGiBInput", SettingsEditor.SettingsResetScope.WorkerBudgets),
        ("FolderSourceBackgroundHashingInput", SettingsEditor.SettingsResetScope.WorkerBudgets),
        ("HeaderTaglineInput", SettingsEditor.SettingsResetScope.Interface),
        ("HeaderTaglineFixedIdInput", SettingsEditor.SettingsResetScope.Interface),
        ("HeaderTaglineIntervalMinutesInput", SettingsEditor.SettingsResetScope.Interface),
        ("StatsHeaderMonitorInput", SettingsEditor.SettingsResetScope.Interface),
    ];

    [Fact]
    public void TheGroupsThatTheFinalReviewFoundUntouchedAreResetByTheirOwnSectionAndByResetAllButNotBySomeOtherSection() => WithEditors((editor, defaults) =>
    {
        AssertBindingsFlow(editor);
        List<string> problems = [];
        foreach ((string name, SettingsEditor.SettingsResetScope scope) in FormerlyMissing)
        {
            Control input = Twin(editor, name);
            Control twin = Twin(defaults, name);
            Assert.True(Perturb(input, twin), name + " could not be moved away from its default.");

            // Another section (Updates has two switches and nothing else in common) must leave the value alone: the Reset of a section is that section.
            string moved = KeyOf(input);
            editor.ResetDraft(SettingsEditor.SettingsResetScope.Updates);
            if (KeyOf(input) != moved) problems.Add(name + ": the Updates reset changed it, a section reset must stay in its own section");

            editor.ResetDraft(scope);
            if (KeyOf(input) != KeyOf(twin)) problems.Add(name + ": the " + scope + " reset left " + StateOf(input) + ", default is " + StateOf(twin));

            Perturb(input, twin);
            editor.ResetDraft(SettingsEditor.SettingsResetScope.All);
            if (KeyOf(input) != KeyOf(twin)) problems.Add(name + ": Reset all left " + StateOf(input) + ", default is " + StateOf(twin));
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    });

    // ---- what counts as unchanged -----------------------------------------------------------------------------------------

    private static T Baseline<T>(SettingsEditor editor, string field) =>
        (T)(typeof(SettingsEditor).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(nameof(SettingsEditor), field)).GetValue(editor)!;

    [Fact]
    public void AResetIsAnEditOfTheDraftSoTheMediaWidthsAndTheCardStartKeepTheirLoadedBaselineUntilADiscardLoadsItAgain() => WithEditors(
        new Config
        {
            MediaLayout = (MediaPageLayout.Standard with { TagListWidth = 300, PanelWidth = 420 }).Format(),
            TaggingCardsDefault = true,
        },
        (editor, _) =>
        {
            // The loaded values are the baseline: Save writes a width, or the card start, only when the draft differs from it (M1; K in the gallery).
            Assert.Equal(300, Baseline<int>(editor, "_initialMediaTagListWidth"));
            Assert.Equal(420, Baseline<int>(editor, "_initialMediaPanelWidth"));
            Assert.True(Baseline<bool>(editor, "_initialTaggingCardsDefault"));

            editor.ResetDraft(SettingsEditor.SettingsResetScope.WorkerBudgets);
            Assert.Equal<decimal?>(Config.MediaTagListWidthDefault, editor.MediaTagListWidth);
            Assert.Equal<decimal?>(Config.MediaPanelWidthDefault, editor.MediaPanelWidth);
            Assert.Equal(300, Baseline<int>(editor, "_initialMediaTagListWidth"));
            Assert.Equal(420, Baseline<int>(editor, "_initialMediaPanelWidth"));

            editor.ResetDraft(SettingsEditor.SettingsResetScope.ReadingMedia);
            Assert.False(editor.TaggingCardsDefault);
            Assert.True(Baseline<bool>(editor, "_initialTaggingCardsDefault"));

            editor.ResetDraft(SettingsEditor.SettingsResetScope.All);
            Assert.Equal(300, Baseline<int>(editor, "_initialMediaTagListWidth"));
            Assert.True(Baseline<bool>(editor, "_initialTaggingCardsDefault"));

            // A discard loads the saved values again, draft and baseline together.
            editor.CancelChanges();
            Assert.Equal<decimal?>(300, editor.MediaTagListWidth);
            Assert.Equal<decimal?>(420, editor.MediaPanelWidth);
            Assert.True(editor.TaggingCardsDefault);
            Assert.Equal(300, Baseline<int>(editor, "_initialMediaTagListWidth"));
        });

    // A saved value inside the range of its setting and other than the default.
    private static int Away(int minimum, int maximum, int standard) => standard == minimum ? maximum : minimum;

    [Fact]
    public void ADiscardLoadsTheSavedValuesBackThroughTheSameLoadersThatTheResetUsesForTheDefaults()
    {
        Config standard = new();
        Config saved = new()
        {
            TagQueueLimit = Away(Config.TagQueueLimitMinimum, Config.TagQueueLimitMaximum, standard.TagQueueLimit),
            FolderSourceMaxFiles = Away(Config.FolderSourceMaxFilesMinimum, Config.FolderSourceMaxFilesMaximum, standard.FolderSourceMaxFiles),
            FolderSourceBackgroundHashing = !standard.FolderSourceBackgroundHashing,
            TagStampSize = Away(Config.TagStampSizeMinimum, Config.TagStampSizeMaximum, standard.TagStampSize),
            TaggingCardCount = Away(Config.TaggingCardCountMinimum, Config.TaggingCardCountMaximum, standard.TaggingCardCount),
        };
        WithEditors(saved, (editor, _) =>
        {
            NumericUpDown queue = editor.FindControl<NumericUpDown>("TagQueueLimitInput")!;
            NumericUpDown files = editor.FindControl<NumericUpDown>("FolderSourceMaxFilesInput")!;
            ToggleSwitch hashing = editor.FindControl<ToggleSwitch>("FolderSourceBackgroundHashingInput")!;
            NumericUpDown stamp = editor.FindControl<NumericUpDown>("TagStampSizeInput")!;
            NumericUpDown cards = editor.FindControl<NumericUpDown>("TaggingCardCountInput")!;

            void AssertShows(Config expected)
            {
                Assert.Equal<decimal?>(expected.TagQueueLimit, queue.Value);
                Assert.Equal<decimal?>(expected.FolderSourceMaxFiles, files.Value);
                Assert.Equal(expected.FolderSourceBackgroundHashing, hashing.IsChecked == true);
                Assert.Equal<decimal?>(expected.TagStampSize, stamp.Value);
                Assert.Equal<decimal?>(expected.TaggingCardCount, cards.Value);
            }

            // The saved values are shown at the start (they are the loaded baseline), a reset replaces them with the defaults, a discard brings them back.
            AssertShows(saved);
            editor.ResetDraft(SettingsEditor.SettingsResetScope.All);
            AssertShows(standard);
            editor.CancelChanges();
            AssertShows(saved);
        });
    }

    private static readonly SettingsEditor.SettingsResetScope[] LimitsGroupScopes =
    [
        SettingsEditor.SettingsResetScope.LimitsCatalogs,
        SettingsEditor.SettingsResetScope.LimitsLists,
        SettingsEditor.SettingsResetScope.LimitsPreviews,
        SettingsEditor.SettingsResetScope.LimitsMascot,
        SettingsEditor.SettingsResetScope.LimitsImport,
        SettingsEditor.SettingsResetScope.LimitsFolderSources,
        SettingsEditor.SettingsResetScope.LimitsArchiveIndex,
        SettingsEditor.SettingsResetScope.LimitsLocalTagger,
        SettingsEditor.SettingsResetScope.LimitsQuickTag,
        SettingsEditor.SettingsResetScope.LimitsBackgroundPolicy,
        SettingsEditor.SettingsResetScope.LimitsWorkerBudgets,
    ];

    [Fact]
    public void EachGroupResetResetsOnlyItsOwnGroupAndLeavesOtherSettingsAlone() => WithEditors((editor, defaults) =>
    {
        editor.IsAvailable = true;
        AssertBindingsFlow(editor);

        // 1. Downloads -> "Advanced: storage & performance" group reset leaves primary download fields untouched.
        Control perfContainer = editor.FindControl<Control>("SettingsDownloadsPerformanceGroup")!;
        Control[] perfInputs = perfContainer.GetLogicalDescendants().OfType<Control>()
            .Where(control => control.Name is { } n && n.EndsWith("Input", StringComparison.Ordinal)).ToArray();
        string[] expectedPerformanceInputs =
        [
            "BulkRetryConfirmTargetsInput", "CheckInactiveMediaOnlyOnChangeInput", "CompletedMediaVerificationHoursInput",
            "CompletedMediaVerificationsPerMinuteInput", "DownloadAttemptsPerFileInput", "DownloadFirstRetryMinutesInput",
            "DownloadLaterRetryMinutesInput", "DownloadNotFoundRetriesInput", "MediaVerificationHistoryLimitInput",
            "ParallelDownloadsPerSourceInput", "ParallelDownloadsSafetyInput", "WriterManifestCacheMiBInput",
        ];
        Assert.Equal(expectedPerformanceInputs, perfInputs.Select(input => input.Name!).Order(StringComparer.Ordinal));

        NumericUpDown recheck = editor.FindControl<NumericUpDown>("RecheckTimerInput")!;
        NumericUpDown parallel = editor.FindControl<NumericUpDown>("ParallelDownloadsInput")!;
        Assert.True(Perturb(recheck, Twin(defaults, "RecheckTimerInput")));
        Assert.True(Perturb(parallel, Twin(defaults, "ParallelDownloadsInput")));
        string recheckMoved = KeyOf(recheck);
        string parallelMoved = KeyOf(parallel);

        foreach (Control input in perfInputs)
            Assert.True(Perturb(input, Twin(defaults, input.Name!)), input.Name + " could not be perturbed.");

        editor.ResetDraft(SettingsEditor.SettingsResetScope.DownloadsPerformance);
        Assert.Equal(recheckMoved, KeyOf(recheck));
        Assert.Equal(parallelMoved, KeyOf(parallel));
        foreach (Control input in perfInputs)
            Assert.Equal(KeyOf(Twin(defaults, input.Name!)), KeyOf(input));

        // 2. Storage & limits: every input inside SettingsLimitsBody is reset by exactly one of the ten group scopes, while ReserveInput stays untouched.
        NumericUpDown reserve = editor.FindControl<NumericUpDown>("ReserveInput")!;
        Assert.True(Perturb(reserve, Twin(defaults, "ReserveInput")));
        string reserveMoved = KeyOf(reserve);

        Control limitsBody = editor.FindControl<Control>("SettingsLimitsBody")!;
        Control[] limitInputs = limitsBody.GetLogicalDescendants().OfType<Control>()
            .Where(control => control.Name is { } n && n.EndsWith("Input", StringComparison.Ordinal)).ToArray();
        Assert.True(limitInputs.Length >= 90, "Expected at least 90 inputs in SettingsLimitsBody, found " + limitInputs.Length);

        List<string> partitionProblems = [];
        foreach (Control input in limitInputs)
        {
            Control twin = Twin(defaults, input.Name!);
            List<SettingsEditor.SettingsResetScope> matchingScopes = [];
            foreach (SettingsEditor.SettingsResetScope groupScope in LimitsGroupScopes)
            {
                Assert.True(Perturb(input, twin), input.Name + " could not be perturbed.");
                editor.ResetDraft(groupScope);
                if (KeyOf(input) == KeyOf(twin))
                    matchingScopes.Add(groupScope);
            }
            if (matchingScopes.Count != 1)
                partitionProblems.Add(input.Name + ": reset by [" + string.Join(", ", matchingScopes) + "] (expected exactly 1 group scope)");
        }
        Assert.True(partitionProblems.Count == 0, string.Join("\n", partitionProblems));
        Assert.Equal(reserveMoved, KeyOf(reserve));
    });

    private static string Root(string relative, [CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../..", relative));
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Platform;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

/// <summary>The short/long video jump and the volume wheel step: Config limits, copying, transfer, the players, the editor and the texts.</summary>
[Collection("Gallery viewer construction")]
public sealed class VideoStepLimitSettingsTests : IDisposable
{
    public VideoStepLimitSettingsTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static readonly string[] Keys =
    [
        "settings.galleryVideoSeekStep", "settings.galleryVideoSeekStepHint",
        "settings.videoSeekShortSeconds", "settings.videoSeekShortSecondsHint",
        "settings.videoSeekFarSeconds", "settings.videoSeekFarSecondsHint",
        "settings.videoVolumeWheelStep", "settings.videoVolumeWheelStepHint"
    ];

    [Fact]
    public void DefaultsAndLimitsAreTheDocumentedOnes()
    {
        Config config = new();
        Assert.Equal((5, 1, 60), (config.GalleryVideoSeekShortSeconds, Config.GalleryVideoSeekShortSecondsMinimum, Config.GalleryVideoSeekShortSecondsMaximum));
        Assert.Equal((30, 5, 300), (config.GalleryVideoSeekFarSeconds, Config.GalleryVideoSeekFarSecondsMinimum, Config.GalleryVideoSeekFarSecondsMaximum));
        Assert.Equal((5, 1, 25), (config.GalleryVideoVolumeWheelStep, Config.GalleryVideoVolumeWheelStepMinimum, Config.GalleryVideoVolumeWheelStepMaximum));
        Assert.Equal(GalleryVideoPlayer.VolumeWheelStep, config.GalleryVideoVolumeWheelStep);
        config.Validate();
    }

    [Fact]
    public void OptionsClampEveryValueAndRoundTripThroughConfig()
    {
        VideoStepLimitOptions low = new(-4, 0, int.MinValue);
        Assert.Equal(new VideoStepLimitOptions(1, 5, 1), low.Clamped());
        VideoStepLimitOptions high = new(int.MaxValue, 9999, 100);
        Assert.Equal(new VideoStepLimitOptions(60, 300, 25), high.Clamped());

        Config config = new();
        config.SetVideoStepLimitOptions(high);
        Assert.Equal(new VideoStepLimitOptions(60, 300, 25), config.GetVideoStepLimitOptions());
        config.GalleryVideoSeekFarSeconds = 12;
        Assert.Equal(12, config.GetVideoStepLimitOptions().SeekFarSeconds);
    }

    [Fact]
    public void ValidateRejectsEachValueOutsideItsRange()
    {
        foreach ((Action<Config, int> set, int[] invalid) in new (Action<Config, int>, int[])[]
        {
            ((c, v) => c.GalleryVideoSeekShortSeconds = v, [0, 61, int.MinValue, int.MaxValue]),
            ((c, v) => c.GalleryVideoSeekFarSeconds = v, [4, 301, -1, int.MaxValue]),
            ((c, v) => c.GalleryVideoVolumeWheelStep = v, [0, 26, -5, int.MaxValue])
        })
        {
            foreach (int value in invalid)
            {
                Config candidate = new();
                set(candidate, value);
                Assert.Throws<ArgumentOutOfRangeException>(() => candidate.Validate());
            }
        }
    }

    [Fact]
    public void CloneCopyFromCopySettingsFieldsFromAndTheTransferSnapshotCarryTheValues()
    {
        Config source = new() { GalleryVideoSeekShortSeconds = 7, GalleryVideoSeekFarSeconds = 90, GalleryVideoVolumeWheelStep = 10 };
        source.Validate();
        VideoStepLimitOptions expected = new(7, 90, 10);
        Assert.Equal(expected, source.Clone().GetVideoStepLimitOptions());
        Config copy = new();
        copy.CopyFrom(source);
        Assert.Equal(expected, copy.GetVideoStepLimitOptions());
        Config fields = new();
        fields.CopySettingsFieldsFrom(source);
        Assert.Equal(expected, fields.GetVideoStepLimitOptions());
        Assert.Equal(expected, SettingsTransfer.CreatePortableSnapshot(source).GetVideoStepLimitOptions());
    }

    [Fact]
    public void AnOutOfRangeSavedValueIsClampedWhenTheProfileLoads()
    {
        string directory = Directory.CreateTempSubdirectory("meowchan-videosteps-").FullName;
        try
        {
            Config config = Config.LoadConfig(directory);
            config.SaveConfig(directory);
            string path = Directory.EnumerateFiles(directory, "*.json").First(file => File.ReadAllText(file).Contains("GalleryVideoSeekFarSeconds"));
            string text = File.ReadAllText(path);
            foreach ((string name, int stored) in new[] { ("GalleryVideoSeekShortSeconds", 0), ("GalleryVideoSeekFarSeconds", 5000), ("GalleryVideoVolumeWheelStep", -3) })
                text = System.Text.RegularExpressions.Regex.Replace(text, "\"" + name + "\"\\s*:\\s*-?\\d+", "\"" + name + "\": " + stored);
            File.WriteAllText(path, text);
            Assert.Equal(new VideoStepLimitOptions(1, 300, 1), Config.LoadConfig(directory).GetVideoStepLimitOptions());
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void ThePlayerKeepsTheFixedStepUntilConfiguredAndClampsTheSetting() => BooruComponentDispatcher.Run(() =>
    {
        GalleryVideoPlayer player = new();
        Assert.Equal(GalleryVideoPlayer.VolumeWheelStep, player.EffectiveVolumeWheelStep);
        player.ConfigureVolumeWheelStep(12);
        Assert.Equal(12, player.EffectiveVolumeWheelStep);
        player.ConfigureVolumeWheelStep(0);
        Assert.Equal(Config.GalleryVideoVolumeWheelStepMinimum, player.EffectiveVolumeWheelStep);
        player.ConfigureVolumeWheelStep(500);
        Assert.Equal(Config.GalleryVideoVolumeWheelStepMaximum, player.EffectiveVolumeWheelStep);
    });

    [Fact]
    public void TheInlinePlayerOptionsCarryTheClampedWheelStep()
    {
        Config config = new() { GalleryVideoVolumeWheelStep = 15 };
        Assert.Equal(15, ReaderInlineVideoOptions.From(config).VolumeWheelStep);
        Assert.Equal(25, (ReaderInlineVideoOptions.From(config) with { VolumeWheelStep = 900 }).Clamped().VolumeWheelStep);
    }

    [Fact]
    public void TheViewerMapsTheFourSeekCommandsToTheConfiguredSeconds() => BooruComponentDispatcher.Run(() =>
    {
        GalleryViewer viewer = new();
        Assert.Equal(-5, viewer.SeekSecondsForCommand("video.seek-back"));
        Assert.Equal(5, viewer.SeekSecondsForCommand("video.seek-forward"));
        Assert.Equal(-30, viewer.SeekSecondsForCommand("video.seek-back-far"));
        Assert.Equal(30, viewer.SeekSecondsForCommand("video.seek-forward-far"));
        Assert.Equal(0, viewer.SeekSecondsForCommand("video.mute"));
        viewer.VideoSeekStepSeconds = 17;
        viewer.VideoSeekShortSeconds = 8;
        viewer.VideoSeekFarSeconds = 90;
        viewer.VideoVolumeWheelStep = 10;
        Assert.Equal(-8, viewer.SeekSecondsForCommand("video.seek-back"));
        Assert.Equal(8, viewer.SeekSecondsForCommand("video.seek-forward"));
        Assert.Equal(17, viewer.VideoSeekStepSeconds);
        Assert.Equal(-90, viewer.SeekSecondsForCommand("video.seek-back-far"));
        Assert.Equal(90, viewer.SeekSecondsForCommand("video.seek-forward-far"));
        Assert.Equal(10, viewer.VideoVolumeWheelStep);
        viewer.VideoSeekShortSeconds = 0;
        viewer.VideoSeekFarSeconds = 10000;
        viewer.VideoVolumeWheelStep = 99;
        Assert.Equal((1, 300, 25), (viewer.VideoSeekShortSeconds, viewer.VideoSeekFarSeconds, viewer.VideoVolumeWheelStep));
    });

    [Fact]
    public void TheSourcesKeepTheCommandIdsAndRouteBothKeyPathsThroughTheSetting()
    {
        string viewer = File.ReadAllText(FindRepoFile("Desktop/GalleryViewer.cs"));
        foreach (string id in new[] { "video.seek-back", "video.seek-forward", "video.seek-back-far", "video.seek-forward-far" })
            Assert.Contains("\"" + id + "\"", viewer);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(viewer, @"SeekVideo\(SeekSecondsForCommand\(id\)\)").Count);
    }

    private static string FindRepoFile(string relative)
    {
        string? directory = AppContext.BaseDirectory;
        while (directory != null && !File.Exists(Path.Combine(directory, relative))) directory = Path.GetDirectoryName(directory);
        return directory == null ? throw new FileNotFoundException(relative) : Path.Combine(directory, relative);
    }

    [Fact]
    public void SettingsEditorLoadsValidatesSavesAndRegistersTheInputsForReset() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        TokenApplication.Bind();

        using TempDirectory profile = new();
        Config config = new() { WorkspaceMode = "Advanced", DownloadPath = profile.Path, GalleryVideoSeekStepSeconds = 17, GalleryVideoSeekShortSeconds = 9, GalleryVideoSeekFarSeconds = 45, GalleryVideoVolumeWheelStep = 3 };
        Config? saved = null;
        using SettingsEditor editor = new(config, candidate =>
        {
            saved = candidate.Clone();
            return Task.CompletedTask;
        }) { IsAvailable = true };

        (string Name, decimal Min, decimal Value, decimal Max)[] inputs =
        [
            ("GalleryVideoSeekStepSecondsInput", 1, 17, 60),
            ("GalleryVideoSeekShortSecondsInput", 1, 9, 60),
            ("GalleryVideoSeekFarSecondsInput", 5, 45, 300),
            ("GalleryVideoVolumeWheelStepInput", 1, 3, 25)
        ];
        foreach (var (name, min, value, max) in inputs)
        {
            NumericUpDown input = editor.FindControl<NumericUpDown>(name)!;
            Assert.Equal((min, (decimal?)value, max), (input.Minimum, input.Value, input.Maximum));
            Assert.NotNull(editor.FindControl<TextBlock>(name + "Error"));
            Assert.Contains(name, editor.ResettableInputNames);
        }
        var stepRow = editor.FindControl<NumericUpDown>(inputs[0].Name)!.FindLogicalAncestorOfType<Border>()!;
        var shortRow = editor.FindControl<NumericUpDown>(inputs[1].Name)!.FindLogicalAncestorOfType<Border>()!;
        var section = Assert.IsType<StackPanel>(stepRow.Parent);
        Assert.Same(shortRow, section.Children[section.Children.IndexOf(stepRow) + 1]);

        editor.GalleryVideoSeekFarSeconds = 2;
        Button save = editor.FindControl<Button>("SaveSettingsButton")!;
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BooruComponentDispatcher.WaitUntil(() => editor.HasError, "out-of-range long jump rejected");
        Assert.Null(saved);

        editor.CancelChanges();
        editor.GalleryVideoSeekStepSeconds = 19;
        editor.GalleryVideoSeekShortSeconds = 12;
        editor.GalleryVideoSeekFarSeconds = 120;
        editor.GalleryVideoVolumeWheelStep = 20;
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BooruComponentDispatcher.WaitUntil(() => saved != null, "valid video steps saved");
        Assert.Equal(19, saved!.GalleryVideoSeekStepSeconds);
        Assert.Equal(new VideoStepLimitOptions(12, 120, 20), saved!.GetVideoStepLimitOptions());
    });

    [Theory]
    [MemberData(nameof(Languages))]
    public void EveryLanguageHasDistinctJumpLabelsAndHintsWithTheThreeFormatSlots(string code)
    {
        Texts.SetLanguage(code);
        Assert.NotEqual(Texts.T("settings.galleryVideoSeekStep"), Texts.T("settings.videoSeekShortSeconds"));
        foreach (string key in Keys)
        {
            string text = Texts.T(key, 5, 1, 60);
            Assert.False(string.IsNullOrWhiteSpace(text), code + " " + key);
            Assert.NotEqual(key, text);
            if (key.EndsWith("Hint", StringComparison.Ordinal))
            {
                Assert.Contains("5", text);
                Assert.Contains("60", text);
                Assert.DoesNotContain("{", text);
            }
        }
    }

    [Theory]
    [MemberData(nameof(PackCodes))]
    public void EveryBundledPackTranslatesTheVideoStepTextsInsteadOfCopyingEnglish(string code)
    {
        using Stream? stream = Texts.OpenBundledPack(code);
        Assert.NotNull(stream);
        using System.Text.Json.JsonDocument pack = System.Text.Json.JsonDocument.Parse(stream);
        System.Text.Json.JsonElement strings = pack.RootElement.GetProperty("strings");
        foreach (string key in Keys)
        {
            string? text = strings.GetProperty(key).GetString();
            Assert.False(string.IsNullOrWhiteSpace(text), code + " " + key);
            Assert.NotEqual(BuiltInCatalog.English[key], text);
            if (key.EndsWith("Hint", StringComparison.Ordinal))
                foreach (string slot in new[] { "{0}", "{1}", "{2}" }) Assert.Contains(slot, text);
        }
    }

    public static TheoryData<string> PackCodes()
    {
        TheoryData<string> data = new();
        foreach (string code in Texts.BundledPackCodes()) data.Add(code);
        return data;
    }

    public static TheoryData<string> Languages()
    {
        TheoryData<string> data = new() { "en", "de" };
        foreach (string code in Texts.BundledPackCodes()) data.Add(code);
        return data;
    }
}

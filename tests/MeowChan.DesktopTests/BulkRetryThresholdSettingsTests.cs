using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Gallery viewer construction")]
public sealed class BulkRetryThresholdSettingsTests : IDisposable
{
    public BulkRetryThresholdSettingsTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    [Fact]
    public void DefaultsAndInclusiveBoundsAreValid()
    {
        Config config = new();
        Assert.Equal(5, config.BulkRetryConfirmTargets);
        Assert.Equal(5, Config.BulkRetryConfirmTargetsDefault);
        Assert.Equal(2, Config.BulkRetryConfirmTargetsMinimum);
        Assert.Equal(500, Config.BulkRetryConfirmTargetsMaximum);

        new Config { BulkRetryConfirmTargets = Config.BulkRetryConfirmTargetsMinimum }.Validate();
        new Config { BulkRetryConfirmTargets = Config.BulkRetryConfirmTargetsMaximum }.Validate();
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(1, 2)]
    [InlineData(501, 500)]
    public void OutOfRangeDraftsFailValidationAndStoredProfilesClampSafely(int value, int expectedClamped)
    {
        Config candidate = new() { BulkRetryConfirmTargets = value };
        Assert.Equal(nameof(Config.BulkRetryConfirmTargets),
            Assert.Throws<ArgumentOutOfRangeException>(candidate.Validate).ParamName);

        using TempDirectory profile = new();
        File.WriteAllText(Path.Combine(profile.Path, "settings.json"),
            $$"""{"BulkRetryConfirmTargets":{{value}}}""");
        Config loaded = Config.LoadConfig(profile.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal(expectedClamped, loaded.BulkRetryConfirmTargets);
    }

    [Fact]
    public void ThresholdSurvivesCloneCopyAndPortableSettingsTransfer()
    {
        using TempDirectory profile = new();
        Config source = new() { BulkRetryConfirmTargets = 12 };
        Assert.Equal(12, source.Clone().BulkRetryConfirmTargets);

        Config copied = new();
        copied.CopyFrom(source);
        Assert.Equal(12, copied.BulkRetryConfirmTargets);

        Config merged = new();
        merged.CopySettingsFieldsFrom(source);
        Assert.Equal(12, merged.BulkRetryConfirmTargets);

        File.WriteAllText(Path.Combine(profile.Path, "settings.json"), SettingsTransfer.Export(source).ToJsonString());
        Config loaded = Config.LoadConfig(profile.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal(12, loaded.BulkRetryConfirmTargets);
    }

    [Fact]
    public void SettingsEditorValidatesCancelsSavesAndResetsBulkRetryThreshold() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        TokenApplication.Bind();

        using TempDirectory profile = new();
        Config config = new()
        {
            WorkspaceMode = "Advanced",
            DownloadPath = profile.Path,
            BulkRetryConfirmTargets = 9
        };
        Config? saved = null;
        using SettingsEditor editor = new(config, candidate =>
        {
            saved = candidate.Clone();
            return Task.CompletedTask;
        }) { IsAvailable = true };

        NumericUpDown input = editor.FindControl<NumericUpDown>("BulkRetryConfirmTargetsInput")!;
        TextBlock error = editor.FindControl<TextBlock>("BulkRetryConfirmTargetsInputError")!;
        Button save = editor.FindControl<Button>("SaveSettingsButton")!;

        Assert.Equal((2m, (decimal?)9m, 500m), (input.Minimum, input.Value, input.Maximum));
        Assert.Equal(editor.BulkRetryConfirmTargetsLabel, AutomationProperties.GetName(input));
        Assert.Equal(editor.BulkRetryConfirmTargetsHint, Assert.IsType<TextBlock>(ToolTip.GetTip(input)).Text);
        Assert.Contains("BulkRetryConfirmTargetsInput", editor.ResettableInputNames);

        input.Text = "1";
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BooruComponentDispatcher.WaitUntil(() => editor.HasError, "invalid bulk retry threshold rejected");
        Assert.True(error.IsVisible);
        Assert.Null(saved);

        editor.CancelChanges();
        Assert.Equal(9m, input.Value);
        Assert.False(editor.HasError);

        input.Value = 14;
        Assert.Equal(14m, editor.BulkRetryConfirmTargets);
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BooruComponentDispatcher.WaitUntil(() => saved != null, "valid bulk retry threshold saved");
        Assert.False(editor.HasError, editor.ErrorMessage);
        Assert.Equal(14, saved!.BulkRetryConfirmTargets);

        editor.ResetDraft(SettingsEditor.SettingsResetScope.Downloads);
        Assert.Equal(5m, input.Value);
        Assert.Equal(5m, editor.BulkRetryConfirmTargets);
    });
}

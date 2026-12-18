using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class SettingsLanguageRefreshStateTests : IDisposable
{
    public SettingsLanguageRefreshStateTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LabelRefreshPreservesSemanticDraftRevisionAndPendingWait(bool simulateBindingClears) =>
        ReaderSettingsEditorTests.RunWithSettingsResources(() =>
    {
        using var wait = new CancellationTokenSource();
        using SettingsEditor editor = new(new Config
        {
            Theme = "Dark", WorkspaceMode = "Advanced", ReadingFontSize = "Large", GalleryPlaybackMode = "Slideshow", Language = "en"
        });
        var notifications = new List<string?>();
        var slideshowVisibility = new List<bool>();
        editor.PropertyChanged += (_, e) =>
        {
            notifications.Add(e.PropertyName);
            if (e.PropertyName == nameof(SettingsEditor.IsGallerySlideshow))
                slideshowVisibility.Add(editor.IsGallerySlideshow);
            if (!simulateBindingClears) return;
            // ItemsSource replacement can cause synchronous two-way selection clears.
            switch (e.PropertyName)
            {
                case nameof(SettingsEditor.ThemeChoices): editor.SelectedTheme = null; break;
                case nameof(SettingsEditor.WorkspaceChoices): editor.SelectedWorkspaceMode = null; break;
                case nameof(SettingsEditor.LanguageChoices): editor.SelectedLanguage = null; break;
                case nameof(SettingsEditor.ReadingFontSizeChoices): editor.SelectedReadingFontSize = null; break;
                case nameof(SettingsEditor.GalleryPlaybackModeChoices): editor.SelectedGalleryPlaybackMode = null; break;
            }
        };
        Set(editor, "_destinationWait", wait);
        Set(editor, "_destinationStatus", DownloadDestinationStatus.BelowReserve);
        Set(editor, "_draftRevision", 37L);

        // Includes a same-code label refresh as well as actual EN/DE transitions.
        foreach (string language in new[] { "de", "en", "en", "de" })
        {
            int visibilityStart = slideshowVisibility.Count;
            if (language == Texts.Language) Texts.Initialize();
            else Texts.SetLanguage(language);

            // A transient ComboBox clear must not publish a hidden slideshow
            // field: that removes focus and collapses raw caret/selection in UI.
            Assert.Equal(new[] { true }, slideshowVisibility.Skip(visibilityStart));
            Assert.Equal(37L, Get<long>(editor, "_draftRevision"));
            Assert.False(wait.IsCancellationRequested);
            Assert.Same(wait, Get<CancellationTokenSource>(editor, "_destinationWait"));
            Assert.Equal(DownloadDestinationStatus.BelowReserve, Get<DownloadDestinationStatus?>(editor, "_destinationStatus"));
            Assert.False(Get<bool>(editor, "_refreshingLanguageLabels"));
            Assert.Equal("Dark", editor.SelectedTheme!.Value);
            Assert.Equal(Texts.T("theme.dark"), editor.SelectedTheme.Label);
            Assert.Equal("Advanced", editor.SelectedWorkspaceMode!.Value);
            Assert.Equal("Large", editor.SelectedReadingFontSize!.Value);
            Assert.Equal("Slideshow", editor.SelectedGalleryPlaybackMode!.Value);
            Assert.Equal("en", editor.SelectedLanguage!.Code); // unsaved choice is not active UI language
            // SetField deliberately retains an equal immutable choice on a same-code
            // refresh. Selection is value-based; reference identity is not the contract.
            Assert.Equal(editor.SelectedTheme, editor.ThemeChoices.Single(item => item.Value == "Dark"));
            Assert.Equal(editor.SelectedReadingFontSize, editor.ReadingFontSizeChoices.Single(item => item.Value == "Large"));
        }
        Assert.Contains(nameof(SettingsEditor.SelectedTheme), notifications);
        Assert.Contains(nameof(SettingsEditor.SelectedGalleryPlaybackMode), notifications);

        // Genuine input after refresh must still reject the old operation's revision.
        editor.SelectedTheme = editor.ThemeChoices.Single(item => item.Value == "Light");
        Assert.Equal(38L, Get<long>(editor, "_draftRevision"));
        Assert.True(wait.IsCancellationRequested);
        Assert.Null(Get<DownloadDestinationStatus?>(editor, "_destinationStatus"));

        // A genuine later mode change must still update the conditional editor.
        slideshowVisibility.Clear();
        editor.SelectedGalleryPlaybackMode = editor.GalleryPlaybackModeChoices.Single(item => item.Value == "Manual");
        Assert.False(editor.IsGallerySlideshow);
        Assert.Equal(new[] { false }, slideshowVisibility);
        Assert.Equal(39L, Get<long>(editor, "_draftRevision"));
    });

    [Theory]
    [InlineData(nameof(SettingsEditor.CancelChanges))]
    [InlineData("CancelChangesAfterSave")]
    public void ResetLoadsEachDraftGroupOnceAndPreservesToastMascotAndBackdrop(string resetMethod) =>
        ReaderSettingsEditorTests.RunWithSettingsResources(() =>
    {
        string source = ReadEditorSource();
        var body = Regex.Match(source, $@"(?ms)^        (?:internal|private) void {resetMethod}\(.*?^        \}}");
        Assert.True(body.Success);
        string[] loaders = Regex.Matches(body.Value, @"\bLoad\w+Draft\(_config\)")
            .Select(match => match.Value).ToArray();
        Assert.Equal(33, loaders.Length);
        Assert.Equal(loaders.Length, loaders.Distinct().Count());

        var config = new Config { ToastVisibleCount = 4, ViewerBackdropMode = Config.ViewerBackdropModeAmbient };
        using SettingsEditor editor = new(config) { IsAvailable = true };
        var toast = editor.FindControl<NumericUpDown>("ToastVisibleCountInput")!;
        toast.Value = 2m;
        editor.SelectedViewerBackdropMode = editor.ViewerBackdropModeChoices.First();
        editor.SelectedMascotMode = editor.MascotModeChoices.First(choice => choice.Value != config.MascotMode);
        Assert.True(editor.HasUnsavedChanges);

        int backdrop = 0, mascot = 0;
        editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsEditor.ViewerBackdropModeChoices)) backdrop++;
            if (e.PropertyName == nameof(SettingsEditor.MascotModeChoices)) mascot++;
        };
        typeof(SettingsEditor).GetMethod(resetMethod, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(editor, resetMethod == nameof(SettingsEditor.CancelChanges) ? null : [config.ShortcutBindings]);

        Assert.Equal(2, backdrop);
        Assert.Equal(1, mascot);
        Assert.Equal(4m, toast.Value);
        Assert.Equal(config.MascotMode, editor.SelectedMascotMode!.Value);
        Assert.Equal(config.ViewerBackdropMode, editor.SelectedViewerBackdropMode!.Value);
        Assert.False(editor.HasUnsavedChanges);

        Texts.SetLanguage("de");
        Assert.Equal(3, backdrop);
        Assert.Equal(config.ViewerBackdropMode, editor.SelectedViewerBackdropMode!.Value);
        Assert.Equal(Texts.T("settings.viewerBackdrop.ambient"), editor.SelectedViewerBackdropMode.Label);
        Assert.False(editor.HasUnsavedChanges);
    });

    private static string ReadEditorSource([CallerFilePath] string caller = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(caller)!,
            "../../Desktop/Views/Settings/SettingsEditor.axaml.cs")));

    [Fact]
    public void GuardRestoresOnFailureAndDoesNotSuppressUnrelatedRealInput() =>
        ReaderSettingsEditorTests.RunWithSettingsResources(() =>
    {
        using var wait = new CancellationTokenSource();
        using SettingsEditor editor = new();
        Set(editor, "_destinationWait", wait);
        long revision = Get<long>(editor, "_draftRevision");
        editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(SettingsEditor.ThemeChoices)) return;
            editor.DownloadPath = "changed-by-real-input";
            throw new InvalidOperationException("binding failure");
        };

        var error = Assert.Throws<InvalidOperationException>(() => Texts.SetLanguage("de"));
        Assert.Equal("binding failure", error.Message);
        Assert.False(Get<bool>(editor, "_refreshingLanguageLabels"));
        Assert.Equal(revision + 1, Get<long>(editor, "_draftRevision"));
        Assert.True(wait.IsCancellationRequested);
    });

    private static void Set(SettingsEditor editor, string fieldName, object? value) =>
        typeof(SettingsEditor).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(editor, value);

    private static T Get<T>(SettingsEditor editor, string fieldName) =>
        (T)typeof(SettingsEditor).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!;
}

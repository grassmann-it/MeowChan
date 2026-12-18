using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;

namespace MeowChan.DesktopTests;

// Modals plan KS2: the one commit path of shortcut bindings, shared by Settings' Save and the shortcuts window.
[Collection("Localization")]
public sealed class ShortcutBindingsCommitTests
{
    private static ShortcutBindingsSection Conflicting() => new ShortcutBindingsSection()
        .Set("navigation.archive", new[] { ShortcutGesture.Parse("Primary+Shift+K") })
        .Set("navigation.rules", new[] { ShortcutGesture.Parse("Primary+Shift+K") });

    [Fact]
    public async Task TheWindowCommitsOnlyTheBindingsThroughTheSettingsPath()
    {
        var committed = new Config { RecheckTimer = 77 };
        var draft = new ShortcutBindingsSection().Set("navigation.archive", Array.Empty<ShortcutGesture>());
        Config? applied = null;
        await ShortcutBindingsCommit.CommitAsync(committed, draft, candidate => { applied = candidate; return Task.CompletedTask; });
        Assert.NotNull(applied);
        Assert.NotSame(committed, applied);
        Assert.Equal(77, applied!.RecheckTimer);
        Assert.Equal(draft.Raw.GetRawText(), applied.ShortcutBindings.Raw.GetRawText());
        Assert.NotSame(draft, applied.ShortcutBindings);
        Assert.Equal(draft.Raw.GetRawText(), committed.ShortcutBindings.Raw.GetRawText());
    }

    [Fact]
    public async Task ABlockingConflictIsRefusedBeforeAnythingIsPersisted()
    {
        var committed = new Config();
        string before = committed.ShortcutBindings.Raw.GetRawText();
        bool called = false;
        await Assert.ThrowsAsync<ArgumentException>(() => ShortcutBindingsCommit.CommitAsync(committed, Conflicting(),
            _ => { called = true; return Task.CompletedTask; }));
        Assert.False(called);
        Assert.Equal(before, committed.ShortcutBindings.Raw.GetRawText());
        Assert.Throws<ArgumentException>(() => ShortcutBindingsCommit.ApplyTo(new Config(), Conflicting()));
    }

    [Fact]
    public void SettingsSaveRevealsAndFocusesTheBlockingShortcutIssue() =>
        ReaderSettingsEditorTests.RunWithSettingsResources(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory folder = new();
        bool persisted = false;
        using SettingsEditor editor = new(new Config { DownloadPath = folder.Path }, _ =>
        {
            persisted = true;
            return Task.CompletedTask;
        });
        var shortcuts = editor.FindControl<ShortcutEditor>("ShortcutsEditor")!;
        var window = new Window { Content = editor, Width = 1180, Height = 820 };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            editor.SelectCategory("settings.downloads");
            shortcuts.Session.ImportDraft(Conflicting());
            window.UpdateLayout();
            BooruComponentDispatcher.DrainJobs();
            Assert.False(shortcuts.IsVisible);
            editor.FindControl<Button>("SaveSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BooruComponentDispatcher.DrainJobs();
            window.UpdateLayout();

            Assert.True(shortcuts.IsVisible);
            Assert.True(shortcuts.MoreGroup.IsExpanded);
            TextBlock issue = shortcuts.GetVisualDescendants().OfType<TextBlock>()
                .Single(text => text.Name == "SettingsShortcutsErrors");
            Assert.True(issue.IsFocused);
            Assert.False(persisted);
        }
        finally { window.Close(); }
    });

    [Fact]
    public async Task PersistWithTheSettingsPathOnlyHandsTheCandidateOver()
    {
        var candidate = new Config();
        Config? seen = null;
        await ShortcutBindingsCommit.PersistAsync(candidate, c => { seen = c; return Task.CompletedTask; });
        Assert.Same(candidate, seen);
    }
}

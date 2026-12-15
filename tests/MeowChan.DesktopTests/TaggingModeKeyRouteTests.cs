using Avalonia.Input;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

// PT3: the tagging keys (Primary+Enter commit and advance, S skip, Backspace back, Shift+Space play/pause) are catalog commands of their
// own execution context, so they never compete with Space/Enter/Backspace of the plain gallery; the stamp key is wired in the panel; the
// texts exist in twelve languages; and the viewer and window hooks route, hold and persist as the plan says. The strip and the panel need
// a platform (the tagging-mode smoke covers them).
[Collection("Localization")]
public sealed class TaggingModeKeyRouteTests : IDisposable
{
    public TaggingModeKeyRouteTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static readonly string[] ModeIds = { "tags.queue.done-next", "tags.queue.skip", "tags.queue.back", "tags.queue.play-pause" };

    public static IEnumerable<object[]> Platforms() => Enum.GetValues<ShortcutPlatform>().Select(platform => new object[] { platform });

    [Theory]
    [MemberData(nameof(Platforms))]
    public void TheModeKeysResolveOnEveryPlatformWithoutIssues(ShortcutPlatform platform)
    {
        var bindings = EffectiveShortcutBindings.Build(platform: platform);
        Assert.Empty(bindings.Issues);
        foreach (string id in ModeIds)
        {
            CommandDefinition command = CommandCatalog.Get(id);
            Assert.True(command.IsImplemented, id);
            Assert.Equal(CommandScope.Gallery, command.Scope);
            Assert.Equal(new[] { "gallery-tagging" }, command.ExecutionContexts);
            Assert.NotEmpty(bindings.For(id));
            foreach (ShortcutGesture gesture in bindings.For(id)) Assert.Null(EffectiveShortcutBindings.InvalidReason(gesture, platform));
        }
        KeyModifiers primary = platform == ShortcutPlatform.MacOS ? KeyModifiers.Meta : KeyModifiers.Control;
        KeyModifiers other = platform == ShortcutPlatform.MacOS ? KeyModifiers.Control : KeyModifiers.Meta;
        Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.Enter, KeyModifiers = primary }, "tags.queue.done-next"));
        Assert.False(bindings.Matches(new KeyEventArgs { Key = Key.Enter, KeyModifiers = other }, "tags.queue.done-next"));
        Assert.False(bindings.Matches(new KeyEventArgs { Key = Key.Enter, KeyModifiers = primary | KeyModifiers.Alt }, "tags.queue.done-next"));
        Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.S, KeyModifiers = KeyModifiers.None }, "tags.queue.skip"));
        Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.Back, KeyModifiers = KeyModifiers.None }, "tags.queue.back"));
        Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.Space, KeyModifiers = KeyModifiers.Shift }, "tags.queue.play-pause"));
        Assert.False(bindings.Matches(new KeyEventArgs { Key = Key.Space, KeyModifiers = KeyModifiers.Shift }, "tags.queue.skip"));
    }

    [Fact]
    public void TheOwnContextKeepsThePlainGalleryKeysAsTheyAre()
    {
        // Space plays video in either mode; Shift+Backspace resets speed, leaving Backspace to queue undo.
        var bindings = EffectiveShortcutBindings.Build(platform: ShortcutPlatform.Linux);
        Assert.Equal("Space", bindings.Display("video.play-pause"));
        Assert.Equal("Shift+Backspace", bindings.Display("video.speed-reset"));
        foreach (string id in ModeIds)
            foreach (string other in new[] { "video.play-pause", "video.speed-reset", "thread.read", "gallery.next", "media.open" })
                Assert.False(EffectiveShortcutBindings.ContextsOverlap(id, other), id + " / " + other);
        // The quick tag keys of the panel (Ctrl+Enter, the stamp) stay gallery keys; the mode reads them itself before the panel does.
        Assert.Equal(new[] { "gallery" }, CommandCatalog.Get(QuickTagCommands.CommitNext).ExecutionContexts);
    }

    [Fact]
    public void TheNewDefaultsAreOfRevisionEightAndYieldToASavedBinding()
    {
        Assert.True(EffectiveShortcutBindings.DefaultsRevision >= 8);
        foreach (string id in ModeIds) Assert.Contains(id, EffectiveShortcutBindings.YieldingDefaultCommandIds);
    }

    [Fact]
    public void TheStampKeyIsWiredInTheGalleryPanelAndNothingAwaitsAHandler()
    {
        Assert.Empty(QuickTagCommands.AwaitingHandler);
        Assert.Contains(QuickTagCommands.StampApply, GalleryTagPanelCommands.Handled);
        Assert.Equal(new Desktop.Controls.QuickTagKeyRoute(Desktop.Controls.QuickTagKeyAction.ApplyStamp), GalleryTagPanelCommands.RouteOf(QuickTagCommands.StampApply));
        Assert.True(CommandCatalog.Get(QuickTagCommands.StampApply).IsImplemented);
    }

    // ---- texts ----------------------------------------------------------------------------------------------------

    private static IEnumerable<string> Keys() => TaggingModeCatalog.Entries.Select(entry => entry.Key);

    [Fact]
    public void EveryTextIsInEnglishAndGermanWithTheSamePlaceholders()
    {
        foreach (string key in Keys())
        {
            Assert.True(BuiltInCatalog.English.TryGetValue(key, out string? english), key);
            Assert.True(BuiltInCatalog.German.TryGetValue(key, out string? german), key);
            Assert.NotEqual(english, german);
            foreach (string placeholder in new[] { "{0}", "{1}", "{2}" })
                Assert.Equal(english!.Contains(placeholder), german!.Contains(placeholder));
        }
        foreach (string id in ModeIds) Assert.Equal(CommandCatalog.Get(id).LabelEn, BuiltInCatalog.English["command." + id]);
    }

    [Fact]
    public void ThePackKeysAreInEveryBundledLanguageAsRealTranslationsWithTheirPlaceholders()
    {
        string[] codes = { "es", "fr", "ru", "zh-Hans", "ja", "ko", "pt-BR", "cs", "it", "pl" };
        string packs = Path.Combine(RepoRoot(), "Desktop", "Localization", "Packs");
        foreach (string code in codes)
        {
            using System.Text.Json.JsonDocument pack = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(packs, code + ".json")));
            System.Text.Json.JsonElement texts = pack.RootElement.GetProperty("strings");
            foreach (string key in Keys())
            {
                Assert.True(texts.TryGetProperty(key, out System.Text.Json.JsonElement value), code + " lacks " + key);
                string text = value.GetString()!;
                Assert.False(string.IsNullOrWhiteSpace(text), code + " " + key);
                foreach (string placeholder in new[] { "{0}", "{1}", "{2}" })
                    Assert.Equal(BuiltInCatalog.English[key].Contains(placeholder), text.Contains(placeholder));
                Assert.NotEqual(BuiltInCatalog.English[key], text);
            }
        }
    }

    // ---- hooks in the viewer and the window ---------------------------------------------------------------------

    private static string RepoRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory != null && !File.Exists(Path.Combine(directory, "MeowChan.csproj"))) directory = Path.GetDirectoryName(directory);
        return directory ?? throw new InvalidOperationException("The repository root was not found.");
    }

    private static string Source(params string[] parts) => File.ReadAllText(Path.Combine(new[] { RepoRoot() }.Concat(parts).ToArray()));

    [Fact]
    public void TheViewerRoutesTheModeKeysFirstHoldsTheControlsAndCouplesThePanel()
    {
        string viewer = Source("Desktop", "GalleryViewer.cs");
        int mode = viewer.IndexOf("if (_tagging != null && RouteTaggingKey(e)) return;", StringComparison.Ordinal);
        int panel = viewer.IndexOf("if (_tagPanelOpen && RouteTagPanelKey(e)) return;", StringComparison.Ordinal);
        int playback = viewer.IndexOf("foreach (var (_, id) in PlaybackActions())", StringComparison.Ordinal);
        Assert.True(mode > 0 && mode < panel && panel < playback);
        Assert.Contains("_chrome.Child = WithDockTransport(WithTaggingStrip(toolbar));", viewer); // GL2: the docked video bar wraps the strip
        Assert.Contains("AddTaggingHelp();", viewer);
        string overlay = Source("Desktop", "GalleryViewer.Overlay.cs");
        Assert.Contains("WorkHoldsFooter => IsTagMode || _contextOpen;", overlay);
        Assert.Contains("WorkHoldsFooter || IsFavoriteConfirmOpen", overlay);
        string tags = Source("Desktop", "GalleryViewer.TagPanel.cs");
        Assert.Contains("if (_tagging != null) CoupleTaggingPanel(surface, controller);", tags);
        Assert.Contains("UncoupleTaggingPanel(surface, keepUndo);", tags);
        string strip = Source("Desktop", "GalleryViewer.TaggingMode.cs");
        // The shared focus policy runs before the card, rating and navigation handlers.
        int scope = viewer.IndexOf("TagKeyScope.Classify(", StringComparison.Ordinal);
        Assert.True(scope > 0 && scope < mode);
        Assert.Contains("if (TagScopeActive && tagLayer != TagKeyLayer.Picture)", viewer);
        Assert.Contains("case TagKeyScope.Skip: DecideFromTaggingStrip(TagQueueState.Skipped);", strip);
        // A quick second key never decides a medium that is not shown yet.
        Assert.Contains("_navigationPending", strip);
        Assert.Contains("surface.StampApplied += OnTaggingStampApplied;", strip);
        // A partly done or refused stamp keeps the medium open: only a complete run on the medium still shown decides (the key, the
        // footer button and the stamp card all go through TaggingStampAsync; the event covers the panel's own routes).
        Assert.Contains("private void OnTaggingStampApplied(QuickTagStampResult result)", strip);
        Assert.Contains("result.FinishesMedium(surface.Session.Target)", strip);
        Assert.Contains("await surface.ApplyStampAsync(reportAlreadyComplete: true)", strip);
        Assert.DoesNotContain("private void OnTaggingStampApplied() =>", strip);
        Assert.DoesNotContain("QuickTagStatusKind.StampComplete) TaggingDecide", strip); // no stale status decides
        Assert.Contains("case TaggingCardKind.Stamp: await TaggingStampAsync(); break;", Source("Desktop", "GalleryViewer.Cards.cs"));
    }

    [Fact]
    public void TheWindowStartsTheModeFromTheQueueShowsTheQueuePositionAndKeepsTheResumePoint()
    {
        string queue = Source("Desktop", "Shell", "MainWindow.TagQueue.cs");
        Assert.Contains("await OpenTaggingWalkAsync(queue, walk, entries, first.EntryKey, group?.Name, groupId, ungrouped, isCurrent, returnToQueue);", queue);
        Assert.Contains("TaggingWalk.Pair(walk, entries)", queue);
        // The tagging-mode native smoke checks the startup focus and visible queue position.
        Assert.Contains("_session.SetTagQueueOpenCursorAsync(key, item => _session.AllowsLocalMediaThread(item.Thread))", queue);
        string gallery = Source("Desktop", "Shell", "MainWindow.Gallery.cs");
        Assert.Contains("EndGalleryTagging(persist: true);", gallery);
        // PT5 host glue: one stamp for every panel of the window, kept in the settings.
        string glue = Source("Desktop", "Shell", "MainWindow.GalleryTags.cs");
        Assert.Contains("TaggingSettings.StampOptions(_config).CreateStamp(_config.TagStamp)", glue); // PT7: the stamp size is a setting
        Assert.Contains("config.TagStamp = (string[])names.Clone()", glue);
        Assert.Contains("public QuickTagStamp? Stamp => window.QuickTagStampSet;", glue);
        Assert.Contains("new QuickTagSession(target, owner.Options.UndoDepth, owner.Stamp)", Source("Desktop", "GalleryTagPanelModel.cs"));
    }
}

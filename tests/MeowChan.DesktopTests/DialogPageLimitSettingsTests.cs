using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MeowChan;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Storage;
using MeowChan.Transfer;

namespace MeowChan.DesktopTests;

// Dialog page sizes as settings (Config.DialogPageLimits): the four archive/media dialogs honor the
// configured rows-per-page, the profile carries defaults/clamps through every copy path, the settings
// page registers the three visible rows and every language pack translates them.
[Collection("Localization")]
public sealed class DialogPageLimitSettingsTests : IDisposable
{
    private static readonly string[] PageLimitKeys =
    [
        "budgets.filenameSearchPageSize", "budgets.filenameSearchPageSizeHint",
        "budgets.mediaHashSearchPageSize", "budgets.mediaHashSearchPageSizeHint",
        "budgets.mediaConflictsPageSize", "budgets.mediaConflictsPageSizeHint",
    ];
    private static readonly string Hash = new('a', 64);
    private readonly string _previousLanguage = Texts.Language;

    public DialogPageLimitSettingsTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_previousLanguage);
    }

    private static Task Wait(Task task) => task.WaitAsync(TimeSpan.FromSeconds(5));
    private static ArchiveFilenameHit Hit(string name = "synthetic.png", int position = 0) =>
        new(new ResourceId("4chan", "g", "101"), "102", position, "revision-exact", "original", name, false, false, 7);
    private static (int Filename, int Hash, int Conflicts, int LocalCheck) Limits(Config config) =>
        (config.FilenameSearchPageSize, config.MediaHashSearchPageSize, config.MediaConflictsPageSize, config.ArchiveLocalFileCheckPageSize);

    [Fact]
    public async Task FilenameSearchSessionPagesWithTheConfiguredPageSize()
    {
        var offsets = new List<int>();
        var session = new FilenameSearchSession((query, offset, limit, token) =>
        {
            Assert.Equal(25, limit);
            offsets.Add(offset);
            var rows = Enumerable.Range(offset, Math.Min(limit, 100 - offset)).Select(i => Hit(position: i)).ToArray();
            return Task.FromResult(new ArchiveFilenamePage(rows, 100, offset));
        }, pageSize: 25);
        Assert.Equal(25, session.EffectivePageSize);
        try
        {
            await Wait(session.SearchAsync());
            Assert.Equal(25, session.Current.Rows.Length);
            Assert.Equal(0, session.Current.Offset);
            Assert.True(session.Current.CanNext);
            await Wait(session.NextAsync());
            await Wait(session.NextAsync());
            await Wait(session.NextAsync());
            Assert.Equal(75, session.Current.Offset);
            Assert.False(session.Current.CanNext); // 75 + 25 rows = all 100 hits
            await Wait(session.NextAsync()); // blocked: no further request
            await Wait(session.PreviousAsync());
            Assert.Equal(50, session.Current.Offset);
            Assert.Equal(new[] { 0, 25, 50, 75, 50 }, offsets);
        }
        finally { await session.CloseAsync(); }
    }

    [Theory]
    [InlineData(1, 10)]
    [InlineData(9, 10)]
    [InlineData(10, 10)]
    [InlineData(250, 250)]
    [InlineData(500, 500)]
    [InlineData(501, 500)]
    [InlineData(100_000, 500)]
    public void FilenameSearchSessionClampsTheConfiguredPageSizeToTheSharedRange(int requested, int effective)
    {
        var session = new FilenameSearchSession((q, o, l, t) =>
            Task.FromResult(new ArchiveFilenamePage(Array.Empty<ArchiveFilenameHit>(), 0, o)), pageSize: requested);
        Assert.Equal(effective, session.EffectivePageSize);
        Assert.Equal(10, Config.DialogPageLimitMinimum);
        Assert.Equal(500, Config.DialogPageLimitMaximum);
    }

    [Fact]
    public async Task MediaHashSearchOperationReadsAndPagesWithTheConfiguredPageSize()
    {
        var assets = Enumerable.Range(0, 55).Select(i => Asset(i.ToString("D2", System.Globalization.CultureInfo.InvariantCulture))).ToArray();
        var operation = new MediaHashSearchOperation(Snapshot(assets), pageSize: 20);
        Assert.Equal(20, operation.EffectivePageSize);
        try
        {
            await operation.SearchAsync(Hash);
            Assert.Equal(MediaHashSearchOperation.Status.Available, operation.Current.Status);
            Assert.Equal(55, operation.Current.Count);
            Assert.Equal(20, operation.Current.Page.Length);
            operation.MovePage(1);
            Assert.Equal(20, operation.Current.Offset);
            Assert.Equal(20, operation.Current.Page.Length);
            operation.MovePage(1);
            Assert.Equal(40, operation.Current.Offset);
            Assert.Equal(15, operation.Current.Page.Length);
            operation.MovePage(1); // blocked at the last page
            Assert.Equal(40, operation.Current.Offset);
            operation.MovePage(-1);
            Assert.Equal(20, operation.Current.Offset);
        }
        finally { await operation.TerminateAsync(); }
    }

    [Fact]
    public void MediaConflictsDialogRequestsTheConfiguredPageSizeAndBackendsAllowTheCeiling() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        int calls = 0, requestedOffset = -1, requestedLimit = -1;
        MediaConflictsDialog dialog = new(
            (offset, limit, token) => { calls++; requestedOffset = offset; requestedLimit = limit; return Task.FromResult(new MediaConflictPage(0, [])); },
            (_, _, _) => Task.FromResult(MediaConflictActionOutcome.Applied),
            pageSize: 150);
        dialog.Show();
        try
        {
            BooruComponentDispatcher.WaitUntil(() => calls == 1 && requestedLimit == 150, "the configured conflicts page");
            Assert.Equal(0, requestedOffset);
            Assert.True(calls == 1);
        }
        finally { dialog.Close(); }
        // The raised page size must stay inside the ledger/inventory bounds (both lifted to 500).
        Assert.True(ArchiveSql.MaximumMediaConflictPage >= 500, nameof(ArchiveSql.MaximumMediaConflictPage));
        Assert.True(NativeMediaConflictInventory.MaximumPageSize >= 500, nameof(NativeMediaConflictInventory.MaximumPageSize));
    });

    [Fact]
    public void ArchiveLocalFileCheckDialogPagesFindingsWithTheConfiguredPageSize() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ResourceId board = new("stub", "g");
        ArchiveLocalFileIssue[] findings = Enumerable.Range(1, 45).Select(index =>
            new ArchiveLocalFileIssue(board, $"original-{index:D3}.png", ArchiveLocalFileState.Missing)).ToArray();
        using var dialog = new ArchiveLocalFileCheckDialog(board, (_, _) =>
            Task.FromResult(new ArchiveLocalFileCheckResult(1, 0, findings.Length, 0, 0, 0, findings)), issuesPerPage: 20);
        dialog.Show();
        try
        {
            BooruComponentDispatcher.WaitUntil(() => dialog.GetVisualDescendants().OfType<TextBlock>()
                .Any(block => block.Name == "ArchiveLocalFilesRange" && block.IsVisible), "the first findings page");
            T Find<T>(string name) where T : Avalonia.Controls.Control => dialog.GetVisualDescendants().OfType<T>().Single(item => item.Name == name);
            var issueList = Find<StackPanel>("ArchiveLocalFilesIssues");
            var range = Find<TextBlock>("ArchiveLocalFilesRange");
            var next = Find<Button>("ArchiveLocalFilesNext");
            var previous = Find<Button>("ArchiveLocalFilesPrevious");
            void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.Equal(20, issueList.Children.Count);
            Assert.False(previous.IsEnabled);
            Assert.True(next.IsEnabled);
            Assert.Equal(Texts.T("archive.localCheck.page", 1, 20, 45), range.Text);
            Click(next);
            Assert.Equal(20, issueList.Children.Count);
            Assert.Equal(Texts.T("archive.localCheck.page", 21, 40, 45), range.Text);
            Click(next);
            Assert.Equal(5, issueList.Children.Count);
            Assert.Equal(Texts.T("archive.localCheck.page", 41, 45, 45), range.Text);
            Assert.False(next.IsEnabled);
            Assert.True(previous.IsEnabled);
        }
        finally { dialog.Close(); }
    });

    [Fact]
    public void ConfigDefaultsClampsAndValidateFollowTheDialogPageLimits()
    {
        Config config = new();
        Assert.Equal((100, 100, 100, 50), Limits(config));
        Assert.Equal(10, Config.DialogPageLimitMinimum);
        Assert.Equal(500, Config.DialogPageLimitMaximum);

        config.FilenameSearchPageSize = 5;
        config.MediaHashSearchPageSize = 4_000;
        config.MediaConflictsPageSize = 0;
        config.ArchiveLocalFileCheckPageSize = 250;
        Config.DialogPageLimitOptions clamped = config.GetDialogPageLimitOptions().Clamped();
        Assert.Equal((10, 500, 10, 250), (clamped.FilenameSearchPageSize, clamped.MediaHashSearchPageSize,
            clamped.MediaConflictsPageSize, clamped.ArchiveLocalFileCheckPageSize));
        // The raw properties keep the draft until a copy path or the settings page applies the clamped set.
        Assert.Equal(5, config.FilenameSearchPageSize);
        config.SetDialogPageLimitOptions(clamped);
        Assert.Equal((10, 500, 10, 250), Limits(config));
    }

    [Theory]
    [InlineData(nameof(Config.FilenameSearchPageSize), 9)]
    [InlineData(nameof(Config.FilenameSearchPageSize), 501)]
    [InlineData(nameof(Config.MediaHashSearchPageSize), 0)]
    [InlineData(nameof(Config.MediaHashSearchPageSize), 999)]
    [InlineData(nameof(Config.MediaConflictsPageSize), 9)]
    [InlineData(nameof(Config.MediaConflictsPageSize), 501)]
    [InlineData(nameof(Config.ArchiveLocalFileCheckPageSize), 1)]
    [InlineData(nameof(Config.ArchiveLocalFileCheckPageSize), 10_000)]
    public void ValidateRejectsOutOfRangeDialogPageSizes(string field, int value)
    {
        Config draft = new();
        typeof(Config).GetProperty(field, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)!
            .SetValue(draft, value);
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(draft.Validate);
        Assert.Equal(field, error.ParamName);
    }

    [Fact]
    public void PersistedDialogPageSizesAreClampedLikeHandEditedFiles()
    {
        Config read = JsonSerializer.Deserialize<Config>("""
            {"FilenameSearchPageSize": 3000, "MediaHashSearchPageSize": 2, "MediaConflictsPageSize": 150, "ArchiveLocalFileCheckPageSize": 0}
            """)!;
        Assert.Equal((500, 10, 150, 10), Limits(read));
        read.Validate();
    }

    [Fact]
    public void DialogPageSizesSurviveCloneCopiesAndPortableExport()
    {
        using TempDirectory directory = new();
        Config source = new()
        {
            DownloadPath = Path.Combine(directory.Path, "media"),
            FilenameSearchPageSize = 25, MediaHashSearchPageSize = 20, MediaConflictsPageSize = 150, ArchiveLocalFileCheckPageSize = 20
        };
        Config clone = source.Clone();
        Config copied = new();
        copied.CopyFrom(clone);
        Config settingsCopy = new();
        settingsCopy.CopySettingsFieldsFrom(clone);
        JsonObject export = SettingsTransfer.Export(source, "1.2.0");
        Config restored = JsonSerializer.Deserialize<Config>(export.ToJsonString())!;
        foreach (Config config in new[] { clone, copied, settingsCopy, restored })
            Assert.Equal((25, 20, 150, 20), Limits(config));
    }

    [Fact]
    public void SettingsEditorRegistersVisibleDialogPageLimitRows() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory directory = new();
        Config config = new() { DownloadPath = Path.Combine(directory.Path, "media") };
        SettingsEditor editor = new(config, _ => Task.CompletedTask) { IsAvailable = true };
        try
        {
            (string Id, string Key, decimal Value)[] rows =
            [
                ("FilenameSearchPageSizeInput", "budgets.filenameSearchPageSize", 100m),
                ("MediaHashSearchPageSizeInput", "budgets.mediaHashSearchPageSize", 100m),
                ("MediaConflictsPageSizeInput", "budgets.mediaConflictsPageSize", 100m),
            ];
            foreach ((string id, string key, decimal value) in rows)
            {
                Assert.True(editor.RevealSetting(id[..^"Input".Length]));
                NumericUpDown input = Assert.Single(editor.GetLogicalDescendants().OfType<NumericUpDown>(),
                    control => AutomationProperties.GetAutomationId(control) == id);
                Assert.Equal((10m, 500m, value), (input.Minimum, input.Maximum, input.Value));
                Assert.Equal(Texts.T(key), AutomationProperties.GetName(input));
            }
            Assert.False(editor.HasSetting(nameof(Config.ArchiveLocalFileCheckPageSize)));
            Assert.DoesNotContain(editor.GetLogicalDescendants().OfType<NumericUpDown>(),
                control => AutomationProperties.GetAutomationId(control) == "ArchiveLocalFileCheckPageSizeInput");
        }
        finally { editor.EndLifetime(); }
    });

    [Fact]
    public void BuiltInCatalogCarriesEveryDialogPageLimitTextInEnglishAndGerman()
    {
        Assert.Equal(PageLimitKeys.Length, PageLimitKeys.Distinct().Count());
        foreach (string key in PageLimitKeys)
        {
            string english = BuiltInCatalog.English[key];
            string german = BuiltInCatalog.German[key];
            Assert.False(string.IsNullOrWhiteSpace(english), key);
            Assert.False(string.IsNullOrWhiteSpace(german), key);
            Assert.NotEqual(english, german);
            if (key.EndsWith("Hint", StringComparison.Ordinal))
            {
                Assert.Equal(1, CountPlaceholder(english, "{0}"));
                Assert.Contains("{1}", english);
                Assert.Contains("{2}", english);
                Assert.Equal(1, CountPlaceholder(german, "{0}"));
                Assert.Contains("{1}", german);
                Assert.Contains("{2}", german);
            }
        }
    }

    [Theory]
    [InlineData("cs")]
    [InlineData("es")]
    [InlineData("fr")]
    [InlineData("it")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("pl")]
    [InlineData("pt-BR")]
    [InlineData("ru")]
    [InlineData("zh-Hans")]
    public void BundledPacksTranslateEveryDialogPageLimitText(string code)
    {
        using Stream? packStream = Texts.OpenBundledPack(code);
        Assert.NotNull(packStream);
        using JsonDocument pack = JsonDocument.Parse(packStream);
        JsonElement strings = pack.RootElement.GetProperty("strings");
        foreach (string key in PageLimitKeys)
        {
            Assert.True(strings.TryGetProperty(key, out JsonElement value), $"{code}: {key}");
            string text = value.GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(text), $"{code}: {key}");
            Assert.NotEqual(BuiltInCatalog.English[key], text); // genuinely translated, not the English text
            if (key.EndsWith("Hint", StringComparison.Ordinal))
            {
                Assert.Contains("{0}", text);
                Assert.Contains("{1}", text);
                Assert.Contains("{2}", text);
            }
        }
    }

    private static MediaAssetReference Asset(string id) =>
        new(id, "media-" + id, "original", "PRIVATE-file.bin", "/PRIVATE/never-opened/" + id,
            123, Hash, "https://PRIVATE.invalid/?token=secret", "PRIVATE-original.bin", IsCurrent: true);

    private static MediaAssetSnapshot Snapshot(MediaAssetReference[] assets) => new("/PRIVATE/never-opened",
        MediaManifestStatus.Available, 4, "captured-generation", assets, "PRIVATE warning");

    private static int CountPlaceholder(string text, string placeholder)
    {
        int count = 0, index = 0;
        while ((index = text.IndexOf(placeholder, index, StringComparison.Ordinal)) >= 0) { count++; index += placeholder.Length; }
        return count;
    }
}

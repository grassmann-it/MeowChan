using NumericUpDown = Avalonia.Controls.NumericUpDown;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Ursa.Controls;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ArchiveLimitsSettingsTests : IDisposable
{
    private readonly string _previousLanguage = Texts.Language;

    public ArchiveLimitsSettingsTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_previousLanguage);
    }

    private sealed record IntSetting(Func<Config, int> Get, Action<Config, int> Set);

    private static readonly Dictionary<string, IntSetting> ArchiveLimitSettings = new(StringComparer.Ordinal)
    {
        [nameof(Config.ArchivePageSize)] = new(c => c.ArchivePageSize, (c, v) => c.ArchivePageSize = v),
        [nameof(Config.ReaderFindMaxPosts)] = new(c => c.ReaderFindMaxPosts, (c, v) => c.ReaderFindMaxPosts = v),
        [nameof(Config.ReaderFindMaxHits)] = new(c => c.ReaderFindMaxHits, (c, v) => c.ReaderFindMaxHits = v),
        [nameof(Config.ReaderFindMaxTextMiB)] = new(c => c.ReaderFindMaxTextMiB, (c, v) => c.ReaderFindMaxTextMiB = v),
    };

    public static TheoryData<string, int, int, int> ArchiveLimitRanges => new()
    {
        { nameof(Config.ArchivePageSize), Config.ArchivePageSizeDefault, Config.ArchivePageSizeMinimum, Config.ArchivePageSizeMaximum },
        { nameof(Config.ReaderFindMaxPosts), Config.ReaderFindMaxPostsDefault, Config.ReaderFindMaxPostsMinimum, Config.ReaderFindMaxPostsMaximum },
        { nameof(Config.ReaderFindMaxHits), Config.ReaderFindMaxHitsDefault, Config.ReaderFindMaxHitsMinimum, Config.ReaderFindMaxHitsMaximum },
        { nameof(Config.ReaderFindMaxTextMiB), Config.ReaderFindMaxTextMiBDefault, Config.ReaderFindMaxTextMiBMinimum, Config.ReaderFindMaxTextMiBMaximum },
    };

    [Fact]
    public void DefaultsAndCopiesAndTransferRoundTripAllFourArchiveLimits()
    {
        Config defaults = new();
        Assert.Equal((50, 10_000, 10_000, 16), Limits(defaults));

        Config legacy = JsonSerializer.Deserialize("{}", ConfigJsonContext.Default.Config)!;
        Assert.Equal((50, 10_000, 10_000, 16), Limits(legacy));

        using TempDirectory directory = new();
        Config original = new()
        {
            DownloadPath = Path.Combine(directory.Path, "media"),
            ArchivePageSize = 125,
            ReaderFindMaxPosts = 25_000,
            ReaderFindMaxHits = 40_000,
            ReaderFindMaxTextMiB = 32,
        };
        original.Validate();
        original.SaveConfig(directory.Path);

        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);

        Config imported = JsonSerializer.Deserialize(
            SettingsTransfer.Export(loaded, "1.2.0").ToJsonString(),
            ConfigJsonContext.Default.Config)!;
        Config settingsCopy = new();
        settingsCopy.CopySettingsFieldsFrom(imported);
        Config fullCopy = new();
        fullCopy.CopyFrom(settingsCopy);

        foreach (Config candidate in new[] { loaded, imported, settingsCopy, fullCopy, fullCopy.Clone() })
        {
            Assert.Equal((125, 25_000, 40_000, 32), Limits(candidate));
            Assert.Equal(new ReaderFindLimits(25_000, 40_000, 32L * 1024 * 1024),
                candidate.GetArchiveLimitsOptions().ToReaderFindLimits());
        }
    }

    [Theory]
    [InlineData(nameof(Config.ArchivePageSize), 24, 25)]
    [InlineData(nameof(Config.ArchivePageSize), 201, 200)]
    [InlineData(nameof(Config.ReaderFindMaxPosts), 0, 1)]
    [InlineData(nameof(Config.ReaderFindMaxPosts), 100_001, 100_000)]
    [InlineData(nameof(Config.ReaderFindMaxHits), 0, 1)]
    [InlineData(nameof(Config.ReaderFindMaxHits), 100_001, 100_000)]
    [InlineData(nameof(Config.ReaderFindMaxTextMiB), 0, 1)]
    [InlineData(nameof(Config.ReaderFindMaxTextMiB), 65, 64)]
    public void RejectsOutOfRangeArchiveLimitsOnValidateAndClampsOnDeserialize(string name, int invalidValue, int clampedValue)
    {
        IntSetting setting = ArchiveLimitSettings[name];
        Config draft = new();
        setting.Set(draft, invalidValue);
        Assert.Throws<ArgumentOutOfRangeException>(draft.Validate);

        string json = JsonSerializer.Serialize(draft, ConfigJsonContext.Default.Config);
        Config restored = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.Config)!;
        Assert.Equal(clampedValue, setting.Get(restored));
        restored.Validate();
    }

    [Fact]
    public void PaginationCalculatesPagesAndOffsetsForVariablePageSizes()
    {
        Assert.Equal(3, ArchivePage.ResultsPageCount(120));
        Assert.True(ArchivePage.TryResultsOffset(3, 120, out int defaultOffset));
        Assert.Equal(100, defaultOffset);

        Assert.Equal(5, ArchivePage.ResultsPageCount(120, 25));
        Assert.True(ArchivePage.TryResultsOffset(5, 120, out int smallOffset, 25));
        Assert.Equal(100, smallOffset);
        Assert.False(ArchivePage.TryResultsOffset(6, 120, out _, 25));

        Assert.Equal(1, ArchivePage.ResultsPageCount(120, 200));
        Assert.True(ArchivePage.TryResultsOffset(1, 120, out int largeOffset, 200));
        Assert.Equal(0, largeOffset);
        Assert.False(ArchivePage.TryResultsOffset(2, 120, out _, 200));

        Assert.False(ArchivePage.TryResultsOffset(0, 120, out _, 25));
        Assert.False(ArchivePage.TryResultsOffset(-1, 120, out _, 25));
        Assert.False(ArchivePage.TryResultsOffset(int.MaxValue, 120, out _, 25));
    }

    [Theory]
    [InlineData(50, 120, 25, 50)]
    [InlineData(50, 120, 100, 0)]
    [InlineData(60, 120, 25, 50)]
    [InlineData(80, 120, 25, 75)]
    [InlineData(120, 120, 25, 100)]
    [InlineData(0, 120, 25, 0)]
    [InlineData(-5, 120, 25, 0)]
    [InlineData(50, 0, 25, 0)]
    public void AlignListOffsetKeepsThreadOnConsistentPageBoundaryAcrossPageSizeChanges(int offset, int total, int pageSize, int expected) =>
        Assert.Equal(expected, ArchivePage.AlignListOffset(offset, total, pageSize));

    [Fact]
    public async Task PlanThreadRevealUsesEffectivePageSizeForThreadSixty()
    {
        using TempDirectory temp = new();
        await SeedThreadsAsync(temp.Path, 70);
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(temp.Path);
        ArchiveSearchRequest all = ArchiveSearchRequest.Create(new ArchiveSearchSpec(sort: ArchiveThreadSort.Title));
        ResourceId[] order = (await reader.SelectThreadIdsBySpecAsync(all)).ToArray();
        Assert.Equal(70, order.Length);

        ResourceId thread60 = order[60];
        ArchivePage.ThreadRevealPlan smallPage = await ArchivePage.PlanThreadRevealAsync(
            reader, thread60, order.Take(25).ToArray(), all, null, ArchiveSearchRequest.Create, 25, CancellationToken.None);
        Assert.Equal(ArchivePage.ThreadRevealKind.Paged, smallPage.Kind);
        Assert.Equal(50, smallPage.Offset);

        ArchivePage.ThreadRevealPlan largePage = await ArchivePage.PlanThreadRevealAsync(
            reader, thread60, order.Take(50).ToArray(), all, null, ArchiveSearchRequest.Create, 200, CancellationToken.None);
        Assert.Equal(ArchivePage.ThreadRevealKind.Paged, largePage.Kind);
        Assert.Equal(0, largePage.Offset);
    }

    [Fact]
    public async Task ReaderSettingsPreferencesAppliesArchivePageSizeAndReaderFindLimitsToArchivePage()
    {
        using TempDirectory profile = new();
        await SeedThreadsAsync(profile.Path, 65);

        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ArchivePage page = new(token => ArchiveReader.OpenAsync(profile.Path, token),
                (_, _) => Task.CompletedTask, _ => { })
            {
                IsReadable = true
            };
            try
            {
                Pagination pagination = page.FindControl<Pagination>("ArchiveResultsPagination")!;
                Config small = new()
                {
                    ArchivePageSize = 25,
                    ReaderFindMaxPosts = 25_000,
                    ReaderFindMaxHits = 30_000,
                    ReaderFindMaxTextMiB = 32,
                };
                ReaderSettingsPreferences.Apply(page, small);
                Assert.Equal(25, page.ArchivePageSizePreference);
                Assert.Equal(25, pagination.PageSize);
                Assert.Equal(new ReaderFindLimits(25_000, 30_000, 32L * 1024 * 1024), page.ReaderFindLimitsPreference);

                BooruComponentDispatcher.Wait(page.ActivateAsync());
                Assert.Equal(25, VisibleRows(page).Length);
                Assert.Equal(65, pagination.TotalCount);
                Assert.Equal((int?)1, pagination.CurrentPage);

                Assert.True(BooruComponentDispatcher.Wait(page.NavigateResultsPage(3)));
                ArchiveThreadRow[] pageThreeRows = VisibleRows(page);
                Assert.Equal(15, pageThreeRows.Length);
                Assert.Equal((int?)3, pagination.CurrentPage);

                ResourceId thread55 = pageThreeRows[5].Summary.Id;
                BooruComponentDispatcher.Wait(page.LoadThreadAsync(thread55));
                BooruComponentDispatcher.Wait(page.MediaLoadTask);

                ReaderSettingsPreferences.Apply(page, new Config { ArchivePageSize = 200 });
                BooruComponentDispatcher.WaitUntil(
                    () => !page.IsBusy && !page.IsSearchLoading && VisibleRows(page).Length == 65,
                    "archive reload after raising ArchivePageSize to 200");
                Assert.Equal(200, page.ArchivePageSizePreference);
                Assert.Equal(200, pagination.PageSize);
                Assert.Equal((int?)1, pagination.CurrentPage);
                Assert.Contains(VisibleRows(page), row => row.Summary.Id == thread55);

                ReaderSettingsPreferences.Apply(page, new Config { ArchivePageSize = 25 });
                BooruComponentDispatcher.WaitUntil(
                    () => !page.IsBusy && !page.IsSearchLoading && VisibleRows(page).Length == 15,
                    "archive reload after lowering ArchivePageSize back to 25");
                Assert.Equal(25, page.ArchivePageSizePreference);
                Assert.Equal(25, pagination.PageSize);
                Assert.Equal((int?)3, pagination.CurrentPage);
                Assert.Contains(VisibleRows(page), row => row.Summary.Id == thread55);

                Action restoreOrigin = page.CaptureGalleryOrigin(restoreReaderFocus: false);
                page.ArchivePageSizePreference = 100;
                BooruComponentDispatcher.WaitUntil(
                    () => !page.IsBusy && !page.IsSearchLoading && VisibleRows(page).Length == 65,
                    "archive reload after setting ArchivePageSize to 100");
                restoreOrigin();
                BooruComponentDispatcher.WaitUntil(
                    () => !page.IsBusy && !page.IsSearchLoading && VisibleRows(page).Length == 65,
                    "archive reload after restoring gallery origin with updated ArchivePageSize");
                Assert.Equal(100, pagination.PageSize);
                Assert.Equal((int?)1, pagination.CurrentPage);
                Assert.Contains(VisibleRows(page), row => row.Summary.Id == thread55);
            }
            finally
            {
                page.EndLifetime();
            }
        });
    }

    [Fact]
    public async Task ArchiveCardsScrollToTheTopForPagingAndNewSearchesAndKeepTheirPlaceOnRefresh()
    {
        using TempDirectory profile = new();
        await SeedThreadsAsync(profile.Path, 50);
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ArchivePage page = new(token => ArchiveReader.OpenAsync(profile.Path, token), (_, _) => Task.CompletedTask, _ => { })
            {
                IsReadable = true,
                ArchiveLayoutPreference = "List",
                ArchivePageSizePreference = 25
            };
            Window window = new() { Content = page, Width = 1200, Height = 640 };
            window.Show();
            try
            {
                await page.ActivateAsync();
                ContextGestures.Settle(window);
                ListBox list = page.FindControl<ListBox>("ArchiveThreads")!;
                ScrollViewer scroll = Assert.IsType<ScrollViewer>(list.Scroll);
                ScrollDown();
                double previous = scroll.Offset.Y;
                await page.ActivateAsync();
                ContextGestures.Settle(window);
                Assert.Equal(previous, scroll.Offset.Y);

                Assert.True(await page.NavigateResultsPage(2));
                ContextGestures.Settle(window);
                Assert.Equal(0d, scroll.Offset.Y);

                Assert.True(await page.NavigateResultsPage(1));
                ContextGestures.Settle(window);
                ScrollDown();
                Assert.True(await page.ApplySearchSpecAsync(new ArchiveSearchSpec(text: "synthetic")));
                ContextGestures.Settle(window);
                Assert.Equal(25, VisibleRows(page).Length);
                Assert.Equal(0d, scroll.Offset.Y);

                void ScrollDown()
                {
                    scroll.Offset = new Vector(0, 360);
                    ContextGestures.Settle(window);
                    Assert.True(scroll.Offset.Y > 0);
                }
            }
            finally
            {
                page.EndLifetime();
                window.Close();
            }
        });
    }

    [Fact]
    public void ReaderFindExceedsTenThousandPostsAndHitsWhenConfiguredLimitsAreRaised()
    {
        const int postCount = 10_050;
        const int targetIndex = 10_045;
        const string needle = "d8-rare-sentinel";

        CapturedPost[] posts = Enumerable.Range(0, postCount)
            .Select(i => new CapturedPost("p" + i.ToString(CultureInfo.InvariantCulture), i,
                PostFieldPresence.All, Html: i == targetIndex ? "found " + needle : "plain"))
            .ToArray();
        ArchivedThreadView largeThread = new(
            new ArchiveThreadSummary(new ResourceId("synthetic", "b", "10050"), "Large thread", "", "",
                ThreadSourceState.NotFound, true, DateTimeOffset.UnixEpoch, null, postCount, 1),
            posts, decimalPostOrder: false);

        ReaderThreadFindIndex defaultResult = ReaderThreadFindIndex.Create(largeThread, needle);
        Assert.Empty(defaultResult.Hits);
        Assert.Equal(Config.ReaderFindMaxPostsDefault, defaultResult.PostsExamined);
        Assert.Equal(ReaderFindTruncation.Posts, defaultResult.Truncation);

        ReaderFindLimits raisedPostLimits = new Config { ReaderFindMaxPosts = 15_000 }
            .GetArchiveLimitsOptions().ToReaderFindLimits();
        ReaderThreadFindIndex raisedResult = ReaderThreadFindIndex.Create(largeThread, needle, raisedPostLimits);
        ReaderFindHit hit = Assert.Single(raisedResult.Hits);
        Assert.Equal("p" + targetIndex.ToString(CultureInfo.InvariantCulture), raisedResult.Texts[hit.TextIndex].PostId);
        Assert.Equal(targetIndex, raisedResult.Texts[hit.TextIndex].PostIndex);
        Assert.Equal(postCount, raisedResult.PostsExamined);
        Assert.Equal(ReaderFindTruncation.None, raisedResult.Truncation);

        ArchivedThreadView manyHitsThread = new(
            new ArchiveThreadSummary(new ResourceId("synthetic", "b", "10005"), "Many hits", "", "",
                ThreadSourceState.NotFound, true, DateTimeOffset.UnixEpoch, null, 1, 2),
            [new CapturedPost("p0", 0, PostFieldPresence.All, Html: new string('z', 10_005))],
            decimalPostOrder: false);
        ReaderThreadFindIndex cappedHits = ReaderThreadFindIndex.Create(manyHitsThread, "z");
        Assert.Equal(Config.ReaderFindMaxHitsDefault, cappedHits.Hits.Count);
        Assert.Equal(ReaderFindTruncation.Hits, cappedHits.Truncation);

        ReaderFindLimits raisedHitLimits = new Config { ReaderFindMaxHits = 15_000 }
            .GetArchiveLimitsOptions().ToReaderFindLimits();
        ReaderThreadFindIndex allHits = ReaderThreadFindIndex.Create(manyHitsThread, "z", raisedHitLimits);
        Assert.Equal(10_005, allHits.Hits.Count);
        Assert.Equal(ReaderFindTruncation.None, allHits.Truncation);
    }

    [Fact]
    public void TruncationNoticeNamesSettingsAndAllArchiveLimitsTextsExistInEveryLanguage()
    {
        Texts.SetLanguage("en");
        string englishTruncated = Texts.T("readerFind.truncated");
        Assert.Contains("Settings", englishTruncated, StringComparison.Ordinal);
        Assert.Contains(Texts.T("settings.storageLimits"), englishTruncated, StringComparison.Ordinal);

        Texts.SetLanguage("de");
        string germanTruncated = Texts.T("readerFind.truncated");
        Assert.Contains("Einstellungen", germanTruncated, StringComparison.Ordinal);
        Assert.Contains(Texts.T("settings.storageLimits"), germanTruncated, StringComparison.Ordinal);

        foreach (string code in Texts.BundledPackCodes())
        {
            using Stream packStream = Texts.OpenBundledPack(code);
            using JsonDocument pack = JsonDocument.Parse(packStream);
            JsonElement strings = pack.RootElement.GetProperty("strings");

            Assert.True(strings.TryGetProperty("readerFind.truncated", out JsonElement truncatedValue), $"{code} missing readerFind.truncated");
            string truncatedText = truncatedValue.GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(truncatedText));
            Assert.NotEqual(BuiltInCatalog.English["readerFind.truncated"], truncatedText);
            Assert.Contains(strings.GetProperty("settings.title").GetString()!, truncatedText, StringComparison.Ordinal);
            Assert.Contains(strings.GetProperty("settings.storageLimits").GetString()!, truncatedText, StringComparison.Ordinal);

            foreach ((string key, string english, _) in ArchiveLimitsCatalog.Entries)
            {
                Assert.True(strings.TryGetProperty(key, out JsonElement value), $"{code} missing {key}");
                string localized = value.GetString()!;
                Assert.False(string.IsNullOrWhiteSpace(localized), $"{code}/{key} is empty");
                Assert.NotEqual(english, localized);
            }
        }

        foreach (LanguageInfo language in Texts.Languages)
        {
            Texts.SetLanguage(language.Code);
            Assert.NotEqual("readerFind.truncated", Texts.T("readerFind.truncated"));
            foreach ((string key, _, _) in ArchiveLimitsCatalog.Entries)
            {
                string formatted = Texts.T(key, 50, 25, 200);
                Assert.NotEqual(key, formatted);
                Assert.DoesNotContain("{0}", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{1}", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{2}", formatted, StringComparison.Ordinal);
            }
        }
        Assert.Empty(Texts.Warnings);
    }

    [Theory]
    [MemberData(nameof(ArchiveLimitRanges))]
    public void SettingsEditorShowsValidatesSavesAndResetsArchiveLimits(string name, int defaultValue, int minimum, int maximum) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory directory = new();
            IntSetting setting = ArchiveLimitSettings[name];
            Config? saved = null;
            Config config = new() { DownloadPath = Path.Combine(directory.Path, "media") };
            setting.Set(config, maximum);

            using SettingsEditor editor = new(config, candidate => { saved = candidate; return Task.CompletedTask; }) { IsAvailable = true };
            editor.SelectCategory("settings.worker-budgets");
            editor.FindControl<Expander>("SettingsLimitsGroup")!.IsExpanded = true;
            NumericUpDown input = Assert.Single(editor.GetLogicalDescendants().OfType<NumericUpDown>(),
                control => AutomationProperties.GetAutomationId(control) == name + "Input");
            Assert.Equal(((decimal)minimum, (decimal)maximum, (decimal?)maximum), (input.Minimum, input.Maximum, input.Value));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(input)));
            string helpText = AutomationProperties.GetHelpText(input) ?? string.Empty;
            Assert.Contains(defaultValue.ToString(CultureInfo.InvariantCulture), helpText, StringComparison.Ordinal);
            Assert.Contains(minimum.ToString(CultureInfo.InvariantCulture), helpText, StringComparison.Ordinal);
            Assert.Contains(maximum.ToString(CultureInfo.InvariantCulture), helpText, StringComparison.Ordinal);
            Assert.Contains(name + "Input", editor.ResettableInputNames);

            input.Text = (maximum + 1).ToString(CultureInfo.InvariantCulture);
            ClickSave(editor);
            Assert.True(editor.HasError);
            Assert.Null(saved);

            editor.ComposeRowMenu(input)!.ToModel().Entries
                .Single(entry => entry.CommandId == "settings.reset-default").Invoke!();
            Assert.Equal((decimal?)defaultValue, input.Value);

            ClickSave(editor);
            BooruComponentDispatcher.Wait(BooruTestSupport.WaitAsync(() => !editor.IsBusy, "archive limit setting save"));
            Assert.False(editor.HasError, editor.ErrorMessage);
            Assert.Equal(defaultValue, setting.Get(Assert.IsType<Config>(saved)));

            input.Value = maximum;
            editor.ResetDraft(SettingsEditor.SettingsResetScope.LimitsArchiveIndex);
            Assert.Equal((decimal?)defaultValue, input.Value);
        });

    private static ArchiveThreadRow[] VisibleRows(ArchivePage page) =>
        (page.FindControl<ListBox>("ArchiveThreads")!.ItemsSource as IEnumerable<ArchiveThreadRow>)?.ToArray() ?? [];

    private static (int PageSize, int MaxPosts, int MaxHits, int MaxTextMiB) Limits(Config config) =>
        (config.ArchivePageSize, config.ReaderFindMaxPosts, config.ReaderFindMaxHits, config.ReaderFindMaxTextMiB);

    private static async Task SeedThreadsAsync(string profile, int count)
    {
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        for (int i = 0; i < count; i++)
        {
            string number = (1000 + i).ToString(CultureInfo.InvariantCulture);
            ResourceId id = new("synthetic", "b", number);
            await catalog.CaptureAsync(new(
                id,
                "https://example.invalid/b/" + number,
                "synthetic thread " + number,
                ThreadSourceState.NotFound,
                DateTimeOffset.UnixEpoch,
                Path.Combine(profile, "uncreated-media"),
                [new CapturedPost("p0", 0, PostFieldPresence.All, Html: "post " + number)]));
        }
    }

    private static void ClickSave(SettingsEditor editor)
    {
        Button save = Assert.Single(editor.GetLogicalDescendants().OfType<Button>(), button =>
            ControlAutomationPeer.CreatePeerForElement(button)?.GetAutomationId() == "SaveSettingsButton");
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}

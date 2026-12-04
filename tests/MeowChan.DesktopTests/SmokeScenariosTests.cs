using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using MeowChan.DesktopSmoke;

namespace MeowChan.DesktopTests;

// The scenario registry only; these tests launch no window and are not PASS evidence.
public sealed class SmokeScenariosTests
{
    // Formerly guarded by Program's own "exactly one *_ONLY and no command-line scenario" list.
    private static readonly string[] FormerlyFocused =
    [
        "MEOWCHAN_DIAGNOSTIC_EVIDENCE_ONLY", "MEOWCHAN_INTERRUPTED_STARTUP_ONLY", "MEOWCHAN_HTML_EXPORT_LABELS_ONLY",
        "MEOWCHAN_HTML_EXPORT_LANGUAGE_ONLY", "MEOWCHAN_SECONDARY_SETTINGS_LANGUAGE_ONLY", "MEOWCHAN_GALLERY_HIDDEN_FAVORITE_ONLY",
        "MEOWCHAN_NATIVE_TRANSFER_PREVIEW_ONLY", "MEOWCHAN_READER_GROUPS_BINDING_ONLY", "MEOWCHAN_SHORTCUT_ISSUE_LANGUAGE_ONLY",
        "MEOWCHAN_EXPORT_STATUS_LANGUAGE_ONLY", "MEOWCHAN_HTML_EXPORT_ACTION_LAYOUT_ONLY", "MEOWCHAN_FIRST_RUN_REOPEN_ONLY",
        "MEOWCHAN_GALLERY_VOLUME_ROUTED_ONLY", "MEOWCHAN_URLTEXT_EXPORT_ONLY", "MEOWCHAN_URLTEXT_PAGE_BOUNDARY_ONLY",
        "MEOWCHAN_READER_FIND_ONLY", "MEOWCHAN_FILENAME_SEARCH_ONLY", "MEOWCHAN_MEDIA_HASH_SEARCH_ONLY",
        "MEOWCHAN_FILENAME_SEARCH_HOST_ONLY", "MEOWCHAN_FILENAME_SEARCH_LARGE_READER_ONLY", "MEOWCHAN_LOCAL_SEARCH_LANGUAGE_ONLY",
        "MEOWCHAN_PRIVATE_TAGS_ONLY", "MEOWCHAN_GALLERY_MEDIA_TAGS_ONLY", "MEOWCHAN_MEDIA_PAGE_ONLY", "MEOWCHAN_DIALOG_FRAME_ONLY",
        "MEOWCHAN_STARTUP_FIRST_FRAME_ONLY"
    ];

    [Fact]
    public void EachIdIsUniqueAndEachSelectorIsRegisteredExactlyOnce()
    {
        Assert.All(SmokeScenarios.All, entry => Assert.Matches("^[a-z0-9]+(-[a-z0-9]+)*$", entry.Id));
        Assert.Equal(SmokeScenarios.All.Length, SmokeScenarios.All.Select(entry => entry.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(SmokeScenarios.All.Length, SmokeScenarios.All.Select(entry => entry.Selector).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(SmokeSelectors.NormalMode, Assert.Single(SmokeScenarios.All, entry => entry.Selector.Length == 0).Id);
    }

    // B9: the offline Search -> Preview -> Queue GUI journeys must stay in the nightly registry sweep
    // (never skipped, standalone, no extra environment) and must claim an offline run.
    [Theory]
    [InlineData("booru-workbench", "MEOWCHAN_BOORU_WORKBENCH_ONLY")]
    [InlineData("booru-composition", "MEOWCHAN_BOORU_COMPOSITION_ONLY")]
    [InlineData("booru-media", "MEOWCHAN_BOORU_MEDIA_ONLY")]
    [InlineData("booru-busy-fallback", "MEOWCHAN_BOORU_BUSY_FALLBACK_ONLY")]
    public void BooruGuiJourneysStayInTheNightlyRegistryAsStandaloneOfflineRuns(string id, string selector)
    {
        SmokeScenario entry = Assert.Single(SmokeScenarios.All, candidate => candidate.Id == id);
        Assert.Equal(SmokeScenarioKind.Root, entry.Kind);
        Assert.Equal(selector, entry.Selector);
        Assert.Null(entry.NightlySkip);
        Assert.Empty(entry.Requires);
        Assert.Empty(entry.NightlyEnvironment);
        string claim = entry.Pass!(_ => null);
        Assert.Matches("(?i)no (live provider|network|socket)", claim);
    }

    [Theory]
    [InlineData("gallery-exif-orientation", "GalleryExifOrientationChecks.RunAsync(mainWindow)")]
    [InlineData("media-page-booru-captures", "MediaPageChecks.RunBooruCapturesAsync(mainWindow)")]
    public void C5RunsBindTheirOwnChecksAndStrictSyntheticFixture(string id, string run)
    {
        string binding = Binding(id);
        Assert.Contains("new(SmokeStage.Ready, mainWindow => " + run + ")", binding, StringComparison.Ordinal);
        Assert.Contains("Seed = ExifOrientationFixture.SeedAsync", binding, StringComparison.Ordinal);
        SmokeScenario entry = Assert.Single(SmokeScenarios.All, entry => entry.Id == id);
        Assert.Equal(SmokeScenarioKind.Root, entry.Kind);
        Assert.Null(entry.NightlySkip);
        Assert.Empty(entry.Requires);
        Assert.Empty(entry.NightlyEnvironment);
        string claim = entry.Pass!(_ => null);
        Assert.Contains("synthetic", claim, StringComparison.Ordinal);
        Assert.Contains("no live provider", claim, StringComparison.Ordinal);
        Assert.Contains("no Windows/macOS acceptance", claim, StringComparison.Ordinal);
    }

    [Fact]
    public void BooruBusyFallbackBindsTheNativeOwnerScenarioWithoutClaimingOsInput()
    {
        Assert.Equal("new(SmokeStage.Ready, mainWindow => BooruBusyFallbackChecks.RunAsync(mainWindow))",
            Binding("booru-busy-fallback"));
        string claim = Assert.Single(SmokeScenarios.All, scenario => scenario.Id == "booru-busy-fallback").Pass!(_ => null);
        Assert.Contains("failure and closing cases", claim, StringComparison.Ordinal);
        Assert.Contains("managed routed input only", claim, StringComparison.Ordinal);
        Assert.Contains("no live provider or OS input acceptance", claim, StringComparison.Ordinal);
    }

    [Fact]
    public void FilterPointerRegressionRunsNativeClicksAsAStandaloneNightlyGate()
    {
        SmokeScenario entry = Assert.Single(SmokeScenarios.All, candidate => candidate.Id == "filter-pointer-selection");
        Assert.Equal(SmokeScenarioKind.Root, entry.Kind);
        Assert.Equal("MEOWCHAN_FILTER_POINTER_SELECTION_ONLY", entry.Selector);
        Assert.Null(entry.NightlySkip);
        Assert.Empty(entry.Requires);
        Assert.Equal("new(SmokeStage.Ready, mainWindow => FilterPointerSelectionChecks.RunAsync(mainWindow))", Binding(entry.Id));
        string claim = entry.Pass!(_ => null);
        Assert.Contains("native", claim, StringComparison.Ordinal);
        Assert.Contains("no provider requests", claim, StringComparison.Ordinal);
    }

    [Fact]
    public void EachKindHasTheSelectorShapeAndClaimItsDispatchNeeds()
    {
        HashSet<string> conditions = SmokeScenarios.All.Select(entry => entry.Selector).ToHashSet(StringComparer.Ordinal);
        foreach (SmokeScenario entry in SmokeScenarios.All)
        {
            switch (entry.Kind)
            {
                case SmokeScenarioKind.Mode:
                    Assert.True(entry.Selector.Length == 0 || entry.Selector == "--" + entry.Id, entry.Id);
                    break;
                case SmokeScenarioKind.Root:
                    Assert.Matches("^MEOWCHAN_[A-Z0-9_]+_ONLY$", entry.Selector);
                    break;
                case SmokeScenarioKind.Branch:
                    Assert.Matches("^MEOWCHAN_[A-Z0-9_]+(=[a-z0-9]+)?$", entry.Selector);
                    Assert.DoesNotContain("_ONLY", entry.Selector, StringComparison.Ordinal);
                    break;
                case SmokeScenarioKind.Nested:
                    Assert.Matches("^MEOWCHAN_[A-Z0-9_]+_ONLY$", entry.Selector);
                    Assert.NotEmpty(entry.Requires);
                    Assert.All(entry.Requires, requirement => Assert.Contains(requirement, conditions));
                    break;
            }
            // A nested selector's wording belongs to its parent's claim, which reads it.
            Assert.Equal(entry.Kind != SmokeScenarioKind.Nested, entry.Pass != null);
            Assert.True(entry.Kind == SmokeScenarioKind.Nested || entry.Requires.Length == 0, entry.Id);
        }
    }

    [Fact]
    public void ModesKeepTheirHistoricalUsageOrder()
    {
        Assert.Equal(["--locked-profile", "--no-tray", "--tray-failure", "--download-session", "--tray-lifecycle", "--visual",
            "--reader-ux", "--selection", "--tray-host", "--about-links", "--board-admission", "--reading-position",
            "--accessibility-probe", "--window-geometry", "--video-contrast", "--plugins", "--archive-cleanup", "--shell-load"],
            SmokeScenarios.All.Where(entry => entry.Kind == SmokeScenarioKind.Mode && entry.Selector.Length != 0)
                .Select(entry => entry.Selector));
    }

    // The driver also refuses to start when they disagree (SmokeScenarios.CheckRuns); this catches it without a window.
    [Fact]
    public void RunsBindExactlyTheRootAndBranchIds()
    {
        string[] bound = Regex.Matches(RunsSource(), "^        \\[\"([a-z0-9-]+)\"\\] = new\\(SmokeStage\\.", RegexOptions.Multiline)
            .Select(match => match.Groups[1].Value).ToArray();
        Assert.Equal(bound.Length, bound.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(SmokeScenarios.All.Where(entry => entry.Kind is SmokeScenarioKind.Root or SmokeScenarioKind.Branch)
            .Select(entry => entry.Id).Order(StringComparer.Ordinal), bound.Order(StringComparer.Ordinal));
    }

    // Replaces the former Program.cs source guards for reader find and the local search modes.
    [Theory]
    [InlineData("reader-find", "MEOWCHAN_READER_FIND_ONLY", "mainWindow => ReaderThreadFindChecks.RunAsync(mainWindow)",
        "reader find: actual offline404 native controls, whole-thread hits, list toggle via private XTest Space or accessible Toggle, and managed routed Find keys")]
    [InlineData("filename-search", "MEOWCHAN_FILENAME_SEARCH_ONLY", "mainWindow => FilenameSearchChecks.RunAsync(mainWindow)",
        "filename search standalone dialog:")]
    [InlineData("media-hash-search", "MEOWCHAN_MEDIA_HASH_SEARCH_ONLY", "mainWindow => MediaHashSearchChecks.RunAsync(mainWindow)",
        "SHA-256 search standalone dialog:")]
    public void FocusedSearchScenariosRunOnlyTheirHelperAndOwnTheirClaim(string id, string selector, string run, string claim)
    {
        SmokeScenario entry = Assert.Single(SmokeScenarios.All, scenario => scenario.Id == id);
        Assert.Equal((SmokeScenarioKind.Root, selector), (entry.Kind, entry.Selector));
        Assert.StartsWith(claim, entry.Pass!(_ => null), StringComparison.Ordinal);
        Assert.Single(SmokeScenarios.All, scenario => scenario.Pass?.Invoke(_ => null).StartsWith(claim, StringComparison.Ordinal) == true);
        string binding = Binding(id);
        Assert.Equal("new(SmokeStage.Ready, " + run + ")", binding);
        string call = run[(run.IndexOf("=> ", StringComparison.Ordinal) + 3)..];
        Assert.Equal(1, Regex.Matches(RunsSource(), Regex.Escape(call)).Count);
    }

    [Fact]
    public void FilenameSearchHostAwaitsBothHostHelpersInOrder()
    {
        string binding = Binding("filename-search-host");
        int navigation = binding.IndexOf("await FilenameSearchHostNavigationChecks.RunAsync(mainWindow);", StringComparison.Ordinal);
        int lifetime = binding.IndexOf("await FilenameSearchHostLifetimeChecks.RunAsync(mainWindow);", StringComparison.Ordinal);
        Assert.True(navigation > 0 && lifetime > navigation, binding);
        Assert.DoesNotContain("FilenameSearchChecks.RunAsync", binding, StringComparison.Ordinal);
        Assert.DoesNotContain("MediaHashSearchChecks.RunAsync", binding, StringComparison.Ordinal);
        Assert.StartsWith("filename search host: actual native page/modal,",
            Assert.Single(SmokeScenarios.All, entry => entry.Id == "filename-search-host").Pass!(_ => null), StringComparison.Ordinal);
    }

    // Its measurement covers the first frame, so the run must start before the harness waits for visibility.
    [Fact]
    public void StartupFirstFrameRunsBeforeTheVisibilityWaitWithItsOwnClaim()
    {
        Assert.StartsWith("new(SmokeStage.BeforeVisible, mainWindow => StartupFirstFrameChecks.RunAsync(mainWindow))",
            Binding("startup-first-frame"), StringComparison.Ordinal);
        Assert.Equal("startup first frame: isolated timing separations and post-startup managed navigation probes; no latency SLO or physical-presentation claim",
            Assert.Single(SmokeScenarios.All, entry => entry.Id == "startup-first-frame").Pass!(_ => null));
        string program = ProgramSource();
        int early = program.IndexOf("await RunSelectedAsync(SmokeStage.BeforeVisible,", StringComparison.Ordinal);
        int visible = program.IndexOf("await WaitUntilAsync(() => window.IsVisible", StringComparison.Ordinal);
        Assert.True(early > 0 && visible > early, "BeforeVisible must run before the visibility wait.");
    }

    private static string ProgramSource([CallerFilePath] string path = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../MeowChan.DesktopSmoke/Program.cs")));

    [Fact]
    public void FormerlyFocusedSelectorsStillRejectAnySecondSelectorOrMode()
    {
        string[] modes = SmokeScenarios.All.Where(entry => entry.Kind == SmokeScenarioKind.Mode && entry.Selector.Length != 0)
            .Select(entry => entry.Selector).ToArray();
        foreach (string focused in FormerlyFocused)
        {
            Assert.Contains(focused, SmokeSelectors.RootNames);
            foreach (string other in SmokeSelectors.KnownNames.Where(name => name != focused))
            {
                string? error = SmokeSelectors.Check([], Variables((focused, "1"), (other, "1")), false, out _, out SmokeScenario? selected);
                if (focused == "MEOWCHAN_MEDIA_PAGE_ONLY"
                    && other is ("MEOWCHAN_MEDIA_COLLECTIONS_ONLY" or "MEOWCHAN_MEDIA_COLOR_LABELS_ONLY" or "MEOWCHAN_MEDIA_SIZE_OVERVIEW_ONLY"))
                {
                    Assert.Null(error);
                    Assert.Equal("media-page", selected?.Id);
                }
                else
                    Assert.NotNull(error);
            }
            foreach ((string name, string value) in SmokeSelectors.BranchSelectors)
                Assert.NotNull(SmokeSelectors.Check([], Variables((focused, "1"), (name, value)), false, out _));
            foreach (string mode in modes)
                Assert.NotNull(SmokeSelectors.Check([mode], Variables((focused, "1")), false, out _));
        }
    }

    [Theory]
    [InlineData(new string[0], "", "normal")]
    [InlineData(new[] { "--reader-ux" }, "MEOWCHAN_GALLERY_CLOSE_ONLY", "reader-ux")]
    [InlineData(new string[0], "MEOWCHAN_READER_FIND_ONLY", "reader-find")]
    [InlineData(new string[0], "MEOWCHAN_ARCHIVE_COMPARISON MEOWCHAN_ARCHIVE_COMPARISON_EXACT_IDS_ONLY", "archive-comparison")]
    [InlineData(new string[0], "MEOWCHAN_URSA_NATIVE_SUITE=groups", "ursa-native-suite-groups")]
    [InlineData(new string[0], "MEOWCHAN_MEDIA_RATINGS_ONLY MEOWCHAN_RATINGS_PRESENTATION_ONLY", "media-ratings")]
    public void CheckSelectsTheRootOrBranchElseTheMode(string[] args, string variables, string expected)
    {
        (string, string)[] pairs = variables.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(variable => variable.Split('=') is [string name, string value] ? (name, value) : (variable, "1")).ToArray();
        Assert.Null(SmokeSelectors.Check(args, Variables(pairs), false, out _, out SmokeScenario? selected));
        Assert.Equal(expected, selected?.Id);
    }

    [Fact]
    public void NestedSelectorsChangeOnlyTheirParentsClaim()
    {
        Func<string, string?> Env(params string[] names) => name => names.Contains(name) ? "1" : null;
        SmokeScenario ratings = Assert.Single(SmokeScenarios.All, entry => entry.Id == "media-ratings");
        Assert.StartsWith("ratings: real controls,", ratings.Pass!(Env()), StringComparison.Ordinal);
        Assert.StartsWith("ratings: 12-cell", ratings.Pass!(Env("MEOWCHAN_RATINGS_PRESENTATION_ONLY")), StringComparison.Ordinal);
        Assert.StartsWith("ratings: targeted", ratings.Pass!(Env("MEOWCHAN_RATINGS_LATE_ERROR_ONLY")), StringComparison.Ordinal);
        SmokeScenario playback = Assert.Single(SmokeScenarios.All, entry => entry.Id == "gallery-playback-features");
        Assert.StartsWith("native edge-hover panels:", playback.Pass!(Env("MEOWCHAN_GALLERY_EDGE_ONLY")), StringComparison.Ordinal);
        Assert.StartsWith("gallery playback features:", playback.Pass!(Env()), StringComparison.Ordinal);
        SmokeScenario frame = Assert.Single(SmokeScenarios.All, entry => entry.Id == "dialog-frame");
        Assert.Contains("group=all;", frame.Pass!(Env()), StringComparison.Ordinal);
        Assert.Contains("group=search;", frame.Pass!(name => name == "MEOWCHAN_DIALOG_FRAME_GROUP" ? "search" : null), StringComparison.Ordinal);
    }

    // The registry run (run-desktop-smoke.py --registry, nightly workflow) starts exactly these invocations.
    [Fact]
    public void EveryStandaloneRunIsAValidInvocationOfItsEntry()
    {
        string repository = Repository();
        foreach (SmokeScenario entry in SmokeScenarios.All)
        {
            (string[] args, string[] environment, string? skip) = SmokeScenarios.Invocation(entry);
            string? error = SmokeSelectors.Check(args, environment.Select(pair => pair.Split('=', 2))
                .Select(pair => KeyValuePair.Create(pair[0], (string?)pair[1])).ToArray(), false, out string scenario, out SmokeScenario? selected);
            Assert.True(error == null, entry.Id + ": " + error);
            if (entry.Kind != SmokeScenarioKind.Mode) Assert.Contains(entry.Selector, scenario.Split('+'));
            if (entry.Kind != SmokeScenarioKind.Nested) Assert.Same(entry, selected);
            Assert.All(entry.NightlyEnvironment, pair => Assert.DoesNotContain("_ONLY=", pair, StringComparison.Ordinal));
            foreach (string pair in environment.Where(pair => pair.Contains("{repo}", StringComparison.Ordinal)))
                Assert.True(File.Exists(pair[(pair.IndexOf('=') + 1)..].Replace("{repo}", repository)), entry.Id + ": " + pair);
            Assert.True(skip == null || skip.Length > 0, entry.Id);
        }
        // The selectors CI runs must stay in the registry run.
        foreach (string id in new[] { "first-run-setup", "preference-startup", "compact-diagnostics", "gif-playback", "gallery-error",
            "reader-media-input", "gallery-playback-features", "plugin-reselection", "normal", "reader-ux", "selection", "tray-host" })
            Assert.Null(SmokeScenarios.Invocation(Assert.Single(SmokeScenarios.All, entry => entry.Id == id)).Skip);
        // The plain groups suite needs the external native exchange; its restore run does not and stays in the sweep.
        Assert.NotNull(SmokeScenarios.Invocation(Assert.Single(SmokeScenarios.All, entry => entry.Id == "ursa-native-suite-groups")).Skip);
        Assert.Null(SmokeScenarios.Invocation(Assert.Single(SmokeScenarios.All, entry => entry.Id == "reader-groups-restore")).Skip);
    }

    // A selector named anywhere in the driver, its runner scripts or workflows but missing from the
    // registry is rejected at startup as unknown, so that check or invocation could never run.
    [Fact]
    public void EveryOnlySelectorNamedInTheSmokeProjectScriptsOrWorkflowsIsRegistered()
    {
        string repository = Repository();
        IEnumerable<string> files = SourceFiles(Path.Combine(repository, "tests/MeowChan.DesktopSmoke"), "*.cs")
            .Concat(SourceFiles(Path.Combine(repository, "scripts"), "*"))
            .Concat(SourceFiles(Path.Combine(repository, ".github/workflows"), "*.yml"));
        Dictionary<string, string> named = new(StringComparer.Ordinal);
        foreach (string file in files)
            foreach (Match match in Regex.Matches(File.ReadAllText(file), "MEOWCHAN_[A-Z0-9_]+_ONLY"))
                named.TryAdd(match.Value, Path.GetRelativePath(repository, file));
        Assert.True(named.Count >= 100, "The source scan found only " + named.Count + " selector names.");
        HashSet<string> known = SmokeSelectors.KnownNames.ToHashSet(StringComparer.Ordinal);
        Assert.Empty(named.Where(pair => !known.Contains(pair.Key)).Select(pair => pair.Key + " (" + pair.Value + ")"));
    }

    // Every entry must be able to start: a mode through its command-line flag, a Root/Branch through
    // its bound run, a nested selector through a read in its parent's checks.
    [Fact]
    public void EveryRegisteredScenarioHasAReachableEntryPoint()
    {
        string driver = string.Concat(SourceFiles(Path.Combine(Repository(), "tests/MeowChan.DesktopSmoke"), "*.cs")
            .Where(file => !file.EndsWith("SmokeScenarios.cs", StringComparison.Ordinal)
                && !file.EndsWith("SmokeSelectors.cs", StringComparison.Ordinal))
            .Select(File.ReadAllText));
        string program = File.ReadAllText(Path.Combine(Repository(), "tests/MeowChan.DesktopSmoke/Program.cs"));
        List<string> unreachable = [];
        foreach (SmokeScenario entry in SmokeScenarios.All)
        {
            bool reachable = entry.Kind switch
            {
                SmokeScenarioKind.Mode => entry.Selector.Length == 0
                    || program.Contains("args.Contains(\"" + entry.Selector + "\", StringComparer.Ordinal)", StringComparison.Ordinal),
                SmokeScenarioKind.Root or SmokeScenarioKind.Branch => RunsSource().Contains("        [\"" + entry.Id + "\"] = new(SmokeStage.", StringComparison.Ordinal),
                _ => driver.Contains("GetEnvironmentVariable(\"" + entry.Selector + "\")", StringComparison.Ordinal)
                    || entry.Group == "--reader-ux"
                        && program.Contains("SmokeScenarios.ReaderAlternative(Environment.GetEnvironmentVariable)", StringComparison.Ordinal)
                        && RunsSource().Contains("\"" + entry.Id + "\"", StringComparison.Ordinal)
            };
            if (!reachable) unreachable.Add(entry.Kind + " " + entry.Id + " (" + entry.Selector + ")");
        }
        Assert.Empty(unreachable);
    }

    private static IEnumerable<string> SourceFiles(string root, string pattern) =>
        Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories)
            .Where(file => !Path.GetRelativePath(root, file).Split(Path.DirectorySeparatorChar)
                .Any(part => part is "bin" or "obj" or "__pycache__"));

    private static string Repository() => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(RunsSourcePath())!, "../.."));

    private static string Binding(string id)
    {
        string source = RunsSource();
        string start = "        [\"" + id + "\"] = ";
        int from = source.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, "No run bound for " + id);
        from += start.Length;
        int to = source.IndexOf("\n        [\"", from, StringComparison.Ordinal);
        return source[from..(to < 0 ? source.Length : to)].Trim().TrimEnd(',');
    }

    private static string RunsSource() => File.ReadAllText(RunsSourcePath());

    private static string RunsSourcePath([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../MeowChan.DesktopSmoke/SmokeScenarios.Runs.cs"));

    private static KeyValuePair<string, string?>[] Variables(params (string Name, string Value)[] variables) =>
        variables.Select(variable => KeyValuePair.Create(variable.Name, (string?)variable.Value)).ToArray();
}

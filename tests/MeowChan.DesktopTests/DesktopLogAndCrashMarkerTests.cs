using System.Runtime.CompilerServices;
using System.Text.Json;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Testing;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DesktopLogAndCrashMarkerTests
{
    private const string Secret = "https://danbooru.donmai.us/posts?api_key=SECRET123&tags=cat";
    private static readonly string[] CrashKeys =
        ["crashLog.notice.title", "crashLog.notice.message", "crashLog.action.openFolder", "crashLog.retention.restartHint"];

    private static Func<string, string?> Env(params (string Name, string? Value)[] values) =>
        name => values.FirstOrDefault(v => v.Name == name).Value;

    [Theory]
    [InlineData(null, LogEventLevel.Information)]
    [InlineData("", LogEventLevel.Information)]
    [InlineData("debug", LogEventLevel.Debug)]
    [InlineData("DEBUG", LogEventLevel.Debug)]
    [InlineData(" Verbose ", LogEventLevel.Verbose)]
    [InlineData("info", LogEventLevel.Information)]
    [InlineData("warning", LogEventLevel.Warning)]
    [InlineData("warn", LogEventLevel.Warning)]
    [InlineData("error", LogEventLevel.Error)]
    [InlineData("fatal", LogEventLevel.Fatal)]
    [InlineData("invalid", LogEventLevel.Information)]
    public void TheLogLevelVariableIsParsedWithAnInformationFallback(string? value, LogEventLevel expected) =>
        Assert.Equal(expected, DesktopLog.ResolveMinimumLevel(Env((DesktopLog.LogLevelEnvironmentVariable, value))));

    [Fact]
    public void DebugLinesAreWrittenRedactedOnlyWhenTheLevelIsDebug()
    {
        string debugText = WriteOneDebugLine(LogEventLevel.Debug);
        Assert.Contains("debug-marker", debugText);
        Assert.DoesNotContain("SECRET123", debugText);
        Assert.DoesNotContain("debug-marker", WriteOneDebugLine(DesktopLog.ResolveMinimumLevel(Env())));
    }

    private static string WriteOneDebugLine(LogEventLevel level)
    {
        string root = TemporaryWorkspacePaths.CreateDirectory("meowchan-debug-log-");
        try
        {
            using (Logger log = DesktopLog.Configure(new LoggerConfiguration().MinimumLevel.Is(level), root).CreateLogger())
            {
                log.Debug("debug-marker {Url}", Secret);
                log.Information("info-marker");
            }
            return string.Concat(Directory.GetFiles(root, "meowchan-*.log").Select(File.ReadAllText));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void RetentionDefaultsClampAndFallBack()
    {
        DesktopLog.LogRetentionOptions defaults = DesktopLog.ResolveRetention(Env());
        Assert.Equal(8L * 1024 * 1024, defaults.FileSizeLimitBytes);
        Assert.Equal(10, defaults.RetainedFileCount);
        Assert.Equal(TimeSpan.FromDays(14), defaults.RetainedFileAge);

        DesktopLog.LogRetentionOptions low = DesktopLog.ResolveRetention(Env(
            (DesktopLog.FileSizeMiBEnvironmentVariable, "0"), (DesktopLog.RetainedFilesEnvironmentVariable, "-5"), (DesktopLog.RetainedDaysEnvironmentVariable, "0")));
        Assert.Equal(1L * 1024 * 1024, low.FileSizeLimitBytes);
        Assert.Equal(1, low.RetainedFileCount);
        Assert.Equal(TimeSpan.FromDays(1), low.RetainedFileAge);

        DesktopLog.LogRetentionOptions high = DesktopLog.ResolveRetention(Env(
            (DesktopLog.FileSizeMiBEnvironmentVariable, "9999"), (DesktopLog.RetainedFilesEnvironmentVariable, "9999"),
            (DesktopLog.RetainedDaysEnvironmentVariable, "99999999999999999999")));
        Assert.Equal(128L * 1024 * 1024, high.FileSizeLimitBytes);
        Assert.Equal(100, high.RetainedFileCount);
        Assert.Equal(TimeSpan.FromDays(365), high.RetainedFileAge);

        DesktopLog.LogRetentionOptions invalid = DesktopLog.ResolveRetention(Env(
            (DesktopLog.FileSizeMiBEnvironmentVariable, "abc"), (DesktopLog.RetainedFilesEnvironmentVariable, "1.5"), (DesktopLog.RetainedDaysEnvironmentVariable, " ")));
        Assert.Equal(defaults, invalid);

        DesktopLog.LogRetentionOptions valid = DesktopLog.ResolveRetention(Env(
            (DesktopLog.FileSizeMiBEnvironmentVariable, " 16 "), (DesktopLog.RetainedFilesEnvironmentVariable, "20"), (DesktopLog.RetainedDaysEnvironmentVariable, "30")));
        Assert.Equal(new DesktopLog.LogRetentionOptions(16L * 1024 * 1024, 20, TimeSpan.FromDays(30)), valid);
    }

    [Fact]
    public void TheRetainedFileCountLimitsTheRolledFiles()
    {
        string root = TemporaryWorkspacePaths.CreateDirectory("meowchan-retain-count-");
        try
        {
            using (Logger log = DesktopLog.Configure(new LoggerConfiguration(), root, fileSizeLimitBytes: 512, retainedFileCount: 3).CreateLogger())
                for (int index = 0; index < 400; index++) log.Information("Line {Index} {Padding}", index, new string('x', 100));
            string[] files = Directory.GetFiles(root, "meowchan-*.log");
            Assert.True(files.Length > 1, "The log did not roll over.");
            Assert.True(files.Length <= 3, $"{files.Length} log files were retained.");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void TheRetainedFileAgeRemovesOlderLogFiles()
    {
        string root = TemporaryWorkspacePaths.CreateDirectory("meowchan-retain-age-");
        try
        {
            string old = Path.Combine(root, "meowchan-" + DateTime.Now.AddDays(-5).ToString("yyyyMMdd") + ".log");
            File.WriteAllText(old, "old\n");
            using (Logger log = DesktopLog.Configure(new LoggerConfiguration(), root, retainedFileAge: TimeSpan.FromDays(1)).CreateLogger())
                log.Information("fresh");
            Assert.False(File.Exists(old));
            Assert.Single(Directory.GetFiles(root, "meowchan-*.log"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void FlushWritesTheLastInformationLineAndRepeatedFlushIsHarmless()
    {
        string root = TemporaryWorkspacePaths.CreateDirectory("meowchan-flush-");
        try
        {
            using (Logger log = DesktopLog.Configure(new LoggerConfiguration(), root, flushDelay: TimeSpan.FromSeconds(60)).CreateLogger())
            {
                log.Information("last-info-line");
                Assert.Empty(Directory.GetFiles(root, "meowchan-*.log"));
                DesktopLog.Flush();
                DesktopLog.Flush();
                string text = string.Concat(Directory.GetFiles(root, "meowchan-*.log").Select(File.ReadAllText));
                Assert.Contains("last-info-line", text);
                Assert.Equal(1, text.Split("last-info-line").Length - 1);
            }
            DesktopLog.Flush();
            string afterDispose = string.Concat(Directory.GetFiles(root, "meowchan-*.log").Select(File.ReadAllText));
            Assert.Equal(1, afterDispose.Split("last-info-line").Length - 1);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void TheCrashMarkerIsConsumedExactlyOnceAndHoldsNoSensitiveData()
    {
        string root = TemporaryWorkspacePaths.CreateDirectory("meowchan-crash-marker-");
        try
        {
            Assert.False(StartupCrashMarker.TryConsume(root));
            StartupCrashMarker.Write(root);
            string content = File.ReadAllText(Path.Combine(root, StartupCrashMarker.FileName));
            Assert.True(DateTime.TryParse(content, null, System.Globalization.DateTimeStyles.RoundtripKind, out _), content);
            Assert.DoesNotContain(root, content);
            Assert.True(StartupCrashMarker.TryConsume(root));
            Assert.False(StartupCrashMarker.TryConsume(root));
        }
        finally { Directory.Delete(root, recursive: true); }
        Assert.False(StartupCrashMarker.TryConsume(null));
        Assert.False(StartupCrashMarker.TryConsume("  "));
        StartupCrashMarker.Write(null);
        StartupCrashMarker.Write(Path.Combine(Path.GetTempPath(), "meowchan-does-not-exist-" + Guid.NewGuid().ToString("N")));
    }

    [Fact]
    public void TheProgramFilesRegisterTheExitFlushAndKeepTheExistingInvariants()
    {
        foreach (string file in new[] { "Program.cs", "Program.Development.cs" })
        {
            string source = ReadRepositorySource(file);
            Assert.Contains("DesktopLog.ResolveMinimumLevel()", source);
            Assert.Contains("AppDomain.CurrentDomain.ProcessExit += processExit;", source);
            Assert.Contains("AppDomain.CurrentDomain.ProcessExit -= processExit;", source);
            Assert.Contains("DesktopLog.Flush();", source);
        }
        string program = ReadRepositorySource("Program.cs");
        Assert.DoesNotContain("ShutdownExit.ProcessExitAllowed", program);
        Assert.Contains("UnhandledErrors.Install(failHard: false);", program);
        Assert.Matches(@"\.AfterSetup\(builder =>\s*\{\s*UnhandledErrors\.AttachDispatcher\(\);", program);
        Assert.Contains("UnhandledErrors.Install(failHard: true);", ReadRepositorySource("Program.Development.cs"));
        string errors = ReadRepositorySource("Desktop/UnhandledErrors.cs");
        Assert.Equal(2, errors.Split("StartupCrashMarker.Write(DesktopLog.Directory);").Length - 1);
    }

    [Fact]
    public void TheDiagnosticsLineNamesTheRestartAndCarriesNoPath()
    {
        DiagnosticEntry entry = Assert.Single(PlatformDiagnostics.Entries(), item => item.Key == PlatformDiagnostics.LogConfigurationKey);
        Assert.False(entry.IsProblem);
        Assert.DoesNotContain(Path.DirectorySeparatorChar.ToString(), entry.Summary);
    }

    [Theory]
    [MemberData(nameof(BundledLanguagePackCompletenessTests.BundledCodes), MemberType = typeof(BundledLanguagePackCompletenessTests))]
    public void EveryBundledPackTranslatesTheCrashLoggingKeys(string code)
    {
        using Stream? stream = Texts.OpenBundledPack(code);
        Assert.NotNull(stream);
        using JsonDocument pack = JsonDocument.Parse(stream);
        JsonElement strings = pack.RootElement.GetProperty("strings");
        foreach (string key in CrashKeys)
        {
            string value = strings.GetProperty(key).GetString()!;
            Assert.NotEqual(BuiltInCatalog.English[key], value);
            Assert.False(string.IsNullOrWhiteSpace(value));
        }
        string hint = strings.GetProperty("crashLog.retention.restartHint").GetString()!;
        for (int i = 0; i < 4; i++) Assert.Contains("{" + i + "}", hint);
    }

    [Fact]
    public void BothBuiltInCatalogsContainTheCrashLoggingKeys()
    {
        foreach (string key in CrashKeys)
        {
            Assert.True(BuiltInCatalog.English.ContainsKey(key));
            Assert.True(BuiltInCatalog.German.ContainsKey(key));
            Assert.NotEqual(BuiltInCatalog.English[key], BuiltInCatalog.German[key]);
        }
    }

    private static string ReadRepositorySource(string path, [CallerFilePath] string testPath = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(testPath)!, "..", "..", path)));
}

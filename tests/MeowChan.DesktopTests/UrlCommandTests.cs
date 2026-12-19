using System.Diagnostics;
using System.Text.Json;
using MeowChan.Desktop;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

public sealed class UrlCommandTests
{
    private static readonly UrlCommandLimits Limits = new(3, 1, 2000);

    [Theory]
    [InlineData("CHAN://example.org/a?x=+&y=%2F#p", "https://example.org/a?x=+&y=%2F#p", true)]
    [InlineData("chan:https://example.org/b/", "https://example.org/b/", true)]
    [InlineData("arch://https://example.org/ä", "https://example.org/ä", false)]
    [InlineData("arch:http://example.org", "http://example.org", false)]
    public void OwnerResolvesCustomActions(string link, string target, bool add)
    {
        Config config = new() { CustomBrowserSchemes = [new("chan", "add"), new("arch", "open")] };
        Assert.True(UrlCommandParser.TryParseLaunchLink(link, Limits, out _, out _));
        Assert.False(UrlCommandParser.TryParseLink(link, Limits, out _, out _));
        bool parsed = UrlCommandParser.TryParseLink(link, Limits, out var commands, out _, config);
        Assert.Equal(!OperatingSystem.IsMacOS(), parsed);
        if (!parsed) return;
        Assert.Equal(new UrlCommand(add ? UrlAction.Add : UrlAction.Open, target, true, add ? "chan" : "arch"), Assert.Single(commands));
    }

    [Theory]
    [InlineData("meow-open://example.org")]
    [InlineData("meow-add://example.org")]
    [InlineData("meowchan://example.org")]
    [InlineData("meowchan://add?url=https%3A%2F%2Fexample.org")]
    [InlineData("unknown://example.org")]
    public void OwnerRejectsDisabledAndUnknownNames(string link)
    {
        Config config = new() { EnableMeowChan = false, EnableMeowOpen = false, EnableMeowAdd = false };
        Assert.False(UrlCommandParser.TryParseLink(link, Limits, out var commands, out var error, config));
        Assert.Equal("browserLinksDisabled", error);
        Assert.Empty(commands);
        Assert.True(config.ResolveBrowserLink(new(UrlAction.Open, "https://example.org")));
    }

    [Fact]
    public void LinkKeepsOrderAndDecodesExactlyOneQueryLayer()
    {
        const string first = "https://example.org/a,b?x=a+b&y=%2B#post";
        const string second = "http://example.org/ä";
        Assert.True(UrlCommandParser.TryParseLink(
            $"MEOWCHAN://add?url={Uri.EscapeDataString(first)}&url={Uri.EscapeDataString(second)}",
            Limits, out UrlCommand[] commands, out string? error));
        Assert.Null(error);
        Assert.Equal([new(UrlAction.Add, first, FromScheme: true, Scheme: "meowchan"), new(UrlAction.Add, second, FromScheme: true, Scheme: "meowchan")], commands);
        Assert.All(commands, command => Assert.Null(UrlCommandParser.Validate(command.Url, Limits)));
        Assert.True(UrlCommandParser.TryParseLink("meowchan://open?url=https%3A%2F%2Fexample.org%2Fa+b",
            Limits, out commands, out _));
        Assert.Equal(new UrlCommand(UrlAction.Open, "https://example.org/a+b", FromScheme: true, Scheme: "meowchan"), Assert.Single(commands));
    }

    [Theory]
    [InlineData("meow-open://boards.4chan.org/gif/thread/31580773/handjob-thread", false,
        "https://boards.4chan.org/gif/thread/31580773/handjob-thread")]
    [InlineData("meow-add://boards.4chan.org/gif/thread/31580773/handjob-thread", true,
        "https://boards.4chan.org/gif/thread/31580773/handjob-thread")]
    [InlineData("meowchan://boards.4chan.org/gif/thread/31580773/handjob-thread", false,
        "https://boards.4chan.org/gif/thread/31580773/handjob-thread")]
    [InlineData("MEOW-ADD:https://example.org/ä?x=+&url=%2F#p", true, "https://example.org/ä?x=+&url=%2F#p")]
    [InlineData("meow-add://https://example.org/a,b#post", true, "https://example.org/a,b#post")]
    [InlineData("meow-open:http://example.org:8080/b/", false, "http://example.org:8080/b/")]
    [InlineData("meow-open://HTTP://example.org", false, "HTTP://example.org")]
    [InlineData("meow-open:https://example.org/b/", false, "https://example.org/b/")]
    [InlineData("meow-add://example.org:8443/b/", true, "https://example.org:8443/b/")]
    [InlineData("meow-add://[::1]:8080/b/", true, "https://[::1]:8080/b/")]
    [InlineData("meowchan://open.example.org:443/?url=a&url=b#c", false, "https://open.example.org:443/?url=a&url=b#c")]
    [InlineData("meow-open://example.org/猫%20a?to=https://other.org/&q=%2523#ä", false,
        "https://example.org/猫%20a?to=https://other.org/&q=%2523#ä")]
    public void ShortLinksKeepOneIntactTargetAndSchemeOrigin(string link, bool add, string expected)
    {
        Assert.True(UrlCommandParser.IsSchemeArgument(link));
        Assert.True(UrlCommandParser.TryParseLink(link, Limits, out UrlCommand[] commands, out string? error));
        Assert.Null(error);
        Assert.Equal(new UrlCommand(add ? UrlAction.Add : UrlAction.Open, expected, FromScheme: true, Scheme: link.Split(':')[0].ToLowerInvariant()), Assert.Single(commands));
    }

    [Theory]
    [InlineData("meow-add:")]
    [InlineData("meow-open://")]
    [InlineData("meow-add:///tmp/file")]
    [InlineData("meow-add:example.org/")]
    [InlineData("meow-open://?q=example.org")]
    [InlineData("meow-open://#example.org")]
    [InlineData("meow-add:https:///path")]
    [InlineData("meow-open://https://")]
    [InlineData("meow-open://https:/example.org")]
    [InlineData("meow-add:file:///tmp/file")]
    [InlineData("meow-open://file:///tmp/file")]
    [InlineData("meow-add://ftp://example.org/")]
    [InlineData("meow-add://javascript:alert(1)")]
    [InlineData("meow-open:data:text/plain,abc")]
    [InlineData("meow-open://C:/file")]
    [InlineData("meow-add://example.org\\file")]
    [InlineData("meow-add://example.org/raw space")]
    [InlineData("meow-add://example.org/\n")]
    [InlineData("meow-open://example.org/a#%0d")]
    [InlineData("meow-open://example.org/%FF")]
    [InlineData("meow-add://https://user:pass@example.org/")]
    [InlineData("meowchan://add/path.example")]
    [InlineData("meowchan://open#example.org")]
    [InlineData("meowchan://user@example.org/")]
    [InlineData("meowchan://file:///tmp/file")]
    [InlineData("meowchan-add://example.org/")]
    public void RejectsMalformedShortLinks(string link)
    {
        Assert.False(UrlCommandParser.TryParseLink(link, Limits, out UrlCommand[] commands, out string? error));
        Assert.Empty(commands);
        Assert.Equal("invalidLink", error);
    }

    [Fact]
    public void ShortLinkByteLimitIncludesImplicitHttpsAndUtf8()
    {
        string link = "meow-add://example.org/" + new string('ä', (Limits.UrlBytes - "https://example.org/".Length) / 2);
        Assert.True(UrlCommandParser.TryParseLink(link, Limits, out _, out _));
        Assert.False(UrlCommandParser.TryParseLink(link + "a", Limits, out _, out string? error));
        Assert.Equal("urlTooLong", error);
    }

    [Theory]
    [InlineData("javascript:alert(0)")]
    [InlineData("file:///tmp/one")]
    [InlineData("data:text/plain,abc")]
    [InlineData("https://example.org/a\n")]
    [InlineData("https://example.org/%0A")]
    [InlineData("https://example.org/%C2%85")]
    [InlineData("https://example.org/%E2%80%AE")]
    [InlineData("https://example.org/%E2%80%A8")]
    [InlineData("https://@example.org")]
    [InlineData("https:///example.org")]
    [InlineData("https://example.org/%FF")]
    [InlineData("https://example.org/%G0")]
    [InlineData("https://name:secret@example.org")]
    [InlineData("https://example.org\\path")]
    [InlineData(" https://example.org")]
    public void RejectsUnsafeTargets(string value) =>
        Assert.Equal(UrlResult.InvalidUrl, UrlCommandParser.Validate(value, Limits));

    [Theory]
    [InlineData("meowchan://unknown?url=https%3A%2F%2Fexample.org")]
    [InlineData("meowchan://add/path?url=https%3A%2F%2Fexample.org")]
    [InlineData("meowchan://add?x=1&url=https%3A%2F%2Fexample.org")]
    [InlineData("meowchan://open?url=%Q2")]
    [InlineData("meowchan://open?url=%C0%AF")]
    [InlineData("meowchan://open?url=%0d")]
    [InlineData("meowchan://open?url=http://example.org#fragment")]
    [InlineData("meowchan://open?url=http://example.org&")]
    public void RejectsMalformedLinkEnvelope(string link)
    {
        Assert.False(UrlCommandParser.TryParseLink(link, Limits, out UrlCommand[] commands, out string? error));
        Assert.Empty(commands);
        Assert.Equal("invalidLink", error);
    }

    [Fact]
    public void EnforcesCountAndUtf8ByteLimit()
    {
        const string prefix = "https://example.org/";
        Assert.Null(UrlCommandParser.Validate(prefix + new string('a', Limits.UrlBytes - prefix.Length), Limits));
        Assert.Equal(UrlResult.UrlTooLong, UrlCommandParser.Validate(prefix + new string('ä', Limits.UrlBytes / 2), Limits));
        Assert.False(UrlCommandParser.TryParseLink("meowchan://add?url=a&url=b&url=c&url=d", Limits, out _, out string? error));
        Assert.Equal("tooManyUrls", error);
        Assert.False(UrlCommandParser.TryParseLink("meowchan://add?url=" + new string('a', 3073), Limits, out _, out error));
        Assert.Equal("urlTooLong", error);
    }

    [Fact]
    public async Task LegacyAndVersionedRequestsUseTheRightProfileAndReportEachPosition()
    {
        using var root = new TempDirectory();
        string first = Directory.CreateDirectory(Path.Combine(root.Path, "first")).FullName;
        string second = Directory.CreateDirectory(Path.Combine(root.Path, "second")).FullName;
        int activations = 0;
        var seen = new List<UrlCommand>();
        using ProfileActivation firstServer = ProfileActivation.TryListen(first,
            _ => Task.FromResult(Interlocked.Increment(ref activations) == 1), () => Limits, (commands, _) =>
            {
                seen.AddRange(commands);
                return Task.FromResult(commands.Length == 0 ? new[] { UrlResult.Ready }
                    : new[] { UrlResult.Added, UrlResult.Unsupported });
            })!;
        using ProfileActivation secondServer = ProfileActivation.TryListen(second, _ => Task.FromResult(true),
            () => Limits, (commands, _) => Task.FromResult(ProfileActivation.Repeat(UrlResult.Opened, commands.Length)))!;
        Assert.NotNull(firstServer);
        Assert.NotNull(secondServer);
        if (!OperatingSystem.IsWindows())
        {
            string firstPath = ProfileActivation.SocketPath(first);
            Assert.NotEqual(firstPath, ProfileActivation.SocketPath(second));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(firstPath));
        }

        Assert.True(await ProfileActivation.TryActivateAsync(first));
        Assert.Equal(1, activations);
        const string board = "https://example.org/board/";
        const string unsupported = "https://example.com/file";
        UrlCommand[] mixed = [new(UrlAction.Add, board), new(UrlAction.Add, "file:///tmp/f"), new(UrlAction.Open, unsupported)];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Assert.Equal([UrlResult.Added, UrlResult.InvalidUrl, UrlResult.Unsupported],
            await ProfileActivation.ForwardAsync(first, mixed, Limits, Stopwatch.GetTimestamp(), timeout.Token));
        Assert.Equal([mixed[0], mixed[2]], seen);
        Assert.Equal([UrlResult.Opened],
            await ProfileActivation.ForwardAsync(second, [mixed[2]], Limits, Stopwatch.GetTimestamp(), timeout.Token));
        Assert.Equal([UrlResult.Ready], await ProfileActivation.ForwardAsync(first, [], Limits, Stopwatch.GetTimestamp(), timeout.Token));
    }

    [Fact]
    public async Task ReceiverEnforcesItsOwnLimitsAndRejectsLegacyOnlyPeers()
    {
        using var root = new TempDirectory();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "current")).FullName;
        string old = Directory.CreateDirectory(Path.Combine(root.Path, "old")).FullName;
        int dispatched = 0;
        using ProfileActivation server = ProfileActivation.TryListen(profile, _ => Task.FromResult(true), () => Limits, (_, _) =>
        {
            Interlocked.Increment(ref dispatched);
            return Task.FromResult(new[] { UrlResult.Added });
        })!;
        using ProfileActivation legacy = ProfileActivation.TryListen(old, _ => Task.FromResult(true))!;
        Assert.NotNull(server);
        Assert.NotNull(legacy);

        UrlCommand command = new(UrlAction.Add, "https://example.org/");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Assert.Equal([UrlResult.TooManyUrls, UrlResult.TooManyUrls, UrlResult.TooManyUrls, UrlResult.TooManyUrls],
            await ProfileActivation.ForwardAsync(profile, [command, command, command, command], Limits with { Count = 5 },
                Stopwatch.GetTimestamp(), timeout.Token));
        Assert.Equal([UrlResult.UrlTooLong], await ProfileActivation.ForwardAsync(profile,
            [command with { Url = command.Url + new string('a', 1024) }], Limits with { LengthKiB = 2 },
            Stopwatch.GetTimestamp(), timeout.Token));
        Assert.Equal([UrlResult.Unavailable],
            await ProfileActivation.ForwardAsync(old, [command], Limits, Stopwatch.GetTimestamp(), timeout.Token));
        Assert.Equal(0, Volatile.Read(ref dispatched));
    }

    [Fact]
    public async Task ProtocolKeepsServingAfterAnUnsupportedVersionOrATimeout()
    {
        using var root = new TempDirectory();
        string profile = ProfileDirectoryIdentity.ResolvePhysicalDirectory(root.Path).Path;
        var slow = new TaskCompletionSource<UrlResult[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        UrlCommandLimits bounded = Limits with { TimeoutMilliseconds = 500 };
        using ProfileActivation server = ProfileActivation.TryListen(profile, _ => Task.FromResult(true), () => bounded,
            (_, _) => slow.Task)!;
        Assert.NotNull(server);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        UrlCommand command = new(UrlAction.Add, "https://example.org/");
        Assert.Equal([UrlResult.OutcomeUnknown], await ProfileActivation.ForwardAsync(profile, [command], Limits,
            Stopwatch.GetTimestamp(), timeout.Token));
        slow.SetResult([UrlResult.Added]);

        using var request = new MemoryStream(new byte[] { 200, 1, 1, 4, 0, 0, 0, 0, 0 });
        Assert.Null(await UrlCommandProtocol.ReadRequestAsync(request, timeout.Token));
        Assert.True(await ProfileActivation.TryActivateAsync(profile));
    }

    [Fact]
    public void LimitsAreRepairedClonedCopiedAndExported()
    {
        using var directory = new TempDirectory();
        string profile = ProfileDirectoryIdentity.ResolvePhysicalDirectory(directory.Path).Path;
        Assert.Equal(new UrlCommandLimits(32, 4, 15000), Config.ReadProfileUrlLimits(profile));
        File.WriteAllText(Path.Combine(profile, "settings.json"),
            """{"ProfileUrlCount":-1,"ProfileUrlLengthKiB":500,"ProfileUrlTimeoutMilliseconds":1234}""");
        UrlCommandLimits expected = new(1, 16, 1234);
        Assert.Equal(expected, Config.ReadProfileUrlLimits(profile));
        Config config = Config.LoadConfig(profile);
        Assert.Equal(expected, config.GetProfileUrlLimits());
        Assert.Equal(expected, config.Clone().GetProfileUrlLimits());
        Config copy = new();
        copy.CopyFrom(config);
        Assert.Equal(expected, copy.GetProfileUrlLimits());
        Assert.Equal(expected, SettingsTransfer.Export(config).Deserialize(ConfigJsonContext.Default.Config)!.GetProfileUrlLimits());
    }
}

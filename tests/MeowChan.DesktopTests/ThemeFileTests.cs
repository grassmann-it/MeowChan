using System.Text;
using System.Text.Json;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

public sealed class ThemeFileTests
{
    private const string EmptyDark = """{"format":"meowchan-theme","version":1,"name":"Ocean","base":"Dark","seeds":{}}""";

    [Theory]
    [InlineData("Light", true)]
    [InlineData("Dark", false)]
    public async Task RoundTripKeepsOneBaseAndNormalizedColorsWithoutExportingTheLocalId(string variant, bool light)
    {
        string json = $$$"""
            {"format":"meowchan-theme","version":1,"name":"  海 am Meer  ","base":"{{{variant}}}",
             "seeds":{"Workspace.Panel":"#fF17334d","Workspace.Accent":"#5aaeff"}}
            """;
        ThemeFileData imported = await ReadAsync("\uFEFF" + json);
        Assert.Equal("海 am Meer", imported.Name);
        Assert.Equal(light ? ThemeTokenTheme.Light : ThemeTokenTheme.Dark, imported.BaseTheme);
        Assert.Empty(light ? imported.Overrides.Dark : imported.Overrides.Light);
        Assert.Equal("#17334D", imported.Overrides.For(imported.BaseTheme)["Workspace.Panel"]);
        Assert.Equal("#5AAEFF", imported.Overrides.For(imported.BaseTheme)["Workspace.Accent"]);

        Assert.Equal(UserThemeError.None, UserThemeLibrary.Empty.TryAdd(imported.Name, imported.BaseTheme,
            imported.Overrides, out _, out UserTheme? theme));
        Assert.NotNull(theme);
        byte[] bytes = ThemeFile.Serialize(theme);
        using JsonDocument document = JsonDocument.Parse(bytes);
        Assert.Equal(new[] { "format", "version", "name", "base", "seeds" },
            document.RootElement.EnumerateObject().Select(field => field.Name));
        Assert.Equal(new[] { "Workspace.Accent", "Workspace.Panel" },
            document.RootElement.GetProperty("seeds").EnumerateObject().Select(seed => seed.Name));

        using var stream = new MemoryStream(bytes, writable: false);
        Assert.Equal(imported, await ThemeFile.ReadAsync(stream));
    }

    [Theory]
    [InlineData("\"meowchan-theme\"", "\"something-else\"")]
    [InlineData("\"version\":1", "\"version\":\"1\"")]
    [InlineData("\"base\":\"Dark\"", "\"base\":\"dark\"")]
    [InlineData("\"base\":\"Dark\"", "\"base\":\"System\"")]
    [InlineData("\"name\":\"Ocean\",", "")]
    [InlineData("\"Ocean\"", "\"  \"")]
    [InlineData("\"Ocean\"", "\"ocean\\nview\"")]
    [InlineData("\"Ocean\"", "\"\\uD800\"")]
    [InlineData("\"name\":\"Ocean\"", "\"name\":\"Ocean\",\"\\u006eame\":\"Other\"")]
    [InlineData("\"name\":\"Ocean\"", "\"name\":\"Ocean\",\"id\":\"from another profile\"")]
    [InlineData("\"name\":\"Ocean\"", "\"name\":\"Ocean\",\"styles\":\"other.axaml\"")]
    [InlineData("\"seeds\":{}", "\"seeds\":null")]
    [InlineData("{}", "{\"Workspace.Accent\":\"#4455ff\",\"Workspace.Accent\":\"#ff3344\"}")]
    [InlineData("{}", "{\"Workspace.Accent\":\"#805AAEFF\"}")]
    [InlineData("{}", "{\"Workspace.Accent\":42}")]
    [InlineData("{}", "{\"Workspace.Accent\":\"url(https://example.invalid/a)\"}")]
    [InlineData("{}", "{\"Workspace.Shadow.Overlay\":\"#5AAEFF\"}")]
    [InlineData("{}", "{\"ButtonSolidPrimaryPressedBackground\":\"#5AAEFF\"}")]
    [InlineData("{}", "{\"include\":\"../../other.theme.json\"}")]
    [InlineData("{}", "{\"Workspace.Accent\":\"#5AAEFF\",}")]
    public async Task InvalidInputRefusesTheWholeFile(string oldText, string newText)
    {
        ThemeFileException failure = await Assert.ThrowsAsync<ThemeFileException>(() =>
            ReadAsync(EmptyDark.Replace(oldText, newText, StringComparison.Ordinal)));
        Assert.Equal(ThemeFileError.Invalid, failure.Reason);
    }

    [Fact]
    public async Task LaterVersionGetsItsOwnFailureReason()
    {
        ThemeFileException failure = await Assert.ThrowsAsync<ThemeFileException>(() =>
            ReadAsync(EmptyDark.Replace("\"version\":1", "\"version\":3,\"palette\":[]", StringComparison.Ordinal)));
        Assert.Equal(ThemeFileError.UnsupportedVersion, failure.Reason);
    }

    [Fact]
    public async Task SizeLimitWorksWithShortReadsFromANonSeekableStream()
    {
        byte[] bytesAtLimit = Encoding.UTF8.GetBytes(EmptyDark.PadRight(ThemeFile.MaximumBytes));
        using var exact = new ChunkedStream(bytesAtLimit);
        Assert.Equal("Ocean", (await ThemeFile.ReadAsync(exact)).Name);

        byte[] oversized = Encoding.UTF8.GetBytes(EmptyDark.PadRight(ThemeFile.MaximumBytes + 100));
        using var extra = new ChunkedStream(oversized);
        ThemeFileException failure = await Assert.ThrowsAsync<ThemeFileException>(() => ThemeFile.ReadAsync(extra));
        Assert.Equal(ThemeFileError.TooLarge, failure.Reason);
        Assert.Equal(ThemeFile.MaximumBytes + 1, extra.BytesRead);
    }

    private static async Task<ThemeFileData> ReadAsync(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json), writable: false);
        return await ThemeFile.ReadAsync(stream);
    }

    private sealed class ChunkedStream(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        internal int BytesRead { get; private set; }
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = await base.ReadAsync(buffer[..Math.Min(buffer.Length, 217)], cancellationToken);
            BytesRead += read;
            return read;
        }
    }
}

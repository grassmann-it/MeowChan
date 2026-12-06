using System.Runtime.CompilerServices;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

/// <summary>The in-thread find history ring and its setting <c>ReaderFindHistoryLimit</c> (default 12, minimum 0, maximum 50).</summary>
public sealed class ReaderFindHistoryTests
{
    [Fact]
    public void LimitDefaultMinimumAndMaximumAreTheSpecifiedBounds()
    {
        Assert.Equal(12, ReaderFindHistory.DefaultLimit);
        Assert.Equal(0, ReaderFindHistory.MinimumLimit);
        Assert.Equal(50, ReaderFindHistory.MaximumLimit);
        Assert.Equal(12, new Config().ReaderFindHistoryLimit);
        Assert.Equal(12, Config.ReaderFindHistoryLimitDefault);
        Assert.Equal(0, Config.ReaderFindHistoryLimitMinimum);
        Assert.Equal(50, Config.ReaderFindHistoryLimitMaximum);
        Assert.Equal(12, new ReaderFindHistory().Limit);
    }

    [Theory]
    [InlineData(-5, 0)]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(50, 50)]
    [InlineData(51, 50)]
    public void TheLimitIsClamped(int requested, int expected)
    {
        Assert.Equal(expected, new ReaderFindHistory(requested).Limit);
        ReaderFindHistory history = new() { Limit = requested };
        Assert.Equal(expected, history.Limit);
    }

    [Fact]
    public void NewestFirstWithRepeatsMovedToTheFrontAndTheOldestDroppedAtTheLimit()
    {
        ReaderFindHistory history = new(3);
        foreach (string query in new[] { "a", "b", "c", "a", "d" }) Assert.True(history.Add(query));
        Assert.Equal(new[] { "d", "a", "c" }, history.Items);
    }

    [Fact]
    public void QueriesAreStoredExactlyAndOnlyValidOnesAreKept()
    {
        ReaderFindHistory history = new();
        Assert.True(history.Add(" padded "));
        Assert.True(history.Add("Case"));
        Assert.True(history.Add("case")); // ordinal: a different query
        Assert.False(history.Add(""));
        Assert.False(history.Add("   "));
        Assert.False(history.Add(null));
        Assert.False(history.Add("a\0b"));
        Assert.False(history.Add(new string('x', 513)));
        Assert.True(history.Add(new string('x', 512)));
        Assert.Equal(new[] { new string('x', 512), "case", "Case", " padded " }, history.Items);
    }

    [Fact]
    public void ZeroTurnsTheHistoryOffAndLoweringOnlyTrims()
    {
        ReaderFindHistory history = new(5);
        foreach (string query in new[] { "1", "2", "3", "4" }) history.Add(query);
        history.Limit = 2;
        Assert.Equal(new[] { "4", "3" }, history.Items);
        history.Limit = 5; // raising never brings entries back
        Assert.Equal(new[] { "4", "3" }, history.Items);
        history.Limit = 0;
        Assert.Empty(history.Items);
        Assert.False(history.Add("new"));
        Assert.Empty(history.Items);
        history.Limit = 3;
        Assert.True(history.Add("again"));
        history.Clear();
        Assert.Empty(history.Items);
    }

    [Fact]
    public void TheMaximumHoldsFiftyEntries()
    {
        ReaderFindHistory history = new(50);
        for (int i = 0; i < 80; i++) history.Add("q" + i);
        Assert.Equal(50, history.Items.Count);
        Assert.Equal("q79", history.Items[0]);
        Assert.Equal("q30", history.Items[^1]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(12)]
    [InlineData(50)]
    public void CloneBothCopyPathsAndPersistenceKeepTheLimit(int limit)
    {
        using TempDirectory directory = new();
        Config source = new() { ReaderFindHistoryLimit = limit, DownloadPath = Path.Combine(directory.Path, "media") };
        Config cloned = source.Clone();
        Config copied = new(); copied.CopyFrom(cloned);
        Config settings = new(); settings.CopySettingsFieldsFrom(cloned);
        Assert.Equal(limit, cloned.ReaderFindHistoryLimit);
        Assert.Equal(limit, copied.ReaderFindHistoryLimit);
        Assert.Equal(limit, settings.ReaderFindHistoryLimit);
        copied.SaveConfig(directory.Path);
        Assert.Equal(limit, Config.LoadConfig(directory.Path).ReaderFindHistoryLimit);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(51)]
    public void EditedCandidatesAreRejectedInsteadOfSilentlyClamped(int limit)
    {
        Config candidate = new() { ReaderFindHistoryLimit = limit };
        var error = Assert.Throws<ArgumentOutOfRangeException>(candidate.Validate);
        Assert.Equal(nameof(Config.ReaderFindHistoryLimit), error.ParamName);
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config().CopyFrom(candidate));
    }

    [Theory]
    [InlineData(-4, 0)]
    [InlineData(0, 0)]
    [InlineData(50, 50)]
    [InlineData(500, 50)]
    public void LoadClampsOnlyTheStoredInteger(int stored, int expected)
    {
        using TempDirectory directory = new();
        File.WriteAllText(Path.Combine(directory.Path, "settings.json"), "{\"ReaderFindHistoryLimit\":" + stored + ",\"RecheckTimer\":120}");
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Equal(expected, loaded.ReaderFindHistoryLimit);
        Assert.Equal(120, loaded.RecheckTimer);
    }

    [Fact]
    public void ASettingsRowAndItsResetCoverTheLimit()
    {
        string markup = Source("Desktop/Views/Settings/SettingsEditor.axaml");
        Assert.Contains("x:Name=\"ReaderFindHistoryLimitInput\"", markup);
        Assert.Contains("{Binding ReaderFindHistoryLimitMinimum}", markup);
        Assert.Contains("{Binding ReaderFindHistoryLimitMaximum}", markup);
        Assert.Contains("ReaderFindHistoryLimit = defaults.ReaderFindHistoryLimit;", Source("Desktop/Views/Settings/SettingsEditor.Reset.cs"));
        Assert.Contains("ReaderFindHistoryLimitInput", Source("Desktop/Views/Settings/SettingsEditor.RowMenu.cs"));
        Assert.Contains("candidate.ReaderFindHistoryLimit = GetInteger", Source("Desktop/Views/Settings/SettingsEditor.ReaderFind.cs"));
        Assert.Contains("ReaderFindHistoryLimit = source.ReaderFindHistoryLimit", Source("Desktop/Settings/SettingsTransfer.cs"));
        Assert.Contains("reader.ReaderFindHistoryLimitPreference = config.ReaderFindHistoryLimit;", Source("Desktop/ReaderSettingsPreferences.cs"));
    }

    private static string Source(string relative, [CallerFilePath] string path = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../..", relative)));
}

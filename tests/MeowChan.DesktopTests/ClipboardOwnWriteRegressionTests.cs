using MeowChan.Admission;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

public sealed class ClipboardOwnWriteRegressionTests
{
    private const string Host = "clipboard-own-write.invalid";
    private const string External = "https://" + Host + "/b/thread/101";

    [Fact]
    public async Task CopyBeyondUrlLimitIsSilentUntilTheClipboardChanges()
    {
        ClipboardUrlMonitor monitor = new();
        monitor.SetEnabled(true, baselineOnly: true);
        string copied = string.Join('\n', Enumerable.Range(1, ClipboardUrlMonitor.MaximumUrls + 1)
            .Select(index => $"https://{Host}/b/thread/{index}"));
        List<string> classified = new();
        Task Poll(string text, string[] hosts) => monitor.PollAsync(() => true, () => Task.FromResult<string?>(text), hosts, url =>
        {
            classified.Add(url);
            return Task.FromResult<BoardAdmissionTarget?>(new(url, false, url != External));
        });

        await monitor.WriteOwnTextAsync(copied, _ => Task.CompletedTask);
        await Poll(copied, [Host]);
        await Poll(copied, [Host, "another.invalid"]);
        Assert.Empty(classified);
        Assert.Empty(monitor.Pending);
        Assert.Equal(ClipboardNotice.None, monitor.Notice);

        await Poll(External, [Host, "another.invalid"]);
        Assert.Equal(External, Assert.Single(monitor.Pending));

        // Copying the same text externally after observing different content is ordinary input.
        await Poll(copied, [Host, "another.invalid"]);
        Assert.Empty(monitor.Pending);
        Assert.Equal(ClipboardUrlMonitor.MaximumUrls + 1, classified.Count);
        Assert.Equal(ClipboardNotice.UrlsCut, monitor.Notice);
    }

    [Fact]
    public async Task OwnCopyOverTheByteLimitIsSilentAndAnExternalCopyOfEqualLengthIsStillOversized()
    {
        ClipboardUrlMonitor monitor = new();
        int limit = ClipboardUrlMonitor.MinimumTextLimitKiB * 1024;
        monitor.Configure(ClipboardUrlMonitor.MaximumUrls, limit);
        monitor.SetEnabled(true);
        string copied = External + "?tag=" + new string('é', limit / 2);
        string external = copied[..^1] + "ü";
        int classifications = 0;
        Task Poll(string text) => monitor.PollAsync(() => true, () => Task.FromResult<string?>(text), [Host], url =>
        {
            classifications++;
            return Accept(url);
        });

        await monitor.WriteOwnTextAsync(copied, _ => Task.CompletedTask);
        await Poll(copied);
        await Poll(copied);
        Assert.Equal(ClipboardNotice.None, monitor.Notice);
        Assert.Empty(monitor.Pending);

        await Poll(external);
        Assert.Equal(ClipboardNotice.TextTooLong, monitor.Notice);
        Assert.Equal(0, classifications);
        await Poll(External);
        Assert.Equal(External, Assert.Single(monitor.Pending));
        Assert.Equal(1, classifications);
        await Poll(copied);
        Assert.Equal(ClipboardNotice.TextTooLong, monitor.Notice);
    }

    [Fact]
    public async Task SuccessfulWriteInvalidatesTheOutstandingReadAndBlocksPollingUntilCompletion()
    {
        ClipboardUrlMonitor monitor = new();
        monitor.SetEnabled(true);
        const string copied = "https://" + Host + "/b/thread/102";
        TaskCompletionSource<string?> reading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource writing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task read = monitor.PollAsync(() => true, () => reading.Task, [Host], Accept);
        Task write = monitor.WriteOwnTextAsync(copied, _ => writing.Task);

        reading.SetResult(External);
        await read;
        Assert.Empty(monitor.Pending);

        int readsDuringWrite = 0;
        await monitor.PollAsync(() => true, () =>
        {
            readsDuringWrite++;
            return Task.FromResult<string?>(copied);
        }, [Host], Accept);
        Assert.Equal(0, readsDuringWrite);

        writing.SetResult();
        await write;
        await monitor.PollAsync(() => true, () => Task.FromResult<string?>(copied), [Host], Accept);
        Assert.Empty(monitor.Pending);
        await monitor.PollAsync(() => true, () => Task.FromResult<string?>(External), [Host], Accept);
        Assert.Equal(External, Assert.Single(monitor.Pending));
    }

    [Fact]
    public async Task ExternalCopyBeforeTheFirstPollIsOfferedEvenWithAnUnfinishedStartupBaseline()
    {
        ClipboardUrlMonitor monitor = new();
        monitor.SetEnabled(true, baselineOnly: true);
        const string copied = "https://" + Host + "/b/thread/102";

        await monitor.WriteOwnTextAsync(copied, _ => Task.CompletedTask);
        await monitor.PollAsync(() => true, () => Task.FromResult<string?>(External), [Host], Accept);
        Assert.Equal(External, Assert.Single(monitor.Pending));
    }

    [Fact]
    public async Task FailedWriteDoesNotSuppressAnExternalCopyOfTheAttemptedText()
    {
        ClipboardUrlMonitor monitor = new();
        monitor.SetEnabled(true);

        await Assert.ThrowsAsync<IOException>(() => monitor.WriteOwnTextAsync(External,
            _ => Task.FromException(new IOException("Synthetic clipboard failure"))));
        await monitor.PollAsync(() => true, () => Task.FromResult<string?>(External), [Host], Accept);
        Assert.Equal(External, Assert.Single(monitor.Pending));
    }

    private static Task<BoardAdmissionTarget?> Accept(string url) =>
        Task.FromResult<BoardAdmissionTarget?>(new(url, false, false));
}

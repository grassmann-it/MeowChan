using System.Diagnostics;
using MeowChan.Testing;
using System.Collections.Concurrent;
using System.Net;
using System.Text.RegularExpressions;
using MeowChan.Boards.Base;
using MeowChan.Downloader;
using MeowChan.Interfaces;

namespace MeowChan.Tests;

internal sealed class TempDirectory : IDisposable
{
    public string Path { get; } = TemporaryWorkspacePaths.CreateDirectory("meowchan-tests-");
    public void Dispose() => TestDirectoryCleanup.Delete(Path);
}

internal static class TestFileSnapshot
{
    // The test takes snapshots at quiescent points, including while SQLite owns a write handle.
    internal static byte[] Read(string path)
    {
        using FileStream source = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using MemoryStream bytes = new();
        source.CopyTo(bytes);
        return bytes.ToArray();
    }

    internal static async Task<byte[]> ReadAsync(string path)
    {
        await using FileStream source = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, useAsync: true);
        using MemoryStream bytes = new();
        await source.CopyToAsync(bytes);
        return bytes.ToArray();
    }
}

internal static class TestDirectoryCleanup
{
    public static void Delete(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.Delete(path, recursive: true);
            return;
        }

        // Windows can release SQLite/native file handles just after the owning async
        // disposable completed. Keep fixture cleanup deterministic without hiding a
        // genuinely leaked handle.
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (DirectoryNotFoundException)
            {
                return;
            }
            catch (IOException) when (attempt < 19)
            {
                Thread.Sleep(50);
            }
            catch (UnauthorizedAccessException) when (attempt < 19)
            {
                Thread.Sleep(50);
            }
        }
    }
}

public sealed class NonWindowsDirectoryRenameFactAttribute : FactAttribute
{
    public NonWindowsDirectoryRenameFactAttribute()
    {
        if (OperatingSystem.IsWindows())
            Skip = "The test moves a directory containing an intentionally FileShare.None handle; Windows rejects that rename.";
    }
}

public sealed class NonWindowsDirectoryRenameTheoryAttribute : TheoryAttribute
{
    public NonWindowsDirectoryRenameTheoryAttribute()
    {
        if (OperatingSystem.IsWindows())
            Skip = "The test moves a directory containing an intentionally FileShare.None handle; Windows rejects that rename.";
    }
}

internal static class TestWait
{
    internal static void AssertUnchangedDatabasePages(byte[] before, byte[] after)
    {
        // Switching SQLite into WAL and back advances the change counter and version-valid-for value.
        Assert.Equal(before[..24], after[..24]);
        Assert.Equal(before[28..92], after[28..92]);
        Assert.Equal(before[96..], after[96..]);
    }

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public static async Task UntilAsync(Func<bool> condition, string description = "Expected asynchronous state was not reached.")
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        while (!condition() && elapsed.Elapsed < Timeout)
            await Task.Delay(5);
        Assert.True(condition(), description);
    }
}

internal sealed class AsyncStepGate
{
    private readonly System.Threading.Channels.Channel<bool> _steps = System.Threading.Channels.Channel.CreateUnbounded<bool>();
    private int _waits;
    public int Waits => Volatile.Read(ref _waits);
    public void Advance() => _steps.Writer.TryWrite(true);
    public async Task WaitAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _waits);
        cancellationToken.ThrowIfCancellationRequested();
        await _steps.Reader.ReadAsync(cancellationToken);
    }
}

internal sealed class DelegateHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> response) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => response(request, cancellationToken);
}

internal sealed class StubImageBoard : IImageBoard, IDisposable
{
    private readonly HttpClient _client;
    public StubImageBoard() : this((_, _) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) })) { }

    // Explicit transports are owned by the caller; a delegate creates an owned transport instead.
    public StubImageBoard(HttpMessageHandler handler, string name = "stub")
    {
        Name = name;
        Board = new ProbeBoard(this);
        _client = new HttpClient(handler, disposeHandler: false);
    }

    internal StubImageBoard(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> response)
    {
        Board = new ProbeBoard(this);
        _client = CreateClient(response);
    }

    internal static HttpClient CreateClient(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> response)
    {
        DelegateHandler? handler = null;
        try
        {
            handler = new DelegateHandler(response);
            HttpClient client = new(handler);
            handler = null; // The client now owns the handler.
            return client;
        }
        finally { handler?.Dispose(); }
    }

    public string Name { get; } = "stub";
    public string NiceName => "Synthetic provider";
    public Uri BaseUri => new("https://stub.test/");
    public ProbeBoard Board { get; }
    public Func<Uri, IThread>? ThreadFactory { get; set; }
    public Func<Uri, IBoard>? BoardFactory { get; set; }
    public bool CanHandle(Uri uri) => uri.Scheme == "https" && uri.Host == BaseUri.Host;
    public bool IsThreadUri(Uri uri) => Regex.IsMatch(uri.AbsolutePath, @"^/\w+/thread/\d+(?:/.*)?$");
    public bool IsBoardUri(Uri uri) => Regex.IsMatch(uri.AbsolutePath, @"^/\w+/(?:catalog(?:\.html)?)?$");
    public IBoard GetBoard(Uri uri) => BoardFactory?.Invoke(uri) ?? Board;
    public IThread GetThread(Uri uri) => ThreadFactory?.Invoke(uri) ?? new ProbeThread(Board, uri);
    public HttpClient GetHttpClient() => _client;
    public void Dispose() => _client.Dispose();
}

internal class ProbeThread : BaseThread
{
    private int _checks;
    private int _active;
    private int _maximumActive;
    public ProbeThread(IBoard board, Uri uri)
    {
        Board = board;
        ThreadId = Regex.Match(uri.AbsolutePath, @"/thread/(\d+)").Groups[1].Value;
        ThreadUri = new Uri($"{board.ImageBoard.BaseUri.GetLeftPart(UriPartial.Authority)}/{board.BoardCode}/thread/{ThreadId}");
    }
    public override IBoard Board { get; }
    public override string ThreadId { get; }
    public override string NiceName => ThreadId;
    public override Uri ThreadUri { get; }
    public AsyncStepGate Clock { get; } = new();
    public ConcurrentQueue<TimeSpan> RequestedIntervals { get; } = new();
    public Func<Task>? OnCheck { get; set; }
    public Func<CancellationToken, Task>? OnCheckWithCancellation { get; set; }
    public int Checks => Volatile.Read(ref _checks);
    public int MaximumActive => Volatile.Read(ref _maximumActive);
    public override async Task checkThreadAsync(DownloadQueue queue, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _checks);
        int active = Interlocked.Increment(ref _active);
        int current;
        do { current = _maximumActive; if (current >= active) break; }
        while (Interlocked.CompareExchange(ref _maximumActive, active, current) != current);
        try
        {
            if (OnCheckWithCancellation is not null) await OnCheckWithCancellation(cancellationToken);
            else if (OnCheck is not null) await OnCheck();
        }
        finally { Interlocked.Decrement(ref _active); }
    }
    protected override Task WaitForNextCheckAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        RequestedIntervals.Enqueue(interval);
        return Clock.WaitAsync(cancellationToken);
    }
}

internal class ProbeBoard(IImageBoard imageBoard) : BaseBoard
{
    private int _checks;
    private int _active;
    private int _maximumActive;
    public override IImageBoard ImageBoard => imageBoard;
    public override string BoardCode => "g";
    public override string Name { get; protected set; } = "Synthetic board";
    public override string NiceName => Name;
    public override Uri BoardUri => new(imageBoard.BaseUri, "/g/");
    public AsyncStepGate Clock { get; } = new();
    public ConcurrentQueue<TimeSpan> RequestedIntervals { get; } = new();
    public Func<Task<IEnumerable<IThread>>>? OnCheck { get; set; }
    public Func<CancellationToken, Task<IEnumerable<IThread>>>? OnCheckWithCancellation { get; set; }
    public int Checks => Volatile.Read(ref _checks);
    public int MaximumActive => Volatile.Read(ref _maximumActive);
    public override async Task<IEnumerable<IThread>> GetThreadsAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _checks);
        int active = Interlocked.Increment(ref _active);
        int current;
        do { current = _maximumActive; if (current >= active) break; }
        while (Interlocked.CompareExchange(ref _maximumActive, active, current) != current);
        try
        {
            if (OnCheckWithCancellation is not null) return await OnCheckWithCancellation(cancellationToken);
            return OnCheck is null ? [] : await OnCheck();
        }
        finally { Interlocked.Decrement(ref _active); }
    }
    protected override Task WaitForNextCheckAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        RequestedIntervals.Enqueue(interval);
        return Clock.WaitAsync(cancellationToken);
    }
}

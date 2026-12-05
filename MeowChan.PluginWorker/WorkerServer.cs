using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.PluginProtocol;
using MeowChan.PluginSdk;

namespace MeowChan.PluginWorker;

internal sealed class WorkerServer : IDisposable
{
    private readonly FrameCodec _codec;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<WireEnvelope>> _services = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly SemaphoreSlim _serviceSlots = new(8, 8);
    private readonly object _idleTrimGate = new();
    private static readonly TimeSpan IdleTrimDelay = TimeSpan.FromSeconds(5);
    private static volatile bool _nativeTrimUnavailable;
    private Timer? _idleTrimTimer;
    private bool _trimNeeded;
    private bool _disposed;
    private int _activeCalls;
    private WireEnvelope? _identity;
    private WireEnvelope? _active;
    private CancellationTokenSource? _activeCancellation;
    private Task? _activeTask;
    private string? _completedRequestId;
    private IPlugin? _plugin;
    private PluginDescription? _description;
    private PluginConfiguration? _configuration;
    private Dictionary<string, string> _resources = new();
    private string? _sdkBindingProblem;

    public WorkerServer(Stream input, Stream output) => _codec = new FrameCodec(input, output);
    public async Task<int> RunAsync()
    {
        try
        {
            while (await _codec.ReadAsync(_shutdown.Token).ConfigureAwait(false) is WireEnvelope envelope)
            {
                if (_identity == null)
                {
                    if (envelope.Operation != "hello" || envelope.Direction != "request")
                        throw new InvalidDataException("Handshake required.");
                    HelloRequest hello = WireJson.Read<HelloRequest>(envelope.Payload);
                    if (hello.RequiredOperations.Any(operation => !ProtocolVersion.SupportedOperations.Contains(operation)))
                        throw new InvalidDataException("Unsupported mandatory operation.");
                    _identity = envelope;
                    await ReplyAsync(envelope, new HelloResponse(ProtocolVersion.SupportedOperations)).ConfigureAwait(false);
                    continue;
                }
                CheckIdentity(envelope);
                if (envelope.Direction is "serviceResult" or "error")
                {
                    if (_services.TryRemove(envelope.RequestId, out TaskCompletionSource<WireEnvelope>? response))
                        response.TrySetResult(envelope);
                    continue;
                }
                if (envelope.Direction == "cancel")
                {
                    if (_active?.RequestId == envelope.RequestId && envelope.RequestId != Volatile.Read(ref _completedRequestId))
                        _activeCancellation?.Cancel();
                    continue;
                }
                if (envelope.Direction != "request") throw new InvalidDataException("Unexpected frame direction.");
                if (_active != null && _active.RequestId != Volatile.Read(ref _completedRequestId))
                    throw new InvalidDataException("Concurrent plugin calls are forbidden.");
                _activeCancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
                _active = envelope;
                // Do not let synchronous plugin entrypoints block the private pipe reader/cancellation.
                CancellationTokenSource callCancellation = _activeCancellation;
                _activeTask = Task.Run(() => ExecuteAsync(envelope, callCancellation), CancellationToken.None);
            }
            return 0;
        }
        finally
        {
            CancelIdleTrim();
            _shutdown.Cancel();
            foreach (TaskCompletionSource<WireEnvelope> response in _services.Values)
                response.TrySetException(new EndOfStreamException("Host disconnected."));
            // A malicious/noncooperative plugin is terminated by its owning host after grace.
            if (_activeTask != null) await Task.WhenAny(_activeTask, Task.Delay(100)).ConfigureAwait(false);
        }
    }

    private IBooruSourcePlugin BooruPlugin()
        => _plugin as IBooruSourcePlugin ?? throw new InvalidDataException("Unsupported mandatory operation: the plugin does not implement booru post search.");

    private SourceDescription BooruSource(string sourceId)
        => _description!.Sources.SingleOrDefault(source => source.SourceId == sourceId)
            ?? throw new InvalidDataException("Request identifies an undeclared source.");

    private void CheckIdentity(WireEnvelope envelope)
    {
        if (envelope.WorkerInstance != _identity!.WorkerInstance || envelope.BuildRevision != _identity.BuildRevision
            || envelope.ConfigurationRevision != _identity.ConfigurationRevision)
            throw new InvalidDataException("Stale worker or execution revision.");
    }

    public void Dispose()
    {
        lock (_idleTrimGate)
        {
            _disposed = true;
            _trimNeeded = false;
            _idleTrimTimer?.Dispose();
            _idleTrimTimer = null;
        }
        // A noncooperative plugin can still hold these objects until the host reaps the process.
        if (_activeTask is { IsCompleted: false }) return;
        _activeCancellation?.Dispose();
        _codec.Dispose();
        _shutdown.Dispose();
        _serviceSlots.Dispose();
    }

    private static async Task<Assembly> LoadVerifiedAssemblyAsync(string path, string? expectedSha256, CancellationToken token)
    {
        // The compiler and prebuilt installation paths already cap a plugin assembly at 32 MiB.
        const int maximumAssemblyBytes = 32 * 1024 * 1024;
        await using FileStream input = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        long length = input.Length;
        if (length is <= 0 or > maximumAssemblyBytes)
            throw new InvalidDataException("The approved adapter assembly has an invalid size.");
        byte[] bytes = new byte[checked((int)length)];
        await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        if (expectedSha256 != null && !string.Equals(expectedSha256, Convert.ToHexStringLower(SHA256.HashData(bytes)), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The loaded adapter must match the approved SHA-256.");
        token.ThrowIfCancellationRequested();
        using MemoryStream verified = new(bytes, writable: false);
        using (PEReader reader = new(verified, PEStreamOptions.LeaveOpen))
        {
            MetadataReader metadata = reader.GetMetadataReader();
            foreach (AssemblyReferenceHandle handle in metadata.AssemblyReferences)
            {
                string name = metadata.GetString(metadata.GetAssemblyReference(handle).Name);
                if (name is "MeowChan.PluginSdk" or "netstandard" or "mscorlib"
                    || name.StartsWith("System.", StringComparison.Ordinal)
                    || name.StartsWith("Microsoft.Win32.", StringComparison.Ordinal))
                    continue;
                throw new ForbiddenReferenceException(name);
            }
        }
        verified.Position = 0;
        return AssemblyLoadContext.Default.LoadFromStream(verified);
    }

    private async Task ExecuteAsync(WireEnvelope envelope, CancellationTokenSource callCancellation)
    {
        Interlocked.Increment(ref _activeCalls);
        PauseIdleTrim();
        CancellationToken token = callCancellation.Token;
        try
        {
            if (envelope.Operation == "describe")
            {
                if (_plugin != null) throw new InvalidDataException("A worker loads exactly one plugin revision.");
                InitializeRequest initialize = WireJson.Read<InitializeRequest>(envelope.Payload);
                if (initialize.Configuration.Revision != envelope.ConfigurationRevision)
                    throw new InvalidDataException("Configuration revision mismatch.");
                Assembly assembly = await LoadVerifiedAssemblyAsync(initialize.AssemblyPath, initialize.RequiredAssemblySha256, token).ConfigureAwait(false);
                Type[] entries = assembly.GetExportedTypes().Where(type => typeof(IPlugin).IsAssignableFrom(type)
                    && type is { IsAbstract: false, IsInterface: false } && type.GetConstructor(Type.EmptyTypes) != null).ToArray();
                if (entries.Length != 1) throw new InvalidDataException("Exactly one public plugin entrypoint is required.");
                _plugin = (IPlugin)Activator.CreateInstance(entries[0])!;
                _description = _plugin.Describe();
                SdkValidation.ThrowIfInvalid(SdkValidation.ValidateDescription(_description));
                if (initialize.ValidateConfiguration) SdkValidation.ThrowIfInvalid(SdkValidation.ValidateConfiguration(_description, initialize.Configuration));
                if ((_description.Sources.Any(source => !source.Capabilities.HasFlag(SourceCapabilities.PostSearch)) && _plugin is not ISourcePlugin)
                    || (_description.Sources.Any(source => source.Capabilities.HasFlag(SourceCapabilities.PostSearch)) && _plugin is not IBooruSourcePlugin)
                    || (_description.Filters.Count > 0 && _plugin is not IImageFilterPlugin)
                    || (_description.TaggersOrEmpty().Count > 0 && _plugin is not ITaggerPlugin))
                    throw new InvalidDataException("Description capabilities do not match implemented interfaces.");
                _configuration = initialize.Configuration;
                _resources = initialize.ResourcePaths;
                // Describe stays usable, but every call of a binary that does not bind to this SDK fails with one clear
                // code instead of a MissingMethodException in whichever method happens to run first.
                _sdkBindingProblem = PluginSdkBinding.FindMissingSdkReference(assembly, initialize.AssemblyPath);
                if (_sdkBindingProblem is not null)
                    Console.Error.WriteLine("Warning: the plugin was built against another MeowChan.PluginSdk: " + _sdkBindingProblem);
                token.ThrowIfCancellationRequested();
                await ReplyAsync(envelope, _description).ConfigureAwait(false);
                return;
            }
            if (_plugin == null || _configuration == null) throw new InvalidDataException("Describe required.");
            if (_sdkBindingProblem is not null) throw new PluginSdkMismatchException(_sdkBindingProblem);
            CallServices services = new(this, envelope, token);
            PluginCallContext context = new(_configuration, services, services, new Resources(_resources), new Log());
            switch (envelope.Operation)
            {
                case "catalog":
                    CatalogReadRequest catalog = WireJson.Read<CatalogReadRequest>(envelope.Payload);
                    CatalogReadResult catalogResult = await ((ISourcePlugin)_plugin).ReadCatalogAsync(catalog, context, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    await ReplyAsync<CatalogReadResult>(envelope, catalogResult).ConfigureAwait(false);
                    break;
                case "thread":
                    ThreadReadRequest thread = WireJson.Read<ThreadReadRequest>(envelope.Payload);
                    ThreadReadResult threadResult = await ((ISourcePlugin)_plugin).ReadThreadAsync(thread, context, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    await ReplyAsync<ThreadReadResult>(envelope, threadResult).ConfigureAwait(false);
                    break;
                case "booru.search":
                    BooruSearchRequest search = WireJson.Read<BooruSearchRequest>(envelope.Payload);
                    SdkValidation.ThrowIfInvalid(SdkValidation.ValidateBooruSearchRequest(search, BooruSource(search.SourceId)));
                    BooruSearchResult searchResult = await BooruPlugin().SearchPostsAsync(search, context, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    await ReplyAsync<BooruSearchResult>(envelope, searchResult).ConfigureAwait(false);
                    break;
                case "booru.post":
                    BooruPostRequest post = WireJson.Read<BooruPostRequest>(envelope.Payload);
                    SdkValidation.ThrowIfInvalid(SdkValidation.ValidateBooruPostRequest(post, BooruSource(post.Post.SourceId)));
                    BooruPostResult postResult = await BooruPlugin().ReadPostAsync(post, context, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    await ReplyAsync<BooruPostResult>(envelope, postResult).ConfigureAwait(false);
                    break;
                case "filter":
                    ImageFilterResult result = await ((IImageFilterPlugin)_plugin).EvaluateAsync(WireJson.Read<ImageFilterRequest>(envelope.Payload), context, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    await ReplyAsync(envelope, result).ConfigureAwait(false);
                    break;
                case ProtocolVersion.TaggerBatch:
                    TaggerBatchRequest batch = WireJson.Read<TaggerBatchRequest>(envelope.Payload);
                    TaggerDescription tagger = _description!.TaggersOrEmpty().SingleOrDefault(value => value.Key == batch.TaggerKey)
                        ?? throw new InvalidDataException("Request identifies an undeclared tagger.");
                    if (tagger.NetworkHosts.Count != 0 || batch.ConfigurationRevision != envelope.ConfigurationRevision)
                        throw new InvalidDataException("The local tagger call requires an offline tagger and the active configuration.");
                    SdkValidation.ThrowIfInvalid(SdkValidation.ValidateTaggerRequest(batch, tagger));
                    TaggerBatchResult tagged = await ((ITaggerPlugin)_plugin).TagAsync(batch, context, null, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    SdkValidation.ThrowIfInvalid(SdkValidation.ValidateTaggerResult(batch, tagged, tagger));
                    await ReplyAsync(envelope, tagged).ConfigureAwait(false);
                    break;
                case "settings":
                    IReadOnlyList<FieldValidationError> errors = _plugin is IPluginSettingsValidator validator
                        ? await validator.ValidateSettingsAsync(WireJson.Read<SettingsValidationRequest>(envelope.Payload), context, token).ConfigureAwait(false)
                        : Array.Empty<FieldValidationError>();
                    token.ThrowIfCancellationRequested();
                    await ReplyAsync(envelope, errors).ConfigureAwait(false);
                    break;
                default: throw new InvalidDataException("Unsupported mandatory operation: " + envelope.Operation);
            }
        }
        catch (OutOfMemoryException)
        {
            Console.Error.WriteLine("MEOWCHAN_WORKER_MEMORY_LIMIT");
            Environment.Exit(72);
            throw;
        }
        catch (Exception exception)
        {
            string code = FailureCode(exception);
            // An unexpected failure names its exception type, so "plugin-error" no longer hides the cause. The text is
            // the plugin's or host's own bounded message; credentials never reach the worker (the host owns them).
            bool named = code == "plugin-error" || code == PluginSdkBinding.MismatchCode && exception is not PluginSdkMismatchException;
            string detail = named ? exception.GetType().FullName + ": " + exception.Message : exception.Message;
            string message = OneLine(detail.Length > 2048 ? detail[..2048] : detail);
            if (code is not ("cancelled" or "frame-too-large"))
                Console.Error.WriteLine($"Warning: {envelope.Operation} failed ({code}): {message}");
            Volatile.Write(ref _completedRequestId, envelope.RequestId);
            try { await _codec.WriteAsync(envelope.WithPayload("error", new WireFailure(code, message)), _shutdown.Token).ConfigureAwait(false); }
            catch (Exception) when (_shutdown.IsCancellationRequested) { }
        }
        finally
        {
            await callCancellation.CancelAsync().ConfigureAwait(false);
            callCancellation.Dispose();
            bool sawLarge = _codec.ConsumeLargeFrameFlag();
            if (sawLarge)
                lock (_idleTrimGate) _trimNeeded = true;
            if (Interlocked.Decrement(ref _activeCalls) == 0) ArmIdleTrimIfNeeded();
        }
    }

    private void ArmIdleTrimIfNeeded()
    {
        lock (_idleTrimGate)
        {
            if (!_trimNeeded || _disposed || _shutdown.IsCancellationRequested || Volatile.Read(ref _activeCalls) != 0)
                return;
            if (_idleTrimTimer == null)
                _idleTrimTimer = new Timer(static state => ((WorkerServer)state!).OnIdleTrim(), this, IdleTrimDelay, Timeout.InfiniteTimeSpan);
            else _idleTrimTimer.Change(IdleTrimDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private void PauseIdleTrim()
    {
        lock (_idleTrimGate)
        {
            _idleTrimTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    private void CancelIdleTrim()
    {
        lock (_idleTrimGate)
        {
            _trimNeeded = false;
            _idleTrimTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnIdleTrim()
    {
        lock (_idleTrimGate)
        {
            if (!_trimNeeded || _disposed || _shutdown.IsCancellationRequested || Volatile.Read(ref _activeCalls) != 0)
                return;
            _trimNeeded = false;
        }
        try
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            if (OperatingSystem.IsLinux() && !_nativeTrimUnavailable)
            {
                try { _ = MallocTrim(0); }
                catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
                {
                    _nativeTrimUnavailable = true;
                }
            }
        }
        catch (Exception) { }
    }

    [DllImport("libc", EntryPoint = "malloc_trim", ExactSpelling = true)]
    private static extern int MallocTrim(nuint pad);

    // ReplaceLineEndings keeps the length bound: every line ending becomes one space.
    private static string OneLine(string text) => text.ReplaceLineEndings(" ");

    private static string FailureCode(Exception exception) => exception switch
    {
        OperationCanceledException => "cancelled",
        FrameLimitException => "frame-too-large",
        ForbiddenReferenceException => "forbidden_reference",
        InvalidDataException => "protocol",
        PluginSdkMismatchException => PluginSdkBinding.MismatchCode,
        HostServiceException => "host-service",
        // A plugin binary that does not bind to this worker's SDK (see PluginSdkBinding) and was not caught at describe.
        _ when PluginSdkBinding.IsBindingFailure(exception) => PluginSdkBinding.MismatchCode,
        _ => "plugin-error"
    };

    private Task ReplyAsync<T>(WireEnvelope request, T response)
    {
        WireEnvelope<T> reply = request.WithPayload("response", response);
        // Publishing completion precedes writing the response: the host may issue its next
        // serial request as soon as these bytes arrive, before our async task continuation runs.
        Volatile.Write(ref _completedRequestId, request.RequestId);
        return _codec.WriteAsync(reply, _shutdown.Token);
    }

    private async Task<TResponse> ServiceAsync<TRequest, TResponse>(WireEnvelope parent, string operation,
        TRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string requestId = Guid.NewGuid().ToString("N");
        TaskCompletionSource<WireEnvelope> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_serviceSlots.Wait(0, token)) throw new InvalidOperationException("Too many concurrent host-service calls.");
        _services[requestId] = completion;
        try
        {
            await _codec.WriteAsync(parent.WithPayload("service", request, operation: operation,
                requestId: requestId, parentRequestId: parent.RequestId), token).ConfigureAwait(false);
            WireEnvelope response = await completion.Task.WaitAsync(token).ConfigureAwait(false);
            if (response.ParentRequestId != parent.RequestId || response.Operation != operation
                || response.ResourceId != parent.ResourceId || response.Generation != parent.Generation
                || response.RuleRevision != parent.RuleRevision || response.GrantRevision != parent.GrantRevision)
                throw new InvalidDataException("Uncorrelated host-service response.");
            if (response.Direction == "error") throw new HostServiceException(WireJson.Read<WireFailure>(response.Payload).Message);
            return WireJson.Read<TResponse>(response.Payload);
        }
        finally { _services.TryRemove(requestId, out _); _serviceSlots.Release(); }
    }

    private sealed class CallServices(WorkerServer server, WireEnvelope parent, CancellationToken lifetime) : IHostHttp, IImageAssetReader
    {
        public async Task<HostHttpResult> SendAsync(HostHttpRequest request, CancellationToken cancellationToken = default)
        {
            using CancellationTokenSource combined = CancellationTokenSource.CreateLinkedTokenSource(lifetime, cancellationToken);
            return await server.ServiceAsync<HostHttpRequest, HostHttpResult>(parent, "http", request, combined.Token).ConfigureAwait(false);
        }
        public async Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count, CancellationToken cancellationToken = default)
        {
            using CancellationTokenSource combined = CancellationTokenSource.CreateLinkedTokenSource(lifetime, cancellationToken);
            return await server.ServiceAsync<ImageReadRequest, ImageAssetChunk>(parent, "image", new(assetToken, offset, count), combined.Token).ConfigureAwait(false);
        }
    }
    private sealed class Resources(Dictionary<string, string> paths) : IPluginResources
    {
        public string? ResolvePath(string logicalName) => paths.GetValueOrDefault(logicalName);
    }
    /// <summary>The plugin binary does not bind to this worker's SDK; every call after describe reports it.</summary>
    private sealed class PluginSdkMismatchException(string message) : Exception(message);
    private sealed class ForbiddenReferenceException(string name) : Exception(name);

    /// <summary>
    /// The host answered a service call (HTTP or image) with an error. Still an InvalidOperationException, as before,
    /// so plugins that handle that type keep working; the worker reports it as "host-service", not "plugin-error".
    /// </summary>
    private sealed class HostServiceException(string message) : InvalidOperationException(message);

    private sealed class Log : IPluginLog
    {
        public void Write(PluginLogLevel level, string message) => Console.Error.WriteLine($"{level}: {message[..Math.Min(message.Length, 2048)]}");
    }
}

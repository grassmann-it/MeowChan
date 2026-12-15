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
    private const int MaximumSlots = 64;
    internal static readonly TimeSpan DefaultIdleTrimDelay = TimeSpan.FromSeconds(15);
    private static volatile bool s_nativeTrimUnavailable;
    private readonly FrameCodec _codec;
    private readonly TimeSpan _idleTrimDelay;
    private readonly ConcurrentDictionary<string, PluginSlot> _slots = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (PluginSlot Slot, TaskCompletionSource<WireEnvelope> Completion)> _services = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _shutdown = new();
    private WireEnvelope? _handshake;
    private Task _idleTrimTask = Task.CompletedTask;
    private long _trimGeneration;
    private int _dirtySinceTrim;
    private int _trimRunning;
    private long _completedIdleTrims;
    private long _releasedSlots;

    internal long CompletedIdleTrims => Interlocked.Read(ref _completedIdleTrims);
    internal int LoadedSlotCount => _slots.Count;
    internal long ReleasedSlotCount => Interlocked.Read(ref _releasedSlots);

    public WorkerServer(Stream input, Stream output, TimeSpan? idleTrimDelay = null)
    {
        _codec = new FrameCodec(input, output);
        _idleTrimDelay = idleTrimDelay ?? DefaultIdleTrimDelay;
    }

    public async Task<int> RunAsync()
    {
        try
        {
            while (await _codec.ReadAsync(_shutdown.Token).ConfigureAwait(false) is WireEnvelope envelope)
            {
                if (_handshake == null)
                {
                    if (envelope.Operation != "hello" || envelope.Direction != "request")
                        throw new InvalidDataException("Handshake required.");
                    HelloRequest hello = WireJson.Read<HelloRequest>(envelope.Payload);
                    if (hello.RequiredOperations.Any(operation => !ProtocolVersion.SupportedOperations.Contains(operation)))
                        throw new InvalidDataException("Unsupported mandatory operation.");
                    _handshake = envelope;
                    await _codec.WritePayloadAsync(
                        envelope.WithPayload("response", new HelloResponse(ProtocolVersion.SupportedOperations)),
                        _shutdown.Token).ConfigureAwait(false);
                    continue;
                }
                if (envelope.Operation == "hello")
                    throw new InvalidDataException("Duplicate handshake.");
                if (envelope.Direction is "serviceResult" or "error")
                {
                    if (_services.TryRemove(envelope.RequestId, out (PluginSlot Slot, TaskCompletionSource<WireEnvelope> Completion) pendingService))
                    {
                        pendingService.Slot.CheckIdentity(envelope);
                        pendingService.Completion.TrySetResult(envelope);
                    }
                    else if (_slots.TryGetValue(envelope.WorkerInstance, out PluginSlot? knownSlot))
                    {
                        knownSlot.CheckIdentity(envelope);
                    }
                    else
                    {
                        throw new InvalidDataException("Stale worker or execution revision.");
                    }
                    continue;
                }
                if (envelope.Direction == "cancel")
                {
                    if (_slots.TryGetValue(envelope.WorkerInstance, out PluginSlot? cancelSlot))
                    {
                        cancelSlot.CheckIdentity(envelope);
                        cancelSlot.CancelCall(envelope.RequestId);
                    }
                    // A failed describe removes its slot before sending the error. A late
                    // cancel has no live call to affect; the original error is still the reply.
                    continue;
                }
                if (envelope.Direction != "request") throw new InvalidDataException("Unexpected frame direction.");
                if (envelope.Operation == "describe")
                {
                    if (_slots.Count >= MaximumSlots)
                        throw new InvalidDataException("Worker slot capacity exceeded.");
                    StartDescribe(envelope);
                    continue;
                }
                if (envelope.Operation == ProtocolVersion.UnloadOperation)
                {
                    if (!_slots.TryGetValue(envelope.WorkerInstance, out PluginSlot? unloadSlot))
                        throw new InvalidDataException("Stale worker or execution revision.");
                    unloadSlot.CheckIdentity(envelope);
                    if (unloadSlot.HasActiveCall)
                        throw new InvalidDataException("Concurrent plugin calls are forbidden.");
                    _ = WireJson.Read<UnloadSlotRequest>(envelope.Payload);
                    _slots.TryRemove(envelope.WorkerInstance, out _);
                    unloadSlot.RequestUnload();
                    ScheduleIdleTrim();
                    await _codec.WritePayloadAsync(envelope.WithPayload("response", new UnloadSlotResponse(true)), _shutdown.Token).ConfigureAwait(false);
                    continue;
                }
                if (!_slots.TryGetValue(envelope.WorkerInstance, out PluginSlot? slot))
                    throw new InvalidDataException(MatchesHandshake(envelope) ? "Describe required." : "Stale worker or execution revision.");
                slot.CheckIdentity(envelope);
                if (slot.HasActiveCall)
                    throw new InvalidDataException("Concurrent plugin calls are forbidden.");
                StartSlotCall(slot, envelope);
            }
            return 0;
        }
        finally
        {
            _shutdown.Cancel();
            foreach ((_, TaskCompletionSource<WireEnvelope> response) in _services.Values)
                response.TrySetException(new EndOfStreamException("Host disconnected."));
            Task[] activeTasks = _slots.Values.Select(static slot => slot.ActiveTask).OfType<Task>().ToArray();
            // A malicious/noncooperative plugin is terminated by its owning host after grace.
            if (activeTasks.Length > 0) await Task.WhenAny(Task.WhenAll(activeTasks), Task.Delay(100)).ConfigureAwait(false);
            try { await _idleTrimTask.ConfigureAwait(false); } catch (Exception) { }
        }
    }

    private void StartDescribe(WireEnvelope envelope)
    {
        PluginSlot? created = new(envelope.WorkerInstance, envelope.BuildRevision, envelope.ConfigurationRevision,
            () => Interlocked.Increment(ref _releasedSlots));
        try
        {
            if (!_slots.TryAdd(envelope.WorkerInstance, created))
                throw new InvalidDataException("A worker loads exactly one plugin revision.");
            PluginSlot registered = created;
            created = null;
            StartSlotCall(registered, envelope);
        }
        finally
        {
            created?.Dispose();
        }
    }

    private void StartSlotCall(PluginSlot slot, WireEnvelope envelope)
    {
        Interlocked.Increment(ref _trimGeneration);
        slot.BeginCall(envelope, _shutdown.Token);
        // Do not let synchronous plugin entrypoints block the private pipe reader/cancellation.
        PluginSlot.CallState call = slot.ActiveCall!;
        slot.ActiveTask = Task.Run(() => ExecuteAsync(slot, envelope, call), CancellationToken.None);
    }

    private bool MatchesHandshake(WireEnvelope envelope) =>
        _handshake != null && envelope.WorkerInstance == _handshake.WorkerInstance
        && envelope.BuildRevision == _handshake.BuildRevision
        && envelope.ConfigurationRevision == _handshake.ConfigurationRevision;

    private static IBooruSourcePlugin BooruPlugin(PluginSlot slot)
        => slot.Plugin as IBooruSourcePlugin ?? throw new InvalidDataException("Unsupported mandatory operation: the plugin does not implement booru post search.");

    private static SourceDescription BooruSource(PluginSlot slot, string sourceId)
        => slot.Description!.Sources.SingleOrDefault(source => source.SourceId == sourceId)
            ?? throw new InvalidDataException("Request identifies an undeclared source.");

    public void Dispose()
    {
        // A noncooperative plugin can still hold these objects until the host reaps the process.
        if (_slots.Values.Any(static slot => slot.IsExecuting || slot.ActiveTask is { IsCompleted: false })) return;
        foreach (PluginSlot slot in _slots.Values) slot.Dispose();
        _slots.Clear();
        _codec.Dispose();
        _shutdown.Dispose();
    }

    private static async Task<(Assembly Assembly, string? SdkBindingProblem)> LoadVerifiedAssemblyAsync(
        AssemblyLoadContext loadContext, string path, string? expectedSha256, CancellationToken token)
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
        using PEReader reader = new(verified, PEStreamOptions.LeaveOpen);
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
        verified.Position = 0;
        Assembly assembly = loadContext.LoadFromStream(verified);
        string? sdkBindingProblem = PluginSdkBinding.FindMissingSdkReference(assembly, reader);
        return (assembly, sdkBindingProblem);
    }

    private async Task ExecuteAsync(PluginSlot slot, WireEnvelope envelope, PluginSlot.CallState call)
    {
        CancellationToken token = call.Token;
        bool described = false;
        bool removeFailedSlot = false;
        try
        {
            if (envelope.Operation == "describe")
            {
                if (slot.Plugin != null) throw new InvalidDataException("A worker loads exactly one plugin revision.");
                InitializeRequest initialize = WireJson.Read<InitializeRequest>(envelope.Payload);
                if (initialize.Configuration.Revision != envelope.ConfigurationRevision)
                    throw new InvalidDataException("Configuration revision mismatch.");
                (Assembly assembly, string? sdkBindingProblem) = await LoadVerifiedAssemblyAsync(
                    slot.LoadContext, initialize.AssemblyPath, initialize.RequiredAssemblySha256, token).ConfigureAwait(false);
                Type[] entries = assembly.GetExportedTypes().Where(type => typeof(IPlugin).IsAssignableFrom(type)
                    && type is { IsAbstract: false, IsInterface: false } && type.GetConstructor(Type.EmptyTypes) != null).ToArray();
                if (entries.Length != 1) throw new InvalidDataException("Exactly one public plugin entrypoint is required.");
                IPlugin plugin = (IPlugin)Activator.CreateInstance(entries[0])!;
                PluginDescription description = plugin.Describe();
                SdkValidation.ThrowIfInvalid(SdkValidation.ValidateDescription(description));
                if (initialize.ValidateConfiguration) SdkValidation.ThrowIfInvalid(SdkValidation.ValidateConfiguration(description, initialize.Configuration));
                if ((description.Sources.Any(source => !source.Capabilities.HasFlag(SourceCapabilities.PostSearch)) && plugin is not ISourcePlugin)
                    || (description.Sources.Any(source => source.Capabilities.HasFlag(SourceCapabilities.PostSearch)) && plugin is not IBooruSourcePlugin)
                    || (description.Filters.Count > 0 && plugin is not IImageFilterPlugin)
                    || (description.TaggersOrEmpty().Count > 0 && plugin is not ITaggerPlugin))
                    throw new InvalidDataException("Description capabilities do not match implemented interfaces.");
                slot.Plugin = plugin;
                slot.Description = description;
                slot.Configuration = initialize.Configuration;
                slot.Resources = initialize.ResourcePaths;
                // Describe stays usable, but every call of a binary that does not bind to this SDK fails with one clear
                // code instead of a MissingMethodException in whichever method happens to run first.
                slot.SdkBindingProblem = sdkBindingProblem;
                if (slot.SdkBindingProblem is not null)
                    Console.Error.WriteLine("Warning: the plugin was built against another MeowChan.PluginSdk: " + slot.SdkBindingProblem);
                token.ThrowIfCancellationRequested();
                await ReplyAsync(slot, envelope, description).ConfigureAwait(false);
                described = true;
                return;
            }
            if (slot.Plugin == null || slot.Configuration == null) throw new InvalidDataException("Describe required.");
            if (slot.SdkBindingProblem is not null) throw new PluginSdkMismatchException(slot.SdkBindingProblem);
            CallServices services = new(this, slot, envelope, token);
            PluginCallContext context = new(slot.Configuration, services, services, new Resources(slot.Resources), new Log());
            switch (envelope.Operation)
            {
                case "catalog":
                    CatalogReadRequest catalog = WireJson.Read<CatalogReadRequest>(envelope.Payload);
                    CatalogReadResult catalogResult = await ((ISourcePlugin)slot.Plugin).ReadCatalogAsync(catalog, context, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    await ReplyAsync<CatalogReadResult>(slot, envelope, catalogResult).ConfigureAwait(false);
                    break;
                case "thread":
                    ThreadReadRequest thread = WireJson.Read<ThreadReadRequest>(envelope.Payload);
                    ThreadReadResult threadResult = await ((ISourcePlugin)slot.Plugin).ReadThreadAsync(thread, context, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    await ReplyAsync<ThreadReadResult>(slot, envelope, threadResult).ConfigureAwait(false);
                    break;
                case "booru.search":
                    BooruSearchRequest search = WireJson.Read<BooruSearchRequest>(envelope.Payload);
                    SdkValidation.ThrowIfInvalid(SdkValidation.ValidateBooruSearchRequest(search, BooruSource(slot, search.SourceId)));
                    BooruSearchResult searchResult = await BooruPlugin(slot).SearchPostsAsync(search, context, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    await ReplyAsync<BooruSearchResult>(slot, envelope, searchResult).ConfigureAwait(false);
                    break;
                case "booru.post":
                    BooruPostRequest post = WireJson.Read<BooruPostRequest>(envelope.Payload);
                    SdkValidation.ThrowIfInvalid(SdkValidation.ValidateBooruPostRequest(post, BooruSource(slot, post.Post.SourceId)));
                    BooruPostResult postResult = await BooruPlugin(slot).ReadPostAsync(post, context, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    await ReplyAsync<BooruPostResult>(slot, envelope, postResult).ConfigureAwait(false);
                    break;
                case "filter":
                    ImageFilterResult result = await ((IImageFilterPlugin)slot.Plugin).EvaluateAsync(WireJson.Read<ImageFilterRequest>(envelope.Payload), context, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    await ReplyAsync(slot, envelope, result).ConfigureAwait(false);
                    break;
                case ProtocolVersion.TaggerBatch:
                    TaggerBatchRequest batch = WireJson.Read<TaggerBatchRequest>(envelope.Payload);
                    TaggerDescription tagger = slot.Description!.TaggersOrEmpty().SingleOrDefault(value => value.Key == batch.TaggerKey)
                        ?? throw new InvalidDataException("Request identifies an undeclared tagger.");
                    if (tagger.NetworkHosts.Count != 0 || batch.ConfigurationRevision != envelope.ConfigurationRevision)
                        throw new InvalidDataException("The local tagger call requires an offline tagger and the active configuration.");
                    SdkValidation.ThrowIfInvalid(SdkValidation.ValidateTaggerRequest(batch, tagger));
                    TaggerBatchResult tagged = await ((ITaggerPlugin)slot.Plugin).TagAsync(batch, context, null, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    SdkValidation.ThrowIfInvalid(SdkValidation.ValidateTaggerResult(batch, tagged, tagger));
                    await ReplyAsync(slot, envelope, tagged).ConfigureAwait(false);
                    break;
                case "settings":
                    IReadOnlyList<FieldValidationError> errors = slot.Plugin is IPluginSettingsValidator validator
                        ? await validator.ValidateSettingsAsync(WireJson.Read<SettingsValidationRequest>(envelope.Payload), context, token).ConfigureAwait(false)
                        : Array.Empty<FieldValidationError>();
                    token.ThrowIfCancellationRequested();
                    await ReplyAsync(slot, envelope, errors).ConfigureAwait(false);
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
            if (envelope.Operation == "describe" && !described)
            {
                _slots.TryRemove(slot.WorkerInstance, out _);
                removeFailedSlot = true;
            }
            string code = FailureCode(exception);
            // An unexpected failure names its exception type, so "plugin-error" no longer hides the cause. The text is
            // the plugin's or host's own bounded message; credentials never reach the worker (the host owns them).
            bool named = code == "plugin-error" || code == PluginSdkBinding.MismatchCode && exception is not PluginSdkMismatchException;
            string detail = named ? exception.GetType().FullName + ": " + exception.Message : exception.Message;
            string message = OneLine(detail.Length > 2048 ? detail[..2048] : detail);
            if (code is not ("cancelled" or "frame-too-large"))
                Console.Error.WriteLine($"Warning: {envelope.Operation} failed ({code}): {message}");
            try { await WriteCallReplyAsync(slot, envelope.WithPayload("error", new WireFailure(code, message))).ConfigureAwait(false); }
            catch (Exception) when (_shutdown.IsCancellationRequested) { }
        }
        finally
        {
            await call.FinishAsync().ConfigureAwait(false);
            if (slot.EndCall(call, removeFailedSlot)) slot.ReleaseResources();
            ScheduleIdleTrim();
        }
    }

    private bool HasAnyActiveCall => _slots.Values.Any(static slot => slot.HasActiveCall);

    private void ScheduleIdleTrim()
    {
        if (_idleTrimDelay <= TimeSpan.Zero || _shutdown.IsCancellationRequested) return;
        Volatile.Write(ref _dirtySinceTrim, 1);
        long generation = Interlocked.Increment(ref _trimGeneration);
        _idleTrimTask = RunIdleTrimAfterDelayAsync(generation);
    }

    private async Task RunIdleTrimAfterDelayAsync(long generation)
    {
        try
        {
            await Task.Delay(_idleTrimDelay, _shutdown.Token).ConfigureAwait(false);
            if (_shutdown.IsCancellationRequested || Interlocked.Read(ref _trimGeneration) != generation || HasAnyActiveCall)
                return;
            if (Interlocked.CompareExchange(ref _dirtySinceTrim, 0, 1) != 1)
                return;
            if (Interlocked.CompareExchange(ref _trimRunning, 1, 0) != 0)
            {
                Volatile.Write(ref _dirtySinceTrim, 1);
                return;
            }
            try
            {
                if (_shutdown.IsCancellationRequested || HasAnyActiveCall)
                {
                    Volatile.Write(ref _dirtySinceTrim, 1);
                    return;
                }
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                if (OperatingSystem.IsLinux() && !s_nativeTrimUnavailable)
                {
                    try { _ = MallocTrim(0); }
                    catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
                    {
                        s_nativeTrimUnavailable = true;
                    }
                }
                Interlocked.Increment(ref _completedIdleTrims);
            }
            finally
            {
                Volatile.Write(ref _trimRunning, 0);
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (_shutdown.IsCancellationRequested) { }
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

    private Task ReplyAsync<T>(PluginSlot slot, WireEnvelope request, T response) =>
        WriteCallReplyAsync(slot, request.WithPayload("response", response), WireJson.PayloadSizeHint(response));

    private Task WriteCallReplyAsync<T>(PluginSlot slot, WireEnvelope<T> reply, int payloadBytesHint = 0) =>
        _codec.TryWritePayloadAsync(reply, publish =>
        {
            // Commit completion only once the reply is ready to go on the wire. The
            // reader can receive the next request or unload before this write resumes.
            Volatile.Write(ref slot.CompletedRequestId, reply.RequestId);
            publish();
            return true;
        }, _shutdown.Token, payloadBytesHint);

    private async Task<TResponse> ServiceAsync<TRequest, TResponse>(PluginSlot slot, WireEnvelope parent, string operation,
        TRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string requestId = Guid.NewGuid().ToString("N");
        TaskCompletionSource<WireEnvelope> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!slot.TryBeginService()) throw new InvalidOperationException("Too many concurrent host-service calls.");
        _services[requestId] = (slot, completion);
        try
        {
            WireEnvelope<TRequest> outbound = new(parent.Version, "service", operation, requestId,
                parent.WorkerInstance, parent.BuildRevision, parent.ConfigurationRevision,
                parent.ResourceId, parent.Generation, parent.RuleRevision, parent.GrantRevision,
                parent.RequestId, request);
            bool published = await _codec.TryWritePayloadAsync(outbound, publish =>
            {
                // A background service that lost the race to its final reply must
                // never publish against a call that the host can already unload.
                if (!slot.IsActiveCall(parent.RequestId)) return false;
                publish();
                return true;
            }, token, WireJson.PayloadSizeHint(request)).ConfigureAwait(false);
            if (!published) throw new OperationCanceledException(token);
            WireEnvelope response = await completion.Task.WaitAsync(token).ConfigureAwait(false);
            if (response.ParentRequestId != parent.RequestId || response.Operation != operation
                || response.ResourceId != parent.ResourceId || response.Generation != parent.Generation
                || response.RuleRevision != parent.RuleRevision || response.GrantRevision != parent.GrantRevision)
                throw new InvalidDataException("Uncorrelated host-service response.");
            if (response.Direction == "error") throw new HostServiceException(WireJson.Read<WireFailure>(response.Payload).Message);
            return WireJson.Read<TResponse>(response.Payload);
        }
        finally { _services.TryRemove(requestId, out _); slot.EndService(); }
    }

    private sealed class PluginSlot(string workerInstance, string buildRevision, string configurationRevision, Action? onReleased = null) : IDisposable
    {
        private readonly object _gate = new();
        private readonly Action? _onReleased = onReleased;
        private int _activeExecutions;
        private int _activeServices;
        private bool _unloadRequested;
        private int _disposed;

        public string WorkerInstance { get; } = workerInstance;
        public string BuildRevision { get; } = buildRevision;
        public string ConfigurationRevision { get; } = configurationRevision;
        public PluginSlotLoadContext LoadContext { get; } = new();
        public WireEnvelope? Active;
        public CallState? ActiveCall;
        public Task? ActiveTask;
        public string? CompletedRequestId;
        public IPlugin? Plugin;
        public PluginDescription? Description;
        public PluginConfiguration? Configuration;
        public Dictionary<string, string> Resources = new();
        public string? SdkBindingProblem;

        public bool HasActiveCall => Active is { } active && active.RequestId != Volatile.Read(ref CompletedRequestId);

        public bool IsActiveCall(string requestId)
        {
            lock (_gate)
                return Active?.RequestId == requestId && requestId != Volatile.Read(ref CompletedRequestId);
        }

        public bool TryBeginService()
        {
            if (Interlocked.Increment(ref _activeServices) <= 8) return true;
            EndService();
            return false;
        }

        // Call cancellation and unload can finish while a background service unwinds.
        public void EndService() => Interlocked.Decrement(ref _activeServices);

        public bool IsExecuting
        {
            get { lock (_gate) return _activeExecutions > 0; }
        }

        public void BeginCall(WireEnvelope envelope, CancellationToken shutdown)
        {
            lock (_gate)
            {
                Active = envelope;
                ActiveCall = new CallState(shutdown);
                _activeExecutions++;
            }
        }

        public void CancelCall(string requestId)
        {
            CallState? call;
            lock (_gate)
            {
                call = Active?.RequestId == requestId
                    && requestId != Volatile.Read(ref CompletedRequestId)
                    ? ActiveCall
                    : null;
            }
            call?.Cancel();
        }

        public bool EndCall(CallState call, bool releaseOnCompletion)
        {
            lock (_gate)
            {
                if (ReferenceEquals(ActiveCall, call)) ActiveCall = null;
                if (releaseOnCompletion) _unloadRequested = true;
                if (_activeExecutions > 0) _activeExecutions--;
                return _unloadRequested && _activeExecutions == 0;
            }
        }

        public void RequestUnload()
        {
            bool releaseNow;
            lock (_gate)
            {
                _unloadRequested = true;
                releaseNow = _activeExecutions == 0;
            }
            if (releaseNow) ReleaseResources();
        }

        public void CheckIdentity(WireEnvelope envelope)
        {
            if (envelope.WorkerInstance != WorkerInstance || envelope.BuildRevision != BuildRevision
                || envelope.ConfigurationRevision != ConfigurationRevision)
                throw new InvalidDataException("Stale worker or execution revision.");
        }

        public void ReleaseResources()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Plugin = null;
            Description = null;
            Configuration = null;
            Resources = new();
            ActiveCall?.Dispose();
            ActiveCall = null;
            try { LoadContext.Unload(); } catch (InvalidOperationException) { }
            _onReleased?.Invoke();
        }

        public void Dispose()
        {
            if (IsExecuting || ActiveTask is { IsCompleted: false }) return;
            ReleaseResources();
        }

        internal sealed class CallState(CancellationToken shutdown) : IDisposable
        {
            private readonly object _gate = new();
            private readonly CancellationTokenSource _cancellation = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
            private bool _cancelling;
            private bool _finished;
            private int _disposed;

            public CancellationToken Token => _cancellation.Token;

            public void Cancel()
            {
                lock (_gate)
                {
                    if (_finished || _cancelling || Volatile.Read(ref _disposed) != 0) return;
                    _cancelling = true;
                }
                Task cancelling;
                try { cancelling = _cancellation.CancelAsync(); }
                catch (Exception)
                {
                    CompleteCancel();
                    return;
                }
                _ = cancelling.ContinueWith(static (task, state) =>
                {
                    _ = task.Exception;
                    ((CallState)state!).CompleteCancel();
                }, this, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }

            public async Task FinishAsync()
            {
                bool runCancel;
                lock (_gate)
                {
                    if (_finished) return;
                    _finished = true;
                    runCancel = !_cancelling && Volatile.Read(ref _disposed) == 0;
                    if (runCancel) _cancelling = true;
                }
                if (!runCancel) return;
                try { await _cancellation.CancelAsync().ConfigureAwait(false); }
                catch (Exception) { }
                finally { CompleteCancel(); }
            }

            private void CompleteCancel()
            {
                bool disposeNow;
                lock (_gate)
                {
                    _cancelling = false;
                    disposeNow = _finished;
                }
                if (disposeNow) Dispose();
            }

            public void Dispose()
            {
                lock (_gate)
                {
                    _finished = true;
                    if (_cancelling) return;
                }
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                    _cancellation.Dispose();
            }
        }
    }

    private sealed class PluginSlotLoadContext() : AssemblyLoadContext(isCollectible: true)
    {
        // Verified plugins only reference MeowChan.PluginSdk and the BCL, which resolve from Default
        // so all hosted plugins share framework/SDK types and JIT code while isolating their own statics.
        protected override Assembly? Load(AssemblyName assemblyName) => null;
    }

    private sealed class CallServices(WorkerServer server, PluginSlot slot, WireEnvelope parent, CancellationToken lifetime) : IHostHttp, IImageAssetReader
    {
        public async Task<HostHttpResult> SendAsync(HostHttpRequest request, CancellationToken cancellationToken = default)
        {
            using CancellationTokenSource combined = CancellationTokenSource.CreateLinkedTokenSource(lifetime, cancellationToken);
            return await server.ServiceAsync<HostHttpRequest, HostHttpResult>(slot, parent, "http", request, combined.Token).ConfigureAwait(false);
        }
        public async Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count, CancellationToken cancellationToken = default)
        {
            using CancellationTokenSource combined = CancellationTokenSource.CreateLinkedTokenSource(lifetime, cancellationToken);
            return await server.ServiceAsync<ImageReadRequest, ImageAssetChunk>(slot, parent, "image", new(assetToken, offset, count), combined.Token).ConfigureAwait(false);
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

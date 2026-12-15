using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MeowChan;

internal enum DownloadStorageScope { SelectedThreads, AllManaged }

internal sealed record DownloadStorageRequest(string Destination, DownloadStorageScope Scope,
    IReadOnlyList<ResourceId> Threads, bool IncludeBooru, bool PrivateDestination = false);

internal sealed record DownloadStorageThread(ResourceId Id, string Title, string Url, int Files, long Bytes);

internal sealed record DownloadStoragePreview(IReadOnlyList<DownloadStorageThread> Threads, IReadOnlyList<string> Roots,
    int Files, long Bytes, long? FreeBytes, long ReserveBytes, IReadOnlyList<string> Findings,
    Func<bool, CancellationToken, Task>? Start, bool CanMove = false);

internal sealed record DownloadStorageStatus(Guid OperationId, string Phase, string Destination, string Scope, long CopiedBytes, long SwitchedBytes,
    long ReleasedBytes, long ProtectedBytes, bool ReleaseRequested, IReadOnlyList<string> Findings, bool BlocksNewOperation,
    bool CanResume, bool CanPause, bool CanRelease, bool CanEnd = false);

internal sealed record DownloadStorageActions(
    Func<DownloadStorageRequest, CancellationToken, Task<DownloadStoragePreview>> Preview,
    Func<CancellationToken, Task<DownloadStorageStatus?>> ReadStatus,
    Func<CancellationToken, Task> Resume,
    Func<CancellationToken, Task> Pause,
    Func<Guid, CancellationToken, Task>? Release,
    Func<CancellationToken, Task>? End = null)
{
    internal Func<Action, Action>? SubscribeToContentChanges { get; init; }
}

internal sealed class DownloadStoragePreviewChangedException : Exception { }

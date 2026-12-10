using System;
using System.Threading;
using System.Threading.Tasks;

namespace MeowChan.Desktop.Warmstart;

/// <summary>Why a warmstart section could not be read or trusted. Every miss falls back to the ordinary loader.</summary>
internal enum WarmstartMissReason
{
    Missing,
    Disabled,
    TooLarge,
    Schema,
    Identity,
    Hash,
    Parse,
    Io,
    // The profile monitor was held for an instant by another store operation. Not a final miss:
    // the startup reader retries with a short backoff until the lease is free or startup is over.
    LeaseBusy
}

/// <summary>
/// Self-describing metadata stored in each warmstart section file.
/// <see cref="CapturedAtUtc"/> is display-only and never decides trust or freshness.
/// </summary>
internal sealed record WarmstartHeader(
    int Format,
    string Section,
    int Schema,
    string AppVersion,
    Guid ProfileId,
    Guid ProfileGeneration,
    string ProfileDirIdentity,
    string SourceRevision,
    DateTimeOffset CapturedAtUtc,
    int PayloadLength,
    string PayloadSha256);

/// <summary>Outcome of reading one warmstart section: either a verified hit or a typed miss.</summary>
internal readonly record struct WarmstartRead(
    bool IsHit,
    WarmstartHeader? Header,
    ReadOnlyMemory<byte> Payload,
    WarmstartMissReason? Reason)
{
    internal static WarmstartRead Hit(WarmstartHeader header, ReadOnlyMemory<byte> payload)
    {
        ArgumentNullException.ThrowIfNull(header);
        return new(IsHit: true, header, payload, Reason: null);
    }

    internal static WarmstartRead Miss(WarmstartMissReason reason) =>
        new(IsHit: false, Header: null, Payload: ReadOnlyMemory<byte>.Empty, Reason: reason);
}

/// <summary>Read-only bounded access to verified warmstart section snapshots.</summary>
internal interface IWarmstartReader
{
    WarmstartRead TryRead(string section, int schema, CancellationToken cancellationToken = default);
}

/// <summary>Coalesced, lease-owned atomic publication and revocation of warmstart section snapshots.</summary>
internal interface IWarmstartWriter
{
    void Offer(string section, int schema, string sourceRevision, Func<ReadOnlyMemory<byte>> capture);
    void Invalidate(string section);
    void InvalidateAll();
    Task FlushTerminalAsync(CancellationToken cancellationToken = default);
}

/// <summary>No-op warmstart reader/writer used until a concrete profile store is wired or when disabled.</summary>
internal sealed class NoOpWarmstartStore : IWarmstartReader, IWarmstartWriter
{
    internal static readonly NoOpWarmstartStore Instance = new();

    public WarmstartRead TryRead(string section, int schema, CancellationToken cancellationToken = default) =>
        WarmstartRead.Miss(WarmstartMissReason.Disabled);

    public void Offer(string section, int schema, string sourceRevision, Func<ReadOnlyMemory<byte>> capture) { }

    public void Invalidate(string section) { }

    public void InvalidateAll() { }

    public Task FlushTerminalAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}

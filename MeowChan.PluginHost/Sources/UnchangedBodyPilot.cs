using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.Sources;

/// <summary>Digest of one metadata 200: final URI, status, content type and the exact decoded body bytes.</summary>
internal sealed record UnchangedBodyEvidence(string Digest, int Length)
{
    internal static UnchangedBodyEvidence From(Uri endpoint, int status, IReadOnlyDictionary<string, string> headers, byte[] body)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        string contentType = headers.TryGetValue("Content-Type", out string? type) ? type : "";
        hash.AppendData(Encoding.UTF8.GetBytes(endpoint.AbsoluteUri + "\n" + status + "\n" + contentType + "\n"));
        hash.AppendData(body);
        return new(Convert.ToHexStringLower(hash.GetHashAndReset()), body.Length);
    }
}

/// <summary>
/// P-098 shadow pilot for unchanged 200 responses, off by default. It only predicts: a thread read whose single
/// metadata 200 has the same body digest and the same source, endpoint, plugin execution/configuration revision,
/// watch generation and target as the last fully applied read is predicted "unchanged". The read is still processed
/// completely and the prediction is compared with the full result; nothing is skipped. An early exit is a later,
/// separate opt-in once a pilot shows zero false predictions and lower CPU/IPC cost.
/// </summary>
/// <remarks>Enabled per source id through <see cref="EnvironmentVariable"/> (comma separated, e.g. "8kun").</remarks>
internal static class UnchangedBodyPilot
{
    internal const string EnvironmentVariable = "MEOWCHAN_UNCHANGED_200_PILOT";
    private static readonly Lazy<HashSet<string>> ConfiguredSources = new(() => Parse(Environment.GetEnvironmentVariable(EnvironmentVariable)));
    private static readonly ConcurrentDictionary<string, Counters> BySource = new(StringComparer.Ordinal);

    /// <summary>Test seam; production reads the environment once.</summary>
    internal static Func<string, bool>? EnabledOverride { get; set; }

    internal static bool IsEnabled(string source) => EnabledOverride?.Invoke(source) ?? ConfiguredSources.Value.Contains(source);

    internal static HashSet<string> Parse(string? value) => new(
        (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.Ordinal);

    internal sealed class Counters
    {
        public long Observed, Predicted, Confirmed, FalsePredictions, Missed, SavedWorkerBytes;
    }

    internal readonly record struct Snapshot(string Source, long Observed, long Predicted, long Confirmed, long FalsePredictions,
        long Missed, long SavedWorkerBytes);

    internal static IReadOnlyList<Snapshot> Read() => BySource
        .Select(pair => new Snapshot(pair.Key, Volatile.Read(ref pair.Value.Observed), Volatile.Read(ref pair.Value.Predicted),
            Volatile.Read(ref pair.Value.Confirmed), Volatile.Read(ref pair.Value.FalsePredictions),
            Volatile.Read(ref pair.Value.Missed), Volatile.Read(ref pair.Value.SavedWorkerBytes)))
        .OrderBy(snapshot => snapshot.Source, StringComparer.Ordinal).ToArray();

    internal static void Reset() => BySource.Clear();

    /// <summary>The complete base a prediction must match; null when any part is missing.</summary>
    internal static string? Key(string source, Uri thread, string executionRevision, string configurationRevision,
        long watchGeneration, string target, UnchangedBodyEvidence? evidence)
    {
        if (evidence is null || string.IsNullOrEmpty(executionRevision) || string.IsNullOrEmpty(configurationRevision)) return null;
        string joined = string.Join('\n', source, thread.AbsoluteUri, executionRevision, configurationRevision,
            watchGeneration.ToString(System.Globalization.CultureInfo.InvariantCulture), target, evidence.Digest);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(joined)));
    }

    /// <summary>The full result a prediction is checked against: the parsed snapshot without its validators.</summary>
    internal static string ResultDigest(SourceThreadSnapshot snapshot)
        => Convert.ToHexStringLower(SHA256.HashData(SdkJson.Serialize(snapshot with { Validators = null })));

    internal sealed record Baseline(string Key, string Result);

    /// <summary>Records one fully applied read and returns the new baseline (null without a complete key).</summary>
    internal static Baseline? Observe(string source, Baseline? previous, string? key, string result, int bodyLength)
    {
        Counters counters = BySource.GetOrAdd(source, static _ => new Counters());
        Interlocked.Increment(ref counters.Observed);
        bool predicted = key is not null && previous is not null && previous.Key == key;
        if (predicted)
        {
            Interlocked.Increment(ref counters.Predicted);
            if (previous!.Result == result)
            {
                Interlocked.Increment(ref counters.Confirmed);
                Interlocked.Add(ref counters.SavedWorkerBytes, bodyLength);
            }
            else Interlocked.Increment(ref counters.FalsePredictions);
        }
        else if (previous is not null && previous.Result == result) Interlocked.Increment(ref counters.Missed);
        return key is null ? null : new Baseline(key, result);
    }
}

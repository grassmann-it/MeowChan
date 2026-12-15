namespace MeowChan.Boards.Base;

using System;
using System.Collections.Generic;
using MeowChan.Archive;

internal sealed record AdaptiveRecheckSettings
{
    internal const int MinimumSeconds = 10;
    internal const int DefaultStartSeconds = 60;
    /// <summary>The default longest interval of a quiet thread.</summary>
    internal const int DefaultMaximumSeconds = 900;
    /// <summary>The highest longest interval the setting accepts (many quiet watches can poll hourly).</summary>
    internal const int MaximumSeconds = 3600;

    internal AdaptiveRecheckSettings(int minimumSeconds, int startSeconds, int maximumSeconds)
    {
        Validate(minimumSeconds, startSeconds, maximumSeconds);
        Minimum = TimeSpan.FromSeconds(minimumSeconds);
        Start = TimeSpan.FromSeconds(startSeconds);
        Maximum = TimeSpan.FromSeconds(maximumSeconds);
    }

    internal static void Validate(int minimumSeconds, int startSeconds, int maximumSeconds)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(minimumSeconds, MinimumSeconds);
        ArgumentOutOfRangeException.ThrowIfLessThan(startSeconds, minimumSeconds);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumSeconds, startSeconds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumSeconds, MaximumSeconds);
    }

    internal TimeSpan Minimum { get; }
    internal TimeSpan Start { get; }
    internal TimeSpan Maximum { get; }

    /// <summary>Largest configurable follow-up jitter (P-096).</summary>
    internal const int FollowUpJitterMaximumSeconds = 60;

    /// <summary>
    /// Up to this much random extra delay for an automatic follow-up check after a successful check (P-096, default none).
    /// Not part of the policy identity: changing it never resets the learned interval.
    /// </summary>
    internal TimeSpan FollowUpJitter
    {
        get => _followUpJitter;
        init => _followUpJitter = TimeSpan.FromTicks(Math.Clamp(value.Ticks, 0, TimeSpan.FromSeconds(FollowUpJitterMaximumSeconds).Ticks));
    }
    private readonly TimeSpan _followUpJitter;

    /// <summary>Uniform sample in [0, 1] for the jitter; replaced by tests.</summary>
    internal Func<double> JitterSample { get; init; } = Random.Shared.NextDouble;

    /// <summary>
    /// The delay of an automatic follow-up check: <paramref name="interval"/> plus a positive jitter, never beyond the
    /// configured maximum interval (an interval already at the maximum stays unchanged). Manual checks wake the wait early,
    /// and failures and provider deadlines (Retry-After) do not use this at all.
    /// </summary>
    internal TimeSpan WithFollowUpJitter(TimeSpan interval)
    {
        if (_followUpJitter <= TimeSpan.Zero || interval >= Maximum) return interval;
        double sample = JitterSample();
        if (!double.IsFinite(sample)) sample = 0;
        long extra = (long)(_followUpJitter.Ticks * Math.Clamp(sample, 0, 1));
        return TimeSpan.FromTicks(Math.Min(interval.Ticks + extra, Maximum.Ticks));
    }

    public bool Equals(AdaptiveRecheckSettings? other) => other is not null
        && Minimum == other.Minimum && Start == other.Start && Maximum == other.Maximum;

    public override int GetHashCode() => HashCode.Combine(Minimum, Start, Maximum);
}

// One policy per monitor lifetime. Keep IDs across partial snapshots so an edit,
// deletion or previously seen post appearing again does not speed up polling.
internal sealed class AdaptiveRecheckPolicy(AdaptiveRecheckSettings settings)
{
    private readonly HashSet<string> _seenPosts = new(StringComparer.Ordinal);
    private TimeSpan _interval = settings.Start;
    private TimeSpan? _failureInterval;
    private bool _hasObservation;
    private bool _hasScheduled;
    private bool _newPosts;

    internal AdaptiveRecheckSettings Settings { get; } = settings;

    internal void ObservePosts(IReadOnlyList<CapturedPost> posts)
    {
        foreach (CapturedPost post in posts)
            if (_seenPosts.Add(post.PostId) && _hasObservation && !post.IsDeleted) _newPosts = true;
        _hasObservation = true;
    }

    internal TimeSpan AfterCheck(bool succeeded)
    {
        if (!succeeded)
        {
            TimeSpan delay = Grow(_failureInterval ?? _interval);
            _failureInterval = delay;
            return delay;
        }
        _failureInterval = null;
        if (_newPosts) _interval = Settings.Minimum;
        else if (_hasScheduled) _interval = Grow(_interval);
        _hasScheduled = true;
        _newPosts = false;
        return _interval;
    }

    private TimeSpan Grow(TimeSpan interval) =>
        TimeSpan.FromTicks(Math.Min(interval.Ticks * 2, Settings.Maximum.Ticks));
}

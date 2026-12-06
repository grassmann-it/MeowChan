using System;
using MeowChan.Http;

namespace MeowChan;

public partial class Config
{
    internal const int HttpDeadlineMinimumSeconds = 1;
    internal const int HttpHeaderDeadlineDefaultSeconds = HttpDeadlineSettings.HeaderDefaultSeconds;
    internal const int HttpHeaderDeadlineMaximumSeconds = 120;
    internal const int HttpOverallDeadlineDefaultSeconds = HttpDeadlineSettings.OverallDefaultSeconds;
    internal const int HttpOverallDeadlineMaximumSeconds = 600;
    internal const int HttpBodyIdleDeadlineDefaultSeconds = HttpDeadlineSettings.BodyIdleDefaultSeconds;
    internal const int HttpBodyIdleDeadlineMaximumSeconds = 300;

    public int HttpHeaderDeadlineSeconds { get; set; } = HttpHeaderDeadlineDefaultSeconds;
    public int HttpOverallDeadlineSeconds { get; set; } = HttpOverallDeadlineDefaultSeconds;
    public int HttpBodyIdleDeadlineSeconds { get; set; } = HttpBodyIdleDeadlineDefaultSeconds;

    private void ClampHttpDeadlines()
    {
        HttpHeaderDeadlineSeconds = Math.Clamp(HttpHeaderDeadlineSeconds, HttpDeadlineMinimumSeconds, HttpHeaderDeadlineMaximumSeconds);
        HttpOverallDeadlineSeconds = Math.Clamp(HttpOverallDeadlineSeconds, HttpDeadlineMinimumSeconds, HttpOverallDeadlineMaximumSeconds);
        HttpBodyIdleDeadlineSeconds = Math.Clamp(HttpBodyIdleDeadlineSeconds, HttpDeadlineMinimumSeconds, HttpBodyIdleDeadlineMaximumSeconds);
    }

    private void ValidateHttpDeadlines()
    {
        if (HttpHeaderDeadlineSeconds is < HttpDeadlineMinimumSeconds or > HttpHeaderDeadlineMaximumSeconds)
            throw new ArgumentOutOfRangeException(nameof(HttpHeaderDeadlineSeconds));
        if (HttpOverallDeadlineSeconds is < HttpDeadlineMinimumSeconds or > HttpOverallDeadlineMaximumSeconds)
            throw new ArgumentOutOfRangeException(nameof(HttpOverallDeadlineSeconds));
        if (HttpBodyIdleDeadlineSeconds is < HttpDeadlineMinimumSeconds or > HttpBodyIdleDeadlineMaximumSeconds)
            throw new ArgumentOutOfRangeException(nameof(HttpBodyIdleDeadlineSeconds));
    }

    internal void CopyHttpDeadlinesFrom(Config source)
    {
        HttpHeaderDeadlineSeconds = source.HttpHeaderDeadlineSeconds;
        HttpOverallDeadlineSeconds = source.HttpOverallDeadlineSeconds;
        HttpBodyIdleDeadlineSeconds = source.HttpBodyIdleDeadlineSeconds;
    }

    internal HttpDeadlineSettings GetHttpDeadlines() => new(TimeSpan.FromSeconds(HttpHeaderDeadlineSeconds),
        TimeSpan.FromSeconds(HttpOverallDeadlineSeconds), TimeSpan.FromSeconds(HttpBodyIdleDeadlineSeconds));
}

using System;
using System.Threading;
using MeowChan.Booru;

namespace MeowChan;

public partial class Config
{
    internal const int BooruSearchHistoryLimitDefault = BooruSearchMemoryLimits.DefaultHistory;
    internal const int BooruSearchHistoryLimitMinimum = 1;
    internal const int BooruSearchHistoryLimitMaximum = 64;
    internal const int BooruPinnedTagLimitDefault = BooruSearchMemoryLimits.DefaultPins;
    internal const int BooruPinnedTagLimitMinimum = 1;
    internal const int BooruPinnedTagLimitMaximum = 64;
    internal const int BooruSearchMemoryScopeLimitDefault = BooruSearchMemoryLimits.DefaultScopes;
    internal const int BooruSearchMemoryScopeLimitMinimum = 1;
    internal const int BooruSearchMemoryScopeLimitMaximum = 64;

    private BooruSearchMemoryLimits _booruSearchMemoryLimits = BooruSearchMemoryLimits.Default;

    public int BooruSearchHistoryLimit
    {
        get => GetBooruSearchMemoryLimits().History;
        set => SetBooruSearchMemoryLimits(GetBooruSearchMemoryLimits() with { History = value });
    }

    public int BooruPinnedTagLimit
    {
        get => GetBooruSearchMemoryLimits().Pins;
        set => SetBooruSearchMemoryLimits(GetBooruSearchMemoryLimits() with { Pins = value });
    }

    public int BooruSearchMemoryScopeLimit
    {
        get => GetBooruSearchMemoryLimits().Scopes;
        set => SetBooruSearchMemoryLimits(GetBooruSearchMemoryLimits() with { Scopes = value });
    }

    private BooruSearchMemoryLimits GetBooruSearchMemoryLimits() => Volatile.Read(ref _booruSearchMemoryLimits);

    private void SetBooruSearchMemoryLimits(BooruSearchMemoryLimits limits) => Volatile.Write(ref _booruSearchMemoryLimits, limits);

    internal BooruSearchMemoryLimits GetEffectiveBooruSearchMemoryLimits() => ClampBooruSearchMemoryLimits(GetBooruSearchMemoryLimits());

    private static BooruSearchMemoryLimits ClampBooruSearchMemoryLimits(BooruSearchMemoryLimits limits) => new(
        Math.Clamp(limits.History, BooruSearchHistoryLimitMinimum, BooruSearchHistoryLimitMaximum),
        Math.Clamp(limits.Pins, BooruPinnedTagLimitMinimum, BooruPinnedTagLimitMaximum),
        Math.Clamp(limits.Scopes, BooruSearchMemoryScopeLimitMinimum, BooruSearchMemoryScopeLimitMaximum));
}

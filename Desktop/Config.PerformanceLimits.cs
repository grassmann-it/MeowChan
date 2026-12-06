using System;

namespace MeowChan;

public partial class Config
{
    public const int PerfUnattributedReadMinutesDefault = 2;
    public const int PerfUnattributedReadMinutesMinimum = 1;
    public const int PerfUnattributedReadMinutesMaximum = 60;

    /// <summary>Consecutive full minutes at or above <see cref="PerfUnattributedReadThresholdMiB"/> before Performance diagnostics shows a sustained-read note.</summary>
    public int PerfUnattributedReadMinutes { get; set; } = PerfUnattributedReadMinutesDefault;
}

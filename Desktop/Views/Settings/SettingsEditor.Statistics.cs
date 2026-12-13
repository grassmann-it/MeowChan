using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Stats;

namespace MeowChan;

/// <summary>
/// The "Statistics" block of the Behavior page: I/O statistics and performance sampling settings with the same draft, validation,
/// discard and save behavior as every other row. Three dependent rows (background interval, retention days, persist interval) are
/// conditional rows (<c>settings-conditional</c>): they are hidden while their parent switch is off and, when revealed by search,
/// stay unavailable with a tooltip and help text saying why.
/// The saved values reach the statistics hub through the host's normal settings path (IoStatsOptions.FromConfig).
/// </summary>
public partial class SettingsEditor
{
    private decimal? _statsSampleIntervalMs, _statsHistorySamples, _statsBackgroundIntervalMs, _statsRetentionDays, _statsPersistIntervalMinutes, _statsMaxSources, _statsErrorHistoryEntries;
    private decimal? _perfSampleIntervalMs, _perfHistorySamples, _perfExportMinutes, _perfUnattributedReadThresholdMiB;
    private decimal? _perfBackgroundIntervalSeconds = Config.PerfBackgroundIntervalSecondsDefault;
    private bool _perfRecordInBackground = true;
    private decimal? _perfGraphMinutes = Config.PerfGraphMinutesDefault;
    private int _perfCpuDisplayIndex;
    private decimal? _perfUnattributedReadMinutes = Config.PerfUnattributedReadMinutesDefault;
    private bool _statsTrayTooltip = true, _statsTrayMenu = true, _statsPersist = true;

    public string StatisticsTitle => Texts.T("stats.settings.title");
    public string StatisticsIntro => Texts.T("stats.settings.intro");

    public decimal? StatsSampleIntervalMs { get => _statsSampleIntervalMs; set => SetField(ref _statsSampleIntervalMs, value, nameof(StatsSampleIntervalMs)); }
    public decimal? StatsHistorySamples { get => _statsHistorySamples; set => SetField(ref _statsHistorySamples, value, nameof(StatsHistorySamples)); }
    public decimal? StatsBackgroundIntervalMs { get => _statsBackgroundIntervalMs; set => SetField(ref _statsBackgroundIntervalMs, value, nameof(StatsBackgroundIntervalMs)); }
    public decimal? StatsRetentionDays { get => _statsRetentionDays; set => SetField(ref _statsRetentionDays, value, nameof(StatsRetentionDays)); }
    public decimal? StatsPersistIntervalMinutes { get => _statsPersistIntervalMinutes; set => SetField(ref _statsPersistIntervalMinutes, value, nameof(StatsPersistIntervalMinutes)); }
    public decimal? StatsMaxSources { get => _statsMaxSources; set => SetField(ref _statsMaxSources, value, nameof(StatsMaxSources)); }
    public decimal? StatsErrorHistoryEntries { get => _statsErrorHistoryEntries; set => SetField(ref _statsErrorHistoryEntries, value, nameof(StatsErrorHistoryEntries)); }
    public decimal? PerfSampleIntervalMs { get => _perfSampleIntervalMs; set => SetField(ref _perfSampleIntervalMs, value, nameof(PerfSampleIntervalMs)); }
    public decimal? PerfBackgroundIntervalSeconds
    {
        get => _perfBackgroundIntervalSeconds;
        set => SetField(ref _perfBackgroundIntervalSeconds, value, nameof(PerfBackgroundIntervalSeconds));
    }

    public bool PerfRecordInBackground
    {
        get => _perfRecordInBackground;
        set => SetField(ref _perfRecordInBackground, value, nameof(PerfRecordInBackground));
    }

    public decimal? PerfHistorySamples { get => _perfHistorySamples; set => SetField(ref _perfHistorySamples, value, nameof(PerfHistorySamples)); }
    public decimal? PerfGraphMinutes { get => _perfGraphMinutes; set => SetField(ref _perfGraphMinutes, value, nameof(PerfGraphMinutes)); }
    public int PerfCpuDisplayIndex { get => _perfCpuDisplayIndex; set => SetField(ref _perfCpuDisplayIndex, value, nameof(PerfCpuDisplayIndex)); }

    public string PerfCpuDisplayLabel => Texts.T("perf.settings.cpuDisplay");
    public string PerfCpuDisplayHint => Texts.T("perf.cpu.explanation");
    public string PerfCpuAllCoresLabel => Texts.T("perf.settings.allCores");
    public string PerfCpuOneCoreLabel => Texts.T("perf.settings.oneCore");
    public IReadOnlyList<string> PerfCpuDisplayChoices => new[] { PerfCpuAllCoresLabel, PerfCpuOneCoreLabel };
    public string PerfGraphMinutesLabel => Texts.T("perf.settings.graphMinutes");
    public string PerfGraphMinutesHint => Texts.T("perf.settings.graphMinutes.hint") + " "
        + DefaultAndRange(ResetDefaults.Values.PerfGraphMinutes, Config.PerfGraphMinutesMinimum, Config.PerfGraphMinutesMaximum);
    public string PerfGraphOneMinuteLabel => GraphPresetLabel(1);
    public string PerfGraphSixMinutesLabel => GraphPresetLabel(6);
    public string PerfGraphThirtyMinutesLabel => GraphPresetLabel(30);

    private static string GraphPresetLabel(int minutes) => Texts.T("perf.settings.graphMinutes.preset", minutes.ToString(Texts.Culture));

    private void OnPerfGraphPresetClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string value } || !int.TryParse(value, out int minutes)) return;
        PerfGraphMinutes = minutes;
        ResetNumber(PerfGraphMinutesInput, minutes);
    }

    public decimal? PerfExportMinutes { get => _perfExportMinutes; set => SetField(ref _perfExportMinutes, value, nameof(PerfExportMinutes)); }
    public decimal? PerfUnattributedReadThresholdMiB { get => _perfUnattributedReadThresholdMiB; set => SetField(ref _perfUnattributedReadThresholdMiB, value, nameof(PerfUnattributedReadThresholdMiB)); }
    public decimal? PerfUnattributedReadMinutes { get => _perfUnattributedReadMinutes; set => SetField(ref _perfUnattributedReadMinutes, value, nameof(PerfUnattributedReadMinutes)); }

    public bool StatsTrayTooltip
    {
        get => _statsTrayTooltip;
        set { SetField(ref _statsTrayTooltip, value, nameof(StatsTrayTooltip)); RaiseStatisticsDependencyChanged(); }
    }

    public bool StatsTrayMenu { get => _statsTrayMenu; set => SetField(ref _statsTrayMenu, value, nameof(StatsTrayMenu)); }

    public bool StatsPersist
    {
        get => _statsPersist;
        set { SetField(ref _statsPersist, value, nameof(StatsPersist)); RaiseStatisticsDependencyChanged(); }
    }

    // Dependencies. A dependent row is hidden as a conditional row (settings-conditional) while its parent switch is off
    // and disabled if revealed by search; its tooltip (also on a disabled control) and its help text name the switch.
    // The tip is null while the row is available, so no empty tooltip appears.
    public bool StatsRetentionDaysEnabled => StatsPersist;
    public bool StatsPersistIntervalMinutesEnabled => StatsPersist;
    public bool StatsBackgroundIntervalMsEnabled => StatsTrayTooltip;
    private string StatsPersistReason => Texts.T("stats.settings.needsOption", StatsPersistLabel);
    private string StatsTrayTooltipReason => Texts.T("stats.settings.needsOption", StatsTrayTooltipLabel);
    public string? StatsRetentionDaysReason => StatsPersist ? null : StatsPersistReason;
    public string? StatsPersistIntervalMinutesReason => StatsPersist ? null : StatsPersistReason;
    public string? StatsBackgroundIntervalMsReason => StatsTrayTooltip ? null : StatsTrayTooltipReason;

    public string StatsSampleIntervalMsLabel => Texts.T("stats.settings.sampleInterval");
    public string StatsHistorySamplesLabel => Texts.T("stats.settings.historySamples");
    public string StatsBackgroundIntervalMsLabel => Texts.T("stats.settings.backgroundInterval");
    public string StatsTrayTooltipLabel => Texts.T("stats.settings.trayTooltip");
    public string StatsTrayMenuLabel => Texts.T("stats.settings.trayMenu");
    public string StatsPersistLabel => Texts.T("stats.settings.persist");
    public string StatsRetentionDaysLabel => Texts.T("stats.settings.retentionDays");
    public string StatsPersistIntervalMinutesLabel => Texts.T("stats.settings.persistInterval");
    public string StatsMaxSourcesLabel => Texts.T("stats.settings.maxSources");
    public string StatsErrorHistoryEntriesLabel => Texts.T("stats.settings.errorHistory");
    public string PerfSampleIntervalMsLabel => Texts.T("perf.settings.sampleInterval");
    public string PerfBackgroundIntervalSecondsLabel => Texts.T("perf.settings.backgroundInterval");
    public string PerfRecordInBackgroundLabel => Texts.T("perf.settings.recordInBackground");
    public string PerfHistorySamplesLabel => Texts.T("perf.settings.historySamples");
    public string PerfExportMinutesLabel => Texts.T("perf.settings.exportMinutes");
    public string PerfUnattributedReadThresholdMiBLabel => Texts.T("perf.settings.unattributedRead");
    public string PerfUnattributedReadMinutesLabel => Texts.T("perf.settings.unattributedReadMinutes");

    public string StatsSampleIntervalMsHint => Texts.T("stats.settings.sampleIntervalHint", Config.StatsSampleIntervalMsMinimum, Config.StatsSampleIntervalMsMaximum)
        + " " + Texts.T("settings.booruList.default", ResetDefaults.Values.StatsSampleIntervalMs);
    public string StatsHistorySamplesHint => Texts.T("stats.settings.historySamplesHint", Config.StatsHistorySamplesMinimum, Config.StatsHistorySamplesMaximum)
        + " " + Texts.T("settings.booruList.default", ResetDefaults.Values.StatsHistorySamples);
    public string StatsBackgroundIntervalMsHint => Texts.T("stats.settings.backgroundIntervalHint", Config.StatsBackgroundIntervalMsMinimum, Config.StatsBackgroundIntervalMsMaximum)
        + " " + Texts.T("settings.booruList.default", ResetDefaults.Values.StatsBackgroundIntervalMs);
    public string StatsTrayTooltipHint => IoStatsSettingsTexts.TrayTooltipHint(OperatingSystem.IsLinux());
    public string StatsTrayMenuHint => Texts.T("stats.settings.trayMenuHint");
    public string StatsPersistHint => Texts.T("stats.settings.persistHint");
    public string StatsRetentionDaysHint => Texts.T("stats.settings.retentionDaysHint", Config.StatsRetentionDaysMinimum, Config.StatsRetentionDaysMaximum)
        + " " + Texts.T("settings.booruList.default", ResetDefaults.Values.StatsRetentionDays);
    public string StatsPersistIntervalMinutesHint => Texts.T("stats.settings.persistIntervalHint", Config.StatsPersistIntervalMinutesMinimum, Config.StatsPersistIntervalMinutesMaximum)
        + " " + Texts.T("settings.booruList.default", ResetDefaults.Values.StatsPersistIntervalMinutes);
    public string StatsMaxSourcesHint => Texts.T("stats.settings.maxSourcesHint", Config.StatsMaxSourcesMinimum, Config.StatsMaxSourcesMaximum)
        + " " + Texts.T("settings.booruList.default", ResetDefaults.Values.StatsMaxSources);
    public string StatsErrorHistoryEntriesHint => Texts.T("stats.settings.errorHistoryHint", Config.StatsErrorHistoryEntriesMinimum, Config.StatsErrorHistoryEntriesMaximum)
        + " " + Texts.T("settings.booruList.default", ResetDefaults.Values.StatsErrorHistoryEntries);
    public string PerfSampleIntervalMsHint => Texts.T("perf.settings.sampleInterval.hint") + " "
        + DefaultAndRange(ResetDefaults.Values.PerfSampleIntervalMs, Config.PerfSampleIntervalMsMinimum, Config.PerfSampleIntervalMsMaximum);
    public string PerfBackgroundIntervalSecondsHint => Texts.T("perf.settings.backgroundInterval.hint",
        Config.PerfBackgroundIntervalSecondsDefault, Config.PerfBackgroundIntervalSecondsMinimum, Config.PerfBackgroundIntervalSecondsMaximum);
    public string PerfRecordInBackgroundHint => Texts.T("perf.settings.recordInBackground.hint");
    public string PerfHistorySamplesHint => Texts.T("perf.settings.historySamples.hint") + " "
        + DefaultAndRange(ResetDefaults.Values.PerfHistorySamples, Config.PerfHistorySamplesMinimum, Config.PerfHistorySamplesMaximum);
    public string PerfExportMinutesHint => Texts.T("perf.settings.exportMinutes.hint") + " "
        + DefaultAndRange(ResetDefaults.Values.PerfExportMinutes, Config.PerfExportMinutesMinimum, Config.PerfExportMinutesMaximum);
    public string PerfUnattributedReadThresholdMiBHint => Texts.T("perf.settings.unattributedRead.hint") + " "
        + DefaultAndRange(ResetDefaults.Values.PerfUnattributedReadThresholdMiB, Config.PerfUnattributedReadThresholdMiBMinimum, Config.PerfUnattributedReadThresholdMiBMaximum, "MiB/min");
    public string PerfUnattributedReadMinutesHint => Texts.T("perf.settings.unattributedReadMinutes.hint",
        Config.PerfUnattributedReadMinutesDefault, Config.PerfUnattributedReadMinutesMinimum, Config.PerfUnattributedReadMinutesMaximum);

    // Assistive-technology help: the unit, the hint with its range and, while the row is unavailable, the reason.
    private string StatisticsHelp(string field, string unitKey, string hint, string? reason)
        => FieldHelp(field, Texts.T(unitKey) + ". " + hint + (reason == null ? string.Empty : " " + reason));
    public string StatsSampleIntervalMsHelp => StatisticsHelp(nameof(StatsSampleIntervalMsInput), "stats.settings.unitMs", StatsSampleIntervalMsHint, null);
    public string StatsHistorySamplesHelp => StatisticsHelp(nameof(StatsHistorySamplesInput), "stats.settings.unitReadings", StatsHistorySamplesHint, null);
    public string StatsBackgroundIntervalMsHelp => StatisticsHelp(nameof(StatsBackgroundIntervalMsInput), "stats.settings.unitMs", StatsBackgroundIntervalMsHint, StatsBackgroundIntervalMsReason);
    public string StatsRetentionDaysHelp => StatisticsHelp(nameof(StatsRetentionDaysInput), "stats.settings.unitDays", StatsRetentionDaysHint, StatsRetentionDaysReason);
    public string StatsPersistIntervalMinutesHelp => StatisticsHelp(nameof(StatsPersistIntervalMinutesInput), "settings.unitMinutes", StatsPersistIntervalMinutesHint, StatsPersistIntervalMinutesReason);
    public string StatsMaxSourcesHelp => StatisticsHelp(nameof(StatsMaxSourcesInput), "stats.settings.unitSources", StatsMaxSourcesHint, null);
    public string StatsErrorHistoryEntriesHelp => StatisticsHelp(nameof(StatsErrorHistoryEntriesInput), "stats.settings.unitErrors", StatsErrorHistoryEntriesHint, null);
    public string PerfSampleIntervalMsHelp => StatisticsHelp(nameof(PerfSampleIntervalMsInput), "stats.settings.unitMs", PerfSampleIntervalMsHint + " " + Texts.T("perf.settings.sampleInterval.help"), null);
    public string PerfBackgroundIntervalSecondsHelp => StatisticsHelp(nameof(PerfBackgroundIntervalSecondsInput),
        "settings.unitSeconds", PerfBackgroundIntervalSecondsHint, null);
    public string PerfHistorySamplesHelp => StatisticsHelp(nameof(PerfHistorySamplesInput), "stats.settings.unitReadings", PerfHistorySamplesHint + " " + Texts.T("perf.settings.historySamples.help"), null);
    public string PerfGraphMinutesHelp => StatisticsHelp(nameof(PerfGraphMinutesInput), "settings.unitMinutes", PerfGraphMinutesHint, null);
    public string PerfExportMinutesHelp => StatisticsHelp(nameof(PerfExportMinutesInput), "settings.unitMinutes", PerfExportMinutesHint + " " + Texts.T("perf.settings.exportMinutes.help"), null);
    public string PerfUnattributedReadThresholdMiBHelp => StatisticsHelp(nameof(PerfUnattributedReadThresholdMiBInput), "settings.unitMiBPerMinute", PerfUnattributedReadThresholdMiBHint, null);
    public string PerfUnattributedReadMinutesHelp => StatisticsHelp(nameof(PerfUnattributedReadMinutesInput), "settings.unitMinutes", PerfUnattributedReadMinutesHint, null);

    private static readonly string[] StatisticsHelpProperties =
    {
        nameof(StatsSampleIntervalMsHelp), nameof(StatsHistorySamplesHelp), nameof(StatsBackgroundIntervalMsHelp),
        nameof(StatsRetentionDaysHelp), nameof(StatsPersistIntervalMinutesHelp), nameof(StatsMaxSourcesHelp), nameof(StatsErrorHistoryEntriesHelp),
        nameof(PerfBackgroundIntervalSecondsHelp),
        nameof(PerfGraphMinutesHelp), nameof(PerfSampleIntervalMsHelp), nameof(PerfHistorySamplesHelp), nameof(PerfExportMinutesHelp), nameof(PerfUnattributedReadThresholdMiBHelp), nameof(PerfUnattributedReadMinutesHelp)
    };

    private static readonly string[] StatisticsTextProperties =
    {
        nameof(StatisticsTitle), nameof(StatisticsIntro),
        nameof(PerfCpuDisplayLabel), nameof(PerfCpuDisplayHint), nameof(PerfCpuDisplayChoices), nameof(PerfCpuAllCoresLabel), nameof(PerfCpuOneCoreLabel),
        nameof(PerfBackgroundIntervalSecondsLabel), nameof(PerfBackgroundIntervalSecondsHint),
        nameof(PerfRecordInBackgroundLabel), nameof(PerfRecordInBackgroundHint),
        nameof(PerfGraphMinutesLabel), nameof(PerfGraphMinutesHint),
        nameof(PerfGraphOneMinuteLabel), nameof(PerfGraphSixMinutesLabel), nameof(PerfGraphThirtyMinutesLabel),
        nameof(StatsSampleIntervalMsLabel), nameof(StatsHistorySamplesLabel), nameof(StatsBackgroundIntervalMsLabel), nameof(StatsTrayTooltipLabel),
        nameof(StatsTrayMenuLabel), nameof(StatsPersistLabel), nameof(StatsRetentionDaysLabel), nameof(StatsPersistIntervalMinutesLabel), nameof(StatsMaxSourcesLabel), nameof(StatsErrorHistoryEntriesLabel),
        nameof(PerfSampleIntervalMsLabel), nameof(PerfHistorySamplesLabel), nameof(PerfExportMinutesLabel), nameof(PerfUnattributedReadThresholdMiBLabel), nameof(PerfUnattributedReadMinutesLabel),
        nameof(StatsSampleIntervalMsHint), nameof(StatsHistorySamplesHint), nameof(StatsBackgroundIntervalMsHint), nameof(StatsTrayTooltipHint),
        nameof(StatsTrayMenuHint), nameof(StatsPersistHint), nameof(StatsRetentionDaysHint), nameof(StatsPersistIntervalMinutesHint), nameof(StatsMaxSourcesHint), nameof(StatsErrorHistoryEntriesHint),
        nameof(PerfSampleIntervalMsHint), nameof(PerfHistorySamplesHint), nameof(PerfExportMinutesHint), nameof(PerfUnattributedReadThresholdMiBHint), nameof(PerfUnattributedReadMinutesHint),
        nameof(StatsRetentionDaysReason), nameof(StatsPersistIntervalMinutesReason), nameof(StatsBackgroundIntervalMsReason)
    };

    private void Raise(IEnumerable<string> properties)
    {
        if (_isClosed) return;
        foreach (string property in properties) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }

    private void RaiseStatisticsDependencyChanged() => Raise(new[]
    {
        nameof(StatsRetentionDaysEnabled), nameof(StatsPersistIntervalMinutesEnabled), nameof(StatsBackgroundIntervalMsEnabled),
        nameof(StatsRetentionDaysReason), nameof(StatsPersistIntervalMinutesReason), nameof(StatsBackgroundIntervalMsReason)
    }.Concat(StatisticsHelpProperties));

    /// <summary>A language change refreshes text only; it is not a change of any value.</summary>
    private void RaiseStatisticsTextsChanged() => Raise(StatisticsTextProperties.Concat(StatisticsHelpProperties));

    private void NotifyStatisticsHelpChanged() => Raise(StatisticsHelpProperties);

    /// <summary>Loads the statistics and performance values from <paramref name="config"/> into the draft and the inputs (start, discard, after a save).</summary>
    private void LoadStatisticsDraft(Config config)
    {
        StatsSampleIntervalMs = config.StatsSampleIntervalMs;
        StatsHistorySamples = config.StatsHistorySamples;
        StatsBackgroundIntervalMs = config.StatsBackgroundIntervalMs;
        StatsTrayTooltip = config.StatsTrayTooltip;
        StatsTrayMenu = config.StatsTrayMenu;
        StatsHeaderIcons = config.StatsHeaderIcons;
        StatsHeaderMonitorShown = !IoStatsDisplay.HeaderIsOff(config.StatsHeaderGraph);
        StatsPersist = config.StatsPersist;
        StatsRetentionDays = config.StatsRetentionDays;
        StatsPersistIntervalMinutes = config.StatsPersistIntervalMinutes;
        StatsMaxSources = config.StatsMaxSources;
        StatsErrorHistoryEntries = config.StatsErrorHistoryEntries;
        PerfSampleIntervalMs = config.PerfSampleIntervalMs;
        PerfBackgroundIntervalSeconds = config.PerfBackgroundIntervalSeconds;
        PerfRecordInBackground = config.PerfRecordInBackground;
        PerfHistorySamples = config.PerfHistorySamples;
        PerfGraphMinutes = config.PerfGraphMinutes;
        PerfCpuDisplayIndex = config.PerfCpuSingleCore ? 1 : 0;
        PerfExportMinutes = config.PerfExportMinutes;
        PerfUnattributedReadThresholdMiB = config.PerfUnattributedReadThresholdMiB;
        PerfUnattributedReadMinutes = config.PerfUnattributedReadMinutes;
        ResetNumber(StatsSampleIntervalMsInput, StatsSampleIntervalMs.Value);
        ResetNumber(StatsHistorySamplesInput, StatsHistorySamples.Value);
        ResetNumber(StatsBackgroundIntervalMsInput, StatsBackgroundIntervalMs.Value);
        ResetNumber(StatsRetentionDaysInput, StatsRetentionDays.Value);
        ResetNumber(StatsPersistIntervalMinutesInput, StatsPersistIntervalMinutes.Value);
        ResetNumber(StatsMaxSourcesInput, StatsMaxSources.Value);
        ResetNumber(StatsErrorHistoryEntriesInput, StatsErrorHistoryEntries.Value);
        ResetNumber(PerfSampleIntervalMsInput, PerfSampleIntervalMs.Value);
        ResetNumber(PerfBackgroundIntervalSecondsInput, PerfBackgroundIntervalSeconds.Value);
        ResetNumber(PerfHistorySamplesInput, PerfHistorySamples.Value);
        ResetNumber(PerfGraphMinutesInput, PerfGraphMinutes.Value);
        ResetNumber(PerfExportMinutesInput, PerfExportMinutes.Value);
        ResetNumber(PerfUnattributedReadThresholdMiBInput, PerfUnattributedReadThresholdMiB.Value);
        ResetNumber(PerfUnattributedReadMinutesInput, PerfUnattributedReadMinutes.Value);
    }

    /// <summary>Copies the draft into the candidate. A row that is unavailable keeps its draft when that is valid and the saved value otherwise.</summary>
    private void ApplyStatisticsDraft(Config candidate, Config saved)
    {
        candidate.StatsSampleIntervalMs = GetInteger(StatsSampleIntervalMs, StatsSampleIntervalMsLabel, Config.StatsSampleIntervalMsMinimum, Config.StatsSampleIntervalMsMaximum);
        candidate.StatsHistorySamples = GetInteger(StatsHistorySamples, StatsHistorySamplesLabel, Config.StatsHistorySamplesMinimum, Config.StatsHistorySamplesMaximum);
        candidate.StatsBackgroundIntervalMs = StatisticsNumber(StatsBackgroundIntervalMs, StatsBackgroundIntervalMsLabel, Config.StatsBackgroundIntervalMsMinimum, Config.StatsBackgroundIntervalMsMaximum, StatsBackgroundIntervalMsEnabled, saved.StatsBackgroundIntervalMs);
        candidate.StatsTrayTooltip = StatsTrayTooltip;
        candidate.StatsTrayMenu = StatsTrayMenu;
        candidate.StatsHeaderIcons = StatsHeaderIcons;
        candidate.StatsPersist = StatsPersist;
        candidate.StatsRetentionDays = StatisticsNumber(StatsRetentionDays, StatsRetentionDaysLabel, Config.StatsRetentionDaysMinimum, Config.StatsRetentionDaysMaximum, StatsRetentionDaysEnabled, saved.StatsRetentionDays);
        candidate.StatsPersistIntervalMinutes = StatisticsNumber(StatsPersistIntervalMinutes, StatsPersistIntervalMinutesLabel, Config.StatsPersistIntervalMinutesMinimum, Config.StatsPersistIntervalMinutesMaximum, StatsPersistIntervalMinutesEnabled, saved.StatsPersistIntervalMinutes);
        candidate.StatsMaxSources = GetInteger(StatsMaxSources, StatsMaxSourcesLabel, Config.StatsMaxSourcesMinimum, Config.StatsMaxSourcesMaximum);
        candidate.StatsErrorHistoryEntries = GetInteger(StatsErrorHistoryEntries, StatsErrorHistoryEntriesLabel, Config.StatsErrorHistoryEntriesMinimum, Config.StatsErrorHistoryEntriesMaximum);
        candidate.PerfSampleIntervalMs = GetInteger(PerfSampleIntervalMs, PerfSampleIntervalMsLabel, Config.PerfSampleIntervalMsMinimum, Config.PerfSampleIntervalMsMaximum);
        candidate.PerfBackgroundIntervalSeconds = GetInteger(PerfBackgroundIntervalSeconds, PerfBackgroundIntervalSecondsLabel,
            Config.PerfBackgroundIntervalSecondsMinimum, Config.PerfBackgroundIntervalSecondsMaximum);
        candidate.PerfRecordInBackground = PerfRecordInBackground;
        candidate.PerfHistorySamples = GetInteger(PerfHistorySamples, PerfHistorySamplesLabel, Config.PerfHistorySamplesMinimum, Config.PerfHistorySamplesMaximum);
        candidate.PerfGraphMinutes = GetInteger(PerfGraphMinutes, PerfGraphMinutesLabel, Config.PerfGraphMinutesMinimum, Config.PerfGraphMinutesMaximum);
        candidate.PerfCpuSingleCore = PerfCpuDisplayIndex == 1;
        candidate.PerfExportMinutes = GetInteger(PerfExportMinutes, PerfExportMinutesLabel, Config.PerfExportMinutesMinimum, Config.PerfExportMinutesMaximum);
        candidate.PerfUnattributedReadThresholdMiB = GetInteger(PerfUnattributedReadThresholdMiB, PerfUnattributedReadThresholdMiBLabel,
            Config.PerfUnattributedReadThresholdMiBMinimum, Config.PerfUnattributedReadThresholdMiBMaximum);
        candidate.PerfUnattributedReadMinutes = GetInteger(PerfUnattributedReadMinutes, PerfUnattributedReadMinutesLabel,
            Config.PerfUnattributedReadMinutesMinimum, Config.PerfUnattributedReadMinutesMaximum);
    }

    private static int StatisticsNumber(decimal? draft, string label, int minimum, int maximum, bool enabled, int saved)
    {
        if (enabled) return GetInteger(draft, label, minimum, maximum);
        bool valid = draft.HasValue && draft >= minimum && draft <= maximum && decimal.Truncate(draft.Value) == draft.Value;
        return valid ? decimal.ToInt32(draft!.Value) : saved;
    }

    /// <summary>False for a numeric row that is unavailable: its text is not validated, because the user cannot correct it there.</summary>
    private bool IsStatisticsFieldActive(Control input) => input.IsEnabled;

    internal IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> StatisticsNumericFields()
    {
        yield return (StatsSampleIntervalMsInput, StatsSampleIntervalMs, StatsSampleIntervalMsLabel, Texts.T("stats.settings.unitMs"),
            Config.StatsSampleIntervalMsMinimum, Config.StatsSampleIntervalMsMaximum, true);
        yield return (StatsHistorySamplesInput, StatsHistorySamples, StatsHistorySamplesLabel, Texts.T("stats.settings.unitReadings"),
            Config.StatsHistorySamplesMinimum, Config.StatsHistorySamplesMaximum, true);
        yield return (StatsBackgroundIntervalMsInput, StatsBackgroundIntervalMs, StatsBackgroundIntervalMsLabel, Texts.T("stats.settings.unitMs"),
            Config.StatsBackgroundIntervalMsMinimum, Config.StatsBackgroundIntervalMsMaximum, true);
        yield return (StatsRetentionDaysInput, StatsRetentionDays, StatsRetentionDaysLabel, Texts.T("stats.settings.unitDays"),
            Config.StatsRetentionDaysMinimum, Config.StatsRetentionDaysMaximum, true);
        yield return (StatsPersistIntervalMinutesInput, StatsPersistIntervalMinutes, StatsPersistIntervalMinutesLabel, Texts.T("settings.unitMinutes"),
            Config.StatsPersistIntervalMinutesMinimum, Config.StatsPersistIntervalMinutesMaximum, true);
        yield return (StatsMaxSourcesInput, StatsMaxSources, StatsMaxSourcesLabel, Texts.T("stats.settings.unitSources"),
            Config.StatsMaxSourcesMinimum, Config.StatsMaxSourcesMaximum, true);
        yield return (StatsErrorHistoryEntriesInput, StatsErrorHistoryEntries, StatsErrorHistoryEntriesLabel, Texts.T("stats.settings.unitErrors"),
            Config.StatsErrorHistoryEntriesMinimum, Config.StatsErrorHistoryEntriesMaximum, true);
        yield return (PerfSampleIntervalMsInput, PerfSampleIntervalMs, PerfSampleIntervalMsLabel, Texts.T("stats.settings.unitMs"),
            Config.PerfSampleIntervalMsMinimum, Config.PerfSampleIntervalMsMaximum, true);
        yield return (PerfBackgroundIntervalSecondsInput, PerfBackgroundIntervalSeconds, PerfBackgroundIntervalSecondsLabel,
            Texts.T("settings.unitSeconds"), Config.PerfBackgroundIntervalSecondsMinimum, Config.PerfBackgroundIntervalSecondsMaximum, true);
        yield return (PerfHistorySamplesInput, PerfHistorySamples, PerfHistorySamplesLabel, Texts.T("stats.settings.unitReadings"),
            Config.PerfHistorySamplesMinimum, Config.PerfHistorySamplesMaximum, true);
        yield return (PerfGraphMinutesInput, PerfGraphMinutes, PerfGraphMinutesLabel, Texts.T("settings.unitMinutes"),
            Config.PerfGraphMinutesMinimum, Config.PerfGraphMinutesMaximum, true);
        yield return (PerfExportMinutesInput, PerfExportMinutes, PerfExportMinutesLabel, Texts.T("settings.unitMinutes"),
            Config.PerfExportMinutesMinimum, Config.PerfExportMinutesMaximum, true);
        yield return (PerfUnattributedReadThresholdMiBInput, PerfUnattributedReadThresholdMiB, PerfUnattributedReadThresholdMiBLabel, Texts.T("settings.unitMiBPerMinute"),
            Config.PerfUnattributedReadThresholdMiBMinimum, Config.PerfUnattributedReadThresholdMiBMaximum, true);
        yield return (PerfUnattributedReadMinutesInput, PerfUnattributedReadMinutes, PerfUnattributedReadMinutesLabel, Texts.T("settings.unitMinutes"),
            Config.PerfUnattributedReadMinutesMinimum, Config.PerfUnattributedReadMinutesMaximum, true);
    }
}

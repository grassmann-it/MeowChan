using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop;

/// <summary>Path-free failure reason returned by <see cref="SettingsTransfer.TryImport(ReadOnlySpan{byte})"/>.</summary>
public enum SettingsImportError
{
    None,
    TooLarge,
    InvalidJson,
    UnsupportedSchema,
    OutOfRange
}

/// <summary>Outcome of parsing, validating and migrating a portable settings document.</summary>
public sealed record SettingsImportResult(Config? Settings, SettingsImportError Error)
{
    public bool IsSuccess => Error == SettingsImportError.None && Settings != null;
    public IReadOnlyList<string> SkippedPaths { get; init; } = [];
}

/// <summary>The portable keys this file supplied, in the order needed by Config's layout aliases.</summary>
internal sealed class ImportedSettingsFields(JsonPropertyInfo[] fields)
{
    internal int Count => fields.Length;
    internal bool Contains(string key) => fields.Any(field => field.Name == key);

    internal void Apply(Config source, Config target, bool includeDownloadPath = true)
    {
        foreach (JsonPropertyInfo field in fields)
        {
            if (!includeDownloadPath && field.Name == nameof(Config.DownloadPath)) continue;
            field.Set!(target, field.Get!(source));
        }
    }

    /// <summary>Keeps the imported value when opening the form represented it at less precision or through a compatibility setting.</summary>
    internal void RestoreUnedited(Config imported, JsonObject initialForm, Config edited)
    {
        JsonObject currentForm = SettingsTransfer.SerializeSnapshot(edited);
        foreach (JsonPropertyInfo field in fields)
        {
            if (JsonNode.DeepEquals(initialForm[field.Name], currentForm[field.Name]))
                field.Set!(edited, field.Get!(imported));
        }
    }
}

/// <summary>Builds and validates portable, non-destructive settings exports and imports. File I/O belongs to the UI caller.</summary>
public static class SettingsTransfer
{
    private const string ExportedByPrefix = "MeowChan ";
    private const int SupportedSchemaVersion = 1;

    /// <summary>Fixed byte limit for imported settings documents (4 MiB, aligned with <see cref="Config"/> read bounds).</summary>
    public const int MaxImportBytes = 4 * 1024 * 1024;

    private static readonly string[] ForeignSchemaMarkers = ["$schema", "apiVersion", "kind"];
    private static readonly Lazy<HashSet<string>> KnownPortableSettingKeys = new(BuildKnownPortableSettingKeys);
    private static readonly Lazy<Dictionary<string, JsonPropertyInfo>> ConfigPropertiesByName = new(BuildConfigPropertiesByName);

    /// <summary>
    /// Returns the current settings in the same JSON shape as <see cref="Config"/> serialization, with
    /// profile-local, runtime, consent and window-state fields removed. The input is not changed.
    /// </summary>
    public static JsonObject Export(Config source) => Export(source, ProductVersion());

    /// <summary>
    /// Returns an export using an explicit product version. Build metadata after '+' is not part of the displayed version.
    /// </summary>
    public static JsonObject Export(Config source, string productVersion)
        => Export(source, productVersion, SerializeSnapshot);

    // Per-call seam for observing the serialization boundary (including failures), without global test state.
    internal static JsonObject Export(Config source, string productVersion, Func<Config, JsonObject> serializeSnapshot)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(serializeSnapshot);
        string version = NormalizeProductVersion(productVersion);

        JsonObject document = serializeSnapshot(CreatePortableSnapshot(source));
        foreach (string key in ExcludedKeys)
            document.Remove(key);

        // SchemaVersion remains the Config schema marker so the document can be read by the existing settings serializer.
        // Older profile serializers omitted these false values. A current export carries
        // them explicitly so it can also turn the corresponding target preferences off.
        document.TryAdd(nameof(Config.FollowSystemAccent), false);
        document.TryAdd(nameof(Config.ArchiveThreadListRight), false);
        document["ExportedBy"] = ExportedByPrefix + version;
        return document;
    }

    /// <summary>
    /// Strictly parses, validates and migrates a portable settings JSON string into a detached <see cref="Config"/>
    /// snapshot without reading or mutating any profile file.
    /// </summary>
    public static SettingsImportResult TryImport(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (Encoding.UTF8.GetByteCount(json) > MaxImportBytes)
            return new(null, SettingsImportError.TooLarge);
        return TryImport(Encoding.UTF8.GetBytes(json));
    }

    /// <summary>
    /// Strictly parses, validates and migrates a UTF-8 portable settings JSON document into a detached <see cref="Config"/>
    /// snapshot. Profile-local keys from <see cref="ExcludedKeys"/> are discarded; invalid schemas, wrong JSON types,
    /// invalid shortcut schemas and out-of-range values are rejected with path-free error codes.
    /// </summary>
    public static SettingsImportResult TryImport(ReadOnlySpan<byte> utf8Json)
    {
        if (utf8Json.Length > MaxImportBytes)
            return new(null, SettingsImportError.TooLarge);

        // Strip a leading UTF-8 BOM if present while keeping the raw byte limit above authoritative.
        if (utf8Json.Length >= 3 && utf8Json[0] == 0xEF && utf8Json[1] == 0xBB && utf8Json[2] == 0xBF)
            utf8Json = utf8Json[3..];

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(utf8Json.ToArray(), new JsonDocumentOptions { AllowDuplicateProperties = false });
        }
        catch (JsonException)
        {
            return new(null, SettingsImportError.InvalidJson);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(null, SettingsImportError.InvalidJson);

            if (root.TryGetProperty(nameof(Config.SchemaVersion), out JsonElement schemaElement))
            {
                if (schemaElement.ValueKind != JsonValueKind.Number)
                    return new(null, SettingsImportError.InvalidJson);
                if (!schemaElement.TryGetInt32(out int schemaVersion) || schemaVersion != SupportedSchemaVersion)
                    return new(null, SettingsImportError.UnsupportedSchema);
            }

            foreach (string marker in ForeignSchemaMarkers)
            {
                if (root.TryGetProperty(marker, out _))
                    return new(null, SettingsImportError.UnsupportedSchema);
            }

            bool isPre110Export = false;
            if (root.TryGetProperty("ExportedBy", out JsonElement exportedByElement))
            {
                if (exportedByElement.ValueKind != JsonValueKind.String)
                    return new(null, SettingsImportError.UnsupportedSchema);
                string producer = exportedByElement.GetString()!;
                if (!producer.StartsWith(ExportedByPrefix, StringComparison.Ordinal))
                    return new(null, SettingsImportError.UnsupportedSchema);
                string versionPart = producer[ExportedByPrefix.Length..].Split(new[] { '-', '+' }, 2)[0].Trim();
                if (Version.TryParse(versionPart, out Version? parsedVersion) && parsedVersion < new Version(1, 1, 0))
                    isPre110Export = true;
            }

            HashSet<string> knownKeys = KnownPortableSettingKeys.Value;
            Dictionary<string, JsonPropertyInfo> properties = ConfigPropertiesByName.Value;
            bool hasKnownPortableKey = false;
            bool hasMinimizeToTray = false;
            bool hasCloseToTray = false;

            foreach (JsonProperty entry in root.EnumerateObject())
            {
                if (string.Equals(entry.Name, "ExportedBy", StringComparison.Ordinal) || ExcludedKeySet.Contains(entry.Name))
                    continue;
                if (knownKeys.Contains(entry.Name))
                    hasKnownPortableKey = true;
                if (string.Equals(entry.Name, nameof(Config.MinimizeToTray), StringComparison.Ordinal))
                    hasMinimizeToTray = true;
                else if (string.Equals(entry.Name, nameof(Config.CloseToTray), StringComparison.Ordinal))
                    hasCloseToTray = true;

                if (properties.TryGetValue(entry.Name, out JsonPropertyInfo? property))
                {
                    SettingsImportError valueError = ValidateJsonPropertyValue(property, entry.Value);
                    if (valueError != SettingsImportError.None)
                        return new(null, valueError);
                }
            }

            if (!hasKnownPortableKey)
                return new(null, SettingsImportError.UnsupportedSchema);

            JsonObject? cleaned = JsonObject.Create(root);
            if (cleaned == null)
                return new(null, SettingsImportError.InvalidJson);

            foreach (string key in ExcludedKeys)
                cleaned.Remove(key);
            cleaned.Remove("ExportedBy");

            List<string> skippedPaths = [];
            foreach (string key in new[] { nameof(Config.DownloadPath), nameof(Config.YtDlpExecutablePath), nameof(Config.PluginEditorExecutable) })
            {
                if (!root.TryGetProperty(key, out JsonElement value) || value.ValueKind != JsonValueKind.String
                    || !IsForeignAbsolutePath(value.GetString()!.Trim())) continue;
                cleaned.Remove(key);
                skippedPaths.Add(key);
                // Keep the existing editor command and its arguments together.
                if (key == nameof(Config.PluginEditorExecutable))
                    cleaned.Remove(nameof(Config.PluginEditorArguments));
            }

            string? downloadPath = cleaned[nameof(Config.DownloadPath)]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(downloadPath))
                cleaned.Remove(nameof(Config.DownloadPath));
            else if (downloadPath.Any(char.IsControl) || !Path.IsPathFullyQualified(downloadPath))
                return new(null, SettingsImportError.OutOfRange);

            Config? candidate;
            try
            {
                candidate = cleaned.Deserialize(ConfigJsonContext.Default.Config);
            }
            catch (Exception error) when (error is JsonException or NotSupportedException)
            {
                return new(null, SettingsImportError.InvalidJson);
            }

            if (candidate == null)
                return new(null, SettingsImportError.InvalidJson);

            candidate.MigrateMissingBandwidthLimiter(root);
            candidate.MigrateMediaTrashDays(root);

            // Documented 1.x migration: old profiles stored CloseToTray in MinimizeToTray.
            if (!hasCloseToTray && hasMinimizeToTray)
            {
                candidate.CloseToTray = candidate.MinimizeToTray;
                candidate.MinimizeToTray = false;
                cleaned[nameof(Config.CloseToTray)] = candidate.CloseToTray;
            }

            // Documented pre-1.1.0 migration: only exports explicitly authored before 1.1.0 had uncapped maxima for these three limits.
            if (isPre110Export)
            {
                if (candidate.MaxParallelDownloads > Config.MaxParallelDownloadsMaximum)
                    candidate.MaxParallelDownloads = Config.MaxParallelDownloadsMaximum;
                if (candidate.BandwidthLimiter > Config.BandwidthLimiterMaximumBytes)
                    candidate.BandwidthLimiter = Config.BandwidthLimiterMaximumBytes;
                if (candidate.MinimumFreeSpaceGiB > Config.MinimumFreeSpaceGiBMaximum)
                    candidate.MinimumFreeSpaceGiB = Config.MinimumFreeSpaceGiBMaximum;
            }

            SettingsImportError shortcutError = ValidateImportedShortcuts(candidate.ShortcutBindings);
            if (shortcutError != SettingsImportError.None)
                return new(null, shortcutError);

            try
            {
                candidate.Validate();
            }
            catch (ArgumentException)
            {
                return new(null, SettingsImportError.OutOfRange);
            }
            catch (InvalidDataException)
            {
                return new(null, SettingsImportError.UnsupportedSchema);
            }

            Config snapshot = CreatePortableSnapshot(candidate);
            HashSet<string> supplied = new(cleaned.Select(pair => pair.Key), StringComparer.Ordinal);
            if (supplied.Remove(nameof(Config.ReaderExpandReplies)))
                supplied.Add(nameof(Config.ReaderReplyExpansion));
            if (supplied.Remove(nameof(Config.DisableEffectsOnBatteryOrRemoteDesktop)))
                supplied.Add(nameof(Config.DisableEffectsOnBatteryOrRdp));
            snapshot.ImportedSettings = new(properties.Values
                .Where(property => supplied.Contains(property.Name) && knownKeys.Contains(property.Name)
                    && property.Get != null && property.Set != null)
                .OrderBy(property => property.Name == nameof(Config.WorkspaceMode) ? -1
                    : property.Name == nameof(Config.LayoutProfiles) ? 1 : 0)
                .ToArray());
            return new(snapshot, SettingsImportError.None) { SkippedPaths = skippedPaths.ToArray() };
        }
    }

    private static readonly string[] ExcludedKeys =
    [
        nameof(Config.WindowWidth),
        nameof(Config.WindowHeight),
        nameof(Config.WindowPositionX),
        nameof(Config.WindowPositionY),
        nameof(Config.WindowMaximized),
        nameof(Config.BooruViewerPlacement),
        nameof(Config.FirstRunSetupPending),
        nameof(Config.FirstRunSetupVersion),
        nameof(Config.WorkViewNoticePending),
        nameof(Config.WhatsNewSeenVersion),
        nameof(Config.SourceMediaIntegrityPermissions),
        "DownloadRootBinding",
        nameof(Config.BooruMd5BatchEnabled), // permission to send hashes applies to the current profile
        nameof(Config.DownloadsPaused),
        nameof(Config.LastExportDirectory),
        nameof(Config.GalleryFrameDirectory),
        nameof(Config.BooruNewSearchTarget), // legacy preference without a live setting
        // These are persisted view/notice state rather than user settings.
        nameof(Config.LastInspectorTab),
        nameof(Config.LastWatcherInspectorTab),
        nameof(Config.DownloadsOpeningPostExpanded),
        nameof(Config.InspectorStageRightPercent),
        nameof(Config.InspectorStageStackedPercent),
        nameof(Config.InspectorPostsStageStackedPercent),
        nameof(Config.InspectorStageBottomPercent),
        nameof(Config.InspectorStageBottomPercentManual),
        nameof(Config.GalleryContextOpen),
        nameof(Config.GalleryThreadDockExpanded),
        nameof(Config.ArchiveBridgeHintSeen),
        nameof(Config.StatusPageSegment),
        nameof(Config.LastWorkspacePage),
        nameof(Config.LastTaglineVersion),
        nameof(Config.HeaderTaglineHistory),
    ];

    private static readonly HashSet<string> ExcludedKeySet = new(ExcludedKeys, StringComparer.Ordinal);

    internal static JsonObject SerializeSnapshot(Config snapshot)
    {
        JsonNode? node = JsonSerializer.SerializeToNode(snapshot, ConfigJsonContext.Default.Config);
        return node?.AsObject() ?? throw new InvalidOperationException("Config serialization returned no object.");
    }

    // Capture on the owning thread before awaiting a picker. The caller owns this detached value copy;
    // serialization (including compatibility getters) and background I/O must only see the copy.
    internal static Config CreatePortableSnapshot(Config source)
    {
        ArgumentNullException.ThrowIfNull(source);
        // Do not use Config.Clone(): it reads ActiveProfile and GetLayoutProfile for editor baselines,
        // materializing missing entries on source. An explicit portable value copy also keeps consent,
        // runtime state, geometry and last-used directories out of the serialization input altogether.
        // Keep this list in sync with Config; SettingsTransferTests compares every portable JSON key/value.
        Config snapshot = new()
        {
            SchemaVersion = source.SchemaVersion,
            // An export carries its own defaults revision, so an import migrates the file by what it was written with.
            PreferenceDefaultsRevision = source.PreferenceDefaultsRevision,
            DownloadPath = source.DownloadPath,
            ExportFilenameTemplate = source.ExportFilenameTemplate,
            RecheckTimer = source.RecheckTimer,
            AdaptiveRecheckEnabled = source.AdaptiveRecheckEnabled,
            AdaptiveRecheckStartSeconds = source.AdaptiveRecheckStartSeconds,
            AdaptiveRecheckMinimumSeconds = source.AdaptiveRecheckMinimumSeconds,
            AdaptiveRecheckMaximumSeconds = source.AdaptiveRecheckMaximumSeconds,
            CheckInactiveMediaOnlyOnChange = source.CheckInactiveMediaOnlyOnChange,
            SaveArchiveThumbnailsWhenOriginalMissing = source.SaveArchiveThumbnailsWhenOriginalMissing,
            CompletedMediaVerificationHours = source.CompletedMediaVerificationHours,
            CompletedMediaVerificationsPerMinute = source.CompletedMediaVerificationsPerMinute,
            MediaVerificationHistoryLimit = source.MediaVerificationHistoryLimit,
            SaveUrlsOnExit = source.SaveUrlsOnExit,
            ShowBoardAdmissionWizard = source.ShowBoardAdmissionWizard,
            RememberReadingPosition = source.RememberReadingPosition,
            MonitorClipboardUrls = source.MonitorClipboardUrls,
            SubmitUrlsOnPaste = source.SubmitUrlsOnPaste,
            InspectorTileCount = source.InspectorTileCount,
            InspectorTileSize = source.InspectorTileSize,
            InspectorTileMinimumEdge = source.InspectorTileMinimumEdge,
            InspectorTileMaximumEdge = source.InspectorTileMaximumEdge,
            InspectorPostLimit = source.InspectorPostLimit,
            InspectorStartupTab = source.InspectorStartupTab,
            InspectorSplitMode = source.InspectorSplitMode,
            InspectorSplitFacts = source.InspectorSplitFacts,
            InspectorSplitPostsPercent = source.InspectorSplitPostsPercent,
            InspectorExcerptLines = source.InspectorExcerptLines,
            InspectorMediaHeightPercent = source.InspectorMediaHeightPercent,
            InspectorMediaInfoWidth = source.InspectorMediaInfoWidth,
            InspectorCompactThumbnailBelow = source.InspectorCompactThumbnailBelow,
            MediaPanelAutoWidthPercent = source.MediaPanelAutoWidthPercent,
            MediaDockAutoHeightPercent = source.MediaDockAutoHeightPercent,
            WideSidebarAutoOpen = source.WideSidebarAutoOpen,
            WideSidebarThreshold = source.WideSidebarThreshold,
            ReaderMediaSidebarClosedWide = source.ReaderMediaSidebarClosedWide,
            TaggingPagePanelClosedWide = source.TaggingPagePanelClosedWide,
            MediaDockColumnsFrom = source.MediaDockColumnsFrom,
            MediaDockKeepActionsBelow = source.MediaDockKeepActionsBelow,
            InspectorMediaStrip = source.InspectorMediaStrip,
            InspectorQuoteLines = source.InspectorQuoteLines,
            InspectorReplyRefs = source.InspectorReplyRefs,
            DownloadsInspectorDockWidth = source.DownloadsInspectorDockWidth,
            DownloadsInspectorClosedWide = source.DownloadsInspectorClosedWide,
            DownloadsDetailsDockSize = source.DownloadsDetailsDockSize,
            DownloadsDetailsDockHeight = source.DownloadsDetailsDockHeight,
            DownloadsDetailsListRows = source.DownloadsDetailsListRows,
            ThreadPreviewPlacement = source.ThreadPreviewPlacement,
            DownloadsLayoutLocked = source.DownloadsLayoutLocked,
            DownloadsPanelDrag = source.DownloadsPanelDrag,
            MediaLayoutLocked = source.MediaLayoutLocked,
            MediaPanelDrag = source.MediaPanelDrag,
            MediaPanelPlacement = source.MediaPanelPlacement,
            MediaSidebarPostExpanded = source.MediaSidebarPostExpanded,
            MediaPanelDockHeight = source.MediaPanelDockHeight,
            MediaPanelDockHeightManual = source.MediaPanelDockHeightManual,
            ReaderMediaSidebarPlacement = source.ReaderMediaSidebarPlacement,
            ReaderMediaSidebarDockHeight = source.ReaderMediaSidebarDockHeight,
            ReaderMediaSidebarDockHeightManual = source.ReaderMediaSidebarDockHeightManual,
            TaggingPanelPlacement = source.TaggingPanelPlacement,
            TaggingPanelDockHeight = source.TaggingPanelDockHeight,
            TaggingPanelDockHeightManual = source.TaggingPanelDockHeightManual,
            TaggingPanelStageWidth = source.TaggingPanelStageWidth,
            BooruMediaStageWidth = source.BooruMediaStageWidth,
            BooruMediaSidebarPlacement = source.BooruMediaSidebarPlacement,
            BooruMediaSidebarDockHeight = source.BooruMediaSidebarDockHeight,
            BooruMediaSidebarDockHeightManual = source.BooruMediaSidebarDockHeightManual,
            ReaderMediaSidebarLayoutLocked = source.ReaderMediaSidebarLayoutLocked,
            TaggingPanelLayoutLocked = source.TaggingPanelLayoutLocked,
            BooruMediaSidebarLayoutLocked = source.BooruMediaSidebarLayoutLocked,
            MinimizeToTray = source.MinimizeToTray,
            CloseToTray = source.CloseToTray,
            StartInTray = source.StartInTray,
            ShutdownTimeLimitSeconds = source.ShutdownTimeLimitSeconds,
            BulkRetryConfirmTargets = source.BulkRetryConfirmTargets,
            BandwidthLimiter = source.BandwidthLimiter,
            MaxParallelDownloads = source.MaxParallelDownloads,
            ParallelDownloadsSafetyLimit = source.ParallelDownloadsSafetyLimit,
            ParallelDownloadsPerSource = source.ParallelDownloadsPerSource,
            DownloadAttemptsPerFile = source.DownloadAttemptsPerFile,
            DownloadFirstRetryMinutes = source.DownloadFirstRetryMinutes,
            DownloadLaterRetryMinutes = source.DownloadLaterRetryMinutes,
            DownloadNotFoundRetries = source.DownloadNotFoundRetries,
            AutomaticUpdateChecks = source.AutomaticUpdateChecks,
            UpdateIntervalHours = source.UpdateIntervalHours,
            UpdateRetryMinutes = source.UpdateRetryMinutes,
            ShowInformationNotifications = source.ShowInformationNotifications,
            ShowWarningNotifications = source.ShowWarningNotifications,
            ShowErrorNotifications = source.ShowErrorNotifications,
            IncludePrereleaseUpdates = source.IncludePrereleaseUpdates,
            MinimumFreeSpaceGiB = source.MinimumFreeSpaceGiB,
            PluginMaximumProductionWorkers = source.PluginMaximumProductionWorkers,
            PluginWorkerIdleMinutes = source.PluginWorkerIdleMinutes,
            PluginSourceHeapMiB = source.PluginSourceHeapMiB,
            PluginFilterHeapMiB = source.PluginFilterHeapMiB,
            PluginSourcesPerWorker = source.PluginSourcesPerWorker,
            PluginSharedCrashIsolationThreshold = source.PluginSharedCrashIsolationThreshold,
            PluginConsecutiveFailedStartLimit = source.PluginConsecutiveFailedStartLimit,
            PluginExitDrainGraceSeconds = source.PluginExitDrainGraceSeconds,
            LocalTaggerManifestKiB = source.LocalTaggerManifestKiB,
            LocalTaggerWeightsMiB = source.LocalTaggerWeightsMiB,
            LocalTaggerInputTensorMiB = source.LocalTaggerInputTensorMiB,
            TagSuggestionConfidencePercent = source.TagSuggestionConfidencePercent,
            TagSuggestionStoreMiB = source.TagSuggestionStoreMiB,
            BooruCatalogLimitMiB = source.BooruCatalogLimitMiB,
            BooruWatcherIntervalMinutes = source.BooruWatcherIntervalMinutes,
            BooruRetryAfterCooldownHours = source.BooruRetryAfterCooldownHours,
            ArchiveTagFilterTagsPerList = source.ArchiveTagFilterTagsPerList,
            UrlTextExportLimitMiB = source.UrlTextExportLimitMiB,
            ExportHistorySizeMiB = source.ExportHistorySizeMiB,
            ExportHistoryEntryLimit = source.ExportHistoryEntryLimit,
            BoardAdmissionSizeMiB = source.BoardAdmissionSizeMiB,
            BoardWatcherIntervalMinutes = source.BoardWatcherIntervalMinutes,
            BoardSuggestionMinThreads = source.BoardSuggestionMinThreads,
            BoardSuggestionLimit = source.BoardSuggestionLimit,
            BoardSuggestionScanThreads = source.BoardSuggestionScanThreads,
            BoardArchiveCacheLimit = source.BoardArchiveCacheLimit,
            BooruHiddenTagTooltipLimit = source.BooruHiddenTagTooltipLimit,
            FilenameSearchPageSize = source.FilenameSearchPageSize,
            MediaHashSearchPageSize = source.MediaHashSearchPageSize,
            MediaConflictsPageSize = source.MediaConflictsPageSize,
            ArchiveLocalFileCheckPageSize = source.ArchiveLocalFileCheckPageSize,
            BackgroundProfileEnabled = source.BackgroundProfileEnabled,
            FollowUpJitterSeconds = source.FollowUpJitterSeconds,
            HostRecoverySeconds = source.HostRecoverySeconds,
            HttpHeaderDeadlineSeconds = source.HttpHeaderDeadlineSeconds,
            HttpOverallDeadlineSeconds = source.HttpOverallDeadlineSeconds,
            HttpBodyIdleDeadlineSeconds = source.HttpBodyIdleDeadlineSeconds,
            HostBackoffStartSeconds = source.HostBackoffStartSeconds,
            HostBackoffCapSeconds = source.HostBackoffCapSeconds,
            HostBackoffQuietMinutes = source.HostBackoffQuietMinutes,
            DirtyResourceBudget = source.DirtyResourceBudget,
            CompletedMediaVerificationBacklog = source.CompletedMediaVerificationBacklog,
            SessionVerifiedMediaHours = source.SessionVerifiedMediaHours,
            PluginWorkerGen0BudgetMiB = source.PluginWorkerGen0BudgetMiB,
            RestoreStartWindowSeconds = source.RestoreStartWindowSeconds,
            CompletedMediaVerificationStartDelaySeconds = source.CompletedMediaVerificationStartDelaySeconds,
            CompletedMediaVerificationReadMiBPerMinute = source.CompletedMediaVerificationReadMiBPerMinute,
            TrayHostProbeMinutes = source.TrayHostProbeMinutes,
            ProfileActivationTimeoutMilliseconds = source.ProfileActivationTimeoutMilliseconds,
            AcceptBrowserLinks = source.AcceptBrowserLinks,
            EnableMeowChan = source.EnableMeowChan,
            EnableMeowOpen = source.EnableMeowOpen,
            EnableMeowAdd = source.EnableMeowAdd,
            CustomSchemeCount = source.CustomSchemeCount,
            CustomSchemeLength = source.CustomSchemeLength,
            CustomBrowserSchemes = [.. source.CustomBrowserSchemes],
            ProfileUrlCount = source.ProfileUrlCount,
            ProfileUrlLengthKiB = source.ProfileUrlLengthKiB,
            ProfileUrlTimeoutMilliseconds = source.ProfileUrlTimeoutMilliseconds,
            CompletionScanVisibleMilliseconds = source.CompletionScanVisibleMilliseconds,
            CompletionScanTrayMilliseconds = source.CompletionScanTrayMilliseconds,
            DownloadTrimAfterJobs = source.DownloadTrimAfterJobs,
            DownloadWaveTrimThresholdMiB = source.DownloadWaveTrimThresholdMiB,
            DownloadWaveTrimDelaySeconds = source.DownloadWaveTrimDelaySeconds,
            SkiaResourceCacheMiB = source.SkiaResourceCacheMiB,
            SkiaFontCacheMiB = source.SkiaFontCacheMiB,
            ForeignThemeFileKiB = source.ForeignThemeFileKiB,
            SqliteArchiveCacheMiB = source.SqliteArchiveCacheMiB,
            SqliteWorkCacheMiB = source.SqliteWorkCacheMiB,
            SqliteMmapMiB = source.SqliteMmapMiB,
            SqliteWalCheckpointMiB = source.SqliteWalCheckpointMiB,
            SlashTagSuggestionCount = source.SlashTagSuggestionCount,
            ShrinkWindowForBarebones = source.ShrinkWindowForBarebones,
            PrivateTagLimit = source.PrivateTagLimit,
            PrivateTagFileLimitMiB = source.PrivateTagFileLimitMiB,
            PrivateTagCustomKindLimit = source.PrivateTagCustomKindLimit,
            PrivateTagParentLimit = source.PrivateTagParentLimit,
            SavedMediaFilterLimit = source.SavedMediaFilterLimit,
            MediaIndexCacheLimitMiB = source.MediaIndexCacheLimitMiB,
            ArchiveIndexRetryMaxSeconds = source.ArchiveIndexRetryMaxSeconds,
            ArchiveInventoryCacheKiB = source.ArchiveInventoryCacheKiB,
            WriterManifestCacheMiB = source.WriterManifestCacheMiB,
            JournalStartupCacheMiB = source.JournalStartupCacheMiB,
            WarmstartCacheLimitMiB = source.WarmstartCacheLimitMiB,
            WarmstartSectionLimitKiB = source.WarmstartSectionLimitKiB,
            WarmstartMemoryLimitMiB = source.WarmstartMemoryLimitMiB,
            FavoriteEntryLimit = source.FavoriteEntryLimit,
            FavoriteFileLimitMiB = source.FavoriteFileLimitMiB,
            PostBookmarkLimit = source.PostBookmarkLimit,
            SavedSearchLimit = source.SavedSearchLimit,
            ReaderGroupLimit = source.ReaderGroupLimit,
            SourcesWatchPreviewRows = source.SourcesWatchPreviewRows,
            ExportConfirmFiles = source.ExportConfirmFiles,
            ExportConfirmGiB = source.ExportConfirmGiB,
            PosterCacheLimitMiB = source.PosterCacheLimitMiB,
            VideoScrubCacheLimitMiB = source.VideoScrubCacheLimitMiB,
            PosterCacheFileLimit = source.PosterCacheFileLimit,
            AudioProbeCacheLimitMiB = source.AudioProbeCacheLimitMiB,
            AudioProbeCacheEntries = source.AudioProbeCacheEntries,
            ThumbnailCacheTiles = source.ThumbnailCacheTiles,
            ClipboardUrlLimit = source.ClipboardUrlLimit,
            ClipboardTextLimitKiB = source.ClipboardTextLimitKiB,
            StatsSampleIntervalMs = source.StatsSampleIntervalMs,
            ControlsIdleHideMs = source.ControlsIdleHideMs,
            ReaderNavigationMode = source.ReaderNavigationMode,
            ReaderNavigationShowPosition = source.ReaderNavigationShowPosition,
            GalleryWheelMode = source.GalleryWheelMode,
            GalleryBackground = source.GalleryBackground,
            MascotMode = source.MascotMode,
            MascotFileLimitKiB = source.MascotFileLimitKiB,
            MascotSourceEdgePx = source.MascotSourceEdgePx,
            MascotLicense = source.MascotLicense,
            ViewerBackdropMode = source.ViewerBackdropMode,
            ViewerBackdropIntensityPercent = source.ViewerBackdropIntensityPercent,
            ViewerBackdropCacheEntries = source.ViewerBackdropCacheEntries,
            WindowMaterial = source.WindowMaterial,
            WindowMaterialZones = source.WindowMaterialZones,
            WindowMaterialOpacity = source.WindowMaterialOpacity,
            WindowMaterialGrain = source.WindowMaterialGrain,
            WindowMaterialPauseDuringActivity = source.WindowMaterialPauseDuringActivity,
            WindowMaterialRestoreDelayMs = source.WindowMaterialRestoreDelayMs,
            UseSystemAccent = source.UseSystemAccent,
            UseSystemFont = source.UseSystemFont,
            GalleryFitMode = source.GalleryFitMode,
            GalleryStatusDwellMs = source.GalleryStatusDwellMs,
            MediaUnavailableDelayMs = source.MediaUnavailableDelayMs,
            GalleryPostTagChipLimit = source.GalleryPostTagChipLimit,
            GalleryThreadDockHeight = source.GalleryThreadDockHeight,
            StatsHistorySamples = source.StatsHistorySamples,
            StatsBackgroundIntervalMs = source.StatsBackgroundIntervalMs,
            StatsTrayTooltip = source.StatsTrayTooltip,
            StatsTrayMenu = source.StatsTrayMenu,
            StatsPersist = source.StatsPersist,
            StatsRetentionDays = source.StatsRetentionDays,
            StatsPersistIntervalMinutes = source.StatsPersistIntervalMinutes,
            StatsMaxSources = source.StatsMaxSources,
            StatsErrorHistoryEntries = source.StatsErrorHistoryEntries,
            PerfSampleIntervalMs = source.PerfSampleIntervalMs,
            PerfBackgroundIntervalSeconds = source.PerfBackgroundIntervalSeconds,
            PerfRecordInBackground = source.PerfRecordInBackground,
            PerfHistorySamples = source.PerfHistorySamples,
            ReaderProjectionMiB = source.ReaderProjectionMiB,
            PerfHistoryMiB = source.PerfHistoryMiB,
            ToastPopupMiB = source.ToastPopupMiB,
            PerfGraphMinutes = source.PerfGraphMinutes,
            PerfCpuSingleCore = source.PerfCpuSingleCore,
            PerfExportMinutes = source.PerfExportMinutes,
            PerfUnattributedReadThresholdMiB = source.PerfUnattributedReadThresholdMiB,
            PerfUnattributedReadMinutes = source.PerfUnattributedReadMinutes,
            StatsHeaderGraph = source.StatsHeaderGraph,
            StatsHeaderIcons = source.StatsHeaderIcons,
            GalleryImageCacheMiB = source.GalleryImageCacheMiB,
            GalleryPreloadAhead = source.GalleryPreloadAhead,
            GalleryPreloadBehind = source.GalleryPreloadBehind,
            ImageTileDiskCacheMiB = source.ImageTileDiskCacheMiB,
            PixelBufferReleaseSeconds = source.PixelBufferReleaseSeconds,
            ImportMaxFilesPerBatch = source.ImportMaxFilesPerBatch,
            ImportMaxBatchGiB = source.ImportMaxBatchGiB,
            ImportMaxFileMiB = source.ImportMaxFileMiB,
            ImportMaxTotalFiles = source.ImportMaxTotalFiles,
            ImportMaxTagsPerBatch = source.ImportMaxTagsPerBatch,
            ImportMaxBatches = source.ImportMaxBatches,
            MediaIndexMaxEntries = source.MediaIndexMaxEntries,
            MediaIndexMaxThreads = source.MediaIndexMaxThreads,
            ImportCatalogLimitMiB = source.ImportCatalogLimitMiB,
            YtDlpExecutablePath = source.YtDlpExecutablePath,
            YtDlpSocketTimeoutSeconds = source.YtDlpSocketTimeoutSeconds,
            GtkCssImportLimitKiB = source.GtkCssImportLimitKiB,
            ReaderThumbnailWidth = source.ReaderThumbnailWidth,
            ReaderOpeningMediaWidth = source.ReaderOpeningMediaWidth,
            ArchiveThreadPreviewSize = source.ArchiveThreadPreviewSize,
            ReaderFoldLines = source.ReaderFoldLines,
            ReaderPreviewLines = source.ReaderPreviewLines,
            ReaderPreviewDelayMs = source.ReaderPreviewDelayMs,
            ReaderReplyStep = source.ReaderReplyStep,
            ReaderReplyLines = source.ReaderReplyLines,
            ReaderReplyExpansion = source.ReaderReplyExpansion,
            ReaderAutomaticReplyLimit = source.ReaderAutomaticReplyLimit,
            ReaderThreadingDepth = source.ReaderThreadingDepth,
            GalleryFitMaxUpscalePercent = source.GalleryFitMaxUpscalePercent,
            SidebarPreviewMaximumPixels = source.SidebarPreviewMaximumPixels,
            PostFilterRuleLimit = source.PostFilterRuleLimit,
            HiddenPostLimit = source.HiddenPostLimit,
            DeletionMarkLimit = source.DeletionMarkLimit,
            DeletionMarkFileLimitMiB = source.DeletionMarkFileLimitMiB,
            QuickTagSuggestionCount = source.QuickTagSuggestionCount,
            QuickTagPanelSuggestionLimit = source.QuickTagPanelSuggestionLimit,
            QuickTagRecentCount = source.QuickTagRecentCount,
            QuickTagUndoDepth = source.QuickTagUndoDepth,
            QuickTagNeighbourScan = source.QuickTagNeighbourScan,
            QuickTagFilenameTokens = source.QuickTagFilenameTokens,
            QuickTagSourceTagsPerMedium = source.QuickTagSourceTagsPerMedium,
            QuickTagMarkedMediaLimit = source.QuickTagMarkedMediaLimit,
            // wave3: the settings of R5/R6/R8, V3, V4, the taglines, PT1, PT4, PR1 and PR2/PR3, and the PT5 stamp.
            FolderSourceBackgroundHashing = source.FolderSourceBackgroundHashing,
            FolderSourceCatalogLimitMiB = source.FolderSourceCatalogLimitMiB,
            FolderSourceGalleryHashWindow = source.FolderSourceGalleryHashWindow,
            FolderSourceHashMaxFileGiB = source.FolderSourceHashMaxFileGiB,
            FolderSourceHashParallelism = source.FolderSourceHashParallelism,
            FolderSourceHashReadMiBPerMinute = source.FolderSourceHashReadMiBPerMinute,
            TargetGateRecheckSeconds = source.TargetGateRecheckSeconds,
            TargetGateMaximumTargets = source.TargetGateMaximumTargets,
            PhotoHashEnabled = source.PhotoHashEnabled,
            PhotoHashVideoPostersEnabled = source.PhotoHashVideoPostersEnabled,
            GalleryImageFileMiB = source.GalleryImageFileMiB,
            BackgroundOriginalMiB = source.BackgroundOriginalMiB,
            BackgroundDecodeMiB = source.BackgroundDecodeMiB,
            ThumbnailCacheMiB = source.ThumbnailCacheMiB,
            InspectorPosterCacheMiB = source.InspectorPosterCacheMiB,
            ActivePreviewMiB = source.ActivePreviewMiB,
            PosterPreviewInputMiB = source.PosterPreviewInputMiB,
            GalleryImageMegapixels = source.GalleryImageMegapixels,
            GalleryAnimationFileMiB = source.GalleryAnimationFileMiB,
            GalleryAnimationMegapixels = source.GalleryAnimationMegapixels,
            GalleryAnimationFrames = source.GalleryAnimationFrames,
            VideoPreviewFileMiB = source.VideoPreviewFileMiB,
            PhotoHashDistance = source.PhotoHashDistance,
            PhotoHashMaxResults = source.PhotoHashMaxResults,
            PhotoHashCpuPercent = source.PhotoHashCpuPercent,
            PhotoHashParallelism = source.PhotoHashParallelism,
            PhotoHashFileMiB = source.PhotoHashFileMiB,
            PhotoHashMegapixels = source.PhotoHashMegapixels,
            PhotoHashDecodeMiB = source.PhotoHashDecodeMiB,
            PhotoHashCacheMiB = source.PhotoHashCacheMiB,
            BooruSearchHistoryLimit = source.BooruSearchHistoryLimit,
            BooruPinnedTagLimit = source.BooruPinnedTagLimit,
            BooruSearchMemoryScopeLimit = source.BooruSearchMemoryScopeLimit,
            PhotoHashStartupSeconds = source.PhotoHashStartupSeconds,
            PageHeaderTitleMinWidth = source.PageHeaderTitleMinWidth,
            PhotoHashBatchSize = source.PhotoHashBatchSize,
            PhotoHashManifestCacheMiB = source.PhotoHashManifestCacheMiB,
            PhotoHashWarmCacheMiB = source.PhotoHashWarmCacheMiB,
            PhotoHashPosterBufferMiB = source.PhotoHashPosterBufferMiB,
            PhotoHashPosterMemoEntries = source.PhotoHashPosterMemoEntries,
            PhotoHashManifestCacheViews = source.PhotoHashManifestCacheViews,
            PhotoHashMemoEntries = source.PhotoHashMemoEntries,
            PhotoHashPassIntervalSeconds = source.PhotoHashPassIntervalSeconds,
            PhotoHashCandidateBatchSize = source.PhotoHashCandidateBatchSize,
            PhotoHashPreviewParallelism = source.PhotoHashPreviewParallelism,
            PhotoHashFailureEntries = source.PhotoHashFailureEntries,
            DroppedLinkFileMaxKiB = source.DroppedLinkFileMaxKiB,
            ContactSheetMaxTiles = source.ContactSheetMaxTiles,
            MediaTrashDays = source.MediaTrashDays,
            MediaTrashGiB = source.MediaTrashGiB,
            MediaTrashWarning = source.MediaTrashWarning,
            ArchivePageSize = source.ArchivePageSize,
            ReaderFindMaxPosts = source.ReaderFindMaxPosts,
            ReaderFindMaxHits = source.ReaderFindMaxHits,
            ReaderFindMaxTextMiB = source.ReaderFindMaxTextMiB,
            ClipboardPollIntervalSeconds = source.ClipboardPollIntervalSeconds,
            AdmissionDuplicateLinkLimit = source.AdmissionDuplicateLinkLimit,
            AdmissionRevealMilliseconds = source.AdmissionRevealMilliseconds,
            FolderSourceMaxFiles = source.FolderSourceMaxFiles,
            FolderSourceMaxRoots = source.FolderSourceMaxRoots,
            FolderSourceRescanMinutes = source.FolderSourceRescanMinutes,
            GalleryFilmstrip = source.GalleryFilmstrip,
            GalleryLayout = source.GalleryLayout, // GL4: the layout choice of both modes travels with the profile settings
            GalleryFilmstripHeight = source.GalleryFilmstripHeight,
            GalleryFilmstripTileGap = source.GalleryFilmstripTileGap,
            GalleryFilmstripFlagFavorite = source.GalleryFilmstripFlagFavorite,
            GalleryFilmstripFlagRating = source.GalleryFilmstripFlagRating,
            GalleryFilmstripFlagUntagged = source.GalleryFilmstripFlagUntagged,
            GalleryFilmstripPreload = source.GalleryFilmstripPreload,
            GalleryVideoSeekStepSeconds = source.GalleryVideoSeekStepSeconds,
            GalleryVideoSeekShortSeconds = source.GalleryVideoSeekShortSeconds,
            GalleryVideoSeekFarSeconds = source.GalleryVideoSeekFarSeconds,
            GalleryVideoVolumeWheelStep = source.GalleryVideoVolumeWheelStep,
            MediaBadgeCollapseBelow = source.MediaBadgeCollapseBelow,
            MediaBadgeHideBelow = source.MediaBadgeHideBelow,
            MediaBadgeMaxPerCorner = source.MediaBadgeMaxPerCorner,
            HeaderTagline = source.HeaderTagline,
            HeaderTaglineFixedId = source.HeaderTaglineFixedId,
            HeaderTaglineIntervalMinutes = source.HeaderTaglineIntervalMinutes,
            ProfileRegistryLimit = source.ProfileRegistryLimit,
            ReaderFocusedMediaEnlarge = source.ReaderFocusedMediaEnlarge,
            ReaderFocusedMediaScalePercent = source.ReaderFocusedMediaScalePercent,
            ReaderFocusedPostTopPaddingPercent = source.ReaderFocusedPostTopPaddingPercent,
            ReaderHoverEnlarge = source.ReaderHoverEnlarge,
            ReaderHoverEnlargeDelayMs = source.ReaderHoverEnlargeDelayMs,
            ReaderHoverVideoAutoplay = source.ReaderHoverVideoAutoplay,
            ReaderHoverVideoDelayMs = source.ReaderHoverVideoDelayMs,
            ReaderHoverVideoMaxFileMiB = source.ReaderHoverVideoMaxFileMiB,
            ReaderHoverVideoMaxMegapixels = source.ReaderHoverVideoMaxMegapixels,
            ReaderHoverVideoInterval = source.ReaderHoverVideoInterval,
            ReaderHoverVideoIntervalMode = source.ReaderHoverVideoIntervalMode,
            ReaderHoverEnlargeSize = source.ReaderHoverEnlargeSize,
            ArchiveThreadListHidden = source.ArchiveThreadListHidden,
            ReaderLargeThreadListShown = source.ReaderLargeThreadListShown,
            ArchiveThreadListEdge = source.ArchiveThreadListEdge,
            ReaderDayCalendarWidth = source.ReaderDayCalendarWidth,
            ArchiveThreadStripHeight = source.ArchiveThreadStripHeight,
            ArchiveThreadStripCardMinWidth = source.ArchiveThreadStripCardMinWidth,
            ReaderMediaSidebar = source.ReaderMediaSidebar,
            ReaderMediaSidebarMinimumWidth = source.ReaderMediaSidebarMinimumWidth,
            ReaderContentMinimumWidth = source.ReaderContentMinimumWidth,
            ReaderMediaSidebarScope = source.ReaderMediaSidebarScope,
            MediaSidebarAutoHide = source.MediaSidebarAutoHide,
            MediaControls = source.MediaControls,
            MediaControlsHideMs = source.MediaControlsHideMs,
            MediaSidebarFacts = source.MediaSidebarFacts,
            MediaSidebarPinned = source.MediaSidebarPinned,
            MediaSidebarInfo = source.MediaSidebarInfo,
            MediaSidebarInfoMaximumShare = source.MediaSidebarInfoMaximumShare,
            ReaderMediaSidebarSide = source.ReaderMediaSidebarSide,
            ReaderMediaSidebarWidth = source.ReaderMediaSidebarWidth,
            ReaderTextlessLargeImages = source.ReaderTextlessLargeImages,
            ReaderTextlessMediaWidth = source.ReaderTextlessMediaWidth,
            ReadingHistoryLimit = source.ReadingHistoryLimit,
            ReadingHistoryMenuEntries = source.ReadingHistoryMenuEntries,
            TagQueueConfirmAbove = source.TagQueueConfirmAbove,
            MediaTagListTop = source.MediaTagListTop,
            BooruResultTagsShown = source.BooruResultTagsShown,
            BooruListLayout = source.BooruListLayout,
            BooruSearchTabs = source.BooruSearchTabs,
            RestoreBooruSearchTabs = source.RestoreBooruSearchTabs,
            BooruSearchPages = source.BooruSearchPages,
            BooruSearchPostsPerPage = source.BooruSearchPostsPerPage,
            BooruPreviewRetries = source.BooruPreviewRetries,
            BooruPreviewBackoffSeconds = source.BooruPreviewBackoffSeconds,
            BooruTabTitleFormat = source.BooruTabTitleFormat,
            BooruTabSourcePrefixes = new(source.BooruTabSourcePrefixes, StringComparer.Ordinal),
            BooruLocalTagSuggestionCount = source.BooruLocalTagSuggestionCount,
            BooruClosedTabsDepth = source.BooruClosedTabsDepth,
            BooruTabMinWidth = source.BooruTabMinWidth,
            BooruTabMaxWidth = source.BooruTabMaxWidth,
            BooruSavedTabs = source.BooruSavedTabs,
            BooruSavedResultsPerTab = source.BooruSavedResultsPerTab,
            BooruActiveTabPreviewKiB = source.BooruActiveTabPreviewKiB,
            BooruOtherTabPreviewKiB = source.BooruOtherTabPreviewKiB,
            BooruGallerySampleMiB = source.BooruGallerySampleMiB,
            BooruVideoAutoplayMaxMiB = source.BooruVideoAutoplayMaxMiB,
            BooruGalleryCacheMiB = source.BooruGalleryCacheMiB,
            BooruPreviewCacheMiB = source.BooruPreviewCacheMiB,
            BooruDetailTagColumnsMinimumWidth = source.BooruDetailTagColumnsMinimumWidth,
            BooruDetailGroupCountThreshold = source.BooruDetailGroupCountThreshold,
            BooruDetailFilterThreshold = source.BooruDetailFilterThreshold,
            BooruDetailFilterInlineWidth = source.BooruDetailFilterInlineWidth,
            BooruDetailFilterMinimumWidth = source.BooruDetailFilterMinimumWidth,
            BooruDetailFilterDelayMs = source.BooruDetailFilterDelayMs,
            BooruDetailMainTagLimit = source.BooruDetailMainTagLimit,
            BooruDetailSecondaryTagLimit = source.BooruDetailSecondaryTagLimit,
            BooruDetailCreditTagLimit = source.BooruDetailCreditTagLimit,
            BooruDetailTagLimitTolerance = source.BooruDetailTagLimitTolerance,
            BooruDetailFactStackWidth = source.BooruDetailFactStackWidth,
            BooruDetailFactPairWidth = source.BooruDetailFactPairWidth,
            BooruDetailVisibleTagRows = source.BooruDetailVisibleTagRows,
            BooruDetailHorizontalTagMinimumWidth = source.BooruDetailHorizontalTagMinimumWidth,
            BooruDetailInfoColumnWidth = source.BooruDetailInfoColumnWidth,
            BooruDetailHorizontalDetailsMinimumWidth = source.BooruDetailHorizontalDetailsMinimumWidth,
            BooruGalleryMaximumPixels = source.BooruGalleryMaximumPixels,
            BooruGalleryMaximumWidth = source.BooruGalleryMaximumWidth,
            BooruGalleryTimeoutSeconds = source.BooruGalleryTimeoutSeconds,
            BooruGalleryDockHeight = source.BooruGalleryDockHeight,
            BooruGalleryDockOpen = source.BooruGalleryDockOpen,
            BooruGalleryDockView = source.BooruGalleryDockView,
            BooruGalleryTileSize = source.BooruGalleryTileSize,
            BooruGalleryTileFit = source.BooruGalleryTileFit,
            BooruGalleryTileInfo = source.BooruGalleryTileInfo,
            DownloadsOpeningPostChoice = source.DownloadsOpeningPostChoice,
            DownloadsInfoLayout = source.DownloadsInfoLayout,
            DownloadsPostsLayout = source.DownloadsPostsLayout,
            InspectorPostsWithMedia = source.InspectorPostsWithMedia,
            BooruDetailSections = source.BooruDetailSections,
            MediaPanelMinimumPageWidth = source.MediaPanelMinimumPageWidth,
            MediaPanelThumbnailWaitMs = source.MediaPanelThumbnailWaitMs,
            TagQueueFileLimitMiB = source.TagQueueFileLimitMiB,
            TagQueueHistory = source.TagQueueHistory,
            TagQueueGroupLimit = source.TagQueueGroupLimit,
            TagQueueGroupNameLimit = source.TagQueueGroupNameLimit,
            TagQueueLimit = source.TagQueueLimit,
            TagStamp = (string[])source.TagStamp.Clone(),
            GalleryMaxZoomPercent = source.GalleryMaxZoomPercent,
            TaggingCardCount = source.TaggingCardCount,
            TaggingCardsDefault = source.TaggingCardsDefault,
            TagQueueWalkWindow = source.TagQueueWalkWindow,
            TagQueueUndoDepth = source.TagQueueUndoDepth,
            ReaderInlineVideo = source.ReaderInlineVideo,
            ReaderMediaClick = source.ReaderMediaClick,
            ReaderInlineVideoAutoplayMuted = source.ReaderInlineVideoAutoplayMuted,
            ReaderKeepImagesExpanded = source.ReaderKeepImagesExpanded,
            ReaderSidebarVideoAutoplay = source.ReaderSidebarVideoAutoplay,
            ReaderSidebarVideoLoop = source.ReaderSidebarVideoLoop,
            ReaderSidebarVideoStartMuted = source.ReaderSidebarVideoStartMuted,
            ReaderQuotePreviewAutoplay = source.ReaderQuotePreviewAutoplay,
            ReaderQuotePreviewMuted = source.ReaderQuotePreviewMuted,
            ReaderInlineVideoMaxPlayers = source.ReaderInlineVideoMaxPlayers,
            ReaderInlineVideoMaxFileMiB = source.ReaderInlineVideoMaxFileMiB,
            ReaderMediaStripLimit = source.ReaderMediaStripLimit,
            ReaderPreviewPrefetchPosts = source.ReaderPreviewPrefetchPosts,
            ReaderPreviewSizeMemory = source.ReaderPreviewSizeMemory,
            ReaderMediaGrid = source.ReaderMediaGrid,
            ReaderMediaGridTextLimit = source.ReaderMediaGridTextLimit,
            TagStampSize = source.TagStampSize,
            TaggingCards = (string[])source.TaggingCards.Clone(),
            ReaderDateStyle = source.ReaderDateStyle,
            ReaderColorScheme = source.ReaderColorScheme,
            ReaderSpoilers = source.ReaderSpoilers,
            MediaSort = source.MediaSort,
            MediaSortDirection = source.MediaSortDirection,
            MediaBooruMode = source.MediaBooruMode,
            MediaTagListSort = source.MediaTagListSort,
            MediaLayout = source.MediaLayout,
            MediaTileCrop = source.MediaTileCrop,
            TagDock = source.TagDock,
            MediaSections = source.MediaSections,
            ArchiveSections = source.ArchiveSections,
            ReaderSections = source.ReaderSections,
            DownloadPostSections = source.DownloadPostSections,
            DownloadMediaSections = source.DownloadMediaSections,
            TaggingSections = source.TaggingSections,
            GallerySections = source.GallerySections,
            ToolbarLayouts = source.ToolbarLayouts, // R15: the toolbar layouts travel with the profile settings
            ArchiveMediaTileSize = source.ArchiveMediaTileSize,
            TaggingPageView = source.TaggingPageView,
            BooruPageView = source.BooruPageView,
            BooruMediaSidebar = source.BooruMediaSidebar,
            BooruMediaSidebarClosedWide = source.BooruMediaSidebarClosedWide,
            BooruMediaInfoExpanded = source.BooruMediaInfoExpanded,
            BooruTileSize = source.BooruTileSize,
            BooruTileFit = source.BooruTileFit,
            BooruTileInfo = source.BooruTileInfo,
            BooruPreviewPrivacy = source.BooruPreviewPrivacy,
            LocalMediaPreviewPrivacyEnabled = source.LocalMediaPreviewPrivacyEnabled,
            LocalMediaPreviewPrivacyDownloads = source.LocalMediaPreviewPrivacyDownloads,
            LocalMediaPreviewPrivacyArchive = source.LocalMediaPreviewPrivacyArchive,
            LocalMediaPreviewPrivacyMedia = source.LocalMediaPreviewPrivacyMedia,
            LocalMediaPreviewPrivacyTagging = source.LocalMediaPreviewPrivacyTagging,
            LocalMediaPreviewPrivacyFilmstrip = source.LocalMediaPreviewPrivacyFilmstrip,
            BooruSourceTagsExpanded = source.BooruSourceTagsExpanded,
            TaggingPreviewColumn = source.TaggingPreviewColumn,
            TaggingPagePanel = source.TaggingPagePanel,
            TaggingStampBlock = source.TaggingStampBlock,
            GalleryFitUpscaleLimited = source.GalleryFitUpscaleLimited,
            PluginEditorExecutable = source.PluginEditorExecutable,
            Theme = source.Theme,
            FollowSystemAccent = source.FollowSystemAccent,
            WindowBorderColor = source.WindowBorderColor,
            UserThemes = source.UserThemes.ForPortableSettings(),
            ThemeOverrides = source.ThemeOverrides, // immutable: sharing the instance is a detached value copy
            PersonalAppearance = source.PersonalAppearance,
            ThemeManifestKiB = source.ThemeManifestKiB,
            ThemeTokenEntries = source.ThemeTokenEntries,
            ThemePackMiB = source.ThemePackMiB,
            ThemeFontsMiB = source.ThemeFontsMiB,
            ThemeFontFileKiB = source.ThemeFontFileKiB,
            ThemeFontFiles = source.ThemeFontFiles,
            IconMaskMaxDimensionPx = source.IconMaskMaxDimensionPx,
            IconCacheBudgetMiB = source.IconCacheBudgetMiB,
            SystemFontFamilyLimit = source.SystemFontFamilyLimit,
            SystemFontConfigKiB = source.SystemFontConfigKiB,
            IconPreference = source.IconPreference == IconRuntime.Feather ? IconRuntime.Feather : IconRuntime.UseTheme,
            Animations = source.Animations,
            AccentColorMode = source.AccentColorMode,
            MediaAccentTransitionMs = source.MediaAccentTransitionMs,
            MediaAccentCacheEntries = source.MediaAccentCacheEntries,
            ElevationAndFocusGlow = source.ElevationAndFocusGlow,
            DisableEffectsOnBatteryOrRdp = source.DisableEffectsOnBatteryOrRdp,
            UiTextPercent = source.UiTextPercent,
            SettingsContentMaxWidth = source.SettingsContentMaxWidth,
            MotionDurationPercent = source.MotionDurationPercent,
            MotionEasing = source.MotionEasing,
            MotionCategories = source.MotionCategories,
            OverlayDepth = source.OverlayDepth,
            LanguagePackEntries = source.LanguagePackEntries,
            Language = source.Language,
            WorkspaceMode = source.WorkspaceMode,
            WorkViewSwitchNoticeSeconds = source.WorkViewSwitchNoticeSeconds,
            WorkspacePageSaveDelayMs = source.WorkspacePageSaveDelayMs,
            WorkspacePageSaveMaxAgeMs = source.WorkspacePageSaveMaxAgeMs,
            SystemNotifyDownloads = source.SystemNotifyDownloads,
            SystemNotifyImports = source.SystemNotifyImports,
            SystemNotifyExports = source.SystemNotifyExports,
            SystemNotificationsOnlyWhenInBackground = source.SystemNotificationsOnlyWhenInBackground,
            SystemNotificationDefaultsVersion = source.SystemNotificationDefaultsVersion,
            ToastPosition = source.ToastPosition,
            DownloadToastLevel = source.DownloadToastLevel,
            LibraryToastLevel = source.LibraryToastLevel,
            SourceToastLevel = source.SourceToastLevel,
            ApplicationToastLevel = source.ApplicationToastLevel,
            ToastVisibleCount = source.ToastVisibleCount,
            ToastMinimumWidth = source.ToastMinimumWidth,
            ToastMaximumWidth = source.ToastMaximumWidth,
            SystemNotificationQuietHoursEnabled = source.SystemNotificationQuietHoursEnabled,
            SystemNotificationQuietHoursStart = source.SystemNotificationQuietHoursStart,
            SystemNotificationQuietHoursEnd = source.SystemNotificationQuietHoursEnd,
            SystemNotificationsMinIntervalMinutes = source.SystemNotificationsMinIntervalMinutes,
            ReaderFindHistoryLimit = source.ReaderFindHistoryLimit,
            ReaderTagQuickSuggestionLimit = source.ReaderTagQuickSuggestionLimit,
            ShowBooruTools = source.ShowBooruTools,
            FooterPages = (string[])source.FooterPages.Clone(), // F1: the footer layout of the profile
            ShowTitleBarStatus = source.ShowTitleBarStatus,
            ShowTitleBarGraph = source.ShowTitleBarGraph,
            ShowTitleBarNetwork = source.ShowTitleBarNetwork,
            ShowTitleBarDisk = source.ShowTitleBarDisk,
            ShowTitleBarDownloads = source.ShowTitleBarDownloads,
            ShowTitleBarProblems = source.ShowTitleBarProblems,
            FooterIconsOnly = source.FooterIconsOnly,
            ReaderPostWidth = source.ReaderPostWidth,
            VideoAutoplay = source.VideoAutoplay,
            VideoStartMuted = source.VideoStartMuted,
            VideoVolume = source.VideoVolume,
            VideoHardwareDecoding = source.VideoHardwareDecoding,
            GalleryPlaybackMode = source.GalleryPlaybackMode,
            GallerySlideshowSeconds = source.GallerySlideshowSeconds,
            GalleryVideoRepeat = source.GalleryVideoRepeat,
            GalleryKeepVideoSpeed = source.GalleryKeepVideoSpeed,
            GallerySlideshowVideoRule = source.GallerySlideshowVideoRule,
            GallerySlideshowVideoSeconds = source.GallerySlideshowVideoSeconds,
            GallerySlideshowVideoRepeats = source.GallerySlideshowVideoRepeats,
            GalleryPauseOnFocusLoss = source.GalleryPauseOnFocusLoss,
            GallerySlideshowPictureOnly = source.GallerySlideshowPictureOnly,
            GallerySlideshowOrder = source.GallerySlideshowOrder,
            GalleryMediaFocus = source.GalleryMediaFocus,
            GalleryOverlayControls = source.GalleryOverlayControls,
            GalleryAutoHideControls = source.GalleryAutoHideControls,
            GalleryOverlayPostContext = source.GalleryOverlayPostContext,
            ShowShortcutHelp = source.ShowShortcutHelp,
            MediaFocusHidesHeader = source.MediaFocusHidesHeader,
            FullscreenHeaderHideDelayMs = source.FullscreenHeaderHideDelayMs,
            TileHoverPreview = source.TileHoverPreview,
            ToastActionSeconds = source.ToastActionSeconds,
            ToastWarningSeconds = source.ToastWarningSeconds,
            ToastMinimumSeconds = source.ToastMinimumSeconds,
            ToastMaximumSeconds = source.ToastMaximumSeconds,
            TileHoverDelayMilliseconds = source.TileHoverDelayMilliseconds,
            TileHoverMaximumEdgePixels = source.TileHoverMaximumEdgePixels,
            GridArrowDebounceMilliseconds = source.GridArrowDebounceMilliseconds,
            ShortcutBindings = source.ShortcutBindings.Clone(),
            PluginEditorArguments = (string[])source.PluginEditorArguments.Clone(),
        };

        // Use the dictionary getter, not GetLayoutProfile/legacy aliases or the normalizing setter.
        // Clone every profile and its column dictionaries without validating, dropping unknown entries,
        // or coupling legacy values. Only the detached snapshot may materialize its active profile when
        // the existing serializer reads compatibility getters (and it may fail without touching source).
        foreach ((string name, PresentationProfile profile) in source.LayoutProfiles)
            snapshot.LayoutProfiles.Add(name, profile.Clone());
        return snapshot;
    }

    private static string ProductVersion()
    {
        Assembly assembly = typeof(SettingsTransfer).Assembly;
        string? informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
            return NormalizeProductVersion(informational);

        Version? assemblyVersion = assembly.GetName().Version;
        return assemblyVersion == null
            ? "0.0.0"
            : string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{assemblyVersion.Major}.{assemblyVersion.Minor}.{Math.Max(assemblyVersion.Build, 0)}");
    }

    private static string NormalizeProductVersion(string productVersion)
    {
        ArgumentNullException.ThrowIfNull(productVersion);
        string version = productVersion.Split('+', 2)[0].Trim();
        if (version.Length is 0 or > 64 || version.Any(character =>
                !(char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_')))
            throw new ArgumentException("A non-empty product version without control characters is required.", nameof(productVersion));
        return version;
    }

    private static HashSet<string> BuildKnownPortableSettingKeys()
    {
        JsonObject template = Export(new Config());
        HashSet<string> keys = new(StringComparer.Ordinal);
        foreach (KeyValuePair<string, JsonNode?> pair in template)
            keys.Add(pair.Key);
        keys.Remove(nameof(Config.SchemaVersion));
        keys.Remove(nameof(Config.MediaTrashSettingsVersion));
        keys.Remove("ExportedBy");
        keys.Add(nameof(Config.MinimizeToTray));
        keys.Add(nameof(Config.ReaderExpandReplies));
        keys.Add(nameof(Config.DisableEffectsOnBatteryOrRemoteDesktop));
        return keys;
    }

    private static Dictionary<string, JsonPropertyInfo> BuildConfigPropertiesByName()
    {
        Dictionary<string, JsonPropertyInfo> map = new(StringComparer.Ordinal);
        foreach (JsonPropertyInfo property in ConfigJsonContext.Default.Config.Properties)
            map[property.Name] = property;
        return map;
    }

    private static SettingsImportError ValidateJsonPropertyValue(JsonPropertyInfo property, JsonElement value)
    {
        Type type = property.PropertyType;
        if (type == typeof(bool) || property.Name is nameof(Config.DisableEffectsOnBatteryOrRemoteDesktop) or nameof(Config.ReaderExpandReplies))
            return value.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? SettingsImportError.None
                : SettingsImportError.InvalidJson;

        if (property.Name == nameof(Config.ReaderReplyExpansion))
            return value.ValueKind != JsonValueKind.String ? SettingsImportError.InvalidJson
                : value.GetString() is Config.ReaderRepliesFocus or Config.ReaderRepliesAlways or Config.ReaderRepliesOff
                    ? SettingsImportError.None : SettingsImportError.OutOfRange;

        if (type == typeof(int))
        {
            if (value.ValueKind != JsonValueKind.Number)
                return SettingsImportError.InvalidJson;
            if (!value.TryGetInt32(out int intValue))
                return IsIntegerLiteral(value.GetRawText()) ? SettingsImportError.OutOfRange : SettingsImportError.InvalidJson;
            return ValidateCustomConverterIntRange(property.Name, intValue);
        }

        if (type == typeof(long))
        {
            if (value.ValueKind != JsonValueKind.Number)
                return SettingsImportError.InvalidJson;
            if (!value.TryGetInt64(out _))
                return IsIntegerLiteral(value.GetRawText()) ? SettingsImportError.OutOfRange : SettingsImportError.InvalidJson;
            return SettingsImportError.None;
        }

        if (type == typeof(double))
        {
            if (value.ValueKind != JsonValueKind.Number)
                return SettingsImportError.InvalidJson;
            return value.TryGetDouble(out double number) && double.IsFinite(number)
                ? SettingsImportError.None
                : SettingsImportError.OutOfRange;
        }

        if (type == typeof(double?))
        {
            if (value.ValueKind == JsonValueKind.Null)
                return SettingsImportError.None;
            if (value.ValueKind != JsonValueKind.Number)
                return SettingsImportError.InvalidJson;
            return value.TryGetDouble(out double number) && double.IsFinite(number)
                ? SettingsImportError.None
                : SettingsImportError.OutOfRange;
        }

        if (type == typeof(string))
        {
            if (value.ValueKind == JsonValueKind.Null)
                return SettingsImportError.None;
            if (value.ValueKind != JsonValueKind.String)
                return SettingsImportError.InvalidJson;
            if (string.Equals(property.Name, nameof(Config.ExportFilenameTemplate), StringComparison.Ordinal)
                && !MeowChan.Interop.ExportFilenameTemplate.Check(value.GetString()!).Ok)
                return SettingsImportError.OutOfRange;
            return SettingsImportError.None;
        }

        if (type == typeof(string[]))
        {
            if (value.ValueKind == JsonValueKind.Null)
                return SettingsImportError.None;
            if (value.ValueKind != JsonValueKind.Array)
                return SettingsImportError.InvalidJson;
            foreach (JsonElement item in value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                    return SettingsImportError.InvalidJson;
            }
            return SettingsImportError.None;
        }

        if (type == typeof(BooruGalleryDockView))
        {
            if (value.ValueKind != JsonValueKind.String)
                return SettingsImportError.InvalidJson;
            string text = value.GetString()!;
            return string.Equals(text, nameof(BooruGalleryDockView.Tiles), StringComparison.OrdinalIgnoreCase)
                || string.Equals(text, nameof(BooruGalleryDockView.List), StringComparison.OrdinalIgnoreCase)
                ? SettingsImportError.None
                : SettingsImportError.OutOfRange;
        }

        if (type == typeof(MediaSidebarPlacement))
        {
            if (value.ValueKind != JsonValueKind.String)
                return SettingsImportError.InvalidJson;
            string text = value.GetString()!;
            if (!Enum.TryParse(text, ignoreCase: true, out MediaSidebarPlacement placement) || !Enum.IsDefined(placement))
                return SettingsImportError.OutOfRange;
            if (property.Name == nameof(Config.BooruMediaSidebarPlacement))
                return Config.NormalizeBooruMediaSidebarPlacement(placement) == placement ? SettingsImportError.None : SettingsImportError.OutOfRange;
            return property.Name == nameof(Config.TaggingPanelPlacement) || Config.NormalizeMediaSidebarPlacement(placement) == placement
                ? SettingsImportError.None
                : SettingsImportError.OutOfRange;
        }

        return SettingsImportError.None;
    }

    // Config's preference converters clamp stored profile values on startup; strict import rejects out-of-range inputs instead.
    private static SettingsImportError ValidateCustomConverterIntRange(string propertyName, int rawValue) => propertyName switch
    {
        nameof(Config.VideoVolume) => rawValue is >= 0 and <= 100 ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.GallerySlideshowSeconds) => rawValue is >= 1 and <= 300 ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.GallerySlideshowVideoSeconds) => rawValue is >= Config.GallerySlideshowVideoSecondsMinimum and <= Config.GallerySlideshowVideoSecondsMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.GallerySlideshowVideoRepeats) => rawValue is >= Config.GallerySlideshowVideoRepeatsMinimum and <= Config.GallerySlideshowVideoRepeatsMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.TaggingCardCount) => rawValue is >= Config.TaggingCardCountMinimum and <= Config.TaggingCardCountMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.HeaderTaglineIntervalMinutes) => rawValue is >= Config.HeaderTaglineIntervalMinutesMinimum and <= Config.HeaderTaglineIntervalMinutesMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.ControlsIdleHideMs) => rawValue is >= Config.ControlsIdleHideMsMinimum and <= Config.ControlsIdleHideMsMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.FullscreenHeaderHideDelayMs) => rawValue is >= Config.FullscreenHeaderHideDelayMsMinimum and <= Config.FullscreenHeaderHideDelayMsMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.GalleryStatusDwellMs) => rawValue is >= Config.GalleryStatusDwellMsMinimum and <= Config.GalleryStatusDwellMsMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.MediaUnavailableDelayMs) => rawValue is >= Config.MediaUnavailableDelayMsMinimum and <= Config.MediaUnavailableDelayMsMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.GalleryPostTagChipLimit) => rawValue is >= Config.GalleryPostTagChipLimitMinimum and <= Config.GalleryPostTagChipLimitMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.GalleryFilmstripTileGap) => rawValue is >= Config.GalleryFilmstripTileGapMinimum and <= Config.GalleryFilmstripTileGapMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.GalleryThreadDockHeight) => rawValue is >= Config.GalleryThreadDockHeightMinimum and <= Config.GalleryThreadDockHeightMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.BooruGalleryDockHeight) => rawValue is >= Config.BooruGalleryDockHeightMinimum and <= Config.BooruGalleryDockHeightMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.MediaPanelDockHeight) => rawValue is >= Config.MediaPanelDockHeightMinimum and <= Config.MediaPanelDockHeightMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.ReaderMediaSidebarDockHeight) => rawValue is >= Config.ReaderMediaSidebarDockHeightMinimum and <= Config.ReaderMediaSidebarDockHeightMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.TaggingPanelDockHeight) => rawValue is >= Config.TaggingPanelDockHeightMinimum and <= Config.TaggingPanelDockHeightMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.BooruMediaSidebarDockHeight) => rawValue is >= Config.BooruMediaSidebarDockHeightMinimum and <= Config.BooruMediaSidebarDockHeightMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.MascotFileLimitKiB) => rawValue is >= Config.MascotFileLimitKiBMinimum and <= Config.MascotFileLimitKiBMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.MascotSourceEdgePx) => rawValue is >= Config.MascotSourceEdgePxMinimum and <= Config.MascotSourceEdgePxMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.ViewerBackdropCacheEntries) => rawValue is >= Config.ViewerBackdropCacheEntriesMinimum and <= Config.ViewerBackdropCacheEntriesMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.ViewerBackdropIntensityPercent) => rawValue is >= Config.ViewerBackdropIntensityPercentMinimum and <= Config.ViewerBackdropIntensityPercentMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.PageHeaderTitleMinWidth) => rawValue is >= Config.PageHeaderTitleMinWidthMinimum and <= Config.PageHeaderTitleMinWidthMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.SettingsContentMaxWidth) => rawValue is >= Config.SettingsContentMaxWidthMinimum and <= Config.SettingsContentMaxWidthMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.MediaPanelAutoWidthPercent) => rawValue is >= Config.MediaPanelAutoWidthPercentMinimum and <= Config.MediaPanelAutoWidthPercentMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.MediaDockAutoHeightPercent) => rawValue is >= Config.MediaDockAutoHeightPercentMinimum and <= Config.MediaDockAutoHeightPercentMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.WideSidebarThreshold) => rawValue is >= Config.WideSidebarThresholdMinimum and <= Config.WideSidebarThresholdMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.MediaDockColumnsFrom) => rawValue is >= Config.MediaDockColumnsFromMinimum and <= Config.MediaDockColumnsFromMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.MediaDockKeepActionsBelow) => rawValue is >= Config.MediaDockKeepActionsBelowMinimum and <= Config.MediaDockKeepActionsBelowMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.WindowMaterialOpacity) => rawValue is >= WindowMaterialPreferences.OpacityMinimum and <= WindowMaterialPreferences.OpacityMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        nameof(Config.WindowMaterialRestoreDelayMs) => rawValue is >= WindowMaterialPreferences.RestoreDelayMinimum and <= WindowMaterialPreferences.RestoreDelayMaximum
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        // BooruSearchTabCapacityConverter persists the count of additional tabs (total - 1).
        nameof(Config.BooruSearchTabs) => rawValue is >= Config.BooruSearchTabsMinimum - 1 and <= Config.BooruSearchTabsMaximum - 1
            ? SettingsImportError.None : SettingsImportError.OutOfRange,
        _ => SettingsImportError.None
    };

    private static SettingsImportError ValidateImportedShortcuts(ShortcutBindingsSection? shortcuts)
    {
        if (shortcuts == null || !shortcuts.IsEditable)
            return SettingsImportError.UnsupportedSchema;
        if (shortcuts.Raw.TryGetProperty("Overrides", out JsonElement overridesElement)
            && overridesElement.ValueKind != JsonValueKind.Object)
            return SettingsImportError.UnsupportedSchema;
        if (shortcuts.Raw.TryGetProperty("SingleKeyShortcuts", out JsonElement singleKeysElement)
            && singleKeysElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return SettingsImportError.InvalidJson;

        EffectiveShortcutBindings effective = EffectiveShortcutBindings.Build(shortcuts);
        foreach (ShortcutIssue issue in effective.Issues)
        {
            // Conflicts between two otherwise valid actions remain reviewable in the draft; schema/gesture format errors are rejected.
            if (!issue.BlocksSave || issue.OtherCommandId != null)
                continue;
            return issue.Reason?.Code is null or "invalidMode"
                ? SettingsImportError.UnsupportedSchema
                : SettingsImportError.OutOfRange;
        }

        return SettingsImportError.None;
    }

    private static bool IsForeignAbsolutePath(string path)
    {
        bool windowsDrive = path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/';
        bool windowsUnc = path.StartsWith(@"\\", StringComparison.Ordinal);
        return OperatingSystem.IsWindows()
            ? path.StartsWith('/') && !Path.IsPathFullyQualified(path)
            : windowsDrive || windowsUnc;
    }

    private static bool IsIntegerLiteral(string rawText)
    {
        if (rawText.Length == 0) return false;
        int start = rawText[0] == '-' ? 1 : 0;
        if (start == rawText.Length) return false;
        for (int index = start; index < rawText.Length; index++)
            if (rawText[index] is < '0' or > '9') return false;
        return true;
    }
}

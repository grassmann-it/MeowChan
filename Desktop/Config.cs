using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MeowChan.Boards.Base;
using MeowChan.Models;
using MeowChan.Desktop;
using MeowChan.Desktop.Theming;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.PluginHost.Taggers;
using MeowChan.Tags;
using Serilog;

namespace MeowChan
{
    public sealed class PresentationProfile
    {
        public bool CompactDensity { get; set; }
        public bool ArchiveMediaTiles { get; set; } = true;
        public string ReadingFontSize { get; set; } = "Normal";
        public string ArchiveThreadLayout { get; set; } = "List";
        public double ArchiveSplitWidth { get; set; } = Config.ArchiveSplitWidthDefault;
        public bool DiagnosticsProblemsCollapsed { get; set; }
        public bool DiagnosticsActivityCollapsed { get; set; }

        // Unset profiles inherit the configured reading layout.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public InspectorSplitMode? InspectorSplitModeOverride { get; set; }

        // Legacy profiles store the same numeric width for automatic sizing and a drag to the default.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        [JsonConverter(typeof(DesktopPreferenceBooleanConverter))]
        public bool ArchiveSplitWidthIsExplicit { get; set; }

        [JsonIgnore]
        internal double? ArchiveSplitWidthOverride
        {
            get
            {
                double width = Config.NormalizeArchiveSplitWidth(ArchiveSplitWidth);
                return ArchiveSplitWidthIsExplicit || width != Config.ArchiveSplitWidthDefault ? width : null;
            }
            set
            {
                ArchiveSplitWidth = Config.NormalizeArchiveSplitWidth(value ?? Config.ArchiveSplitWidthDefault);
                ArchiveSplitWidthIsExplicit = value.HasValue;
            }
        }

        [JsonConverter(typeof(DesktopPreferenceColumnWidthsConverter))]
        public Dictionary<string, double> ColumnWidths { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, bool> ColumnVisibility { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> ColumnOrder { get; set; } = new(StringComparer.Ordinal);

        public PresentationProfile Clone() => new()
        {
            CompactDensity = CompactDensity, ArchiveMediaTiles = ArchiveMediaTiles,
            ReadingFontSize = ReadingFontSize, ArchiveThreadLayout = ArchiveThreadLayout,
            ArchiveSplitWidth = ArchiveSplitWidth,
            ArchiveSplitWidthIsExplicit = ArchiveSplitWidthIsExplicit,
            DiagnosticsProblemsCollapsed = DiagnosticsProblemsCollapsed,
            DiagnosticsActivityCollapsed = DiagnosticsActivityCollapsed,
            InspectorSplitModeOverride = InspectorSplitModeOverride,
            ColumnWidths = ColumnWidths == null ? new(StringComparer.Ordinal) : new(ColumnWidths, StringComparer.Ordinal),
            ColumnVisibility = ColumnVisibility == null ? new(StringComparer.Ordinal) : new(ColumnVisibility, StringComparer.Ordinal),
            ColumnOrder = ColumnOrder == null ? new(StringComparer.Ordinal) : new(ColumnOrder, StringComparer.Ordinal)
        };
    }

    /// <summary>Host-owned consent. Plugin settings and metadata cannot grant it.</summary>
    public sealed record SourceMediaIntegrityPermission(string PluginOwnerId, string SourceId,
        bool AllowProviderSizeMd5Mismatch, long Revision)
    {
        public static string CreateKey(string pluginOwnerId, string sourceId)
        {
            ValidateIdentity(pluginOwnerId, nameof(pluginOwnerId));
            ValidateIdentity(sourceId, nameof(sourceId));
            return Uri.EscapeDataString(pluginOwnerId) + "/" + Uri.EscapeDataString(sourceId);
        }

        internal static void ValidateIdentity(string value, string name)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 256 || value.Any(char.IsControl))
                throw new ArgumentException("A bounded source/owner identity is required.", name);
        }
    }

    /// <summary>What a settings load that failed fell back to.</summary>
    internal enum SettingsLoadProblem { None, RecoveredFromBackup, DefaultsInUse }
    internal enum ProfileOrigin { Unbound, ConfirmedNew, ExistingValid, BackupRecovery, ExistingMissingSettings, Damaged, Unsupported }

    public partial class Config : IJsonOnDeserializing, IJsonOnDeserialized
    {
        private string? _profileDirectory;
        private ProfileLease? _writeLease;
        /// <summary>The profile folder these settings belong to; null for settings not bound to a profile.</summary>
        [JsonIgnore] internal string? ProfileDirectory => _profileDirectory;
        [JsonIgnore] internal ProfileOrigin Origin { get; private set; }
        [JsonIgnore] internal bool AllowsOrdinaryWrites => Origin is ProfileOrigin.Unbound or ProfileOrigin.ConfirmedNew or ProfileOrigin.ExistingValid;
        internal void EnsureOrdinaryWritesAllowed()
        {
            if (!AllowsOrdinaryWrites) throw new InvalidOperationException($"Settings recovery requires an explicit recovery decision ({Origin}); existing files were preserved.");
        }
        private string _relativePathBaseDirectory = Path.GetFullPath(Environment.CurrentDirectory);
        [JsonIgnore] internal string DownloadPathBaseDirectory => _relativePathBaseDirectory;
        private string _theme = "Dark";
        private string _animations = "System";
        private string _language = "en";
        private string _workspaceMode = "Barebones";
        private int _videoVolume = 70;
        private string _galleryPlaybackMode = "Manual";
        private int _gallerySlideshowSeconds = 5;
        private string _gallerySlideshowVideoRule = nameof(Desktop.SlideshowVideoRule.PlayOnce);
        private int _gallerySlideshowVideoSeconds = GallerySlideshowVideoSecondsDefault;
        private int _gallerySlideshowVideoRepeats = GallerySlideshowVideoRepeatsDefault;
        private double _windowWidth = 1380;
        private double _windowHeight = 850;
        private double? _windowPositionX;
        private double? _windowPositionY;
        private Dictionary<string, PresentationProfile> _layoutProfiles = new(StringComparer.Ordinal);
        private Dictionary<string, PresentationProfile>? _deserializedLayoutProfiles;
        private string _lastExportDirectory = string.Empty;
        private string _statusPageSegment = StatusPageSegmentStatistics;
        private string _galleryFrameDirectory = string.Empty;

        public Desktop.Commands.ShortcutBindingsSection ShortcutBindings { get; set; } = new();
        public int SchemaVersion { get; set; } = 1;
        /// <summary>
        /// Revision of the one-shot preference-default migrations (1: archive list width 270 to 330,
        /// 2: Booru tag count 12 to automatic, 3: media verification interval 24 to 72 hours).
        /// A new profile starts at the current value; a file without the field is read as 0 (see OnDeserializing), so an old value is
        /// migrated exactly once and values the person chooses after the migration are kept.
        /// </summary>
        public int PreferenceDefaultsRevision { get; set; } = CurrentPreferenceDefaultsRevision;
        internal const int CurrentPreferenceDefaultsRevision = 6;

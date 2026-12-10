using System;
using System.Collections.Generic;
using System.Globalization;

namespace MeowChan.Desktop.Localization;

/// <summary>
/// Texts for early Settings draft editing, dynamic settings loading states, early Status/Diagnostics startup truth,
/// and the global title-bar startup verification indicator (Paket 6). Registered in <see cref="BuiltInCatalog"/> on integration.
/// </summary>
internal static class SettingsStatusEarlyCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("settings.early.savePending",
            "Saving is available as soon as the session is ready. Your draft changes are kept.",
            "Speichern ist verfügbar, sobald die Sitzung bereit ist. Deine Entwurfsänderungen bleiben erhalten."),
        ("settings.early.actionPending",
            "Available as soon as the session is ready.",
            "Verfügbar, sobald die Sitzung bereit ist."),
        ("settings.early.draftBanner",
            "Session is starting — you can browse and edit settings now. Save becomes available when ready.",
            "Sitzung startet — du kannst Einstellungen jetzt durchsehen und bearbeiten. Speichern wird verfügbar, sobald alles bereit ist."),
        ("settings.early.booruAccountsLoading",
            "Booru account sources are loading…",
            "Booru-Kontoquellen werden geladen…"),
        ("settings.early.downloadStorageLoading",
            "Download storage management is available as soon as the catalog is ready.",
            "Die Download-Speicherverwaltung ist verfügbar, sobald der Katalog bereit ist."),
        ("settings.early.mediaFoldersLoading",
            "Media folder changes are available as soon as the session is ready.",
            "Änderungen an Medienordnern sind verfügbar, sobald die Sitzung bereit ist."),
        ("settings.early.marketplaceLoading",
            "Marketplace settings are available as soon as plugins are ready.",
            "Marktplatz-Einstellungen sind verfügbar, sobald die Plugins bereit sind."),
        ("settings.early.postFiltersLoading",
            "Active post filter count is loading…",
            "Anzahl aktiver Post-Filter wird geladen…"),
        ("settings.early.booruTabSourcesLoading",
            "Installed Booru sources are still loading.",
            "Installierte Booru-Quellen werden noch geladen."),
        ("status.early.verifying",
            "Verifying: {0}",
            "Abgleich: {0}"),
        ("status.early.verifyingTooltip",
            "Verifying session ({0}). Click to open Status.",
            "Sitzung wird abgeglichen ({0}). Klicken, um Status zu öffnen."),
        ("status.early.recoveryFailed",
            "Startup failed",
            "Start fehlgeschlagen"),
        ("status.early.recoveryFailedTooltip",
            "Session recovery failed. Click to open Status and Diagnostics.",
            "Sitzungswiederherstellung fehlgeschlagen. Klicken, um Status und Diagnose zu öffnen."),
        ("status.early.phase.catalog",
            "Checking catalog",
            "Katalog wird geprüft"),
        ("status.early.phase.plugins",
            "Loading plugins",
            "Plugins werden geladen"),
        ("status.early.phase.downloads",
            "Restoring downloads",
            "Downloads werden wiederhergestellt"),
        ("status.early.phase.starting",
            "Starting session",
            "Sitzung startet"),
        ("status.early.diagnosticsPhase",
            "Startup phase: {0}",
            "Startphase: {0}"),
        ("status.early.diagnosticsPhaseDetails",
            "MeowChan is still starting ({0}). Session actions become available automatically once verification finishes.",
            "MeowChan startet noch ({0}). Sitzungsaktionen werden automatisch verfügbar, sobald der Abgleich abgeschlossen ist."),
        ("status.early.statisticsRecoveryUnavailable",
            "Statistics are unavailable after a failed session recovery.",
            "Die Statistik ist nach einer fehlgeschlagenen Sitzungswiederherstellung nicht verfügbar."),
        ("status.early.performanceRecoveryUnavailable",
            "Performance monitor is unavailable after a failed session recovery.",
            "Der Leistungsmonitor ist nach einer fehlgeschlagenen Sitzungswiederherstellung nicht verfügbar."),
    ];

    private static readonly Dictionary<string, (string English, string German)> Fallback = BuildFallback();

    private static Dictionary<string, (string English, string German)> BuildFallback()
    {
        Dictionary<string, (string English, string German)> map = new(Entries.Length, StringComparer.Ordinal);
        foreach ((string key, string english, string german) in Entries)
            map[key] = (english, german);
        return map;
    }

    /// <summary>
    /// Resolves through <see cref="Texts.T(string, object?[])"/> so every bundled and custom language pack is used once
    /// <see cref="BuiltInCatalog"/> registers <see cref="Entries"/>; falls back to the built-in EN/DE entry if unregistered.
    /// </summary>
    internal static string T(string key, params object?[] arguments)
    {
        string resolved = arguments.Length == 0 ? Texts.T(key) : Texts.T(key, arguments);
        if (!string.Equals(resolved, key, StringComparison.Ordinal)) return resolved;
        if (!Fallback.TryGetValue(key, out var entry)) return resolved;
        string template = string.Equals(Texts.Language, "de", StringComparison.OrdinalIgnoreCase)
            ? entry.German : entry.English;
        if (arguments.Length == 0) return template;
        try { return string.Format(Texts.Culture, template, arguments); }
        catch (FormatException) { return template; }
    }
}

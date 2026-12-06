using System;
using System.Collections.Generic;

namespace MeowChan;

/// <summary>
/// Synonyms for the settings search: words people use for a setting that its label does not contain ("dark mode" for the
/// colour scheme, "speicher" for a cache size). They are search data, not shown text, so they are kept in English and German
/// for every interface language; the English texts of the labels are searched as well. A setting is named by its input
/// ("ClipboardUrlLimitInput" has the key "ClipboardUrlLimit").
/// </summary>
internal static class SettingsSearchAliases
{
    private static readonly Dictionary<string, string> ByKey = new(StringComparer.Ordinal)
    {
        ["WorkspaceMode"] = "view mode minimal simple advanced barebones ansicht modus einfach erweitert arbeitsansicht",
        ["UpdateInterval"] = "update release cadence schedule aktualisierung takt",
        ["UpdateRetry"] = "update offline reconnect backoff aktualisierung wartezeit",
        ["SaveArchiveThumbnailsWhenOriginalMissing"] = "archive archived thumbnail thumbnails preview 404 2ch missing original fallback archiv archiviert vorschaubild vorschaubilder vorschau original fehlt",
        ["Language"] = "locale translation sprache übersetzung deutsch english",
        ["Theme"] = "oled amoled sepia schwarz black dark mode light mode dark light dunkel hell dunkelmodus nachtmodus farbschema appearance design color scheme darstellung",
        ["AccentColor"] = "accent color colour picker palette hex rgb hsv contrast wcag reset akzent akzentfarbe farbwähler palette kontrast zurücksetzen",
        ["ThemeColors"] = "accent color colour customize palette presets contrast orange blue green violet pink grey akzent akzentfarbe farben anpassen vorlagen kontrast orange blau grün violett rosa grau",
        ["AccentColorMode"] = "accent color colour media dynamic medium system custom palette adaptive theme akzent akzentfarbe medium bild dynamisch system eigene farbe",
        ["DisableEffectsOnBatteryOrRdp"] = "effects battery power saver rdp remote desktop vnc performance energy effekte akku akkubetrieb energiesparmodus remotedesktop leistung motion bewegung saving energiesparen disable off aus",
        ["MediaAccentTransitionMs"] = "accent transition fade duration milliseconds animation speed akzent übergang dauer millisekunden geschwindigkeit",
        ["MediaAccentCacheEntries"] = "accent cache memory entries palette quantization lru akzent zwischenspeicher einträge speicher",
        ["Animations"] = "motion effects transitions reduce reduced full auto off composition bewegung effekte animation voll reduziert aus weniger bewegung",
        ["ElevationAndFocusGlow"] = "elevation shadow glow focus hover depth height höhenstufen schatten fokus glow schein tiefe effekte",
        ["MotionEasing"] = "animation curve easing speed transition ease animationskurve beschleunigung übergang",
        ["MotionFeedback"] = "animation hover press feedback buttons fade bewegung rückmeldung schaltflächen",
        ["MotionSurfaces"] = "animation overlay bar sidebar fade bewegung überlagerung leiste seitenleiste",
        ["MotionContent"] = "animation toast notification image fade highlight bewegung benachrichtigung bild einblenden",
        ["CompactDensity"] = "density spacing dense kompakt dichte abstand zeilenabstand",
        ["UiFont"] = "font family typeface system font interface text schrift schriftart systemschrift oberfläche",
        ["ReadingFont"] = "font family typeface system font reader reading posts schrift schriftart systemschrift lesen beiträge",
        ["MonoFont"] = "font family typeface monospace code system font schrift schriftart festbreite systemschrift",
        ["ReadingFontSize"] = "font text size zoom schrift schriftgröße lesen lesbarkeit",
        ["ReaderColorScheme"] = "theme palette colors colours farben lesefläche chan yotsuba futaba tomorrow photon",
        ["ReaderPostWidth"] = "width breite layout columns spalten",
        ["GalleryPlaybackMode"] = "slideshow autoplay diashow wiedergabe",
        ["GallerySlideshowSeconds"] = "slideshow interval delay diashow intervall sekunden",
        ["GalleryMediaFocus"] = "focus fullscreen fokus vollbild",
        ["GalleryOverlayControls"] = "controls buttons bedienelemente steuerung",
        ["GalleryAutoHideControls"] = "hide idle auto ausblenden",
        ["GalleryOverlayPostContext"] = "post context kontext text",
        ["GalleryThreadDockHeight"] = "gallery thread dock height panel sidebar bottom tags galerie thread-dock höhe seitenleiste unten",
        ["MediaFocusHidesHeader"] = "media focus mode fullscreen header title bar hide immersive medien fokusmodus vollbild kopfzeile titelleiste ausblenden",
        ["GalleryMinPictureHeight"] = "gallery bottom dock minimum picture height dip galerie unteres dock mindestbildhöhe",
        ["GalleryFilmstrip"] = "filmstrip thumbnails strip thumbnail preview filmstreifen vorschau vorschaubilder miniaturen layout reset gallery layout blocks galerie-layout zurücksetzen blöcke",
        ["GalleryFilmstripFlagFavorite"] = "filmstrip thumbnails heart favorite favourite flag badge mark filmstreifen vorschau herz favorit markierung abzeichen",
        ["GalleryFilmstripFlagRating"] = "filmstrip thumbnails rating stars number flag badge mark filmstreifen vorschau bewertung sterne zahl markierung abzeichen",
        ["GalleryFilmstripFlagUntagged"] = "filmstrip thumbnails untagged no tags tagging view flag badge mark filmstreifen vorschau ungetaggt keine tags tagging ansicht markierung abzeichen",
        ["MediaBadgeCollapseBelow"] = "badge badges marks flags dot dots collapse thumbnail size markierungen punkte abzeichen vorschau",
        ["MediaBadgeHideBelow"] = "badge badges marks flags hide thumbnail size markierungen ausblenden abzeichen vorschau",
        ["MediaBadgeMaxPerCorner"] = "badge badges marks flags corner thumbnail markierungen ecke abzeichen vorschau",
        ["VideoHardwareDecoding"] = "gpu cpu acceleration hardware decoding vlc hardwarebeschleunigung videodekodierung",
        ["VideoVolume"] = "audio sound volume lautstärke ton",
        ["RememberReadingPosition"] = "resume continue bookmark position weiterlesen lesestand",
        ["ReaderTagQuickSuggestionLimit"] = "tags quick suggestions frequent often used own tags thread reader tag bar vorschläge schnellvorschläge häufig eigene tags",
        ["ReaderFindHistoryLimit"] = "search find thread history recent queries suche suchen verlauf suchverlauf zuletzt",
        ["ReadingHistoryLimit"] = "history recent threads continue resume earlier places verlauf zuletzt gelesen weiterlesen frühere stellen",
        ["ReadingHistoryMenuEntries"] = "history menu recent threads continue resume right-click list verlauf menü zuletzt gelesen weiterlesen rechtsklick",
        ["ReaderTextlessLargeImages"] = "images pictures bigger larger no text image only media bilder größer ohne text nur bild medien",
        ["ReaderTextlessMediaWidth"] = "images pictures width bigger larger no text image only bilder breite größer ohne text nur bild",
        ["ReaderFocusedMediaEnlarge"] = "focus focused selected active post media enlarge zoom bigger fokus markiert vergrößern medien",
        ["ReaderFocusedMediaScalePercent"] = "focus focused selected active post media enlarge zoom percent fokus markiert vergrößern prozent",
        ["ReaderFocusedPostTopPaddingPercent"] = "focus focused post enlarge center centre vertical top padding viewport markiert post vergrößern zentrieren oben abstand puffer",
        ["ReaderHoverEnlarge"] = "hover pointer mouse preview zoom magnify enlarge überfahren zeiger maus vorschau vergrößern lupe",
        ["ReaderHoverEnlargeSize"] = "hover pointer mouse preview zoom size überfahren zeiger maus vorschau größe",
        ["ReaderHoverEnlargeDelayMs"] = "hover pointer mouse preview delay überfahren zeiger maus vorschau verzögerung",
        ["ReaderNavigationMode"] = "navigation arrows next previous thread post bar hide always show off keyboard only pfeile weiter zurück nächster voriger navigationsleiste ausblenden immer anzeigen aus nur tastatur",
        ["GalleryBackground"] = "gallery viewer image backdrop checkerboard transparency galerie bild hintergrund schachbrett transparenz",
        ["ViewerBackdropMode"] = "viewer background backdrop blurred media ambient glow solid letterbox effects betrachter hintergrund unscharfes medium ambient glühen farbschein einfarbig effekte",
        ["ViewerBackdropIntensityPercent"] = "viewer background backdrop blur ambient glow intensity strength percent effects betrachter hintergrund unschärfe ambient glühen intensität prozent effekte",
        ["UseSystemAccent"] = "system accent color highlight Windows macOS Linux portal systemakzent akzentfarbe systemfarbe",
        ["UseSystemFont"] = "system font interface typeface desktop OS systemschrift schriftart benutzeroberfläche",
        ["ViewerBackdropCacheEntries"] = "viewer backdrop blur ambient glow cache entries memory gallery betrachter hintergrund unscharf ambient glühen cache speicher einträge",
        ["GalleryWheelMode"] = "gallery mouse wheel scroll zoom browse next previous medium picture video ctrl control galerie mausrad scrollen zoomen blättern nächstes voriges medium bild strg",
        ["ReaderNavigationShowPosition"] = "navigation counter position number thread post bar x of y zähler position nummer navigationsleiste von",
        ["ReaderMediaSidebar"] = "sidebar side panel column media large full height focused post leiste seitenleiste medien groß volle höhe markiert",
        ["MediaSidebarInfo"] = "media sidebar info facts medienleiste infos fakten",
        ["ReaderMediaSidebarScope"] = "sidebar archive view large reader always where scope leiste seitenleiste archivansicht großer reader immer wo",
        ["ReaderMediaSidebarSide"] = "sidebar side left right position leiste seitenleiste links rechts seite",
        ["ReaderMediaSidebarWidth"] = "sidebar width splitter divider column leiste seitenleiste breite trennlinie",
        ["ReaderMediaSidebarMinimumWidth"] = "sidebar narrow window hide collapse width leiste seitenleiste schmal fenster ausblenden breite",
        ["ReaderMediaClick"] = "click medium image video inline play expand open in post sidebar gallery webm mp4 movie player in place klick medium bild video abspielen aufklappen vergrößern im post seitenleiste galerie wiedergabe",
        ["ReaderInlineVideoAutoplayMuted"] = "video autoplay automatic muted sound silent start automatisch stumm ton start",
        ["ReaderSidebarVideoAutoplay"] = "media sidebar viewer video autoplay automatic start play reader archive media page panel medienleiste video automatisch abspielen start",
        ["ReaderSidebarVideoLoop"] = "media sidebar viewer video repeat loop again replay medienleiste video wiederholen schleife erneut",
        ["ReaderQuotePreviewAutoplay"] = "quote preview hover reference reply number video gif autoplay animate play large medium zitatvorschau zitat überfahren antwortnummer video gif automatisch abspielen groß medium",
        ["ReaderQuotePreviewMuted"] = "quote preview hover video muted silent sound mute zitatvorschau video stumm ton leise",
        ["ReaderSidebarVideoStartMuted"] = "media sidebar viewer video muted silent sound mute start medienleiste video stumm ton leise start",
        ["ReaderKeepImagesExpanded"] = "keep expanded images open stay enlarged scroll page rebuild remember in post aufgeklappt bilder offen lassen vergrößert scrollen seite merken im post",
        ["GalleryVideoRepeat"] = "repeat loop video again replay inline reader gallery wiederholen schleife video erneut wiedergabe reader galerie",
        ["GalleryKeepVideoSpeed"] = "playback speed rate keep next video gallery geschwindigkeit tempo behalten nächstes video galerie",
        ["GalleryFrameDirectory"] = "saved video frame folder directory snapshot still image path gallery ordner gespeicherte video einzelbilder standbild pfad galerie",
        ["ReaderInlineVideoMaxPlayers"] = "video players memory limit count instances player speicher grenze anzahl",
        ["ReaderInlineVideoMaxFileMiB"] = "video size large file limit mib megabytes größe groß datei grenze",
        ["MediaFolders"] = "folder folders directory directories library local files scan rescan hashing add folder ordner medienordner verzeichnis verzeichnisse bibliothek lokale dateien durchsuchen hinzufügen",
        ["ReaderMediaStripLimit"] = "sidebar thumbnails strip files several images count limit leiste vorschaubilder streifen dateien mehrere bilder anzahl grenze",
        ["ReaderPreviewPrefetchPosts"] = "preload prefetch previews thumbnails ahead scrolling jump stable posts vorausladen vorschaubilder voraus scrollen springen stabil posts",
        ["ReaderPreviewSizeMemory"] = "remembered preview sizes memory aspect jump layout gemerkte vorschaugrößen speicher seitenverhältnis springen",
        ["ReaderExpandReplies"] = "replies answers comments expand open automatically auto unfold nested cards antworten kommentare aufklappen automatisch öffnen karten",
        ["ReaderMediaGrid"] = "grid tiles several images columns post layout raster kacheln mehrere bilder spalten anordnung",
        ["ReaderMediaGridTextLimit"] = "grid short text characters limit several images raster kurzer text zeichen grenze mehrere bilder",
        ["ShowShortcutHelp"] = "shortcuts keyboard hints tastenkürzel tastatur hilfe",
        ["ExportFilenameTemplate"] = "filename file name naming template pattern rename token placeholder export originals copy save dateiname dateinamen vorlage muster umbenennen platzhalter exportieren originale kopieren speichern",
        ["DownloadPath"] = "folder directory location target ordner verzeichnis speicherort ziel pfad",
        ["RecheckTimer"] = "interval refresh poll check timer intervall prüfen aktualisieren",
        ["Bandwidth"] = "speed throttle mbit geschwindigkeit tempo drosseln",
        ["ParallelDownloads"] = "concurrent threads connections gleichzeitig verbindungen",
        ["ParallelDownloadsSafety"] = "concurrent safety maximum sicherheit",
        ["Reserve"] = "disk space free space harddisk festplatte speicherplatz frei",
        ["ClipboardUrlLimit"] = "clipboard paste zwischenablage einfügen",
        ["ClipboardTextLimitKiB"] = "clipboard paste zwischenablage einfügen",
        ["SubmitUrlsOnPaste"] = "clipboard paste url automatic zwischenablage einfügen automatisch übernehmen",
        ["MonitorClipboardUrls"] = "clipboard paste watch automatic zwischenablage einfügen automatisch",
        ["AutomaticUpdates"] = "update upgrade version aktualisierung",
        ["PrereleaseUpdates"] = "beta preview vorabversion testversion",
        ["InformationNotifications"] = "notifications toast alerts messages benachrichtigungen meldungen",
        ["WarningNotifications"] = "notifications toast alerts messages benachrichtigungen meldungen",
        ["ErrorNotifications"] = "notifications toast alerts messages benachrichtigungen meldungen",
        ["SystemNotifyDownloads"] = "system notifications desktop os toast background downloads finished benachrichtigungen system hintergrund fertig",
        ["SystemNotifyImports"] = "system notifications desktop os toast background imports finished benachrichtigungen system hintergrund import fertig",
        ["SystemNotifyExports"] = "system notifications desktop os toast background exports finished benachrichtigungen system hintergrund export fertig",
        ["SystemNotificationsOnlyWhenInBackground"] = "system notifications only background foreground window focus benachrichtigungen nur hintergrund vordergrund fenster",
        ["SystemNotificationsMinIntervalMinutes"] = "system notifications minimum interval spacing bundle digest throttle spam benachrichtigungen mindestabstand minuten bündeln drosselung",
        ["SystemNotificationQuietHoursEnabled"] = "system notifications quiet hours do not disturb dnd schedule night ruhezeit ruhezeiten nacht nicht stören",
        ["SystemNotificationQuietHoursStart"] = "system notifications quiet hours start time from ruhezeit beginn start uhrzeit",
        ["SystemNotificationQuietHoursEnd"] = "system notifications quiet hours end time until ruhezeit ende bis uhrzeit",
        ["BoardAdmissionWizard"] = "board assistant wizard assistent",
        ["RestoreSession"] = "session restore startup wiederherstellen sitzung start",
        ["CloseToTray"] = "tray system tray taskbar background infobereich schließen hintergrund",
        ["ShutdownTimeLimitSeconds"] = "shutdown quit exit close hang stuck time limit timeout beenden schließen hängt zeitlimit herunterfahren",
        ["BulkRetryConfirmTargets"] = "bulk mass retry confirm threshold threads targets massen wiederholen bestätigung schwellenwert",
        ["MinimizeToTray"] = "tray system tray taskbar background infobereich minimieren hintergrund",
        ["StartInTray"] = "tray system tray taskbar background startup minimized infobereich start hintergrund minimiert",
        ["StatsHeaderIcons"] = "statistics header icons symbols words network disk graph statistik kopfleiste symbole wörter netz platte",
        ["FooterLayoutSection"] = "footer navigation bar buttons pages order reorder show hide visible taskbar fußleiste fusszeile navigationsleiste knöpfe seiten reihenfolge ausblenden einblenden sichtbar",
        ["ShowBooruActions"] = "booru danbooru actions tools page show hide footer master aktionen anzeigen ausblenden fußleiste",
        ["HeaderTagline"] = "tagline slogan quip fortune motto header title bar spruch kopfleiste titelleiste kopfzeile",
        ["HeaderTaglineIntervalMinutes"] = "tagline slogan quip interval rotate rotation minutes change spruch intervall wechsel wechseln minuten",
        // BD-02: the three limits of the bottom dock (words for the dock and what it shows, in English and German).
        ["BottomDockDefaultHeight"] = "bottom dock panel posts media answers half height size default size unteres dock leiste bereich posts medien antworten halb höhe größe standard",
        ["BottomDockMinHeight"] = "bottom dock panel posts media minimum height smallest snap rail unteres dock leiste bereich posts medien mindesthöhe kleinst einrasten schiene",
        ["BottomDockMaxHeightPercent"] = "bottom dock panel posts media maximum height share percent content area unteres dock leiste bereich posts medien maximalhöhe anteil prozent inhalthöhe",
        ["HeaderTaglineFixedId"] = "tagline slogan quip fortune motto fixed spruch fest",
        ["StatsHeaderGraph"] = "statistics graph network disk traffic statistik diagramm netz platte",
        ["StatsPersist"] = "statistics history save verlauf speichern statistik",
        ["TagStampSize"] = "stamp stempel quick tagging shortcut schnell taggen kürzel tags set",
        ["TagQueueWalkWindow"] = "walk window batch round queue durchgang runde fenster warteschlange tagging-warteschlange",
        ["TagQueueUndoDepth"] = "undo back history steps queue rückgängig zurücknehmen schritte verlauf warteschlange tagging-warteschlange",
        ["MediaTagListTop"] = "booru mode tag list sidebar tag counts top show all booru-modus tag-liste seitenleiste anzahl alle anzeigen",
        ["BooruResultTagsShown"] = "booru danbooru result list tag chips shown more limit compact tags per result booru-ergebnis liste tag-chips angezeigt mehr begrenzung kompakt",
        ["RestoreBooruSearchTabs"] = "booru danbooru search tabs restore startup history suche tabs wiederherstellen start verlauf",
        ["BooruSavedTabs"] = "booru danbooru save search tabs maximum suchen tabs speichern limit",
        ["BooruSavedResultsPerTab"] = "booru danbooru save search results preview cache maximum suchergebnisse vorschau speichern limit",
        ["BooruSearchTabs"] = "booru danbooru search tabs open limit total tabs session booru-suche tabs offen begrenzung maximal reiter",
        ["BooruClosedTabsDepth"] = "booru danbooru closed tabs reopen undo history stack depth limit geschlossene tabs wieder öffnen wiederherstellen verlauf stapel tiefe",
        ["BooruGallerySampleMiB"] = "booru danbooru gallery inline image sample larger largest size limit mib megabytes reduced booru-galerie bild größe größtes limit verkleinert",
        ["BooruPreviewCacheMiB"] = "booru danbooru search thumbnails previews memory cache keep paging back mib vorschau vorschaubilder suche speicher zwischenspeicher",
        ["BooruGalleryCacheMiB"] = "booru danbooru gallery inline image cache memory samples keep paging back mib booru-galerie bild speicher zwischenspeicher blättern zurück",
        ["MediaTagListWidth"] = "tag list width sidebar handle resize wide narrow booru layout breite tag-liste seitenleiste layout schmal breit",
        ["MediaPanelWidth"] = "media panel width sidebar preview large medium split view handle resize wide narrow medienleiste breite vorschau groß seitenleiste schmal breit",
        ["MediaTileGap"] = "media tile grid gap spacing density compact wide narrow medien kacheln raster abstand lücke dichte kompakt breit schmal",
        ["TileHoverPreview"] = "hover mouse pointer tile image enlarge video poster thumbnails preview maus überfahren zeiger kachel standbild miniatur vorschau",
        ["MediaPanelMinimumPageWidth"] = "media panel hide narrow page width threshold auto split view medienleiste ausblenden schmal seitenbreite schwelle automatisch",
        ["TaggingCardCount"] = "cards tinder karten kartenmodus card mode",
        ["TaggingCardsDefault"] = "cards tinder karten kartenmodus card mode start default beginnen standard",
        ["FolderSourceHashReadMiBPerMinute"] = "folder phash perceptual hash similarity throughput read budget bandwidth mib min ordner foto ähnlichkeit durchsatz lesebudget",
        ["PhotoHashEnabled"] = "phash perceptual hash similar photos duplicate visual similarity index foto ähnlich ähnliche duplikat wahrnehmung",
        ["PhotoHashVideoPostersEnabled"] = "phash video poster thumbnail similarity ähnlich vorschaubild standbild",
        ["PhotoHashDistance"] = "phash perceptual hash hamming distance bits threshold similar photos abstand schwelle bit ähnlich",
        ["BooruWatcherIntervalMinutes"] = "booru watcher polling schedule next check intervall taktung suchbeobachtung nächste prüfung",
        ["PhotoHashMaxResults"] = "phash similar photos max results limit count treffer ergebnisse anzahl",
        ["DownloadAttemptsPerFile"] = "auto retry network failure retries netzfehler wiederholen versuche",
        ["DownloadFirstRetryMinutes"] = "auto retry delay backoff wartezeit wiederholen minuten",
        ["DownloadLaterRetryMinutes"] = "auto retry delay backoff wartezeit wiederholen minuten",
        ["PhotoHashCpuPercent"] = "phash similar photos cpu target background throttle prozent hintergrund drosseln",
        ["PhotoHashParallelism"] = "phash similar photos concurrent jobs workers threads parallel gleichzeitig aufträge",
        ["PhotoHashFileMiB"] = "phash similar photos max file size mib dateigröße",
        ["PhotoHashMegapixels"] = "phash similar photos max resolution megapixels mp pixel auflösung",
        ["PhotoHashDecodeMiB"] = "phash similar photos decoder buffer memory ram mib puffer speicher",
        ["PhotoHashCacheMiB"] = "phash similar photos index cache database disk size mib datenbank speicher",
        ["PluginConsecutiveFailedStartLimit"] = "plugin worker consecutive failed start retry intervention restart limit startversuche neustart fehlgeschlagen",
        ["PluginExitDrainGraceSeconds"] = "plugin worker exit drain grace timeout kill process tree seconds beenden prozessbaum wartezeit sekunden",
        ["PageHeaderTitleMinWidth"] = "page header title width minimum maximum toolbar actions overflow more seitenkopf titel breite werkzeugzeile überlauf",
        ["PhotoHashStartupSeconds"] = "phash similar photos startup delay start karenz hintergrund",
        ["PhotoHashBatchSize"] = "phash similar photos batch transaction sqlite stapel transaktion",
        ["PhotoHashFailureEntries"] = "phash similar photos failed files memo failure cache fehler dateien",
        ["DroppedLinkFileMaxKiB"] = "drop link file url webloc desktop txt kib drag ziehen linkdatei",
        ["ContactSheetMaxTiles"] = "contact sheet png export tiles grid limit count kontaktbogen kacheln raster grenze anzahl",
        ["ArchivePageSize"] = "archive list page size threads per page pagination pager results archiv archivliste seitengröße seite threads pro seite blättern",
        ["ReaderFindMaxPosts"] = "reader find search in thread max posts limit scanned truncated suche im thread maximale posts geprüfte suchgrenze",
        ["ReaderFindMaxHits"] = "reader find search in thread max hits matches results limit truncated suche im thread maximale treffer ergebnisse suchgrenze",
        ["ReaderFindMaxTextMiB"] = "reader find search in thread max text budget size mib megabytes truncated suche im thread textbudget textmenge größe suchgrenze",
        ["YtDlpExecutablePath"] = "yt-dlp ytdlp video download link path executable binary program tool pfad programm datei videolink",
        ["YtDlpSocketTimeoutSeconds"] = "yt-dlp ytdlp video download link socket timeout network wait seconds netzwerkfrist zeitlimit sekunden wartezeit",
        ["PhotoHashWarmCacheMiB"] = "phash similar photos hash cache memory ram mib speicher sqlite",
        ["PhotoHashPosterBufferMiB"] = "phash video poster buffer memory ram mib puffer speicher",
        ["PhotoHashPosterMemoEntries"] = "phash video poster verification memo identity dateiprüfung",
        ["BackgroundOriginalMiB"] = "gallery reader background preload original buffer ram mib galerie vorschau puffer speicher",
        ["BackgroundDecodeMiB"] = "gallery reader background photo preview decode pixels ram mib galerie reader vorschau pixel",
        ["ThumbnailCacheMiB"] = "filmstrip reader thumbnail bitmap cache bytes ram mib filmstreifen kachel vorschau speicher",
        ["PhotoHashManifestCacheMiB"] = "phash similar photos manifest cache memory ram mib zwischenspeicher speicher",
        ["PhotoHashManifestCacheViews"] = "phash similar photos manifest cache views count directories ansichten anzahl",
        ["PhotoHashMemoEntries"] = "phash similar photos verified skipped memo cache entries memory ram einträge speicher",
        ["PhotoHashPassIntervalSeconds"] = "phash similar photos background pass interval pause seconds intervall sekunden",
        ["PhotoHashCandidateBatchSize"] = "phash similar photos background batch candidate page size stapel paket größe",
        ["PhotoHashPreviewParallelism"] = "phash similar photos preview thumbnail parallelism concurrent decode vorschau miniatur parallel",
        ["ToastActionSeconds"] = "toast notification action seconds stay open undo benachrichtigung hinweis aktion sekunden rückgängig",
        ["ToastWarningSeconds"] = "toast notification warning seconds stay open benachrichtigung warnung sekunden",
        ["ToastMinimumSeconds"] = "toast notification minimum reading time seconds benachrichtigung hinweis mindestlesezeit sekunden",
        ["ToastMaximumSeconds"] = "toast notification maximum reading time seconds benachrichtigung hinweis höchstlesezeit sekunden",
        ["TileHoverDelayMilliseconds"] = "hover mouse pointer tile preview delay milliseconds maus zeiger kachel vorschau verzögerung millisekunden",
        ["TileHoverMaximumEdgePixels"] = "hover tile preview maximum edge pixels size scale kachel vorschau kantenlänge pixel größe",
    };

    public static IReadOnlyList<string> For(string? key, string categoryId)
    {
        var result = new List<string>();
        if (key != null && ByKey.TryGetValue(key, out string? own)) result.Add(own);
        // A setting a quick settings popover offers is also found by the popover's words.
        if (key != null && MeowChan.Desktop.QuickSettingsSurfaces.Contains(key))
            result.Add("popover quick settings schnelleinstellungen");
        if (key != null)
        {
            if (key.Contains("Cache", StringComparison.Ordinal)) result.Add("cache puffer zwischenspeicher speicher memory ram");
            if (key.EndsWith("MiB", StringComparison.Ordinal) || key.EndsWith("GiB", StringComparison.Ordinal)
                || key.EndsWith("KiB", StringComparison.Ordinal) || key.Contains("Heap", StringComparison.Ordinal))
                result.Add("size memory storage megabytes gigabytes speicher größe");
            if (key.Contains("Limit", StringComparison.Ordinal) || key.Contains("Max", StringComparison.Ordinal))
                result.Add("limit limits maximum budget quota grenze grenzen höchstens");
            if (key.Contains("Heap", StringComparison.Ordinal) || key.Contains("Workers", StringComparison.Ordinal))
                result.Add("memory ram performance process worker arbeitsspeicher prozess");
            if (key.StartsWith("FolderSource", StringComparison.Ordinal)) result.Add("folder folders media folders directory scan hashing ordner medienordner verzeichnis durchsuchen");
            if (key.StartsWith("Import", StringComparison.Ordinal)) result.Add("import einlesen");
            if (key.StartsWith("Export", StringComparison.Ordinal)) result.Add("export ausgabe");
            if (key.Contains("Tag", StringComparison.Ordinal)) result.Add("tags labels schlagwörter");
            if (key.StartsWith("TagQueue", StringComparison.Ordinal)) result.Add("tagging queue warteschlange vormerken tagging-warteschlange");
            if (key.StartsWith("TaggingCard", StringComparison.Ordinal)) result.Add("cards tinder decision entscheidung karten kartenmodus card mode");
            if (key.Contains("Favorite", StringComparison.Ordinal)) result.Add("favorites favoriten");
            if (key.Contains("Bookmark", StringComparison.Ordinal)) result.Add("bookmarks lesezeichen");
            if (key.StartsWith("Stats", StringComparison.Ordinal)) result.Add("statistics graph statistik diagramm");
        }
        if (categoryId == "settings.worker-budgets") result.Add("storage resources limits speicher ressourcen grenzen");
        if (categoryId == "settings.shortcuts") result.Add("keyboard shortcuts hotkeys keybindings keys tastatur tastenkürzel kürzel belegung");
        return result;
    }
}

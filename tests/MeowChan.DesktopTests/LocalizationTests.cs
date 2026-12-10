using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[CollectionDefinition("Localization", DisableParallelization = true)]
public sealed class LocalizationCollection { }

[Collection("Localization")]
public sealed class LocalizationTests : IDisposable
{
    public LocalizationTests() => Reset();
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    // Keep exact EN/DE and invalid/partial custom-pack assertions isolated from shipped previews.
    private static void Reset()
    {
        Texts.InitializeWithoutBundlesForTests();
        Texts.SetLanguage("en");
    }

    [Fact]
    public void BuiltInsHaveMatchingKeysAndFormattingContracts()
    {
        Assert.Empty(Texts.ValidateBuiltInCatalogs());
        Assert.Equal(new[] { "en", "de" }, Texts.Languages.Select(language => language.Code));
        Assert.Equal("Simple", Texts.T("mode.simple"));
        Assert.Equal("Advanced", Texts.T("mode.advanced"));
        Assert.Equal("Barebones", Texts.T("mode.barebones"));
    }

    [Fact]
    public void InterruptedTransferConfirmationHasItsOwnShortActionInEveryShippedLanguage()
    {
        Texts.Initialize();
        (string Code, string Discard)[] labels =
        [
            ("en", "Discard"), ("de", "Verwerfen"), ("cs", "Zahodit"), ("es", "Descartar"),
            ("fr", "Abandonner"), ("it", "Scarta"), ("ja", "破棄"), ("ko", "버리기"),
            ("pl", "Odrzuć"), ("pt-BR", "Descartar"), ("ru", "Отбросить"), ("zh-Hans", "丢弃")
        ];
        Assert.Equal(Texts.Languages.Select(language => language.Code).Order(), labels.Select(label => label.Code).Order());
        foreach (var (code, discard) in labels)
        {
            Texts.SetLanguage(code);
            Assert.Equal(discard, Texts.Own("transfer.interrupted.confirmDiscard"));
            Assert.False(string.IsNullOrWhiteSpace(Texts.Own("archive.cleanup.error.inventory")));
            string question = Texts.T("transfer.interrupted.confirmWithSize", 12, "24 KiB");
            Assert.Contains("12", question);
            Assert.Contains("24 KiB", question);
            Assert.True(question.EndsWith('?') || question.EndsWith('？'));
        }
    }

    [Fact]
    public void ClearSelectionUsesDeselectWordingInEveryShippedLanguage()
    {
        Texts.Initialize();
        (string Code, string Full, string Short)[] labels =
        [
            ("en", "Clear selection", "Clear"), ("de", "Auswahl aufheben", "Aufheben"),
            ("cs", "Zrušit výběr", "Zrušit"), ("es", "Quitar selección", "Quitar selección"),
            ("fr", "Désélectionner tout", "Désélectionner"), ("it", "Annulla selezione", "Annulla"),
            ("ja", "選択を解除", "解除"), ("ko", "선택 해제", "해제"), ("pl", "Odznacz wszystko", "Odznacz"),
            ("pt-BR", "Desmarcar seleção", "Desmarcar"), ("ru", "Снять выбор", "Снять"),
            ("zh-Hans", "取消选择", "取消选择")
        ];
        Assert.Equal(Texts.Languages.Select(language => language.Code).Order(), labels.Select(label => label.Code).Order());
        foreach (var (code, full, shortLabel) in labels)
        {
            Texts.SetLanguage(code);
            Assert.Equal(full, Texts.Own("media.selection.clear"));
            Assert.Equal(shortLabel, Texts.Own("media.selection.clear.short"));
            Assert.Equal(full, Texts.Own("archive.cleanup.clearSelection"));
        }
    }

    [Theory]
    [InlineData("en", "Paste a thread or board URL above and press Add. Progress appears here; saved threads open in the Archive.")]
    [InlineData("de", "Oben eine Thread- oder Board-URL einfügen und Hinzufügen drücken. Hier erscheint der Fortschritt; gespeicherte Threads liest du im Archiv.")]
    public void DownloadsEmptyStateExplainsWhereProgressAndSavedThreadsAppear(string language, string expected)
    {
        Texts.SetLanguage(language);

        Assert.Equal(expected, Texts.Own("downloads.empty"));
    }

    [Fact]
    public void CultureIsResolvedOncePerLanguageAndFollowsLanguageChanges()
    {
        Texts.SetLanguage("de");
        Assert.Same(Texts.Culture, Texts.Culture);
        Assert.Equal("de", Texts.Culture.Name);

        Texts.SetLanguage("en");
        Assert.Equal("en", Texts.Culture.Name);
    }

    [Theory]
    [InlineData("zh-CN", "zh-Hans")]
    [InlineData("zh-SG", "zh-Hans")]
    [InlineData("zh-TW", "en")]
    [InlineData("pt-BR", "pt-BR")]
    [InlineData("de-CH", "de")]
    [InlineData("fr-CA", "fr")]
    [InlineData("sv-SE", "en")]
    public void StartupCultureFollowsInstalledPackParents(string culture, string expected)
    {
        Texts.Initialize();
        Assert.Equal(expected, Texts.ResolveCulture(CultureInfo.GetCultureInfo(culture)));
    }

    [Fact]
    public void ActiveLanguageWinsAndEnglishIsUsedOnlyForMissingKeysOrBrokenFormats()
    {
        Texts.SetLanguage("de");

        Assert.Equal("1 / 8 gespeichert / ausgewählt (12,5 %)", Texts.T("progress.media", 1, 8, 12.5));
        Assert.Equal("no.such.key", Texts.T("no.such.key"));
        Assert.Equal("no.such.key", Texts.T("no.such.key", 1));
        // Mismatched arguments fall back to the English text, which stays unformatted when it cannot be formatted either.
        Assert.Equal("{0} / {1} media", Texts.T("progress.mediaOf", 1));
        Assert.Equal("1 / 2 Medien", Texts.T("progress.mediaOf", 1, 2));
        Texts.SetLanguage("en");
        Assert.Equal("{0} / {1} media", Texts.T("progress.mediaOf", 1));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void EveryLinuxStartupFailureHasLocalizedGuidance(string language)
    {
        Texts.SetLanguage(language);
        foreach (var kind in Enum.GetValues<MeowChan.Desktop.LinuxVideoPreflightErrorKind>())
        {
            if (kind == MeowChan.Desktop.LinuxVideoPreflightErrorKind.None) continue;
            var result = new MeowChan.Desktop.LinuxVideoPreflightResult(kind);
            Assert.NotEqual(result.MessageKey, Texts.T(result.MessageKey));
            Assert.Contains("MeowChan", Texts.T(result.MessageKey));
        }
    }

    [Fact]
    public void SwitchingLanguageFormatsNumbersWithoutChangingProcessCulture()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        Texts.SetLanguage("DE");

        Assert.Equal("de", Texts.Language);
        Assert.Equal("Einstellungen", Texts.T("settings.title"));
        Assert.Equal("1 / 8 gespeichert / ausgewählt (12,5 %)", Texts.T("progress.media", 1, 8, 12.5));
        Assert.Equal(original, CultureInfo.CurrentCulture);
    }

    [Theory]
    [InlineData("en", "settings.light", "Light")]
    [InlineData("en", "settings.dark", "Dark")]
    [InlineData("de", "settings.light", "Hell")]
    [InlineData("de", "settings.dark", "Dunkel")]
    public void BothThemeToggleTargetsHaveTranslatedLabels(string language, string key, string expected)
    {
        Texts.SetLanguage(language);

        Assert.Equal(expected, Texts.T(key));
    }

    [Fact]
    public void MissingDirectoryDoesNotWriteOrWarn()
    {
        using TempDirectory directory = new TempDirectory();
        string missing = Path.Combine(directory.Path, "LanguagePacks");

        Texts.InitializeWithoutBundlesForTests(missing);

        Assert.False(Directory.Exists(missing));
        Assert.Empty(Texts.Warnings);
        Assert.Equal(2, Texts.Languages.Count);
    }

    [Fact]
    public void PartialPackUsesEnglishForMissingKeysAndSupportsPlainText()
    {
        using TempDirectory directory = new TempDirectory();
        WritePack(directory, "fr", new Dictionary<string, string>
        {
            ["settings.title"] = "Préférences",
            ["downloads.empty"] = "<Button>Texte simple</Button>",
            ["future.key"] = "Ignored by this version"
        });

        Texts.InitializeWithoutBundlesForTests(directory.Path);
        Texts.SetLanguage("fr");

        Assert.Empty(Texts.Warnings);
        Assert.Equal("Préférences", Texts.T("settings.title"));
        Assert.Equal("Open folder", Texts.T("action.openFolder"));
        Assert.Equal("<Button>Texte simple</Button>", Texts.T("downloads.empty"));
        Assert.Equal("future.key", Texts.T("future.key"));
    }

    [Fact]
    public void UserPackWithOldBytePlaceholdersStillLoadsAndUsesTheNewSizeMessage()
    {
        using TempDirectory directory = new();
        WritePack(directory, "fr", new Dictionary<string, string>
        {
            ["settings.title"] = "Mes préférences",
            ["transfer.interrupted.confirm"] = "Opérations : {0} · supprimer {1:N0} octets",
            ["media.fact.byteSize"] = "{1} ({0:N0} octets)"
        });

        Texts.InitializeWithoutBundlesForTests(directory.Path);
        Texts.SetLanguage("fr");

        Assert.Empty(Texts.Warnings);
        Assert.Equal("fr", Texts.Language);
        Assert.Equal("Mes préférences", Texts.T("settings.title"));
        Assert.Equal("Discard the interrupted operations (1) and delete 1,5 KiB?",
            Texts.T("transfer.interrupted.confirmWithSize", 1, SizeText.Format(1536)));
    }

    [Theory]
    [InlineData("es")]
    [InlineData("es-MX")]
    public void UserPackWithTagSummaryFormatsFromV113RemainsSelectable(string code)
    {
        using TempDirectory directory = new TempDirectory();
        WritePack(directory, code, new Dictionary<string, string>
        {
            ["tags.dialog.summary"] = "En este archivo multimedia: {0} · etiquetas propias: {1}",
            ["tags.dialog.summaryMany"] = "En todas las apariciones marcadas: {0}, en algunas: {1} · etiquetas propias: {2}",
            ["settings.title"] = "Mis preferencias"
        });

        Texts.Initialize(directory.Path);

        Assert.Contains(Texts.Languages, language => language.Code == code);
        Texts.SetLanguage(code);
        Assert.Equal(code, Texts.Language);
        Assert.Empty(Texts.Warnings);
        Assert.Equal("Mis preferencias", Texts.T("settings.title"));
        Assert.Equal("En este archivo multimedia: 2 · etiquetas propias: 5", Texts.T("tags.dialog.summary", 2, 5));
        Assert.Equal("En todas las apariciones marcadas: 2, en algunas: 3 · etiquetas propias: 5",
            Texts.T("tags.dialog.summaryMany", 2, 3, 5));
    }

    [Fact]
    public void CompleteRussianPackFromTheReleasedTagLoadsAsAUserPack()
    {
        using TempDirectory directory = new();
        string path = Path.Combine(directory.Path, "ru.json");
        using (var resource = typeof(LocalizationTests).Assembly.GetManifestResourceStream("ru-v113.json.gz")!)
        using (GZipStream gzip = new(resource, CompressionMode.Decompress))
        using (FileStream file = File.Create(path)) gzip.CopyTo(file);
        byte[] before = File.ReadAllBytes(path);
        for (int start = 0; start < 2; start++)
        {
            Texts.Initialize(directory.Path);
            Texts.SetLanguage("ru");
            Assert.Empty(Texts.Warnings);
            Assert.Equal("ru", Texts.Language);
            Assert.Equal("Настройки", Texts.Own("settings.title"));
            Assert.Null(Texts.Own("booru.ui.repair.openPlugin"));
            Assert.Null(Texts.Own("plugins.filesHint"));
            Assert.Equal(before, File.ReadAllBytes(path));
        }
    }

    [Theory]
    [InlineData("viewer.playback.numberHelp", "Ayuda")]
    [InlineData("shell.tagline.quip.acmeanvils", "ACME")]
    [InlineData("downloads.copySessionUrls", "Copiar URL de la sesión ({0})")]
    [InlineData("booru.ui.post.favorites.few", "{0} favoritos en Danbooru")]
    [InlineData("booru.ui.page.resultsPerPage", "Resultados por página")]
    [InlineData("plugins.filesHint", "Elige un archivo con «{0}».")]
    [InlineData("archive.media.selection.help", "Ayuda de selección")]
    [InlineData("booru.media.provider.seen", "Visto: {0:g}, {1:g}")]
    [InlineData("shortcuts.window.keysHelp", "Ayuda de atajos")]
    [InlineData("downloads.watcher.counts", "{0} de {1}")]
    [InlineData("downloads.watcher.findingRow", "{0}: {1}")]
    [InlineData("savedSearch.readonly", "Las búsquedas son de solo lectura: {0}")]
    [InlineData("readerGroups.unavailable", "No se pueden cargar los grupos.\n{0}\n{1}")]
    public void PartialReleasedUserPackWithOnlyHistoricalKeysSurvivesTwoStarts(string key, string translation)
    {
        using TempDirectory directory = new();
        WritePack(directory, "es-MX", new() { [key] = translation });
        string path = Path.Combine(directory.Path, "es-MX.json");
        byte[] before = File.ReadAllBytes(path);
        for (int start = 0; start < 2; start++)
        {
            Texts.Initialize(directory.Path);
            Texts.SetLanguage("es-MX");
            Assert.Equal("es-MX", Texts.Language);
            Assert.Empty(Texts.Warnings);
            Assert.Equal("Settings", Texts.T("settings.title"));
            Assert.Equal(before, File.ReadAllBytes(path));
        }
    }

    [Theory]
    [InlineData("v1.1.3", true)]
    [InlineData("v1.1.3", false)]
    [InlineData("P53 base", true)]
    [InlineData("P52.4", true)]
    [InlineData("Booru Space reveal", true)]
    public void UserPackWithHistoricalBooruFormatsRemainsSelectable(string version, bool includeSettings)
    {
        using TempDirectory directory = new();
        Dictionary<string, string> strings = version switch
        {
            "v1.1.3" => new()
            {
                ["booru.ui.query.hint"] = "Hasta dos etiquetas y un término rating: opcional, enviados exactamente como se escriben (los separadores pasan a ser espacios simples). MeowChan no añade nada.",
                ["booru.ui.post.rating"] = "Clasificación de Danbooru: {0}",
                ["work.retryFailed"] = "No se pudo programar el reintento de medios: {0}",
                ["booru.ui.status.cooldown"] = "Las solicitudes a Danbooru están en pausa hasta las {0}; hasta entonces no se envía nada.",
                ["booru.ui.repair.openPlugin"] = "Abrir el complemento de Danbooru",
                ["booru.ui.original.Restricted"] = "Original restringido por Danbooru",
                ["booru.ui.post.favorites.one"] = "{0} favorito en Danbooru",
                ["booru.ui.add.post"] = "Publicación #{0} de Danbooru: {1}",
                ["booru.ui.watchers.catalogSize"] = "El catálogo local de Danbooru ocupa {0} de su límite de {1} ({2} %, publicaciones: {3}). Cuando esté lleno, los vigilantes y las descargas de originales ya no podrán guardar publicaciones nuevas. Puede aumentar el límite en Configuración → {4} → «{5}»."
            },
            "P53 base" => new()
            {
                ["booru.ui.loadFilter.count"] = "Resultados mostrados en esta página: {0} de {1}.",
                ["booru.ui.loadFilter.empty"] = "Ningún resultado de esta página coincide con el filtro de descarga.",
                ["work.retryFailed"] = "No se pudo programar el reintento de medios: {0}"
            },
            "Booru Space reveal" => new()
            {
                ["booru.previewPrivacy.reveal"] = "Mueve el puntero aquí o mantén pulsado Espacio para mostrar la vista previa"
            },
            _ => new()
            {
                ["booru.ui.loadFilter.count"] = "Filtro «{2}» · Resultados visibles: {0} de {1}.",
                ["booru.ui.loadFilter.empty"] = "Ningún resultado de esta página coincide con el filtro «{0}»."
            }
        };
        if (includeSettings) strings.Add("settings.title", "Mis preferencias");
        WritePack(directory, "es", strings);
        string path = Path.Combine(directory.Path, "es.json");
        byte[] before = File.ReadAllBytes(path);

        Texts.Initialize(directory.Path);
        Texts.SetLanguage("es");

        Assert.Equal("es", Texts.Language);
        Assert.Empty(Texts.Warnings);
        Assert.Equal(includeSettings ? "Mis preferencias" : "Settings", Texts.T("settings.title"));
        Assert.Equal("Results shown: 3 of 5 · “Saved” hides 2.", Texts.T("booru.ui.loadFilter.summary", 3, 5, "Saved", 2));
        Assert.Equal("Danbooru rating: General", Texts.T("booru.ui.post.providerRating", "General", "Danbooru"));
        Assert.Equal("The media retry could not be scheduled.", Texts.T("work.retryFailed"));
        Assert.Null(Texts.Own("booru.ui.repair.openPlugin"));
        Assert.Equal("Move the pointer here or hold V to reveal", Texts.T("booru.previewPrivacy.reveal", "V"));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void ArbitraryPlaceholderChangesStillRejectAUserPackWithAHistoricalKey()
    {
        using TempDirectory directory = new();
        WritePack(directory, "es-MX", new Dictionary<string, string>
        {
            ["booru.ui.status.cooldown"] = "Pausa hasta las {0:0.00}",
            ["settings.title"] = "Mis preferencias"
        });

        Texts.Initialize(directory.Path);

        Assert.DoesNotContain(Texts.Languages, language => language.Code == "es-MX");
        Assert.Single(Texts.Warnings);
    }

    [Fact]
    public void TranslationCanReorderPlaceholdersAndUseEscapedBraces()
    {
        using TempDirectory directory = new TempDirectory();
        WritePack(directory, "fr", new Dictionary<string, string>
        {
            ["diagnostics.filterCount"] = "{{Résultat}} {2} refusées, {0} ajoutées, {1} présentes"
        });
        Texts.InitializeWithoutBundlesForTests(directory.Path);
        Texts.SetLanguage("fr");

        Assert.Empty(Texts.Warnings);
        Assert.Equal("{Résultat} 3 refusées, 1 ajoutées, 2 présentes", Texts.T("diagnostics.filterCount", 1, 2, 3));
    }

    [Theory]
    [InlineData("{0} / {2}")]
    [InlineData("{0} / {1} ({2:0.00}%)")]
    [InlineData("{0,999999999} / {1} ({2:0.##}%)")]
    [InlineData("{0} / {1} ({2:0.##%)")]
    public void InvalidOrChangedPlaceholderContractsRejectTheWholePack(string translatedProgress)
    {
        using TempDirectory directory = new TempDirectory();
        WritePack(directory, "fr", new Dictionary<string, string>
        {
            ["settings.title"] = "Préférences",
            ["progress.media"] = translatedProgress
        });

        Texts.InitializeWithoutBundlesForTests(directory.Path);

        Assert.DoesNotContain(Texts.Languages, language => language.Code == "fr");
        Assert.Single(Texts.Warnings);
        Assert.Equal("Settings", Texts.T("settings.title"));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{")]
    [InlineData("{\"schemaVersion\":\"1\"}")]
    [InlineData("{\"schemaVersion\":2,\"code\":\"fr\",\"nativeName\":\"Français\",\"strings\":{\"settings.title\":\"Préférences\"}}")]
    [InlineData("{\"schemaVersion\":1,\"SchemaVersion\":1,\"code\":\"fr\",\"nativeName\":\"Français\",\"strings\":{\"settings.title\":\"Préférences\"}}")]
    [InlineData("{\"schemaVersion\":1,\"code\":\"fr\",\"nativeName\":\"Français\",\"strings\":{\"settings.title\":\"A\",\"settings.title\":\"B\"}}")]
    [InlineData("{\"schemaVersion\":1,\"code\":\"fr\",\"nativeName\":\"Français\",\"strings\":{\"settings.title\":false}}")]
    [InlineData("{\"schemaVersion\":1,\"code\":\"../fr\",\"nativeName\":\"Français\",\"strings\":{\"settings.title\":\"Préférences\"}}")]
    [InlineData("{\"schemaVersion\":1,\"code\":\"fr\",\"nativeName\":\"Français\",\"strings\":{\"unknown.key\":\"Only unknown keys\"}}")]
    public void InvalidPacksProduceWarningsWithoutBreakingOtherLanguages(string json)
    {
        using TempDirectory directory = new TempDirectory();
        File.WriteAllText(Path.Combine(directory.Path, "invalid.json"), json);
        WritePack(directory, "es", new Dictionary<string, string> { ["settings.title"] = "Ajustes" });

        Texts.InitializeWithoutBundlesForTests(directory.Path);
        Texts.SetLanguage("es");

        Assert.Single(Texts.Warnings);
        Assert.Equal("Ajustes", Texts.T("settings.title"));
        Assert.Contains(Texts.Languages, language => language.Code == "en");
        Assert.Contains(Texts.Languages, language => language.Code == "de");
    }

    [Fact]
    public void DuplicateLanguageCannotOverrideTheBuiltInCatalog()
    {
        using TempDirectory directory = new TempDirectory();
        WritePack(directory, "EN", new Dictionary<string, string> { ["settings.title"] = "Overridden" });

        Texts.InitializeWithoutBundlesForTests(directory.Path);

        Assert.Single(Texts.Warnings);
        Assert.Equal("Settings", Texts.T("settings.title"));
        Assert.Equal(2, Texts.Languages.Count);
    }

    [Fact]
    public void UnavailableSavedLanguageFallsBackAndWarningIsNotRepeated()
    {
        Texts.SetLanguage("de");
        Texts.SetLanguage("fr");
        Texts.SetLanguage("fr");

        Assert.Equal("en", Texts.Language);
        Assert.Equal("Settings", Texts.T("settings.title"));
        Assert.Single(Texts.Warnings);
    }

    [Fact]
    public void TooFewFormatArgumentsDoNotCrashTheDesktop()
    {
        Texts.SetLanguage("de");
        Assert.Equal("{0} / {1} saved / selected ({2:0.##}%)", Texts.T("progress.media", 1));
        Assert.Equal("unknown.key", Texts.T("unknown.key", 1));
    }

    [Fact]
    public void NotificationsOnlyFireOnActualLanguageChangesAndCanBeUnsubscribed()
    {
        int notifications = 0;
        EventHandler handler = (_, _) => notifications++;
        Texts.Changed += handler;
        try
        {
            Texts.SetLanguage("en");
            Texts.SetLanguage("de");
            Texts.SetLanguage("DE");
            Assert.Equal(1, notifications);
        }
        finally
        {
            Texts.Changed -= handler;
        }
        Texts.SetLanguage("en");
        Assert.Equal(1, notifications);
    }

    [Fact]
    public async Task ReadersSeeCompleteCatalogSnapshotsDuringLanguageChanges()
    {
        Task writer = Task.Run(() =>
        {
            for (int index = 0; index < 200; index++)
                Texts.SetLanguage(index % 2 == 0 ? "de" : "en");
        });
        Task[] readers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            for (int index = 0; index < 200; index++)
            {
                string result = Texts.T("progress.media", 1, 8, 12.5);
                Assert.True(result is "1 / 8 saved / selected (12.5%)" or "1 / 8 gespeichert / ausgewählt (12,5 %)", result);
            }
        })).ToArray();

        await Task.WhenAll(readers.Append(writer));
    }

    private static void WritePack(TempDirectory directory, string code, Dictionary<string, string> strings)
    {
        string json = JsonSerializer.Serialize(new { schemaVersion = 1, code, nativeName = "Test language", strings });
        File.WriteAllText(Path.Combine(directory.Path, code + ".json"), json);
    }
}

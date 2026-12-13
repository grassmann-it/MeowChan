using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

/// <summary>Markup, bounds, choices and language-refresh coverage for the Reader P1 editor.</summary>
[Collection("Localization")]
public sealed class ReaderSettingsEditorTests : IDisposable
{
    private static readonly string[] Languages = { "en", "de", "es", "fr", "ru", "cs", "it", "ja", "ko", "pl", "pt-BR", "zh-Hans" };
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace A = "https://github.com/avaloniaui";

    private static readonly (string Property, string LabelKey, string Minimum, string Maximum, string Page)[] Numbers =
    {
        (nameof(Config.ReaderThumbnailWidth), "settings.reader.thumbnailWidth", nameof(SettingsEditor.ReaderThumbnailWidthMinimum), nameof(SettingsEditor.ReaderThumbnailWidthMaximum), "SettingsReadingMediaPage"),
        (nameof(Config.ReaderOpeningMediaWidth), "settings.reader.openingMediaWidth", nameof(SettingsEditor.ReaderOpeningMediaWidthMinimum), nameof(SettingsEditor.ReaderOpeningMediaWidthMaximum), "SettingsReadingMediaPage"),
        (nameof(Config.ArchiveThreadPreviewSize), "settings.archive.threadPreviewSize", nameof(SettingsEditor.ArchiveThreadPreviewSizeMinimum), nameof(SettingsEditor.ArchiveThreadPreviewSizeMaximum), "SettingsReadingMediaPage"),
        (nameof(Config.ReaderFoldLines), "settings.reader.foldLines", nameof(SettingsEditor.ReaderFoldLinesMinimum), nameof(SettingsEditor.ReaderFoldLinesMaximum), "SettingsReadingMediaPage"),
        (nameof(Config.ReaderPreviewLines), "settings.reader.previewLines", nameof(SettingsEditor.ReaderPreviewLinesMinimum), nameof(SettingsEditor.ReaderPreviewLinesMaximum), "SettingsReadingMediaPage"),
        (nameof(Config.ReaderPreviewDelayMs), "settings.reader.previewDelay", nameof(SettingsEditor.ReaderPreviewDelayMsMinimum), nameof(SettingsEditor.ReaderPreviewDelayMsMaximum), "SettingsReadingMediaPage"),
        (nameof(Config.ReaderReplyStep), "settings.reader.replyStep", nameof(SettingsEditor.ReaderReplyStepMinimum), nameof(SettingsEditor.ReaderReplyStepMaximum), "SettingsReadingMediaPage"),
        (nameof(Config.ReaderReplyLines), "settings.reader.replyLines", nameof(SettingsEditor.ReaderReplyLinesMinimum), nameof(SettingsEditor.ReaderReplyLinesMaximum), "SettingsReadingMediaPage"),
        (nameof(Config.ReaderThreadingDepth), "settings.reader.threadingDepth", nameof(SettingsEditor.ReaderThreadingDepthMinimum), nameof(SettingsEditor.ReaderThreadingDepthMaximum), "SettingsReadingMediaPage"),
        (nameof(Config.ReadingHistoryLimit), "settings.reader.historyLimit", nameof(SettingsEditor.ReadingHistoryLimitMinimum), nameof(SettingsEditor.ReadingHistoryLimitMaximum), "SettingsReadingMediaPage"),
        (nameof(Config.ReadingHistoryMenuEntries), "settings.reader.historyMenuEntries", nameof(SettingsEditor.ReadingHistoryMenuEntriesMinimum), nameof(SettingsEditor.ReadingHistoryMenuEntriesMaximum), "SettingsReadingMediaPage"),
        (nameof(Config.ReaderTextlessMediaWidth), "settings.reader.textlessWidth", nameof(SettingsEditor.ReaderTextlessMediaWidthMinimum), nameof(SettingsEditor.ReaderTextlessMediaWidthMaximum), "SettingsReadingMediaPage"),
        (nameof(Config.ReaderFocusedMediaScalePercent), "settings.reader.focusedScale", nameof(SettingsEditor.ReaderFocusedMediaScalePercentMinimum), nameof(SettingsEditor.ReaderFocusedMediaScalePercentMaximum), "SettingsReadingMediaPage"),
        (nameof(Config.ReaderHoverEnlargeSize), "settings.reader.hoverSize", nameof(SettingsEditor.ReaderHoverEnlargeSizeMinimum), nameof(SettingsEditor.ReaderHoverEnlargeSizeMaximum), "SettingsReadingMediaPage"),
        (nameof(Config.ReaderHoverEnlargeDelayMs), "settings.reader.hoverDelay", nameof(SettingsEditor.ReaderHoverEnlargeDelayMsMinimum), nameof(SettingsEditor.ReaderHoverEnlargeDelayMsMaximum), "SettingsReadingMediaPage"),
        (nameof(Config.ReaderHoverVideoDelayMs), "settings.reader.hoverVideo.delay", nameof(SettingsEditor.ReaderHoverVideoDelayMsMinimum), nameof(SettingsEditor.ReaderHoverVideoDelayMsMaximum), "SettingsReadingMediaPage"),
        (nameof(Config.ReaderMediaSidebarWidth), "settings.reader.mediaSidebarWidth", nameof(SettingsEditor.ReaderMediaSidebarWidthMinimum), nameof(SettingsEditor.ReaderMediaSidebarWidthMaximum), "SettingsReadingMediaPage"),
        (nameof(Config.ReaderMediaSidebarMinimumWidth), "settings.reader.mediaSidebarMinimumWidth", nameof(SettingsEditor.ReaderMediaSidebarMinimumWidthMinimum), nameof(SettingsEditor.ReaderMediaSidebarMinimumWidthMaximum), "SettingsReadingMediaPage"),
        (nameof(Config.ReaderContentMinimumWidth), "settings.reader.contentMinimumWidth", nameof(SettingsEditor.ReaderContentMinimumWidthMinimum), nameof(SettingsEditor.ReaderContentMinimumWidthMaximum), "SettingsReadingMediaPage"),
        (nameof(Config.ReaderInlineVideoMaxPlayers), "settings.reader.inlineVideoPlayers", nameof(SettingsEditor.ReaderInlineVideoMaxPlayersMinimum), nameof(SettingsEditor.ReaderInlineVideoMaxPlayersMaximum), "SettingsReadingMediaPage"),
        (nameof(Config.ReaderInlineVideoMaxFileMiB), "settings.reader.inlineVideoMaxFile", nameof(SettingsEditor.ReaderInlineVideoMaxFileMiBMinimum), nameof(SettingsEditor.ReaderInlineVideoMaxFileMiBMaximum), "SettingsReadingMediaPage"),
        (nameof(Config.ReaderMediaStripLimit), "settings.reader.mediaStripLimit", nameof(SettingsEditor.ReaderMediaStripLimitMinimum), nameof(SettingsEditor.ReaderMediaStripLimitMaximum), "SettingsReadingMediaPage"),
        (nameof(Config.ReaderMediaGridTextLimit), "settings.reader.mediaGridText", nameof(SettingsEditor.ReaderMediaGridTextLimitMinimum), nameof(SettingsEditor.ReaderMediaGridTextLimitMaximum), "SettingsReadingMediaPage"),
        (nameof(Config.ReaderPreviewPrefetchPosts), "settings.reader.previewPrefetch", nameof(SettingsEditor.ReaderPreviewPrefetchPostsMinimum), nameof(SettingsEditor.ReaderPreviewPrefetchPostsMaximum), "SettingsReadingMediaPage"),
        (nameof(Config.ReaderPreviewSizeMemory), "settings.reader.previewSizeMemory", nameof(SettingsEditor.ReaderPreviewSizeMemoryMinimum), nameof(SettingsEditor.ReaderPreviewSizeMemoryMaximum), "SettingsReadingMediaPage"),
        (nameof(Config.PostFilterRuleLimit), "settings.limits.postFilterRules", nameof(SettingsEditor.PostFilterRuleLimitMinimum), nameof(SettingsEditor.PostFilterRuleLimitMaximum), "SettingsWorkerBudgetsPage"),
        (nameof(Config.HiddenPostLimit), "settings.limits.hiddenPosts", nameof(SettingsEditor.HiddenPostLimitMinimum), nameof(SettingsEditor.HiddenPostLimitMaximum), "SettingsWorkerBudgetsPage"),
    };

    private static readonly (string Name, string Minimum, string Maximum, string Key)[] ChoiceAndGalleryNumbers =
    {
        ("GalleryFitMaxUpscalePercentInput", nameof(SettingsEditor.GalleryFitMaxUpscalePercentMinimum), nameof(SettingsEditor.GalleryFitMaxUpscalePercentMaximum), "settings.gallery.fitUpscalePercent"),
    };

    public ReaderSettingsEditorTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    [Theory]
    [InlineData("en", "Expand replies on post focus",
        "Opens replies under the selected post and closes them when you move to another post. Replies you open or close yourself keep that state while the thread is open.")]
    [InlineData("de", "Antworten bei Postfokus aufklappen",
        "Öffnet Antworten unter dem markierten Post und klappt sie beim Wechsel zu einem anderen Post wieder ein. Von Hand geöffnete oder geschlossene Antworten behalten ihren Zustand, solange der Thread offen ist.")]
    [InlineData("cs", "Rozbalit odpovědi při výběru příspěvku",
        "Otevře odpovědi pod vybraným příspěvkem a při přechodu na jiný příspěvek je zavře. Ručně otevřené nebo zavřené odpovědi si zachovají svůj stav, dokud je vlákno otevřené.")]
    [InlineData("es", "Expandir las respuestas al seleccionar una publicación",
        "Abre las respuestas bajo la publicación seleccionada y las cierra al pasar a otra. Las respuestas que abras o cierres manualmente conservan su estado mientras el hilo siga abierto.")]
    [InlineData("fr", "Développer les réponses à la sélection d’un message",
        "Ouvre les réponses sous le message sélectionné et les referme au passage à un autre message. Les réponses ouvertes ou fermées manuellement conservent cet état tant que le fil est ouvert.")]
    [InlineData("it", "Espandi le risposte del post selezionato",
        "Apre le risposte sotto il post selezionato e le chiude quando passi a un altro post. Le risposte aperte o chiuse a mano mantengono il loro stato finché il thread è aperto.")]
    [InlineData("ja", "選択した投稿の返信を展開",
        "選択した投稿の下に返信を開き、別の投稿に移ると閉じます。手動で開閉した返信は、スレッドを開いている間その状態を保ちます。")]
    [InlineData("ko", "선택한 게시물의 답글 펼치기",
        "선택한 게시물 아래에 답글을 펼치고 다른 게시물로 이동하면 접습니다. 직접 펼치거나 접은 답글은 스레드가 열려 있는 동안 그 상태를 유지합니다.")]
    [InlineData("pl", "Rozwijaj odpowiedzi po wybraniu wpisu",
        "Otwiera odpowiedzi pod wybranym wpisem i zwija je po przejściu do innego wpisu. Odpowiedzi otwarte lub zamknięte ręcznie zachowują swój stan, dopóki wątek jest otwarty.")]
    [InlineData("pt-BR", "Expandir respostas ao selecionar uma postagem",
        "Abre as respostas abaixo da postagem selecionada e as fecha ao mudar de postagem. As respostas que você abrir ou fechar manualmente mantêm seu estado enquanto o tópico estiver aberto.")]
    [InlineData("ru", "Раскрывать ответы при выборе сообщения",
        "Открывает ответы под выбранным сообщением и сворачивает их при переходе к другому сообщению. Ответы, которые вы открыли или закрыли вручную, сохраняют своё состояние, пока открыт тред.")]
    [InlineData("zh-Hans", "选中帖子时展开回复",
        "展开选中帖子下的回复，切换到其他帖子时收起。手动展开或收起的回复会在主题打开期间保持该状态。")]
    public void ReplyExpansionSettingDescribesSelectionAndManualChoices(string language, string label, string hint) => RunWithSettingsResources(() =>
    {
        using SettingsEditor editor = new();
        Texts.SetLanguage(language);
        Assert.Equal(language, Texts.Language);
        Assert.Equal(label, editor.ReaderExpandRepliesLabel);
        Assert.Equal(hint, editor.ReaderExpandRepliesHint);
    });

    [Fact]
    public void EveryNumericReaderFieldUsesComponentBoundRangesAndHasAccessibleMarkup()
    {
        XDocument markup = Markup();
        foreach ((string property, string key, string minimum, string maximum, string pageName) in Numbers)
            AssertNumeric(markup, property + "Input", property, key, minimum, maximum, pageName);
        foreach ((string name, string minimum, string maximum, string key) in ChoiceAndGalleryNumbers)
            AssertNumeric(markup, name, "GalleryFitMaxUpscalePercent", key, minimum, maximum, "SettingsReadingMediaPage");

        XElement expander = Named(markup, "ReaderLongPostsSettings");
        Assert.Equal("False", (string?)expander.Attribute("IsExpanded"));
        Assert.Equal("{Binding ReaderLongPostsTitle}", (string?)expander.Attribute("Header"));
        // SP1: the row only exists while the fit is limited (a conditional row under its parent), instead of a hidden container.
        Assert.Equal("{Binding IsGalleryFitLimited}", (string?)Named(markup, "GalleryFitMaxUpscalePercentInput")
            .Ancestors().Select(ancestor => ancestor.Attribute(XName.Get("SettingsConditional.When", "clr-namespace:MeowChan.Desktop"))).First(attribute => attribute != null));
        Assert.Equal("{Binding IsGalleryFitLimited}", (string?)Named(markup, "GalleryFitMaxUpscalePercentInput").Attribute("IsEnabled"));
    }

    [Fact]
    public void DefaultsAndComponentBoundsAreExposedWithoutASecondLimitTable() => RunWithSettingsResources(() =>
    {
        Config defaults = new();
        using SettingsEditor editor = new();
        foreach ((string property, _, string minimumName, string maximumName, _) in Numbers)
        {
            PropertyInfo configProperty = typeof(Config).GetProperty(property)!;
            PropertyInfo minimum = typeof(SettingsEditor).GetProperty(minimumName)!;
            PropertyInfo maximum = typeof(SettingsEditor).GetProperty(maximumName)!;
            int min = (int)minimum.GetValue(editor)!;
            int max = (int)maximum.GetValue(editor)!;
            Assert.InRange((int)configProperty.GetValue(defaults)!, min, max);
            if (property == nameof(Config.ReaderContentMinimumWidth))
            {
                Assert.Equal(ReaderDisplayPreferences.ContentWidthMinimum, min);
                Assert.Equal(ReaderDisplayPreferences.ContentWidthMaximum, max);
                continue;
            }

            const BindingFlags constants = BindingFlags.NonPublic | BindingFlags.Static;
            Assert.Equal(typeof(Config).GetField(property + "Minimum", constants)!.GetRawConstantValue(), min);
            Assert.Equal(typeof(Config).GetField(property + "Maximum", constants)!.GetRawConstantValue(), max);
        }
        Assert.Equal(GalleryFitPreferences.MaxUpscalePercentMinimum, typeof(SettingsEditor).GetProperty(nameof(SettingsEditor.GalleryFitMaxUpscalePercentMinimum))!.GetValue(editor));
        Assert.Equal(GalleryFitPreferences.MaxUpscalePercentMaximum, typeof(SettingsEditor).GetProperty(nameof(SettingsEditor.GalleryFitMaxUpscalePercentMaximum))!.GetValue(editor));
    });

    [Fact]
    public void ReaderChoicesHaveStableSemanticValuesAndLanguageRefreshPreservesDrafts() => RunWithSettingsResources(() =>
    {
        using SettingsEditor editor = new();
        editor.SelectedReaderDateStyle = editor.ReaderDateStyleChoices.Single(choice => choice.Value == "SinceOp");
        editor.SelectedReaderSpoilers = editor.ReaderSpoilersChoices.Single(choice => choice.Value == "Hover");
        editor.SelectedGalleryFitUpscale = editor.GalleryFitUpscaleChoices.Single(choice => choice.Value == "Limited");
        editor.SelectedReaderColorScheme = editor.ReaderColorSchemeChoices.Single(choice => choice.Value == "Yotsuba B");
        Assert.Equal(new[] { "System", "Long", "SinceOp", "RelativeToNow" }, editor.ReaderDateStyleChoices.Select(item => item.Value));
        Assert.Equal(new[] { "Hide", "Hover", "Always" }, editor.ReaderSpoilersChoices.Select(item => item.Value));
        Assert.Equal(new[] { "Unlimited", "Limited" }, editor.GalleryFitUpscaleChoices.Select(item => item.Value));
        Assert.Equal(new[] { "AppTheme", "Yotsuba", "Yotsuba B", "Futaba", "Tomorrow", "Photon" },
            editor.ReaderColorSchemeChoices.Select(item => item.Value));
        Assert.Equal("App theme", editor.ReaderColorSchemeChoices[0].Label);
        Assert.Equal("SinceOp", editor.SelectedReaderDateStyle!.Value);
        Assert.Equal("Hover", editor.SelectedReaderSpoilers!.Value);
        Assert.True(editor.IsGalleryFitLimited);
        editor.SelectedReaderMediaSidebarScope = editor.ReaderMediaSidebarScopeChoices
            .Single(choice => choice.Value == Config.ReaderMediaSidebarScopeAlways);
        Assert.Equal(new[] { Config.ReaderMediaSidebarScopeLargeReader, Config.ReaderMediaSidebarScopeAlways },
            editor.ReaderMediaSidebarScopeChoices.Select(item => item.Value));
        Assert.Equal(new[] { "Reader only", "Reader and Archive view" },
            editor.ReaderMediaSidebarScopeChoices.Select(item => item.Label));

        Texts.SetLanguage("de");
        Assert.Equal("SinceOp", editor.SelectedReaderDateStyle!.Value);
        Assert.Equal("Hover", editor.SelectedReaderSpoilers!.Value);
        Assert.Equal("Limited", editor.SelectedGalleryFitUpscale!.Value);
        Assert.Equal("Yotsuba B", editor.SelectedReaderColorScheme!.Value);
        Assert.Equal("App-Farbschema", editor.ReaderColorSchemeChoices[0].Label);
        Assert.Equal(ReaderQuickSettings.ColorSchemeField.Choices.Select(item => (item.Value, item.Label)),
            editor.ReaderColorSchemeChoices.Select(item => (item.Value, item.Label)));
        Assert.Equal(Texts.T("settings.reader.dateStyle.sinceOp"), editor.SelectedReaderDateStyle.Label);
        Assert.Equal(Texts.T("settings.reader.spoilers.hover"), editor.SelectedReaderSpoilers.Label);
        Assert.Equal(Texts.T("settings.gallery.fitUpscale.limited"), editor.SelectedGalleryFitUpscale.Label);
        Assert.Equal(Config.ReaderMediaSidebarScopeAlways, editor.SelectedReaderMediaSidebarScope!.Value);
        Assert.Equal(new[] { "Nur im Reader", "Reader und Archivansicht" },
            editor.ReaderMediaSidebarScopeChoices.Select(item => item.Label));
    });

    [Theory]
    [MemberData(nameof(ReaderSettingsPersistenceTests.Numbers), MemberType = typeof(ReaderSettingsPersistenceTests))]
    public void ApplyReaderDraftUsesInclusiveBoundsAndRejectsUnavailableOrFractionalNumbers(string name, int fallback, int min, int max) => RunWithSettingsResources(() =>
    {
        using SettingsEditor editor = new(new Config { GalleryFitUpscaleLimited = true });
        var draft = NumberDraftProperty(name);
        var persisted = ReaderSettingsPersistenceTests.ConfigNumber(name);
        int scale = PixelsPerEditorUnit(name);
        Assert.Equal((decimal)(fallback / scale), draft.GetValue(editor));
        foreach (int number in new[] { min, max })
        {
            draft.SetValue(editor, (decimal?)(number / scale));
            Config candidate = new();
            Invoke(editor, "ApplyReaderDraft", candidate);
            Assert.Equal(number, persisted.GetValue(candidate));
        }
        foreach (decimal? number in new decimal?[] { null, min / scale - 1, max / scale + 1, min / scale + 0.5m })
        {
            draft.SetValue(editor, number);
            var error = Assert.Throws<TargetInvocationException>(() => Invoke(editor, "ApplyReaderDraft", new Config()));
            Assert.IsAssignableFrom<ArgumentException>(error.InnerException);
        }
    });

    [Theory]
    [InlineData(nameof(Config.MediaTrashDays), 0, 365)]
    [InlineData(nameof(Config.MediaTrashGiB), 1, 1024)]
    [InlineData(nameof(Config.MediaTrashWarning), 1, 100)]
    public void DynamicTrashLimitRowsLoadAndApplyBothBounds(string name, int min, int max) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        PropertyInfo property = ReaderSettingsPersistenceTests.ConfigNumber(name);
        Config config = new();
        property.SetValue(config, min);
        using SettingsEditor editor = new(config) { IsAvailable = true };
        NumericUpDown input = Assert.Single(editor.GetLogicalDescendants().OfType<NumericUpDown>(),
            control => control.Name == name + "Input");
        Assert.Equal((decimal)min, input.Minimum);
        Assert.Equal((decimal)max, input.Maximum);
        Assert.Equal((decimal)min, input.Value);

        Config candidate = config.Clone();
        foreach (int value in new[] { max, min })
        {
            input.Value = value;
            Invoke(editor, "ApplyLimitsDraft", candidate);
            Assert.Equal(value, property.GetValue(candidate));
        }
    });

    [Fact]
    public void RebuildingTheFontPickersKeepsTheDraftRevision() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Config config = new()
        {
            PersonalAppearance = new PersonalAppearance
                { UiFontFamily = "Draft UI", ReadingFontFamily = "Draft Reading", MonoFontFamily = "Draft Mono" }
        };
        using SettingsEditor editor = new(config) { IsAvailable = true };
        long revision = Get<long>(editor, "_draftRevision");
        Invoke(editor, "RefreshFontPickerTexts");
        Assert.Equal("Draft UI", editor.SelectedUiFont?.Value);
        Assert.Equal("Draft Reading", editor.SelectedReadingFont?.Value);
        Assert.Equal("Draft Mono", editor.SelectedMonoFont?.Value);
        Assert.Equal(revision, Get<long>(editor, "_draftRevision"));
    });

    [Theory]
    [InlineData(100d, 100)]
    [InlineData(725d, 725)]
    [InlineData(1600d, 1600)]
    [InlineData(null, 200)]
    [InlineData(99d, 200)]
    [InlineData(1601d, 200)]
    [InlineData(200.5, 200)]
    public void UnlimitedGalleryPreservesValidHiddenCapAndIgnoresInvalidHiddenDraft(double? draft, int expected) => RunWithSettingsResources(() =>
    {
        using SettingsEditor editor = new(new Config { GalleryFitUpscaleLimited = true });
        editor.SelectedGalleryFitUpscale = editor.GalleryFitUpscaleChoices.Single(item => item.Value == "Unlimited");
        editor.GalleryFitMaxUpscalePercent = draft.HasValue ? (decimal)draft.Value : null;
        GetInput(editor, nameof(Config.GalleryFitMaxUpscalePercent)).Text =
            editor.GalleryFitMaxUpscalePercent?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        Config candidate = new();
        Invoke(editor, "ApplyReaderDraft", candidate);
        Assert.False(candidate.GalleryFitUpscaleLimited);
        Assert.Equal(expected, candidate.GalleryFitMaxUpscalePercent);
        candidate.Validate();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PassiveLanguageRefreshDoesNotInvalidatePendingWorkOrHideTheGalleryCap(bool simulateBindingClears) => RunWithSettingsResources(() =>
    {
        using var wait = new CancellationTokenSource();
        using SettingsEditor editor = new(new Config
        {
            GalleryFitUpscaleLimited = true, ReaderDateStyle = "SinceOp", ReaderSpoilers = "Hover"
        });
        editor.ReaderThumbnailWidth = 370;
        Set(editor, "_destinationWait", wait);
        Set(editor, "_draftRevision", 47L);
        List<bool> visibility = new();
        editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsEditor.IsGalleryFitLimited)) visibility.Add(editor.IsGalleryFitLimited);
            if (!simulateBindingClears) return;
            switch (e.PropertyName)
            {
                case nameof(SettingsEditor.ReaderDateStyleChoices): editor.SelectedReaderDateStyle = null; break;
                case nameof(SettingsEditor.ReaderSpoilersChoices): editor.SelectedReaderSpoilers = null; break;
                case nameof(SettingsEditor.GalleryFitUpscaleChoices): editor.SelectedGalleryFitUpscale = null; break;
            }
        };
        foreach (string language in new[] { "de", "en", "en", "fr" })
        {
            visibility.Clear();
            if (language == Texts.Language) Texts.Initialize();
            else Texts.SetLanguage(language);
            Assert.Equal(new[] { true }, visibility);
            Assert.Equal(47L, Get<long>(editor, "_draftRevision"));
            Assert.False(wait.IsCancellationRequested);
            Assert.False(Get<bool>(editor, "_refreshingLanguageLabels"));
            Assert.Equal(370m, editor.ReaderThumbnailWidth);
            Assert.Equal("SinceOp", editor.SelectedReaderDateStyle!.Value);
            Assert.Equal("Hover", editor.SelectedReaderSpoilers!.Value);
            Assert.Equal(Texts.T("settings.reader.dateStyle.sinceOp"), editor.SelectedReaderDateStyle.Label);
        }
        editor.SelectedReaderSpoilers = editor.ReaderSpoilersChoices.Single(item => item.Value == "Always");
        Assert.Equal(48L, Get<long>(editor, "_draftRevision"));
        Assert.True(wait.IsCancellationRequested);
    });

    [Theory]
    [MemberData(nameof(ReaderSettingsPersistenceTests.Numbers), MemberType = typeof(ReaderSettingsPersistenceTests))]
    public void RawReaderNumbersCannotBeReplacedByAnAcceptedOrClampedValue(string name, int fallback, int min, int max)
    {
        // Unlike the existing ApplyReaderDraft bounds test, keep the bound value
        // valid throughout: only the raw text is rejected here.
        _ = name;
        foreach (decimal accepted in new[] { (decimal)fallback, min, max })
        {
            foreach (string? raw in new[] { null, "", "not a number", "79228162514264337593543950336" })
                Assert.Equal("settings.fieldNumber", SettingsEditor.NumericDraftError(raw, NumberStyles.Number,
                    CultureInfo.InvariantCulture, false, accepted, min, max, true));
            foreach (decimal rejected in new[] { min - 1m, max + 1m, min + 0.5m })
                Assert.Equal("settings.fieldInteger", SettingsEditor.NumericDraftError(rejected.ToString(CultureInfo.InvariantCulture),
                    NumberStyles.Number, CultureInfo.InvariantCulture, false, accepted, min, max, true));
        }
        foreach (int boundary in new[] { min, max })
            Assert.Null(SettingsEditor.NumericDraftError(boundary.ToString(CultureInfo.InvariantCulture), NumberStyles.Number,
                CultureInfo.InvariantCulture, false, boundary, min, max, true));
        Assert.Equal("settings.fieldNumber", SettingsEditor.NumericDraftError(fallback.ToString(CultureInfo.InvariantCulture),
            NumberStyles.Number, CultureInfo.InvariantCulture, true, fallback, min, max, true));
    }

    [Theory]
    [InlineData("not a number")]
    [InlineData("")]
    [InlineData("99")]
    [InlineData("1601")]
    [InlineData("725.5")]
    public void HidingARejectedGalleryEditPreservesTheSavedCapNotTheStaleAcceptedValue(string raw) => RunWithSettingsResources(() =>
    {
        Config saved = new() { GalleryFitUpscaleLimited = true, GalleryFitMaxUpscalePercent = 350 };
        using SettingsEditor editor = new(saved);
        editor.GalleryFitMaxUpscalePercent = 725; // last accepted edit, not saved
        NumericUpDown input = GetInput(editor, nameof(Config.GalleryFitMaxUpscalePercent));
        input.Value = 725;
        input.Text = raw;
        editor.SelectedGalleryFitUpscale = editor.GalleryFitUpscaleChoices.Single(item => item.Value == "Unlimited");
        Texts.SetLanguage("de");
        Config candidate = new();
        Invoke(editor, "ApplyReaderDraft", candidate);
        Assert.False(candidate.GalleryFitUpscaleLimited);
        Assert.Equal(350, candidate.GalleryFitMaxUpscalePercent);
        Assert.Equal(725m, editor.GalleryFitMaxUpscalePercent); // capture does not mutate the draft
        Assert.Equal(raw, input.Text);
        Assert.Equal(350, saved.GalleryFitMaxUpscalePercent);
        Invoke(editor, "LoadReaderDraft", saved);
        Assert.Equal(350m, editor.GalleryFitMaxUpscalePercent);
        Assert.Equal("350", input.Text);
    });

    [Fact]
    public void ReloadReaderDraftDiscardsAllRejectedTextAndChoicesUsingTheCurrentSavedConfig() => RunWithSettingsResources(() =>
    {
        Config saved = new() { GalleryFitUpscaleLimited = true };
        using SettingsEditor editor = new(saved);
        foreach (object[] row in ReaderSettingsPersistenceTests.Numbers())
        {
            string name = (string)row[0];
            ReaderSettingsPersistenceTests.ConfigNumber(name).SetValue(saved, (int)row[2] + PixelsPerEditorUnit(name));
            GetInput(editor, name).Text = "rejected draft";
            NumberDraftProperty(name).SetValue(editor, null);
        }
        saved.ReaderDateStyle = "RelativeToNow";
        saved.ReaderSpoilers = "Always";
        saved.GalleryFitUpscaleLimited = false;
        // This is the production reader reset used by CancelChanges and the
        // successful-save reload, without bootstrapping a native SettingsWindow.
        Invoke(editor, "LoadReaderDraft", saved);
        foreach (object[] row in ReaderSettingsPersistenceTests.Numbers())
        {
            string name = (string)row[0];
            decimal expected = (int)row[2] / PixelsPerEditorUnit(name) + 1;
            Assert.Equal(expected, NumberDraftProperty(name).GetValue(editor));
            Assert.Equal(expected, GetInput(editor, name).Value);
            Assert.Equal(expected.ToString(CultureInfo.CurrentCulture), GetInput(editor, name).Text);
        }
        Assert.Equal("RelativeToNow", editor.SelectedReaderDateStyle!.Value);
        Assert.Equal("Always", editor.SelectedReaderSpoilers!.Value);
        Assert.False(editor.IsGalleryFitLimited);
    });

    // The volume and "Repeat video" are the gallery's settings (the page edits them with its playback draft, not with the reader draft):
    // their confirmation has its own test below.
    public static IEnumerable<object[]> QuickReaderSettingIds() =>
        ReaderQuickSettings.Fields.Where(field => field.Id is not (SettingsFieldId.VideoVolume or SettingsFieldId.GalleryVideoRepeat))
            .Select(field => new object[] { field.Id });

    [Fact]
    public void ConfirmedVolumeAndRepeatMoveTheDraftAndItsBaselineSoALaterSaveDoesNotWriteTheOldValueBack() => RunWithSettingsResources(() =>
    {
        Config saved = new() { VideoVolume = 70 };
        using SettingsEditor editor = new(saved);
        editor.ReaderReplyStep = 17; // an unrelated draft stays
        saved.VideoVolume = 25;
        saved.GalleryVideoRepeat = true;

        editor.RefreshConfirmedSettings(new[] { SettingsFieldId.VideoVolume, SettingsFieldId.GalleryVideoRepeat });

        Assert.Equal(25, editor.VideoVolume);
        Assert.Equal(25, Get<int>(editor, "_initialVideoVolume"));
        Assert.Equal(25m, Get<AccessibleNumberInput>(editor, "VideoVolumeInput").Value);
        Assert.True(editor.GalleryVideoRepeat);
        Assert.True(Get<GalleryPlaybackPreferences>(editor, "_initialGalleryPlayback").VideoRepeat);
        Assert.Equal(17m, editor.ReaderReplyStep);
    });

    [Theory]
    [MemberData(nameof(QuickReaderSettingIds))]
    public void ConfirmedQuickSettingRefreshesOnlyItsOwnEditorAndKeepsUnrelatedDrafts(string id) => RunWithSettingsResources(() =>
    {
        Config saved = new() { GalleryFitUpscaleLimited = true };
        using SettingsEditor editor = new(saved);
        QuickSettingField field = ReaderQuickSettings.Fields.Single(item => item.Id == id);
        string value = field switch
        {
            QuickIntegerField number => number.Maximum.ToString(CultureInfo.InvariantCulture),
            QuickChoiceField choice => choice.Choices.First(item => item.Value != DraftValue(editor, id)).Value,
            _ => (!bool.Parse(field.Read(saved))).ToString(),
        };
        Assert.True(field.TryCreateChange(value, out Action<Config> confirm));
        confirm(saved); // The popover has saved this field, not the page's other drafts.

        // Both a valid edit and rejected raw text must survive a different setting's confirmation.
        editor.ReaderReplyStep = 17;
        GetInput(editor, nameof(Config.ReaderReplyStep)).Value = 17;
        editor.ReaderFoldLines = null;
        GetInput(editor, nameof(Config.ReaderFoldLines)).Text = "unfinished draft";
        if (field is QuickIntegerField)
            GetInput(editor, id).Text = "replaced by confirmed value";
        Dictionary<string, string> before = ReaderQuickSettings.Fields.ToDictionary(item => item.Id, item => DraftValue(editor, item.Id));
        Dictionary<string, string?> raw = ReaderSettingsPersistenceTests.Numbers()
            .ToDictionary(row => (string)row[0], row => GetInput(editor, (string)row[0]).Text);
        string savedBefore = System.Text.Json.JsonSerializer.Serialize(saved);

        editor.RefreshConfirmedSettings(new[] { id });

        Assert.Equal(value, DraftValue(editor, id));
        foreach (QuickSettingField other in ReaderQuickSettings.Fields.Where(item => item.Id != id))
            Assert.Equal(before[other.Id], DraftValue(editor, other.Id));
        foreach (var pair in raw)
        {
            if (pair.Key == id)
            {
                Assert.Equal((decimal)int.Parse(value, CultureInfo.InvariantCulture), GetInput(editor, id).Value);
                Assert.Equal(value, GetInput(editor, id).Text);
            }
            else Assert.Equal(pair.Value, GetInput(editor, pair.Key).Text);
        }
        Assert.Null(editor.ReaderFoldLines);
        Assert.Equal(17m, editor.ReaderReplyStep);
        Assert.Equal(savedBefore, System.Text.Json.JsonSerializer.Serialize(saved));
        if (id == SettingsFieldId.ReadingFontSize)
            Assert.Equal(value, Get<string>(editor, "_initialReadingFontSize"));
        if (id == SettingsFieldId.ReaderColorScheme)
            Assert.Equal(value, Get<string>(editor, "_initialReaderColorScheme"));
    });

    [Fact]
    public void ConfirmedReaderBatchRefreshesAllNamedFieldsWithoutReloadingTheDraft() => RunWithSettingsResources(() =>
    {
        Config saved = new() { GalleryFitUpscaleLimited = true };
        using SettingsEditor editor = new(saved);
        saved.ReaderMediaSidebar = true;
        saved.ReaderMediaSidebarSide = Config.ReaderMediaSidebarSideRight;
        saved.ReaderMediaSidebarScope = Config.ReaderMediaSidebarScopeAlways;
        saved.ReaderMediaSidebarWidth = 760;
        saved.ReaderMediaClick = ReaderMediaClickRules.PostKey;
        saved.ReaderInlineVideoAutoplayMuted = false;
        editor.ReaderInlineVideoAutoplayMuted = true; // Confirmation must also propagate false.
        editor.ReaderPreviewDelayMs = 123;
        GetInput(editor, nameof(Config.ReaderPreviewDelayMs)).Value = 123;
        editor.ReaderFoldLines = null;
        GetInput(editor, nameof(Config.ReaderFoldLines)).Text = "unfinished draft";

        editor.RefreshConfirmedSettings(new[] { SettingsFieldId.ReaderMediaSidebar, SettingsFieldId.ReaderMediaSidebarScope, SettingsFieldId.ReaderMediaSidebarSide,
            SettingsFieldId.ReaderMediaSidebarWidth, SettingsFieldId.ReaderMediaClick, SettingsFieldId.ReaderInlineVideoAutoplayMuted });

        Assert.True(editor.ReaderMediaSidebar);
        Assert.Equal(Config.ReaderMediaSidebarSideRight, editor.SelectedReaderMediaSidebarSide!.Value);
        Assert.Equal(Config.ReaderMediaSidebarScopeAlways, editor.SelectedReaderMediaSidebarScope!.Value);
        Assert.Equal(760m, editor.ReaderMediaSidebarWidth);
        Assert.Equal("760", GetInput(editor, nameof(Config.ReaderMediaSidebarWidth)).Text);
        Assert.Equal(ReaderMediaClickRules.PostKey, editor.SelectedReaderMediaClick!.Value);
        Assert.False(editor.ReaderInlineVideoAutoplayMuted);
        Assert.Equal(123m, editor.ReaderPreviewDelayMs);
        Assert.Null(editor.ReaderFoldLines);
        Assert.Equal("unfinished draft", GetInput(editor, nameof(Config.ReaderFoldLines)).Text);
    });

    [Theory]
    [InlineData(1280)]
    [InlineData(1920)]
    public void ReaderViewKeepsTheLastEditWhenAnEarlierSaveFinishesAfterEscape(int width) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Config config = new() { ReadingFontSize = "Normal" };
            TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            List<string> writes = [];
            ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
            page.IsReadable = true;
            page.QuickSettingsHost = new QuickSettingsHost
            {
                CurrentConfig = () => config,
                Debounce = TimeSpan.Zero,
                SaveAsync = async change =>
                {
                    if (started.TrySetResult()) await release.Task;
                    change(config);
                    writes.Add(config.ReadingFontSize);
                }
            };
            Window window = new() { Content = page, Width = width, Height = 900 };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                ContextGestures.Settle(window);
                var trigger = page.FindControl<Button>("ReaderSettingsOpen")!;
                ContextGestures.Click(trigger);
                ContextGestures.Settle(window);
                var view = Assert.IsType<ViewFlyout>(page.ReaderQuickSettings);
                Assert.Same(trigger, view.Flyout.Target);
                Assert.Equal(new[] { "view.show", "view.arrange", "view.posts", "view.playback" }.Select(key => Texts.T(key)),
                    view.Surface.GetVisualDescendants().OfType<TextBlock>()
                        .Where(text => text.Classes.Contains("view-group-title")).Select(text => text.Text));
                ToggleButton Size(string value) =>
                    Assert.IsType<ToggleButton>(view.EditorOf(SettingsFieldId.ReadingFontSize + ":" + value));
                ContextGestures.Click(Size("Small"));
                await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                ContextGestures.Click(Size("Large"));
                Assert.True(Size("Large").IsChecked);
                ContextGestures.KeyStroke(Size("Large"), Key.Escape, PhysicalKey.Escape);
                ContextGestures.Settle(window);
                Assert.False(view.IsOpen);
                Assert.Same(trigger, window.FocusManager?.GetFocusedElement());
                release.SetResult();
                await page.FlushQuickSettingsAsync().WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(new[] { "Small", "Large" }, writes);
                Assert.Equal("Large", config.ReadingFontSize);

                page.ApplyReaderMediaPreferences(page.ReaderMedia with { SidebarLayoutLocked = true });
                ContextGestures.Settle(window);
                ContextGestures.Click(trigger);
                ContextGestures.Settle(window);
                Assert.True(Size("Large").IsChecked);
                Assert.False(Size("Small").IsChecked);
                var reset = Assert.IsType<Button>(view.EditorOf("reader.view.reset"));
                Assert.False(reset.IsEnabled);
                reset.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Assert.True(view.IsOpen);
                var search = page.FindControl<SearchBox>("ArchiveSearchText")!;
                Assert.True(search.Focus(NavigationMethod.Tab));
                view.Hide();
                ContextGestures.Settle(window);
                Assert.True(search.IsKeyboardFocusWithin);
                await page.FlushQuickSettingsAsync();
                Assert.Equal(new[] { "Small", "Large" }, writes);
            }
            finally
            {
                release.TrySetResult();
                page.EndLifetime();
                window.Close();
            }
        });

    [Fact]
    public void RetiredMinimumFreeHeightIsAbsentFromSettingsAndReaderQuickOptions() => BooruComponentDispatcher.Run(() =>
    {
        // Fable #3: remove the free-height control from both surfaces, keeping the facts setting.
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Config config = new() { ReaderMediaSidebar = true };
        using SettingsEditor editor = new(config, applySettings: _ => Task.CompletedTask);
        Assert.Contains(editor.GetLogicalDescendants().OfType<Control>(), control => AutomationId(control) == "MediaSidebarInfoInput");
        Assert.DoesNotContain(editor.GetLogicalDescendants().OfType<Control>(), control => AutomationId(control) == "MediaSidebarInfoMinimumFreeInput");

        ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
        page.QuickSettingsHost = new QuickSettingsHost { CurrentConfig = () => config, SaveAsync = _ => Task.CompletedTask };
        Window window = new() { Width = 1440, Height = 840, Content = page };
        try
        {
            window.Show();
            window.UpdateLayout();
            page.OpenReaderQuickSettings();
            ViewFlyout view = Assert.IsType<ViewFlyout>(page.ReaderQuickSettings);
            Assert.DoesNotContain(view.Model.Groups.SelectMany(group => group.Rows).SelectMany(row => row.Options),
                option => option.Id.StartsWith("MediaSidebarInfo", StringComparison.Ordinal));
            Assert.IsType<Button>(view.EditorOf("view.all"));
        }
        finally
        {
            page.EndLifetime();
            window.Close();
        }

        static string? AutomationId(Control control) => ControlAutomationPeer.CreatePeerForElement(control)?.GetAutomationId();
    });

    [Fact]
    public void SavingTheSplitterWidthKeepsUncommittedInfoSettings() => ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
    {
        Config saved = new() { GalleryFitUpscaleLimited = true };
        using SettingsEditor editor = new(saved);
        saved.ReaderMediaSidebar = true;
        saved.ReaderMediaSidebarScope = Config.ReaderMediaSidebarScopeAlways;
        saved.ReaderMediaSidebarMinimumWidth = Config.ReaderMediaSidebarMinimumWidthMinimum;
        saved.ReaderMediaSidebarWidth = 320;
        editor.SelectedMediaSidebarInfo = new SettingsChoice("Off", "Off");
        ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
        try
        {
            page.SaveReaderMediaSwitches = (change, fields) =>
            {
                change(saved);
                editor.RefreshConfirmedSettings(fields);
                return Task.CompletedTask;
            };
            page.ApplyReaderMediaPreferences(ReaderMediaPreferences.From(saved));
            Grid root = page.FindControl<Grid>("ArchiveRoot")!;
            Size size = new(1600, 800);
            ReaderMediaSidebarLayoutTests.Layout(root, size);
            ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar);
            Grid host = Assert.IsType<Grid>(sidebar.Parent);
            GridSplitter splitter = Assert.Single(host.Children.OfType<GridSplitter>(), control => control.Name == "ReaderMediaSidebarSplitter");
            host.ColumnDefinitions[Grid.GetColumn(sidebar)].Width = new GridLength(380);
            ReaderMediaSidebarLayoutTests.Layout(root, size);
            splitter.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Right });
            Assert.Equal(380, saved.ReaderMediaSidebarWidth);
            Assert.Equal(380m, editor.ReaderMediaSidebarWidth);
            Assert.Equal("Off", editor.SelectedMediaSidebarInfo!.Value);
        }
        finally { page.EndLifetime(); }
    });

    private static string DraftValue(SettingsEditor editor, string id)
    {
        PropertyInfo property = typeof(SettingsEditor).GetProperty(id) ?? typeof(SettingsEditor).GetProperty("Selected" + id)!;
        return property.GetValue(editor) switch
        {
            SettingsChoice choice => choice.Value,
            decimal number => number.ToString(CultureInfo.InvariantCulture),
            object value => value.ToString()!,
            _ => string.Empty,
        };
    }

    // Capture the edited reader and storage fields using the same loaders and
    // candidate setters that the settings editor uses for discard and Save.
    internal static Config CaptureDraft(Config saved, Config desired)
    {
        Config candidate = saved.Clone();
        RunWithSettingsResources(() =>
        {
            using SettingsEditor editor = new(saved);
            Invoke(editor, "LoadReaderDraft", desired);
            Invoke(editor, "LoadLimitsDraft", desired);
            Invoke(editor, "ApplyReaderDraft", candidate);
            Invoke(editor, "ApplyLimitsDraft", candidate);
        });
        return candidate;
    }

    internal static void RunWithSettingsResources(Action test, [CallerMemberName] string caller = "",
        [CallerFilePath] string file = "") => BooruComponentDispatcher.Run(() =>
    {
        TokenApplication.Bind();
        test();
    }, caller: caller, file: file);

    private static int PixelsPerEditorUnit(string name) =>
        name == nameof(Config.SidebarPreviewMaximumPixels) ? 1_000_000 : 1;

    private static PropertyInfo NumberDraftProperty(string name) =>
        typeof(SettingsEditor).GetProperty(name == nameof(Config.SidebarPreviewMaximumPixels)
            ? nameof(SettingsEditor.SidebarPreviewMaximumMegapixels) : name,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;

    [Fact]
    public void AllReaderKeysAreUniqueAndTranslatedInEveryBundledPack()
    {
        string[] keys = ReaderSettingsCatalog.Entries.Select(entry => entry.Key).ToArray();
        Assert.Equal(keys.Length, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.All(ReaderSettingsCatalog.Entries, entry =>
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.English));
            Assert.False(string.IsNullOrWhiteSpace(entry.German));
            Assert.NotEqual(entry.Key, entry.English);
        });
        foreach (string language in Languages)
        {
            Texts.SetLanguage(language);
            foreach (string key in keys)
            {
                string value = Texts.T(key, 1, 2);
                Assert.NotEqual(key, value);
                Assert.DoesNotContain("{0}", value);
                Assert.DoesNotContain("{1}", value);
            }
        }
        foreach (string pack in new[] { "cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans" })
        {
            string text = File.ReadAllText(PackPath(pack));
            foreach (string key in keys)
                Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(text, "\\\"" + System.Text.RegularExpressions.Regex.Escape(key) + "\\\":").Count);
        }
    }

    private static void AssertNumeric(XDocument markup, string name, string property, string key, string minimum, string maximum, string pageName)
    {
        XElement input = Named(markup, name);
        XElement page = Named(markup, pageName);
        Assert.Contains(input.Ancestors(), ancestor => ReferenceEquals(ancestor, page));
        Assert.Equal("{Binding " + property + ", Mode=TwoWay}", (string?)input.Attribute("Value"));
        Assert.Equal("{Binding " + minimum + "}", (string?)input.Attribute("Minimum"));
        Assert.Equal("{Binding " + maximum + "}", (string?)input.Attribute("Maximum"));
        Assert.Equal("{Binding ElementName=" + property + "FieldLabel}", (string?)input.Attribute("AutomationProperties.LabeledBy"));
        Assert.Equal("{Binding " + property + "Label}", (string?)input.Attribute("AutomationProperties.Name"));
        Assert.Equal("{Binding " + property + "Help}", (string?)input.Attribute("AutomationProperties.HelpText"));
        Assert.Equal("{Binding " + property + "Label}", (string?)Named(markup, property + "FieldLabel").Attribute("Text"));
        Assert.Contains(page.Descendants(), node => (string?)node.Attribute("Text") == "{Binding " + property + "Hint}");
        Named(markup, name.Replace("Input", "InputError", StringComparison.Ordinal));
        Assert.NotEqual(key, Texts.T(key));
    }

    private static XElement Named(XDocument markup, string name) =>
        Assert.Single(markup.Descendants(), element => (string?)element.Attribute(X + "Name") == name);

    private static XDocument Markup() => XDocument.Load(Path.Combine(RepositoryRoot(), "Desktop/Views/Settings/SettingsEditor.axaml"));
    private static string RepositoryRoot([CallerFilePath] string path = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../.."));
    private static string PackPath(string pack, [CallerFilePath] string path = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../..", "Desktop/Localization/Packs", pack + ".json"));
    private static NumericUpDown GetInput(SettingsEditor editor, string property) => Get<NumericUpDown>(editor, property + "Input");
    private static T Get<T>(SettingsEditor editor, string field) => (T)typeof(SettingsEditor).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!;
    private static void Set(SettingsEditor editor, string field, object? value) => typeof(SettingsEditor).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(editor, value);
    private static void Invoke(SettingsEditor editor, string method, params object?[] args) => typeof(SettingsEditor).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, args);
}

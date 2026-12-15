using System.Runtime.CompilerServices;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Favorites;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class LegacyRatingLocalizationTests : IDisposable
{
    private readonly string _originalLanguage = Texts.Language;

    public LegacyRatingLocalizationTests() => Texts.Initialize();
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage(_originalLanguage); }

    [Theory]
    [InlineData("en", "Rating", "4 of 5", "Unrated", "Rating: 4 of 5")]
    [InlineData("de", "Bewertung", "4 von 5", "Unbewertet", "Bewertung: 4 von 5")]
    [InlineData("es", "Valoración", "4 de 5", "Sin valorar", "Valoración: 4 de 5")]
    [InlineData("fr", "Évaluation", "4 sur 5", "Non évaluée", "Évaluation : 4 sur 5")]
    [InlineData("ru", "Оценка", "4 из 5", "Без оценки", "Оценка: 4 из 5")]
    public void ExistingValueAndLabelAliasesResolveBundledCatalogs(string language, string label,
        string value, string unrated, string accessibleValue)
    {
        Texts.SetLanguage(language);
        Assert.Equal(language, Texts.Language);
        Assert.Equal(label, MediaRatingText.Label);
        Assert.Equal(value, MediaRatingText.Value(4));
        Assert.Equal(unrated, MediaRatingText.Value(null));
        Assert.Equal(accessibleValue, MediaRatingText.AccessibleValue(MediaRatingText.Value(4)));
        for (int number = 1; number <= 5; number++)
            Assert.Equal(Texts.T("media.rating.value", number), MediaRatingText.Value(number));
    }

    [Theory]
    [InlineData("en", "Could not save the rating.", "Could not remove the rating.", "Could not load the ratings.", "Details: ")]
    [InlineData("de", "Bewertung konnte nicht gespeichert werden.", "Bewertung konnte nicht entfernt werden.", "Bewertungen konnten nicht geladen werden.", "Details: ")]
    [InlineData("es", "No se pudo guardar la valoración.", "No se pudo eliminar la valoración.", "No se pudieron cargar las valoraciones.", "Detalles: ")]
    [InlineData("fr", "Impossible d’enregistrer l’évaluation.", "Impossible de supprimer l’évaluation.", "Impossible de charger les évaluations.", "Détails : ")]
    [InlineData("ru", "Не удалось сохранить оценку.", "Не удалось удалить оценку.", "Не удалось загрузить оценки.", "Подробности: ")]
    public void ExistingErrorAliasesShowSafeLocalizedSummaries(string language, string save,
        string remove, string load, string details)
    {
        Texts.SetLanguage(language);
        Assert.Equal(language, Texts.Language);
        const string raw = "media.rating.label {0} {1:N2} <raw> ü 日本\nprovider original";
        Exception error = new InvalidOperationException(raw);
        string retry = Texts.T("dialog.error.retry");
        Assert.Equal(save + " " + retry, MediaRatingText.SaveError(error));
        Assert.Equal(remove + " " + retry, MediaRatingText.RemoveError(error));
        Assert.Equal(load + " " + retry, MediaRatingText.LoadError(error));
        Assert.Equal(save + "\n" + details + raw, MediaRatingText.FormatError(save, raw));
    }

    [Fact]
    public void RepeatedLanguageSwitchesUseCurrentCatalogWithoutRewritingIdentityData()
    {
        FavoriteAssetKey key = new(new("synthetic", "board", "42"), "media-{0}", "original", new string('a', 64));
        foreach (string language in new[] { "en", "es", "fr", "ru", "de", "en" })
        {
            Texts.SetLanguage(language);
            Assert.Equal(language, Texts.Language);
            Assert.Equal(MediaRatingText.LocalizedLabel, MediaRatingText.Label);
            Assert.Equal(MediaRatingText.LocalizedValue(3), MediaRatingText.Value(3));
            string shaLabel = language == "fr" ? "SHA-256 : " : "SHA-256: ";
            Assert.Equal("synthetic /board/ 42 · media-{0} · original\n" + shaLabel + new string('a', 64),
                MediaRatingText.Identity(key));
        }
    }

    [Fact]
    public void ArchivePresentationUsesExistingLocalizedHelpers() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string directory = Path.GetTempPath();
        var asset = new MediaAssetReference("rated", "image", "original", "rated.png", Path.Combine(directory, "rated.png"),
            3, new string('a', 64), "https://offline.invalid/rated.png", OriginalFileName: "rated.png", IsCurrent: true);
        var row = new ArchiveAssetRow(new MediaAssetSnapshot(directory, MediaManifestStatus.Available, 1, "fixture", [asset]), asset);
        row.UpdateRating(4, unavailable: false);
        var tileView = new ArchiveMediaTileView { DataContext = row, ThumbnailDecoder = (_, _) => Task.FromResult<Bitmap?>(null) };
        var window = new Window { Width = 480, Height = 360, Content = tileView };
        try
        {
            window.Show();
            Assert.Same(window, TopLevel.GetTopLevel(tileView.RatingCaption));
            Assert.Equal("4 of 5", row.RatingLabel);
            Assert.Equal("Rating: 4 of 5", tileView.RatingCaption.Text);
            Assert.Equal("Rating: 4 of 5", AutomationProperties.GetName(tileView.RatingCaption));

            Texts.SetLanguage("de");
            tileView.RefreshRating();
            Assert.Same(row, tileView.DataContext);
            Assert.Equal(4, row.Rating);
            Assert.Equal("4 von 5", row.RatingLabel);
            Assert.Equal("Bewertung: 4 von 5", tileView.RatingCaption.Text);
            Assert.Equal("Bewertung: 4 von 5", AutomationProperties.GetName(tileView.RatingCaption));
        }
        finally { window.Close(); }

        string tile = ReadSource("ArchiveMediaTileView.cs");
        Assert.Contains("MediaRatingText.AccessibleValue(row.RatingLabel)", tile);
        Assert.DoesNotContain("MediaRatingText.Label + \": \"", tile);
        string presentation = ReadSource("ArchivePresentation.cs");
        Assert.Contains("MediaRatingText.LocalizedValue(Rating)", presentation);
        string archive = ReadSource("Views/Archive/ArchivePage.Ratings.cs");
        Assert.Contains("MediaRatingText.LocalizedValue(null)", archive);
        Assert.Contains(".Columns[3].Header = MediaRatingText.LocalizedLabel;", archive);
        Assert.Contains("return new(ArchiveRatingSnapshot.Empty.Values, error.Message);", archive);
        Assert.Contains("_mediaRatingError = ratings.Error;", archive);
        Assert.Contains("ArchiveRatingStatus.Text = _mediaRatingError;", archive);
    });

    private static string ReadSource(string relative, [CallerFilePath] string path = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../../Desktop", relative)));
}

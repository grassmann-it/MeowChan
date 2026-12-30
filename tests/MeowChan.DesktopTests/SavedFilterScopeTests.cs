using Avalonia.Controls;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

// D9: a saved filter is only text. An album or a set of checked media is a fixed set of media that this text cannot carry,
// so saving there would later show the whole library. The dialog then says why it offers no save field.
[Collection("Localization")]
public sealed class SavedFilterScopeTests
{
    private static readonly MediaFilterTerm[] Terms = [MediaFilterTerm.Name("cat")];

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    public void OnlyAViewWithoutAFixedSetOfMediaIsSaved(bool album, bool checkedMedia, bool saved) =>
        Assert.Equal(saved, MediaPage.SavedFilterQuery(Terms, album, checkedMedia).Length > 0);

    [Fact]
    public void WithoutASaveableViewTheDialogExplainsWhyThereIsNoSaveField() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize(); Texts.SetLanguage("en");
        Window owner = new() { Width = 900, Height = 700 };
        owner.Show();
        SavedFilterDialog dialog = new(new SavedFilterSnapshot([]), null, (_, _) => Task.FromResult(new SavedFilterSnapshot([])),
            _ => true, CancellationToken.None) { Classes = { MotionPolicy.OffClass } };
        Task shown = dialog.ShowDialog(owner);
        try
        {
            ContextGestures.Settle(dialog);
            Assert.DoesNotContain(dialog.GetVisualDescendants().OfType<Control>(), control => control.Name == "SavedFilterSave");
            TextBlock why = Assert.Single(dialog.GetVisualDescendants().OfType<TextBlock>(), text => text.Name == "SavedFilterSaveUnavailable");
            Assert.Equal(Texts.T("media.savedFilters.saveUnavailable"), why.Text);
            Assert.True(why.IsEffectivelyVisible);
        }
        finally { dialog.Close(); await shown; owner.Close(); }
    });
}

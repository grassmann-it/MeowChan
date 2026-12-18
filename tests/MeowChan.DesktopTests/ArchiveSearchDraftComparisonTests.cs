using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ArchiveSearchDraftComparisonTests
{
    [Fact]
    public void TypedComparisonAgreesWithWireValuesAcrossSchemasAndCanonicalFilterOrder()
    {
        Guid first = Guid.NewGuid(), second = Guid.NewGuid(), excluded = Guid.NewGuid();
        var date = new ArchiveDateRange(new(2026, 12, 16), null, "Europe/Berlin");
        ArchiveSearchSpec Definition(string text = "find", bool reverse = false, ArchiveDateRange? range = null,
            ArchiveThreadSort sort = ArchiveThreadSort.LatestCapture) => ArchiveSearchSpec.FromExactIdentities(text,
            reverse ? ["source", " source ", "source"] : [" source ", "source"],
            reverse ? [new("source", "x"), new(null, "x")] : [new(null, "x"), new("source", "x")],
            reverse ? [ThreadSourceState.Archived, ThreadSourceState.Active] : [ThreadSourceState.Active, ThreadSourceState.Archived],
            captureEnabled: true, hasPosts: false, sort: sort, workFilter: ArchiveWorkFilter.Watching, dateRange: range ?? date);
        ArchiveTagFilter tags = new([first, second], [excluded], ArchiveTagMatch.All);
        ArchiveTagFilter reversed = new([second, first], [excluded], ArchiveTagMatch.All);

        ArchiveSearchSpec one = Definition();
        ArchiveSearchSpec two = one.WithTags(tags);
        ArchiveSearchSpec three = two.WithScope(ArchiveSearchScope.Title);
        Assert.Equal(new[] { 1, 2, 3 }, new[] { one.SchemaVersion, two.SchemaVersion, three.SchemaVersion });
        foreach (var (left, right) in new (ArchiveSearchSpec, ArchiveSearchSpec)[]
        {
            (one, Definition(reverse: true)),
            (one, Definition(sort: ArchiveThreadSort.Relevance)),
            (one, Definition(range: new(date.StartDate, null, "UTC"))),
            (one, Definition(range: new(date.StartDate, date.StartDate, "Europe/Berlin"))),
            (one, two),
            (two, Definition(reverse: true).WithTags(reversed)),
            (two, two.WithTags(new([first], [second, excluded], ArchiveTagMatch.All))),
            (two, two.WithTags(new([first, second], [excluded], ArchiveTagMatch.Any))),
            (two, three),
            (three, ArchiveSearchSpecJson.Deserialize(ArchiveSearchSpecJson.Serialize(three))),
            (three, two.WithScope(ArchiveSearchScope.TitleAndOpeningPost)),
            (new(dateRange: new(null, null, "UTC")), new()),
            (Definition("x\uD800"), Definition("x\uFFFD")),
            (Definition("😀"), Definition("😃")),
            (ArchiveSearchSpec.FromExactIdentities(sources: ["a\uD800"], boards: [new(null, "b\uD800")]),
                ArchiveSearchSpec.FromExactIdentities(sources: ["a\uFFFD"], boards: [new(null, "b\uFFFD")])),
            (ArchiveSearchSpec.FromExactIdentities(sources: [" source "]), new(sources: [" source "])),
            (ArchiveSearchSpec.FromExactIdentities(boards: [new(null, "x")]),
                ArchiveSearchSpec.FromExactIdentities(boards: [new("source", "x")]))
        })
            Assert.Equal(ArchiveSearchSpecJson.Serialize(left) == ArchiveSearchSpecJson.Serialize(right), left.HasSameSerializedValues(right));
    }

    [Fact]
    public void TwentyEditsAndSortKeepTheAppliedSearchAndUseNoSerializers() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        var catalog = BooruComponentDispatcher.Wait(MeowChan.Archive.ArchiveCatalog.OpenAsync(profile.Path, lease));
        ArchivePage page = new(token => ArchiveReader.OpenAsync(profile.Path, token), (_, _) => Task.CompletedTask, _ => { })
        { IsReadable = true, IsAvailable = true };
        try
        {
            var applied = new ArchiveSearchSpec(dateRange: new(new(2026, 12, 16), null, "UTC"));
            Assert.True(BooruComponentDispatcher.Wait(page.ApplySearchSpecAsync(applied)));
            Assert.False(page.HasUnappliedSearchDraft);
            SearchBox search = page.FindControl<SearchBox>("ArchiveSearchText")!;
            var draftNote = page.FindControl<TextBlock>("ArchiveFilterDraftNote")!;
            for (int i = 0; i < 20; i++)
            {
                search.Text = i % 2 == 0 ? "draft" : "";
                Assert.Equal(i % 2 == 0, page.HasUnappliedSearchDraft);
                Assert.Equal(i % 2 == 0, draftNote.IsVisible);
            }
            ComboBox sort = page.FindControl<ComboBox>("ArchiveSort")!;
            sort.SelectedIndex = (int)ArchiveThreadSort.OldestFirst;
            Assert.True(page.HasUnappliedSearchDraft);
            Assert.Same(applied, page.AppliedSearchSpec);

            sort.SelectedIndex = (int)ArchiveThreadSort.LatestCapture;
            var end = page.FindControl<ArchiveDateEditor>("ArchiveEndDate")!;
            end.RawText = "2026-12-15";
            Assert.True(page.HasUnappliedSearchDraft);
            end.RawText = "not a date";
            Assert.True(page.HasUnappliedSearchDraft);
            search.Text = new string('x', 513);
            end.RawText = "";
            Assert.True(page.HasUnappliedSearchDraft);
            search.Text = "";
            Assert.False(page.HasUnappliedSearchDraft);
            Assert.Same(applied, page.AppliedSearchSpec);
        }
        finally
        {
            page.EndLifetime();
            BooruComponentDispatcher.Wait(page.ArchiveMediaCountTask);
            BooruComponentDispatcher.Wait(catalog.DisposeAsync().AsTask());
        }

        var source = CSharpSource.Parse(File.ReadAllText(SearchEditorsPath()));
        PropertyDeclarationSyntax getter = Assert.Single(source.DescendantNodes().OfType<PropertyDeclarationSyntax>(),
            property => property.Identifier.ValueText == nameof(ArchivePage.HasUnappliedSearchDraft));
        Assert.Empty(getter.Calls(nameof(ArchiveSearchSpecJson.Serialize)));
        Assert.Single(getter.Calls(nameof(ArchiveSearchSpec.HasSameSerializedValues)));
    });

    private static string SearchEditorsPath([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../../Desktop/Views/Archive/ArchivePage.SearchEditors.cs"));
}

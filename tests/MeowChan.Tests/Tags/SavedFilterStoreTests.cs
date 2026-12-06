using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.Tests.Tags;

public sealed class SavedFilterStoreTests
{
    private const string FileName = "saved-filters.json";

    [Fact]
    public void EmptyProfileReadsAsEmptyWithoutCreatingFiles()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);

        SavedFilterSnapshot snapshot = new SavedFilterStore(temp.Path, lease).Load();

        Assert.Empty(snapshot.Filters);
        Assert.False(File.Exists(Path.Combine(temp.Path, FileName)));
    }

    [Fact]
    public void SaveAndLoadRoundTrip()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        SavedFilterStore store = new(temp.Path, lease);

        SavedFilterSnapshot snapshot = store.Save("Favorites", "fav");

        Assert.Single(snapshot.Filters);
        SavedFilter filter = snapshot.Filters[0];
        Assert.Equal("Favorites", filter.Name);
        Assert.Equal("fav", filter.QueryText);

        SavedFilterSnapshot loaded = store.Load();
        Assert.Equal(snapshot.Filters.Select(f => f.Name), loaded.Filters.Select(f => f.Name));
    }

    [Fact]
    public void SavedQueriesRetainTheSourceSyntaxTheyWereWrittenWith()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        File.WriteAllText(Path.Combine(temp.Path, FileName), """
            {"Version":1,"Filters":[{"Id":"6ee96f16-971f-4f34-959c-160ac8debb06","Name":"Specific source","QueryText":"source:booru","CreatedAt":1}]}
            """);
        SavedFilterStore store = new(temp.Path, lease);
        store.Save("Source kinds", "source:booru -source:local");

        SavedFilterSnapshot reloaded = store.Load();
        Assert.False(Assert.Single(reloaded.Filters, filter => filter.Name == "Specific source").UsesSourceKinds);
        SavedFilter current = Assert.Single(reloaded.Filters, filter => filter.Name == "Source kinds");
        Assert.True(current.UsesSourceKinds);
        Assert.Equal("source:booru -source:local", current.QueryText);
    }

    [Fact]
    public void DuplicateNameIsRejected()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        SavedFilterStore store = new(temp.Path, lease);
        store.Save("Favorites", "fav");

        SavedFilterStoreException error = Assert.Throws<SavedFilterStoreException>(() => store.Save("favorites", "untagged"));
        Assert.Equal(SavedFilterStoreError.DuplicateName, error.Error);
    }

    [Fact]
    public void RenameAndDelete()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        SavedFilterStore store = new(temp.Path, lease);
        SavedFilterSnapshot saved = store.Save("Old", "fav");
        Guid id = saved.Filters[0].Id;

        SavedFilterSnapshot renamed = store.Rename(id, "New");
        Assert.Equal("New", Assert.Single(renamed.Filters).Name);

        SavedFilterSnapshot deleted = store.Delete(id);
        Assert.Empty(deleted.Filters);
    }

    [Fact]
    public void LimitIsEnforced()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        SavedFilterStore store = new(temp.Path, lease) { MaximumSavedFilters = SavedFilterStore.MinimumMaximumSavedFilters };
        for (int i = 0; i < store.MaximumSavedFilters; i++) store.Save("Filter " + i, "fav");

        SavedFilterStoreException error = Assert.Throws<SavedFilterStoreException>(() => store.Save("Overflow", "rating:>=3"));
        Assert.Equal(SavedFilterStoreError.LimitReached, error.Error);
    }

    [Fact]
    public void LoweringTheLimitKeepsSavedQueriesAndTheirMatchMode()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        int minimum = SavedFilterStore.MinimumMaximumSavedFilters;
        SavedFilterStore store = new(temp.Path, lease) { MaximumSavedFilters = minimum + 1 };
        for (int i = 0; i < minimum; i++) store.Save("Filter " + i, "fav");
        using (ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter())
            store.SaveAdmitted("Either artist", "tag:a tag:b", true, admission, default);

        store.MaximumSavedFilters = minimum;
        SavedFilterSnapshot snapshot = store.Load();
        Assert.Equal(minimum + 1, snapshot.Filters.Count);
        SavedFilter filter = Assert.Single(snapshot.Filters, item => item.Name == "Either artist");
        Assert.True(filter.AnyTags);
        Assert.Equal("tag:a tag:b", filter.QueryText);
        Assert.Equal(minimum, store.Delete(filter.Id).Filters.Count);
    }

    [Fact]
    public void InvalidNamesAreRejected()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        SavedFilterStore store = new(temp.Path, lease);

        Assert.Equal(SavedFilterStoreError.InvalidName, Assert.Throws<SavedFilterStoreException>(() => store.Save("", "fav")).Error);
        Assert.Equal(SavedFilterStoreError.InvalidName, Assert.Throws<SavedFilterStoreException>(() => store.Save("   ", "fav")).Error);
        Assert.Equal(SavedFilterStoreError.InvalidQuery, Assert.Throws<SavedFilterStoreException>(() => store.Save("x", "")).Error);
    }

    [Fact]
    public void UnknownFilterIsRejected()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        SavedFilterStore store = new(temp.Path, lease);

        SavedFilterStoreException error = Assert.Throws<SavedFilterStoreException>(() => store.Rename(Guid.NewGuid(), "x"));
        Assert.Equal(SavedFilterStoreError.UnknownFilter, error.Error);

        error = Assert.Throws<SavedFilterStoreException>(() => store.Delete(Guid.NewGuid()));
        Assert.Equal(SavedFilterStoreError.UnknownFilter, error.Error);
    }
}

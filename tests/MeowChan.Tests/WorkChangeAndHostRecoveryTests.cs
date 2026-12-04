using MeowChan.Persistence;

namespace MeowChan.Tests;

/// <summary>P53-PERF-V3: configurable dirty-resource budget (P-072) and host recovery under backlog (P-075).</summary>
public sealed class WorkChangeAndHostRecoveryTests
{
    private static string Url(int index) => $"https://stub.test/g/thread/{index}";

    // P-072 ------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(300, 512, false)]
    [InlineData(512, 512, false)]
    [InlineData(513, 512, true)]
    [InlineData(32, 32, false)]
    [InlineData(33, 32, true)]
    public void DirtyBudgetRebuildsOnlyBeyondItsDistinctResources(int distinct, int budget, bool full)
    {
        WorkStateAccess access = WorkStateAccess.For(new MemoryWorkStateStore());
        access.DirtyResourceBudget = budget;
        Assert.True(access.TakeDirty().Full); // the initial view is always built in full
        for (int i = 0; i < distinct; i++) access.MarkDirty(Url(i));

        (bool takenFull, string[] urls) = access.TakeDirty();
        Assert.Equal(full, takenFull);
        Assert.Equal(full ? 1 : 0, access.DirtyOverflows);
        if (full) Assert.Empty(urls);
        else Assert.Equal(Enumerable.Range(0, distinct).Select(Url).Order(StringComparer.Ordinal), urls.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void RepeatedChangesOfOneResourceCountOnceAndOverflowHappensExactlyOnce()
    {
        WorkStateAccess access = WorkStateAccess.For(new MemoryWorkStateStore());
        access.DirtyResourceBudget = 512;
        Assert.True(access.TakeDirty().Full);

        // 148 watches changing again and again stay far below the budget (FB-21).
        for (int round = 0; round < 20; round++)
            for (int i = 0; i < 148; i++) access.MarkDirty(Url(i));
        Assert.Equal((false, 148), access.DirtyCount);

        for (int i = 148; i < 600; i++) access.MarkDirty(Url(i));
        Assert.Equal((true, 0), access.DirtyCount);
        Assert.Equal(1, access.DirtyOverflows);
        Assert.True(access.TakeDirty().Full);

        // After the consistent full reread, targeted delivery resumes with the latest change set.
        access.MarkDirty(Url(1));
        access.MarkDirty(Url(1));
        (bool full, string[] urls) = access.TakeDirty();
        Assert.False(full);
        Assert.Equal([Url(1)], urls);
        Assert.Equal(1, access.DirtyOverflows);
    }

    [Theory]
    [InlineData(0, WorkStateAccess.DirtyResourceBudgetMinimum)]
    [InlineData(31, 32)]
    [InlineData(256, 256)]
    [InlineData(4_096, 4_096)]
    [InlineData(100_000, WorkStateAccess.DirtyResourceBudgetMaximum)]
    public void DirtyBudgetIsClampedToItsVisibleRange(int value, int expected)
    {
        WorkStateAccess access = WorkStateAccess.For(new MemoryWorkStateStore());
        Assert.Equal(WorkStateAccess.DirtyResourceBudgetDefault, access.DirtyResourceBudget);
        access.DirtyResourceBudget = value;
        Assert.Equal(expected, access.DirtyResourceBudget);
    }

    [Fact]
    public void LoweringTheBudgetAppliesAtTheNextNewResource()
    {
        WorkStateAccess access = WorkStateAccess.For(new MemoryWorkStateStore());
        Assert.True(access.TakeDirty().Full);
        for (int i = 0; i < 100; i++) access.MarkDirty(Url(i));
        access.DirtyResourceBudget = 32;
        access.MarkDirty(Url(5)); // already tracked: no overflow
        Assert.Equal((false, 100), access.DirtyCount);
        access.MarkDirty(Url(100));
        Assert.Equal((true, 0), access.DirtyCount);
    }
}

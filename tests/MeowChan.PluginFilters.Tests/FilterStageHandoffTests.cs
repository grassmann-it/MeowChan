using MeowChan.PluginHost.Filters;
using MeowChan.Tests;

namespace MeowChan.PluginFilters.Tests;

/// <summary>P53-PERF-V8 / P-094: filter staging handoff, metadata-only filters and cross-volume fallback.</summary>
public sealed partial class FilterStageHandoffTests
{
    [Fact]
    public async Task ByteGrowthOfAKnownStageDoesNotInvalidateARunningInventory()
    {
        using TempDirectory root = new();
        using ManualResetEventSlim scanned = new(), resume = new();
        int pause = 0;
        FilterTemporaryBudget budget = new(1000);
        FilterStageLedger ledger = new(root.Path, budget, 1000, () =>
        {
            if (Interlocked.Exchange(ref pause, 0) == 0) return;
            scanned.Set();
            Assert.True(resume.Wait(TimeSpan.FromSeconds(60)), "Inventory race was never released.");
        });
        ledger.Reconcile();
        string stage = Path.Combine(root.Path, "stage-1.bytes");
        ledger.Reserve(stage, 0);
        long scans = ledger.ScanCount, structure = ledger.StructureRevision;
        Volatile.Write(ref pause, 1);
        Task inventory = Task.Run(ledger.Reconcile);
        try
        {
            Assert.True(scanned.Wait(TimeSpan.FromSeconds(30)));
            // Chunks of a stage already known to the ledger: growth only, no structural change.
            await Task.Run(() => { for (int i = 0; i < 8; i++) ledger.Grow(stage, 64); }).WaitAsync(TimeSpan.FromSeconds(30));
        }
        finally { resume.Set(); }
        await inventory.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(scans + 1, ledger.ScanCount);
        Assert.Equal(structure, ledger.StructureRevision);
        Assert.True(ledger.IsCurrent);
        Assert.Equal(512, ledger.Bytes);
        Assert.Equal(512, budget.Total);
    }

    [Fact]
    public void IncrementalTotalsMatchAFullInventoryAfterEveryStructuralChange()
    {
        using TempDirectory root = new(); using TempDirectory target = new();
        FilterTemporaryBudget budget = new(1000);
        FilterStageLedger ledger = new(root.Path, budget, 1000);
        ledger.Reconcile();
        string image = Path.Combine(root.Path, "stage-a.bytes"), journal = Path.Combine(root.Path, "stage-a.json");
        string next = journal + ".next", part = Path.Combine(target.Path, ".meowchan-media-x.part");

        long revision = ledger.StructureRevision;
        ledger.Reserve(image, 0); Assert.Equal(++revision, ledger.StructureRevision);
        ledger.Grow(image, 100); ledger.Grow(image, 50); Assert.Equal(revision, ledger.StructureRevision);
        File.WriteAllBytes(image, new byte[150]);
        ledger.Reserve(next, 30); File.WriteAllBytes(next, new byte[30]);
        File.Move(next, journal, true); ledger.Renamed(next, journal);
        ledger.Retain(part, 150); // cross-volume target copy: charged outside the stage directory
        Assert.Equal(330, ledger.Bytes); Assert.Equal(2, ledger.Files);
        Assert.True(ledger.StructureRevision > revision);

        // The exact recount of a fresh inventory agrees with the incrementally kept totals.
        ledger.Reconcile();
        Assert.Equal(330, ledger.Bytes); Assert.Equal(2, ledger.Files);

        File.Delete(image); ledger.Deleted(image);
        ledger.Deleted(part); // confirmed removal of the target copy after the durable end commit
        ledger.Deleted(part); // repeated confirmation is harmless
        Assert.Equal(30, ledger.Bytes); Assert.Equal(1, ledger.Files); Assert.Equal(30, budget.Total);
        ledger.Reconcile();
        Assert.Equal(30, ledger.Bytes); Assert.Equal(1, ledger.Files);
    }

    [Fact]
    public void RenameOntoAnObservedDestinationReplacesItsChargeOnce()
    {
        using TempDirectory root = new();
        string journal = Path.Combine(root.Path, "stage-b.json"), next = journal + ".next";
        File.WriteAllBytes(journal, new byte[70]);
        FilterTemporaryBudget budget = new(1000);
        FilterStageLedger ledger = new(root.Path, budget, 1000);
        ledger.Reconcile();
        Assert.Equal(70, ledger.Bytes);
        ledger.Reserve(next, 20); File.WriteAllBytes(next, new byte[20]);
        Assert.Equal(90, ledger.Bytes); Assert.Equal(2, ledger.Files);
        File.Move(next, journal, true); ledger.Renamed(next, journal);
        Assert.Equal(20, ledger.Bytes); Assert.Equal(1, ledger.Files);
    }
}

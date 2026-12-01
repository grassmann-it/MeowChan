using Avalonia.Controls;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginHost.Installation;

namespace MeowChan.DesktopSmoke;

internal static class PluginCatalogWatchChecks
{
    internal static async Task RunAsync(MainWindow window)
    {
        var first = await CreateProfileAsync("plugin-watch-first");
        var second = await CreateProfileAsync("plugin-watch-second");
        var sources = MergedSourcesSmoke.Create(first.Services, out var page);
        var list = page.FindControl<PluginSelectionList>("PluginCards")!;
        var host = window.FindControl<ContentControl>("SourcesPageHost")!;
        object? retained = host.Content;
        host.Content = sources;
        try
        {
            MergedSourcesSmoke.OpenPlugins(window);
            await page.ActivateAsync();
            string directory = first.Services.PluginDirectory;
            Require(page.IsEffectivelyVisible && first.Inventory.Reads == 1 && !Directory.Exists(directory),
                "The first profile must open with a missing plugin directory.");

            Directory.CreateDirectory(directory);
            string[] installed = Enumerable.Range(1, 4).Select(index => AddFile(directory, $"late-{index}.cs")).ToArray();
            await Program.WaitUntilAsync(() => installed.All(HasPath));
            await Task.Delay(TimeSpan.FromSeconds(1));
            Require(first.Inventory.Reads == 2, "Creating the directory and its first files should cause one catalog scan.");

            // Later file events must come from the newly installed directory watcher.
            string additional = AddFile(directory, "later.cs");
            await Program.WaitUntilAsync(() => HasPath(additional));
            string retired = directory + "-retired";
            Directory.Move(directory, retired);
            await Program.WaitUntilAsync(() => !HasPath(additional) && !installed.Any(HasPath));
            Directory.CreateDirectory(directory);
            string replacement = AddFile(directory, "replacement.cs");
            await Program.WaitUntilAsync(() => HasPath(replacement));

            // Queue an old-profile signal and switch before yielding to the dispatcher.
            AddFile(directory, "old-profile-queued.cs");
            int firstReads = first.Inventory.Reads;
            page.Attach(second.Services);
            await page.ActivateAsync();
            Require(!HasPath(replacement) && second.Inventory.Reads == 1,
                "Profile switch did not replace the inventory.");
            AddFile(directory, "old-profile-later.cs");
            await Task.Delay(TimeSpan.FromSeconds(1));
            Require(first.Inventory.Reads == firstReads && second.Inventory.Reads == 1,
                "An old-profile notification refreshed the catalog after the switch.");

            string newDirectory = second.Services.PluginDirectory;
            Directory.CreateDirectory(newDirectory);
            string newFile = AddFile(newDirectory, "new-profile.cs");
            await Program.WaitUntilAsync(() => HasPath(newFile));
            int secondReads = second.Inventory.Reads;
            page.Dispose();
            AddFile(newDirectory, "after-dispose.cs");
            await Task.Delay(TimeSpan.FromSeconds(1));
            Require(second.Inventory.Reads == secondReads, "The disposed page still refreshed its inventory.");
        }
        finally { sources.EndLifetime(); host.Content = retained; }

        bool HasPath(string path) => page.CatalogEntries.FirstOrDefault(entry => entry.LoaderPath == path) is { } entry
            && list.Matches.Any(row => row.Target == entry.Key);
    }

    private static async Task<(PluginManagementServices Services, CountingInventory Inventory)> CreateProfileAsync(string name)
    {
        var fixture = await PluginUxFixture.CreateAsync(Path.Combine(Config.GetConfigDirectory(), name));
        var original = fixture.Services;
        var inventory = new CountingInventory();
        return (new(fixture.Store, original.Compiler, inventory, Path.Combine(original.PluginDirectory, "late-parent", "plugins"),
            original.DescribeTestAsync, original.StartTestWorkerAsync, original.ProbeAsync), inventory);
    }

    private static string AddFile(string directory, string name)
    {
        string path = Path.Combine(directory, name);
        File.WriteAllText(path, "// Passive inventory fixture.");
        return path;
    }

    private sealed class CountingInventory : IPluginInstallationInventory
    {
        private readonly PluginInstallationInventory _inventory = new();
        private int _reads;
        internal int Reads => Volatile.Read(ref _reads);

        public Task<PluginInventory> ScanAsync(string directory, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _reads);
            return _inventory.ScanAsync(directory, cancellationToken);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

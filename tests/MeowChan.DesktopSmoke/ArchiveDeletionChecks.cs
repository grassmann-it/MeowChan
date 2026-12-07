using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using MeowChan.Archive;
using MeowChan.Desktop;

namespace MeowChan.DesktopSmoke;

internal static class ArchiveDeletionChecks
{
    internal static async Task RunAsync(MainWindow window, DataGrid table)
    {
        await Program.WaitUntilAsync(() => !window.ArchivePage.IsBusy);
        var rows = table.ItemsSource.Cast<ArchiveThreadRow>().ToArray();
        if (!rows.Select(row => row.Summary.Id.Thread).Order(StringComparer.Ordinal).SequenceEqual(["1050", "1051"]))
            throw new InvalidOperationException("The retired shortcut needs the two archive-only fixture threads.");

        table.SelectedItems.Clear();
        foreach (ArchiveThreadRow row in rows) table.SelectedItems.Add(row);
        if (!table.Focus() || table.SelectedItems.Count != rows.Length)
            throw new InvalidOperationException("Archive selection or focus did not reach the shortcut fixture.");

        string[] paths = rows.Select(row => Path.Combine(window.SessionHost.ProfileDirectory,
            "Delete media " + row.Summary.Id.Thread, "reader.png")).ToArray();
        if (!paths.All(File.Exists)) throw new InvalidOperationException("Missing archive-only media fixtures.");

        RawKeyboardInput.Press(window, Key.Delete, RawInputModifiers.Shift);
        await SmokeDispatcher.SettleAsync(2);
        if (window.OwnedWindows.Any(item => AutomationProperties.GetAutomationId(item) == "archive.delete.dialog")
            || table.SelectedItems.Count != rows.Length || !paths.All(File.Exists))
            throw new InvalidOperationException("The retired Shift+Delete shortcut changed the archive selection or files.");

        await using ArchiveReader reader = await window.SessionHost.OpenArchiveReaderAsync(CancellationToken.None);
        foreach (ArchiveThreadRow row in rows)
            if (await reader.ReadThreadAsync(row.Summary.Id) == null)
                throw new InvalidOperationException("The retired Shift+Delete shortcut removed an archive entry.");

        Button menu = SmokeActionClick.ArchiveMenu(window.ArchivePage);
        SmokeActionClick.Execute(menu);
        await Program.WaitUntilAsync(() => menu.ContextMenu?.IsOpen == true);
        ContextMenu actions = menu.ContextMenu!;
        if (!actions.Items.OfType<MenuItem>().Any(item => Equals(item.Tag, "archive.cleanup") && item.IsEnabled)
            || actions.Items.OfType<MenuItem>().Any(item => Equals(item.Tag, "archive.delete-permanently")))
            throw new InvalidOperationException("Archive must offer Clean up archive without exposing permanent deletion.");
        actions.Close();
        Console.WriteLine("SMOKE archive selection: the retired Shift+Delete gesture preserved local files and catalog entries, and cleanup was reachable from the page menu.");
    }
}

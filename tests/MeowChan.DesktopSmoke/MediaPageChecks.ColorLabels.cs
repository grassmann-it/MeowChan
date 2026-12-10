using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Ratings;
using MeowChan.Testing;

namespace MeowChan.DesktopSmoke;

internal static partial class MediaPageChecks
{
    private static async Task RunColorLabelsAsync(MainWindow owner)
    {
        string profile = TemporaryWorkspacePaths.CreateDirectory("media-color-labels-");
        await HostPathsAsync(owner, profile, colorLabels: true);
        // Reopen the private store after the shell released its lease.
        using ProfileLease lease = ProfileLease.Acquire(profile);
        MediaRatingStore store = new(profile, lease);
        MediaLabelEntry blue = store.ListLabels().Single();
        Require(blue.Key.Thread.Thread == "400" && blue.Color == "blue"
            && store.List().Any(entry => entry.Key == blue.Key && entry.Value == 2)
            && store.List().Any(entry => entry.Key.Thread.Thread == "300" && entry.Value == 4),
            "Reopening the profile did not preserve the two ratings and the one remaining color label.");
    }

    private static async Task ColorLabelJourneyAsync(MainWindow shell, MediaPage page, DesktopSessionHost host)
    {
        string? captures = Environment.GetEnvironmentVariable("MEOWCHAN_MEDIA_LABEL_QA_DIR");
        using MediaNativeInput? input = string.IsNullOrEmpty(captures) ? null : new MediaNativeInput(shell);
        shell.Width = 1440;
        var duplicates = page.Tiles.Single(tile => tile.IsGroup).Occurrences;
        MediaLibraryEntry first = duplicates.Single(entry => entry.Thread.Thread == "300");
        MediaLibraryEntry second = duplicates.Single(entry => entry.Thread.Thread == "400");
        FavoriteAssetKey a = MediaLibraryFilterEngine.AssetKey(first)!, b = MediaLibraryFilterEngine.AssetKey(second)!;
        Require(a.Sha256 == b.Sha256 && a != b, "The fixture needs two identities for the same original.");
        await host.SetMediaRatingAsync(a, 4).WaitAsync(Deadline);
        await host.SetMediaRatingAsync(b, 2).WaitAsync(Deadline);
        page.RefreshUserData();

        async Task SelectAsync(MediaLibraryEntry entry, bool panel = true)
        {
            await UntilAsync(() => page.ShownEntries.Contains(entry));
            int index = page.ShownEntries.ToList().IndexOf(entry);
            if (input == null) await ClickTileAsync(page, shell, index);
            else
            {
                await UntilAsync(() => page.Grid.ContainerFromIndex(index) is ListBoxItem { IsArrangeValid: true });
                ListBoxItem tile = (ListBoxItem)page.Grid.ContainerFromIndex(index)!;
                await input.ClickAsync(tile, new Point(tile.Bounds.Width / 2, 55));
            }
            await UntilAsync(() => page.Grid.SelectedItem is MediaLibraryTileRow row && row.Entry == entry);
            if (panel) await UntilAsync(() => page.PanelRow?.Entry == entry && page.Panel?.ColorLabelEditor is { IsEffectivelyEnabled: true });
        }

        async Task SetLabelAsync(Button editor, string suffix)
        {
            await UntilAsync(() => editor.IsEffectivelyVisible && editor.IsEffectivelyEnabled);
            MenuFlyout menu = (MenuFlyout)editor.Flyout!;
            if (input == null) menu.ShowAt(editor);
            else await input.ClickButtonAsync(editor);
            MenuItem choice = menu.Items.OfType<MenuItem>().Single(item => item.Name == editor.Name + suffix);
            await UntilAsync(() => menu.IsOpen && choice.IsEffectivelyEnabled && choice.Bounds.Width > 0);
            if (input == null) { SmokeActionClick.Execute(choice); menu.Hide(); }
            else await input.ClickAsync(choice);
            await UntilAsync(() => !menu.IsOpen);
        }

        async Task SetCompactLabelAsync()
        {
            // The ordinary sidebar is collapsed at this width. Reach the popover via the selection action or its overflow.
            Button edit = C<Button>(page, "MediaSelectionTag");
            if (edit.IsEffectivelyVisible)
            {
                if (input == null) SmokeActionClick.Execute(edit);
                else await input.ClickButtonAsync(edit);
            }
            else
            {
                Button more = C<Button>(page, "MediaSelectionMore");
                MenuFlyout menu = (MenuFlyout)more.Flyout!;
                if (input == null) menu.ShowAt(more);
                else await input.ClickButtonAsync(more);
                MenuItem action = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "media.selection.tag"));
                if (input == null) { SmokeActionClick.Execute(action); menu.Hide(); }
                else await input.ClickAsync(action);
            }
            await UntilAsync(() => QuickTagPopover.Current is { IsOpen: true, DecisionRow: not null });
            QuickTagPopover popup = QuickTagPopover.Current!;
            Button compactEditor = C<Button>(popup.Frame, "MediaTagPopoverColorLabel");
            if (input != null)
            {
                bool reachedStars = false, reachedColor = false;
                for (int step = 0; step < 32 && !(reachedStars && reachedColor); step++)
                {
                    await input.KeyAsync(MediaNativeInput.Tab);
                    reachedStars |= popup.DecisionRow!.IsRatingFocused;
                    reachedColor |= compactEditor.IsKeyboardFocusWithin;
                }
                Require(reachedStars && reachedColor, "Tab did not reach both the stars and the color chooser at 760 DIP.");
            }
            await SetLabelAsync(compactEditor, "Blue");
            await UntilAsync(() => host.GetMediaLabel(b) == "blue");
            if (popup.IsOpen) popup.Close();
            await popup.Result.WaitAsync(Deadline);
        }

        // Narrow by occurrence first so either copy can represent the same tile in the preview.
        foreach (var (entry, key, color, suffix) in new[] { (first, a, "red", "Red"), (second, b, "blue", "Blue") })
        {
            page.ResetFilters();
            Require(page.AddFilterTerm(MediaFilterTerm.InThread(entry.Thread)) == null, "Could not select the fixture thread.");
            if (key == b)
            {
                shell.Width = 760;
                await UntilAsync(() => Math.Abs(shell.ClientSize.Width - 760) < 1 && page.IsPanelShown && page.IsPanelAtBottom);
                await SelectAsync(entry, panel: false);
                await SetCompactLabelAsync();
                shell.Width = 1440;
                await UntilAsync(() => page.IsPanelShown && !page.IsPanelAtBottom && Math.Abs(shell.ClientSize.Width - 1440) < 1);
                await SelectAsync(entry);
            }
            else
            {
                await SelectAsync(entry);
                page.Panel!.RevealBars();
                await SetLabelAsync(page.Panel.ColorLabelEditor!, suffix);
            }
            await UntilAsync(() => host.GetMediaLabel(key) == color && page.PanelRow?.State?.Label == color);
            Require(AutomationProperties.GetName(page.Panel!.ColorLabelEditor!)?.Contains(MediaLabelText.Name(color), StringComparison.Ordinal) == true,
                "The preview did not name the active color.");
        }

        page.ResetFilters();
        ToggleButton filters = C<ToggleButton>(page, "MediaFilters");
        if (input == null) filters.IsChecked = true;
        else await input.ClickButtonAsync(filters);
        ComboBox labels = C<ComboBox>(page, "MediaLabelFilter");
        await UntilAsync(() => labels.IsEffectivelyVisible);
        async Task ChooseAsync(ComboBox combo, int index)
        {
            if (input == null) combo.SelectedIndex = index;
            else
            {
                combo.BringIntoView();
                int move = index - combo.SelectedIndex;
                await input.ClickAsync(combo);
                await UntilAsync(() => combo.IsDropDownOpen);
                for (int step = 0; step < Math.Abs(move); step++)
                    await input.KeyAsync(move < 0 ? MediaNativeInput.Up : MediaNativeInput.Down);
                await input.KeyAsync(MediaNativeInput.Enter);
            }
            await UntilAsync(() => !combo.IsDropDownOpen && combo.SelectedIndex == index);
        }
        await ChooseAsync(labels, 1);
        await UntilAsync(() => page.ShownEntries.Count == 1 && page.ShownEntries[0] == first);
        page.ShowSizeOverview();
        await UntilAsync(() => page.SizeOverviewWindow?.Overview?.Totals is { Occurrences: 1, KnownContents: 1 } totals
            && totals.LogicalBytes == first.Length);
        page.CloseSizeOverview();
        if (input != null) shell.Activate();

        ComboBox stars = C<ComboBox>(page, "MediaMinRating");
        await ChooseAsync(stars, 3);
        await ChooseAsync(labels, 4);
        await UntilAsync(() => page.Tiles.Count == 0);
        await ChooseAsync(stars, 0);
        await UntilAsync(() => page.ShownEntries.Count == 1 && page.ShownEntries[0] == second);
        if (!string.IsNullOrEmpty(captures))
        {
            Directory.CreateDirectory(captures);
            foreach (int width in new[] { 760, 1440 })
            {
                shell.Width = width;
                await UntilAsync(() => Math.Abs(shell.ClientSize.Width - width) < 1 && labels.IsEffectivelyVisible);
                labels.BringIntoView();
                Program.CaptureWindow(shell, $"media-label-filter-{width}.png", captures);
            }
        }

        await ChooseAsync(labels, 1);
        await SelectAsync(first);
        page.Panel!.RevealBars();
        await SetLabelAsync(page.Panel.ColorLabelEditor!, "Clear");
        await UntilAsync(() => host.GetMediaLabel(a) == null && page.Tiles.Count == 0);
        await ChooseAsync(labels, 0);
        await UntilAsync(() => page.Tiles.Count == 2);
        Require(host.GetMediaLabel(b) == "blue" && host.GetMediaRating(a) == 4 && host.GetMediaRating(b) == 2,
            "Clearing one color label changed the other occurrence or a star rating.");
        Console.WriteLine($"SMOKE media-color-labels: equal original, two keys, red/4 and blue/2, filtered sizes and clear checked. Input: {input?.Backend ?? "managed"}.");
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;

namespace MeowChan;

public partial class MainWindow
{
    private async Task OpenDownloadLinkCollectionAsync()
    {
        if (!CanUseDownloadsIntakeAction) return;
        _importing = true;
        try
        {
            UpdateInteractionState();
            using var dialog = new DownloadLinkCollectionWindow(UrlInput.Text, ClassifyDownloadLinksAsync, ReadClipboardAsync);
            string[]? selected = await dialog.ShowDialog<string[]?>(this);
            if (!_isClosing && selected is { Length: > 0 })
                await SubmitInputAsync(string.Join(Environment.NewLine, selected));
        }
        finally
        {
            _importing = false;
            if (!_isClosing) UpdateInteractionState();
        }
    }

    private async Task<DownloadLinkTarget?[]> ClassifyDownloadLinksAsync(IReadOnlyList<string> entries, CancellationToken token)
    {
        var targets = new DownloadLinkTarget?[entries.Count];
        Dictionary<int, BooruSourceAddress> booru = RecognizeBooruAddresses(entries);
        List<int> unresolved = new();
        for (int index = 0; index < entries.Count; index++)
        {
            string entry = entries[index];
            DisabledSourceMatch? disabled = FindInlineDisabledSource(entry);
            if (booru.TryGetValue(index, out BooruSourceAddress? address))
                targets[index] = new(address.CanonicalText, address.SourceName, SourceDisabled: disabled != null);
            else if (disabled != null)
                targets[index] = new(disabled.MatchedUrl, disabled.DisplayName, SourceDisabled: true);
            else if (ArePastedUrls(entry)) unresolved.Add(index);
        }
        if (unresolved.Count != 0)
        {
            DownloadLinkTarget?[] chan = await _session.ReadDownloadLinkTargetsAsync(unresolved.Select(index => entries[index]).ToArray(), token);
            for (int index = 0; index < chan.Length; index++) targets[unresolved[index]] = chan[index];
        }
        return targets;
    }
}

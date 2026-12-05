using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Performance;

/// <summary>
/// Testable save-dialog boundary for exporting Performance-tab history as UTF-8 TSV (without BOM) in the unified
/// <see cref="PerformanceMinuteFormatter.TsvHeader"/> format consumed by <c>scripts/perf/meowperf-real.sh</c>.
/// </summary>
internal static class PerformanceTsvExport
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    internal static string SuggestedFileName(DateTime localNow) =>
        "meowchan-perf-" + localNow.ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture) + ".tsv";

    internal static FilePickerSaveOptions SaveOptions(DateTime localNow) => new()
    {
        Title = Texts.T("perf.export.title"),
        SuggestedFileName = SuggestedFileName(localNow),
        DefaultExtension = "tsv",
        ShowOverwritePrompt = true,
        FileTypeChoices = new[]
        {
            new FilePickerFileType(Texts.T("perf.export.fileType")) { Patterns = new[] { "*.tsv" } }
        }
    };

    /// <summary>
    /// Prompts the user for a target file and writes <paramref name="tsvContent"/> off the UI thread.
    /// Returns <c>true</c> if written, <c>false</c> if the user cancelled the save picker.
    /// </summary>
    internal static async Task<bool> ExportAsync(string tsvContent, IStorageProvider provider, DateTime localNow, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(tsvContent);
        ArgumentNullException.ThrowIfNull(provider);
        cancellation.ThrowIfCancellationRequested();
        if (!provider.CanSave) throw new NotSupportedException("Storage provider does not support saving files.");

        IStorageFile? file = await provider.SaveFilePickerAsync(SaveOptions(localNow));
        if (file == null) return false;

        await Task.Run(async () =>
        {
            using (file)
            {
                cancellation.ThrowIfCancellationRequested();
                byte[] bytes = Utf8NoBom.GetBytes(tsvContent);
                cancellation.ThrowIfCancellationRequested();
                await using Stream stream = await file.OpenWriteAsync().ConfigureAwait(false);
                if (stream.CanSeek) { stream.Position = 0; stream.SetLength(0); }
                // Once opened, finish writing and flushing completely so cancellation never leaves a torn TSV file.
                await stream.WriteAsync(bytes, CancellationToken.None).ConfigureAwait(false);
                await stream.FlushAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }, CancellationToken.None).ConfigureAwait(false);
        return true;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

internal static class MediaTrashPrompt
{
    internal static DialogPrompt.Parts Build(string id, string title, string? fileName,
        IReadOnlyList<(long Bytes, TrashProtection Protection, IReadOnlyList<TrashProfileWarning>? Warnings)> files, bool emptyBin = false)
    {
        int protectedCount = files.Count(file => file.Protection != TrashProtection.None);
        string? checkBoxLabel = emptyBin && protectedCount > 0
            ? Texts.T("mediaTrash.includeProtected", protectedCount) : null;
        List<string> protections = new();
        AddProtection(TrashProtection.Favorite, "mediaTrash.protectedFavorite");
        AddProtection(TrashProtection.Rated, "mediaTrash.protectedRated");
        AddProtection(TrashProtection.Labelled, "mediaTrash.protectedLabelled");
        AddProtection(TrashProtection.Tagged, "mediaTrash.protectedTagged");
        AddProtection(TrashProtection.Album, "mediaTrash.protectedAlbum");

        var prompt = DialogPrompt.Build(title, string.Empty, Texts.T("legacyTrash.purge"), Texts.T("action.cancel"),
            danger: true, automationId: id, detail: string.Empty, checkBoxLabel: checkBoxLabel,
            order: DialogButtonOrder.PrimaryRight);
        AutomationProperties.SetAutomationId(prompt.Cancel, id + ".cancel");
        prompt.Accept.IsDefault = false;
        prompt.Window.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter) e.Handled = true;
        }, RoutingStrategies.Tunnel);
        if (prompt.Remember is { } checkbox)
        {
            checkbox.Content = new TextBlock { Text = checkBoxLabel, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            AutomationProperties.SetName(checkbox, checkBoxLabel!);
            checkbox.PropertyChanged += (_, e) =>
            {
                if (e.Property == CheckBox.IsCheckedProperty) Update();
            };
        }
        Update();
        return prompt;

        void AddProtection(TrashProtection protection, string key)
        {
            int count = files.Count(file => (file.Protection & protection) != TrashProtection.None);
            if (count != 0) protections.Add(Texts.Count(key, count, count));
        }

        void Update()
        {
            bool includeProtected = !emptyBin || prompt.Remember?.IsChecked == true;
            int count = 0;
            long bytes = 0;
            List<TrashProfileWarning> warnings = new();
            foreach (var file in files)
            {
                if (!includeProtected && file.Protection != TrashProtection.None) continue;
                count++;
                bytes += Math.Min(file.Bytes, long.MaxValue - bytes);
                if (file.Warnings != null) warnings.AddRange(file.Warnings);
            }
            string size = SizeText.Format(bytes);
            bool onlyProtected = count == 0 && !includeProtected && protectedCount > 0;
            prompt.Message.Text = onlyProtected ? Texts.T("mediaTrash.purgeOnlyProtected")
                : fileName == null ? Texts.Count("mediaTrash.purgeMany", count, count, size)
                : Texts.T("mediaTrash.purgeFile", fileName, size);
            string detail = onlyProtected ? string.Empty
                : Texts.T(count == 1 ? "mediaTrash.purgeIrreversibleOne" : "mediaTrash.purgeIrreversible");
            if (protections.Count != 0)
                detail += (onlyProtected ? string.Empty : Environment.NewLine)
                    + Texts.T("mediaTrash.protectionSummary", string.Join(", ", protections));
            foreach (var profile in warnings.GroupBy(warning => warning.Name, StringComparer.CurrentCulture))
                detail += Environment.NewLine + new TrashProfileWarning(profile.Key, profile.All(warning => warning.Possible)).LocalizedMessage;
            prompt.Detail!.Text = detail;
            prompt.Accept.IsEnabled = count > 0;
        }
    }
}

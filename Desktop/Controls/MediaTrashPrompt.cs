using Avalonia.Automation;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

internal static class MediaTrashPrompt
{
    internal static DialogPrompt.Parts Build(string id, string title, string? fileName, int count, long bytes)
    {
        string size = SizeText.Format(bytes);
        string question = fileName == null
            ? Texts.Count("mediaTrash.purgeMany", count, count, size)
            : Texts.T("mediaTrash.purgeFile", fileName, size);
        var prompt = DialogPrompt.Build(title, question, Texts.T("legacyTrash.purge"), Texts.T("action.cancel"),
            danger: true, automationId: id,
            detail: Texts.T(count == 1 ? "mediaTrash.purgeIrreversibleOne" : "mediaTrash.purgeIrreversible"));
        AutomationProperties.SetAutomationId(prompt.Cancel, id + ".cancel");
        return prompt;
    }
}

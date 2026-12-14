using System;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace MeowChan.Desktop.Controls;

internal sealed class MediaFileNameTrimming : TextTrimming
{
    internal static readonly TextTrimming Instance = new MediaFileNameTrimming();

    public override TextCollapsingProperties CreateCollapsingProperties(TextCollapsingCreateInfo info)
    {
        // The standard middle ellipsis reserves eight leading characters even on
        // narrow cells. Give the suffix and its extension first claim on that space.
        int prefix = (int)Math.Clamp(info.Width / info.TextRunProperties.FontRenderingEmSize - 5, 0, 8);
        return prefix == 0 ? LeadingCharacterEllipsis.CreateCollapsingProperties(info)
            : new TextLeadingPrefixCharacterEllipsis("…", prefix, info.Width, info.TextRunProperties, info.FlowDirection);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;

namespace MeowChan.Desktop.Theming;

/// <summary>TS-40: the "Fix contrast" action of the studio. It only moves colours the gate refuses; nothing is changed while the draft passes.</summary>
internal sealed partial class ThemeConfiguratorModel
{
    /// <summary>Upper bound of nudges per variant (each moves a colour 10 % towards black or white, so a pair converges long before).</summary>
    private const int AutoContrastSteps = 24;

    /// <summary>
    /// Fixes every refused text pair of the edited variants: the role whose colour is the failing text is moved towards black or white
    /// (whichever the failing surface is farther from) until the gate accepts the variant. Roles the user did not touch are only moved when
    /// the failing pair is theirs (text on a darkened panel). Returns the number of roles that changed; one <see cref="Changed"/> is raised.
    /// </summary>
    internal int FixContrast()
    {
        ThemeColorOverrides next = _draft;
        HashSet<(ThemeTokenTheme, string)> touched = new();
        foreach (ThemeTokenTheme theme in _variants)
        {
            for (int step = 0; step < AutoContrastSteps; step++)
            {
                ThemePreview preview = ThemeCustomization.Preview(_baseOf(theme), next.ColorsFor(theme));
                if (preview.Accepted) break;
                ThemeContrastIssue? issue = preview.Contrast.Errors.FirstOrDefault(error => error.Ratio != null);
                ThemeUserColor? role = issue == null ? null : ThemeCustomization.SeedsOf(theme, issue.Foreground)
                    .Select(ThemeUserColors.OwnerOf).FirstOrDefault(owner => owner != null);
                if (issue == null || role == null) break;
                Color surface = preview.Palette.Colors[issue.Background];
                Color target = ContrastRules.Luminance(ThemeColorMath.Format(surface)) > 0.179 ? ThemeCustomization.Black : ThemeCustomization.White;
                Color moved = Toward(preview.Palette.Colors[role.Seed], target);
                next = moved == BuiltIn(theme, role.Id) ? next.ResetRole(theme, role.Id) : next.WithRole(theme, role.Id, moved);
                touched.Add((theme, role.Id));
            }
        }
        return Replace(next) ? touched.Count : 0;
    }

    private static Color Toward(Color color, Color target)
    {
        static byte Step(byte from, byte to)
        {
            int delta = to - from;
            int move = (int)Math.Round(delta * 0.1);
            if (move == 0 && delta != 0) move = Math.Sign(delta);
            return (byte)(from + move);
        }
        return Color.FromArgb(255, Step(color.R, target.R), Step(color.G, target.G), Step(color.B, target.B));
    }
}

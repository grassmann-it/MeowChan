using System;
using System.Linq;
using System.Reflection;

namespace MeowChan;

public partial class Config
{
    internal const int WhatsNewSeenVersionMaxLength = 64;

    internal static string CurrentInstalledVersion() =>
        typeof(Config).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+', 2)[0]
        ?? typeof(Config).Assembly.GetName().Version?.ToString()
        ?? string.Empty;

    public string WhatsNewSeenVersion { get; set; } = CurrentInstalledVersion();

    private void ValidateWhatsNew()
    {
        if (WhatsNewSeenVersion == null || WhatsNewSeenVersion.Length > WhatsNewSeenVersionMaxLength || WhatsNewSeenVersion.Any(char.IsControl))
            throw new ArgumentOutOfRangeException(nameof(WhatsNewSeenVersion),
                "WhatsNewSeenVersion must be at most " + WhatsNewSeenVersionMaxLength + " characters without control characters.");
    }

    private void CopyWhatsNewFrom(Config source) => WhatsNewSeenVersion = source.WhatsNewSeenVersion;
}

using System.Runtime.CompilerServices;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

internal static class PlatformMannersInitializer
{
    // The dialog button order depends on the desktop. Tests pin one profile (GNOME: primary right-most, like before UIX-16)
    // so results never depend on the machine; tests of other profiles use PlatformManners.OverrideForTests.
    [ModuleInitializer]
    internal static void PinDesktop() => PlatformManners.SetProcessDefaultForTests(PlatformDesktop.LinuxGnome);
}

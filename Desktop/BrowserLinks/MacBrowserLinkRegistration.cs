using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace MeowChan.Desktop;

[SupportedOSPlatform("macos")]
internal sealed class MacBrowserLinkRegistration(string? executable) : IBrowserLinkRegistration
{
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string CoreServices = "/System/Library/Frameworks/CoreServices.framework/CoreServices";

    public bool CanRegister => false;

    public BrowserLinkRegistrationStatus Read(IReadOnlyList<string> schemes) => BrowserLinkRegistration.ReadAll(schemes, ReadScheme);

    private BrowserLinkRegistrationState ReadScheme(string scheme)
    {
        byte[] address = Encoding.UTF8.GetBytes($"{scheme}://open");
        const uint utf8 = 0x08000100;
        const uint allRoles = uint.MaxValue;
        nint url = CFURLCreateWithBytes(0, address, address.Length, utf8, 0);
        if (url == 0) return BrowserLinkRegistrationState.Unavailable;
        try
        {
            nint handler = LSCopyDefaultApplicationURLForURL(url, allRoles, 0);
            if (handler == 0) return BrowserLinkRegistrationState.NotRegistered;
            try
            {
                byte[] pathBytes = new byte[4096];
                if (!CFURLGetFileSystemRepresentation(handler, 1, pathBytes, pathBytes.Length))
                    return BrowserLinkRegistrationState.Unavailable;
                string bundle = Encoding.UTF8.GetString(pathBytes, 0, Array.IndexOf(pathBytes, (byte)0));
                string expected = Path.Combine(bundle, "Contents", "MacOS", "MeowChan");
                return string.Equals(executable, expected, StringComparison.Ordinal)
                    ? BrowserLinkRegistrationState.Registered : BrowserLinkRegistrationState.OtherPath;
            }
            finally { CFRelease(handler); }
        }
        finally { CFRelease(url); }
    }

    public void Register(IReadOnlyList<string> schemes) => throw new NotSupportedException();
    public void Remove() => throw new NotSupportedException();

    [DllImport(CoreFoundation)]
    private static extern nint CFURLCreateWithBytes(nint allocator, byte[] bytes, nint length, uint encoding, nint baseUrl);

    [DllImport(CoreFoundation)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool CFURLGetFileSystemRepresentation(nint url, byte resolveAgainstBase, [Out] byte[] buffer, nint length);

    [DllImport(CoreFoundation)]
    private static extern void CFRelease(nint value);

    [DllImport(CoreServices)]
    private static extern nint LSCopyDefaultApplicationURLForURL(nint url, uint roles, nint error);
}

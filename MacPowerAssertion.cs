using System.Runtime.InteropServices;

namespace Jellyfin.Plugin.KeepAwake;

/// <summary>
/// Thin wrapper over IOKit power-management assertions, the same mechanism <c>caffeinate</c> uses.
/// Assertions belong to the process that created them, so macOS drops them automatically
/// if Jellyfin exits or crashes. Nothing can leak a "stuck awake" Mac.
/// Active assertions are listed by <c>pmset -g assertions</c>.
/// </summary>
internal static partial class MacPowerAssertion
{
    /// <summary>Prevents idle sleep (like <c>caffeinate -i</c>). The display can still sleep.</summary>
    public const string PreventUserIdleSystemSleep = "PreventUserIdleSystemSleep";

    /// <summary>Prevents system sleep while on AC power (like <c>caffeinate -s</c>).</summary>
    public const string PreventSystemSleep = "PreventSystemSleep";

    private const string IOKitLib = "/System/Library/Frameworks/IOKit.framework/IOKit";
    private const string CoreFoundationLib = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    private const uint CFStringEncodingUtf8 = 0x08000100;
    private const uint IOPMAssertionLevelOn = 255;

    // IOKit asks that assertion names stay under 128 characters.
    private const int MaxNameLength = 127;

    /// <summary>Creates an assertion and returns its ID. Throws on failure.</summary>
    public static uint Create(string assertionType, string name)
    {
        if (!OperatingSystem.IsMacOS())
        {
            throw new PlatformNotSupportedException("IOKit power assertions are only available on macOS.");
        }

        if (name.Length > MaxNameLength)
        {
            name = string.Concat(name.AsSpan(0, MaxNameLength - 1), "…");
        }

        IntPtr cfType = CreateCFString(assertionType);
        try
        {
            IntPtr cfName = CreateCFString(name);
            try
            {
                int result = IOPMAssertionCreateWithName(cfType, IOPMAssertionLevelOn, cfName, out uint id);
                if (result != 0)
                {
                    throw new InvalidOperationException($"IOPMAssertionCreateWithName({assertionType}) failed with IOReturn 0x{result:X8}.");
                }

                return id;
            }
            finally
            {
                CFRelease(cfName);
            }
        }
        finally
        {
            CFRelease(cfType);
        }
    }

    /// <summary>Releases an assertion previously returned by <see cref="Create"/>.</summary>
    public static void Release(uint assertionId)
    {
        int result = IOPMAssertionRelease(assertionId);
        if (result != 0)
        {
            throw new InvalidOperationException($"IOPMAssertionRelease({assertionId}) failed with IOReturn 0x{result:X8}.");
        }
    }

    private static IntPtr CreateCFString(string value)
    {
        IntPtr cfString = CFStringCreateWithCString(IntPtr.Zero, value, CFStringEncodingUtf8);
        if (cfString == IntPtr.Zero)
        {
            throw new InvalidOperationException("CFStringCreateWithCString returned NULL.");
        }

        return cfString;
    }

    // CFStringRef CFStringCreateWithCString(CFAllocatorRef alloc, const char *cStr, CFStringEncoding encoding);
    [LibraryImport(CoreFoundationLib, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr CFStringCreateWithCString(IntPtr alloc, string cStr, uint encoding);

    // void CFRelease(CFTypeRef cf);
    [LibraryImport(CoreFoundationLib)]
    private static partial void CFRelease(IntPtr cf);

    // IOReturn IOPMAssertionCreateWithName(CFStringRef type, IOPMAssertionLevel level, CFStringRef name, IOPMAssertionID *id);
    [LibraryImport(IOKitLib)]
    private static partial int IOPMAssertionCreateWithName(IntPtr assertionType, uint assertionLevel, IntPtr assertionName, out uint assertionId);

    // IOReturn IOPMAssertionRelease(IOPMAssertionID id);
    [LibraryImport(IOKitLib)]
    private static partial int IOPMAssertionRelease(uint assertionId);
}

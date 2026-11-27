using System.Runtime.InteropServices;
using ZapretUI.Core.Services;

namespace ZapretUI.Core.Platform;

public static class PlatformEngineFactory
{
    public static IPlatformEngine Create(string rootDir, LogService log)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return new WindowsPlatformEngine(rootDir, log);
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            return new MacOsPlatformEngine(rootDir, log);
        return new LinuxPlatformEngine(rootDir, log);
    }
}

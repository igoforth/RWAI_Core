using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace AICore;

// Graceful interrupt (SIGINT / Ctrl-C) for the child processes we own. Force kill is Process.Kill(entireProcessTree: true).
public static class ProcessInterruptHelper
{
    public static bool SendSigINT(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);

        try
        {
            if (OperatingSystem.IsWindows())
                return WindowsProcessHelper.SendCtrlC(process);
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                return UnixProcessHelper.SendSigINT(process);
            throw new PlatformNotSupportedException("Unsupported platform");
        }
        catch (Exception ex)
        {
            LogTool.Error($"Failed to send interrupt signal: {ex}");
            return false;
        }
    }
}

[SupportedOSPlatform("linux")]
[SupportedOSPlatform("macos")]
public static partial class UnixProcessHelper
{
    [LibraryImport("libc", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int kill(int pid, int sig);
    private const int SIGINT = 2;
    private const int SIGTERM = 15;

    public static bool SendSigINT(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);

        // Send to process group to ensure child processes are signaled
        int result = kill(-process.Id, SIGINT);
        if (result != 0)
        {
            // If process group send fails, try direct process
            result = kill(process.Id, SIGINT);
        }
        return result == 0;
    }

    // SIGTERM to the process itself: the stop a child is asked for before it is killed.
    public static bool SendSigTERM(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);
        return kill(process.Id, SIGTERM) == 0;
    }
}

[SupportedOSPlatform("windows")]
public static partial class WindowsProcessHelper
{
    private const int CTRL_C_EVENT = 0;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GenerateConsoleCtrlEvent(uint dwCtrlEvent, uint dwProcessGroupId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(uint dwProcessId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FreeConsole();

    // The handler is always null here (disable our own Ctrl-C handling), so a plain pointer suffices.
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetConsoleCtrlHandler(nint handlerRoutine, [MarshalAs(UnmanagedType.Bool)] bool add);

    public static bool SendCtrlC(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);

        bool attached = false;
        try
        {
            if (!AttachConsole((uint)process.Id))
                return false;
            attached = true;

            // Disable Ctrl+C handling for our process
            if (!SetConsoleCtrlHandler(0, true))
                return false;

            return GenerateConsoleCtrlEvent(CTRL_C_EVENT, 0);
        }
        finally
        {
            if (attached)
            {
                _ = FreeConsole();
                _ = SetConsoleCtrlHandler(0, false);
            }
        }
    }
}

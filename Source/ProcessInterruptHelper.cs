using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AICore;

// Graceful interrupt (SIGINT / Ctrl-C) for the child processes we own. Force kill is Process.Kill(entireProcessTree: true).
public static class ProcessInterruptHelper
{
    public static bool SendSigINT(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);

        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return WindowsProcessHelper.SendCtrlC(process);
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux)
                     || RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                return UnixProcessHelper.SendSigINT(process);
            else
                throw new PlatformNotSupportedException("Unsupported platform");
        }
        catch (Exception ex)
        {
            LogTool.Error($"Failed to send interrupt signal: {ex}");
            return false;
        }
    }
}

public static partial class UnixProcessHelper
{
    [LibraryImport("libc", SetLastError = true)]
    private static partial int kill(int pid, int sig);
    private const int SIGINT = 2;

    public static bool SendSigINT(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);

        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux)
            && !RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            throw new PlatformNotSupportedException("This method is for Unix-like systems only");

        // Send to process group to ensure child processes are signaled
        int result = kill(-process.Id, SIGINT);
        if (result != 0)
        {
            // If process group send fails, try direct process
            result = kill(process.Id, SIGINT);
        }
        return result == 0;
    }
}

public static partial class WindowsProcessHelper
{
    private const int CTRL_C_EVENT = 0;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GenerateConsoleCtrlEvent(uint dwCtrlEvent, uint dwProcessGroupId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(uint dwProcessId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FreeConsole();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleCtrlHandler(ConsoleCtrlDelegate? handlerRoutine, [MarshalAs(UnmanagedType.Bool)] bool add);

    private delegate bool ConsoleCtrlDelegate(uint ctrlType);

    public static bool SendCtrlC(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);

        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            throw new PlatformNotSupportedException("This method is for Windows systems only");

        bool attached = false;
        try
        {
            if (!AttachConsole((uint)process.Id))
                return false;
            attached = true;

            // Disable Ctrl+C handling for our process
            if (!SetConsoleCtrlHandler(null, true))
                return false;

            return GenerateConsoleCtrlEvent(CTRL_C_EVENT, 0);
        }
        finally
        {
            if (attached)
            {
                _ = FreeConsole();
                _ = SetConsoleCtrlHandler(null, false);
            }
        }
    }
}

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VideoConverter.Services;

public class ProcessSuspendService : IProcessSuspendService
{
    [DllImport("ntdll.dll", SetLastError = true)]
    private static extern uint NtSuspendProcess(IntPtr processHandle);

    [DllImport("ntdll.dll", SetLastError = true)]
    private static extern uint NtResumeProcess(IntPtr processHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint processAccess, bool bInheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int PosixKill(int pid, int sig);

    private const uint PROCESS_SUSPEND_RESUME = 0x0800;

    public bool SuspendProcess(Process process)
    {
        if (process == null || process.HasExited) return false;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                IntPtr pHandle = OpenProcess(PROCESS_SUSPEND_RESUME, false, process.Id);
                if (pHandle != IntPtr.Zero)
                {
                    try
                    {
                        uint result = NtSuspendProcess(pHandle);
                        return result == 0;
                    }
                    finally
                    {
                        CloseHandle(pHandle);
                    }
                }
                else
                {
                    uint result = NtSuspendProcess(process.Handle);
                    return result == 0;
                }
            }

            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                int sigStop = OperatingSystem.IsMacOS() ? 17 : 19;
                return PosixKill(process.Id, sigStop) == 0;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error suspending process: {ex.Message}");
        }

        return false;
    }

    public bool ResumeProcess(Process process)
    {
        if (process == null || process.HasExited) return false;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                IntPtr pHandle = OpenProcess(PROCESS_SUSPEND_RESUME, false, process.Id);
                if (pHandle != IntPtr.Zero)
                {
                    try
                    {
                        uint result = NtResumeProcess(pHandle);
                        return result == 0;
                    }
                    finally
                    {
                        CloseHandle(pHandle);
                    }
                }
                else
                {
                    uint result = NtResumeProcess(process.Handle);
                    return result == 0;
                }
            }

            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                int sigCont = OperatingSystem.IsMacOS() ? 19 : 18;
                return PosixKill(process.Id, sigCont) == 0;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error resuming process: {ex.Message}");
        }

        return false;
    }
}

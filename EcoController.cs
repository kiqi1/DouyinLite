using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;

namespace DouyinLite;

/// <summary>
/// Manages native Windows Efficiency Mode (EcoQoS) and working-set trimming
/// for the host process and its WebView2 child process tree.
/// </summary>
internal static class EcoController
{
    private const int ProcessPowerThrottling = 4;
    private const uint ProcessPowerThrottlingCurrentVersion = 1;
    private const uint ProcessPowerThrottlingExecutionSpeed = 0x1;

    private const uint ProcessSetInformation = 0x0200;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint ProcessSetQuota = 0x0100;

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessPowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(
        IntPtr hProcess,
        int processInformationClass,
        ref ProcessPowerThrottlingState processInformation,
        int processInformationSize);

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    /// <summary>
    /// Enables or disables native Windows Efficiency Mode (EcoQoS) across the host and all WebView2 processes.
    /// </summary>
    public static void SetEfficiencyMode(bool enable, CoreWebView2? core)
    {
        using var self = Process.GetCurrentProcess();
        ApplyEcoQoS(self.Id, enable);

        if (core == null) return;
        try
        {
            foreach (var info in core.Environment.GetProcessInfos())
                ApplyEcoQoS(info.ProcessId, enable);
        }
        catch { }
    }

    private static void ApplyEcoQoS(int pid, bool enable)
    {
        var hProc = OpenProcess(ProcessSetInformation | ProcessQueryLimitedInformation, false, pid);
        if (hProc == IntPtr.Zero) return;
        try
        {
            var state = new ProcessPowerThrottlingState
            {
                Version = ProcessPowerThrottlingCurrentVersion,
                ControlMask = ProcessPowerThrottlingExecutionSpeed,
                StateMask = enable ? ProcessPowerThrottlingExecutionSpeed : 0u
            };
            _ = SetProcessInformation(hProc, ProcessPowerThrottling, ref state, Marshal.SizeOf<ProcessPowerThrottlingState>());
        }
        finally
        {
            CloseHandle(hProc);
        }
    }

    /// <summary>
    /// Trims inactive working-set pages for deep background sleep.
    /// Never called while the window is actively focused so foreground use stays silky smooth.
    /// </summary>
    public static void TrimWorkingSetTree(CoreWebView2? core)
    {
        try
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, false);
            using var self = Process.GetCurrentProcess();
            EmptyWorkingSet(self.Handle);
        }
        catch { }

        if (core == null) return;
        try
        {
            foreach (var info in core.Environment.GetProcessInfos())
            {
                var hProc = OpenProcess(ProcessSetQuota | ProcessQueryLimitedInformation, false, info.ProcessId);
                if (hProc == IntPtr.Zero) continue;
                try
                {
                    EmptyWorkingSet(hProc);
                }
                finally
                {
                    CloseHandle(hProc);
                }
            }
        }
        catch { }
    }

    public static (double TotalMb, int ProcessCount) GetTotalWorkingSet(CoreWebView2? core)
    {
        long bytes = 0;
        int count = 0;
        try
        {
            using var self = Process.GetCurrentProcess();
            bytes += self.WorkingSet64;
            count++;
        }
        catch { }

        if (core != null)
        {
            try
            {
                foreach (var info in core.Environment.GetProcessInfos())
                {
                    try
                    {
                        using var p = Process.GetProcessById(info.ProcessId);
                        bytes += p.WorkingSet64;
                        count++;
                    }
                    catch { }
                }
            }
            catch { }
        }
        return (bytes / 1_048_576.0, count);
    }
}

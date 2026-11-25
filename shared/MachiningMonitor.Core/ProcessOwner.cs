using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MachiningMonitor.Core;

// The OS closes this handle after a crash, terminating owned media children.

/// <summary>Tracks Windows media children so they cannot survive an unexpected manager exit.</summary>
public static class ProcessOwner
{
    private static readonly Lazy<SafeFileHandle?> Job = new(Create);

    /// <summary>Associates a child process with the manager-owned kill-on-close Windows job.</summary>
    public static void Track(Process process)
    {
        var handle = Job.Value;
        if (handle is null) return;
        if (!AssignProcessToJobObject(handle, process.Handle))
        { try { process.Kill(true); } catch (InvalidOperationException) { } throw new Win32Exception(Marshal.GetLastWin32Error(), "Não foi possível associar o processo multimédia ao gestor."); }
    }

    /// <summary>Creates the Windows job handle and enables child termination when that handle closes.</summary>
    private static SafeFileHandle? Create()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var handle = CreateJobObject(IntPtr.Zero, null);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        var limits = new ExtendedLimits { Basic = new BasicLimits { Flags = 0x2000 } };
        if (!SetInformationJobObject(handle, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>()))
        { handle.Dispose(); throw new Win32Exception(Marshal.GetLastWin32Error()); }
        return handle;
    }

    /// <summary>Closes the owned process job after application shutdown.</summary>
    public static void Close() { if (Job.IsValueCreated) Job.Value?.Dispose(); }

    /// <summary>Represents the native Windows job basic limit layout.</summary>
    [StructLayout(LayoutKind.Sequential)] private struct BasicLimits
    { public long ProcessTime; public long JobTime; public uint Flags; public nuint MinWorkingSet; public nuint MaxWorkingSet; public uint ActiveProcesses; public nuint Affinity; public uint Priority; public uint Scheduling; }

    /// <summary>Represents the native Windows job I/O counter layout.</summary>
    [StructLayout(LayoutKind.Sequential)] private struct IoCounters
    { public ulong ReadOps; public ulong WriteOps; public ulong OtherOps; public ulong ReadBytes; public ulong WriteBytes; public ulong OtherBytes; }

    /// <summary>Represents the native Windows job extended limit layout.</summary>
    [StructLayout(LayoutKind.Sequential)] private struct ExtendedLimits
    { public BasicLimits Basic; public IoCounters Io; public nuint ProcessMemory; public nuint JobMemory; public nuint PeakProcessMemory; public nuint PeakJobMemory; }

    /// <summary>Creates a native Windows job object.</summary>
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);

    /// <summary>Applies native job limits using the supplied structure size.</summary>
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetInformationJobObject(SafeFileHandle job, int info, ref ExtendedLimits limits, uint size);

    /// <summary>Associates a native process handle with the selected Windows job.</summary>
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
}

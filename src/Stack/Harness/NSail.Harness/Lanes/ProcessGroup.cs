// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace NSail.Harness.Lanes;

// Every process the harness starts lives in a Windows job object. The harness's own dies with it:
// a harness stopped mid-job (a deploy, a crash) takes its builds, test hosts and seats with it.
// Each run also gets a nested one that closes when its command ends, killing what the command left.
// Without them processes outlive the job and keep writing in a slot the next job reuses, which
// then reads their file locks as its own red. Children join the job on their own; only the direct
// child is assigned, a moment after it starts — before it has spawned anything.
// Linux has no equivalent the harness can set from outside the child; Shell uses sessions there.
static class ProcessGroup
{
    static readonly IntPtr Handle = Create();

    public static void Join(Process p)
    {
        Join(Handle, p);
    }

    internal static void Join(IntPtr job, Process p)
    {
        if (job == IntPtr.Zero) return;
        if (!AssignProcessToJobObject(job, p.Handle) && !p.HasExited) throw new Win32Exception(Marshal.GetLastWin32Error(), "could not put the job's process in the job object");
    }

    // Kills what the job still holds (kill-on-close): the harness's exit for its own job, a command's end for a run's.
    internal static void Close(IntPtr job)
    {
        if (job == IntPtr.Zero) return;
        CloseHandle(job);
    }

    internal static IntPtr Create()
    {
        if (!OperatingSystem.IsWindows()) return IntPtr.Zero;
        var job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "could not create a job object");
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION { LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE },
        };
        var size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        var ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(info, ptr, false);
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ptr, (uint)size)) throw new Win32Exception(Marshal.GetLastWin32Error(), "could not set kill-on-close on a job object");
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
        return job;
    }

    const int JobObjectExtendedLimitInformation = 9;
    const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr handle);
}

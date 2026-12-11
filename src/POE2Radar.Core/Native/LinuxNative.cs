using System.Runtime.InteropServices;

namespace POE2Radar.Core.Native;

/// <summary>
/// Linux backend for out-of-process reads. PoE2 runs under Wine/Proton, so the "process" is a normal Linux
/// process whose address space holds the Windows image at its Windows address (0x140000000 for the exe).
/// Reads use <c>process_vm_readv</c> (needs ptrace-attach rights: same uid + yama ptrace_scope=0, or
/// CAP_SYS_PTRACE on the radar binary — see README-LINUX.md).
/// </summary>
internal static unsafe partial class LinuxNative
{
    [StructLayout(LayoutKind.Sequential)]
    public struct IoVec
    {
        public void* Base;
        public nuint Len;
    }

    [LibraryImport("libc", SetLastError = true)]
    private static partial nint process_vm_readv(int pid, IoVec* localIov, ulong liovcnt, IoVec* remoteIov, ulong riovcnt, ulong flags);

    /// <summary>Returns bytes read, or -1 on failure (errno via Marshal.GetLastPInvokeError()).</summary>
    public static long ReadProcessMemory(int pid, nint remoteAddress, void* buffer, nuint size)
    {
        var local = new IoVec { Base = buffer, Len = size };
        var remote = new IoVec { Base = (void*)remoteAddress, Len = size };
        return process_vm_readv(pid, &local, 1, &remote, 1, 0);
    }

    public const int EPERM = 1;
    public const int ESRCH = 3;
}

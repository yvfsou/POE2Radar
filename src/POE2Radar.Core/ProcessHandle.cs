using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using POE2Radar.Core.Native;

namespace POE2Radar.Core;

/// <summary>
/// Owns the OS-level handle returned by OpenProcess plus the resolved main-module base + size.
/// Lives for the duration of one attach session; release via Dispose.
/// </summary>
public sealed class ProcessHandle : IDisposable
{
    public int ProcessId { get; }
    public string ProcessName { get; }
    public string ModulePath { get; }
    public nint MainModuleBase { get; }
    public uint MainModuleSize { get; }
    internal nint Handle { get; private set; }

    private ProcessHandle(int processId, string processName, string modulePath, nint mainModuleBase, uint mainModuleSize, nint handle)
    {
        ProcessId = processId;
        ProcessName = processName;
        ModulePath = modulePath;
        MainModuleBase = mainModuleBase;
        MainModuleSize = mainModuleSize;
        Handle = handle;
    }

    /// <summary>
    /// Find a running PoE client by process name, open it for read access, and resolve the EXE module base.
    /// Returns null if no matching process is running.
    /// </summary>
    /// <param name="candidateNames">Process names to search for (without ".exe"). Defaults cover standalone + Steam clients.</param>
    public static ProcessHandle? AttachToPoE(IReadOnlyList<string>? candidateNames = null)
    {
        // PoE2 client process names (window title "Path of Exile 2"). Source: GameHelper2
        // GameProcessName.cs — see resources/community-offsets.md.
        candidateNames ??= ["PathOfExile", "PathOfExileSteam", "PathOfExile_x64", "PathOfExile_KG", "PathOfExileEGS"];

        if (OperatingSystem.IsLinux())
        {
            var pid = FindWineProcess(candidateNames, out var wineName);
            return pid == 0 ? null : AttachToProcess(pid, wineName);
        }

        foreach (var name in candidateNames)
        {
            var procs = Process.GetProcessesByName(name);
            try
            {
                if (procs.Length == 0) continue;
                var proc = procs[0]; // ambiguous-multiple-instances is a "deal with later" problem
                return AttachToProcess(proc.Id, name);
            }
            finally
            {
                foreach (var p in procs) p.Dispose();
            }
        }

        return null;
    }

    /// <summary>
    /// Open the given PID for read access, locate the main EXE module, and return a handle wrapper.
    /// Throws Win32Exception on OpenProcess failure (typically ERROR_ACCESS_DENIED â€” re-run as admin).
    /// </summary>
    public static ProcessHandle AttachToProcess(int processId, string? expectedProcessName = null)
    {
        if (OperatingSystem.IsLinux()) return AttachLinux(processId, expectedProcessName);

        var handle = NativeMethods.OpenProcess(
            NativeMethods.PROCESS_VM_READ | NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION,
            false,
            (uint)processId);

        if (handle == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"OpenProcess({processId}) failed");

        try
        {
            var (modulePath, baseAddr, size) = ResolveMainModule(handle, expectedProcessName);
            var name = expectedProcessName ?? Path.GetFileNameWithoutExtension(modulePath);
            var result = new ProcessHandle(processId, name, modulePath, baseAddr, size, handle);
            handle = 0; // ownership transferred to result
            return result;
        }
        finally
        {
            if (handle != 0) NativeMethods.CloseHandle(handle);
        }
    }

    // ---------------------------------------------------------------- Linux (Wine / Proton) backend

    /// <summary>
    /// Find the Wine process hosting PathOfExile*.exe. Proton also spawns launcher processes (python, steam.exe)
    /// that carry the exe path as an ARGUMENT, so only a process whose own argv[0] is the exe qualifies.
    /// </summary>
    private static int FindWineProcess(IReadOnlyList<string> names, out string foundName)
    {
        foundName = "";
        foreach (var dir in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(dir), out var pid)) continue;
            string cmd;
            try { cmd = File.ReadAllText(Path.Combine(dir, "cmdline")); }
            catch { continue; }
            var argv0 = cmd.Split('\0')[0].Replace('\\', '/');
            var exe = Path.GetFileName(argv0);
            if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
            var stem = exe[..^4];
            foreach (var n in names)
            {
                if (!string.Equals(stem, n, StringComparison.OrdinalIgnoreCase)) continue;
                foundName = n;
                return pid;
            }
        }
        return 0;
    }

    private static ProcessHandle AttachLinux(int pid, string? expectedName)
    {
        var maps = ReadMaps(pid);
        if (maps.Count == 0)
            throw new InvalidOperationException($"Cannot read /proc/{pid}/maps (process gone?)");

        // Wine maps only the PE header page from the exe file; the sections are anonymous mmaps. Find the header
        // mapping (file-backed *.exe, offset 0), then take SizeOfImage from the PE optional header in memory.
        var hdr = maps.FirstOrDefault(m => m.Offset == 0 && m.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            && (expectedName == null || Path.GetFileNameWithoutExtension(m.Path).Equals(expectedName, StringComparison.OrdinalIgnoreCase)));
        if (hdr.Path == null)
            throw new InvalidOperationException($"No PE image mapping found in /proc/{pid}/maps");

        var buf = new byte[0x400];
        unsafe
        {
            fixed (byte* p = buf)
            {
                if (LinuxNative.ReadProcessMemory(pid, hdr.Start, p, (nuint)buf.Length) != buf.Length)
                {
                    var errno = Marshal.GetLastPInvokeError();
                    throw new InvalidOperationException(errno == LinuxNative.EPERM
                        ? "process_vm_readv: permission denied (EPERM). ptrace_scope blocks reading another process. " +
                          "Run: sudo setcap cap_sys_ptrace=eip <path-to-POE2Radar.Overlay>  (see README-LINUX.md)"
                        : $"process_vm_readv failed (errno {errno}) reading PE header at 0x{hdr.Start:X}");
                }
            }
        }
        var peOff = BitConverter.ToInt32(buf, 0x3C);
        var sizeOfImage = BitConverter.ToUInt32(buf, peOff + 24 + 56);
        var name = expectedName ?? Path.GetFileNameWithoutExtension(hdr.Path);
        // Handle = pid (any non-zero value works as "open"); the Linux read path keys off ProcessId.
        return new ProcessHandle(pid, name, hdr.Path, hdr.Start, sizeOfImage, pid);
    }

    internal readonly record struct MapEntry(nint Start, nint End, string Perms, long Offset, string Path);

    internal static List<MapEntry> ReadMaps(int pid)
    {
        var list = new List<MapEntry>();
        string[] lines;
        try { lines = File.ReadAllLines($"/proc/{pid}/maps"); }
        catch { return list; }
        foreach (var line in lines)
        {
            // start-end perms offset dev inode   path
            var sp = line.Split(' ', 6, StringSplitOptions.RemoveEmptyEntries);
            if (sp.Length < 5) continue;
            var range = sp[0].Split('-');
            var path = sp.Length >= 6 ? sp[5].Trim() : "";
            list.Add(new MapEntry(
                (nint)Convert.ToInt64(range[0], 16), (nint)Convert.ToInt64(range[1], 16),
                sp[1], Convert.ToInt64(sp[2], 16), path));
        }
        return list;
    }

    /// <summary>Translate /proc/pid/maps into the VirtualQueryEx-shaped regions the rest of the code consumes.</summary>
    private IEnumerable<NativeMethods.MemoryBasicInformation> EnumerateRegionsLinux(nint startAddress, nint endAddress)
    {
        var imageStart = MainModuleBase;
        var imageEnd = MainModuleBase + (nint)MainModuleSize;
        foreach (var m in ReadMaps(ProcessId))
        {
            if (m.End <= startAddress) continue;
            if (m.Start >= endAddress) yield break;
            var perms = m.Perms;
            uint prot;
            var r = perms[0] == 'r'; var w = perms[1] == 'w'; var x = perms[2] == 'x';
            if (!r) prot = NativeMethods.PAGE_NOACCESS;
            else if (x) prot = w ? NativeMethods.PAGE_EXECUTE_READWRITE : NativeMethods.PAGE_EXECUTE_READ;
            else prot = w ? NativeMethods.PAGE_READWRITE : NativeMethods.PAGE_READONLY;

            var isImage = m.Start >= imageStart && m.End <= imageEnd;
            // Skip Linux-only pseudo regions that can't be read via process_vm_readv.
            if (m.Path is "[vvar]" or "[vsyscall]" or "[vvar_vclock]") continue;
            yield return new NativeMethods.MemoryBasicInformation
            {
                BaseAddress = m.Start,
                AllocationBase = isImage ? imageStart : m.Start,
                RegionSize = (nuint)(m.End - m.Start),
                State = NativeMethods.MEM_COMMIT,
                Protect = prot,
                Type = isImage ? NativeMethods.MEM_IMAGE : NativeMethods.MEM_PRIVATE,
            };
        }
    }

    private static (string ModulePath, nint BaseAddress, uint Size) ResolveMainModule(nint handle, string? expectedName)
    {
        // First call to size the buffer.
        if (!NativeMethods.EnumProcessModulesEx(handle, null, 0, out var needed, NativeMethods.LIST_MODULES_ALL))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "EnumProcessModulesEx (sizing) failed");

        var moduleCount = needed / (uint)nint.Size;
        var modules = new nint[moduleCount];
        if (!NativeMethods.EnumProcessModulesEx(handle, modules, needed, out _, NativeMethods.LIST_MODULES_ALL))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "EnumProcessModulesEx failed");

        // The first module returned is always the EXE itself for the process.
        // We still verify the filename matches what the caller expected (when supplied), to fail loud if the OS reorders things.
        var nameBuf = new char[1024];
        var len = NativeMethods.GetModuleFileNameEx(handle, modules[0], nameBuf, (uint)nameBuf.Length);
        if (len == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "GetModuleFileNameEx failed for main module");

        var modulePath = new string(nameBuf, 0, (int)len);
        var moduleName = Path.GetFileNameWithoutExtension(modulePath);

        if (expectedName != null && !string.Equals(moduleName, expectedName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Main module name '{moduleName}' does not match expected '{expectedName}'. " +
                $"This indicates EnumProcessModulesEx returned an unexpected ordering.");

        if (!NativeMethods.GetModuleInformation(handle, modules[0], out var info, (uint)Marshal.SizeOf<NativeMethods.ModuleInformation>()))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "GetModuleInformation failed");

        return (modulePath, info.LpBaseOfDll, info.SizeOfImage);
    }

    /// <summary>
    /// Walk the entire user-space address range of the target process via VirtualQueryEx.
    /// Yields each contiguous region. Filter by State / Type / Protect to find scannable pages.
    /// </summary>
    private const long UserModeAddressUpperBound = 0x7FFF_FFFF_FFFFL; // user-mode upper bound on x64 Windows

    internal IEnumerable<NativeMethods.MemoryBasicInformation> EnumerateRegions(
        nint startAddress = 0,
        nint endAddress = 0)
    {
        if (endAddress == 0) endAddress = unchecked((nint)UserModeAddressUpperBound);
        if (Handle == 0) throw new ObjectDisposedException(nameof(ProcessHandle));
        if (OperatingSystem.IsLinux())
        {
            foreach (var r in EnumerateRegionsLinux(startAddress, endAddress)) yield return r;
            yield break;
        }

        var addr = startAddress;
        var mbiSize = (nuint)Marshal.SizeOf<NativeMethods.MemoryBasicInformation>();
        while (addr < endAddress)
        {
            var written = NativeMethods.VirtualQueryEx(Handle, addr, out var mbi, mbiSize);
            if (written == 0) yield break; // either past end or process is gone

            yield return mbi;

            var next = (nint)((long)mbi.BaseAddress + (long)mbi.RegionSize);
            if (next <= addr) yield break; // defensive: avoid infinite loop on malformed responses
            addr = next;
        }
    }

    /// <summary>Convenience filter: only committed, readable, non-guard regions â€” what's safe to scan.</summary>
    public IEnumerable<(nint Address, long Size)> EnumerateReadableRegions(
        bool privateOnly = true,
        bool excludeImage = false)
    {
        foreach (var mbi in EnumerateRegions())
        {
            if (mbi.State != NativeMethods.MEM_COMMIT) continue;
            if ((mbi.Protect & NativeMethods.PAGE_GUARD) != 0) continue;
            if ((mbi.Protect & NativeMethods.READABLE_PROTECT_MASK) == 0) continue;
            if (privateOnly && mbi.Type != NativeMethods.MEM_PRIVATE) continue;
            if (excludeImage && mbi.Type == NativeMethods.MEM_IMAGE) continue;

            yield return (mbi.BaseAddress, (long)mbi.RegionSize);
        }
    }

    public void Dispose()
    {
        if (Handle != 0)
        {
            if (!OperatingSystem.IsLinux()) NativeMethods.CloseHandle(Handle);
            Handle = 0;
        }
        GC.SuppressFinalize(this);
    }
}

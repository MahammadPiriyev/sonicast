using System.Runtime.InteropServices;

namespace Sonicast.Audio.Windows;

/// <summary>
/// Parent-process lookup used to keep application loopback away from Sonicast's own process tree. Capturing a
/// process tree that contains Sonicast would feed Sonicast's own output back into the capture (rule R2).
/// </summary>
/// <remarks>
/// Parent IDs come from one Toolhelp snapshot, which needs no access to the processes themselves, so a parent that
/// Sonicast may not open (a service host, another user's process) is still seen. If the snapshot itself fails the
/// check fails closed and treats the process as an ancestor.
/// </remarks>
public static class ProcessTree
{
    private const uint SnapProcess = 0x00000002;
    private static readonly nint InvalidHandle = -1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public nint DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")]
    private static extern bool Process32First(nint snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")]
    private static extern bool Process32Next(nint snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint handle);

    /// <summary>
    /// True when <paramref name="processId"/> is this process or one of its ancestors, so that its process tree
    /// would include Sonicast. Fails closed: if the process list cannot be read, the answer is true.
    /// </summary>
    public static bool IsSelfOrAncestor(uint processId)
    {
        var self = (uint)Environment.ProcessId;
        if (processId == self)
        {
            return true;
        }

        if (!TrySnapshotParents(out var parents))
        {
            return true;
        }

        // A missing entry means the parent has exited: that is the top of the live chain. PID reuse can only add
        // a false refusal here, never a false acceptance, because every live ancestor is still in the snapshot.
        var current = self;
        for (var depth = 0; depth < 256 && parents.TryGetValue(current, out var parent) && parent != 0; depth++)
        {
            if (parent == processId)
            {
                return true;
            }

            current = parent;
        }

        return false;
    }

    internal static bool TryGetParent(uint processId, out uint parent)
    {
        parent = 0;
        return TrySnapshotParents(out var parents) && parents.TryGetValue(processId, out parent);
    }

    private static bool TrySnapshotParents(out Dictionary<uint, uint> parents)
    {
        parents = [];
        var snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snapshot == InvalidHandle || snapshot == 0)
        {
            return false;
        }

        try
        {
            var entry = new ProcessEntry32 { Size = (uint)Marshal.SizeOf<ProcessEntry32>() };
            if (!Process32First(snapshot, ref entry))
            {
                return false;
            }

            do
            {
                parents[entry.ProcessId] = entry.ParentProcessId;
            }
            while (Process32Next(snapshot, ref entry));

            return true;
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }
}

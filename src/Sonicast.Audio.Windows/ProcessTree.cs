using System.Runtime.InteropServices;

namespace Sonicast.Audio.Windows;

/// <summary>
/// Parent-process lookup used to keep application loopback away from Sonicast's own process tree. Capturing a
/// process tree that contains Sonicast would feed Sonicast's own output back into the capture (rule R2).
/// </summary>
public static class ProcessTree
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public nint ExitStatus;
        public nint PebBaseAddress;
        public nint AffinityMask;
        public nint BasePriority;
        public nint UniqueProcessId;
        public nint InheritedFromUniqueProcessId;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(nint process, int informationClass, ref ProcessBasicInformation info, int length, out int returned);

    /// <summary>
    /// True when <paramref name="processId"/> is this process or one of its ancestors, so that its process tree
    /// would include Sonicast. The check is conservative: ancestors that cannot be read end the walk.
    /// </summary>
    public static bool IsSelfOrAncestor(uint processId)
    {
        if (processId == (uint)Environment.ProcessId)
        {
            return true;
        }

        var current = (uint)Environment.ProcessId;
        for (var depth = 0; depth < 64; depth++)
        {
            if (!TryGetParent(current, out var parent) || parent == 0)
            {
                return false;
            }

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
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById((int)processId);
            var info = new ProcessBasicInformation();
            if (NtQueryInformationProcess(process.Handle, 0, ref info, Marshal.SizeOf<ProcessBasicInformation>(), out _) != 0)
            {
                return false;
            }

            parent = (uint)info.InheritedFromUniqueProcessId;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Berpiztu.SshTunnels;

/// <summary>
/// Every ssh the plugin starts ends with the agent, whichever way the agent
/// goes. Stopped in order (the plugin switched off or unloaded, the agent
/// stopped), each tunnel ends its own ssh; but killed, crashed or cut by an
/// installer, the agent ends nothing, and Windows does not end a process's
/// children with it: the ssh stayed, holding the tunnel's ports on the VPS, and
/// every new start failed with <c>remote port forwarding failed</c> (the old
/// scheduled script, 2026-11-30).
/// <para>
/// A Windows job does it: the processes put in it are ended when its last
/// handle closes, and the agent's process holds the only one, which Windows
/// closes with it. The handle is never closed by the plugin, so unloading the
/// plugin ends nothing by itself: its tunnels end their ssh as they stop. The
/// agent does the same for its own processes (<c>AgentJob</c>); the plugin
/// refers to nothing of the agent's, so it has its own job.
/// </para>
/// </summary>
internal static class SshJob
{
    private const int ExtendedLimitInformation = 9;
    private const uint KillOnJobClose = 0x00002000;

    /// <summary>The job, made the first time an ssh is held and kept for as long as the agent runs; zero when Windows would not make it.</summary>
    private static readonly Lazy<nint> Job = new(Create);

    /// <summary>Windows's error when it would not make the job; every ssh is then answered with it.</summary>
    private static int _refused;

    /// <summary>Puts an ssh just started among the processes that end with the agent: zero when held, else Windows's error.</summary>
    public static int Hold(Process ssh)
    {
        try
        {
            if (Job.Value == nint.Zero)
            {
                return _refused;
            }

            return AssignProcessToJobObject(Job.Value, ssh.Handle) ? 0 : Marshal.GetLastPInvokeError();
        }
        catch (InvalidOperationException)
        {
            // Ended already, before it could be held: nothing left to end.
            return 0;
        }
    }

    private static nint Create()
    {
        // No name and no security attributes: no other process can open it, and no child inherits its handle.
        var job = CreateJobObjectW(nint.Zero, null);
        if (job == nint.Zero)
        {
            _refused = Marshal.GetLastPInvokeError();
            return nint.Zero;
        }

        var limits = new ExtendedLimits { Basic = new BasicLimits { LimitFlags = KillOnJobClose } };
        if (SetInformationJobObject(job, ExtendedLimitInformation, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>()))
        {
            return job;
        }

        _refused = Marshal.GetLastPInvokeError();
        CloseHandle(job);
        return nint.Zero;
    }

    /// <summary><c>JOBOBJECT_BASIC_LIMIT_INFORMATION</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    /// <summary><c>IO_COUNTERS</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    /// <summary><c>JOBOBJECT_EXTENDED_LIMIT_INFORMATION</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public IoCounters Io;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateJobObjectW(nint attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(nint job, int informationClass, ref ExtendedLimits information, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(nint job, nint process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint handle);
}

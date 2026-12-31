using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace RaytopusStudio.Core.Discovery;

// iş nesnesine bağlı: Raytopus çökse de Windows kapatır
public sealed class HiddenProcess : IEngineProcess
{
    readonly Process _p;
    HiddenProcess(Process p) => _p = p;

    // appData: programın göreceği %APPDATA%
    public static HiddenProcess Start(string exe, IReadOnlyList<string> args, string? appData = null)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe)! };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (appData != null) psi.Environment["APPDATA"] = appData;
        var p = Process.Start(psi) ?? throw new IOException(T("the program could not be started"));
        var hidden = new HiddenProcess(p);
        try
        {
            if (!AssignProcessToJobObject(Job.Value, p.Handle)) throw new Win32Exception();
            // oyunun işlemci zamanını almasın; zamanlayıcı kısıtı konmaz, paketler arasında 1-2 ms bekleyen cihazları yavaşlatıyor
            p.PriorityClass = ProcessPriorityClass.BelowNormal;
            return hidden;
        }
        catch
        {
            hidden.Kill();
            hidden.Dispose();
            throw;
        }
    }

    public int Id => _p.Id;
    public bool HasExited => _p.HasExited;
    public (TimeSpan Cpu, long Memory) Usage { get { _p.Refresh(); return (_p.TotalProcessorTime, _p.WorkingSet64); } }

    public void Kill()
    {
        if (!_p.HasExited) _p.Kill();
        _p.WaitForExit(2000);
    }

    public void Dispose() => _p.Dispose();

    // tutamaç kapatılmaz, süreç bitince Windows içindekileri sonlandırır
    static readonly Lazy<IntPtr> Job = new(() =>
    {
        const int ExtendedLimitInformation = 9;
        const uint KillOnJobClose = 0x2000;
        IntPtr job = CreateJobObjectW(IntPtr.Zero, null);
        if (job == IntPtr.Zero) throw new Win32Exception();
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION { LimitFlags = KillOnJobClose };
        if (!SetInformationJobObject(job, ExtendedLimitInformation, ref info, Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>())) throw new Win32Exception();
        return job;
    });

    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr CreateJobObjectW(IntPtr security, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
}

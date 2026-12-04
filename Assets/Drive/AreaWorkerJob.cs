using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

// Holds the area worker and every process it starts (its generation pool) in a
// Windows job that ends them all when this handle closes: on cancel, on leaving
// play mode, and when the game exits or crashes.
sealed class AreaWorkerJob : IDisposable
{
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
    const int ExtendedLimitInformation=9;
    const uint KillOnJobClose=0x2000;

    [StructLayout(LayoutKind.Sequential)]
    struct BasicLimit{
        public long PerProcessUserTimeLimit,PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize,MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass,SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct IoCounters{public ulong Reads,Writes,Other,ReadBytes,WriteBytes,OtherBytes;}
    [StructLayout(LayoutKind.Sequential)]
    struct ExtendedLimit{
        public BasicLimit Basic;
        public IoCounters Io;
        public UIntPtr ProcessMemoryLimit,JobMemoryLimit,PeakProcessMemoryUsed,PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)]
    static extern IntPtr CreateJobObject(IntPtr attributes,string name);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool SetInformationJobObject(IntPtr job,int kind,ref ExtendedLimit info,int length);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool AssignProcessToJobObject(IntPtr job,IntPtr process);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool TerminateJobObject(IntPtr job,uint exitCode);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool CloseHandle(IntPtr handle);

    IntPtr handle;

    // Returns null when Windows refuses the job; the worker still stops its own pool when killed.
    public static AreaWorkerJob Contain(Process process){
        IntPtr job=CreateJobObject(IntPtr.Zero,null);
        if(job==IntPtr.Zero)return null;
        var info=new ExtendedLimit{Basic=new BasicLimit{LimitFlags=KillOnJobClose}};
        if(!SetInformationJobObject(job,ExtendedLimitInformation,ref info,Marshal.SizeOf<ExtendedLimit>())||
           !AssignProcessToJobObject(job,process.Handle)){
            CloseHandle(job);
            return null;
        }
        return new AreaWorkerJob{handle=job};
    }

    public void Terminate(){
        if(handle!=IntPtr.Zero)TerminateJobObject(handle,1);
    }

    public void Dispose(){
        if(handle==IntPtr.Zero)return;
        CloseHandle(handle);
        handle=IntPtr.Zero;
    }
#else
    public static AreaWorkerJob Contain(Process process)=>null;
    public void Terminate(){}
    public void Dispose(){}
#endif
}

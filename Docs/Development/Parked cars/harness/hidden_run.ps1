# Run a program on a private, never-shown Win32 desktop so it cannot take focus from the user's screen.
# Usage: hidden_run.ps1 -Exe <path> [-Arguments <string> | env QA_ARGS] [-TimeoutSeconds 1500]
param([Parameter(Mandatory)][string]$Exe,[string]$Arguments='',[int]$TimeoutSeconds=1500)
Add-Type -TypeDefinition @'
using System;using System.Runtime.InteropServices;using System.Text;
public static class HiddenDesktopRun{
  [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct STARTUPINFO{public int cb;public string lpReserved;public string lpDesktop;public string lpTitle;public int dwX,dwY,dwXSize,dwYSize,dwXCountChars,dwYCountChars,dwFillAttribute,dwFlags;public short wShowWindow,cbReserved2;public IntPtr lpReserved2,hStdInput,hStdOutput,hStdError;}
  [StructLayout(LayoutKind.Sequential)] struct PROCESS_INFORMATION{public IntPtr hProcess,hThread;public int dwProcessId,dwThreadId;}
  [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr CreateDesktopW(string name,IntPtr dev,IntPtr mode,int flags,uint access,IntPtr sa);
  [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr h);
  [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool CreateProcessW(string app,StringBuilder cmd,IntPtr pa,IntPtr ta,bool inherit,uint flags,IntPtr env,string dir,ref STARTUPINFO si,out PROCESS_INFORMATION pi);
  [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h,uint ms);
  [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h,out uint code);
  [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr h,uint code);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
  public static string Run(string exe,string args,string dir,int timeoutSeconds){
    const string name="BoroughParkedQA";
    IntPtr desk=CreateDesktopW(name,IntPtr.Zero,IntPtr.Zero,0,0x10000000,IntPtr.Zero);
    if(desk==IntPtr.Zero)return "CreateDesktop failed "+Marshal.GetLastWin32Error();
    try{
      var si=new STARTUPINFO();si.cb=Marshal.SizeOf(typeof(STARTUPINFO));si.lpDesktop=name;
      PROCESS_INFORMATION pi;
      if(!CreateProcessW(exe,new StringBuilder("\""+exe+"\" "+args),IntPtr.Zero,IntPtr.Zero,false,0,IntPtr.Zero,dir,ref si,out pi))
        return "CreateProcess failed "+Marshal.GetLastWin32Error();
      string result="pid "+pi.dwProcessId;
      if(WaitForSingleObject(pi.hProcess,(uint)(timeoutSeconds*1000))!=0){TerminateProcess(pi.hProcess,124);result+=" timeout";}
      uint code;GetExitCodeProcess(pi.hProcess,out code);CloseHandle(pi.hProcess);CloseHandle(pi.hThread);
      return result+" exit "+code;
    }finally{CloseDesktop(desk);}
  }
}
'@
$Exe=[IO.Path]::GetFullPath($Exe)
if(-not $Arguments){$Arguments=$env:QA_ARGS}
[HiddenDesktopRun]::Run($Exe,$Arguments,[IO.Path]::GetDirectoryName($Exe),$TimeoutSeconds)

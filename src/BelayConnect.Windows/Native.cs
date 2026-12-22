using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BelayConnect.Windows;

internal static partial class Native
{
    internal const uint ProcessQueryLimitedInformation = 0x1000;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, [Out] char[] name, ref uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ProcessIdToSessionId(int pid, out int session);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetTokenInformation(SafeAccessTokenHandle token, int kind, out int value, int size, out int needed);

    [LibraryImport("kernel32.dll")]
    internal static partial int WTSGetActiveConsoleSessionId();

    [StructLayout(LayoutKind.Sequential)]
    internal struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetLastInputInfo(ref LastInputInfo info);

    // Service control manager: which process is the Belay Connect service.
    [LibraryImport("advapi32.dll", EntryPoint = "OpenSCManagerW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint OpenSCManager(string? machine, string? database, uint access);

    [LibraryImport("advapi32.dll", EntryPoint = "OpenServiceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint OpenService(nint manager, string name, uint access);

    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CloseServiceHandle(nint handle);

    [StructLayout(LayoutKind.Sequential)]
    internal struct ServiceStatusProcess
    {
        public int Type, State, Accepted, Win32Exit, ServiceExit, CheckPoint, WaitHint, ProcessId, Flags;
    }

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool QueryServiceStatusEx(nint service, int level, out ServiceStatusProcess status, int size, out int needed);

    // Job object: the controller cannot outlive the desktop app, nor start another program.
    [LibraryImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true)]
    internal static partial SafeFileHandle CreateJobObject(nint attributes, nint name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetInformationJobObject(SafeFileHandle job, int kind, in ExtendedLimits limits, int size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    [StructLayout(LayoutKind.Sequential)]
    internal struct ExtendedLimits
    {
        public long ProcessTime, JobTime;
        public uint LimitFlags;
        public nuint MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    // Authenticode.
    [StructLayout(LayoutKind.Sequential)]
    internal struct TrustFile
    {
        public int Size;
        public nint Path;
        public nint File;
        public nint KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct TrustData
    {
        public int Size;
        public nint Policy, Sip;
        public int Ui, Revocation, Choice;
        public nint File;
        public int StateAction;
        public nint State, Url;
        public int Flags, UiContext;
        public nint SignatureSettings;
    }

    [LibraryImport("wintrust.dll")]
    internal static partial int WinVerifyTrust(nint window, in Guid action, ref TrustData data);

    // Address and route of the tunnel interface.
    [LibraryImport("iphlpapi.dll")]
    internal static partial void InitializeUnicastIpAddressEntry([Out] byte[] row);

    [LibraryImport("iphlpapi.dll")]
    internal static partial int CreateUnicastIpAddressEntry(byte[] row);

    [LibraryImport("iphlpapi.dll")]
    internal static partial void InitializeIpInterfaceEntry([Out] byte[] row);

    [LibraryImport("iphlpapi.dll")]
    internal static partial int GetIpInterfaceEntry([In, Out] byte[] row);

    [LibraryImport("iphlpapi.dll")]
    internal static partial int SetIpInterfaceEntry([In, Out] byte[] row);

    [LibraryImport("iphlpapi.dll")]
    internal static partial void InitializeIpForwardEntry([Out] byte[] row);

    [LibraryImport("iphlpapi.dll")]
    internal static partial int CreateIpForwardEntry2(byte[] row);
}

using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace BelayConnect.Windows;

/// <summary>
/// The connection between the service and the desktop app, with both ends identified by Windows before a byte is read:
/// the service accepts only the installed app in the session being used, and the app accepts only the process the service
/// control manager says is the service.
/// </summary>
public static class Pipes
{
    public const string Name = "BelayConnect.Desktop.v1";
    public const string DesktopExecutable = "BelayConnect.exe";

    /// <summary>The session at the physical screen. A remote desktop session is not served in this version.</summary>
    public static int ConsoleSession() => Native.WTSGetActiveConsoleSessionId();

    public static NamedPipeServerStream Listen(string name = Name)
    {
        var access = new PipeSecurity();
        using var me = WindowsIdentity.GetCurrent();
        access.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        access.AddAccessRule(new PipeAccessRule(me.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        access.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        // The first instance, or none: a program that made this name before the service did is not joined.
        return NamedPipeServerStreamAcl.Create(
            name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 65536, 65536, access);
    }

    /// <summary>Whether the app at the other end is <paramref name="executable"/>, signed as this service is, in <paramref name="session"/>.</summary>
    public static bool IsDesktopApp(NamedPipeServerStream pipe, string executable, int session, string? publisher)
    {
        if (!Native.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid)) return false;
        // The handle pins the process, so its id cannot be given to another one between these checks.
        using var process = Native.OpenProcess(Native.ProcessQueryLimitedInformation, false, pid);
        return !process.IsInvalid
            && Native.ProcessIdToSessionId(pid, out var theirs) && theirs == session && session != 0
            && string.Equals(ProcessInspector.PathOf(process), executable, StringComparison.OrdinalIgnoreCase)
            && (publisher is null || Authenticode.Publisher(executable) == publisher);
    }

    public static async Task<NamedPipeClientStream> ConnectAsync(CancellationToken ct, string name = Name, Func<int?>? servicePid = null)
    {
        // Identification only: the service learns who is calling and cannot act as them.
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        try
        {
            await pipe.ConnectAsync(ct);
            if (!Native.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid)) throw new Win32Exception(Marshal.GetLastPInvokeError());
            if (pid != (servicePid ?? ServiceProcess.Id)()) throw new UnauthorizedAccessException("not_the_service");
            return pipe;
        }
        catch
        {
            await pipe.DisposeAsync();
            throw;
        }
    }
}

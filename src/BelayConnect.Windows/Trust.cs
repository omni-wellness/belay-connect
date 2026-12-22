using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using BelayConnect.Core;
using Microsoft.Win32.SafeHandles;

namespace BelayConnect.Windows;

/// <summary>Who signed a file, as Windows verifies it. An unsigned, altered or revoked file has no publisher.</summary>
public static class Authenticode
{
    private static readonly Guid GenericVerify = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    public static unsafe string? Publisher(string path)
    {
        fixed (char* name = path)
        {
            var file = new Native.TrustFile { Size = sizeof(Native.TrustFile), Path = (nint)name };
            var data = new Native.TrustData
            {
                Size = sizeof(Native.TrustData), Ui = 2, Revocation = 1, Choice = 1, File = (nint)(&file), StateAction = 1,
                Flags = 0x80, // Whole-chain revocation except the root.
            };
            var result = Native.WinVerifyTrust(-1, GenericVerify, ref data);
            data.StateAction = 2;
            _ = Native.WinVerifyTrust(-1, GenericVerify, ref data);
            if (result != 0) return null;
        }
        try
        {
#pragma warning disable SYSLIB0057 // The only managed reader of a PE file's embedded signer; WinVerifyTrust above is the check.
            using var signer = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            return signer.Thumbprint;
        }
        catch (CryptographicException)
        {
            return null; // Signed by a catalog, not by its publisher: a Windows component, never a record program.
        }
    }
}

public sealed class ProcessInspector : IProcessInspector
{
    // A process never changes session. Asking Process for it lists every process on the computer, about 7 ms each time.
    private static readonly int OwnSession =
        Native.ProcessIdToSessionId(Environment.ProcessId, out var session) ? session : throw new Win32Exception(Marshal.GetLastPInvokeError());

    private readonly ConcurrentDictionary<(string Path, DateTime Written, long Length), string?> _publishers = new();

    public ProcessIdentity? Identify(int processId)
    {
        using var process = Native.OpenProcess(Native.ProcessQueryLimitedInformation, false, processId);
        if (process.IsInvalid || PathOf(process) is not { } path) return null;
        if (!Native.ProcessIdToSessionId(processId, out var session) || session != OwnSession) return null;
        if (!Native.OpenProcessToken(process, 0x0008, out var token)) return null;
        using (token)
        {
            const int elevation = 20;
            if (!Native.GetTokenInformation(token, elevation, out var elevated, sizeof(int), out _)) return null;
            var file = new FileInfo(path);
            var publisher = _publishers.GetOrAdd((path, file.LastWriteTimeUtc, file.Length), _ => Authenticode.Publisher(path));
            return new ProcessIdentity(file.Name, publisher, elevated != 0);
        }
    }

    /// <summary>What a running program calls itself, such as Microsoft Word, for a person to choose by. It proves nothing.</summary>
    public static ProgramName? Named(int processId)
    {
        using var process = Native.OpenProcess(Native.ProcessQueryLimitedInformation, false, processId);
        return process.IsInvalid || PathOf(process) is not { } path ? null : new ProgramName(Said(path) ?? Path.GetFileNameWithoutExtension(path), Path.GetFileName(path));
    }

    /// <summary>The same for one that is not running, where Windows knows it by its file's name.</summary>
    public static string Named(string executableName)
    {
        using var known = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + Path.GetFileName(executableName));
        return (known?.GetValue(null) is string path ? Said(path.Trim('"')) : null) ?? Path.GetFileNameWithoutExtension(executableName);
    }

    private static string? Said(string path)
    {
        try
        {
            return System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileDescription is { Length: > 0 } said ? said.Trim() : null;
        }
        catch (Exception e) when (e is IOException or ArgumentException)
        {
            return null;
        }
    }

    internal static string? PathOf(SafeProcessHandle process)
    {
        var name = new char[1024];
        var size = (uint)name.Length;
        return Native.QueryFullProcessImageName(process, 0, name, ref size) ? new string(name, 0, (int)size) : null;
    }
}

/// <summary>The third-party files this build was made with. A file that differs by one byte is not loaded or started.</summary>
public static class Components
{
    private sealed record Component(string Sha256);

    /// <summary>Opened without write sharing and kept open by the caller, so what was checked is what is used.</summary>
    public static FileStream Open(string name, string path)
    {
        using var resource = typeof(Components).Assembly.GetManifestResourceStream("components.json")!;
        using var list = JsonDocument.Parse(resource);
        var expected = list.RootElement.GetProperty(name).GetProperty("sha256").GetString();
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var actual = Convert.ToHexStringLower(SHA256.HashData(file));
        if (actual == expected) return file;
        file.Dispose();
        throw new InvalidOperationException($"component_changed:{name}");
    }
}

public static class ServiceProcess
{
    public const string Name = "BelayConnect";

    /// <summary>The process Windows itself says is the Belay Connect service, or null when it is not running.</summary>
    public static int? Id()
    {
        var manager = Native.OpenSCManager(null, null, 0x0001);
        if (manager == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            var service = Native.OpenService(manager, Name, 0x0004);
            if (service == 0) return null;
            try
            {
                return Native.QueryServiceStatusEx(service, 0, out var status, Marshal.SizeOf<Native.ServiceStatusProcess>(), out _)
                    && status.ProcessId != 0 ? status.ProcessId : null;
            }
            finally
            {
                Native.CloseServiceHandle(service);
            }
        }
        finally
        {
            Native.CloseServiceHandle(manager);
        }
    }
}

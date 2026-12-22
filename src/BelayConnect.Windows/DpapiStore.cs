using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using BelayConnect.Core;

namespace BelayConnect.Windows;

/// <summary>
/// One file per item, encrypted with DPAPI for the account that runs this (LocalSystem for the service) and bound to its
/// name, in a directory only that account may open. Copied to another computer, account or name, a file does not open.
/// </summary>
public sealed class DpapiStore : ISecretStore
{
    private readonly string _directory;
    private readonly Lock _gate = new();

    public DpapiStore(string directory)
    {
        _directory = directory;
        Private(directory);
    }

    /// <summary>Creates the directory for its own account alone, or takes that back if somebody widened it.</summary>
    public static void Private(string directory)
    {
        using var me = WindowsIdentity.GetCurrent();
        var rules = new DirectorySecurity();
        rules.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        rules.SetOwner(me.User!);
        rules.AddAccessRule(new FileSystemAccessRule(
            me.User!, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow));
        var info = new DirectoryInfo(directory);
        if (info.Exists)
        {
            if (info.LinkTarget is not null) throw new IOException("state_directory_is_a_link");
            info.SetAccessControl(rules);
        }
        else
        {
            info.Create(rules);
        }
    }

    private string PathOf(string name) => Path.Combine(_directory, name + ".bin");
    private static byte[] Entropy(string name) => Encoding.UTF8.GetBytes("belay-connect/store/v1/" + name);

    public byte[]? Read(string name)
    {
        lock (_gate)
        {
            // An item that is there and does not open is a fault, never "not there": absence would read as "not stopped".
            return File.Exists(PathOf(name))
                ? ProtectedData.Unprotect(File.ReadAllBytes(PathOf(name)), Entropy(name), DataProtectionScope.CurrentUser)
                : null;
        }
    }

    public void Write(string name, byte[] value)
    {
        var sealedBytes = ProtectedData.Protect(value, Entropy(name), DataProtectionScope.CurrentUser);
        lock (_gate)
        {
            var temporary = PathOf(name) + ".new";
            using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                file.Write(sealedBytes);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, PathOf(name), overwrite: true);
        }
    }

    public void Delete(string name)
    {
        lock (_gate) File.Delete(PathOf(name));
    }
}

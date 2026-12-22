using System.Diagnostics;
using BelayConnect.Core;
using BelayConnect.Protocol;
using BelayConnect.Windows;

namespace BelayConnect.Service;

/// <summary>Downloads and installs an update a person asked for. Checked three ways: size and hash, publisher, sequence.</summary>
internal sealed class Updater(UpdateVerifier verifier, string? publisher, string directory)
{
    public async Task InstallAsync(UpdateManifest manifest, Action started, CancellationToken ct)
    {
        // An unsigned build has no publisher to compare with, so it never updates itself.
        if (publisher is null || !string.Equals(manifest.PublisherThumbprint, publisher, StringComparison.OrdinalIgnoreCase))
            throw new ProtocolException("update_publisher_mismatch");
        var path = Path.Combine(directory, "update.msi");
        using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(10) };
        using (var answer = await http.GetAsync(manifest.MsiUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            answer.EnsureSuccessStatusCode();
            await using var source = await answer.Content.ReadAsStreamAsync(ct);
            await using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            var buffer = new byte[81920];
            long total = 0;
            for (int read; (read = await source.ReadAsync(buffer, ct)) > 0;)
            {
                if ((total += read) > manifest.MsiSize) throw new ProtocolException("update_file_mismatch");
                await file.WriteAsync(buffer.AsMemory(0, read), ct);
            }
        }
        // The directory is this service's alone and the file is held open until Windows Installer has it.
        await using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (Authenticode.Publisher(path) != publisher) throw new ProtocolException("update_publisher_mismatch");
        await verifier.AcceptAsync(manifest, held, ct);
        started();
        var installer = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe")) { UseShellExecute = false };
        foreach (var argument in new[] { "/i", path, "/qn", "/norestart" }) installer.ArgumentList.Add(argument);
        using var process = Process.Start(installer) ?? throw new ProtocolException("update_not_started");
        await Task.Delay(TimeSpan.FromSeconds(5), ct);
    }
}

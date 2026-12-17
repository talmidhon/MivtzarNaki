using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using Microsoft.Win32;
using MivtzarNaki.Core;

namespace MivtzarNaki.Windows;

public sealed class ElevationNeededException : Exception;

public interface IDefenderOperations
{
    DefenderStatus ReadStatus();
    Task InstallAsync(Payload payload, CancellationToken token);
    Task InstallElevatedAsync(IReadOnlyList<Payload> payloads);
    Task StartServiceAsync();
}

public sealed class DefenderSystem(MicrosoftSignatureVerifier verifier) : IDefenderOperations
{
    public Task StartServiceAsync() => StartServiceWithConsentAsync();
    /// <summary>Running or stopped; null while the service is starting or stopping, which is neither.</summary>
    public static bool? ServiceRunning(System.ServiceProcess.ServiceControllerStatus status) => status switch
    {
        System.ServiceProcess.ServiceControllerStatus.Running => true,
        System.ServiceProcess.ServiceControllerStatus.Stopped or System.ServiceProcess.ServiceControllerStatus.Paused => false,
        _ => null
    };
    public DefenderStatus ReadStatus()
    {
        try
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var signatures = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows Defender\Signature Updates");
            var raw = signatures?.GetValue("AVSignatureVersion")?.ToString() ?? signatures?.GetValue("ASSignatureVersion")?.ToString();
            Version.TryParse(raw, out var version);
            // Removed definitions leave the key without a version: that computer needs the update most.
            var empty = signatures is not null && string.IsNullOrWhiteSpace(raw);
            if (empty) version = new Version(0, 0, 0, 0);
            DateTime? updated = !empty && signatures?.GetValue("AVSignatureApplied") is byte[] { Length: 8 } time ? DateTime.FromFileTime(BitConverter.ToInt64(time)) : null;
            Version.TryParse(signatures?.GetValue("EngineVersion")?.ToString(), out var engine);
            bool? running = null; var changing = false;
            try
            {
                using var service = new System.ServiceProcess.ServiceController("WinDefend");
                // Just after start-up the service is still coming up: wait a moment instead of calling it stopped.
                if (service.Status is System.ServiceProcess.ServiceControllerStatus.StartPending or System.ServiceProcess.ServiceControllerStatus.ContinuePending)
                {
                    try { service.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Running, TimeSpan.FromSeconds(5)); }
                    catch (System.ServiceProcess.TimeoutException) { }
                    service.Refresh();
                }
                running = ServiceRunning(service.Status);
                changing = running is null;
            }
            catch (InvalidOperationException) { }
            return new(version, running, version is null ? "לא ניתן לזהות חתימות Defender במחשב." : running == false ? "שירות Defender אינו פועל." : changing ? "שירות Defender מתחיל או נעצר. רענן בעוד רגע." : "", updated, engine);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        { return new(null, null, "לא ניתן לקרוא את מצב Defender: " + ex.Message); }
    }

    public async Task InstallAsync(Payload payload, CancellationToken token)
    {
        var status = ReadStatus();
        if (status.Version is null) throw new InvalidOperationException("לא זוהתה גרסת Defender. יש לפתור את בעיית הזיהוי לפני התקנה.");
        // Never older over newer. Another update may have got there first, also between two packages.
        if (status.Version >= payload.Version) return;
        var work = Path.Combine(Path.GetTempPath(), "MivtzarNaki", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        var staged = Path.Combine(work, Path.GetFileName(payload.Path));
        try
        {
            await using (var input = File.OpenRead(payload.Path))
            await using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, true))
                await input.CopyToAsync(output, token);
            await using var lockFile = new FileStream(staged, FileMode.Open, FileAccess.Read, FileShare.Read);
            var validated = await verifier.VerifyAsync(staged, token);
            if (validated.Sha256 != payload.Sha256 || validated.Version != payload.Version) throw new InvalidDataException("קובץ העדכון השתנה. ההתקנה בוטלה.");
            // No cancellation/forced termination once the installer is running.
            var info = new ProcessStartInfo(staged) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = work };
            info.ArgumentList.Add("-q");
            Process process;
            try { process = Process.Start(info) ?? throw new IOException("לא ניתן להפעיל את העדכון."); }
            catch (Win32Exception ex) when (ex.NativeErrorCode is 740 or 5) { throw new ElevationNeededException(); }
            using (process)
            {
                await process.WaitForExitAsync();
                // Another update may run at the same moment and finish the job; the version decides.
                if (process.ExitCode != 0 && !UpdatePolicy.ReachedTarget(ReadStatus().Version, payload.Version))
                {
                    if (!IsAdministrator() && process.ExitCode is 5 or 740) throw new ElevationNeededException();
                    throw new InvalidOperationException($"התקנת Defender נכשלה (קוד {process.ExitCode}).");
                }
            }
            await VerifyTargetAsync(payload.Version);
        }
        finally
        {
            try { File.Delete(staged); Directory.Delete(work); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
        }
    }

    public async Task VerifyTargetAsync(Version target)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            if (UpdatePolicy.ReachedTarget(ReadStatus().Version, target)) return;
            await Task.Delay(500);
        }
        throw new InvalidOperationException("Defender לא התעדכן.");
    }

    // One administrator prompt for all the packages.
    public async Task InstallElevatedAsync(IReadOnlyList<Payload> payloads)
    {
        var code = await RunElevatedAsync(["--install-local", .. payloads.SelectMany(p => new[] { p.Path, p.Sha256 })]);
        if (code != 0) throw new InvalidOperationException($"ההתקנה בהרשאות מנהל לא הושלמה (קוד {code}).");
        await VerifyTargetAsync(payloads[^1].Version);
    }

    public static async Task StartServiceWithConsentAsync()
    {
        var code = await RunElevatedAsync("--start-defender");
        if (code != 0) throw new InvalidOperationException("Windows חסם את הפעלת Defender.");
    }

    public static async Task<int> RunWorkerAsync(string[] args)
    {
        try
        {
            if (args is ["--start-defender"])
            {
                using var service = new System.ServiceProcess.ServiceController("WinDefend");
                if (service.Status != System.ServiceProcess.ServiceControllerStatus.Running)
                {
                    service.Start();
                    await Task.Run(() => service.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Running, TimeSpan.FromSeconds(20)));
                }
                return 0;
            }
            if (args is ["--install-local", .. var files] && files.Length is 2 or 4 && PayloadStore.IsHash(files[1]) && PayloadStore.IsHash(files[^1]))
            {
                var verifier = new MicrosoftSignatureVerifier();
                for (var i = 0; i < files.Length; i += 2)
                {
                    var payload = await verifier.VerifyAsync(files[i], CancellationToken.None);
                    if (!payload.Sha256.Equals(files[i + 1], StringComparison.OrdinalIgnoreCase)) return 3;
                    await new DefenderSystem(verifier).InstallAsync(payload, CancellationToken.None);
                }
                return 0;
            }
            return 2;
        }
        catch (Exception ex) { Debug.WriteLine(ex); return 1; }
    }

    private static async Task<int> RunElevatedAsync(params string[] args)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new IOException("לא ניתן להפעיל את הפעולה בהרשאות מנהל.");
        await process.WaitForExitAsync();
        return process.ExitCode;
    }
    public static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}

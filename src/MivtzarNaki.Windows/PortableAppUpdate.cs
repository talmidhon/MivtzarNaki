using System.Diagnostics;
using MivtzarNaki.Core;

namespace MivtzarNaki.Windows;

public static class PortableAppUpdate
{
    private static string HelpersRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MivtzarNaki", "Updater");

    // Each update leaves a full copy of the program that ran the replacement.
    public static void CleanHelpers(string? helpersRoot = null)
    {
        helpersRoot ??= HelpersRoot;
        if (!Directory.Exists(helpersRoot)) return;
        FolderPackage.RejectLinks(helpersRoot);
        foreach (var directory in Directory.GetDirectories(helpersRoot))
        {
            try
            {
                // A helper that is still running holds its EXE; leave its folder whole.
                var executable = Path.Combine(directory, "MivtzarNaki.exe");
                if (File.Exists(executable)) { using var free = new FileStream(executable, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
                Directory.Delete(directory, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
        }
    }

    public static void StartReplacement(string candidate, string hash)
    {
        var application = Path.GetDirectoryName(Environment.ProcessPath)!;
        if (Path.GetFileName(application) != "App" || !File.Exists(Path.Combine(application, FolderPackage.ManifestName)))
            throw new InvalidOperationException("עדכון מבצר נקי זמין מתוך תיקיית ההפצה הניידת.");
        var helperDirectory = Path.Combine(HelpersRoot, Guid.NewGuid().ToString("N"));
        FolderPackage.RejectLinks(application);
        foreach (var source in Directory.GetFiles(application, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(helperDirectory, Path.GetRelativePath(application, source));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(source, destination);
        }
        // A process working directory holds the directory open on Windows.
        // Never inherit the parent's App directory: it must be renamed below.
        var start = new ProcessStartInfo(Path.Combine(helperDirectory, "MivtzarNaki.exe")) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = helperDirectory };
        foreach (var arg in new[] { "--apply-update", Environment.ProcessId.ToString(), Environment.ProcessPath!, candidate, hash }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("לא ניתן להתחיל את החלפת התוכנה.");
    }

    public static async Task<int> ApplyAsync(string[] args)
    {
        if (args is not ["--apply-update", var parentText, var targetText, var candidateText, var hash] || !int.TryParse(parentText, out var parent) || !PayloadStore.IsHash(hash)) return 2;
        var target = Path.GetFullPath(targetText);
        var application = Path.GetDirectoryName(target)!;
        var root = Path.GetDirectoryName(application)!;
        var candidate = Path.GetFullPath(candidateText);
        if (Path.GetFileName(application) != "App" || Path.GetFileName(target) != "MivtzarNaki.exe" || !candidate.Equals(Path.Combine(root, ".updates", "MivtzarNaki.next.exe"), StringComparison.OrdinalIgnoreCase)) return 3;
        var staged = Path.Combine(root, ".updates", "stage-" + Guid.NewGuid().ToString("N"));
        var phase = "validate incoming package";
        try
        {
            FolderPackage.RejectLinks(root);
            await FolderPackage.ExtractAsync(candidate, staged, hash, default);
            var incoming = await FolderPackage.ValidateAsync(staged, default);
            phase = "wait for application process exit";
            try
            {
                using var parentProcess = Process.GetProcessById(parent);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                await parentProcess.WaitForExitAsync(deadline.Token);
            }
            catch (ArgumentException) { }
            // Never read or attempt exclusive access to the running parent's App.
            phase = "validate previous application after process exit";
            var current = await FolderPackage.ValidateAsync(application, default);
            if (Version.Parse(incoming.Version) <= Version.Parse(current.Version)) throw new InvalidDataException("גרסת מבצר נקי אינה חדשה יותר.");
            phase = "release application files and replace App";
            await FolderPackage.ReplaceAsync(root, staged, async executable =>
            {
                var acknowledgement = Path.Combine(root, ".updates", "started-" + Guid.NewGuid().ToString("N"));
                var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = root };
                start.ArgumentList.Add("--update-ack");
                start.ArgumentList.Add(acknowledgement);
                using var app = Process.Start(start) ?? throw new IOException("לא ניתן לפתוח את הגרסה החדשה.");
                try
                {
                    // The first start of new files can be slow while they are being scanned.
                    for (var n = 0; n < 450; n++)
                    {
                        if (File.Exists(acknowledgement))
                        {
                            // The new version is up. A marker that is still held must not undo the update.
                            try { File.Delete(acknowledgement); }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
                            return;
                        }
                        if (app.HasExited) break;
                        await Task.Delay(200);
                    }
                    throw new IOException("הגרסה החדשה לא אישרה טעינת ממשק. הגיבוי משוחזר.");
                }
                catch
                {
                    if (!app.HasExited) { app.Kill(); await app.WaitForExitAsync(); }
                    throw;
                }
            }, default, TimeSpan.FromSeconds(10));
            phase = "clean completed update";
            File.Delete(candidate);
            File.Delete(Path.Combine(root, ".updates", "update-error.log"));
            return 0;
        }
        catch (Exception ex)
        {
            try
            {
                new ActivityLog(new PortableEnvironment(root)).Write($"עדכון מבצר נקי נכשל בשלב: {phase}", ex);
                Directory.CreateDirectory(Path.Combine(root, ".updates"));
                File.WriteAllText(Path.Combine(root, ".updates", "update-error.log"), ActivityLog.Scrub($"Phase: {phase}\nApp: {application}\nParent PID: {parent}\n{ex}"));
                if (File.Exists(target))
                { using var restored = Process.Start(new ProcessStartInfo(target) { UseShellExecute = false, WorkingDirectory = root }); }
            }
            catch (Exception restoreError) { Debug.WriteLine(restoreError); }
            return 1;
        }
    }
}

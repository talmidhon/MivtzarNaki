#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Talmidhon.Kit;

/// <summary>עדכון לתוכנה ניידת: עותק עזר מחליף את התיקייה App, ואם הגרסה החדשה לא עולה הוא משחזר את הקודמת.</summary>
public sealed class PortableUpdate(KitApp app, Action<string, Exception>? log = null)
{
    private readonly FolderPackage _package = new(app);
    private string HelpersRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), app.Name, "Updater");

    // Each update leaves a full copy of the program that ran the replacement.
    public void CleanHelpers(string? helpersRoot = null)
    {
        helpersRoot ??= HelpersRoot;
        if (!Directory.Exists(helpersRoot)) return;
        FolderPackage.RejectLinks(helpersRoot);
        foreach (var directory in Directory.GetDirectories(helpersRoot))
        {
            try
            {
                // A helper that is still running holds its EXE; leave its folder whole.
                var executable = Path.Combine(directory, _package.Executable);
                if (File.Exists(executable)) { using var free = new FileStream(executable, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
                Directory.Delete(directory, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
        }
    }

    public void StartReplacement(string candidate, string hash)
    {
        var application = Path.GetDirectoryName(Environment.ProcessPath)!;
        if (Path.GetFileName(application) != "App" || !File.Exists(Path.Combine(application, FolderPackage.ManifestName)))
            throw new KitException("kit.portable.only");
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
        var start = new ProcessStartInfo(Path.Combine(helperDirectory, _package.Executable)) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = helperDirectory };
        foreach (var arg in new[] { "--apply-update", Environment.ProcessId.ToString(), Environment.ProcessPath!, candidate, hash }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new KitException("kit.start.failed");
    }

    public async Task<int> ApplyAsync(string[] args)
    {
        if (args is not ["--apply-update", var parentText, var targetText, var candidateText, var hash] || !int.TryParse(parentText, out var parent) || !Hashing.IsHash(hash)) return 2;
        var target = Path.GetFullPath(targetText);
        var application = Path.GetDirectoryName(target)!;
        var root = Path.GetDirectoryName(application)!;
        var candidate = Path.GetFullPath(candidateText);
        if (Path.GetFileName(application) != "App" || Path.GetFileName(target) != _package.Executable || !candidate.Equals(Path.Combine(root, ".updates", _package.Candidate), StringComparison.OrdinalIgnoreCase)) return 3;
        var staged = Path.Combine(root, ".updates", "stage-" + Guid.NewGuid().ToString("N"));
        var phase = "validate incoming package";
        try
        {
            FolderPackage.RejectLinks(root);
            await _package.ExtractAsync(candidate, staged, hash, default);
            var incoming = await _package.ValidateAsync(staged, default);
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
            var current = await _package.ValidateAsync(application, default);
            if (Versions.Normalize(Version.Parse(incoming.Version)) <= Versions.Normalize(Version.Parse(current.Version))) throw new KitException("kit.package.old");
            phase = "release application files and replace App";
            await _package.ReplaceAsync(root, staged, async executable =>
            {
                var acknowledgement = Path.Combine(root, ".updates", "started-" + Guid.NewGuid().ToString("N"));
                var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = root };
                start.ArgumentList.Add("--update-ack");
                start.ArgumentList.Add(acknowledgement);
                using var app = Process.Start(start) ?? throw new KitException("kit.start.failed");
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
                    throw new KitException("kit.start.failed");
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
                log?.Invoke($"update: {phase}", ex);
                Directory.CreateDirectory(Path.Combine(root, ".updates"));
                File.WriteAllText(Path.Combine(root, ".updates", "update-error.log"), LogFile.Scrub($"Phase: {phase}\nApp: {application}\nParent PID: {parent}\n{ex}"));
                if (File.Exists(target))
                { using var restored = Process.Start(new ProcessStartInfo(target) { UseShellExecute = false, WorkingDirectory = root }); }
            }
            catch (Exception restoreError) { Debug.WriteLine(restoreError); }
            return 1;
        }
    }

    /// <summary>התיקייה שבה נמצאת App, כשהתוכנה רצה מהחבילה הניידת. אחרת null (הרצה בזמן פיתוח).</summary>
    public static string? Root()
    {
        var application = Path.GetDirectoryName(Environment.ProcessPath);
        if (application is null || Path.GetFileName(application) != "App" || !File.Exists(Path.Combine(application, FolderPackage.ManifestName))) return null;
        return Path.GetDirectoryName(application);
    }

    /// <summary>
    /// נקרא כשהחלון עלה: מאשר לעותק העזר שהגרסה החדשה נפתחה, ומנקה ברקע את שאריות ההורדה והעדכון.
    /// מחזיר true כשהעדכון האחרון לא הושלם והגרסה הקודמת שוחזרה. זה נאמר פעם אחת.
    /// </summary>
    public async Task<bool> OpenedAsync(string[] command, string root, CancellationToken token)
    {
        var updates = Path.Combine(root, ".updates");
        try
        {
            var ack = Array.IndexOf(command, "--update-ack");
            if (ack >= 0 && ack + 1 < command.Length)
            {
                var path = Path.GetFullPath(command[ack + 1]);
                if (path.StartsWith(updates + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && Path.GetFileName(path).StartsWith("started-"))
                {
                    // מופיע שלם ולא נעול, כדי שעותק העזר לא יפגוש קובץ חצי כתוב
                    await File.WriteAllTextAsync(path + ".tmp", "UI loaded", token);
                    File.Move(path + ".tmp", path, true);
                }
            }
            var error = Path.Combine(updates, "update-error.log");
            var failed = File.Exists(error);
            if (failed) File.Move(error, Path.ChangeExtension(error, ".previous.log"), true);
            _ = Task.Run(() => CleanAsync(command, root, ack >= 0, failed, token), CancellationToken.None);
            return failed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log?.Invoke("update files", ex); return false; }
    }

    private async Task CleanAsync(string[] command, string root, bool afterUpdate, bool failed, CancellationToken token)
    {
        try
        {
            var download = Array.IndexOf(command, "--delete-download");
            if (download >= 0 && download + 2 < command.Length && int.TryParse(command[download + 2], out var extractor))
                await DownloadFile.RemoveAsync(command[download + 1], root, extractor, token);
            if (failed) return;
            // מיד אחרי עדכון עותק העזר עוד צריך את הגרסה הקודמת
            if (afterUpdate) await Task.Delay(TimeSpan.FromSeconds(15), token);
            _package.CleanUpdates(root);
            CleanHelpers();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log?.Invoke("update cleanup", ex); }
    }

    /// <summary>מוריד, בודק את החבילה כולה ומתחיל את ההחלפה. אחרי הקריאה התוכנה נסגרת.</summary>
    public async Task UpdateAsync(UpdateService service, string root, IProgress<double>? progress, CancellationToken token)
    {
        var updates = Path.Combine(root, ".updates");
        Directory.CreateDirectory(updates);
        var path = Path.Combine(updates, _package.Candidate);
        var release = await service.DownloadAsync(path, progress, token);
        var trial = Path.Combine(updates, "verified-" + Guid.NewGuid().ToString("N"));
        try
        {
            await _package.ExtractAsync(path, trial, release.Sha256!, token);
            var manifest = await _package.ValidateAsync(trial, token);
            if (!Versions.TryParse(release.Version, out var offered) || Versions.Normalize(Version.Parse(manifest.Version)) != offered) throw new KitException("kit.package.invalid");
            token.ThrowIfCancellationRequested();
            StartReplacement(path, release.Sha256!);
        }
        finally
        {
            try { if (Directory.Exists(trial)) { FolderPackage.RejectLinks(trial); Directory.Delete(trial, true); } }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
        }
    }
}

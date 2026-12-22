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

/// <summary>חבילה של תוכנה ניידת: קובץ שנפתח לתיקייה, עם רשימת קבצים ו-hash לכל אחד.</summary>
public sealed class FolderPackage(KitApp app)
{
    public const string ManifestName = "portable.manifest.json";
    public string Executable => app.Name + ".exe";
    public string Candidate => app.Name + ".next.exe";
    private static string SafePath(string root, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains('\\') || name.Contains(':') || name.StartsWith('/') ||
            name.Split('/').Any(s => s is "" or "." or ".." || s.EndsWith('.') || s.EndsWith(' ') ||
                s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) throw new KitException("kit.package.unsafe");
        var path = Path.GetFullPath(Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new KitException("kit.package.unsafe");
        return path;
    }
    public static void RejectLinks(string root)
    {
        for (var directory = new DirectoryInfo(root); directory is not null; directory = directory.Parent)
            if (directory.Exists && directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new KitException("kit.package.link");
        if (!Directory.Exists(root)) return;
        foreach (var entry in new DirectoryInfo(root).EnumerateFileSystemInfos())
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new KitException("kit.package.link");
            if (entry is DirectoryInfo child) RejectLinks(child.FullName);
        }
    }
    public async Task<FolderManifest> ValidateAsync(string directory, CancellationToken token)
    {
        RejectLinks(directory);
        var manifestPath = Path.Combine(directory, ManifestName);
        if (new FileInfo(manifestPath).Length > 1024 * 1024) throw new KitException("kit.package.invalid");
        var manifest = JsonSerializer.Deserialize(await File.ReadAllTextAsync(manifestPath, token), KitJson.Default.FolderManifest) ?? throw new KitException("kit.package.invalid");
        if (!Version.TryParse(manifest.Version, out _) || manifest.Files.Count is < 3 or > 5000 ||
            !manifest.Files.ContainsKey(Executable) || !manifest.Files.ContainsKey(app.Name + ".dll") ||
            !manifest.Files.ContainsKey(app.Name + ".runtimeconfig.json")) throw new KitException("kit.package.invalid");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, hash) in manifest.Files)
        {
            var path = SafePath(directory, name);
            if (!names.Add(name) || !Hashing.IsHash(hash) || name.Equals(ManifestName, StringComparison.OrdinalIgnoreCase)) throw new KitException("kit.package.invalid");
            if (!string.Equals(await Hashing.HashAsync(path, token), hash, StringComparison.OrdinalIgnoreCase)) throw new KitException("kit.package.invalid");
        }
        var actual = Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(directory, p).Replace('\\', '/')).Where(p => p != ManifestName);
        if (!names.SetEquals(actual)) throw new KitException("kit.package.invalid");
        return manifest;
    }
    // The delivery is a self-extracting EXE holding <Name>/App only. It runs only after its hash matches.
    public async Task ExtractAsync(string package, string destination, string hash, CancellationToken token)
    {
        if (Directory.Exists(destination)) throw new KitException("kit.package.extract");
        RejectLinks(Path.GetDirectoryName(destination)!);
        var unpack = destination + ".unpack";
        // Held open until extraction ends, so the file that runs is the file that was verified.
        await using var input = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read);
        var actualHash = Convert.ToHexString(await SHA256.HashDataAsync(input, token));
        if (!actualHash.Equals(hash, StringComparison.OrdinalIgnoreCase)) throw new KitException("kit.file.hash");
        try
        {
            Directory.CreateDirectory(unpack);
            var start = new ProcessStartInfo(package) { UseShellExecute = false, WorkingDirectory = unpack };
            start.ArgumentList.Add("-o" + unpack);
            start.ArgumentList.Add("-y");
            using var process = Process.Start(start) ?? throw new KitException("kit.package.extract");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromMinutes(5));
            try { await process.WaitForExitAsync(deadline.Token); }
            catch (OperationCanceledException) { process.Kill(); await process.WaitForExitAsync(CancellationToken.None); throw; }
            if (process.ExitCode != 0) throw new KitException("kit.package.extract");
            var application = Path.Combine(unpack, app.Name, "App");
            if (!Directory.Exists(application)) throw new KitException("kit.package.invalid");
            RejectLinks(application);
            await ValidateAsync(application, token);
            Directory.Move(application, destination);
        }
        finally
        {
            try { if (Directory.Exists(unpack)) { RejectLinks(unpack); Directory.Delete(unpack, true); } }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
        }
    }

    private static async Task MoveWhenFreeAsync(string source, string destination)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { Directory.Move(source, destination); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 75) { await Task.Delay(200); }
        }
    }

    // Leftovers of a finished update. Called only when the installed program started normally.
    public void CleanUpdates(string root)
    {
        var updates = Path.Combine(root, ".updates");
        if (!Directory.Exists(updates)) return;
        RejectLinks(updates);
        foreach (var directory in Directory.GetDirectories(updates))
            if (Path.GetFileName(directory).Split('-')[0] is "previous" or "stage" or "verified") Directory.Delete(directory, true);
        foreach (var file in Directory.GetFiles(updates))
            if (Path.GetFileName(file) == Candidate || Path.GetFileName(file).StartsWith("started-")) File.Delete(file);
    }

    // Only application directories participate. Data, OfflinePayloads and other root files are untouched.
    public async Task ReplaceAsync(string root, string staged, Func<string, Task> verifyLaunch, CancellationToken token, TimeSpan? lockBudget = null)
    {
        RejectLinks(root);
        await ValidateAsync(staged, token);
        var current = Path.Combine(root, "App");
        var backup = Path.Combine(root, ".updates", "previous-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        // Detect locked files before moving anything; no forced termination of another app instance.
        var wait = Stopwatch.StartNew();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                foreach (var file in Directory.GetFiles(current, "*", SearchOption.AllDirectories))
                {
                    try { using var check = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
                    catch (IOException ex) { throw new IOException($"Cannot release application file: {file}. {ex.Message}", ex.HResult); }
                }
                token.ThrowIfCancellationRequested();
                Directory.Move(current, backup);
                break;
            }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33 && wait.Elapsed < (lockBudget ?? TimeSpan.Zero))
            {
                var remaining = (lockBudget ?? TimeSpan.Zero) - wait.Elapsed;
                if (remaining > TimeSpan.Zero) await Task.Delay(remaining < TimeSpan.FromMilliseconds(200) ? remaining : TimeSpan.FromMilliseconds(200), token);
            }
        }
        try
        {
            Directory.Move(staged, current);
            await verifyLaunch(Path.Combine(current, Executable));
        }
        catch (Exception failure)
        {
            // A just-closed process can hold the folder for a moment.
            try
            {
                if (Directory.Exists(current)) await MoveWhenFreeAsync(current, staged);
                await MoveWhenFreeAsync(backup, current);
            }
            // A failed restore must not hide why the update failed.
            catch (Exception restore) { throw new AggregateException(failure, restore); }
            throw;
        }
    }
}

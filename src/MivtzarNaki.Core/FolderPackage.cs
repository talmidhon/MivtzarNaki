using System.Text.Json;

namespace MivtzarNaki.Core;

public sealed record FolderManifest(string Version, Dictionary<string, string> Files);

public static class FolderPackage
{
    public const string ManifestName = "portable.manifest.json";
    private static string SafePath(string root, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains('\\') || name.Contains(':') || name.StartsWith('/') ||
            name.Split('/').Any(s => s is "" or "." or ".." || s.EndsWith('.') || s.EndsWith(' ') ||
                s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) throw new InvalidDataException("נתיב לא בטוח בחבילת התוכנה.");
        var path = Path.GetFullPath(Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("נתיב מחוץ לתיקיית התוכנה.");
        return path;
    }
    public static void RejectLinks(string root)
    {
        for (var directory = new DirectoryInfo(root); directory is not null; directory = directory.Parent)
            if (directory.Exists && directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("אין לעדכן דרך קישור תיקייה.");
        if (!Directory.Exists(root)) return;
        foreach (var entry in new DirectoryInfo(root).EnumerateFileSystemInfos())
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("קישור אינו מותר בחבילת התוכנה.");
            if (entry is DirectoryInfo child) RejectLinks(child.FullName);
        }
    }
    public static async Task<FolderManifest> ValidateAsync(string directory, CancellationToken token)
    {
        RejectLinks(directory);
        var manifestPath = Path.Combine(directory, ManifestName);
        if (new FileInfo(manifestPath).Length > 1024 * 1024) throw new InvalidDataException("מניפסט גדול מדי.");
        var manifest = JsonSerializer.Deserialize(await File.ReadAllTextAsync(manifestPath, token), JsonModels.Default.FolderManifest) ?? throw new InvalidDataException("חסר מניפסט.");
        if (!Version.TryParse(manifest.Version, out _) || manifest.Files.Count is < 3 or > 5000 ||
            !manifest.Files.ContainsKey("MivtzarNaki.exe") || !manifest.Files.ContainsKey("MivtzarNaki.dll") ||
            !manifest.Files.ContainsKey("MivtzarNaki.runtimeconfig.json")) throw new InvalidDataException("חבילת התוכנה אינה שלמה.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, hash) in manifest.Files)
        {
            var path = SafePath(directory, name);
            if (!names.Add(name) || !PayloadStore.IsHash(hash) || name.Equals(ManifestName, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("מניפסט לא תקין.");
            if (!string.Equals(await PayloadStore.HashAsync(path, token), hash, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("חבילת התוכנה חלקית או פגומה.");
        }
        var actual = Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(directory, p).Replace('\\', '/')).Where(p => p != ManifestName);
        if (!names.SetEquals(actual)) throw new InvalidDataException("קבצים לא צפויים בחבילת התוכנה.");
        return manifest;
    }
    // The delivery is a self-extracting EXE holding MivtzarNaki/App only. It runs only after its hash matches.
    public static async Task ExtractAsync(string package, string destination, string hash, CancellationToken token)
    {
        if (Directory.Exists(destination)) throw new IOException("תיקיית ההכנה כבר קיימת.");
        RejectLinks(Path.GetDirectoryName(destination)!);
        var unpack = destination + ".unpack";
        // Held open until extraction ends, so the file that runs is the file that was verified.
        await using var input = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read);
        var actualHash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(input, token));
        if (!actualHash.Equals(hash, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("אימות חבילת התוכנה נכשל.");
        try
        {
            Directory.CreateDirectory(unpack);
            var start = new System.Diagnostics.ProcessStartInfo(package) { UseShellExecute = false, WorkingDirectory = unpack };
            start.ArgumentList.Add("-o" + unpack);
            start.ArgumentList.Add("-y");
            using var process = System.Diagnostics.Process.Start(start) ?? throw new IOException("לא ניתן לחלץ את עדכון התוכנה.");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromMinutes(5));
            try { await process.WaitForExitAsync(deadline.Token); }
            catch (OperationCanceledException) { process.Kill(); await process.WaitForExitAsync(CancellationToken.None); throw; }
            if (process.ExitCode != 0) throw new IOException("חילוץ עדכון התוכנה נכשל.");
            var application = Path.Combine(unpack, "MivtzarNaki", "App");
            if (!Directory.Exists(application)) throw new InvalidDataException("מבנה חבילת התוכנה אינו תקין.");
            RejectLinks(application);
            await ValidateAsync(application, token);
            Directory.Move(application, destination);
        }
        finally
        {
            try { if (Directory.Exists(unpack)) { RejectLinks(unpack); Directory.Delete(unpack, true); } }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Debug.WriteLine(ex); }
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
    public static void CleanUpdates(string root)
    {
        var updates = Path.Combine(root, ".updates");
        if (!Directory.Exists(updates)) return;
        RejectLinks(updates);
        foreach (var directory in Directory.GetDirectories(updates))
            if (Path.GetFileName(directory).Split('-')[0] is "previous" or "stage" or "verified") Directory.Delete(directory, true);
        foreach (var file in Directory.GetFiles(updates))
            if (Path.GetFileName(file) is "MivtzarNaki.next.exe" or "MivtzarNaki.next.zip" || Path.GetFileName(file).StartsWith("started-")) File.Delete(file);
    }

    // Only application directories participate. Data, OfflinePayloads and other root files are untouched.
    public static async Task ReplaceAsync(string root, string staged, Func<string, Task> verifyLaunch, CancellationToken token, TimeSpan? lockBudget = null)
    {
        RejectLinks(root);
        await ValidateAsync(staged, token);
        var current = Path.Combine(root, "App");
        var backup = Path.Combine(root, ".updates", "previous-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        // Detect locked files before moving anything; no forced termination of another app instance.
        var wait = System.Diagnostics.Stopwatch.StartNew();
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
            await verifyLaunch(Path.Combine(current, "MivtzarNaki.exe"));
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

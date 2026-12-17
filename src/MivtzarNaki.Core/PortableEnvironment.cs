using System.Text;
using System.Text.Json;

namespace MivtzarNaki.Core;

public sealed class PortableEnvironment
{
    public string Root { get; }
    public string Payloads => Path.Combine(Root, "OfflinePayloads");
    public string Data { get; }
    public string SettingsPath => Path.Combine(Data, "settings.json");
    public bool UsingLocalFallback => !Data.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    public PortableEnvironment(string? root = null)
    {
        Root = Path.GetFullPath(root ?? Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory);
        if (root is null && Path.GetFileName(Root).Equals("App", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(Root, FolderPackage.ManifestName))) Root = Path.GetDirectoryName(Root)!;
        Data = Path.Combine(Root, "Data");
        try { EnsureWritable(Data); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MivtzarNaki");
            EnsureWritable(Data);
        }
    }

    public static void EnsureWritable(string directory)
    {
        Directory.CreateDirectory(directory);
        using var probe = new FileStream(Path.Combine(directory, $".probe-{Guid.NewGuid():N}"), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
    }

    public AppSettings LoadSettings()
    {
        try { return File.Exists(SettingsPath) ? JsonSerializer.Deserialize(File.ReadAllText(SettingsPath), JsonModels.Default.AppSettings) ?? new() : new(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }
    public void SaveSettings(AppSettings settings)
    {
        var temp = SettingsPath + ".new";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, JsonModels.Default.AppSettings));
        File.Move(temp, SettingsPath, true);
    }
}

public sealed class ActivityLog(PortableEnvironment environment)
{
    // Logs are sent to the developer: the Windows account name in paths is not theirs to see.
    public static string Scrub(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, @"(?<=[\\/]Users[\\/])[^\\/\r\n""'|:]+", "<user>",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    /// <summary>Failures that are routine on a bad network: one line says it all, no stack trace.</summary>
    public static bool IsNoConnection(Exception error)
    {
        for (var e = error; e is not null; e = e.InnerException)
            if (e is BlockedByFilterException or WebPageInsteadOfFileException) return true;
            else if (e is System.Net.Sockets.SocketException s && s.SocketErrorCode is
                System.Net.Sockets.SocketError.HostNotFound or System.Net.Sockets.SocketError.TryAgain
                or System.Net.Sockets.SocketError.NoData or System.Net.Sockets.SocketError.NetworkUnreachable
                or System.Net.Sockets.SocketError.NetworkDown or System.Net.Sockets.SocketError.HostUnreachable)
                return true;
        return false;
    }
    private readonly object _gate = new();
    private bool _introduced;
    public event Action<string>? Added;
    public void Write(string message, Exception? error = null)
    {
        if (message.Length > 2000) message = message[..2000];
        var line = $"[{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)}] {message}";
        lock (_gate)
        {
            try
            {
                var path = Path.Combine(environment.Data, "diagnostic.log");
                if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024) File.Move(path, path + ".previous", true);
                // The whole exception: a report from another computer is all we get.
                // Except an ordinary missing connection: one line says it all.
                var detail = error?.ToString();
                if (error is not null && IsNoConnection(error)) { line += " — " + error.Message.ReplaceLineEndings(" "); detail = null; }
                if (detail?.Length > 8000) detail = detail[..8000];
                var intro = _introduced ? "" : $"--- מבצר נקי {typeof(ActivityLog).Assembly.GetName().Version?.ToString(3)} | {System.Runtime.InteropServices.RuntimeInformation.OSDescription} {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture} | {environment.Root}\n";
                File.AppendAllText(path, Scrub(intro + line + (detail is null ? "" : "\n" + detail) + "\n"), Encoding.UTF8);
                _introduced = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Debug.WriteLine(ex); }
        }
        Added?.Invoke(line);
    }
}

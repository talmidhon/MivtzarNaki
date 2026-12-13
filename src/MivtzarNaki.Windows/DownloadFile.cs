using System.Diagnostics;

namespace MivtzarNaki.Windows;

/// <summary>Removes the downloaded file after it extracted the program.</summary>
public static class DownloadFile
{
    public static async Task RemoveAsync(string path, string root, int extractor, CancellationToken token)
    {
        path = Path.GetFullPath(path);
        // Only an EXE of ours lying beside the program folder; anything else stays.
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path) ||
            !string.Equals(Path.GetDirectoryName(path), Path.GetDirectoryName(Path.GetFullPath(root)), StringComparison.OrdinalIgnoreCase) ||
            FileVersionInfo.GetVersionInfo(path).ProductName != "מבצר נקי") return;
        try
        {
            using var process = Process.GetProcessById(extractor);
            await process.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(60), token);
        }
        catch (ArgumentException) { }
        catch (TimeoutException) { return; }
        File.Delete(path);
    }
}

#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Talmidhon.Kit;

/// <summary>מוחק את הקובץ שהורד, אחרי שהוא חילץ את התוכנה.</summary>
public static class DownloadFile
{
    public static async Task RemoveAsync(string path, string root, int extractor, CancellationToken token)
    {
        path = Path.GetFullPath(path);
        // רק קובץ שלנו שנמצא ליד תיקיית התוכנה. כל דבר אחר נשאר.
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path) ||
            !string.Equals(Path.GetDirectoryName(path), Path.GetDirectoryName(Path.GetFullPath(root)), StringComparison.OrdinalIgnoreCase) ||
            // השם שבתוך הקובץ עצמו, לא טקסט של הממשק
            FileVersionInfo.GetVersionInfo(path).ProductName != FileVersionInfo.GetVersionInfo(Environment.ProcessPath!).ProductName) return;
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

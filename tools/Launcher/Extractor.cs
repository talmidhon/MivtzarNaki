// The download file: one double click extracts next to itself into "מבצר נקי", opens the program
// and hands it this file to remove. No questions.
// The update passes its own "-o<folder> -y" arguments, which go through unchanged.
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

[assembly: AssemblyTitle("מבצר נקי")]
[assembly: AssemblyProduct("מבצר נקי")]
[assembly: AssemblyCompany("talmidhon")]
[assembly: AssemblyCopyright("talmidhon")]

static class Extractor
{
    [STAThread]
    static int Main(string[] args)
    {
        var folder = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        var target = Path.Combine(folder, "מבצר נקי");
        // Never write over an installed copy by accident.
        if (args.Length == 0 && Directory.Exists(target))
        {
            Tell("התיקייה מבצר נקי כבר קיימת כאן.");
            return 1;
        }
        var work = Path.Combine(Path.GetTempPath(), "mivtzar-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        // Unpacked beside the target first, so a half extracted folder never takes its name.
        var staging = Path.Combine(folder, ".mivtzar-" + Guid.NewGuid().ToString("N"));
        try
        {
            var payload = Path.Combine(work, "payload.exe");
            using (var input = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload"))
            using (var output = File.Create(payload))
                input.CopyTo(output);
            var forward = args.Length > 0
                ? string.Join(" ", Array.ConvertAll(args, a => "\"" + a + "\""))
                : "\"-o" + staging + "\" -y";
            using (var process = Process.Start(new ProcessStartInfo(payload, forward) { UseShellExecute = false }))
            {
                process.WaitForExit();
                if (args.Length > 0 || process.ExitCode != 0) return process.ExitCode;
            }
            // The archive keeps its inner name: installed copies look for it when they update.
            Move(Path.Combine(staging, "MivtzarNaki"), target);
            var self = Assembly.GetExecutingAssembly().Location;
            var app = Path.Combine(target, "App", "MivtzarNaki.exe");
            Process.Start(new ProcessStartInfo(app, "--delete-download \"" + self + "\" " + Process.GetCurrentProcess().Id) { UseShellExecute = false, WorkingDirectory = target });
            return 0;
        }
        catch (Exception)
        {
            if (args.Length == 0) Tell("החילוץ נכשל. בדוק שיש מקום פנוי ונסה שוב.");
            return 1;
        }
        finally
        {
            Remove(staging);
            Remove(work);
        }
    }

    // A virus scanner can hold new files for a moment.
    static void Move(string source, string destination)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { Directory.Move(source, destination); return; }
            catch (IOException) { if (attempt == 75) throw; }
            catch (UnauthorizedAccessException) { if (attempt == 75) throw; }
            System.Threading.Thread.Sleep(200);
        }
    }

    static void Remove(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static void Tell(string message)
    {
        MessageBox.Show(message, "מבצר נקי", MessageBoxButtons.OK, MessageBoxIcon.Information,
            MessageBoxDefaultButton.Button1, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
    }
}

// The one file a user clicks. It only starts the program in App\.
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

[assembly: AssemblyTitle("מבצר נקי")]
[assembly: AssemblyProduct("מבצר נקי")]
[assembly: AssemblyCompany("talmidhon")]
[assembly: AssemblyCopyright("talmidhon")]

static class Launcher
{
    [STAThread]
    static void Main()
    {
        var folder = AppDomain.CurrentDomain.BaseDirectory;
        var app = Path.Combine(folder, "App", "MivtzarNaki.exe");
        if (!File.Exists(app))
        {
            MessageBox.Show("חסרים קבצים. העתק את כל תיקיית MivtzarNaki.", "מבצר נקי", MessageBoxButtons.OK, MessageBoxIcon.Error,
                MessageBoxDefaultButton.Button1, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            return;
        }
        Process.Start(new ProcessStartInfo(app) { UseShellExecute = false, WorkingDirectory = folder });
    }
}

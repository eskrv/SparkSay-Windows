using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SparkSay.Launcher;

// Starts SparkSay from the folder it lies in.
// In a downloaded copy: runs app\SparkSay.exe.
// In the source folder (app\SparkSay.Windows.csproj beside it): builds the current
// code first and runs that build, so the file always opens what the code says now.
internal static class Program
{
    private const string BuildPath = @"app\bin\Debug\net10.0-windows\win-x64\SparkSay.exe";

    [STAThread]
    private static int Main(string[] args)
    {
        var folder = AppDomain.CurrentDomain.BaseDirectory;
        var project = Path.Combine(folder, @"app\SparkSay.Windows.csproj");
        string application;
        if (File.Exists(project))
        {
            application = Path.Combine(folder, BuildPath);
            // At sign-in the last build starts at once; a build is for an explicit start.
            bool quick = args.Contains("--background") && File.Exists(application);
            if (!quick && !BuildCurrentCode(folder, project))
                return 1;
        }
        else
            application = Path.Combine(folder, "app", "SparkSay.exe");

        if (!File.Exists(application))
        {
            MessageBox.Show("Не найдена папка app рядом с SparkSay.exe.\n\nРаспакуйте архив целиком и запустите SparkSay.exe из распакованной папки.",
                "SparkSay", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }
        var start = new ProcessStartInfo(application, string.Join(" ", args.Select(Quote)))
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(application)!
        };
        using var process = Process.Start(start)!;
        // A check run by the updater needs the application's own result.
        if (args.Contains("--self-test"))
        {
            process.WaitForExit();
            return process.ExitCode;
        }
        return 0;
    }

    // A running copy holds its files, and a new start would only bring that copy forward:
    // it is closed first, with the user's consent.
    private static bool BuildCurrentCode(string folder, string project)
    {
        var running = Process.GetProcessesByName("SparkSay").Where(p => p.Id != Process.GetCurrentProcess().Id).ToList();
        if (running.Count > 0)
        {
            var answer = MessageBox.Show("SparkSay уже запущен. Закрыть его и запустить текущий код?", "SparkSay",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
            if (answer != DialogResult.OK)
                return false;
            foreach (var p in running)
            {
                try
                {
                    p.Kill();
                    p.WaitForExit(5000);
                }
                catch (Exception) { }
            }
        }

        var output = new StringBuilder();
        int exit = -1;
        using (var window = new Form
        {
            Text = "SparkSay",
            FormBorderStyle = FormBorderStyle.FixedToolWindow,
            StartPosition = FormStartPosition.CenterScreen,
            ClientSize = new Size(340, 74),
            ControlBox = false,
            ShowInTaskbar = true,
            TopMost = true
        })
        {
            window.Controls.Add(new Label { Text = "Собираю текущий код…", AutoSize = true, Location = new Point(16, 14) });
            window.Controls.Add(new ProgressBar { Style = ProgressBarStyle.Marquee,
                Location = new Point(16, 40),
                Size = new Size(308, 16) });
            window.Shown += async (_, _) =>
            {
                exit = await Task.Run(() =>
                {
                    var build = new ProcessStartInfo("dotnet", $"build {Quote(project)} -c Debug -nologo -v q")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WorkingDirectory = folder,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                    try
                    {
                        using var p = Process.Start(build)!;
                        p.OutputDataReceived += (_, e) =>
                        {
                            if (e.Data != null)
                                lock (output)
                                    output.AppendLine(e.Data);
                        };
                        p.ErrorDataReceived += (_, e) =>
                        {
                            if (e.Data != null)
                                lock (output)
                                    output.AppendLine(e.Data);
                        };
                        p.BeginOutputReadLine();
                        p.BeginErrorReadLine();
                        p.WaitForExit();
                        return p.ExitCode;
                    }
                    catch (Exception ex)
                    {
                        lock (output)
                            output.AppendLine(ex.Message);
                        return -1;
                    }
                });
                window.Close();
            };
            Application.Run(window);
        }
        if (exit == 0)
            return true;
        var errors = output.ToString().Split('\n').Where(l => l.Contains("error")).Select(l => l.Trim()).Distinct().Take(6).ToList();
        MessageBox.Show("Код не собрался, поэтому SparkSay не запущен.\n\n" + (errors.Count > 0
            ? string.Join("\n", errors)
            : output.ToString().Trim()),
            "SparkSay", MessageBoxButtons.OK, MessageBoxIcon.Error);
        return false;
    }

    // Windows command-line quoting, so every argument arrives unchanged.
    private static string Quote(string argument)
    {
        if (argument.Length > 0 && argument.IndexOfAny(new[] { ' ', '\t', '"' }) < 0)
            return argument;
        var quoted = new StringBuilder("\"");
        int slashes = 0;
        foreach (char c in argument)
        {
            if (c == '\\')
            {
                slashes++;
                continue;
            }
            quoted.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
            slashes = 0;
            quoted.Append(c);
        }
        quoted.Append('\\', slashes * 2).Append('"');
        return quoted.ToString();
    }
}

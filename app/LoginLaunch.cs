using Microsoft.Win32;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Xml.Linq;

namespace SparkSay;

// Starting SparkSay when the user signs in.
// Windows starts the programs listed under the Run key one after another and waits up to
// 30 s for each, so with a few such programs SparkSay came minutes after sign-in. A Task
// Scheduler task with a sign-in trigger for the user's own account starts at once and
// needs no administrator rights. The Run entry is used only where the task cannot be
// registered (Task Scheduler disabled by policy and the like).
internal sealed class LoginLaunch(string taskName, string runKey, string approvedKey)
{
    private const string ValueName = "SparkSay";
    private const int CreateOrUpdate = 6, InteractiveToken = 3;
    // The start-up check runs in the background while the settings page may turn this off.
    private static readonly object Gate = new();
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    private static string Sid => WindowsIdentity.GetCurrent().User?.Value
        ?? throw new InvalidOperationException("Не удалось определить учётную запись Windows.");
    // One task per account: on a shared computer each person has their own.
    internal static LoginLaunch Current => new("SparkSay " + Sid,
        @"Software\Microsoft\Windows\CurrentVersion\Run",
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run");

    internal string TaskName => taskName;
    internal sealed record Registered(string Command, string Arguments, bool Enabled, string Xml);

    // After an explicit change in settings: null turns starting at sign-in off.
    internal void Set(string? executable)
    {
        lock (Gate)
            SetCore(executable);
    }
    private void SetCore(string? executable)
    {
        if (executable == null)
        {
            DeleteTask();
            DeleteRunEntry();
            return;
        }
        if (Register(executable, enabled: true))
            DeleteRunEntry();
        else
            WriteRunEntry(executable);
    }

    // At start, while the setting is on. After an update SparkSay runs from a new version
    // folder and older folders are removed: a task or entry left pointing at a removed or
    // older copy is moved to the running one. An entry made by an earlier version becomes
    // a task. Nothing missing is recreated: the user may have removed it, and an entry
    // turned off in Task Manager stays as it is.
    internal void Refresh(string executable, string versionsFolder)
    {
        lock (Gate)
            RefreshCore(executable, versionsFolder);
    }
    private void RefreshCore(string executable, string versionsFolder)
    {
        var task = ReadTask(out bool available);
        var entry = RunEntry();
        if (task != null)
        {
            if (Stale(task.Command, executable, versionsFolder))
                Register(executable, task.Enabled);
            if (entry != null)
                DeleteRunEntry();
            return;
        }
        if (entry == null)
            return;
        var target = Target(entry);
        bool stale = Stale(target, executable, versionsFolder);
        if (available && !TurnedOffInTaskManager() && Register(stale ? executable : target, enabled: true))
            DeleteRunEntry();
        else if (stale)
            WriteRunEntry(executable);
    }

    internal Registered? ReadTask() => ReadTask(out _);
    private Registered? ReadTask(out bool available)
    {
        available = false;
        if (Folder() is not { } folder)
            return null;
        available = true;
        try
        {
            dynamic task = folder.GetTask(taskName);
            string xml = task.Xml;
            var exec = XDocument.Parse(xml).Descendants(Ns + "Exec").FirstOrDefault();
            return new Registered(exec?.Element(Ns + "Command")?.Value ?? "", exec?.Element(Ns + "Arguments")?.Value ?? "",
                (bool)task.Enabled, xml);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or FileNotFoundException or DirectoryNotFoundException or System.Xml.XmlException)
        {
            return null;
        }
    }

    internal void DeleteTask()
    {
        try
        {
            Folder()?.DeleteTask(taskName, 0);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or FileNotFoundException) { }
    }

    internal string? RunEntry()
    {
        using var run = Registry.CurrentUser.OpenSubKey(runKey);
        return run?.GetValue(ValueName) as string;
    }

    internal static string Command(string executable) => "\"" + executable + "\" --background";

    private bool Register(string executable, bool enabled)
    {
        if (Folder() is not { } folder)
            return false;
        try
        {
            folder.RegisterTask(taskName, Definition(executable, enabled), CreateOrUpdate, null, null, InteractiveToken, null);
            return true;
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or ArgumentException or FileNotFoundException or DirectoryNotFoundException) { }
        return false;
    }

    // Normal priority (the default 7 would give SparkSay, and everything it starts, below
    // normal CPU and disk priority), no time limit (the default stops the task after
    // 3 days) and no dependence on mains power (the default skips laptops on battery).
    private string Definition(string executable, bool enabled)
    {
        var sid = Sid;
        var task = new XElement(Ns + "Task", new XAttribute("version", "1.2"),
            new XElement(Ns + "RegistrationInfo",
                new XElement(Ns + "Description", "Запускает SparkSay при входе в Windows. Включается и выключается в настройках SparkSay: «Запуск при входе».")),
            new XElement(Ns + "Triggers",
                new XElement(Ns + "LogonTrigger",
                    new XElement(Ns + "Enabled", "true"),
                    new XElement(Ns + "UserId", sid))),
            new XElement(Ns + "Principals",
                new XElement(Ns + "Principal", new XAttribute("id", "Author"),
                    new XElement(Ns + "UserId", sid),
                    new XElement(Ns + "LogonType", "InteractiveToken"),
                    new XElement(Ns + "RunLevel", "LeastPrivilege"))),
            new XElement(Ns + "Settings",
                new XElement(Ns + "MultipleInstancesPolicy", "IgnoreNew"),
                new XElement(Ns + "DisallowStartIfOnBatteries", "false"),
                new XElement(Ns + "StopIfGoingOnBatteries", "false"),
                new XElement(Ns + "StartWhenAvailable", "false"),
                new XElement(Ns + "Enabled", enabled ? "true" : "false"),
                new XElement(Ns + "ExecutionTimeLimit", "PT0S"),
                new XElement(Ns + "Priority", "4")),
            new XElement(Ns + "Actions", new XAttribute("Context", "Author"),
                new XElement(Ns + "Exec",
                    new XElement(Ns + "Command", executable),
                    new XElement(Ns + "Arguments", "--background"),
                    new XElement(Ns + "WorkingDirectory", Path.GetDirectoryName(executable) ?? ""))));
        return task.ToString();
    }

    private static dynamic? Folder()
    {
        try
        {
            if (Type.GetTypeFromProgID("Schedule.Service") is not { } type)
                return null;
            dynamic service = Activator.CreateInstance(type)!;
            service.Connect();
            return service.GetFolder("\\");
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidCastException) { }
        return null;
    }

    private void WriteRunEntry(string executable)
    {
        using var run = Registry.CurrentUser.CreateSubKey(runKey, writable: true);
        run.SetValue(ValueName, Command(executable), RegistryValueKind.String);
    }

    private void DeleteRunEntry()
    {
        using (var run = Registry.CurrentUser.OpenSubKey(runKey, writable: true))
            run?.DeleteValue(ValueName, throwOnMissingValue: false);
        using var approved = Registry.CurrentUser.OpenSubKey(approvedKey, writable: true);
        approved?.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    // Task Manager's Startup page keeps its switch here: an odd first byte means off.
    private bool TurnedOffInTaskManager()
    {
        using var approved = Registry.CurrentUser.OpenSubKey(approvedKey);
        return approved?.GetValue(ValueName) is byte[] { Length: > 0 } state && (state[0] & 1) == 1;
    }

    private static string Target(string entry) =>
        entry.StartsWith('"') && entry.IndexOf('"', 1) is int end and > 1 ? entry[1..end] : entry;

    // A removed copy, or another copy inside the folder of installed versions.
    private static bool Stale(string target, string executable, string versionsFolder)
    {
        if (string.Equals(target, executable, StringComparison.OrdinalIgnoreCase))
            return false;
        try
        {
            var versions = Path.GetFullPath(versionsFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return !File.Exists(target) || Path.GetFullPath(target).StartsWith(versions, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return true;
        }
    }
}

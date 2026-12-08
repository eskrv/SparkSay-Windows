using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Diagnostics;

namespace SparkSay;

internal static class UpdateInstall
{
    internal static Version CurrentVersion
    {
        get
        {
            var v = typeof(UpdateInstall).Assembly.GetName().Version ?? new Version(0, 0, 0);
            return new Version(v.Major, v.Minor, v.Build);
        }
    }
    private static string Root => Path.Combine(ModelFiles.Root, "Versions");
    // The program a person starts: the SparkSay.exe beside the app folder this application
    // runs from (appSparkSay.exe in a download, a build under appin in the source folder).
    // Without that layout, this executable itself.
    internal static string? LaunchPath
    {
        get
        {
            var exe = Environment.ProcessPath;
            if (exe == null)
                return null;
            for (var folder = Path.GetDirectoryName(exe); folder != null; folder = Path.GetDirectoryName(folder))
                if (string.Equals(Path.GetFileName(folder), "app", StringComparison.OrdinalIgnoreCase)
                    && Path.GetDirectoryName(folder) is { } top
                    && File.Exists(Path.Combine(top, "SparkSay.exe")))
                    return Path.Combine(top, "SparkSay.exe");
            return exe;
        }
    }
    private static string Marker => Path.Combine(Root, "current.txt");
    internal static async Task<string> StageAsync(UpdateService service, CheckedUpdate checkedUpdate, string package, CancellationToken token, string? rootOverride = null)
    {
        var verified = service.VerifyManifest(checkedUpdate.ManifestBytes,
            checkedUpdate.Signature,
            DateTimeOffset.UtcNow) ?? throw new InvalidDataException("Нет новой версии.");
        var root = Path.GetFullPath(rootOverride ?? Root);
        Directory.CreateDirectory(root);
        if (File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Некорректная папка обновлений.");
        var final = Path.Combine(root, verified.Version);
        // A folder left by an attempt that never started is replaced. The version is
        // newer than the running one, so it cannot be the executable in use.
        if (File.Exists(final))
            throw new IOException("Некорректная папка версии.");
        if (Directory.Exists(final))
        {
            if (File.GetAttributes(final).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Некорректная папка версии.");
            Directory.Delete(final, true);
        }
        var stage = Path.Combine(root, ".stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            using var source = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (source.Length != verified.PackageSize)
                throw new InvalidDataException("Размер пакета изменился.");
            var hash = await SHA256.HashDataAsync(source, token);
            if (!CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(verified.Sha256)))
                throw new CryptographicException("Подпись содержимого не совпала.");
            source.Position = 0;
            using var zip = new ZipArchive(source, ZipArchiveMode.Read, true);
            const long limit = 1_000_000_000;
            long total = 0;
            if (zip.Entries.Count > 5000)
                throw new InvalidDataException("Слишком много файлов.");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in zip.Entries)
            {
                token.ThrowIfCancellationRequested();
                string name = entry.FullName.Replace('\\', '/');
                if (name.StartsWith('/')
                    || name.Contains(':')
                    || name.Split('/').Any(p => p is "." or "..")
                    || !seen.Add(name.TrimEnd('/'))
                    || ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                    throw new InvalidDataException("Некорректный путь в пакете.");
                string output = Path.GetFullPath(Path.Combine(stage, name));
                if (!output.StartsWith(stage + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Некорректный путь.");
                if (name.EndsWith('/'))
                {
                    Directory.CreateDirectory(output);
                    continue;
                }
                if (entry.Length < 0 || entry.Length > limit - total)
                    throw new InvalidDataException("Размер распаковки превышен.");
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                using var from = entry.Open();
                using var to = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                byte[] buffer = new byte[65536];
                long written = 0;
                int count;
                while ((count = await from.ReadAsync(buffer, token)) != 0)
                {
                    written += count;
                    if (written > entry.Length || written > limit - total)
                        throw new InvalidDataException("Размер файла превышен.");
                    await to.WriteAsync(buffer.AsMemory(0, count), token);
                }
                if (written != entry.Length)
                    throw new InvalidDataException("Пакет неполный.");
                total += written;
            }
            if (!Whole(stage))
                throw new InvalidDataException("В пакете отсутствует приложение.");
            Directory.Move(stage, final);
            return Path.Combine(final, "SparkSay.exe");
        }
        finally
        {
            if (Directory.Exists(stage))
                Directory.Delete(stage, true);
        }
    }
    // A version folder holds the launcher a person starts and, in app, the application it
    // starts. With either missing (removed by an antivirus, say) the version cannot run.
    private static bool Whole(string folder) => new[] { Path.Combine(folder, "SparkSay.exe"), Path.Combine(folder, "app", "SparkSay.exe") }
        .All(file => File.Exists(file) && !File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint));
    // The program to start instead of this copy: the activated version, when it is newer
    // and whole. Otherwise this copy keeps running and offers the update again.
    internal static string? NewerLauncher(string root, Version current)
    {
        var marker = Path.Combine(root, "current.txt");
        if (!File.Exists(marker)
            || !Version.TryParse(File.ReadAllText(marker).Trim(), out var version)
            || version.Revision >= 0
            || version.Build < 0
            || version <= current)
            return null;
        var folder = Path.Combine(root, version.ToString());
        return Whole(folder) ? Path.Combine(folder, "SparkSay.exe") : null;
    }
    internal static bool RedirectToNewer(string[] args)
    {
        if (args.Contains("--wait-old"))
            return false;
        try
        {
            if (NewerLauncher(Root, CurrentVersion) is not { } exe)
                return false;
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            if (args.Contains("--background"))
                start.ArgumentList.Add("--background");
            Process.Start(start);
            return true;
        }
        catch
        {
            return false;
        }
    }
    internal static bool WaitAndActivate(string[] args)
    {
        int i = Array.IndexOf(args, "--wait-old");
        if (i < 0 || i + 1 >= args.Length || !int.TryParse(args[i + 1], out int pid))
            return false;
        var exe = Path.GetFullPath(Environment.ProcessPath ?? "");
        var folder = Path.GetFullPath(Path.Combine(Root, CurrentVersion.ToString()));
        if (!string.Equals(exe, Path.Combine(folder, "SparkSay.exe"), StringComparison.OrdinalIgnoreCase)
            && !string.Equals(exe, Path.Combine(folder, "app", "SparkSay.exe"), StringComparison.OrdinalIgnoreCase))
            return false;
        // If the previous version is still running, do not activate: the single-instance
        // check then hands control back to it, and the staged folder is reused next time.
        try
        {
            using var old = Process.GetProcessById(pid);
            if (!old.WaitForExit(15000))
                return false;
        }
        catch (ArgumentException) { }
        return true;
    }
    internal static void Activate()
    {
        Directory.CreateDirectory(Root);
        var path = Marker + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(path, CurrentVersion.ToString());
        File.Move(path, Marker, true);
    }
    // Remove versions older than the running one and abandoned staging folders.
    // Anything else in the folder is left alone.
    internal static void PruneOldVersions(string? rootOverride = null, Version? current = null)
    {
        var root = Path.GetFullPath(rootOverride ?? Root);
        current ??= CurrentVersion;
        if (!Directory.Exists(root) || File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint))
            return;
        foreach (var directory in Directory.EnumerateDirectories(root).ToArray())
        {
            try
            {
                if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
                    continue;
                var name = Path.GetFileName(directory);
                bool stage = name.StartsWith(".stage-", StringComparison.Ordinal) && Guid.TryParseExact(name[7..], "N", out _);
                bool older = Version.TryParse(name, out var version) && version.Revision < 0 && version.Build >= 0 && version < current;
                if (stage || older)
                    Directory.Delete(directory, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
    // Downloaded packages are only needed until they are staged.
    internal static void DeletePackages(string directory)
    {
        try
        {
            if (!Directory.Exists(directory) || File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
                return;
            foreach (var file in Directory.EnumerateFiles(directory, "SparkSay-*.zip*").ToArray())
            {
                try
                {
                    File.Delete(file);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

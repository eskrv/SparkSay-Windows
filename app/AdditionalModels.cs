using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Collections.Concurrent;

namespace SparkSay;

internal enum BatchEngine
{
    Whisper, GigaAM, Parakeet
}
internal sealed record BatchArtifact(string FileName, Uri Source, long SizeBytes, string Sha256);
internal sealed record BatchModelSpec(string Id, string Title, string Detail, BatchEngine Engine, IReadOnlyList<BatchArtifact> Artifacts, string RamEstimate, string RecommendedFor)
{
    public long SizeBytes => Artifacts.Sum(a => a.SizeBytes);
    public override string ToString() => Title;
}

/// The model catalog is identical to the Mac release. Model data is opt-in,
/// downloaded separately, and never executes code or sends speech off-device.
internal static class AdditionalModels
{
    private static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SparkSay",
        "Models");
    private static readonly SemaphoreSlim downloadGate = new(1, 1);
    private static readonly ConcurrentDictionary<string, byte> Damaged = new(StringComparer.OrdinalIgnoreCase);
    private static BatchArtifact Artifact(string source, string name, long size, string hash) => new(name,
        new Uri(source + name),
        size,
        hash);
    private static BatchModelSpec Whisper(string variant, string title, string detail, long size, string hash, string ram, string recommendation) =>
        new($"whisper-{variant}",
            title,
            detail,
            BatchEngine.Whisper,
            Array.AsReadOnly(new[] { Artifact("https://huggingface.co/ggerganov/whisper.cpp/resolve/80da2d8bfee42b0e836fc3a9890373e5defc00a6/",
                $"ggml-{variant}.bin",
                size,
                hash) }),
            ram,
            recommendation);
    private const string Giga = "https://huggingface.co/ai-babai/gigaam-v4-onnx/resolve/d39e2a200f596315acef7003d246b65a73e9a327/ctc-e2e/";
    private const string Para = "https://huggingface.co/csukuangfj/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8/resolve/ed5d745623472f97cfc2e6c2916ee248798fc5a8/";
    internal static IReadOnlyList<BatchModelSpec> Catalog
    {
        get;
    } = Array.AsReadOnly(new[]{
        Whisper("tiny",
            "Whisper Tiny",
            "Многоязычная · итог после записи",
            77_691_713,
            "be07e048e1e599ad46341c8d2a135645097a538221678b7acdd1b1919c6e1b21",
            "≈ 0,3–0,5 ГБ",
            "Для лёгкой диктовки, когда важнее экономия памяти."),
        Whisper("base",
            "Whisper Base",
            "Многоязычная · итог после записи",
            147_951_465,
            "60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe",
            "≈ 0,4–0,7 ГБ",
            "Повседневная диктовка на различных языках."),
        Whisper("small",
            "Whisper Small",
            "Многоязычная · итог после записи",
            487_601_967,
            "1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b",
            "≈ 0,9–1,5 ГБ",
            "Многоязычная диктовка при наличии свободной памяти и времени."),
        new BatchModelSpec("gigaam-v4-ctc-e2e","GigaAM v4","Русский · English · пунктуация · итог после записи",BatchEngine.GigaAM,Array.AsReadOnly(new[]{
            Artifact(Giga,"model.int8.onnx",242_080_937,"0f61ec8ca69517cb68e24531c5000053b80ab84cf7071cc294571edfae493462"),
            Artifact(Giga,
                "tokens.txt",
                843,
                "c6a37fab667d53c37e66835c90083808daa116c3993c5e93ce518b5a3896de6e")}),"≈ 0,4–0,7 ГБ","Русская и английская речь с автоматической пунктуацией."),
        new BatchModelSpec("parakeet-tdt-0.6b-v3-int8","Parakeet TDT 0.6B v3 INT8","25 языков · пунктуация · итог после записи",BatchEngine.Parakeet,Array.AsReadOnly(new[]{
            Artifact(Para,"encoder.int8.onnx",652_282_294,"1afbe69c1ffdabee94755f42e4daf1d93549131a3da11356bda84fcef0f2c479"),
            Artifact(Para,"decoder.int8.onnx",11_845_274,"0222a86147299d4dee90edf95b6d13827edb42ad8b7c9cf0b2582f030937c0b5"),
            Artifact(Para,"joiner.int8.onnx",6_355_277,"cbd02f3696e9944970111fb439d9c3fd365a80374565f13f2b9c7007d253fc98"),
            Artifact(Para,
                "tokens.txt",
                93_939,
                "d58544679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d")}),"≈ 1–2 ГБ","Русский, английский и другие европейские языки. Требует больше памяти.")
    });
    internal static BatchModelSpec? Find(string id) => Catalog.FirstOrDefault(x => x.Id == id);
    private static BatchModelSpec Canonical(BatchModelSpec model) => Find(model.Id) ?? throw new ArgumentException("Неизвестная модель");
    private static string DirectoryFor(BatchModelSpec model, string? root = null) => Path.Combine(root ?? Root, Canonical(model).Id);
    private static bool Regular(string path, bool directory)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            return !attributes.HasFlag(FileAttributes.ReparsePoint) && attributes.HasFlag(FileAttributes.Directory) == directory;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }
    internal static bool IsInstalled(BatchModelSpec model, string? root = null)
    {
        try
        {
            model = Canonical(model);
            var basePath = root ?? Root;
            var dir = DirectoryFor(model, basePath);
            return !Damaged.ContainsKey(dir) && Regular(basePath, true) && Regular(dir, true) && model.Artifacts.All(a =>
            {
                var path = Path.Combine(dir, a.FileName);
                return Regular(path, false) && new FileInfo(path).Length == a.SizeBytes;
            });
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
    internal static string Verify(BatchModelSpec model, string? root = null, CancellationToken token = default)
    {
        model = Canonical(model);
        var dir = DirectoryFor(model, root);
        if (!IsInstalled(model, root))
            throw new FileNotFoundException("Модель не загружена полностью. Скачайте её заново.");
        try
        {
            foreach (var artifact in model.Artifacts)
            {
                var path = Path.Combine(dir, artifact.FileName);
                // Hash each file once per run; hash it again only if its size or timestamp changes.
                if (VerifiedFiles.IsCurrent(path))
                    continue;
                VerifyArtifact(path, artifact, token);
                VerifiedFiles.Remember(path);
            }
            return dir;
        }
        catch (InvalidDataException)
        {
            Damaged[dir] = 0;
            VerifiedFiles.Forget(dir);
            throw;
        }
    }
    internal static void VerifyArtifact(string path, BatchArtifact artifact, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!Regular(path, false) || new FileInfo(path).Length != artifact.SizeBytes)
            throw new InvalidDataException("Некорректный размер модели");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        long total = 0;
        int count;
        while ((count = stream.Read(buffer)) != 0)
        {
            token.ThrowIfCancellationRequested();
            total += count;
            if (total > artifact.SizeBytes)
                throw new InvalidDataException("Размер файла изменился");
            hash.AppendData(buffer, 0, count);
        }
        if (total != artifact.SizeBytes
            || !Convert.ToHexString(hash.GetHashAndReset()).Equals(artifact.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Контрольная сумма модели не совпала. Скачайте её заново.");
    }
    internal static async Task DownloadAsync(BatchModelSpec model, IProgress<double>? progress = null, CancellationToken token = default, string? root = null)
    {
        model = Canonical(model);
        root ??= Root;
        await downloadGate.WaitAsync(token).ConfigureAwait(false);
        string? stage = null;
        string? backup = null;
        var dir = DirectoryFor(model, root);
        try
        {
            Directory.CreateDirectory(root);
            if (!Regular(root, true))
                throw new IOException("Некорректная папка моделей");
            if (IsInstalled(model, root))
            {
                try
                {
                    Verify(model, root, token);
                    progress?.Report(1);
                    return;
                }
                catch (InvalidDataException) { }
            }
            stage = Path.Combine(root, ".download-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            using var client = new HttpClient(new HttpClientHandler
            {
                UseCookies = false,
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 8
            })
            {
                Timeout = TimeSpan.FromHours(2)
            };
            long completed = 0;
            foreach (var artifact in model.Artifacts)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
                idle.CancelAfter(TimeSpan.FromSeconds(90));
                var readToken = idle.Token;
                token.ThrowIfCancellationRequested();
                using var response = await client.GetAsync(artifact.Source,
                    HttpCompletionOption.ResponseHeadersRead,
                    readToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                if (response.RequestMessage?.RequestUri?.Scheme != "https"
                    || response.Content.Headers.ContentLength is long n && n != artifact.SizeBytes)
                    throw new InvalidDataException("Неожиданный ответ источника модели");
                var path = Path.Combine(stage, artifact.FileName);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var output = new FileStream(path,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    65536,
                    FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    await using var input = await response.Content.ReadAsStreamAsync(readToken).ConfigureAwait(false);
                    var buffer = new byte[65536];
                    long bytes = 0;
                    int count;
                    double reported = -1;
                    while ((count = await input.ReadAsync(buffer, readToken).ConfigureAwait(false)) != 0)
                    {
                        idle.CancelAfter(TimeSpan.FromSeconds(90));
                        bytes += count;
                        if (bytes > artifact.SizeBytes)
                            throw new InvalidDataException("Размер модели превышен");
                        hash.AppendData(buffer, 0, count);
                        await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                        double value = (double)(completed + bytes) / model.SizeBytes;
                        if (value - reported >= .01)
                        {
                            reported = value;
                            progress?.Report(Math.Min(.99, value));
                        }
                    }
                    if (bytes != artifact.SizeBytes
                        || !Convert.ToHexString(hash.GetHashAndReset()).Equals(artifact.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Контрольная сумма модели не совпала");
                }
                completed += artifact.SizeBytes;
            }
            token.ThrowIfCancellationRequested();
            BatchRecognizer.ClearCache();
            VerifiedFiles.Forget(dir);
            if (Directory.Exists(dir))
            {
                if (!Regular(dir, true))
                    throw new IOException("Некорректная папка модели");
                backup = Path.Combine(root, ".previous-" + model.Id + "--" + Guid.NewGuid().ToString("N"));
                Directory.Move(dir, backup);
            }
            try
            {
                Directory.Move(stage, dir);
                stage = null;
            }
            catch
            {
                if (backup != null && !Directory.Exists(dir))
                {
                    Directory.Move(backup, dir);
                    backup = null;
                }
                throw;
            }
            if (backup != null)
            {
                Directory.Delete(backup, true);
                backup = null;
            }
            Damaged.TryRemove(dir, out _);
            progress?.Report(1);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("Источник модели не передаёт данные. Повторите загрузку.");
        }
        finally
        {
            // Only delete the unique staging directory created by this operation.
            try
            {
                if (stage != null && Regular(stage, true))
                    Directory.Delete(stage, true);
            }
            finally
            {
                downloadGate.Release();
            }
        }
    }
    internal static bool IsDamaged(BatchModelSpec model, string? root = null)
    {
        var dir = DirectoryFor(model, root);
        return Damaged.ContainsKey(dir) || (Directory.Exists(dir) && !IsInstalled(model, root));
    }
    // Startup-only recovery: abandoned stage names are exact UUIDs, and a
    // previous model is restored only after all expected hashes match.
    internal static void RecoverInterruptedWork(string? root = null)
    {
        root ??= Root;
        if (!Regular(root, true) || !downloadGate.Wait(0))
            return;
        try
        {
            foreach (var candidate in Directory.EnumerateDirectories(root).ToArray())
            {
                if (!Regular(candidate, true))
                    continue;
                var name = Path.GetFileName(candidate);
                if (name.StartsWith(".download-", StringComparison.Ordinal) && Guid.TryParseExact(name[10..], "N", out _))
                {
                    Directory.Delete(candidate, true);
                    continue;
                }
                foreach (var model in Catalog)
                {
                    var prefix = ".previous-" + model.Id + "--";
                    if (!name.StartsWith(prefix, StringComparison.Ordinal) || !Guid.TryParseExact(name[prefix.Length..], "N", out _))
                        continue;
                    var destination = DirectoryFor(model, root);
                    // Leave unexpected directories untouched instead of silently deleting them.
                    var actual = Directory.EnumerateFileSystemEntries(candidate).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray();
                    if (!actual.SequenceEqual(model.Artifacts.Select(a => a.FileName).Order(StringComparer.Ordinal)))
                        break;
                    try
                    {
                        foreach (var artifact in model.Artifacts)
                            VerifyArtifact(Path.Combine(candidate, artifact.FileName), artifact);
                    }
                    catch (InvalidDataException)
                    {
                        break;
                    }
                    catch (FileNotFoundException)
                    {
                        break;
                    }
                    if (!Directory.Exists(destination) && !File.Exists(destination))
                    {
                        Directory.Move(candidate, destination);
                        Damaged.TryRemove(destination, out _);
                    }
                    else if (IsInstalled(model, root))
                    {
                        try
                        {
                            Verify(model, root);
                            Directory.Delete(candidate, true);
                        }
                        catch (InvalidDataException) { }
                    }
                    break;
                }
            }
        }
        finally
        {
            downloadGate.Release();
        }
    }
    internal static void Remove(BatchModelSpec model, string? root = null)
    {
        root ??= Root;
        var path = DirectoryFor(model, root);
        if (!downloadGate.Wait(0))
            throw new InvalidOperationException("Дождитесь окончания загрузки");
        try
        {
            BatchRecognizer.ClearCache();
            VerifiedFiles.Forget(path);
            if (Regular(root, true) && Regular(path, true))
                Directory.Delete(path, true);
            else if (Directory.Exists(path) || File.Exists(path))
                throw new IOException("Некорректная папка модели");
            Damaged.TryRemove(path, out _);
        }
        finally
        {
            downloadGate.Release();
        }
    }
}

/// Files whose hash was already checked in this run. A file is trusted only
/// while its size and modification time stay exactly as they were then.
internal static class VerifiedFiles
{
    private static readonly ConcurrentDictionary<string, (long Length, DateTime Written)> Seen = new(StringComparer.OrdinalIgnoreCase);
    private static (long Length, DateTime Written)? Stamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.Length, info.LastWriteTimeUtc) : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
    internal static bool IsCurrent(string path) => Stamp(path) is { } now
        && Seen.TryGetValue(Path.GetFullPath(path), out var then)
        && then == now;
    internal static void Remember(string path)
    {
        if (Stamp(path) is { } now)
            Seen[Path.GetFullPath(path)] = now;
    }
    internal static void Forget(string directory)
    {
        var prefix = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var key in Seen.Keys)
            if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                Seen.TryRemove(key, out _);
    }
}

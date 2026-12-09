using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace SparkSay;

internal static class ModelFiles
{
    internal static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SparkSay");
    internal static readonly string Asr = Path.Combine(Root, "Models", "en-ru-uk.tzf");
    internal static readonly string Vad = Path.Combine(Root, "Models", "silero_vad.onnx");
    private const string Base = "https://raw.githubusercontent.com/dkaraush/tinyasr/5144cc9dc6251fc6f451d59f3431e1664ab07fc3/models/";
    internal const string AsrHash = "78ab8bfdf294829dcc804ec9403283bb9ce4e69483ea59812c49ea5934b7ee69";
    internal const string VadHash = "f6f4407b41e05e277e7f5cfd9b9ae957b1dfe763c6076a934734c0b448e09b31";
    // The released folder carries the base model in app\models, so dictation works right after unpacking.
    internal static readonly string Bundled = Path.Combine(AppContext.BaseDirectory, "models");
    internal static bool Available => File.Exists(Asr) && File.Exists(Vad);
    internal static bool Damaged
    {
        get; private set;
    }
    private static string FileHash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
    // Copies the bundled model into the data folder, where it outlives updates. A file already
    // in place is kept unless repair is asked for; a bundled file that fails its hash is ignored.
    internal static void InstallBundled(bool repair = false)
    {
        if (!Available || repair)
            InstallBundled(Bundled, Asr, Vad, repair);
    }
    internal static void InstallBundled(string from, string asr, string vad, bool repair)
    {
        foreach (var (source, target, hash) in new[] { (Path.Combine(from, "en-ru-uk.tzf"), asr, AsrHash),
            (Path.Combine(from, "silero_vad.onnx"), vad, VadHash) })
        {
            if (!File.Exists(source) || (File.Exists(target) && (!repair || FileHash(target) == hash)))
                continue;
            if (FileHash(source) != hash)
                continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.Copy(source, temporary);
                File.Move(temporary, target, true);
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }
    }
    internal static async Task DownloadAsync(CancellationToken cancellation)
    {
        // A damaged or missing copy is restored from the bundled model first; then nothing is fetched.
        try
        {
            InstallBundled(true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        Directory.CreateDirectory(Path.GetDirectoryName(Asr)!);
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        await Fetch(client,
            Asr,
            "en-ru-uk.tzf.gz",
            "5215d4e6c90b9c119f1267862d83833ba5b6ea9c28c5df4ebefe4265e26f2f53",
            AsrHash,
            38_257_705,
            IdleLimit,
            cancellation);
        await Fetch(client,
            Vad,
            "silero_vad.onnx.gz",
            "4f4fd094f7d05a852d037c5c190c91fd2c0b87047f4f788da63ad7322e7fbc13",
            VadHash,
            8_000_000,
            IdleLimit,
            cancellation);
        // Both files now match their pinned hashes.
        Damaged = false;
    }
    // There is no limit on the whole download: a slow connection finishes however long
    // it takes. Only a connection that has sent nothing for this long is given up.
    private static readonly TimeSpan IdleLimit = TimeSpan.FromSeconds(90);
    internal static async Task Fetch(HttpClient client, string path, string name, string compressedHash, string hash, int maximum, TimeSpan idleLimit, CancellationToken token)
    {
        static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        if (File.Exists(path) && new FileInfo(path).Length <= maximum && Hash(await File.ReadAllBytesAsync(path, token)) == hash)
            return;
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        idle.CancelAfter(idleLimit);
        using var response = await client.GetAsync(Base + name, HttpCompletionOption.ResponseHeadersRead, idle.Token);
        response.EnsureSuccessStatusCode();
        idle.CancelAfter(idleLimit);
        using var stream = await response.Content.ReadAsStreamAsync(idle.Token);
        using var compressed = new MemoryStream();
        await CopyBounded(stream, compressed, maximum, idle.Token, () => idle.CancelAfter(idleLimit));
        if (Hash(compressed.ToArray()) != compressedHash)
            throw new InvalidDataException("Неверная контрольная сумма загрузки");
        compressed.Position = 0;
        using var gzip = new GZipStream(compressed, CompressionMode.Decompress);
        using var output = new MemoryStream();
        await CopyBounded(gzip, output, maximum, token);
        var data = output.ToArray();
        if (Hash(data) != hash)
            throw new InvalidDataException("Неверная контрольная сумма модели");
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, data, token);
            File.Move(temporary, path, true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }
    private static async Task CopyBounded(Stream input, Stream output, int maximum, CancellationToken token, Action? arrived = null)
    {
        var buffer = new byte[65536];
        int count;
        while ((count = await input.ReadAsync(buffer, token)) != 0)
        {
            arrived?.Invoke();
            if (output.Length + count > maximum)
                throw new InvalidDataException("Размер модели превышен");
            await output.WriteAsync(buffer.AsMemory(0, count), token);
        }
    }
    internal static void Verify()
    {
        if (!Available)
            throw new FileNotFoundException("Скачайте модель TinyASR");
        if (new FileInfo(Asr).Length != 38_257_705 || FileHash(Asr) != AsrHash || FileHash(Vad) != VadHash)
        {
            Damaged = true;
            throw new InvalidDataException("Файлы модели повреждены. Скачайте их повторно.");
        }
        Damaged = false;
    }
}

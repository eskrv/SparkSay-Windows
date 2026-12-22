using System.Security.Cryptography;
using System.Text.Json;
using SparkSay;

using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
using var wrongKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var service = new UpdateService(new Uri("https://updates.example.com/latest.json"),
    key.ExportSubjectPublicKeyInfo(),
    new Version("1.0.0"),
    ["updates.example.com"]);
var now = DateTimeOffset.UtcNow;
byte[] package = [1, 2, 3, 4];
var manifest = new UpdateManifest("1.0.1",
    "windows-x64",
    "https://updates.example.com/app.zip",
    package.Length,
    Convert.ToHexString(SHA256.HashData(package)),
    now.AddDays(7));
byte[] Bytes(UpdateManifest value) => JsonSerializer.SerializeToUtf8Bytes(value);
byte[] Sign(byte[] value) => key.SignData(value, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
UpdateManifest? Verify(UpdateManifest value)
{
    var bytes = Bytes(value);
    return service.VerifyManifest(bytes, Sign(bytes), now);
}
void Assert(bool result, string label)
{
    if (!result)
        throw new Exception(label);
    Console.WriteLine("PASS " + label);
}
void Reject(Action action, string label)
{
    try
    {
        action();
    }
    catch (Exception ex) when (ex is InvalidDataException or CryptographicException or JsonException)
    {
        Console.WriteLine("PASS " + label);
        return;
    }
    throw new Exception("Not rejected: " + label);
}
async Task RejectAsync(Func<Task> action, string label)
{
    try
    {
        await action();
    }
    catch (Exception ex) when (ex is InvalidDataException or CryptographicException)
    {
        Console.WriteLine("PASS " + label);
        return;
    }
    throw new Exception("Not rejected: " + label);
}

Assert(Verify(manifest) == manifest, "valid signed manifest");
Assert(Verify(manifest with { Version = "1.0.0" }) is null, "equal version");
Assert(Verify(manifest with { Version = "0.9.9" }) is null, "no downgrade");
Reject(() => service.VerifyManifest(Bytes(manifest with { Version = "9.0.0" }), Sign(Bytes(manifest)), now), "modified metadata");
Reject(() => service.VerifyManifest(Bytes(manifest),
    wrongKey.SignData(Bytes(manifest), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation),
    now),
    "wrong key");
// A feed past its date is correctly signed, only old: the user is told that, not that
// a signature check failed.
{
    Exception? stale = null, forged = null;
    try
    {
        Verify(manifest with { ExpiresUtc = now.AddSeconds(-1) });
    }
    catch (Exception ex)
    {
        stale = ex;
    }
    try
    {
        service.VerifyManifest(Bytes(manifest with { ExpiresUtc = now.AddSeconds(-1) }),
            wrongKey.SignData(Bytes(manifest with { ExpiresUtc = now.AddSeconds(-1) }), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation),
            now);
    }
    catch (Exception ex)
    {
        forged = ex;
    }
    Assert(stale is UpdateExpiredException, "an expired feed is reported as expired");
    Assert(forged is CryptographicException, "an expired feed with a wrong signature is a signature failure");
    Assert(UpdateService.FailureText(stale!) != UpdateService.FailureText(forged!)
        && !UpdateService.FailureText(stale!).Contains("подпис", StringComparison.OrdinalIgnoreCase),
        "the expired message does not blame the signature");
    try
    {
        Verify(manifest with { ExpiresUtc = now.AddSeconds(-1), Platform = "macos-arm64" });
    }
    catch (Exception ex)
    {
        stale = ex;
    }
    Assert(stale is not UpdateExpiredException, "an expired feed that is also malformed is invalid, not just old");
}
Reject(() => Verify(manifest with { ExpiresUtc = now.AddYears(1) }), "overlong validity");
Reject(() => Verify(manifest with { Platform = "macos-arm64" }), "wrong platform");
Reject(() => Verify(manifest with { PackageUrl = "http://updates.example.com/app.zip" }), "insecure URL");
Reject(() => Verify(manifest with { PackageUrl = "https://updates.example.com.evil.example/app.zip" }), "outside allowlist");
Reject(() => Verify(manifest with { PackageUrl = "https://updates.example.com:444/app.zip" }), "non-default port");
Reject(() => Verify(manifest with { Sha256 = "bad" }), "invalid digest");
Reject(() => Verify(manifest with { PackageSize = 0 }), "invalid size");
using var output = new MemoryStream();
await UpdateService.VerifyAndCopyAsync(new MemoryStream(package), output, manifest, default);
Assert(output.ToArray().SequenceEqual(package), "package verification");
await RejectAsync(() => UpdateService.VerifyAndCopyAsync(new MemoryStream([4, 3, 2, 1]), new MemoryStream(), manifest, default),
    "wrong package hash");
await RejectAsync(() => UpdateService.VerifyAndCopyAsync(new MemoryStream([1, 2, 3]), new MemoryStream(), manifest, default),
    "truncated package");
await RejectAsync(() => UpdateService.VerifyAndCopyAsync(new MemoryStream([1, 2, 3, 4, 5]), new MemoryStream(), manifest, default),
    "oversized package");

// Downloading, with the network replaced by prepared answers.
var downloads = Path.Combine(Path.GetTempPath(), "SparkSayUpdateSmoke-" + Guid.NewGuid().ToString("N"));
try
{
    var routes = new Dictionary<string, Func<HttpResponseMessage>>();
    var net = new UpdateService(new Uri("https://updates.example.com/latest.json"),
        key.ExportSubjectPublicKeyInfo(),
        new Version("1.0.0"),
        ["updates.example.com"])
    {
        Transport = () => new Routes(routes),
        IdleLimit = TimeSpan.FromMilliseconds(400)
    };
    HttpResponseMessage Redirect(string to)
    {
        var response = new HttpResponseMessage(System.Net.HttpStatusCode.Found);
        response.Headers.Location = new Uri(to);
        return response;
    }
    HttpResponseMessage Pieces(int pauseMs, int stallAfter = -1) => new(System.Net.HttpStatusCode.OK)
    {
        Content = new StreamContent(new SlowStream(package, pauseMs, stallAfter))
    };
    var candidate = new CheckedUpdate(manifest, Bytes(manifest), Sign(Bytes(manifest)));
    const string named = "https://updates.example.com/app.zip", moved = "https://files.moved.example.net/app.zip";

    // The address in the signed feed stays on the listed hosts, but the file itself may be
    // served from any HTTPS host: it is checked against the signed size and hash.
    routes[named] = () => Redirect(moved);
    routes[moved] = () => Pieces(0);
    var fetched = await net.DownloadAsync(candidate, downloads, default);
    Assert(File.ReadAllBytes(fetched).SequenceEqual(package), "the package is followed to a host that is not listed");
    routes[named] = () => Redirect("http://files.moved.example.net/app.zip");
    await RejectAsync(() => net.DownloadAsync(candidate, downloads, default), "the package is not followed off HTTPS");
    routes[named] = () => Redirect("https://files.moved.example.net:8443/app.zip");
    await RejectAsync(() => net.DownloadAsync(candidate, downloads, default), "the package is not followed to another port");
    // The feed and its signature are read only from the listed hosts.
    routes["https://updates.example.com/latest.json"] = () => Redirect("https://files.moved.example.net/latest.json");
    await RejectAsync(() => net.CheckAsync(default), "the feed is not followed to a host that is not listed");

    // A slow connection finishes however long it takes; only silence ends a download.
    routes[named] = () => Pieces(250);
    var slow = await net.DownloadAsync(candidate, downloads, default);
    Assert(File.ReadAllBytes(slow).SequenceEqual(package), "a slow download that keeps arriving finishes");
    routes[named] = () => Pieces(0, stallAfter: 2);
    var stalled = net.DownloadAsync(candidate, downloads, default);
    Assert(await Task.WhenAny(stalled, Task.Delay(5000)) == stalled && stalled.IsCanceled,
        "a download that stops arriving is given up");
    Assert(UpdateService.FailureText(new TaskCanceledException()).Contains("недоступен"), "and is reported as an unreachable server");
    Assert(UpdateService.FailureText(new HttpIOException(HttpRequestError.ResponseEnded)).Contains("недоступен")
        && UpdateService.FailureText(new IOException("reset", new System.Net.Sockets.SocketException(10054))).Contains("недоступен"),
        "a connection lost half-way is reported the same way");
    Assert(!Directory.EnumerateFiles(downloads, "*.tmp").Any(), "no partial file is left");
}
finally
{
    if (Directory.Exists(downloads))
        Directory.Delete(downloads, true);
}

// Stage a signed synthetic ZIP without executing its contents.
var qaRoot = Path.Combine(Path.GetTempPath(), "SparkSayUpdateSmoke-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(qaRoot);
try
{
    CheckedUpdate Fixture(string file, params string[] names)
    {
        using (var archive = System.IO.Compression.ZipFile.Open(file, System.IO.Compression.ZipArchiveMode.Create))
        {
            foreach (var name in names)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write("synthetic verification fixture");
            }
        }
        var zipBytes = File.ReadAllBytes(file);
        var zipManifest = manifest with
        {
            PackageSize = zipBytes.Length,
            Sha256 = Convert.ToHexString(SHA256.HashData(zipBytes))
        };
        byte[] metadata = Bytes(zipManifest);
        return new CheckedUpdate(zipManifest, metadata, Sign(metadata));
    }
    // The program a person starts is only a launcher: without the application folder
    // beside it the version cannot run, so such a package is not staged.
    var bareZip = Path.Combine(qaRoot, "bare.zip");
    var bare = Fixture(bareZip, "SparkSay.exe");
    await RejectAsync(() => UpdateInstall.StageAsync(service, bare, bareZip, default, Path.Combine(qaRoot, "Versions")),
        "package without the application folder");
    Assert(!Directory.Exists(Path.Combine(qaRoot, "Versions", "1.0.1")), "nothing of it is left staged");
    var localZip = Path.Combine(qaRoot, "fixture.zip");
    var checkedUpdate = Fixture(localZip, "SparkSay.exe", "app/SparkSay.exe");
    var target = await UpdateInstall.StageAsync(service, checkedUpdate, localZip, default, Path.Combine(qaRoot, "Versions"));
    Assert(File.Exists(target) && File.ReadAllText(target) == "synthetic verification fixture",
        "signed ZIP staged to versioned directory (not executed)");
    // A staged version that never started must not block the next attempt.
    File.WriteAllText(Path.Combine(Path.GetDirectoryName(target)!, "leftover.txt"), "stale");
    var again = await UpdateInstall.StageAsync(service, checkedUpdate, localZip, default, Path.Combine(qaRoot, "Versions"));
    Assert(again == target && File.Exists(again) && !File.Exists(Path.Combine(Path.GetDirectoryName(again)!, "leftover.txt")),
        "stale staged version is replaced, not fatal");
    var versions = Path.Combine(qaRoot, "Versions");
    // An older copy hands over to the activated version only while that version can run.
    File.WriteAllText(Path.Combine(versions, "current.txt"), "1.0.1");
    Assert(UpdateInstall.NewerLauncher(versions, new Version(1, 0, 0)) == target, "an older copy hands over to the activated version");
    Assert(UpdateInstall.NewerLauncher(versions, new Version(1, 0, 1)) is null, "the activated version does not hand over to itself");
    File.Delete(Path.Combine(versions, "1.0.1", "app", "SparkSay.exe"));
    Assert(UpdateInstall.NewerLauncher(versions, new Version(1, 0, 0)) is null,
        "a version that lost its application is not handed over to");
    foreach (var name in new[] { "0.9.0", "1.0.0", ".stage-" + Guid.NewGuid().ToString("N"), "notes" })
        Directory.CreateDirectory(Path.Combine(versions, name));
    UpdateInstall.PruneOldVersions(versions, new Version(1, 0, 0));
    Assert(!Directory.Exists(Path.Combine(versions, "0.9.0")) && !Directory.EnumerateDirectories(versions, ".stage-*").Any(),
        "older versions and abandoned stages are removed");
    Assert(Directory.Exists(Path.Combine(versions, "1.0.0"))
        && Directory.Exists(Path.Combine(versions, "1.0.1"))
        && Directory.Exists(Path.Combine(versions, "notes")),
        "current, newer and unrelated folders are kept");
}
finally
{
    Directory.Delete(qaRoot, true);
}

// Answers requests from a table instead of the network.
sealed class Routes(Dictionary<string, Func<HttpResponseMessage>> routes) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation) =>
        Task.FromResult(routes.TryGetValue(request.RequestUri!.AbsoluteUri, out var answer)
            ? answer()
            : new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
}

// A body that arrives one byte at a time with a pause before each, and may then stop arriving for good.
sealed class SlowStream(byte[] data, int pauseMs, int stallAfter) : Stream
{
    private int position;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => position;
        set => throw new NotSupportedException();
    }
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellation = default)
    {
        if (position == stallAfter)
            await Task.Delay(Timeout.Infinite, cancellation);
        if (position == data.Length)
            return 0;
        if (pauseMs > 0)
            await Task.Delay(pauseMs, cancellation);
        buffer.Span[0] = data[position++];
        return 1;
    }
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellation) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellation).AsTask();
    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count, default).GetAwaiter().GetResult();
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

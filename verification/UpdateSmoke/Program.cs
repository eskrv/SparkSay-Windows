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
Reject(() => Verify(manifest with { ExpiresUtc = now.AddSeconds(-1) }), "expired");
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

// Stage a signed synthetic ZIP without executing its contents.
var qaRoot = Path.Combine(Path.GetTempPath(), "SparkSayUpdateSmoke-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(qaRoot);
try
{
    var localZip = Path.Combine(qaRoot, "fixture.zip");
    using (var archive = System.IO.Compression.ZipFile.Open(localZip, System.IO.Compression.ZipArchiveMode.Create))
    {
        foreach (var name in new[] { "SparkSay.exe" })
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write("synthetic verification fixture");
        }
    }
    var zipBytes = File.ReadAllBytes(localZip);
    var zipManifest = manifest with
    {
        PackageSize = zipBytes.Length,
        Sha256 = Convert.ToHexString(SHA256.HashData(zipBytes))
    };
    byte[] metadata = Bytes(zipManifest);
    var checkedUpdate = new CheckedUpdate(zipManifest, metadata, Sign(metadata));
    var target = await UpdateInstall.StageAsync(service, checkedUpdate, localZip, default, Path.Combine(qaRoot, "Versions"));
    Assert(File.Exists(target) && File.ReadAllText(target) == "synthetic verification fixture",
        "signed ZIP staged to versioned directory (not executed)");
    // A staged version that never started must not block the next attempt.
    File.WriteAllText(Path.Combine(Path.GetDirectoryName(target)!, "leftover.txt"), "stale");
    var again = await UpdateInstall.StageAsync(service, checkedUpdate, localZip, default, Path.Combine(qaRoot, "Versions"));
    Assert(again == target && File.Exists(again) && !File.Exists(Path.Combine(Path.GetDirectoryName(again)!, "leftover.txt")),
        "stale staged version is replaced, not fatal");
    var versions = Path.Combine(qaRoot, "Versions");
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

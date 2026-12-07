using System.Security.Cryptography;
using System.Text.Json;
const string Name = "SparkSay.Windows.UpdateSigning";
var provider = CngProvider.MicrosoftSoftwareKeyStorageProvider;
using var key = CngKey.Exists(Name, provider)
    ? CngKey.Open(Name, provider)
    : CngKey.Create(CngAlgorithm.ECDsaP256,
        Name,
        new CngKeyCreationParameters { Provider = provider, KeyUsage = CngKeyUsages.Signing, ExportPolicy = CngExportPolicies.None });
using var signer = new ECDsaCng(key);
if (args.Length == 1 && args[0] == "public-key")
{
    Console.WriteLine(Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo()));
    return;
}
if (args.Length != 6 || args[0] != "sign") throw new ArgumentException("sign <version> <zip> <https-url> <expiry ISO> <manifest path>");
if (!Version.TryParse(args[1], out var version)
    || version.Build < 0
    || version.Revision >= 0) throw new ArgumentException("Three-part version required");
var package = new FileInfo(args[2]);
if (!package.Exists || package.Length <= 0 || package.Length > 1_000_000_000) throw new ArgumentException("Invalid ZIP");
var url = new Uri(args[3]);
if (url.Scheme != "https"
    || url.Host != "github.com"
    || !url.AbsolutePath.StartsWith("/eskrv/SparkSay-Windows/releases/download/",
        StringComparison.Ordinal)) throw new ArgumentException("Release URL must be SparkSay GitHub release");
var expiry = DateTimeOffset.Parse(args[4]);
if (expiry <= DateTimeOffset.UtcNow || expiry > DateTimeOffset.UtcNow.AddDays(90)) throw new ArgumentException("Invalid expiration");
using var input = package.OpenRead();
string digest = Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
var manifest = JsonSerializer.SerializeToUtf8Bytes(new { Version = args[1], Platform = "windows-x64", PackageUrl = url.AbsoluteUri, PackageSize = package.Length, Sha256 = digest, ExpiresUtc = expiry });
string target = Path.GetFullPath(args[5]);
File.WriteAllBytes(target, manifest);
File.WriteAllBytes(target + ".sig",
    signer.SignData(manifest, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
Console.WriteLine("Signed manifest and package digest. No private key exported.");

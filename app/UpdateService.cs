using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace SparkSay;

internal sealed record UpdateManifest(string Version, string Platform, string PackageUrl, long PackageSize, string Sha256, DateTimeOffset ExpiresUtc);
internal sealed record CheckedUpdate(UpdateManifest Manifest, byte[] ManifestBytes, byte[] Signature);
// The feed is correctly signed but past its date: nothing is wrong with it, it is only old.
internal sealed class UpdateExpiredException() : Exception("Expired update metadata.");

// No executable is launched by this service. Configuration is supplied by the signed release build.
internal sealed class UpdateService
{
    private const long MaxPackageBytes = 1_000_000_000;
    private const int MaxManifestBytes = 32_768;
    private readonly byte[] publicKey;
    private readonly Uri feed;
    private readonly Version installed;
    private readonly HashSet<string> allowedHosts;
    // How requests leave the program. The checks replace it and use no network.
    internal Func<HttpMessageHandler> Transport { get; init; } = () => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
    // A download is given up when no data arrives for this long.
    internal TimeSpan IdleLimit { get; init; } = TimeSpan.FromSeconds(90);

    internal UpdateService(Uri feed, byte[] publicKey, Version installed, IEnumerable<string> allowedHosts)
    {
        this.feed = feed;
        this.publicKey = (byte[])publicKey.Clone();
        this.installed = installed;
        this.allowedHosts = new(allowedHosts, StringComparer.OrdinalIgnoreCase);
        ValidateUri(feed);
        if (feed.Query.Length != 0)
            throw new InvalidDataException("Feed URL must not contain a query.");
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(this.publicKey, out int consumed);
        if (consumed != this.publicKey.Length || key.KeySize != 256)
            throw new CryptographicException("Expected a P-256 public key.");
    }

    // What the user is told when a check or an installation fails.
    internal static string FailureText(Exception ex) => ex switch
    {
        _ when Failure.Offline(ex) || ex is HttpRequestException or OperationCanceledException =>
            "Сервер обновлений недоступен. Проверьте подключение и повторите.",
        UpdateExpiredException => "Сведения об обновлениях на сервере устарели. Повторите проверку позже.",
        CryptographicException or InvalidDataException => "Обновление не прошло проверку подписи или целостности.",
        _ => "Не удалось установить обновление. " + Failure.Text(ex)
    };

    // The feed, its signature and the package address named in the signed feed stay on the
    // listed hosts. A redirect met while the package is downloaded may lead to any HTTPS
    // host: the file is checked against the size and hash from the signed feed before it
    // is opened, and the file hosts behind a release page change without notice. A list
    // of them built into installed copies could not be corrected by an update.
    private void ValidateUri(Uri uri, bool anyHost = false)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || !(anyHost || allowedHosts.Contains(uri.Host)))
            throw new InvalidDataException("Untrusted update URL.");
    }

    internal UpdateManifest? VerifyManifest(ReadOnlySpan<byte> manifest, ReadOnlySpan<byte> signature, DateTimeOffset now)
    {
        if (manifest.Length is 0 or > MaxManifestBytes || signature.Length != 64)
            throw new InvalidDataException("Invalid update metadata size.");
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(publicKey, out _);
        if (!key.VerifyData(manifest, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw new CryptographicException("Invalid update signature.");
        var value = JsonSerializer.Deserialize<UpdateManifest>(manifest) ?? throw new InvalidDataException("Missing update metadata.");
        if (!Version.TryParse(value.Version, out var version) || version.Revision >= 0 || version.Build < 0 ||
            value.Platform != "windows-x64" || value.PackageSize is <= 0 or > MaxPackageBytes ||
            value.Sha256 is null || value.Sha256.Length != 64 || !value.Sha256.All(Uri.IsHexDigit) ||
            value.ExpiresUtc > now.AddDays(90) ||
            !Uri.TryCreate(value.PackageUrl, UriKind.Absolute, out var package))
            throw new InvalidDataException("Invalid update metadata.");
        ValidateUri(package);
        // Checked last: only a feed that is sound in every other way is merely old.
        if (value.ExpiresUtc <= now)
            throw new UpdateExpiredException();
        return version > installed ? value : null;
    }

    internal async Task<CheckedUpdate?> CheckAsync(CancellationToken cancellation)
    {
        using var client = NewClient();
        var bytes = await ReadBoundedAsync(client, feed, MaxManifestBytes, cancellation);
        var signature = await ReadBoundedAsync(client, new Uri(feed.AbsoluteUri + ".sig"), 64, cancellation);
        var update = VerifyManifest(bytes, signature, DateTimeOffset.UtcNow);
        return update is null ? null : new CheckedUpdate(update, bytes, signature);
    }

    // Reverify metadata immediately before download. The output is a verified, unopened file.
    internal async Task<string> DownloadAsync(CheckedUpdate candidate, string directory, CancellationToken cancellation)
    {
        var update = VerifyManifest(candidate.ManifestBytes,
            candidate.Signature,
            DateTimeOffset.UtcNow) ?? throw new InvalidDataException("No newer version.");
        var url = new Uri(update.PackageUrl);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "SparkSay-" + update.Version + "-" + Guid.NewGuid().ToString("N") + ".zip");
        var temporary = path + ".tmp";
        try
        {
            // There is no limit on the whole download: a slow connection finishes however
            // long it takes. Only a connection that has gone silent is given up.
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            idle.CancelAfter(IdleLimit);
            using var client = NewClient();
            using var response = await GetAsync(client, url, idle.Token, package: true);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long length && length != update.PackageSize)
                throw new InvalidDataException("Wrong package size.");
            idle.CancelAfter(IdleLimit);
            await using (var input = await response.Content.ReadAsStreamAsync(idle.Token))
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await VerifyAndCopyAsync(input, output, update, idle.Token, () => idle.CancelAfter(IdleLimit));
            File.Move(temporary, path);
            return path;
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    // `arrived` is called for every piece read, so the caller can tell a slow download from a silent one.
    internal static async Task VerifyAndCopyAsync(Stream input, Stream output, UpdateManifest update, CancellationToken cancellation, Action? arrived = null)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[65536];
        long total = 0;
        int count;
        while ((count = await input.ReadAsync(buffer, cancellation)) != 0)
        {
            arrived?.Invoke();
            total += count;
            if (total > update.PackageSize)
                throw new InvalidDataException("Package too large.");
            hash.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), cancellation);
        }
        if (total != update.PackageSize
            || !CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), Convert.FromHexString(update.Sha256)))
            throw new CryptographicException("Package integrity check failed.");
    }

    private HttpClient NewClient() => new(Transport())
    {
        Timeout = TimeSpan.FromMinutes(5)
    };

    private async Task<byte[]> ReadBoundedAsync(HttpClient client, Uri uri, int limit, CancellationToken cancellation)
    {
        ValidateUri(uri);
        using var response = await GetAsync(client, uri, cancellation);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(cancellation);
        using var output = new MemoryStream();
        byte[] buffer = new byte[4096];
        int count;
        while ((count = await input.ReadAsync(buffer, cancellation)) != 0)
        {
            if (output.Length + count > limit)
                throw new InvalidDataException("Update metadata too large.");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }

    private async Task<HttpResponseMessage> GetAsync(HttpClient client, Uri uri, CancellationToken cancellation, bool package = false)
    {
        for (int i = 0; i < 5; i++)
        {
            ValidateUri(uri, package && i > 0);
            var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellation);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308))
                return response;
            using (response)
            {
                var location = response.Headers.Location ?? throw new InvalidDataException("Missing redirect location.");
                uri = location.IsAbsoluteUri ? location : new Uri(uri, location);
            }
        }
        throw new InvalidDataException("Too many update redirects.");
    }
}

using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CaptureApp;

internal sealed record Release(Version Version, string Notes, long Size, string Digest)
{
    internal string Name => $"Snapvik-{Version}-{UpdateFeed.Platform}.exe";
    internal bool Available => Version > UpdateFeed.Current;
    internal Uri Asset => new($"{UpdateFeed.Repository}/releases/download/v{Version}/{Name}");
}

internal static partial class UpdateFeed
{
    internal const string Repository = "https://github.com/samurainisa/Snapvik";
    private const int ManifestLimit = 128 * 1024, FileLimit = 256 * 1024 * 1024;
    private static readonly Uri Latest = new(Repository + "/releases/latest/download/updates.json");
    internal static readonly Version Current = new(typeof(UpdateFeed).Assembly.GetName().Version.ToString(3));
    internal static string Platform => Environment.Is64BitProcess ? "windows-x64" : "windows-x86";
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, MaxResponseHeadersLength = 32
    }) { Timeout = Timeout.InfiniteTimeSpan };

    private static byte[] Resource(string name)
    {
        using var stream = typeof(UpdateFeed).Assembly.GetManifestResourceStream("Snapvik." + name)
            ?? throw new InvalidDataException();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static byte[] PublicKey() =>
        Convert.FromBase64String(Encoding.ASCII.GetString(Resource("UpdatePublicKey.txt")));

    private static bool ValidVersion(string text, out Version version) =>
        Version.TryParse(text, out version) && version.Major <= 65534 && version.Minor <= 65534 &&
        version.Build is >= 0 and <= 65534 && version.Revision == -1 && version.ToString(3) == text;

    // Authenticate the original bytes. Parsing or serializing the inner JSON first changes what is signed.
    private static Release Verify(byte[] document, byte[] publicKey)
    {
        if (document.Length is 0 or > ManifestLimit) throw new InvalidDataException();
        var options = new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false };
        using var envelope = JsonDocument.Parse(document, options);
        var payload = envelope.RootElement.GetProperty("payload").GetBytesFromBase64();
        var signature = envelope.RootElement.GetProperty("signature").GetBytesFromBase64();
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(publicKey, out int used);
        if (used != publicKey.Length || key.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7" ||
            !key.VerifyData(payload, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
            throw new InvalidDataException();

        using var json = JsonDocument.Parse(payload, options);
        var root = json.RootElement;
        string notes = root.GetProperty("notes").GetString();
        if (root.GetProperty("schema").GetInt32() != 1 || notes == null || notes.EnumerateRunes().Count() > 4096 ||
            !ValidVersion(root.GetProperty("version").GetString(), out var version))
            throw new InvalidDataException();
        var file = root.GetProperty("assets").GetProperty(Platform);
        long size = file.GetProperty("size").GetInt64();
        string hash = file.GetProperty("sha256").GetString();
        if (size is < 1 or > FileLimit || hash?.Length != 64 || !hash.All(char.IsAsciiHexDigitLower))
            throw new InvalidDataException();
        var release = new Release(version, notes, size, hash);
        if (file.GetProperty("name").GetString() != release.Name) throw new InvalidDataException();
        return release;
    }

    // GitHub resolves "latest" to a tagged URL, then redirects to a short-lived CDN URL.
    // Revalidate every hop before following it. Never take a URL from the manifest.
    private static bool Allowed(Uri url, Uri initial)
    {
        if (!url.IsAbsoluteUri || url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort ||
            url.UserInfo.Length != 0 || url.Fragment.Length != 0) return false;
        if (url.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com")
            return url.AbsolutePath.StartsWith("/github-production-release-asset/", StringComparison.Ordinal);
        if (url.Host != "github.com" || url.Query.Length != 0) return false;
        if (url == initial) return true;
        const string prefix = "/samurainisa/Snapvik/releases/download/v", suffix = "/updates.json";
        var path = url.AbsolutePath;
        return initial == Latest && path.StartsWith(prefix, StringComparison.Ordinal) &&
            path.EndsWith(suffix, StringComparison.Ordinal) && path.Length > prefix.Length + suffix.Length &&
            ValidVersion(path[prefix.Length..^suffix.Length], out _);
    }

    private static async Task<HttpResponseMessage> Get(Uri initial, CancellationToken token)
    {
        Uri url = initial;
        for (int hop = 0; hop <= 5 && Allowed(url, initial); ++hop)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("Snapvik");
            request.Headers.AcceptEncoding.ParseAdd("identity");
            var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK) return response;
            using (response)
            {
                if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) ||
                    response.Headers.Location is not Uri location)
                    throw new HttpRequestException();
                url = new Uri(url, location);
            }
        }
        throw new HttpRequestException();
    }

    private static async Task<long> CopyLimited(Stream input, Stream output, long limit,
        IProgress<int> progress, CancellationToken token)
    {
        byte[] buffer = new byte[81920];
        long total = 0;
        int previous = 0;
        while (true)
        {
            int read = await input.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read == 0) return total;
            total += read;
            if (total > limit) throw new InvalidDataException();
            await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            int percent = (int)(total * 100 / limit);
            if (previous != percent) progress?.Report(percent);
            previous = percent;
        }
    }

    internal static Release Restore(string envelope)
    {
        if (string.IsNullOrEmpty(envelope) || envelope.Length > 4 * ((ManifestLimit + 2) / 3)) return null;
        try { return Verify(Convert.FromBase64String(envelope), PublicKey()); }
        catch (Exception) { return null; } // A corrupted local cache never supplies a download target.
    }

    internal static async Task<(Release Release, string Envelope)> Check(CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        using var response = await Get(Latest, token).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength > ManifestLimit) throw new InvalidDataException();
        using var body = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        await CopyLimited(body, buffer, ManifestLimit, null, token).ConfigureAwait(false);
        byte[] manifest = buffer.ToArray();
        return (Verify(manifest, PublicKey()), Convert.ToBase64String(manifest));
    }

    private static async Task Transfer(Release release, Stream input, Stream output, IProgress<int> progress, CancellationToken token)
    {
        if (await CopyLimited(input, output, release.Size, progress, token).ConfigureAwait(false) != release.Size)
            throw new InvalidDataException();
        await output.FlushAsync(token).ConfigureAwait(false);
        output.Position = 0;
        byte[] digest = await SHA256.HashDataAsync(output, token).ConfigureAwait(false);
        if (!CryptographicOperations.FixedTimeEquals(digest, Convert.FromHexString(release.Digest)))
            throw new InvalidDataException();
    }

    internal static async Task Download(Release release, string destination, IProgress<int> progress, CancellationToken cancellation)
    {
        // A portable running EXE is never replaced or launched. Only a new file selected by the user is allowed.
        if (!release.Available || !Path.IsPathFullyQualified(destination) || destination.StartsWith(@"\\", StringComparison.Ordinal) ||
            destination.AsSpan(2).Contains(':') || !Path.GetExtension(destination).Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
            File.Exists(destination)) throw new IOException();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var token = timeout.Token;
        using var response = await Get(release.Asset, token).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is long length && length != release.Size)
            throw new InvalidDataException();
        using var body = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await Save(release, body, destination, progress, token).ConfigureAwait(false);
    }

    private static async Task Save(Release release, Stream body, string destination, IProgress<int> progress, CancellationToken token)
    {
        var temp = Path.Combine(Path.GetDirectoryName(destination), $".Snapvik-{Guid.NewGuid():N}.part");
        bool created = false;
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, true))
            {
                created = true;
                await Transfer(release, body, file, progress, token).ConfigureAwait(false);
            }
            // Preserve Internet-zone warnings when saving from an application instead of a browser.
            const string zone = ":Zone.Identifier";
            string mark = $"[ZoneTransfer]\r\nZoneId=3\r\nHostUrl={release.Asset.AbsoluteUri}\r\n";
            await File.WriteAllTextAsync(temp + zone, mark, Encoding.ASCII, token).ConfigureAwait(false);
            if (await File.ReadAllTextAsync(temp + zone, token).ConfigureAwait(false) != mark) throw new IOException();
            token.ThrowIfCancellationRequested();
            File.Move(temp, destination, false);
            created = false;
        }
        finally
        {
            if (created) try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}

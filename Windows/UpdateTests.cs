using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CaptureApp;

internal static partial class UpdateFeed
{
    // Offline tests: real public key + signed fixture, then a different ephemeral key for edge cases.
    internal static void SelfTest()
    {
        static void Reject(Action action)
        {
            try { action(); }
            catch (Exception ex) when (ex is InvalidDataException or CryptographicException or JsonException or FormatException) { return; }
            throw new Exception("Invalid update was accepted.");
        }

        static void Simulate(Release release, byte[] input)
        {
            using var source = new MemoryStream(input);
            using var target = new MemoryStream();
            Transfer(release, source, target, null, CancellationToken.None).GetAwaiter().GetResult();
            if (!input.AsSpan().SequenceEqual(target.ToArray())) throw new Exception("Update transfer failed.");
        }

        var fixture = Resource("UpdateFixture.json");
        var trusted = PublicKey();
        var sample = Verify(fixture, trusted);
        byte[] file = "Snapvik update fixture\n"u8.ToArray();
        if (sample.Version != new Version(0, 0, 2) || sample.Version <= new Version(0, 0, 1) || sample.Available ||
            sample.Name != $"Snapvik-0.0.2-{Platform}.exe" ||
            sample.Asset.AbsoluteUri != Repository + "/releases/download/v0.0.2/" + sample.Name)
            throw new Exception("Signed fixture did not match its release.");
        Simulate(sample, file);
        if (Restore(Convert.ToBase64String(fixture)) != sample || Restore("not-a-manifest") != null)
            throw new Exception("Signed cache validation failed.");
        if (OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
            Task.Run(() => TestFile(sample, file)).GetAwaiter().GetResult();
        Reject(() => Simulate(sample, file[..^1]));
        Reject(() => Simulate(sample, [.. file, 0]));
        Reject(() => Simulate(sample, new byte[file.Length]));
        Reject(() => Verify(new byte[ManifestLimit + 1], trusted));

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] temporary = key.ExportSubjectPublicKeyInfo();
        byte[] Signed(string version = "65534.2.3", string name = null, long size = 23, string hash = null,
                      string notes = "Test", int schema = 1, bool altered = false)
        {
            var asset = new { name = name ?? $"Snapvik-{version}-{Platform}.exe", size, sha256 = hash ?? sample.Digest };
            var assets = new System.Collections.Generic.Dictionary<string, object> { [Platform] = asset };
            var payload = JsonSerializer.SerializeToUtf8Bytes(new { schema, version, notes, assets });
            var signature = key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
            if (altered) payload[^1] ^= 1;
            return JsonSerializer.SerializeToUtf8Bytes(new { payload, signature });
        }
        var newer = Verify(Signed(), temporary);
        if (!newer.Available || (sample with { Version = Current }).Available) throw new Exception("Update version comparison.");
        Reject(() => Verify(Signed(), trusted));
        Reject(() => Verify(fixture, temporary));
        Reject(() => Verify(Signed(altered: true), temporary));
        Reject(() => Verify(Signed(schema: 2), temporary));
        Reject(() => Verify(Signed(name: "../test.exe"), temporary));
        Reject(() => Verify(Signed(size: FileLimit + 1), temporary));
        Reject(() => Verify(Signed(size: 0), temporary));
        Reject(() => Verify(Signed(hash: new string('A', 64)), temporary));
        Reject(() => Verify(Signed(notes: new string('a', 4097)), temporary));
        foreach (var version in new[] { "01.2.3", "1.02.3", "1.2.03", "1.2.3+4", "1.2.3-beta", "1.2", "1.2.3.4",
                                         "1.2.3 ", "v1.2.3", "1.2.65535", "-1.0.0", "1.2.３" })
            Reject(() => Verify(Signed(version), temporary));

        if (!Allowed(new Uri(Repository + "/releases/download/v1.3.0/updates.json"), Latest) ||
            !Allowed(new Uri("https://release-assets.githubusercontent.com/github-production-release-asset/1/2?sign=3"), newer.Asset) ||
            !Allowed(newer.Asset, newer.Asset)) throw new Exception("Expected GitHub redirect blocked.");
        foreach (var uri in new[] { "http://github.com/samurainisa/Snapvik/releases/download/v1.3.0/updates.json",
                                     "https://github.com/other/releases/download/v1.3.0/updates.json",
                                     "https://release-assets.githubusercontent.com.example.org/github-production-release-asset/1/2",
                                     "https://other@github.com/samurainisa/Snapvik/releases/download/v1.3.0/updates.json",
                                     "https://release-assets.githubusercontent.com:8443/github-production-release-asset/1/2" })
            if (Allowed(new Uri(uri), Latest)) throw new Exception("Unexpected external redirect.");
    }

    // Exercise the same staging, verification, NTFS zone stream and rename as a real download.
    private static async Task TestFile(Release release, byte[] contents)
    {
        var folder = Directory.CreateTempSubdirectory("Snapvik-update-");
        try
        {
            string target = Path.Combine(folder.FullName, "fixture.txt");
            using var invalid = new MemoryStream(new byte[contents.Length]);
            try
            {
                await Save(release, invalid, target, null, CancellationToken.None);
                throw new Exception("Unexpected save of an invalid file.");
            }
            catch (InvalidDataException) { }
            if (folder.GetFiles().Length != 0) throw new Exception("Unverified file was retained.");

            using var source = new MemoryStream(contents);
            await Save(release, source, target, null, CancellationToken.None);
            string zone = File.ReadAllText(target + ":Zone.Identifier");
            if (!zone.Contains("ZoneId=3\r\n") || !zone.Contains("HostUrl=" + release.Asset.AbsoluteUri) ||
                !File.ReadAllBytes(target).AsSpan().SequenceEqual(contents) || folder.GetFiles().Length != 1)
                throw new Exception("Saved content or Mark of the Web was lost.");
        }
        finally { folder.Delete(true); }
    }
}

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Package = Briosa.LicensedProbes.SilentReleasePackage;

namespace Briosa.LicensedProbes.Tests;

/// <summary>In-memory fixtures only. No package contents are extracted or run.</summary>
public sealed class SilentReleasePackageTests
{
    [Fact]
    public void ChecksTheDigestAndExactCoordinatesWithoutConsumingTheCallersHandle()
    {
        var bytes = Archive();
        using var input = new MemoryStream(bytes);
        var expected = Digest(bytes);
        var package = Package.Verify(input, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        Assert.Equal(new Package(Package.HarnessRevision, expected), package);
        Assert.True(input.CanRead);
        Assert.Equal(Package.Artifact, $"briosa-0.14.0-sa-{ProbeTarget.SpatialAnalyzerTarget}-win-x64");
        Assert.Equal(40, Package.HarnessRevision.Length);
        Assert.StartsWith("sha256:", Package.InteropFingerprint, StringComparison.Ordinal);
        Assert.Equal(71, Package.InteropFingerprint.Length);
    }

    [Fact]
    public void DoesNotTrustEitherAChangedByteOrAPartialHash()
    {
        var bytes = Archive();
        var expected = Digest(bytes);
        var changed = bytes.ToArray();
        changed[100] ^= 1;
        using var input = new MemoryStream(changed);
        Assert.Null(Package.Verify(input, expected));
        using var actual = new MemoryStream(bytes);
        Assert.Null(Package.Verify(actual, expected[1..]));
        Assert.Null(Package.Verify(actual, expected[1..] + "!"));
        actual.Position = 1;
        Assert.Null(Package.Verify(actual, expected));
    }

    [Theory]
    [InlineData("schemaVersion", "4")]
    [InlineData("schemaVersion", "null")]
    [InlineData("artifactName", "\"wrong-root\"")]
    [InlineData("briosaVersion", "\"0.14.0-dev.2\"")]
    [InlineData("briosaVersion", "\"0.14.1\"")]
    [InlineData("sourceRevision", "\"0123456789012345678901234567890123456789\"")]
    [InlineData("sourceRevision", "null")]
    [InlineData("spatialAnalyzerTarget", "\"2025.1.0801.0\"")]
    [InlineData("interopFingerprint", "\"sha256:other\"")]
    [InlineData("protocolPackage", "\"Briosa\"")]
    [InlineData("runtimeIdentifier", "\"win-arm64\"")]
    [InlineData("selfContained", "false")]
    [InlineData("trimmed", "true")]
    [InlineData("spatialAnalyzerBundled", "true")]
    [InlineData("spatialAnalyzerLicenseRequired", "false")]
    [InlineData("compatibility", """{"major":3,"revision":3}""")]
    [InlineData("compatibility", """{"major":4,"revision":0}""")]
    [InlineData("compatibility", """{"major":4}""")]
    [InlineData("compatibility", """{"major":"4","revision":1}""")]
    [InlineData("compatibility", "[]")]
    public void WrongOrMissingReleaseMetadataIsRefusedEvenWithAMatchingDigest(string key, string json)
    {
        var manifest = Manifest();
        manifest[key] = JsonNode.Parse(json);
        Refused(Archive(manifest.ToJsonString()));
        Assert.True(manifest.Remove(key));
        Refused(Archive(manifest.ToJsonString()));
    }

    [Fact]
    public void RejectsMalformedOrAmbiguousCoordinates()
    {
        var text = Manifest().ToJsonString();
        Refused(Archive("{"));
        Refused(Archive("null"));
        Refused(Archive(""));
        Refused(Archive(new string(' ', 16384) + text));
        Refused(Archive("{\"BriosaVersion\":\"0.14.0\"," + text[1..]));
        Refused(Archive(text.Replace("\"major\":4", "\"Major\":4,\"major\":4", StringComparison.Ordinal)));
        Refused("damaged archive"u8.ToArray());
    }

    [Theory]
    [InlineData("manifest.json")]
    [InlineData("Briosa.Server.exe")]
    [InlineData("Briosa.Worker.exe")]
    public void NeedsEachPackageMemberExactlyOnce(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        Refused(Archive(skip: name));
        Refused(Archive(empty: name));
        Refused(Archive(extra: Package.Artifact + "/" + name));
        Refused(Archive(extra: Package.Artifact + "/" + name.ToUpperInvariant()));
    }

    [Theory]
    [InlineData("../Briosa.Worker.exe")]
    [InlineData("more/../Briosa.Worker.exe")]
    [InlineData("./Briosa.Server.exe")]
    [InlineData("/manifest.json")]
    [InlineData("manifest.json.")]
    [InlineData("Briosa.Worker.exe ")]
    [InlineData("more\\manifest.json")]
    [InlineData("manifest.json:data")]
    public void RejectsAmbiguousMemberPaths(string path)
    {
        Refused(Archive(extra: Package.Artifact + "/" + path));
    }

    [Fact]
    public void RejectsAnotherRootAndTheOtherProductsManifest()
    {
        Refused(Archive(extra: "unexpected/manifest.json"));
        var manifest = Manifest();
        manifest["spatialAnalyzerTarget"] = Package.Target.StartsWith("2026", StringComparison.Ordinal)
            ? "2024.1.0508.5" : "2026.1.0529.7";
        Refused(Archive(manifest.ToJsonString()));
    }

    private static void Refused(byte[] bytes)
    {
        using var input = new MemoryStream(bytes);
        Assert.Null(Package.Verify(input, Digest(bytes)));
    }

    private static JsonObject Manifest() => new()
    {
        ["schemaVersion"] = 3,
        ["compatibility"] = new JsonObject { ["major"] = 4, ["revision"] = 1 },
        ["artifactName"] = $"briosa-0.14.0-sa-{ProbeTarget.SpatialAnalyzerTarget}-win-x64",
        ["briosaVersion"] = "0.14.0",
        ["sourceRevision"] = Package.HarnessRevision,
        ["spatialAnalyzerTarget"] = ProbeTarget.SpatialAnalyzerTarget,
        ["interopFingerprint"] = Package.InteropFingerprint,
        ["runtimeIdentifier"] = "win-x64",
        ["protocolPackage"] = "briosa",
        ["selfContained"] = true,
        ["trimmed"] = false,
        ["spatialAnalyzerBundled"] = false,
        ["spatialAnalyzerLicenseRequired"] = true
    };

    internal static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    internal static byte[] Archive(string? manifest = null, string? skip = null, string? empty = null, string? extra = null)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in new[] { "manifest.json", "Briosa.Server.exe", "Briosa.Worker.exe", "metadata/readme.txt" })
            {
                if (name == skip)
                    continue;
                using var stream = archive.CreateEntry(Package.Artifact + "/" + name).Open();
                if (name != empty)
                    stream.Write(Encoding.UTF8.GetBytes(name == "manifest.json" ? manifest ?? Manifest().ToJsonString() : "fixture"));
            }
            if (extra is not null)
                archive.CreateEntry(extra);
        }
        return buffer.ToArray();
    }
}

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Briosa.Server.Services;

namespace Briosa.LicensedProbes;

/// <summary>
/// The maintainer supplies the independently verified digest. Keep the archive open for the
/// session. The operator also checks the running installation against this archive before Connect.
/// </summary>
internal sealed record SilentReleasePackage(string Revision, string Sha256)
{
    public const string Version = "0.14.0";
    public const string Target = ProbeTarget.SpatialAnalyzerTarget;
    public const string InteropFingerprint = BuildIdentityProvider.InteropFingerprint;
    public const string Artifact = "briosa-" + Version + "-sa-" + Target + "-win-x64";

    public static string HarnessRevision => ServerBuildIdentity.SourceRevision;

    public static SilentReleasePackage? Verify(Stream input, string expectedHash)
    {
        ArgumentNullException.ThrowIfNull(input);
        try
        {
            return CheckArchive(input, expectedHash);
        }
        catch (Exception error) when (error is InvalidDataException or JsonException or InvalidOperationException or
            KeyNotFoundException or FormatException or IOException)
        {
            return null;
        }
    }

    private static SilentReleasePackage? CheckArchive(Stream input, string expectedHash)
    {
        var revision = HarnessRevision;
        if (revision.Length != 40 || !revision.All(char.IsAsciiHexDigitLower) ||
            !input.CanSeek || input.Position != 0 || expectedHash.Length != 64 || !expectedHash.All(char.IsAsciiHexDigit))
            return null;

        var digest = Convert.ToHexString(SHA256.HashData(input));
        if (!string.Equals(digest, expectedHash, StringComparison.OrdinalIgnoreCase))
            return null;

        input.Position = 0;
        using var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName;
            if (!name.StartsWith(Artifact + "/", StringComparison.Ordinal) || !paths.Add(name) ||
                name.Contains('\\', StringComparison.Ordinal) || name.Contains(':', StringComparison.Ordinal) ||
                name.Split('/').Any(static p => p.Length == 0 || p[^1] is ' ' or '.'))
                return null;
        }

        var manifest = archive.GetEntry(Artifact + "/manifest.json");
        if (manifest is not { Length: > 0 and <= 16384 } ||
            archive.GetEntry(Artifact + "/Briosa.Server.exe") is not { Length: > 0 } ||
            archive.GetEntry(Artifact + "/Briosa.Worker.exe") is not { Length: > 0 })
            return null;

        using var source = manifest.Open();
        using var document = JsonDocument.Parse(source);
        var root = document.RootElement;
        if (!UniqueProperties(root) || !root.TryGetProperty("compatibility", out var contract) ||
            !UniqueProperties(contract) || contract.GetProperty("major").GetInt32() != 4 ||
            contract.GetProperty("revision").GetInt32() != 0 || root.GetProperty("schemaVersion").GetInt32() != 3 ||
            root.GetProperty("artifactName").GetString() != Artifact ||
            root.GetProperty("briosaVersion").GetString() != Version ||
            root.GetProperty("sourceRevision").GetString() != revision ||
            root.GetProperty("spatialAnalyzerTarget").GetString() != Target ||
            root.GetProperty("interopFingerprint").GetString() != InteropFingerprint ||
            root.GetProperty("protocolPackage").GetString() != "briosa" ||
            root.GetProperty("runtimeIdentifier").GetString() != "win-x64" ||
            !root.GetProperty("selfContained").GetBoolean() || root.GetProperty("trimmed").GetBoolean() ||
            root.GetProperty("spatialAnalyzerBundled").GetBoolean() ||
            !root.GetProperty("spatialAnalyzerLicenseRequired").GetBoolean())
            return null;

        return new(revision, digest);
    }

    private static bool UniqueProperties(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
            return false;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return value.EnumerateObject().All(property => names.Add(property.Name));
    }
}

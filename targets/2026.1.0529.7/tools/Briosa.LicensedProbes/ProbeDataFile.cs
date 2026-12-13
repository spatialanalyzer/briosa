using System.Globalization;
using System.Security.Cryptography;

namespace Briosa.LicensedProbes;

/// <summary>What a frame-set text file is before the step that names it (probes 54 and 55).</summary>
internal enum ProbeDataFileRole
{
    // The file does not exist; SpatialAnalyzer may write it (an export).
    AbsentBefore,

    // The harness writes its own fixed lines right before the step (an import of a harness file).
    HarnessWritten,

    // An earlier export step of the same run was to write it (an import of that export).
    ProducedEarlier
}

internal enum ProbeDataFilePreparation
{
    Ready,

    // A file an earlier step was to produce is absent or empty: the step is not sent, the run goes on.
    NotProduced,

    // The harness could not prepare the file: the step is not sent and the run stops.
    Failed
}

/// <summary>
/// Probes 54 and 55: the content of one control export, kept in memory as a hash, so that a
/// later export can record whether it wrote the same bytes. Only the comparison is recorded.
/// </summary>
internal sealed class ProbeDataFileControl
{
    private byte[]? _hash;

    public void Capture(byte[]? hash) => _hash = hash;

    public string Compare(byte[]? hash) =>
        _hash is null ? "no-control" : hash is null ? "unreadable" : Observations.Flag(hash.AsSpan().SequenceEqual(_hash));
}

/// <summary>
/// Probes 54 and 55: one text file that an Export ASCII Frame Set or Import ASCII: Predefined
/// Frame Set Formats request names, in a directory the harness creates for the run. Right
/// before the step the session prepares it according to its role. After the step the session
/// adds to the step's observations whether the file exists, whether it was created or its
/// content changed (compared by hash in memory), how many lines with content it has, and, for an
/// export compared with the control export, whether both wrote the same bytes. The path and
/// the content are never recorded.
/// </summary>
internal sealed class ProbeDataFile
{
    // Larger files are not read for their line count; the harness's own frame sets hold three frames.
    public const int MaximumCountedBytes = 1024 * 1024;

    private readonly IReadOnlyList<string> _harnessLines;
    private readonly ProbeDataFileControl? _captures;
    private readonly ProbeDataFileControl? _comparesWith;
    private byte[]? _hashBefore;

    private ProbeDataFile(
        ProbeFileArea area, string path, ProbeDataFileRole role, IReadOnlyList<string> harnessLines,
        ProbeDataFileControl? captures, ProbeDataFileControl? comparesWith)
    {
        Area = area;
        Path = path;
        Role = role;
        _harnessLines = harnessLines;
        _captures = captures;
        _comparesWith = comparesWith;
    }

    public ProbeFileArea Area { get; }

    public string Path { get; }

    public ProbeDataFileRole Role { get; }

    /// <summary>True when the step's observations compare this export with the control export.</summary>
    public bool ComparesWithControl => _comparesWith is not null;

    /// <summary>A file that does not exist before the step. It may be the control export or be compared with it.</summary>
    public static ProbeDataFile AbsentBefore(
        ProbeFileArea area, string fileName, ProbeDataFileControl? captures = null, ProbeDataFileControl? comparesWith = null)
    {
        ArgumentNullException.ThrowIfNull(area);
        if (captures is not null && comparesWith is not null)
        {
            throw new ArgumentException("A file is the control export or is compared with it, never both.", nameof(comparesWith));
        }

        return new(area, area.FilePath(fileName), ProbeDataFileRole.AbsentBefore, [], captures, comparesWith);
    }

    /// <summary>A file the harness writes right before the step, from its own fixed lines.</summary>
    public static ProbeDataFile HarnessWritten(ProbeFileArea area, string fileName, IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(area);
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count == 0 || lines.Any(static line => string.IsNullOrWhiteSpace(line) || line.Contains('\n', StringComparison.Ordinal)))
        {
            throw new ArgumentException("A harness file needs at least one line, and every line needs content.", nameof(lines));
        }

        return new(area, area.FilePath(fileName), ProbeDataFileRole.HarnessWritten, [.. lines], null, null);
    }

    /// <summary>The file an earlier export step of the same run names, read by a later import step.</summary>
    public static ProbeDataFile ProducedBy(ProbeDataFile export)
    {
        ArgumentNullException.ThrowIfNull(export);
        if (export.Role != ProbeDataFileRole.AbsentBefore)
        {
            throw new ArgumentException("Only a file that an export step may write can be read back later.", nameof(export));
        }

        return new(export.Area, export.Path, ProbeDataFileRole.ProducedEarlier, [], null, null);
    }

    /// <summary>Prepares the file for its step. Anything but Ready means the step is never sent.</summary>
    public ProbeDataFilePreparation Prepare()
    {
        try
        {
            switch (Role)
            {
                case ProbeDataFileRole.AbsentBefore:
                    Area.EnsureCreated();
                    return File.Exists(Path) ? ProbeDataFilePreparation.Failed : ProbeDataFilePreparation.Ready;
                case ProbeDataFileRole.HarnessWritten:
                    Area.EnsureCreated();
                    if (File.Exists(Path))
                    {
                        return ProbeDataFilePreparation.Failed;
                    }

                    File.WriteAllText(Path, string.Join('\n', _harnessLines) + "\n");
                    _hashBefore = Hash(Path);
                    return ProbeDataFilePreparation.Ready;
                default:
                    if (!File.Exists(Path) || new FileInfo(Path).Length == 0)
                    {
                        return ProbeDataFilePreparation.NotProduced;
                    }

                    _hashBefore = Hash(Path);
                    return ProbeDataFilePreparation.Ready;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return ProbeDataFilePreparation.Failed;
        }
    }

    /// <summary>The flags and the count this file adds to its step's observations. Never a path or content.</summary>
    public IReadOnlyDictionary<string, string> Observe()
    {
        var exists = File.Exists(Path);
        byte[]? hash = null;
        var lines = "0";
        if (exists)
        {
            try
            {
                hash = Hash(Path);
                lines = CountLines(Path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                lines = "unreadable";
            }
        }

        var existedBefore = Role != ProbeDataFileRole.AbsentBefore;
        var changed = !exists
            ? Observations.Flag(existedBefore)
            : !existedBefore
                ? Observations.Flag(true)
                : hash is null ? "unreadable" : Observations.Flag(_hashBefore is null || !hash.AsSpan().SequenceEqual(_hashBefore));
        var observations = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["data_file_exists_after"] = Observations.Flag(exists),
            ["data_file_created_or_changed"] = changed,
            ["data_file_content_lines"] = lines
        };
        _captures?.Capture(hash);
        if (_comparesWith is not null)
        {
            observations["data_file_equals_control"] = exists ? _comparesWith.Compare(hash) : Observations.Flag(false);
        }

        return observations;
    }

    // Lines that hold anything but white space. A file over the limit is not read.
    private static string CountLines(string path)
    {
        if (new FileInfo(path).Length > MaximumCountedBytes)
        {
            return "over-limit";
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        var count = 0;
        while (reader.ReadLine() is { } line)
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                count++;
            }
        }

        return count.ToString(CultureInfo.InvariantCulture);
    }

    private static byte[] Hash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return SHA256.HashData(stream);
    }
}

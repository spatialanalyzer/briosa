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

    // A file an earlier step was to produce was not seen written by that step (absent, without
    // content, over the size limit, unreadable, or its step did not succeed), and is still as
    // that step's observation saw it: the step is not sent, the run goes on.
    NotProduced,

    // The file is not what the earlier step's observation saw: it appeared, went away, or its
    // size or content changed since. The step is not sent and the run stops.
    ChangedSinceProduced,

    // The harness could not prepare the file: the step is not sent and the run stops.
    Failed
}

/// <summary>
/// Probes 54 and 55: the content of one control export, kept in memory as a hash, so that a
/// later export can record whether it wrote the same bytes. Only the comparison is recorded.
/// The hash is captured only from an export that succeeded and wrote content.
/// </summary>
internal sealed class ProbeDataFileControl
{
    private byte[]? _hash;

    public void Capture(byte[] hash)
    {
        ArgumentNullException.ThrowIfNull(hash);
        _hash = hash;
    }

    public string Compare(byte[]? hash) =>
        _hash is null ? "no-control" : hash is null ? "unreadable" : Observations.Flag(hash.AsSpan().SequenceEqual(_hash));
}

/// <summary>
/// Probes 54 and 55: one text file that an Export ASCII Frame Set or Import ASCII: Predefined
/// Frame Set Formats request names, in a directory the harness creates for the run. Right
/// before the step the session prepares it according to its role. After the step the session
/// adds to the step's observations whether the file exists, whether it was created or its
/// content changed (compared by hash in memory), how many lines with content it has, and, for
/// an export, whether the step wrote it, whether its fields are the known ones where the
/// harness knows the layout's form, and whether it equals the control export.
///
/// A file is read once, and never more than the size limit: the size is checked before a byte
/// is read or hashed. What an export's observation saw (presence, size and SHA-256) is kept in
/// memory, and the import that names the file is sent only when the file is still exactly
/// that, and was seen written with content. The path, the content and the hash are never
/// recorded.
/// </summary>
internal sealed class ProbeDataFile
{
    // A larger file is not read, hashed or sent to an import; the harness's own frame sets hold three frames.
    public const int MaximumCountedBytes = 1024 * 1024;

    private readonly IReadOnlyList<string> _harnessLines;
    private readonly ProbeDataFileControl? _captures;
    private readonly ProbeDataFileControl? _comparesWith;
    private readonly Func<byte[], IReadOnlyDictionary<string, string>>? _fields;
    private readonly ProbeDataFile? _producer;
    private byte[]? _hashBefore;
    private Seen? _seen;

    private ProbeDataFile(
        ProbeFileArea area, string path, ProbeDataFileRole role, IReadOnlyList<string> harnessLines,
        ProbeDataFileControl? captures, ProbeDataFileControl? comparesWith,
        Func<byte[], IReadOnlyDictionary<string, string>>? fields, ProbeDataFile? producer)
    {
        Area = area;
        Path = path;
        Role = role;
        _harnessLines = harnessLines;
        _captures = captures;
        _comparesWith = comparesWith;
        _fields = fields;
        _producer = producer;
    }

    private enum Content
    {
        Absent,
        Read,
        OverLimit,
        Unreadable
    }

    // One look at the file: whether it is there, its size, and, when it was read, its hash and
    // its count of lines with content. The bytes are kept only for the caller of the read.
    private sealed record Seen(Content Content, long Length, byte[]? Hash, int Lines, bool WrittenByStep);

    public ProbeFileArea Area { get; }

    public string Path { get; }

    public ProbeDataFileRole Role { get; }

    /// <summary>True when the step's observations compare this export with the control export.</summary>
    public bool ComparesWithControl => _comparesWith is not null;

    /// <summary>True when the step's observations compare this export's fields with the known frames.</summary>
    public bool ChecksFields => _fields is not null;

    /// <summary>
    /// A file that does not exist before the step. It may be the control export or be compared
    /// with it. <paramref name="fields"/> gives the verdict on its content for a layout whose
    /// form the harness knows; it is called only for content the step was seen to write.
    /// </summary>
    public static ProbeDataFile AbsentBefore(
        ProbeFileArea area, string fileName, ProbeDataFileControl? captures = null, ProbeDataFileControl? comparesWith = null,
        Func<byte[], IReadOnlyDictionary<string, string>>? fields = null)
    {
        ArgumentNullException.ThrowIfNull(area);
        if (captures is not null && comparesWith is not null)
        {
            throw new ArgumentException("A file is the control export or is compared with it, never both.", nameof(comparesWith));
        }

        return new(area, area.FilePath(fileName), ProbeDataFileRole.AbsentBefore, [], captures, comparesWith, fields, null);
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

        return new(area, area.FilePath(fileName), ProbeDataFileRole.HarnessWritten, [.. lines], null, null, null, null);
    }

    /// <summary>The file an earlier export step of the same run names, read by a later import step.</summary>
    public static ProbeDataFile ProducedBy(ProbeDataFile export)
    {
        ArgumentNullException.ThrowIfNull(export);
        if (export.Role != ProbeDataFileRole.AbsentBefore)
        {
            throw new ArgumentException("Only a file that an export step may write can be read back later.", nameof(export));
        }

        return new(export.Area, export.Path, ProbeDataFileRole.ProducedEarlier, [], null, null, null, export);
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
                    _hashBefore = Look(out _).Hash;
                    return _hashBefore is null ? ProbeDataFilePreparation.Failed : ProbeDataFilePreparation.Ready;
                default:
                    return PrepareProduced();
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return ProbeDataFilePreparation.Failed;
        }
    }

    // The file must still be exactly what its export's observation saw. Only then does it
    // matter whether that export was seen to write content.
    private ProbeDataFilePreparation PrepareProduced()
    {
        // The export's observation never happened: nothing is known about the file.
        if (_producer?._seen is not { } produced)
        {
            return ProbeDataFilePreparation.NotProduced;
        }

        // Presence and size first, without reading: a file that grew past the limit is not read.
        var exists = File.Exists(Path);
        if (exists != (produced.Content != Content.Absent) || (exists && new FileInfo(Path).Length != produced.Length))
        {
            return ProbeDataFilePreparation.ChangedSinceProduced;
        }

        if (!produced.WrittenByStep || produced.Hash is null)
        {
            return ProbeDataFilePreparation.NotProduced;
        }

        var now = Look(out _);
        if (now.Hash is null || now.Length != produced.Length || !now.Hash.AsSpan().SequenceEqual(produced.Hash))
        {
            return ProbeDataFilePreparation.ChangedSinceProduced;
        }

        _hashBefore = now.Hash;
        return ProbeDataFilePreparation.Ready;
    }

    /// <summary>
    /// The flags and the count this file adds to its step's observations. Never a path, content
    /// or a hash. <paramref name="stepSucceeded"/> says whether the step succeeded with MP code
    /// 2: an export's file is attributed to the step only then.
    /// </summary>
    public IReadOnlyDictionary<string, string> Observe(bool stepSucceeded)
    {
        var seen = Look(out var bytes);
        var exists = seen.Content != Content.Absent;
        var existedBefore = Role != ProbeDataFileRole.AbsentBefore;
        var changed = !exists
            ? Observations.Flag(existedBefore)
            : !existedBefore || seen.Content == Content.OverLimit
                ? Observations.Flag(true)
                : seen.Hash is null ? "unreadable" : Observations.Flag(_hashBefore is null || !seen.Hash.AsSpan().SequenceEqual(_hashBefore));
        var observations = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["data_file_exists_after"] = Observations.Flag(exists),
            ["data_file_created_or_changed"] = changed,
            ["data_file_content_lines"] = seen.Content switch
            {
                Content.OverLimit => "over-limit",
                Content.Unreadable => "unreadable",
                _ => Observations.Count(seen.Lines)
            }
        };
        if (Role != ProbeDataFileRole.AbsentBefore)
        {
            return observations;
        }

        // An export. A step that did not succeed wrote nothing the record attributes to it,
        // whatever is on disk, and none of its hypotheses is evaluated. A step that succeeded
        // wrote the file when it is there, was read, and has a line with content.
        var written = stepSucceeded && seen is { Content: Content.Read, Lines: > 0 };
        observations["data_file_written_by_step"] = !stepSucceeded ? "not-attributed"
            : seen.Content is Content.OverLimit or Content.Unreadable ? "unverified"
            : Observations.Flag(written);
        if (!stepSucceeded)
        {
            observations[Observations.FixtureComparison] = Observations.Inconclusive;
        }

        _seen = seen with { WrittenByStep = written };
        if (written && _fields is not null)
        {
            foreach (var (key, value) in _fields(bytes!))
            {
                observations[key] = value;
            }
        }

        if (written)
        {
            _captures?.Capture(seen.Hash!);
        }

        if (_comparesWith is not null)
        {
            observations["data_file_equals_control"] = seen.Content == Content.Unreadable ? "unreadable"
                : written ? _comparesWith.Compare(seen.Hash)
                : "not-compared";
        }

        return observations;
    }

    // One bounded read. The size is checked before anything is read, and the read itself stops
    // at the limit, so a file that grows while it is read is not read further.
    private Seen Look(out byte[]? bytes)
    {
        bytes = null;
        if (!File.Exists(Path))
        {
            return new(Content.Absent, 0, null, 0, false);
        }

        long length;
        try
        {
            length = new FileInfo(Path).Length;
            if (length > MaximumCountedBytes)
            {
                return new(Content.OverLimit, length, null, 0, false);
            }

            using var stream = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buffer = new byte[MaximumCountedBytes + 1];
            var total = 0;
            int read;
            while (total < buffer.Length && (read = stream.Read(buffer, total, buffer.Length - total)) > 0)
            {
                total += read;
            }

            if (total > MaximumCountedBytes)
            {
                return new(Content.OverLimit, total, null, 0, false);
            }

            bytes = buffer[..total];
            return new(Content.Read, total, SHA256.HashData(bytes), CountLines(bytes), false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            bytes = null;
            return new(Content.Unreadable, SizeOrZero(), null, 0, false);
        }
    }

    private long SizeOrZero()
    {
        try
        {
            return new FileInfo(Path).Length;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    // Lines that hold anything but white space.
    private static int CountLines(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes));
        var count = 0;
        while (reader.ReadLine() is { } line)
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                count++;
            }
        }

        return count;
    }
}

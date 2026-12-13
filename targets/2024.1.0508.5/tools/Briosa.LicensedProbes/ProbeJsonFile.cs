using System.Globalization;
using System.Security.Cryptography;

namespace Briosa.LicensedProbes;

/// <summary>
/// Probe 40: the directory that holds the harness's JSON files for one plan. Its name is new
/// for every plan, so the harness creates it itself and never touches a file it did not make.
/// Nothing is created until the first JSON step is about to be sent; a dry run creates nothing.
/// The path is never printed or recorded.
/// </summary>
internal sealed class ProbeFileArea
{
    public const string DirectoryPrefix = "briosa-probe-40-";

    private bool _created;

    private ProbeFileArea(string directory) => DirectoryPath = directory;

    public string DirectoryPath { get; }

    /// <summary>True once this run created the directory; a run that sent no file step made none.</summary>
    public bool Created => _created;

    /// <summary>A new area under the operator's temporary folder, with a name no earlier run used.</summary>
    public static ProbeFileArea Create() =>
        new(Path.Combine(Path.GetTempPath(), DirectoryPrefix + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)));

    // Probes 54 and 55 (session 6): the frame-set text files have a directory of their own.
    public const string FrameSetDirectoryPrefix = "briosa-probe-54-";

    /// <summary>A new area for the frame-set files of probes 54 and 55, with a name no earlier run used.</summary>
    public static ProbeFileArea CreateForFrameSets() =>
        new(Path.Combine(Path.GetTempPath(), FrameSetDirectoryPrefix + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)));

    /// <summary>An area in a directory the caller chose (portable tests only).</summary>
    internal static ProbeFileArea At(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        return new(directory);
    }

    public string FilePath(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        if (!string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal))
        {
            throw new ArgumentException("A probe JSON file name has no directory part.", nameof(fileName));
        }

        return Path.Combine(DirectoryPath, fileName);
    }

    // Created once, and only if it did not exist: an existing directory is not the harness's own.
    internal void EnsureCreated()
    {
        if (_created)
        {
            return;
        }

        if (Directory.Exists(DirectoryPath))
        {
            throw new IOException("The probe file directory already exists.");
        }

        Directory.CreateDirectory(DirectoryPath);
        _created = true;
    }
}

/// <summary>
/// Probe 40: one JSON file that a Generate General Mesh request names. Right before the step
/// is sent the session prepares it: the file is either absent, or the harness writes its own
/// fixed content. After the step the session adds two flags to the step's observations:
/// whether the file exists, and whether it was created or its content changed (compared by
/// hash in memory). The path and the content are never recorded.
/// </summary>
internal sealed class ProbeJsonFile
{
    // Valid JSON that the harness writes itself; it holds no value from the job.
    public const string HarnessContent = "{}\n";

    private byte[]? _hashBefore;

    public ProbeJsonFile(ProbeFileArea area, string fileName, bool harnessWritesBefore)
    {
        ArgumentNullException.ThrowIfNull(area);
        Area = area;
        Path = area.FilePath(fileName);
        HarnessWritesBefore = harnessWritesBefore;
    }

    public ProbeFileArea Area { get; }

    public string Path { get; }

    /// <summary>True: the file exists before the step with the harness's content. False: it does not exist.</summary>
    public bool HarnessWritesBefore { get; }

    /// <summary>Prepares the file; false when the harness could not, and then the step is never sent.</summary>
    public bool TryPrepare()
    {
        try
        {
            Area.EnsureCreated();
            if (HarnessWritesBefore)
            {
                File.WriteAllText(Path, HarnessContent);
                _hashBefore = Hash(Path);
            }
            else if (File.Exists(Path))
            {
                return false;
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The flags this file adds to its step's observations. Never a path or content.</summary>
    public IReadOnlyDictionary<string, string> Observe()
    {
        var exists = File.Exists(Path);
        string changed;
        if (!exists)
        {
            changed = Observations.Flag(HarnessWritesBefore);
        }
        else if (!HarnessWritesBefore)
        {
            changed = Observations.Flag(true);
        }
        else
        {
            try
            {
                changed = Observations.Flag(_hashBefore is null || !Hash(Path).AsSpan().SequenceEqual(_hashBefore));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                changed = "unreadable";
            }
        }

        return Observations.Of(
            ("json_file_exists_after", Observations.Flag(exists)),
            ("json_file_created_or_changed", changed));
    }

    private static byte[] Hash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return SHA256.HashData(stream);
    }
}

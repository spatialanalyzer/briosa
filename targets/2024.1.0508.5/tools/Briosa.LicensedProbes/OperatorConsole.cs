using System.Globalization;
using System.Text;

namespace Briosa.LicensedProbes;

/// <summary>
/// Operator checkpoints through files, so a licensed run can execute in a
/// background shell while the operator watches SpatialAnalyzer. At each
/// checkpoint the harness writes a request file into the checkpoint directory,
/// prints its name, and sends nothing until the operator writes the matching
/// response file. The response is one line from the closed vocabulary of
/// <see cref="OperatorObservationText"/>; no dialog text is ever written.
/// Console lines name files only, never their directory.
/// </summary>
internal sealed class FileOperatorConsole : IOperatorConsole
{
    public const string DirectoryName = "checkpoints";
    public const string RequestSuffix = ".request.txt";
    public const string ResponseSuffix = ".response.txt";

    // Created by the operator at any time, in the checkpoint directory, when SpatialAnalyzer
    // shows a license prompt (#402). Only its existence is read, never its content.
    public const string LicenseAbortFileName = "license-prompt-abort.signal";

    // Created by the operator at any time, in the checkpoint directory, when SpatialAnalyzer
    // shows another unexpected prompt or dialog, or a step hangs (session 6, #573). Only
    // its existence is read, never its content.
    public const string OperatorStopFileName = "operator-stop.signal";

    private readonly string _directory;
    private readonly TextWriter _output;
    private readonly TimeSpan _timeout;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _pollInterval;
    private int _sequence;

    public FileOperatorConsole(string directory, TextWriter output, TimeSpan timeout, TimeProvider clock, TimeSpan? pollInterval = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(clock);
        _directory = directory;
        _output = output;
        _timeout = timeout;
        _clock = clock;
        _pollInterval = pollInterval ?? TimeSpan.FromSeconds(1);

        // The directory exists from the start, so the license-abort signal can be created at once.
        Directory.CreateDirectory(_directory);
        LicenseAbort = LicenseAbortSignal.ForFile(Path.Combine(_directory, LicenseAbortFileName));
        Write($"LICENSE PROMPT: if SpatialAnalyzer shows one at any time, create {DirectoryName}\\{LicenseAbortFileName} " +
            "inside the --output-directory folder. The harness stops at its next check of the signal, not when the file " +
            "appears: an action whose check had already passed may still be sent, and nothing already sent is recalled. " +
            "After that check nothing more is sent, started or terminated. The same bounded wait applies to both signals. Ctrl+C instead " +
            "cancels and lets the run clean up.");

        // The wait for a step in flight is never longer than the operator's own timeout.
        var pendingWait = timeout < OperatorStopSignal.MaximumPendingWait ? timeout : OperatorStopSignal.MaximumPendingWait;
        OperatorStop = OperatorStopSignal.ForFile(Path.Combine(_directory, OperatorStopFileName), _pollInterval, pendingWait);
        Write(string.Create(CultureInfo.InvariantCulture,
            $"OPERATOR STOP: for other unexpected prompts, dialogs or hangs, do not click, type or " +
            $"dismiss anything and copy no text: create {DirectoryName}\\{OperatorStopFileName} inside the --output-directory folder. " +
            $"The harness looks for it while it starts, before each step is sent, while a step is pending, while a checkpoint waits and during shutdown. From then on " +
            $"nothing more is sent, started or terminated. After either signal the harness waits at most {pendingWait.TotalSeconds:0.###} s for pending startup or a step: " +
            $"if it returns, its own outcome is recorded; if not, its completion is recorded as unknown. It is never sent again."));
    }

    public LicenseAbortSignal LicenseAbort { get; }

    public OperatorStopSignal OperatorStop { get; }

    /// <summary>Where the operator creates the license-abort signal for a run writing to this output directory.</summary>
    public static string LicenseAbortPath(string outputDirectory) => Path.Combine(outputDirectory, DirectoryName, LicenseAbortFileName);

    public void Dispatching(ProbeStep step, int ordinal, int count)
    {
        ArgumentNullException.ThrowIfNull(step);
        Write(string.Create(CultureInfo.InvariantCulture,
            $"[{ordinal:D3}/{count:D3}] {step.Id} (probe {step.Probe}): dispatched at {_clock.GetUtcNow():HH:mm:ss}Z."));
        if (step.ExpectedStall is not null)
        {
            Write(string.Create(CultureInfo.InvariantCulture,
                $"PLANNED STALL {step.Id}: do not dismiss the SpatialAnalyzer dialog this step opens. Leave it open until this step returns " +
                $"(its deadline is {step.ClientTimeout?.TotalSeconds ?? 0:0} s; in the public phase the server's quick budget ends it first)."));
        }
    }

    public void Completed(ProbeStep step, int ordinal, int count, ProbeOutcome outcome, long elapsedMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(outcome);
        var code = outcome.MpResultCode?.ToString(CultureInfo.InvariantCulture) ?? "none";
        Write(string.Create(CultureInfo.InvariantCulture,
            $"[{ordinal:D3}/{count:D3}] {step.Id}: {outcome.Kind}, MP code {code}, {elapsedMilliseconds} ms."));
    }

    public async Task<string?> CheckpointAsync(ProbeStep step, OperatorCheckpoint timing, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(step);
        var name = string.Create(CultureInfo.InvariantCulture, $"{++_sequence:D3}-{step.Id}-{TimingName(timing)}");
        // A numbered file alone can be answered before the operator sees
        // the request. Reveal this checkpoint's unique name in its request.
        var scratch = step.ChecksScratchJob;
        var responseName = scratch ? $"{name}-{Guid.NewGuid():N}{ResponseSuffix}" : name + ResponseSuffix;
        var response = Path.Combine(_directory, responseName);
        var started = _clock.GetTimestamp();
        try
        {
            Directory.CreateDirectory(_directory);
            if (scratch && Directory.EnumerateFileSystemEntries(_directory, name + "*" + ResponseSuffix).Any())
            {
                Write($"OPERATOR CHECKPOINT {name}: a response predates the request. Nothing more is sent.");
                return null;
            }

            var request = new StreamWriter(
                new FileStream(Path.Combine(_directory, name + RequestSuffix), FileMode.CreateNew, FileAccess.Write), new UTF8Encoding(false));
            await using (request.ConfigureAwait(false))
            {
                await request.WriteAsync(Instruction(step, timing, responseName)).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // An existing or unwritable request file: the checkpoint cannot be asked, so it is
            // unanswered and nothing more is sent. The step's own outcome stays in the record,
            // and the message names no path.
            Write($"OPERATOR CHECKPOINT {name}: its request file could not be written; nothing more is sent.");
            return null;
        }

        var instruction = scratch
            ? $"Follow the request, close the temporary file and rename it to {responseName}."
            : $"Write one line to {responseName}: {(ProbeCatalog.IsSessionSix(step) ? "none or license-prompt-abort" : "none, dialog-seen, dialog-dismissed or license-prompt-abort")}.";
        Write($"OPERATOR CHECKPOINT {name}: {(timing == OperatorCheckpoint.Before ? "before dispatch of" : "after the result of")} {step.Id}. {instruction}");
        var deadline = _clock.GetUtcNow() + _timeout;
        var refused = 0;
        while (true)
        {
            if (LicenseAbort.Raised)
            {
                Write($"OPERATOR CHECKPOINT {name}: license prompt signalled; nothing more is sent.");
                return OperatorObservationText.LicensePromptAbort;
            }

            // The operator's stop signal ends the wait without an answer: nothing is asked again.
            if (OperatorStop.Raised)
            {
                Write($"OPERATOR CHECKPOINT {name}: operator stop signalled; nothing more is sent.");
                return null;
            }

            if (scratch)
            {
                var answer = _clock.GetElapsedTime(started) < _timeout ? ReadScratchAnswer(response) : null;
                // A poll or the read itself can overrun the deadline. A late
                // answer cannot release a call, even if the wall clock moves.
                if (LicenseAbort.Raised)
                    return OperatorObservationText.LicensePromptAbort;
                if (OperatorStop.Raised || cancellationToken.IsCancellationRequested)
                    return null;
                if (_clock.GetElapsedTime(started) >= _timeout)
                {
                    Write($"OPERATOR CHECKPOINT {name}: not answered in time. Nothing more is sent.");
                    return null;
                }

                if (answer is not null)
                {
                    if (!OperatorObservationText.TryNormalize(answer, step, timing, out var observation))
                    {
                        Write($"OPERATOR CHECKPOINT {name}: scratch job not confirmed. Nothing more is sent.");
                        return null;
                    }

                    Write($"OPERATOR CHECKPOINT {name}: recorded.");
                    return observation;
                }
            }
            else if (TryRead(response, out var text))
            {
                if (OperatorObservationText.TryNormalize(text, step, timing, out var observation))
                {
                    Write($"OPERATOR CHECKPOINT {name}: recorded.");
                    return observation;
                }

                // Keep the refused answer for the operator; never record it. While another
                // process still holds the file, it stays in place and is read again later.
                var setAside = Path.Combine(_directory, string.Create(CultureInfo.InvariantCulture, $"{name}.refused-{refused + 1}.txt"));
                if (TryMove(response, setAside))
                {
                    refused++;
                    Write($"OPERATOR CHECKPOINT {name}: response refused. {OperatorObservationText.RuleFor(step)} Write it again.");
                }
            }

            if (!scratch && _clock.GetUtcNow() >= deadline)
            {
                Write($"OPERATOR CHECKPOINT {name}: not answered in time; nothing more is sent.");
                return null;
            }

            try
            {
                var remaining = scratch ? _timeout - _clock.GetElapsedTime(started) : _pollInterval;
                if (remaining <= TimeSpan.Zero)
                    continue;
                await Task.Delay(remaining < _pollInterval ? remaining : _pollInterval, _clock, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Write($"OPERATOR CHECKPOINT {name}: cancelled; nothing more is sent.");
                return null;
            }
        }
    }

    internal static string TimingName(OperatorCheckpoint timing) => timing == OperatorCheckpoint.Before ? "before" : "after";

    private static string Instruction(ProbeStep step, OperatorCheckpoint timing, string responseName)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Step {step.Id} (probe {step.Probe}): {step.Purpose}\n");

        // Session 6 (#573): the operator never dismisses a dialog for the harness. Anything that
        // blocks is signalled, and the run stops with SpatialAnalyzer left as it is.
        if (step.ChecksScratchJob || ProbeCatalog.IsSessionSix(step))
        {
            var beforeSelection = step.Probe == ProbeCatalog.SingleObjectSelectProbe && timing == OperatorCheckpoint.Before;
            if (step.ChecksScratchJob)
            {
                text.Append(timing == OperatorCheckpoint.Before ? "Before dispatch, " : "After the result, ")
                    .Append("confirm that the active scratch job is still the one reserved for this run. ")
                    .Append("Answer none only when SpatialAnalyzer is responsive with no prompt or dialog. ")
                    .Append("If the job is wrong or uncertain, signal an operator stop.\n");
            }
            else if (beforeSelection)
            {
                text.Append(CultureInfo.InvariantCulture,
                    $"Check the correct scratch job is open and plane {FixtureNames.Collection}::{FixtureNames.PlaneA} is visible. " +
                    $"If you cannot see the plane, create {OperatorStopFileName} instead of answering.\n");
                text.Append("Answer none only when SpatialAnalyzer responds, no dialog or prompt is open and you are ready to select that plane. ")
                    .Append("While you answer this checkpoint, no selection prompt should be open.\n");
            }
            else
            {
                text.Append(timing == OperatorCheckpoint.Before ? "Before this step is sent: " : "This step has returned. ")
                    .Append("Answer none when SpatialAnalyzer shows no dialog and no prompt and responds.\n");
            }

            text.Append(CultureInfo.InvariantCulture,
                $"At this checkpoint, if any prompt or dialog is open or SpatialAnalyzer does not respond, do not click, type or dismiss anything. Copy no text.\n" +
                $"For a license prompt, use {LicenseAbortFileName} or write license-prompt-abort in the checkpoint response file. Do not combine either with {OperatorStopFileName}.\n" +
                $"For other stops, create the empty file {OperatorStopFileName} in this folder instead of answering. Nothing more is sent then.\n");
            if (beforeSelection)
            {
                text.Append("Only after you answer none, expect one selection prompt. Select only that plane. Stop for any other prompt.\n");
            }

            if (step.ChecksScratchJob)
            {
                text.Append("Write a single UTF-8 line in a temporary file here, close it, then rename it to the name below. ")
                    .Append(OperatorObservationText.RuleFor(step)).Append('\n')
                    .Append("Response file: ").Append(responseName).Append('\n');
            }
            else
            {
                text.Append(CultureInfo.InvariantCulture, $"Write one line to the matching {ResponseSuffix} file. {OperatorObservationText.RuleFor(step)}\n");
            }
            return text.ToString();
        }

        text.Append((timing, step.ExpectedStall is not null) switch
        {
            (OperatorCheckpoint.Before, false) =>
                "Before this step is sent: confirm that no SpatialAnalyzer dialog is open. If one is, dismiss it with OK and answer dialog-dismissed.\n",
            (OperatorCheckpoint.Before, true) =>
                "Before this step is sent: confirm that no SpatialAnalyzer dialog is open. If one is, dismiss it with OK and answer dialog-dismissed. " +
                "This step should open a dialog: do not dismiss that one until the step has returned.\n",
            (_, false) =>
                "This step has returned. If it raised a SpatialAnalyzer dialog, dismiss it with OK and answer dialog-dismissed, or dialog-seen " +
                "if it was already gone; otherwise answer none.\n",
            (_, true) =>
                "This planned stall has returned. The dialog it opened should still be open: dismiss it with OK and answer dialog-dismissed, " +
                "or none if no dialog opened.\n"
        });
        text.Append("Never copy any text from a dialog. If SpatialAnalyzer shows a license prompt, do not dismiss it: answer ")
            .Append("license-prompt-abort, and nothing more is sent.\n");
        text.Append(CultureInfo.InvariantCulture, $"Then write one line to the matching {ResponseSuffix} file. {OperatorObservationText.Rule}\n");
        return text.ToString();
    }

    // Null means no answer yet. A file that exists but cannot be read
    // counts as an invalid answer so the session can keep the step result.
    private static string? ReadScratchAnswer(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            // Even the longest valid answer with a UTF-8 BOM and CRLF fits.
            Span<byte> bytes = stackalloc byte[32];
            var length = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            if (length == bytes.Length)
                return string.Empty;
            var content = bytes[..length];
            if (content.StartsWith(Encoding.UTF8.Preamble))
                content = content[Encoding.UTF8.Preamble.Length..];
            return Encoding.UTF8.GetString(content);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    private static bool TryRead(string path, out string text)
    {
        text = string.Empty;
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            // Sharing read only fails while any writer still holds the file, so a partly
            // written answer is never read.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            text = reader.ReadToEnd();
        }
        catch (IOException)
        {
            // Still being written; read it on the next poll.
            return false;
        }

        // An empty file is still being written.
        return text.Trim().Length > 0;
    }

    private static bool TryMove(string source, string destination)
    {
        try
        {
            File.Move(source, destination);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void Write(string line)
    {
        _output.WriteLine(line);
        _output.Flush();
    }
}

/// <summary>
/// The operator's license-abort signal (#402). Once seen it stays raised for the rest of the
/// run, whatever happens to its file afterwards. The session, the transport and the command
/// consult this one object at fixed points: before a transport starts, immediately before the
/// worker is launched, before each public call, after a worker frame is serialized and
/// immediately before its first byte is written, immediately before a fallback termination,
/// and in disposal. The session also polls during startup and pending steps. After either
/// signal it waits at most 30 seconds for pending work, subject to an earlier timeout.
/// </summary>
internal sealed class LicenseAbortSignal
{
    private readonly Func<bool> _probe;
    private int _raised;

    public LicenseAbortSignal(Func<bool> probe)
    {
        ArgumentNullException.ThrowIfNull(probe);
        _probe = probe;
    }

    /// <summary>A signal that is never raised, for a transport started without one.</summary>
    public static LicenseAbortSignal Never => new(static () => false);

    /// <summary>The signal file; only its existence is read, never its content.</summary>
    public static LicenseAbortSignal ForFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new(() => File.Exists(path));
    }

    public bool Raised
    {
        get
        {
            if (Volatile.Read(ref _raised) != 0)
            {
                return true;
            }

            if (!_probe())
            {
                return false;
            }

            Interlocked.Exchange(ref _raised, 1);
            return true;
        }
    }

    /// <summary>Latches the signal without its file (tests, and an answer of license-prompt-abort).</summary>
    public void Raise() => Interlocked.Exchange(ref _raised, 1);
}

/// <summary>
/// The operator's stop signal (session 6, #573) covers unexpected non-license prompts,
/// dialogs and hangs. The operator touches nothing in SpatialAnalyzer and creates the signal
/// file. Once seen it stays raised for the rest of the run. The session looks for it before the
/// transport starts, every <see cref="PollInterval"/> while the transport starts, before each
/// step, immediately before each dispatch, every <see cref="PollInterval"/> while a step is
/// pending, and after each step; a waiting checkpoint looks for it too. From the check that sees it, nothing more is sent, started or terminated,
/// and no step is sent again. A step that was pending is waited for at most
/// <see cref="PendingWait"/>: when it returns in that time its own outcome is recorded, and
/// otherwise its completion is recorded as unknown. A start that was pending is waited for as
/// long, and no step is sent whether it returns or not.
/// </summary>
internal sealed class OperatorStopSignal
{
    private readonly Func<bool> _probe;
    private int _raised;

    public OperatorStopSignal(Func<bool> probe, TimeSpan pollInterval, TimeSpan pendingWait)
    {
        ArgumentNullException.ThrowIfNull(probe);
        _probe = probe;
        PollInterval = pollInterval;
        PendingWait = pendingWait;
    }

    /// <summary>The longest wait for a step that was pending when the signal was seen.</summary>
    public static TimeSpan MaximumPendingWait { get; } = TimeSpan.FromSeconds(30);

    /// <summary>A signal that is never raised, for a console without one.</summary>
    public static OperatorStopSignal Never => new(static () => false, Timeout.InfiniteTimeSpan, TimeSpan.Zero);

    /// <summary>The signal file; only its existence is read, never its content.</summary>
    public static OperatorStopSignal ForFile(string path, TimeSpan pollInterval, TimeSpan pendingWait)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new(() => File.Exists(path), pollInterval, pendingWait);
    }

    public TimeSpan PollInterval { get; }

    public TimeSpan PendingWait { get; }

    public bool Raised
    {
        get
        {
            if (Volatile.Read(ref _raised) != 0)
            {
                return true;
            }

            if (!_probe())
            {
                return false;
            }

            Interlocked.Exchange(ref _raised, 1);
            return true;
        }
    }

    /// <summary>Latches the signal without its file (tests).</summary>
    public void Raise() => Interlocked.Exchange(ref _raised, 1);
}

/// <summary>
/// The closed vocabulary of operator checkpoint answers (#402). An answer is one of four words,
/// optionally followed by up to two detail words, separated by single spaces. Nothing else is
/// accepted, so no dialog text, name, path, process id or license text can reach a record.
/// </summary>
internal static class OperatorObservationText
{
    public const string None = "none";
    public const string DialogSeen = "dialog-seen";
    public const string DialogDismissed = "dialog-dismissed";

    // A license prompt appeared. The operator does not copy or dismiss it, and the run sends
    // nothing more.
    public const string LicensePromptAbort = "license-prompt-abort";

    public const string LinesShown = "lines-shown";
    public const string LinesNotShown = "lines-not-shown";

    // Probe 44: whether the harness object is highlighted in SpatialAnalyzer after the step.
    public const string HighlightShown = "highlight-shown";
    public const string HighlightNotShown = "highlight-not-shown";

    // Probe 53: which of the probe's two harness objects, or relationships, show a highlight in
    // SpatialAnalyzer after the step: neither, only the first, only the second, or both. A count
    // of one always says which item it is, so a clear of one item is told from a clear of the other.
    public const string HighlightsNone = "highlights-0";
    public const string HighlightsFirstOnly = "highlights-1-first";
    public const string HighlightsSecondOnly = "highlights-1-second";
    public const string HighlightsBoth = "highlights-2";

    public static IReadOnlyList<string> HighlightCounts { get; } = [HighlightsNone, HighlightsFirstOnly, HighlightsSecondOnly, HighlightsBoth];

    public static IReadOnlyList<string> Answers { get; } = [None, DialogSeen, DialogDismissed, LicensePromptAbort];

    // The callout lines of probe 35, the InteractionMode registry digit of probe 25, the
    // highlight state of probe 44, and the highlights of probe 53.
    public static IReadOnlyList<string> Details { get; } =
    [
        LinesShown, LinesNotShown, HighlightShown, HighlightNotShown,
        .. Enumerable.Range(0, 10).Select(static digit => "registry-" + digit.ToString(CultureInfo.InvariantCulture)),
        .. HighlightCounts
    ];

    public const string Rule =
        "Write one of none, dialog-seen, dialog-dismissed or license-prompt-abort, optionally followed by one or two of " +
        "lines-shown, lines-not-shown, highlight-shown, highlight-not-shown or registry-<digit>, " +
        "separated by single spaces. Nothing else is accepted.";

    // Session 6 (#573): no answer says that a dialog was seen or dismissed. A dialog is signalled
    // with the operator's stop file and never dismissed for the harness.
    public const string SessionSixRule =
        "Write none or license-prompt-abort. After a probe 53 highlight step, follow none with exactly one of highlights-0, " +
        "highlights-1-first, highlights-1-second or highlights-2, separated by a single space. Nothing else is accepted.";

    /// <summary>The rule a checkpoint of this step states to the operator.</summary>
    public static string RuleFor(ProbeStep step) => step.ChecksScratchJob
        ? "Write none or license-prompt-abort. Nothing else is accepted."
        : ProbeCatalog.IsSessionSix(step) ? SessionSixRule : Rule;

    public static bool TryNormalize(string raw, out string observation)
    {
        observation = string.Empty;
        ArgumentNullException.ThrowIfNull(raw);
        var lines = raw.Replace("\r", string.Empty, StringComparison.Ordinal).Trim().Split('\n');
        if (lines.Length != 1)
        {
            return false;
        }

        // Each word is matched case-insensitively and recorded in its canonical form.
        var words = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(static word => Answers.Concat(Details).FirstOrDefault(known => string.Equals(known, word, StringComparison.OrdinalIgnoreCase)) ?? word)
            .ToList();
        if (words.Count is 0 or > 3 || !Answers.Contains(words[0], StringComparer.Ordinal) ||
            !words.Skip(1).All(word => Details.Contains(word, StringComparer.Ordinal)) ||
            words.Skip(1).Distinct(StringComparer.Ordinal).Count() != words.Count - 1 ||
            (words[0] == LicensePromptAbort && words.Count > 1))
        {
            return false;
        }

        observation = string.Join(' ', words);
        return true;
    }

    /// <summary>
    /// <see cref="TryNormalize(string, out string)"/> for one checkpoint. A probe 44 after-checkpoint
    /// is the only measurement of highlight state, so unless it is license-prompt-abort the answer
    /// names exactly one of highlight-shown and highlight-not-shown. A probe 53 after-checkpoint
    /// of a step that asks for the highlight count names exactly one of highlights-0,
    /// highlights-1-first, highlights-1-second and highlights-2 in the same way. A checkpoint of a
    /// session 6 step accepts neither dialog-seen nor dialog-dismissed.
    /// </summary>
    public static bool TryNormalize(string raw, ProbeStep step, OperatorCheckpoint timing, out string observation)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (step.ChecksScratchJob)
        {
            ArgumentNullException.ThrowIfNull(raw);
            var line = raw.EndsWith("\r\n", StringComparison.Ordinal) ? raw[..^2] : raw.EndsWith('\n') ? raw[..^1] : raw;
            observation = line.Equals(None, StringComparison.OrdinalIgnoreCase) ? None
                : line.Equals(LicensePromptAbort, StringComparison.OrdinalIgnoreCase) ? LicensePromptAbort
                : string.Empty;
            return observation.Length != 0;
        }

        if (!TryNormalize(raw, out observation))
        {
            return false;
        }

        // A highlight count belongs only to the after-checkpoint of a step that asks for it, so
        // every other checkpoint accepts exactly what it accepted before probe 53.
        var words = observation.Split(' ');
        if ((timing != OperatorCheckpoint.After || !ProbeCatalog.AsksHighlightCount(step)) &&
            words.Any(static word => HighlightCounts.Contains(word, StringComparer.Ordinal)))
        {
            observation = string.Empty;
            return false;
        }

        // Session 6: a dialog is never dismissed for the harness, so no answer can say it was,
        // and the only detail word is the one a probe 53 highlight step asks for.
        if (ProbeCatalog.IsSessionSix(step) &&
            (words[0] is DialogSeen or DialogDismissed || words.Skip(1).Any(static word => !HighlightCounts.Contains(word, StringComparer.Ordinal))))
        {
            observation = string.Empty;
            return false;
        }

        if (timing != OperatorCheckpoint.After || IsLicensePromptAbort(observation))
        {
            return true;
        }

        if (string.Equals(step.Probe, ProbeCatalog.HighlightProbe, StringComparison.Ordinal) &&
            words.Count(static word => word is HighlightShown or HighlightNotShown) != 1)
        {
            observation = string.Empty;
            return false;
        }

        if (ProbeCatalog.AsksHighlightCount(step) && words.Count(static word => HighlightCounts.Contains(word, StringComparer.Ordinal)) != 1)
        {
            observation = string.Empty;
            return false;
        }

        return true;
    }

    /// <summary>Whether a normalized answer holds one detail word.</summary>
    public static bool HasDetail(string observation, string detail)
    {
        ArgumentNullException.ThrowIfNull(observation);
        ArgumentException.ThrowIfNullOrWhiteSpace(detail);
        return observation.Split(' ').Skip(1).Contains(detail, StringComparer.Ordinal);
    }

    // Probe 53: the observation key under which a step records the count the operator reported.
    public const string HighlightCountKey = "operator_highlights_shown";

    private const string HighlightCountPrefix = "highlights-";

    /// <summary>
    /// What a normalized answer reports as highlighted ("0", "1-first", "1-second" or "2"), or
    /// null when it reports nothing of the kind.
    /// </summary>
    public static string? HighlightCountOf(string observation)
    {
        ArgumentNullException.ThrowIfNull(observation);
        var word = observation.Split(' ').Skip(1).FirstOrDefault(static word => HighlightCounts.Contains(word, StringComparer.Ordinal));
        return word?[HighlightCountPrefix.Length..];
    }

    /// <summary>The operator reported a license prompt: nothing more may be sent.</summary>
    public static bool IsLicensePromptAbort(string? observation) => string.Equals(observation, LicensePromptAbort, StringComparison.Ordinal);
}

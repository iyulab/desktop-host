using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace DesktopHost.Files;

/// <summary>
/// How long <see cref="FileRetry"/> keeps trying an operation that a transient lock refuses.
/// </summary>
/// <remarks>
/// The retry is a window, not a count: a refusal that ends within <paramref name="Patience"/> of the first attempt is
/// outlasted, the last attempt is made when the window closes (a pause that would cross it is cut short), and nothing waits
/// past it. The defaults — 25 s, pausing 1 s, 2 s, 3 s, 3 s … between attempts — outlast the 10–20 s a virus scanner can hold
/// a just-written, just-moved or just-extracted file while it scans it.
/// </remarks>
/// <param name="Patience">How long from the first attempt a transient refusal is tried again. Zero means one attempt.</param>
/// <param name="PauseStep">The pause after the first refusal; the n-th pause is n times this, up to <paramref name="MaxPause"/>.</param>
/// <param name="MaxPause">The longest single pause between attempts.</param>
public sealed record FileRetryOptions(TimeSpan Patience, TimeSpan PauseStep, TimeSpan MaxPause)
{
    /// <summary>A 25 s window, pauses of 1 s, 2 s, 3 s … capped at 3 s.</summary>
    public static FileRetryOptions Default { get; } = new(TimeSpan.FromSeconds(25), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3));

    internal TimeSpan PauseAfter(int attempt)
    {
        var pause = PauseStep * attempt;
        return pause < MaxPause ? pause : MaxPause;
    }

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(Patience, TimeSpan.Zero, nameof(Patience));
        ArgumentOutOfRangeException.ThrowIfLessThan(PauseStep, TimeSpan.Zero, nameof(PauseStep));
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxPause, TimeSpan.Zero, nameof(MaxPause));
    }
}

/// <summary>
/// File and directory deletes and moves that retry through a transient lock instead of failing at once.
/// </summary>
/// <remarks>
/// <para>
/// On Windows a virus scanner, sync client or indexer can hold a share-mode lock on a file for seconds right after it
/// is written, moved or extracted. A bare call in that window throws — <see cref="IOException"/> or
/// <see cref="UnauthorizedAccessException"/>, and both occur: <c>File.Move</c> onto a locked destination throws the
/// latter, not the former. Depending on the caller that either escapes past its cleanup or is swallowed by a
/// best-effort catch, and either way the file stays where the operation was meant to remove it from.
/// </para>
/// <para>
/// Only those two exception types are retried; anything else propagates at once. The attempt made when the window closes
/// is not guarded, so its failure reaches the caller unchanged. Each retry is logged at Warning when a logger is given.
/// </para>
/// </remarks>
public static partial class FileRetry
{
    /// <summary>Deletes a file, retrying through a transient lock. A missing file is not an error.</summary>
    /// <param name="path">The file to delete.</param>
    /// <param name="logger">Receives a Warning per retry; optional.</param>
    /// <param name="options">The retry budget; <see cref="FileRetryOptions.Default"/> when omitted.</param>
    public static void DeleteFile(string path, ILogger? logger = null, FileRetryOptions? options = null) =>
        Run(() => File.Delete(path), "File.Delete", path, logger, options);

    /// <summary>Moves a file, retrying through a transient lock on either side.</summary>
    /// <param name="source">The file to move.</param>
    /// <param name="destination">Where it goes.</param>
    /// <param name="overwrite">Whether an existing destination is replaced.</param>
    /// <param name="logger">Receives a Warning per retry; optional.</param>
    /// <param name="options">The retry budget; <see cref="FileRetryOptions.Default"/> when omitted.</param>
    public static void MoveFile(string source, string destination, bool overwrite = true, ILogger? logger = null, FileRetryOptions? options = null) =>
        Run(() => File.Move(source, destination, overwrite), "File.Move", $"{source} -> {destination}", logger, options);

    /// <summary>Deletes a directory and everything in it, retrying through a transient lock on any file inside.</summary>
    /// <remarks>
    /// On Windows a directory carrying the read-only attribute is deleted too, as the platform's file manager deletes it: the shell
    /// does not treat that attribute as a protection on a folder (it marks a customized folder, and a sync client sets it on folders
    /// it manages), while <c>RemoveDirectory</c> refuses such a folder with «access denied» — a refusal no retry outlasts. The attribute
    /// is cleared on the directory and on every directory below it — not on files, and not on anything behind a junction or symbolic
    /// link inside. A read-only file inside still refuses the delete.
    /// </remarks>
    /// <param name="path">The directory to delete.</param>
    /// <param name="logger">Receives a Warning per retry; optional.</param>
    /// <param name="options">The retry budget; <see cref="FileRetryOptions.Default"/> when omitted.</param>
    public static void DeleteDirectory(string path, ILogger? logger = null, FileRetryOptions? options = null) =>
        Run(() => DeleteDirectoryTree(path, recursive: true), "Directory.Delete", path, logger, options);

    /// <summary>Moves a directory, retrying through a transient lock on any file inside.</summary>
    /// <param name="source">The directory to move.</param>
    /// <param name="destination">Where it goes; must not exist.</param>
    /// <param name="logger">Receives a Warning per retry; optional.</param>
    /// <param name="options">The retry budget; <see cref="FileRetryOptions.Default"/> when omitted.</param>
    public static void MoveDirectory(string source, string destination, ILogger? logger = null, FileRetryOptions? options = null) =>
        Run(() => Directory.Move(source, destination), "Directory.Move", $"{source} -> {destination}", logger, options);

    /// <summary>
    /// Best-effort file delete: one attempt, or the whole retry budget when <paramref name="retry"/> is set. A failure
    /// is logged at Debug and answered with <c>false</c> instead of thrown, so optional cleanup stays optional while a
    /// left-behind file can still be seen in the log. A missing file is not a failure.
    /// </summary>
    /// <param name="path">The file to delete.</param>
    /// <param name="logger">Receives the failure at Debug; optional.</param>
    /// <param name="retry">Whether to retry through a transient lock before giving up.</param>
    /// <param name="options">The retry budget when <paramref name="retry"/> is set; <see cref="FileRetryOptions.Default"/> when omitted.</param>
    /// <returns><c>true</c> when the file is gone.</returns>
    public static bool TryDeleteFile(string path, ILogger? logger = null, bool retry = false, FileRetryOptions? options = null) =>
        TryRun(() => { if (retry) DeleteFile(path, logger, options); else File.Delete(path); }, "File.Delete", path, logger);

    /// <summary>
    /// Best-effort directory delete: one attempt, or the whole retry budget when <paramref name="retry"/> is set. A
    /// failure is logged at Debug and answered with <c>false</c> instead of thrown. A missing directory is a failure.
    /// </summary>
    /// <param name="path">The directory to delete.</param>
    /// <param name="logger">Receives the failure at Debug; optional.</param>
    /// <param name="retry">Whether to retry through a transient lock before giving up.</param>
    /// <param name="recursive">Whether the contents go too; a retried delete is always recursive.</param>
    /// <param name="options">The retry budget when <paramref name="retry"/> is set; <see cref="FileRetryOptions.Default"/> when omitted.</param>
    /// <returns><c>true</c> when the directory was deleted.</returns>
    public static bool TryDeleteDirectory(string path, ILogger? logger = null, bool retry = false, bool recursive = true, FileRetryOptions? options = null) =>
        TryRun(() => { if (retry) DeleteDirectory(path, logger, options); else DeleteDirectoryTree(path, recursive); }, "Directory.Delete", path, logger);

    /// <summary><see cref="Directory.Delete(string, bool)"/> after the read-only attribute is cleared from the directories it removes (Windows).</summary>
    private static void DeleteDirectoryTree(string path, bool recursive)
    {
        if (OperatingSystem.IsWindows()) ClearDirectoryReadOnly(new DirectoryInfo(path), recursive);
        Directory.Delete(path, recursive);
    }

    private static void ClearDirectoryReadOnly(DirectoryInfo directory, bool recursive)
    {
        if (!directory.Exists) return; // Directory.Delete reports the missing directory itself
        if ((directory.Attributes & FileAttributes.ReadOnly) != 0) directory.Attributes &= ~FileAttributes.ReadOnly;
        if (!recursive) return;
        foreach (var child in directory.EnumerateDirectories("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true }))
        {
            // What a junction or symbolic link points at is not this delete's: it is left as it is.
            if (child.LinkTarget is not null) continue;
            ClearDirectoryReadOnly(child, recursive: true);
        }
    }

    private static bool TryRun(Action operation, string operationName, string context, ILogger? logger)
    {
        try
        {
            operation();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort by contract: the failure is logged and answered with false.
            if (logger is not null) LogLeftBehind(logger, ex, operationName, context);
            return false;
        }
    }

    private static void Run(Action operation, string operationName, string context, ILogger? logger, FileRetryOptions? options)
    {
        options ??= FileRetryOptions.Default;
        options.Validate();
        var started = Stopwatch.GetTimestamp();
        Patiently(
            operation,
            options.Patience,
            options.PauseAfter,
            static ex => ex is IOException or UnauthorizedAccessException,
            () => Stopwatch.GetElapsedTime(started),
            Thread.Sleep,
            (ex, attempt, pause) =>
            {
                if (logger is not null)
                    LogRetrying(logger, ex, operationName, attempt, (int)pause.TotalMilliseconds, (int)options.Patience.TotalMilliseconds, context);
            });
    }

    /// <summary>
    /// The window itself, with the clock and the pause passed in (the shared case table runs it on a clock of its own):
    /// attempts until <paramref name="operation"/> succeeds, fails with an error <paramref name="transient"/> does not
    /// accept, or the window has closed — then the last failure propagates unchanged. <paramref name="pauseAfter"/> is the
    /// caller's schedule; the window cuts a pause that would cross it short.
    /// </summary>
    internal static void Patiently(Action operation, TimeSpan patience, Func<int, TimeSpan> pauseAfter,
        Func<Exception, bool> transient, Func<TimeSpan> elapsed, Action<TimeSpan> pause,
        Action<Exception, int, TimeSpan>? retrying = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                operation();
                return;
            }
            catch (Exception ex) when (transient(ex) && elapsed() < patience)
            {
                var wait = PauseWithin(attempt, patience, pauseAfter, elapsed);
                retrying?.Invoke(ex, attempt, wait);
                pause(wait);
            }
        }
    }

    /// <summary>
    /// <see cref="Patiently(Action, TimeSpan, Func{int, TimeSpan}, Func{Exception, bool}, Func{TimeSpan}, Action{TimeSpan}, Action{Exception, int, TimeSpan}?)"/>
    /// with an awaited pause, for a caller that must not block a thread while it waits (and can cancel the wait).
    /// </summary>
    internal static async Task PatientlyAsync(Action operation, TimeSpan patience, Func<int, TimeSpan> pauseAfter,
        Func<Exception, bool> transient, Func<TimeSpan> elapsed, Func<TimeSpan, CancellationToken, Task> pause,
        Action<Exception, int, TimeSpan>? retrying = null, CancellationToken ct = default)
    {
        for (var attempt = 1; ; attempt++)
        {
            TimeSpan wait;
            try
            {
                operation();
                return;
            }
            catch (Exception ex) when (transient(ex) && elapsed() < patience)
            {
                wait = PauseWithin(attempt, patience, pauseAfter, elapsed);
                retrying?.Invoke(ex, attempt, wait);
            }
            await pause(wait, ct).ConfigureAwait(false);
        }
    }

    private static TimeSpan PauseWithin(int attempt, TimeSpan patience, Func<int, TimeSpan> pauseAfter, Func<TimeSpan> elapsed)
    {
        // The clock moved since the filter read it; a window that closed in between leaves a zero pause and one last attempt.
        var left = patience - elapsed();
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        var wait = pauseAfter(attempt);
        return wait > left ? left : wait;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Operation} failed (best effort, left behind): {Context}")]
    private static partial void LogLeftBehind(ILogger logger, Exception exception, string operation, string context);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Operation} failed (attempt {Attempt}), retrying in {Pause} ms within {Patience} ms: {Context}")]
    private static partial void LogRetrying(ILogger logger, Exception exception, string operation, int attempt, int pause, int patience, string context);
}

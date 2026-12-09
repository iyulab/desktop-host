using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DesktopHost.Files.Tests;

// The lock tests are deterministic, without a thread race: the lock is taken on this thread BEFORE the operation is
// called, and released by a background task after a fixed delay comfortably inside the retry budget. A bare,
// non-retrying call would throw once and never see the file unlocked.
public sealed class FileRetryTests : IDisposable
{
    private readonly string _root;
    private readonly ILogger _logger = NullLogger.Instance;

    public FileRetryTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "desktophost-retry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var entry in new DirectoryInfo(_root).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
            entry.Attributes &= ~FileAttributes.ReadOnly;
        Directory.Delete(_root, recursive: true);
    }

    private static FileRetryOptions OneAttempt { get; } = new(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero);

    // Windows: the read-only attribute on a folder is no protection to the shell, which deletes such a folder; RemoveDirectory refuses
    // it with «access denied», and no retry outlasts that. One attempt is enough once the attribute is cleared.
    [Fact]
    public void DeleteDirectory_deletes_an_empty_read_only_folder_at_once()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the read-only attribute on a Windows folder");
        var dir = Directory.CreateDirectory(Path.Combine(_root, "read-only"));
        dir.Attributes |= FileAttributes.ReadOnly;

        FileRetry.DeleteDirectory(dir.FullName, _logger, OneAttempt);

        Assert.False(Directory.Exists(dir.FullName));
    }

    [Fact]
    public void DeleteDirectory_deletes_read_only_folders_inside()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the read-only attribute on a Windows folder");
        var dir = Directory.CreateDirectory(Path.Combine(_root, "outer"));
        var inner = Directory.CreateDirectory(Path.Combine(dir.FullName, "a", "b"));
        File.WriteAllText(Path.Combine(inner.FullName, "plain.txt"), "x");
        inner.Attributes |= FileAttributes.ReadOnly;
        inner.Parent!.Attributes |= FileAttributes.ReadOnly;

        FileRetry.DeleteDirectory(dir.FullName, _logger, OneAttempt);

        Assert.False(Directory.Exists(dir.FullName));
    }

    [Fact]
    public void TryDeleteDirectory_without_retry_deletes_an_empty_read_only_folder()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the read-only attribute on a Windows folder");
        var dir = Directory.CreateDirectory(Path.Combine(_root, "read-only-try"));
        dir.Attributes |= FileAttributes.ReadOnly;

        Assert.True(FileRetry.TryDeleteDirectory(dir.FullName, _logger, recursive: false));
        Assert.False(Directory.Exists(dir.FullName));
    }

    [Fact]
    public void DeleteDirectory_leaves_the_read_only_attribute_of_what_a_junction_inside_points_at()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "an NTFS junction");
        var target = Directory.CreateDirectory(Path.Combine(_root, "elsewhere"));
        target.Attributes |= FileAttributes.ReadOnly;
        var dir = Directory.CreateDirectory(Path.Combine(_root, "with-link"));
        var link = Path.Combine(dir.FullName, "link");
        using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target.FullName}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!)
        {
            mklink.WaitForExit();
            Assert.Equal(0, mklink.ExitCode);
        }

        // Whether the delete itself succeeds is Directory.Delete's (on .NET 10 a folder holding a junction is refused, «The parameter
        // is incorrect»); what this delete promises is that it changes nothing behind the link.
        _ = Record.Exception(() => FileRetry.DeleteDirectory(dir.FullName, _logger, OneAttempt));

        Assert.True(Directory.Exists(target.FullName));
        Assert.True((new DirectoryInfo(target.FullName).Attributes & FileAttributes.ReadOnly) != 0);
        if (Directory.Exists(link)) Directory.Delete(link); // the junction alone, for Dispose
    }

    [Fact]
    public void DeleteDirectory_still_refuses_a_read_only_file_inside()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the read-only attribute on a Windows file");
        var dir = Directory.CreateDirectory(Path.Combine(_root, "holds-read-only-file"));
        var file = Path.Combine(dir.FullName, "kept.txt");
        File.WriteAllText(file, "x");
        new FileInfo(file).IsReadOnly = true;

        var refused = Record.Exception(() => FileRetry.DeleteDirectory(dir.FullName, _logger, OneAttempt));
        Assert.True(refused is IOException or UnauthorizedAccessException, refused?.ToString() ?? "no exception");
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void DeleteDirectory_NoLock_DeletesImmediately()
    {
        var dir = Path.Combine(_root, "plain");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "a.txt"), "x");

        FileRetry.DeleteDirectory(dir, _logger);

        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void DeleteDirectory_RetriesThroughATransientLock_AndEventuallySucceeds()
    {
        var dir = Path.Combine(_root, "locked");
        Directory.CreateDirectory(dir);
        var lockedFile = Path.Combine(dir, "locked.bin");
        File.WriteAllText(lockedFile, "x");

        var handle = new FileStream(lockedFile, FileMode.Open, FileAccess.Read, FileShare.None);
        _ = Task.Run(async () =>
        {
            await Task.Delay(1500);
            await handle.DisposeAsync();
        });

        FileRetry.DeleteDirectory(dir, _logger); // must not throw

        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void MoveDirectory_NoLock_MovesImmediately()
    {
        var source = Path.Combine(_root, "src-dir");
        var destination = Path.Combine(_root, "dst-dir");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "a.txt"), "x");

        FileRetry.MoveDirectory(source, destination, _logger);

        Assert.False(Directory.Exists(source));
        Assert.True(File.Exists(Path.Combine(destination, "a.txt")));
    }

    [Fact]
    public void MoveDirectory_FileInsideSourceLocked_RetriesUntilReleasedAndSucceeds()
    {
        // A file *inside* the directory being moved is locked when the move is attempted, then released within the
        // retry budget.
        var source = Path.Combine(_root, "src-dir2");
        var destination = Path.Combine(_root, "dst-dir2");
        Directory.CreateDirectory(source);
        var lockedFile = Path.Combine(source, "locked.bin");
        File.WriteAllText(lockedFile, "x");

        var handle = new FileStream(lockedFile, FileMode.Open, FileAccess.Read, FileShare.None);
        _ = Task.Run(async () =>
        {
            await Task.Delay(1200);
            await handle.DisposeAsync();
        });

        FileRetry.MoveDirectory(source, destination, _logger); // must not throw

        Assert.False(Directory.Exists(source));
        Assert.True(File.Exists(Path.Combine(destination, "locked.bin")));
    }

    [Fact]
    public void TryDeleteDirectory_MissingDirectory_AnswersFalseInsteadOfThrowing()
    {
        Assert.False(FileRetry.TryDeleteDirectory(Path.Combine(_root, "never-created"), _logger));
    }

    [Fact]
    public void TryDeleteFile_MissingFile_IsNotAFailure()
    {
        Assert.True(FileRetry.TryDeleteFile(Path.Combine(_root, "never-created.txt"), _logger));
    }

    [Fact]
    public void No_patience_lets_the_lock_failure_propagate()
    {
        // Windows only: an open handle does not refuse unlink(2) elsewhere.
        if (!OperatingSystem.IsWindows()) return;
        var path = Path.Combine(_root, "held.bin");
        File.WriteAllText(path, "x");
        using var handle = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        var once = FileRetryOptions.Default with { Patience = TimeSpan.Zero };

        Assert.ThrowsAny<IOException>(() => FileRetry.DeleteFile(path, _logger, once));
        Assert.False(FileRetry.TryDeleteFile(path, _logger, retry: true, options: once));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void A_negative_patience_is_refused()
    {
        var none = FileRetryOptions.Default with { Patience = TimeSpan.FromMilliseconds(-1) };

        Assert.Throws<ArgumentOutOfRangeException>(() => FileRetry.DeleteFile(Path.Combine(_root, "x"), _logger, none));
    }
}

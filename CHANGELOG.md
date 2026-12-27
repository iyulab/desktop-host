# Changelog

All notable changes to this project are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project uses
[Semantic Versioning](https://semver.org/).

## [Unreleased]

## [0.10.0] - 2026-12-27

### Changed

- **Breaking** `RestartPolicy.IsPermanentExit` is a `Func<RunEnd, bool>` (was `Func<int, bool>`). `RunEnd` carries the exit code, whether the
  run had become ready, and how long it ran, so a predicate can give up on a code that ended the child before it was ever ready and restart
  after the same code hours later. Migration: `code => …` becomes `end => …` on `end.ExitCode`; `= ExitCodes.IsUnhandledManagedException`
  becomes `end => ExitCodes.IsUnhandledManagedException(end.ExitCode)`, usually with `!end.BecameReady &&` in front.

### Fixed

- `AtomicFile.ReadAllTextShared`, `ReadLinesShared` and their `…Async` and `…IfExists` forms try a refused open again for up to 300 ms. On
  Windows a read that landed on the instant another process replaced or briefly held the file failed with «access denied» or a sharing
  violation, while the write waited. A missing file is still answered at once, and a refusal that lasts is thrown as before.
- A supervised child keeps the starting process's `NoDefaultCurrentDirectoryInExePath` (Windows): `SupervisedCommand.SafeEnvironment()`
  left it out, so a child of a process that had set it looked for a bare program name in its current directory again.

## [0.9.2] - 2026-12-24

### Fixed

- `Trash.Move` on macOS moves a file or folder whose name has Korean, accented or other composable characters on a FAT32 or exFAT volume.
  Such a volume finds a name by the code points it stores, and the name was handed to the system decomposed, so a name written composed
  (as Windows writes it) was refused with «doesn't exist». The name goes in as the volume stores it.

## [0.9.1] - 2026-12-09

### Fixed

- `FileRetry.DeleteDirectory` and `FileRetry.TryDeleteDirectory` delete a folder that carries the read-only attribute on Windows, as
  the Windows shell does. `RemoveDirectory` refused such a folder with «access denied», which the retry window then retried to its
  end. The attribute is cleared on the folder and the folders below it before the delete; a read-only *file* inside still refuses
  it, and nothing behind a junction or symbolic link inside is changed.

## [0.9.0] - 2026-12-04

### Added

- `Trash.PutBack(TrashedItem)` — the undo of a move to the trash, as File Explorer's and Finder's Undo: the item goes back to where it
  was (a folder that held it and has since gone is made again) and the trash's own record of it is removed (the Recycle Bin's `$I`
  file, the `.trashinfo` record). Something at the original place now keeps the item in the trash (`TrashException.Occupied`, new);
  an item no longer in the trash is `FileNotFoundException`; a handle whose place is not inside a trash, or whose record is not that item's, is refused, since a put-back
  moves a file to the path the handle names.
- `Trash.Move(path, progress, cancellationToken)` — a move to the trash that reports how far it has come (`TrashProgress`: work done
  of the total, in the platform's units, with `Fraction`) and stops when cancelled. On Windows the shell first walks a folder's every
  item — seconds per few thousand files, minutes for hundreds of thousands — then moves it; the walk is reported item by item (the
  total still 0) and a cancel during it leaves the folder where it was, whole. On macOS and Linux the move is one step: progress is
  reported at its start and end, and a cancel is taken before it starts.
- `FileNames` (DesktopHost.Files): names that differ only in Unicode normalization form are one name. `AreSame` compares two
  names once both are composed (case as the caller says); `FindEntry(directory, name)` returns the entry a typed name means, spelled
  as the directory lists it (an exact spelling first, else the one entry with the same composed name; none when two entries differ
  only in form); `ResolvePath` does that for every segment of a path. A volume that compares code points (NTFS, ext4, a network
  share) does not open a decomposed name by its composed spelling, and a change notification reports the stored spelling — so a
  caller that opens, moves or records a typed path resolves it first.

### Changed

- **Breaking** — `Trash.Move` returns a `TrashedItem` (`OriginalPath`, `TrashPath` — where the platform put it — and `RecordPath`, the
  trash's record beside it where the platform keeps one) instead of nothing. On Windows the place comes from the shell's own report of
  the recycled item; on macOS from the system's move; on Linux it is the home trash's `files/` entry. Migration: a call that ignores
  the result keeps compiling; keep the result to offer an undo.

## [0.8.0] - 2026-11-21

### Build

- Packages are pushed to nuget.org by the organization's central publisher (trusted publishing) instead of with a stored API
  key: the publish workflow builds, tests and packs, hands the packages over as an artifact, and tags the version only after
  the push succeeded — a failed push is retried by re-running the workflow.
- Every package carries the `LICENSE` text at its root, beside the `MIT` license expression, so an app that lists third-party
  notices can read it from the restored package; the publish workflow fails a package without it.

### Changed

- **Breaking** — `ProcessSupervisor.GaveUp` raises a `GiveUpReason` instead of a string: `Kind` (`NoCommand`, `StartFailed`,
  `Permanent`, `RestartLimit`), the last run's `ExitCode`, and `LastRunFailure` (`None`, `NotReady`, `Unresponsive` — how the
  supervisor judged the run failed while it still ran), with `Message` the sentence the event used to carry (still
  `LastError`; `ToString()` returns it). A caller that maps giving up onto its own outcomes — a rollback after an update, a
  status it reports — no longer parses the sentence. Migration: `GaveUp += reason => …` keeps compiling where `reason` is only
  logged or interpolated; where it was compared as text, compare `reason.Kind` / `reason.LastRunFailure`.

- **Breaking** — `ProcessSupervisor.Exited` raises an `ExitReport` instead of `(int exitCode, bool willRestart)`: the run's `Pid`,
  `ExitCode`, `WillRestart`, `Failure` (`RunFailure` — `NotReady` / `Unresponsive` when the supervisor judged the run failed and
  ended it, `None` when it exited on its own), the `StopStage` that ended it in the first case, and the `Message`. A caller that
  records a run the supervisor ended (a crash record naming the check, the step that finally stopped it) no longer infers it.
  Migration: `Exited += (code, restart) => …` becomes `Exited += r => …` with `r.ExitCode` / `r.WillRestart`.
- A child that exits while `Ready` is waiting for it ends the wait at once — the hook's token is cancelled — and the run is judged
  by its exit code like any other exit (`IsPermanentExit` applies; `LastRunFailure` is `None`). Before, the wait ran until the hook
  noticed or `ReadyTimeout` passed, and the run counted as not ready: a long readiness limit held a dead child's start for its
  whole length, and with `RestartAfterNotReady` off a crash at start-up read as «never ready».

- `StateChanged(Starting)` is raised as the process starts, while `Ready` still waits — it used to reach handlers only when the start
  had ended, together with `Running` (or the failure), so a caller that shows a starting state never saw it while it was true. The
  ready wait now runs without the supervisor's lock: a `StopAsync` during it ends the child at once instead of waiting for the hook to
  notice, and a second `StartAsync` returns when the first start does (it waited on the lock before; it still does not start another).

### Added

- `ProcessSupervisorOptions.OutputEncoding` — how the child's standard output and error are decoded. Unset keeps the platform's
  choice, which on Windows is the console code page: a child that writes UTF-8 needs `Encoding.UTF8` here, or its non-ASCII text
  arrives garbled in `StderrLine`, the tail and the log.
- `ProcessSupervisorOptions.StderrLogLevel` (default `Information`, as before): the level the child's standard-error lines are
  logged at; `None` leaves them to `StderrLine` and the tail, for a caller that sorts a chatty child's lines itself.
- `RestartPolicy.RestartAfterNotReady` (default on, today's behaviour): off, a run that never became ready — `Ready` failed or
  `ReadyTimeout` passed — is not started again; the supervisor gives up at once with `Permanent` and `NotReady`. For a child
  whose readiness wait is long, or whose caller answers a failed start better than another start would (a rollback after an
  update), a second wait of the same length only delays that answer. A run that was ready and later stopped answering
  `Liveness` still restarts per `Delays`.

## [0.7.0] - 2026-11-03

### Added

- `DesktopHost.Processes`: `ProcessSupervisor.StopAsync` answers the step that ended the child — `StopStage` (`Graceful`: it left in
  answer to `StopPolicy.GracefulStop`; `CloseWindow`; `Killed`: ended by force, by the guardian or the supervisor's own tree kill;
  `AlreadyExited`; `NotRunning`). A caller that reports how a stop went (a shutdown record, telemetry) no longer has to infer it from
  timing. It returned `Task` before: awaiting callers are unchanged; one that binds `StopAsync` to a `Func<Task>` still compiles.
- `DesktopHost.Files`: `Trash.Move` on macOS. The item goes to the person's Trash through `-[NSFileManager trashItemAtURL:resultingItemURL:error:]`
  (reached by way of the Objective-C runtime, no native helper), so the system records where it came from and Finder's «Put Back»
  applies, and no Automation permission prompt is involved. The contract is the other platforms': it never deletes; a volume with no
  Trash leaves the item where it is and `TrashException` says `NotRecyclable`; any other refusal is `Refused`. It was
  `PlatformNotSupportedException` on a Mac before.

## [0.6.0] - 2026-11-02

### Added

- `DesktopHost.Signatures`: `MacCodeSignature.Verify(path, teams, requireNotarization)` and `AppleTeam` — the macOS counterpart of
  `Authenticode.Verify`, with the same `SignatureCheck` answer. The system's `codesign` checks the signature of a program or an
  application bundle (`--verify --strict --deep`: the content unchanged since signing, every nested part covered, a chain to Apple's
  root), then checks it again against a code requirement that only a Developer ID signature from an expected team satisfies (Apple's
  Developer ID shape with the leaf's team identifier added), so the verdict is the tool's answer and not text read from a printout. A
  team identifier outlives a certificate renewal, as a subject pin does on Windows. `requireNotarization` also asks Gatekeeper's
  assessment (`spctl`) for `Notarized Developer ID`. The tools run by absolute path with an argument list and no shell; a tool that
  does not finish in time counts as a signature that does not hold. New verdict `SignatureVerdict.NotNotarized`; `Unsupported` now
  also means «this signature kind belongs to another operating system».
- `DesktopHost.Processes`: `ProcessSupervisorOptions.ChildOutlivesSupervisor` — for a supervisor that starts a long-lived child and
  then ends on purpose (a launcher handing over to the program it started). Disposing the supervisor ends the watching — the exit
  watcher, the liveness checks, a scheduled restart — and leaves the running child alone instead of stopping it; `StopAsync` still
  stops it. The guardian the supervisor creates lets its children outlive their owner (ChildProcessGuard 1.5.0's
  `ChildrenOutliveOwner`); a guardian passed in through `Guardian` must already do, or the options are refused. The child outlives the
  supervisor *ending*, not the owner process crashing, and the supervisor's pipes to it end with the supervisor.
- `DesktopHost.Processes`: `ProcessSupervisorOptions.Liveness` (`LivenessPolicy`) — a check the caller supplies, made every
  `Period` (default 5 s) with a `Timeout` (5 s); `FailureThreshold` misses in a row (3) — a `false`, an exception or no answer
  in time — stop the running child the way `Stop` says and count as a failed run, with a reason naming the checks
  («stopped answering: 3 liveness checks missed in a row»); any answer starts the count over, and misses within
  `StartupGrace` (10 s) after the child became ready are not counted. `null` (the default) watches the exit only, as before.

### Changed

- ChildProcessGuard 1.4.0 → 1.5.0.

## [0.5.0] - 2026-10-24

### Added

- `DesktopHost.Signatures`: `FileCatalog.Verify(directory, catalog, publishers)` — checks a directory against a signed
  Windows catalog (SHA-256, as `New-FileCatalog -CatalogVersion 2.0` makes it): the catalog's Authenticode signature from an
  expected publisher, every file listed with the hash Windows computes for it (a program's Authenticode hash, other files'
  SHA-256), every listed file present. Closes the gap an entry program's own signature leaves: the scripts, libraries and
  data beside it. `CatalogCheck` names the verdict and the file it is about.

## [0.4.0] - 2026-10-24

### Changed

- `DesktopHost.Files`: `FileRetry` retries within a window instead of a number of attempts — `FileRetryOptions(Patience,
  PauseStep, MaxPause)` replaces `(MaxAttempts, DelayStep, MaxDelay)`; default a 25 s window with pauses of 1 s, 2 s, 3 s …
  capped at 3 s (the old default, ten attempts with the same pauses, came to about 24 s). A refusal that ends within the
  window is outlasted, the last attempt is made when the window closes (a pause that would cross it is cut short), and
  nothing waits past it; `Patience` zero is one attempt. The retry log line names the window. Migration: replace
  `MaxAttempts = n` with the `Patience` you mean; `MaxAttempts = 1` is `Patience = TimeSpan.Zero`.
- `DesktopHost.Files`: `AtomicFile`'s swap retry follows the same window rule — a 2 s window measured from the first
  attempt, the last attempt made when it closes, no pause crossing it — instead of summing its pauses to about 2 s, which
  could overrun by one pause and did not count the time the attempts themselves took. The pauses stay short (15, 30, 60 …
  ms, at most 500 ms); `WriteAllTextAsync` still awaits them and cancels with its token. The exhaustion message's
  "over N ms" is now the time from the first attempt.

### Added

- `DesktopHost.Files` tests: the file-retry window's case table shared with the Tauri kit's file crate
  (`cases/file-retry.json`, identical in both repositories), run under three pause steps; the README says how the two
  kits' supervision words differ on purpose.
- `DesktopHost.Diagnostics` (new package): `ThreadPoolStallMonitor` — notices when the thread pool stops starting work.
  On a dedicated background thread it queues one work item every `Interval` (default 1 s); one that has not started within
  `Threshold` (default 1 s) is a stall, logged with `ThreadPool.PendingWorkItemCount`, the thread count and the minimum,
  and logged again with its length when the item runs. `StallStarted` / `StallEnded` callbacks receive
  `ThreadPoolStallStarted` and `ThreadPoolStall` (duration, the deepest queue and most threads seen), on the monitor's
  thread; an exception from one is logged and the monitor goes on. A stall still going on at `Dispose` is not reported as
  ended.
- `DesktopHost.Signatures` (new package): `Authenticode.Verify(path, publishers)` — whether a file the host is about to run
  carries a valid embedded Authenticode signature (`WinVerifyTrust`, generic verify: content unchanged, chain to a trusted
  root, code-signing certificate valid when signed) from one of the expected publishers. The signer is the certificate the
  verification trusted, matched by `Publisher` on its subject — organization, and optionally country, an extended-validation
  certificate's registration number and common name, each exactly — so a renewed certificate keeps passing and a valid
  signature from anyone else is `UnexpectedPublisher`. Offline: no revocation check and no fetching while building the
  chain. `SignatureCheck.Verdict` is `Trusted`, `NotSigned` (also a file kind that carries no signature, or one covered only
  by a catalog), `Invalid`, `UnexpectedPublisher`, or `Unsupported` off Windows. AOT-compatible (source-generated interop).

## [0.3.0] - 2026-10-20

### Added

- `DesktopHost.Files`: `Trash.Move(path)` — moves a file or folder to the platform's trash so it can be restored. Windows:
  the shell's `IFileOperation` (the operation File Explorer runs) with every dialog suppressed, on a single-threaded
  apartment of its own, through source-generated COM (the package stays AOT-compatible); a progress sink refuses any
  deletion the shell would not recycle, so an item too large for the Recycle Bin, or on a drive without one, stays where
  it is instead of being deleted, and `TrashException` (`Reason` `not_recyclable` or `refused`) says why. Linux: the
  freedesktop.org Trash specification's home trash (`$XDG_DATA_HOME/Trash`, a `.trashinfo` record with the percent-encoded
  original path and the time, a numbered name when one is taken). macOS: `PlatformNotSupportedException` for now.

## [0.2.0] - 2026-10-17

### Added

- `DesktopHost.Logging`: `RollingFileLoggerProvider` — a file log for `Microsoft.Extensions.Logging`: one file per UTC
  day, continued in a numbered part at a size limit (default 64 MiB; a restart on the same day appends to the first part
  that is not full), old files removed by age (default 7 days, optionally over a wider prefix shared by several
  writers) and by count (default the newest 31 of the provider's own files, never the one being written). Lines are
  written whole under one lock and flushed; the file is shared for reading while it grows; entries after `Dispose`
  are dropped. `AddRollingFile(directory, filePrefix, configure)` registers it; the clock is a `TimeProvider`.
- `DesktopHost.Processes`: `ProcessSupervisor` — runs a long-lived child through a ChildProcessGuard `ProcessGuardian`
  (a job object on Windows, a process group elsewhere, so the tree ends with the host; one guardian may serve every
  supervisor of a host and is not disposed when it was passed in). The command is resolved at every start and names the
  child's whole environment (`SupervisedCommand.SafeEnvironment()` to start from; `SplitCommandLine` for a one-string
  command). A `Ready` hook binds the child's input and output and returns when it is ready, within `ReadyTimeout`
  (60 s). An unexpected exit — or a start that never became ready — is retried after each of `RestartPolicy.Delays`
  (2 s, 8 s, 32 s); a run that lasted `StableAfter` (2 min) starts the count over; `IsPermanentExit` gives up at once
  (`ExitCodes.IsUnhandledManagedException` for `0xE0434352`). Stop: the caller's `GracefulStop` step and
  `GracefulTimeout` (5 s), optionally the main window's close, then the guardian's tree kill. A replaced or stopped
  process never schedules a restart. State, `LastError`, restart and unexpected-exit counts, the last standard-error
  lines; `StateChanged`, `Exited`, `GaveUp` and `StderrLine` are raised outside the supervisor's lock.

## [0.1.0] - 2026-10-17

### Added

- Repository, scope and license.
- `DesktopHost.Files`: `AtomicFile` — atomic text-file replace (temp sibling, flush to disk, POSIX-semantics rename
  on Windows, time-budgeted retry whose final exception names the holding processes) and shared reads that never
  block it, with `AtomicFile.Statistics` counters for diagnosing a refused or gapped replace.
- `DesktopHost.Files`: `FileRetry` — file and directory delete and move that retry through transient locks, with a
  configurable budget (`FileRetryOptions`, default 10 attempts, waits 1 s, 2 s, 3 s … capped at 3 s), and
  best-effort `TryDeleteFile` / `TryDeleteDirectory`.
- `DesktopHost.Files`: `FileLockHolders` — names the processes holding a file open, via the Windows Restart Manager.

[Unreleased]: https://github.com/iyulab/desktop-host/compare/v0.10.0...HEAD
[0.10.0]: https://github.com/iyulab/desktop-host/compare/v0.9.2...v0.10.0
[0.9.2]: https://github.com/iyulab/desktop-host/compare/v0.9.1...v0.9.2
[0.9.1]: https://github.com/iyulab/desktop-host/compare/v0.9.0...v0.9.1
[0.9.0]: https://github.com/iyulab/desktop-host/compare/v0.8.0...v0.9.0
[0.8.0]: https://github.com/iyulab/desktop-host/compare/v0.7.0...v0.8.0
[0.7.0]: https://github.com/iyulab/desktop-host/compare/v0.6.0...v0.7.0
[0.6.0]: https://github.com/iyulab/desktop-host/compare/v0.5.0...v0.6.0
[0.5.0]: https://github.com/iyulab/desktop-host/compare/v0.4.0...v0.5.0
[0.4.0]: https://github.com/iyulab/desktop-host/compare/v0.3.0...v0.4.0
[0.3.0]: https://github.com/iyulab/desktop-host/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/iyulab/desktop-host/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/iyulab/desktop-host/releases/tag/v0.1.0

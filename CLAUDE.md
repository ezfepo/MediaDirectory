# CLAUDE.md

Guidance for Claude Code when working in this repository.

## What this is

MediaDirectory is a small Windows desktop utility (WinForms, .NET 10) with one window and a side menu
(Sort new files, Near duplicates, Compress videos, Review folders, Activity log, Settings). Its main job: pick a folder, click Sort files,
and every photo/video directly inside that folder gets moved into a `yyyy-MM-dd` subfolder based on the earliest date it can determine for
that file (EXIF metadata, WhatsApp-style filename, or file timestamps — whichever is
earliest). It does not recurse into subdirectories.

## Structure

- `MediaDirectory.slnx` — solution file (modern XML-based `.slnx` format, not `.sln`).
- `MediaDirectory/MediaDirectory.csproj` — SDK-style project, `net10.0-windows`, WinForms.
- `MediaDirectory/Program.cs` — entry point. With arguments (`--dir`, `--library`, `--group-by-month`,
  `--no-duplicates`, `--no-review`, `--no-classifier`) it runs headless and writes `_mediadirectory-progress.txt`.
- `MediaDirectory/frmMain.cs` — the main window, built in code (no designer file): side menu, library under it, one
  page per section (Ctrl+1..6), kept alive so a section keeps running while another is shown; the window does not
  close while one is busy. Only one operation runs at a time (`OperationGate`, shared by the pages: sort/preview,
  near-duplicate search/move, video scan/compression, ffmpeg install), also across processes through a lock file in
  `%LocalAppData%\MediaDirectory\operation.lock` held open while one runs: another window or a headless run (exit code 3)
  is refused with a message. A lock file that cannot be used at all only drops the cross-process part, and the window says so
  once (`LockUnavailable`, raised after the turn is taken and before the operation does anything). A file with the lock's
  name longer than our text is someone else's: it is held but never written over (and only its start is read). An account
  without a local app data folder locks in the temporary folder and is warned the same way (`DefaultLockProblem`). Tests point `OperationGate.DefaultLockPath` to a temporary file (`TestSetup`); the smoke test sets
  `MEDIADIRECTORY_LOCK_DIR` (a full folder path; the file is always `operation.lock`, so it can never be a photo) and puts it back.
  Every section is a `UserControl` in `Views/`; Enter presses each page's `RunButton`, which
  only ever starts a read-only step (sort excepted), never a move.
- `MediaDirectory/Views/` — the new UI pieces: `Theme` (colours, fonts, buttons; a light and a dark `Palette`, chosen in
  Settings › Appearance: Same as Windows (default, follows Windows' app mode live), Light or Dark. Every background and every
  text colour plays one role and differs from the others of its kind in both palettes, so `Theme.Switch` recolours the open
  window by role and recreates the controls Windows draws itself; `Application.SetColorMode` gives those the same mode;
  tests check WCAG contrast of 4.5:1 or better), `Card`, `NavButton`, `ThinProgressBar`,
  `SortView` (choose → sorting with progress, counts per destination and the last moves, Cancel → result with links to
  the folders and the run log; a preview shows the decisions in a list filtered by the tiles (as tall as the window allows), with Save the list and
  Sort these files, and Enter never starts moving after a preview), `NearDuplicatesView` (folder, Pictures/Videos/Both and how
  close → search with progress and Cancel → every copy next to its keeper, ticked, filtered by kind, Move checked copies;
  Enter only starts a search; Move both, unticked at first, moves the kept file as well;
  in the list, Space ticks or unticks Move copy and Enter Move both, for the selected rows), Look for adds Exact copies, Memes and flyers and Doubtful files, off at first: a `CountTile` per kind shows its list
  (`FoundGrid`) and the button moves only that list's ticked files; only copies start ticked), `CompressView` (folder and quality, with an Install ffmpeg card when it is missing →
  scan with progress → tiles per group that filter the list, checked totals and disk space → compress with progress,
  time left and Cancel, the PC kept awake → result on the page with Try again for the ones not done),
  `ReviewView` (Review folders: every file in _review, _memes_and_flyers, _duplicates and _similar under a folder, with why,
  the thumbnail of the file it copies when that is still there (Copy of), and where Back would put it; Back to day folder, Keep here, Move to Recycle Bin, Open in Explorer, all equal buttons),
  `ActivityView` (Activity log: one line per run, newest first, its files beside it, Find a file across every log; reads only),
  `ThumbnailLoader` (background thumbnails, reusable: what is shown goes first, `Preload` does the rest of the list except while an operation runs, `PauseAsync` before moving the files; every page with thumbnails uses all three), `SettingsView` (with an About card: `AboutInfo`, which also says where ffmpeg is and suggests replacing Chocolatey's slower launcher), `Taskbar` (the window's
  taskbar progress and flash, fed by `OperationGate`'s Started/ProgressChanged/Ended events, which the pages feed with `Report`
  and `ReportFailure`), `NavButton` (a count badge, used for the files waiting for review, a running percentage where an operation runs,
  and a dot where one ended out of sight) and `IShortcutPage` (Ctrl+F, F5, Esc per page; Ctrl+1..6 switch pages). A Windows contrast theme overrides
  Appearance: `Palette.HighContrast` builds the palette from the system colours, shading repeated ones apart (`Palette.Unique`). Sizes are written at 96 DPI and scaled by the main window
  (`AutoScaleMode.Dpi`), so pages are created in its constructor; auto-sized buttons must use `GrowAndShrink`.
- `MediaDirectory/AppSettings.cs` — the person's preferences in `%LocalAppData%\MediaDirectory\settings.json`
  (library, recent folders, sort options, near-duplicate and video defaults, window size). Loading never throws:
  a broken file becomes `settings.json.bad`, values are clamped, and the old `library.txt` is read once.
  A file that exists but cannot be read (in use, no access), or a broken one whose `.bad` copy cannot be kept, gives defaults
  that are never saved (`NotRead`); the window does not open on them: `LoadOrGiveUp` asks Retry/Cancel before it opens.
- `MediaDirectory/MediaOrganizer.cs` — the pipeline: duplicates → classifier → doubtful → date folder,
  plus date resolution and the per-run CSV log. `SortAsync` reports a `SortProgress` per file (stage, done/total,
  current file, last move and a copy of the counts) and can be cancelled between files: the file in hand is finished,
  moved files stay and are logged, and the summary has `Cancelled`. Cancelled before the first file: no log.
  `OrganizeOptions.DryRun` (the "Preview only" button) makes the same decisions without moving, creating folders or
  writing the log or the hash cache; `OrganizeSummary.Moves` lists every decision (file, destination, kind, reason), `MovesCsv` saves it.
  Each log row is flushed as it is written. A hash cache that cannot be saved is noted (`CacheNotSaved`), never an error.
  The compressor's temporary `*.compressing.*` files are never sorted or indexed (`VideoCompressor.IsTemporary`).
  The log is opened right before the first file and each row is flushed; a row that cannot be written moves its file
  back and stops the run with `LogFailed` (shown as a note). Folders a run creates are tracked (`CreatedFolders`): one left
  empty by a move that failed or was undone is removed again; folders that were there before are never touched. `RunAsync` is the same run with the old text messages (headless mode).
- `MediaDirectory/StayAwake.cs` — keeps an idle PC out of standby during every operation (the screen may turn off): each
  `OperationGate` turn holds one, so nothing else should create it (a nested one ends the outer request). The request belongs to
  the thread: take and dispose the turn on the same one (the UI thread, around the `Task.Run`).
- `MediaDirectory/ProgressEstimate.cs` — time left at the pace so far and durations in words.
- `CsvField.cs` — every CSV uses `;` between fields; free texts (reasons, details, errors) never carry a `;` of their own
  (it becomes `,`), and a field with `,`, `;`, a quote or a line break is quoted.
- `Wording.cs` (counts and sizes in words) and `SortReport.cs` (notes and one-line summary of a sort) hold the page texts
  outside the forms; `CompressionResult` builds the compression result title, notes and the list for "Try again".
- `DuplicateFinder.cs` + `HashCache.cs` — exact duplicates by size then SHA-256, with a persistent hash cache
  stored as `_hash-cache.tsv` in the library root (re-read and merged on save).
- `SuspicionRules.cs` — cheap heuristics that send files to `_review`. A WhatsApp name is neutral;
  no-EXIF and low-resolution only count together, on non-WhatsApp images.
- `ContentClassifier.cs` — Windows FaceDetector + OCR (WinRT, hence the `net10.0-windows10.0.19041.0` TFM).
  Text rules (OCR meme/flyer and the 20–59 character grey zone) skip images with camera EXIF.
  Faceless images with 20–59 OCR characters go to `_review`; faceless phone-screen-shaped images go to
  `_memes_and_flyers` when landscape and to `_review` when portrait.
- `VideoClassifier.cs` — WhatsApp videos (`-WA0001` names) nobody filmed, with the classifier option on: `null-…` names and 1080x1080
  go to `_memes_and_flyers`; 20+ OCR characters in the middle one of three frames (ffmpeg) go to `_review`. Flat colour was measured
  and left out: dark family videos look the same. Camera names are never read. Without ffmpeg only the name counts (`VideosNotChecked`).
- `VideoCompressor.cs` + `CompressionRun.cs` — optional H.265 re-encoding through an external `ffmpeg`, and
  MP4 conversion (stream copy or H.264) of the other containers that are not worth compressing;
  originals are moved to `_originals` (never deleted), file timestamps are kept, and
  `_compressed-originals.tsv` keeps them visible to the duplicate check. A row is written only once the original is in
  `_originals` (if it cannot be, the original goes back), taken out again when the swap fails and the original is back,
  and a file never matches the row of its own path: a row must never exist for an original still in the folder. When a
  row cannot be taken out (list locked), the result says which line to delete by hand. A copy must keep the
  whole picture (`KeepsPicture`: length of the picture stream): ffmpeg can exit 0 with seconds of picture under
  the full sound, which cut 14 library videos while only the file's length was compared. `StreamTimes` then lists every packet's
  time in both files and rejects a copy with a hole of about a second in picture or sound, whatever the video's length and
  container; packets marked `D` (hidden by a trim) do not count, and frames are only counted when the original's container does. Recording location and camera model
  are kept, including from `.mov` sources. `CompressionRun` runs a list one by one (a failure is explained and the run goes
  on, Cancel stops the video in hand and keeps its original), reports a `CompressProgress` and writes
  `_mediadirectory-compression.csv` (to "… (2).csv" while that is locked).
- `FfmpegInstaller.cs` — offers to install `ffmpeg` through winget when it is missing.
- `GridFilterRow.cs`, `FileMenu.cs` — per-column filters (plus an `Extra` condition the tiles set) and the right-click
  menus (open, show in folder, copy path; play/compare for compressed videos) of the preview list, the near-duplicate
  pictures and the compression list. In the compression list only videos Compress would act on (`VideoInfo.CanProcess`) have a box.
- `SimilarFinder.cs` + `SimilarityRules.cs` + `ImageHash.cs` + `NearDuplicateSearch.cs` — the Near duplicates page and headless `--similar [--move-similar]`.
  `NearDuplicateSearch` runs pictures, videos or both (videos are skipped without ffmpeg, through the `VideoToolAvailable` seam),
  reports a `ScanProgress` (stage, done/total) and writes the reports; it never moves anything.
  Looks at `.jpg/.jpeg/.png/.heic/.webp` (HEIC/WebP need their Windows codecs). `WicImage.cs` decodes with WIC (scaled while decoding,
  EXIF rotation applied, file read into memory first: much faster than a `FileStream` adapter) to a 72x72 gray grid; `ImageHash` makes
  the 64-bit dHash (stored for the 8 rotations/mirrors, so turned WhatsApp copies match), shared with video frames.
  Cached in `_similarity-cache.tsv`, whose first line holds `ImageHash.Version` (bump it whenever the hash changes; older caches are
  rebuilt). Both caches drop entries of files that are gone, and are saved even when a run is cancelled.
  `FindCopies` first finds near pairs in parallel (flat arrays), then walks the greedy keeper/copy rule; a test checks it against
  the plain every-keeper walk. A move is skipped when the keeper no longer exists.
  `SimilarCandidate.MoveKeeper` (Move both) moves the keeper after its copies, only if they all moved and never from a reviewed day
  folder; its log row has the same path as kept and copy (`IsKeeperRow`), and Review folders then lets both go to the Recycle Bin.
  A lesser copy needs a hash distance <= 6 AND dimensions or file size >= 20% smaller than its keeper AND the same shape
  (long/short side within 3%) AND a 12x12 gray `Detail` picture (also cached) whose correlation with the keeper's, in the orientation
  the hash matched, is >= 0.99 (measured on a real year: WhatsApp copies 0.995-1.000, other shots of the same scene <= 0.985). Never copies:
  bursts (same dimensions and names 1-3 file numbers apart, or shooting times in the name such as `IMG_20230115_103559` at most 10 s
  apart, Samsung `(1)` same-second shots; a ` (2)` after a space is a copy, not a burst) and flat pictures/videos (contrast of the
  9x8 hash grid below `ImageHash.FlatContrast`: pocket shots, blank pages, whose hashes are all zeros).
  Copies go to `_similar` (never deleted) with `_similar-log.csv`; without the move option only `_similar-report.csv` is written.
  The log is opened before the first move: if it cannot be written (open in Excel) nothing moves; a row that fails moves its file back.
  Folders starting with `_` are skipped. Files in reviewed day folders (`yyyy-MM-dd <description>`) are never moved on their own, but a lesser copy there is still listed (`SimilarCandidate.IsReviewedCopy`: unticked on the page, skipped by Check all and by the headless move; ticking it sets `MoveReviewed` and it goes to `_similar` like any copy) and the file stays a keeper for the others.
  The search only scans and writes the reports; moving happens after the review on the page (thumbnails side by side, untick to keep;
  thumbnails load in the background, videos show a frame taken by ffmpeg through the `VideoSimilarity.FfmpegOutput` seam).
  Videos (`VideoSimilarity.cs`, `VideoFingerprint.cs`, Videos/Both on the page / `--similar-videos`): ffmpeg extracts 3 gray 72x72 frames (cache with its own version line)
  (15/50/85% of the length), hashed like photos in 8 orientations (cache `_video-similarity-cache.tsv`). A lesser copy has about the same
  length (+-2 s or 5%), distance <= 8 on every frame and dimensions or size >= 20% smaller. Same `_similar` folder and log.
  Four videos are read at a time and the cache is saved every 2 minutes (`SaveEvery`; written aside and swapped in).
- `LibrarySearch.cs` — what the Near duplicates page can look for in a sorted library (`FindKind`), run one after the other, and
  the page's texts. `Files` walks the folder (no `_` folders, hidden, cloud-only or empty files, links). It never moves anything.
  `ExactCopies.cs`: same size, then same hash; keeps the one in a reviewed day folder, then the one without a copy number.
  `ContentSearch.cs`: faces and text of every picture and WhatsApp video, cached in `_content-cache.tsv` (its first line has a
  version; facts are cached, never verdicts, so `Judge` can change). It leaves out the sort's screen-shape and low-resolution
  rules on purpose: measured on a real library, nearly all they caught was family photos.
- `KeptFiles.cs` — "Keep, don't show again": memes and doubtful files the person selected to keep, in `_kept-files.tsv` in the
  searched folder (path under it, size and time of change, so an edited or moved file shows again). The search leaves them out
  and says how many; "Show the files I kept again" empties the list. A file of that name that is not ours is left alone.
- `SetAside.cs` + `MoveLog.cs` — moves what that search found to its side folder and logs it to `_library-log.csv`, which gives
  Review folders the exact folder to put a file back in. A file (or an exact copy's kept file) that changed since the search
  is not moved. `MoveLog` is the shared "opened before the first move, a row that fails moves its file back" log, also used by
  the near-duplicate move and Review folders.
- `GpuFrames.cs` — 8-bit H.265 frames are decoded by the graphics card (`-hwaccel d3d11va`, `GpuFrameGrabber` seam): few key frames
  make them slow on the processor. The frames must be byte-identical, so the first 9 of each search are read both ways and one
  difference turns the card off; what it cannot read goes to the processor. H.264 never uses it: measured on an Intel UHD, it
  fails on Baseline and once returned a wrong picture without an error. One ffmpeg for the three frames was measured slower.
- `ReviewFolders.cs` — the Review folders page without its window. `Find` lists the media in the side folders at any depth
  (other `_` folders, junctions and links are not entered), with the reason from the sort's run log (by name, also without a
  ` (2)` copy number) or, for `_similar`, where the copy came from and its kept file (`_similar-log.csv` next to it, matched by
  file name; logged paths are re-rooted under the folder as it is now with `Rebase`, and one that was outside the searched folder
  is "not known", never followed). Back: `_similar` copies go back where they came from (unknown: not moved); the others to their
  day folder under the sorted folder, dated as the sort does (Group by month followed), or, when `_library-log.csv` has them,
  exactly where they were. Keep here writes the name to
  `_reviewed.txt` in that folder (hidden except under Reviewed; names leave the list when their file is moved back or recycled).
  Move to Recycle Bin only where Windows really keeps the file (`HasRecycleBin`: fixed local disk by its own letter, no SUBST,
  no junction/link/mounted folder on the way, bin not off by policy or per volume, file not bigger than the bin), and a
  `_similar`/`_duplicates` copy only while the file it copies exists; through `SHFileOperation` with undo and the "would delete
  for good" warning owned by the window; seams `RecycleBinAvailable` and `SendToRecycleBin`. Each action lists the files again
  first (a file gone since is left alone). Every action is logged to `_review-log.csv` in the folder looked at: opened before the
  first file (unwritable: nothing happens), a row that fails moves its file back; nothing is ever overwritten.
- `LibraryIndex.cs` — one walk of a folder tree finds the side folders and the logs for Review folders, Activity log and the
  menu's waiting count; remembered in memory and in `%LocalAppData%\MediaDirectory\folder-index.json` (tests point it to their
  own folder), so pages show what was found last time at once and walk again in the background. Only paths are kept; pages
  always read the folders and logs themselves. Review actions read again only the folders of the checked files.
- `ActivityLog.cs` — the Activity log page without its window: finds the logs under a folder (`_mediadirectory-log.csv`,
  `_similar-log.csv`, `_library-log.csv`, `_mediadirectory-compression.csv` and its " (2)" spare, `_review-log.csv`; `_` folders, junctions and
  links not entered), reads them by column position (older sort logs have Spanish headers and side folder names), skips rows
  without a date, and groups each log's rows into runs where more than 10 minutes pass between two. The near-duplicate log has
  no date per row: its rows count from the log's last write. `Summarize`, `WentTo`, `Why` give the page's texts; `Search`
  finds file names. It never writes.
- `MediaMetadata.cs` — EXIF date, camera make/model and dimensions via MetadataExtractor.
- `MediaDirectory/app.ico` — application icon (also used as the .exe icon via
  `ApplicationIcon` in the csproj).

- `MediaDirectory.Tests/` — xUnit tests (`net10.0-windows10.0.19041.0`) for the pipeline, duplicates, hash cache,
  suspicion rules, metadata, video helpers and the headless mode. `TestFiles.cs` builds throwaway folders and tiny JPEGs
  with EXIF. The app project exposes its internals to it (`InternalsVisibleTo`).
- `coverage.runsettings` — coverage config (views, WinRT classifier and `GridFilterRow`/`FileMenu` are left out).
- `.github/workflows/ci.yml` — builds in Release and runs the tests with coverage on `windows-latest`.

## Claude Code setup (`.claude/`)

- `smoke-test` skill: builds and runs the headless mode on temporary files. Run it after changing the pipeline.
- `file-safety-reviewer` agent: reviews changes to code that moves or re-encodes the user's files.
- A hook formats whitespace in each edited `.cs` file (designer files excluded).

## Build & run

```sh
dotnet build MediaDirectory.slnx
dotnet run --project MediaDirectory/MediaDirectory.csproj
dotnet publish MediaDirectory/MediaDirectory.csproj -c Release   # output: artifacts/release
```

Tests: `dotnet test MediaDirectory.slnx` (add `--settings coverage.runsettings --collect:"XPlat Code Coverage"` for coverage).
The WinRT classifier and the forms are not covered; the rest of the logic is. What the sort does with the classifier's
findings is (`MediaOrganizer.ClassifiedReason` / `AdjustForClassifier`, tested with made-up `ClassifierResult`s). Keep page
texts and decisions in non-UI classes so they can be tested. `VideoCompressor` is tested against a fake
ffmpeg/ffprobe (`FakeFfmpeg` swaps the `ProbeOutput` and `EncoderRun` seams, so those tests do not run in parallel); only the
code that starts the real processes is left uncovered.

Release builds are pinned to `win-x64`, framework-dependent (set in the csproj); `artifacts/` is ignored by git.

Requires the .NET 10 SDK (or later) with Windows Desktop workload, since this is a WinForms
app and only runs on Windows.

## Date resolution logic (MediaOrganizer.cs)

For each supported file that survives the cleanup steps directly in the selected folder,
the target date is the **earliest** of:
1. File creation / last-write timestamps (`FileTimes`). The last-access time is never used: any program that opens the
   file (this one hashing it, a preview, a viewer) sets it to "now".
2. EXIF `DateTimeOriginal`, if the file has readable EXIF metadata (via `MetadataExtractor`).
3. A date parsed from the filename if it starts with `IMG-`, `VID_`, or `VID-` (WhatsApp
   media naming convention), e.g. `IMG-20230115-WA0001.jpg` → 2023-01-15, or if it contains
   `yyyyMMdd-WA` anywhere (e.g. `null-20240512-WA0003.mp4`).

Dates before 2000 or in the future are ignored from every source. If the selected folder's name is a
year (e.g. `C:\Photos\2025`) and the earliest date is outside it, the earliest candidate inside that
year wins (logged as "date outside the folder's year"); otherwise the earliest valid date is used.
`.dng` files are dated and duplicate-checked only (no classifier, no review rules).

Files are moved into `<selected folder>/<yyyy-MM-dd>/<original filename>`, or
`<selected folder>/<yyyy-MM>/<yyyy-MM-dd>/<original filename>` with the "Group by month" option. Files sent to
`_duplicates`, `_memes_and_flyers` or `_review` get a ` (2)` suffix instead of overwriting. If a file with
the same name already exists at the destination, the source file is left in place rather
than overwritten.

Keep this "earliest of all signals" behavior when touching this logic — it's intentional,
not an oversight, since any of the three signals can be wrong in isolation (e.g. a file
copied between drives loses its original creation time, but EXIF or the WhatsApp filename
survives).

## Conventions

- Nullable reference types and implicit usings are enabled — write idiomatic modern C#
  (file-scoped namespaces, target-typed `new`, collection expressions). Windows are built in code; there are
  no designer files.
- Lists can hold thousands of rows. Fill a row's cells before adding it, and when ticking many boxes work out the count once
  at the end (`SetBoxes`, `FoundGrid.Tick`): doing it per box is quadratic and froze the window.
- Long-running work (`SortView.RunAsync`) runs off the UI thread via `Task.Run` — preserve
  that pattern for anything that touches the filesystem so the form doesn't freeze.
- Add a test next to any change in the pipeline or date resolution. Pipeline tests run `MediaOrganizer.RunAsync` on
  temporary folders with `UseClassifier: false`, so they never need WinRT or ffmpeg. Non-trivial logic that is hard to
  test belongs in a non-UI class.

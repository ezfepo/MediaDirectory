# MediaDirectory

A small Windows desktop utility that sorts a folder full of photos and videos into
date-named subfolders — useful for cleaning up a camera roll or WhatsApp media dump
that's been exported as one big pile of files.

Point it at a folder and it moves every photo/video directly inside into a `yyyy-MM-dd`
subfolder, based on the earliest date it can determine for that file:

- File creation / last-write timestamps (not the last-access time, which changes whenever a file is opened)
- EXIF `DateTimeOriginal` metadata (for photos that have it)
- A date embedded in the filename, for WhatsApp-style names (`IMG-20230115-...`,
  `VID_20230115-...`, `VID-20230115-...`), or `yyyyMMdd-WA` anywhere in the name (`null-20240512-WA0003.mp4`)

The **earliest** of these wins, since any single signal can be wrong on its own — for
example, a photo copied between drives loses its original timestamps, but its EXIF data
or WhatsApp-style filename still reveals the real date.

Dates before 2000 are ignored from every source (blank `1980-01-01` file times, unset camera
clocks). When the selected folder is named after a year (e.g. `C:\Photos\2025`) and the
earliest date falls outside it, the earliest date inside that year is used instead, if any.
Camera RAW `.dng` files are only dated and checked for duplicates.

Supported extensions: `.jpg`, `.jpeg`, `.png`, `.heic`, `.webp`, `.gif`, `.mp4`, `.mov`, `.3gp`. It only looks at
files directly inside the selected folder — it does **not** recurse into subdirectories,
and it never overwrites a file that already exists at the destination (the source file is
left in place instead).

## Cleanup before sorting

Three optional steps run before the date sort (all on by default, each with its own checkbox).
Nothing is ever deleted: files are only moved into folders inside the selected folder, and every
decision is appended to `_mediadirectory-log.csv` (file, destination, reason).

| Step | Destination | How |
|------|-------------|-----|
| Exact duplicates | `_duplicates` | SHA-256 against the **Library** folder (e.g. `C:\Photos`) and against earlier files in the same batch. Only files with a matching size get hashed, and library hashes are cached in `_hash-cache.tsv` at the root of the Library folder (merged on save, so parallel runs keep each other's entries), so later runs are fast. Cloud-only placeholders are skipped. |
| Fine classifier | `_memes_and_flyers` | Windows' built-in face detection + OCR, fully local. No faces and 60+ characters of text, or 250+ characters even with faces → flyer, meme, ad or chat screenshot (only for images **without** camera make/model in EXIF: in camera photos, signs and posters in the scene fool the OCR). Also any faceless **landscape** image without camera EXIF shaped like a screen (aspect ratio 2:1 or more, or a common phone screen size such as 2400x1080), WhatsApp name or not; portrait ones go to `_review`, since cropped real photos look like that too. Of the videos, only those received by WhatsApp: its own promotions (`null-…` names) and 1080x1080 ones. |
| Doubtful files | `_review` | Screenshot names, `.webp`/`.gif` stickers, or (with the classifier on) faceless images with only a little text (20–59 characters) or a portrait phone-screen shape, on their own. Images with **both** no camera make/model in EXIF **and** longest side under 1000 px, unless the name is WhatsApp-style (`IMG-`, `VID-`, `-WA0001`), since WhatsApp strips EXIF from real photos too. If the classifier found faces, those weak signals are ignored and the photo is sorted normally. Videos are flagged by name and, when received by WhatsApp and with ffmpeg installed, by text in most of three frames (ads, flyers, TikToks). |

Order: duplicates → classifier → doubtful → date folder.

## Near duplicates

**Near duplicates** finds smaller or lower-quality copies of the same photo or video and shows each next to the
file it would be kept for. The ticked copies move to `_similar`; nothing is deleted. Space ticks or
unticks **Move copy** in the selected rows, and Enter **Move both**, for when neither file is worth keeping: the kept file moves to `_similar` with its copy. Files in reviewed day folders
(a description after the date) are not moved on their own: a smaller copy there is listed unticked, **Check all** leaves it
unticked, and it moves only if you tick **Move copy**. **Review folders** can put them back or send them to the Recycle Bin.

**Look for** adds three more searches of folders that are already sorted, all off at first:

| Option | What it finds | Goes to |
| --- | --- | --- |
| Exact copies | the same file twice, byte for byte | `_duplicates` |
| Memes and flyers | pictures full of text without camera data, and WhatsApp's own promotions | `_memes_and_flyers` |
| Doubtful files | pictures and WhatsApp videos with some text, screenshots, stickers | `_review` |

Each kind has its own list; its tile shows it, and the button moves only the ticked files of the list shown. Copies start
ticked. Memes and doubtful files start unticked, because invitations and photos of signs look the same to the search.
Every move is written to `_library-log.csv`, so **Review folders** puts a file back exactly where it was.

The first search for memes or doubtful files reads the text and faces of every picture, which can take hours in a big
library. It is remembered in `_content-cache.tsv` (also after Cancel), so the next ones only read new files.

## Compressing videos

**Compress videos...** opens a second window: pick a folder, **Scan**, and every video is listed with its
resolution, duration, size, current Mbps, the target for its size and the estimated saving. Check rows (or
**Check all candidates**) and press **Compress checked**. While you check videos, the window shows the
space the copies need, the free space on that drive and whether it is enough. **Fast mode** uses a faster
encoder preset: about a third less time for the same size, with slightly lower quality.

Videos that are not worth compressing and are not MP4 (`.3gp`, `.avi`, `.mov`, `.mpg`, `.wmv`...) show
**convert to mp4**; **Check all to convert** selects them. H.264 and H.265 pictures are copied without
re-encoding; older codecs are re-encoded to H.264. The original goes to `_originals` as usual.

Both compression and conversion keep the recording location and camera model, including those of `.mov`
files from iPhones.

While anything runs (a sort, a search, a scan, a compression...), the app asks Windows not to go to standby
(the screen may still turn off; closing the lid still suspends a laptop). At the end a result window lists the videos
that were left as they were, why, and a button to retry them; every video is also logged to
`_mediadirectory-compression.csv` in the scanned folder.

Each column has a filter box (text, or `> 100` / `< 5` for numbers); **Check all candidates** only checks
the rows shown, and checked rows hidden by a filter are not compressed. Right-click a video to play it or
its original, or to show either one in its folder. Videos are re-encoded to H.265 with the Intel
hardware encoder when available (`libx265` otherwise, much slower).

- The target is 6 Mbps for 1080p (adjustable), 3 for 720p, 1.8 below that, 10 for 1440p, 16 for 4K, and
  50% more for real high-frame-rate video. Videos that would shrink by less than 25% and HDR videos are skipped.
- Each original is moved to `_originals` inside the scanned folder and the copy takes its place with the same
  file timestamps (`.avi`, `.mpg` and `.3gp` become `.mp4`). The copy is rejected if its duration does
  not match, if a second or more of picture or sound is missing anywhere, or if it is not smaller. Space is freed only when you delete `_originals` yourself.
- The size and SHA-256 of each original go to `_compressed-originals.tsv` in the Library folder, so importing
  the same original again is still reported as a duplicate.

## Requirements

- Windows 10 (1809) or later
- [.NET 10 SDK](https://dotnet.microsoft.com/download) (or later) to build and run
- `ffmpeg` and `ffprobe` on the PATH, only for compressing videos. If they are missing, **Scan** offers to install
  them with winget (`winget install Gyan.FFmpeg`). Prefer winget to Chocolatey, whose launcher starts a second program
  each time and slows down reading many videos; **Settings › About** shows which ffmpeg is in use

## Build & run

```sh
dotnet build MediaDirectory.slnx
dotnet run --project MediaDirectory/MediaDirectory.csproj
```

Or open `MediaDirectory.slnx` in Visual Studio 2022+ and press F5.

To get a copy to run outside the source tree:

```sh
dotnet publish MediaDirectory/MediaDirectory.csproj -c Release
```

The result is in `artifacts\release\` (64-bit; needs the .NET 10 Desktop Runtime).

## Usage

1. Launch the app.
2. Click **Select** and choose the folder containing your photos/videos.
3. Optionally tick **Group by month** to get `yyyy-MM\yyyy-MM-dd` instead (handy when the
   selected folder is a year folder such as `C:\Photos\2025`).
4. Click **Process**. Matching files are moved into `yyyy-MM-dd` subfolders of that same
   folder.

Processing runs on a background thread, so the window stays responsive on large folders.

### Command line (no window)

```
MediaDirectory.exe --dir C:\Photos\2025 --library C:\Photos --group-by-month [--no-duplicates] [--no-review] [--no-classifier]
```

Progress (and the final summary) is written to `_mediadirectory-progress.txt` in the selected folder.

## Notes

- This is a personal utility, kept intentionally small. `dotnet test MediaDirectory.slnx` runs the unit and pipeline tests (also run by CI), and
  `.claude/skills/smoke-test/smoke-test.ps1` runs a quick end-to-end check of the sorting on temporary files.
- Files are **moved**, not copied. Consider backing up the folder first if you're trying
  it out on files you can't afford to lose.

## License

MIT — see [LICENSE](LICENSE).

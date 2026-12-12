---
name: smoke-test
description: Build PictureDirectory and run it headless on throwaway files to check that sorting, duplicates and review rules still work. Use after changing the pipeline, the project file or a package.
---

Run from the repository root:

```powershell
pwsh .claude/skills/smoke-test/smoke-test.ps1
```

The script builds the app, creates a temporary folder with fake media, runs the headless mode on it
and checks where each file ended up. It exits with a non-zero code if a check fails.

It never touches real photos. Do not point the app at `D:\Pictures` or `C:\Camera` to test a change.

It does not cover the classifier (it runs with `--no-classifier`), the windows or video compression.
When a change adds or alters a sorting rule, add a case to the script.

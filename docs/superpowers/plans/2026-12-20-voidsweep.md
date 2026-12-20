# Voidsweep Implementation Plan

**Goal:** ship Voidsweep 1.0 as a Windows app with a one-paste installer.
**Architecture:** `Voidsweep.Core` (scan, evidence, guard, deletion; no UI) and `Voidsweep.App` (WPF). Tests are a dependency-free console runner; Windows-only tests run in GitHub Actions on real Windows.
**Tech stack:** .NET 10, WPF, GitHub Actions. No third-party packages.
**Spec:** `docs/superpowers/specs/2026-12-20-voidsweep-design.md`

## Review focus (each has a test)
- Junction inside a deleted folder: target survives.
- Path spelled oddly (`C:/Windows.`, `..`, `\\?\`, 8.3 names): still blocked.
- File open in another program: closed and deleted, or queued for restart.
- Install folder shared with, or parent of, another app: not removed.
- Cloud-only files: counted as taking no space.

## Tasks
- [x] 1. Guard, formats, command parsing, verdicts, treemap
- [x] 2. Scanner
- [x] 3. Force deleter with lock breaking
- [x] 4. App catalogue, usage evidence, app removal
- [x] 5. WPF interface
- [x] 6. CI build, Windows tests, screenshots, release, installer

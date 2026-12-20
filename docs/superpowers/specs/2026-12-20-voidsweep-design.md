# Voidsweep design

**Why:** the owner's drives fill up and it is hard to see with what, or which apps are no longer used. Voidsweep shows both and force deletes what is chosen. It is separate from the Force Delete project and shares nothing with it.

**Goals:** scan chosen drives; storage map plus largest files; installed apps with size, last use and evidence; forced deletion; a futuristic interface.
**Non-goals:** duplicate finding, registry cleaning, scheduled cleaning, telemetry.
**Failure even if it works:** deleting anything Windows needs, or anything not shown on the review screen.

## Approaches
1. **Native C# / WPF (chosen):** fast scans, full access to Windows APIs, one self-contained install.
2. Electron: easy visuals, but large, slow at scanning, and needs a native helper for deletion anyway.
3. PowerShell with a window: no build, but too slow for whole drives and weak visually.

## Rules
- Nothing is ever selected automatically.
- The review screen lists every path, and the delete button stays off until the permanent-deletion box is ticked.
- Blocked: drive roots, Windows and boot files, the containers Program Files / ProgramData / Users / profiles / personal folders themselves, any parent of those, folders holding a registered driver, hardware driver packages, and Voidsweep itself.
- Links and junctions are removed as links. Their targets are never touched.
- Locked item: close what holds it, retry, take ownership, retry, then delete at next restart. Windows' own processes are never closed.
- Apps: close, run own uninstaller, then remove folder, services, startup entries, shortcuts and the installed-apps entry. Settings folders are offered unticked.
- An app folder shared with another installed app is not removed.
- Last use comes from Windows' launch records (UserAssist, BAM, Prefetch) and running programs. Verdicts: in use, likely unused, not sure. Runtimes, and apps whose background service is running, are "not sure" unless in use.

## Look
Deep violet space, cut-corner panels, Bahnschrift type (ships with Windows). Drive rings are the signature. Cyan = act, magenta = delete, amber = caution.

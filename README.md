# Voidsweep

> **Voidsweep is not open source. All rights reserved.** You need the owner's written permission before you use, share or sell it. To ask, [open an issue](https://github.com/unknownleaves/voidsweep/issues). See [LICENSE](LICENSE).

A Windows app that shows what is filling your drives, points out apps you probably no longer use, and force deletes what you choose.

- **Drives:** pick the drives to scan.
- **Storage map:** bigger blocks take more space. Click a folder to open it. Ctrl+click selects.
- **Largest files:** the 1,000 biggest files on the scanned drives.
- **Apps:** size, when each was last opened, and how Voidsweep knows.
- **Force delete:** closes programs holding an item, takes ownership if needed, and queues anything still locked for the next restart. Apps run their own uninstaller first, then leftovers go.

Nothing is selected for you, and a review screen lists everything before it is deleted. Deletion is permanent. Windows' own files, hardware drivers and user folders themselves are blocked.

Windows counts some of its files in two places, so the total for the Windows folder can read higher than the space it really uses.

## Install
Paste this into PowerShell and choose Yes when Windows asks for permission:

```powershell
Start-Process powershell -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -Command "try { [Net.ServicePointManager]::SecurityProtocol = ''Tls12''; irm https://raw.githubusercontent.com/unknownleaves/voidsweep/main/installer/install.ps1 -UseBasicParsing | iex; Start-Sleep 4 } catch { Write-Host $_ -ForegroundColor Red; Read-Host ''Press Enter to close'' }"'
```

Run it again to update. Remove it like any other app, from Windows Settings.

## Build
Needs the .NET 10 SDK on Windows: `dotnet publish src/Voidsweep.App -c Release -r win-x64 --self-contained`
Tests: `dotnet run --project tests/Voidsweep.Tests`. The Windows tests create and delete a fake app, so run them on a spare machine.

## Licence

Copyright © 2026 unknownleaves. All rights reserved. Voidsweep is proprietary software. Using, copying, changing, sharing or selling it needs the owner's written permission, and unauthorised use may lead to legal action: see [LICENSE](LICENSE). Third-party components keep their own licences.

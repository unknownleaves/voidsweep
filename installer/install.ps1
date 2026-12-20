param([string]$Zip, [switch]$NoLaunch)
$ErrorActionPreference = 'Stop'; $ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = 'Tls12'
$dir = Join-Path $env:ProgramFiles 'Voidsweep'
$work = Join-Path $env:SystemRoot ('Temp\voidsweep-' + [guid]::NewGuid())
New-Item -ItemType Directory $work | Out-Null
try {
    if (-not $Zip) {
        $base = 'https://github.com/unknownleaves/voidsweep/releases/latest/download/Voidsweep-win-x64.zip'
        $Zip = "$work\app.zip"
        Write-Host 'Downloading Voidsweep...'
        Invoke-WebRequest $base -OutFile $Zip -UseBasicParsing
        Invoke-WebRequest "$base.sha256" -OutFile "$work\hash.txt" -UseBasicParsing
        if ((Get-FileHash $Zip -Algorithm SHA256).Hash -ne (Get-Content "$work\hash.txt" -Raw).Trim()) { throw 'The download was damaged. Run the script again.' }
    }
    Write-Host 'Installing...'
    Expand-Archive $Zip "$work\app"
    Get-Process Voidsweep -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dir\*" } | Stop-Process -Force
    Start-Sleep -Milliseconds 500
    if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
    # Copied, not moved, so the files take Program Files' own protection.
    Copy-Item "$work\app" $dir -Recurse
    $exe = Join-Path $dir 'Voidsweep.exe'
    $sh = New-Object -ComObject WScript.Shell
    foreach ($p in 'CommonPrograms', 'CommonDesktopDirectory') {
        $l = $sh.CreateShortcut((Join-Path ([Environment]::GetFolderPath($p)) 'Voidsweep.lnk')); $l.TargetPath = $exe; $l.WorkingDirectory = $dir; $l.Save()
    }
    $key = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Voidsweep'
    New-Item $key -Force | Out-Null
    $ps = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
    @{ DisplayName = 'Voidsweep'; DisplayIcon = $exe; Publisher = 'unknownleaves'; InstallLocation = $dir
       DisplayVersion = (Get-Item $exe).VersionInfo.ProductVersion; UninstallString = "`"$ps`" -NoProfile -ExecutionPolicy Bypass -File `"$dir\uninstall.ps1`"" }.GetEnumerator() |
        ForEach-Object { Set-ItemProperty $key $_.Key $_.Value }
    Set-ItemProperty $key EstimatedSize ([int]((Get-ChildItem $dir -Recurse | Measure-Object Length -Sum).Sum / 1KB)) -Type DWord
    Write-Host 'Voidsweep is installed. You will find it on your desktop and in the Start menu.' -ForegroundColor Cyan
    if (-not $NoLaunch) { Start-Process $exe }
} finally { Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue }

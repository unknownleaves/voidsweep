$dir = Join-Path $env:ProgramFiles 'Voidsweep'
Get-Process Voidsweep -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dir\*" } | Stop-Process -Force
foreach ($p in 'CommonPrograms', 'CommonDesktopDirectory') { Remove-Item (Join-Path ([Environment]::GetFolderPath($p)) 'Voidsweep.lnk') -Force -ErrorAction SilentlyContinue }
Remove-Item 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Voidsweep' -Recurse -Force -ErrorAction SilentlyContinue
Set-Location $env:SystemRoot
Start-Sleep 1
Remove-Item $dir -Recurse -Force

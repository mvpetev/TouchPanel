# Builds TouchPanel like the GitHub workflow does: the self-contained TouchPanel.exe in .\publish, a portable zip and,
# if Inno Setup 6 is installed (winget install JRSoftware.InnoSetup), the installer, both in .\dist. Needs the .NET 10 SDK.
# Note: your own config.json (if you made one) goes into publish\ and the portable zip; the installer always ships
# config.example.json as its defaults.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$version = (([xml](Get-Content TouchPanel.csproj)).Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
Remove-Item publish, dist -Recurse -Force -ErrorAction SilentlyContinue
dotnet publish TouchPanel.csproj -p:PublishProfile=win-x64 --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
New-Item -ItemType Directory -Force dist | Out-Null
Compress-Archive -Path publish\* -DestinationPath "dist\TouchPanel-$version-portable.zip" -Force
$iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if ($iscc) { & $iscc /Q "/DAppVersion=$version" installer\TouchPanel.iss; if ($LASTEXITCODE -ne 0) { throw "ISCC failed ($LASTEXITCODE)" } }
else { Write-Host 'Inno Setup 6 not found: no installer built (winget install JRSoftware.InnoSetup).' }
Get-ChildItem dist | ForEach-Object { Write-Host ("{0}  {1:N1} MB" -f $_.Name, ($_.Length / 1MB)) }

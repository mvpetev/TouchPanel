# Builds TouchPanel into .\publish and zips it as TouchPanel-<version>.zip. Needs the .NET 10 SDK.
# Your own config.json (if you made one) goes into the build; without it, config.example.json is used.
param([string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
if (Test-Path publish) { Remove-Item publish -Recurse -Force }
dotnet publish TouchPanel.csproj -c $Configuration -o publish --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
$version = (([xml](Get-Content TouchPanel.csproj)).Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
$zip = "TouchPanel-$version.zip"
Compress-Archive -Path publish\* -DestinationPath $zip -Force
Write-Host "Built $zip"

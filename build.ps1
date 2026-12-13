<#
.SYNOPSIS
  Builds, tests and packages Whiteboard Pro for Windows (x64 and/or ARM64).
.EXAMPLE
  ./build.ps1                          # test + publish + installer for x64 and arm64
  ./build.ps1 -Arch arm64 -SkipTests -Version 1.2.0
.NOTES
  Requires: .NET 8 SDK, Windows 10/11 SDK build tools (pulled in by NuGet), and Inno Setup 6
  (iscc.exe on PATH or in the default install folder) for the installers. Node is not needed:
  the calculator engine (src/WhiteboardPro.Core/Calculator/engine.js) is committed.
#>
param(
    [ValidateSet("x64", "arm64", "all")] [string] $Arch = "all",
    [string] $Configuration = "Release",
    [string] $Version = "0.1.0",
    [switch] $SkipTests,
    [switch] $SkipInstaller
)
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$archs = if ($Arch -eq "all") { @("x64", "arm64") } else { @($Arch) }

if (-not $SkipTests) {
    dotnet test "$root/tests/WhiteboardPro.Tests/WhiteboardPro.Tests.csproj" -c $Configuration
    if ($LASTEXITCODE) { throw "Tests failed" }
}

foreach ($a in $archs) {
    $out = "$root/artifacts/publish/$a"
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    $platform = if ($a -eq "arm64") { "ARM64" } else { "x64" }

    dotnet publish "$root/src/WhiteboardPro.App/WhiteboardPro.App.csproj" -c $Configuration -r "win-$a" -p:Platform=$platform `
        --self-contained -p:Version=$Version -o $out
    if ($LASTEXITCODE) { throw "App publish failed ($a)" }

    # The worksheet upload's text layer needs PDFium next to WhiteboardPro.exe.
    if (-not (Test-Path "$out/pdfium.dll")) { throw "pdfium.dll missing from the $a publish folder" }
    if (-not (Test-Path "$out/Assets/Fonts/Figtree.ttf")) { throw "Figtree font missing from the $a publish folder" }

    if (-not $SkipInstaller) {
        $iscc = (Get-Command iscc.exe -ErrorAction SilentlyContinue)?.Source
        if (-not $iscc) { $iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" }
        if (Test-Path $iscc) {
            & $iscc "/DArch=$a" "/DSourceDir=$out" "/DAppVersion=$Version" "$root/installer/WhiteboardPro.iss"
            if ($LASTEXITCODE) { throw "Installer build failed ($a)" }
        } else {
            Write-Warning "Inno Setup not found; skipping installer. Portable build is in $out"
        }
    }
}
Write-Host "Done. Installers: $root/installer/Output" -ForegroundColor Green

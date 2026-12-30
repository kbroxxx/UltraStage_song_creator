<#
.SYNOPSIS
    Compila UltraStage Song Creator v1.0.0 en Windows (sin dependencias externas de compilacion).
.DESCRIPTION
    Usa el compilador C# de .NET Framework 4.x incluido en Windows 10/11, incrustando
    icon.ico y los metadatos de AssemblyInfo.cs.
#>
param(
    [string]$OutDir = "build"
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$OutPath = if ([IO.Path]::IsPathRooted($OutDir)) { $OutDir } else { Join-Path $RepoRoot $OutDir }
New-Item -ItemType Directory -Force -Path $OutPath | Out-Null

$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "No se encontro csc.exe en $csc (.NET Framework 4.x requerido en Windows)."
}

$exeOut  = Join-Path $OutPath "UltraStageSongCreator.exe"
$iconIco = Join-Path $RepoRoot "icon.ico"

$sources = @(
    (Join-Path $RepoRoot "src\AssemblyInfo.cs"),
    (Join-Path $RepoRoot "src\UltraStageSongCreator.cs"),
    (Join-Path $RepoRoot "src\TimelineEditor.cs"),
    (Join-Path $RepoRoot "src\UltraStarUtils.cs")
)

$argsList = @(
    "/nologo",
    "/warn:4",
    "/target:winexe",
    "/main:UltraStageSongCreatorForm",
    "/optimize+",
    "/out:$exeOut",
    "/r:System.Windows.Forms.dll",
    "/r:System.Drawing.dll",
    "/r:System.dll",
    "/r:System.Core.dll"
)
if (Test-Path $iconIco) {
    $argsList += "/win32icon:$iconIco"
}
$argsList += $sources

Write-Host "Compilando UltraStage Song Creator v1.0.0..." -ForegroundColor Cyan
& $csc @argsList
if ($LASTEXITCODE -ne 0) {
    throw "Error de compilacion (codigo $LASTEXITCODE)."
}

$info = Get-Item $exeOut
Write-Host ("OK -> {0} ({1:N0} bytes)" -f $info.FullName, $info.Length) -ForegroundColor Green

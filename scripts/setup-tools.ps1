<#
.SYNOPSIS
    Descarga y configura herramientas externas opcionales para UltraStage Song Creator en .\tools\
.DESCRIPTION
    Descarga yt-dlp.exe y ofrece instrucciones/descarga para ffmpeg.exe y mpv.exe, ademas de
    crear opcionalmente el entorno virtual Python (.venv) para el pipeline IA (Demucs + WhisperX).
.EXAMPLE
    .\scripts\setup-tools.ps1
.EXAMPLE
    .\scripts\setup-tools.ps1 -InstallPythonEnv
#>
param(
    [switch]$InstallPythonEnv,
    [switch]$Cuda
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$ToolsDir = Join-Path $RepoRoot "tools"
New-Item -ItemType Directory -Force -Path $ToolsDir | Out-Null

Write-Host "=== UltraStage Song Creator — Configuracion de herramientas ===" -ForegroundColor Cyan
Write-Host "Carpeta de herramientas: $ToolsDir"

# 1) yt-dlp.exe
$ytdlpPath = Join-Path $ToolsDir "yt-dlp.exe"
if (-not (Test-Path $ytdlpPath)) {
    Write-Host "`n[1/3] Descargando yt-dlp.exe (ultima release oficial)..." -ForegroundColor Yellow
    $ytUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe"
    Invoke-WebRequest -Uri $ytUrl -OutFile $ytdlpPath -UseBasicParsing
    Write-Host "  OK -> $ytdlpPath" -ForegroundColor Green
} else {
    Write-Host "[1/3] yt-dlp.exe ya existe en $ytdlpPath" -ForegroundColor Green
}

# 2) ffmpeg.exe
$ffmpegPath = Join-Path $ToolsDir "ffmpeg.exe"
if (-not (Test-Path $ffmpegPath)) {
    Write-Host "`n[2/3] Descargando FFmpeg Essentials (Windows x64)..." -ForegroundColor Yellow
    $tmpZip = Join-Path $env:TEMP "ussc_ffmpeg.zip"
    $tmpExt = Join-Path $env:TEMP "ussc_ffmpeg_ext"
    if (Test-Path $tmpExt) { Remove-Item $tmpExt -Recurse -Force }
    try {
        Invoke-WebRequest -Uri "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip" -OutFile $tmpZip -UseBasicParsing
        Expand-Archive -Path $tmpZip -DestinationPath $tmpExt -Force
        $foundFf = Get-ChildItem -Path $tmpExt -Filter "ffmpeg.exe" -Recurse | Select-Object -First 1
        if ($foundFf) {
            Copy-Item $foundFf.FullName $ffmpegPath -Force
            Write-Host "  OK -> $ffmpegPath" -ForegroundColor Green
        }
        $foundFp = Get-ChildItem -Path $tmpExt -Filter "ffprobe.exe" -Recurse | Select-Object -First 1
        if ($foundFp) { Copy-Item $foundFp.FullName (Join-Path $ToolsDir "ffprobe.exe") -Force }
    } catch {
        Write-Warning "No se pudo descargar FFmpeg automaticamente. Descargalo de https://www.gyan.dev/ffmpeg/builds/ y copia ffmpeg.exe en $ToolsDir"
    } finally {
        if (Test-Path $tmpZip) { Remove-Item $tmpZip -Force -ErrorAction SilentlyContinue }
        if (Test-Path $tmpExt) { Remove-Item $tmpExt -Recurse -Force -ErrorAction SilentlyContinue }
    }
} else {
    Write-Host "[2/3] ffmpeg.exe ya existe en $ffmpegPath" -ForegroundColor Green
}

# 3) mpv.exe
$mpvPath = Join-Path $ToolsDir "mpv.exe"
if (-not (Test-Path $mpvPath)) {
    Write-Host "`n[3/3] mpv.exe no encontrado en $ToolsDir" -ForegroundColor Yellow
    Write-Host "  Descarga mpv Windows x64 desde https://github.com/shinchiro/mpv-winbuild-cmake/releases"
    Write-Host "  y coloca mpv.exe en: $ToolsDir (o junto a UltraStageSongCreator.exe)."
} else {
    Write-Host "[3/3] mpv.exe ya existe en $mpvPath" -ForegroundColor Green
}

# 4) Entorno Python IA opcional (.venv)
if ($InstallPythonEnv) {
    $venvDir = Join-Path $RepoRoot ".venv"
    if (-not (Test-Path $venvDir)) {
        Write-Host "`n[Python] Creando entorno virtual .venv..." -ForegroundColor Cyan
        python -m venv $venvDir
    }
    $pip = Join-Path $venvDir "Scripts\pip.exe"
    & $pip install --upgrade pip
    if ($Cuda) {
        Write-Host "[Python] Instalando PyTorch con CUDA 12.1..." -ForegroundColor Cyan
        & $pip install torch torchaudio --index-url https://download.pytorch.org/whl/cu121
    }
    Write-Host "[Python] Instalando dependencias de pipeline\requirements.txt..." -ForegroundColor Cyan
    & $pip install -r (Join-Path $RepoRoot "pipeline\requirements.txt")
    Write-Host "  OK -> Entorno IA listo en $venvDir" -ForegroundColor Green
}

Write-Host "`nListo. Ahora puedes compilar con: .\scripts\build.ps1" -ForegroundColor Cyan

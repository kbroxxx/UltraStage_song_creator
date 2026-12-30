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
    Write-Host "`n[3/3] Descargando mpv Windows x64 (shinchiro/mpv-winbuild-cmake)..." -ForegroundColor Yellow
    $tmp7z = Join-Path $env:TEMP "ussc_mpv.7z"
    $tmpMpv = Join-Path $env:TEMP "ussc_mpv_ext"
    if (Test-Path $tmpMpv) { Remove-Item $tmpMpv -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $tmpMpv | Out-Null
    try {
        $rel = Invoke-RestMethod -Uri "https://api.github.com/repos/shinchiro/mpv-winbuild-cmake/releases/latest" -Headers @{"User-Agent"="UltraStageSongCreator"}
        $asset = $rel.assets | Where-Object { $_.name -match "^mpv-x86_64-[0-9].*\.7z$" -and $_.name -notmatch "v3|dev|debug" } | Select-Object -First 1
        if (-not $asset) { $asset = $rel.assets | Where-Object { $_.name -match "mpv-x86_64.*\.7z$" } | Select-Object -First 1 }
        if ($asset) {
            Write-Host ("  Bajando {0} (~{1:N1} MB)..." -f $asset.name, ($asset.size / 1MB))
            Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $tmp7z -UseBasicParsing
            & tar -xf $tmp7z -C $tmpMpv
            $foundMpv = Get-ChildItem -Path $tmpMpv -Filter "mpv.exe" -Recurse | Select-Object -First 1
            if ($foundMpv) {
                Copy-Item $foundMpv.FullName $mpvPath -Force
                Write-Host "  OK -> $mpvPath" -ForegroundColor Green
            } else {
                Write-Warning "No se pudo extraer mpv.exe con tar. Descargalo manualmente desde https://github.com/shinchiro/mpv-winbuild-cmake/releases y copialo en $ToolsDir"
            }
        }
    } catch {
        Write-Warning "No se pudo descargar mpv automaticamente. Descargalo desde https://github.com/shinchiro/mpv-winbuild-cmake/releases y coloca mpv.exe en $ToolsDir"
    } finally {
        if (Test-Path $tmp7z) { Remove-Item $tmp7z -Force -ErrorAction SilentlyContinue }
        if (Test-Path $tmpMpv) { Remove-Item $tmpMpv -Recurse -Force -ErrorAction SilentlyContinue }
    }
} else {
    Write-Host "[3/3] mpv.exe ya existe en $mpvPath" -ForegroundColor Green
}

# 4) Entorno Python IA opcional (.venv)
if ($InstallPythonEnv) {
    $venvDir = Join-Path $RepoRoot ".venv"
    $pyExe = $null
    foreach ($c in @(
        (Join-Path $env:LOCALAPPDATA "Programs\Python\Python312\python.exe"),
        (Join-Path $env:LOCALAPPDATA "Programs\Python\Python311\python.exe"),
        (Join-Path $env:LOCALAPPDATA "Programs\Python\Python310\python.exe"),
        "C:\Program Files\Python312\python.exe",
        "C:\Python312\python.exe"
    )) {
        if (Test-Path $c) { $pyExe = $c; break }
    }
    if (-not $pyExe) { $pyExe = "python" }
    if (-not (Test-Path $venvDir)) {
        Write-Host "`n[Python] Creando entorno virtual .venv con $pyExe..." -ForegroundColor Cyan
        & $pyExe -m venv $venvDir
    }
    $ErrorActionPreference = "Continue"
    $vPy = Join-Path $venvDir "Scripts\python.exe"
    & $vPy -m pip install --no-input --upgrade pip
    $autoCuda = $Cuda.IsPresent
    if (-not $autoCuda) {
        try {
            $nv = & nvidia-smi --query-gpu=name --format=csv,noheader 2>$null
            if ($LASTEXITCODE -eq 0 -and $nv) {
                $autoCuda = $true
                Write-Host ("[Python] GPU NVIDIA detectada: " + ($nv | Select-Object -First 1)) -ForegroundColor Green
            }
        } catch { }
    }
    if ($autoCuda) {
        Write-Host "[Python] Instalando PyTorch 2.8 + torchaudio con CUDA 12.6..." -ForegroundColor Cyan
        & $vPy -m pip install --no-input "torch==2.8.0+cu126" "torchaudio==2.8.0+cu126" --index-url https://download.pytorch.org/whl/cu126
        if ($LASTEXITCODE -ne 0) { throw "Error instalando PyTorch CUDA" }
        Write-Host "[Python] Instalando dependencias de pipeline\requirements.txt..." -ForegroundColor Cyan
        & $vPy -m pip install --no-input -r (Join-Path $RepoRoot "pipeline\requirements.txt") --extra-index-url https://download.pytorch.org/whl/cu126
        if ($LASTEXITCODE -ne 0) { throw "Error instalando requirements.txt" }
    } else {
        Write-Host "[Python] Instalando dependencias de pipeline\requirements.txt (CPU)..." -ForegroundColor Cyan
        & $vPy -m pip install --no-input -r (Join-Path $RepoRoot "pipeline\requirements.txt")
        if ($LASTEXITCODE -ne 0) { throw "Error instalando requirements.txt" }
    }
    Write-Host "  OK -> Entorno IA listo en $venvDir" -ForegroundColor Green
}

Write-Host "`nListo. Ahora puedes compilar con: .\scripts\build.ps1" -ForegroundColor Cyan

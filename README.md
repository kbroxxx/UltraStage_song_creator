<p align="center">
  <img src="docs/icon.png" alt="UltraStage Song Creator Icon" width="128" height="128" />
</p>

<h1 align="center">UltraStage Song Creator</h1>

<p align="center">
  <strong>Creador y editor profesional de canciones UltraStar / UltraStage para Windows</strong> · Pipeline IA con separación <strong>Voice-Off (Demucs)</strong>, alineación forzada <strong>WhisperX</strong>, detección real de tono y <strong>Editor Timeline estilo NLE</strong>.
</p>

<p align="center">
  <img alt="Platform Windows 10/11" src="https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D4?style=flat-square&logo=windows" />
  <img alt="Stack C# WinForms + Python IA" src="https://img.shields.io/badge/C%23%20WinForms-Python%20IA-8B5CF6?style=flat-square" />
  <img alt="Executable ~247 KB" src="https://img.shields.io/badge/Ejecutable-~247%20KB-38E2C7?style=flat-square" />
  <img alt="License MIT" src="https://img.shields.io/badge/Licencia-MIT-22C55E?style=flat-square" />
</p>

---

## Capturas

### Estudio principal (creación IA y gestión de canciones)
Entrada desde YouTube o archivo de audio/vídeo local, auto-detección de idioma, carátula JPG desde fotograma, validación UltraStar y apertura directa de cualquier carpeta de canción existente.

![Estudio principal de UltraStage Song Creator](docs/screenshots/01-estudio-principal.png)

### Editor Timeline estilo NLE (Clips, Sílabas, Frases y Forma de Onda)
Línea de tiempo completa desde `0:00` hasta el final real del audio con pista de **Frases** arrastrables en bloque, carriles de **Clips / Sílabas** con badges musicales, forma de onda, vista previa sincronizada con letras en vivo y minimapa inferior interactivo.

![Editor Timeline estilo NLE de UltraStage Song Creator](docs/screenshots/02-editor-timeline.png)

### Modo Piano Roll (ajuste visual de melodía y tonos)
Alterna con un clic a la cuadrícula tonal (`C4`, `G4`, `C5`…) para afinar notas individuales o en grupo (`±1` semitono o `±1` octava), dividir/unir notas y recalibrar `#GAP` sin perder sincronía.

![Modo Piano Roll en UltraStage Song Creator](docs/screenshots/03-piano-roll.png)

---

## Qué hace

- **Generación automática completa con IA (1 clic):** a partir de un enlace de YouTube o un archivo local de audio/vídeo y la letra limpia (una frase por línea), produce una carpeta completa lista para copiar directamente en `songs/` de **[UltraStage](https://github.com/kbroxxx/UltraStage)**.
- **Separación Voice-Off nativa:** separa la voz y la base instrumental con **Demucs (`htdemucs`)** y exporta `vocals_voiceoff.mp3` + `instrumental_voiceoff.mp3` con las etiquetas `#VOCALS:` e `#INSTRUMENTAL:` listas para activar **Voice-Off** automáticamente en UltraStage.
- **Auto-detección de idioma y sincronización robusta:** detecta automáticamente el idioma a partir de la letra (`es`, `en`, `pt`, `fr`, `it`, `de`), ejecuta transcripción y alineación forzada con **WhisperX (`faster-whisper` + `wav2vec2`)** y aplica un alineador monotónico *fuzzy* (programación dinámica) para anclar la letra exacta incluso cuando el ASR se equivoca en alguna palabra.
- **Silabeo automático y tono vocal real:**
  - Divide palabras en **sílabas** (español e idiomas latinos/inglés) o conserva **palabras completas**.
  - Escala el **BPM** automáticamente a resolución UltraStar óptima (`200–450 BPM`) para máxima precisión temporal.
  - Calcula el contorno melódico F0 sobre la pista vocal aislada con **`librosa.pyin`** (`C2–C6`) y suaviza saltos bruscos de octava.
- **Editor Timeline profesional estilo NLE:**
  - Dos vistas intercambiables: **Vista Clips / Sílabas + Frases** y **Piano Roll**.
  - Reproducción sincronizada con `mpv` (mezclador independiente de **Voz**, **Instrumental** y **Maestro**, velocidad regulable y soporte de `#VIDEOGAP`).
  - Forma de onda de audio generada con `ffmpeg`, cabezal interactivo (*scrubbing*), minimapa con manijas de zoom, imán magnético (`Snap` / `N`), cuchilla en cabezal (`Ctrl+K`), selección múltiple en bloque, edición inline de texto y deshacer multinivel (`Ctrl+Z`).
  - **Recorte completo de canción (`[ In` / `Out ]` + `✂ Recortar`):** marca el inicio y/o final arrastrando banderas en la regla (o teclas `I` / `O`) para quitar intros u outros largos; recorta sincronizadamente audio, vídeo, stems Voice-Off y recalcula automáticamente `#GAP`, `#VIDEOGAP` y todos los tiempos del `.txt` (con copia `.txt.bak`).
- **Arreglar canciones UltraStar que ya existen:**
  - Pulsa **`+ Abrir canción`** (`Ctrl+O`) o **arrastra la carpeta** de cualquier canción UltraStar ya existente encima de la ventana (o del editor) para cargarla entera y ajustarla al instante.
  - Detección automática de codificación **UTF-8 / Windows-1252 (ANSI)** para no romper tildes ni `ñ` en canciones clásicas.
  - Conversión automática de archivos antiguos con **`#RELATIVE:YES`** a beats absolutos y soporte completo para canciones externas con `#MP3:`/`#AUDIO:` y `#VIDEO:` separados sin stems.
  - Copia de seguridad automática `.bak` antes de cada guardado.

---

## Cómo funciona por dentro

UltraStage Song Creator combina una interfaz ligera nativa en **C# / Windows Forms (.NET Framework 4.x)** —compilable directamente con `csc.exe` incluido en Windows— con un pipeline IA modular en **Python** (`pipeline/pipeline_completo.py`) y control IPC por Named Pipes hacia **`mpv`**:

```text
┌───────────────────────────────────────────────────────────────────────────┐
│  Interfaz de escritorio Windows (src/*.cs → UltraStageSongCreator.exe)    │
│  ├── UltraStageSongCreator.cs : Portada, metadatos, validación TXT,       │
│  │                              carátula JPG (CoverToolForm) y launcher   │
│  ├── TimelineEditor.cs        : Editor NLE (Clips/Frases + Piano Roll),   │
│  │                              minimapa, forma de onda y control mpv     │
│  └── UltraStarUtils.cs        : Lector inteligente UTF-8/Win-1252,        │
│                                 escáner de carpetas y validador UltraStar │
└──────────────────┬───────────────────────────────────┬────────────────────┘
                   │ CLI args + progreso en vivo       │ Named Pipes IPC + ffmpeg
┌──────────────────▼─────────────────────────┐  ┌──────▼────────────────────┐
│  Pipeline IA Python (pipeline_completo.py) │  │  Multimedia local         │
│  1. Descarga / conversión WAV (yt-dlp/ff)  │  │  ├── mpv.exe (vídeo +     │
│  2. Separación vocal Demucs (htdemucs)     │  │  │   vocals + inst sync)  │
│  3. Detección de BPM escalado (200–450)    │  │  └── ffmpeg.exe (onda     │
│  4. WhisperX + alineación monotónica fuzzy │  │      PCM + carátula JPG)  │
│  5. Silabeo + contorno F0 (librosa.pyin)   │  └───────────────────────────┘
│  6. Export MP3 Voice-Off + Carátula + TXT  │
└────────────────────────────────────────────┘
```

### Detalle del flujo paso a paso

1. **Adquisición de medios (`step_download_youtube` / `step_convert_to_wav`):**
   - Descarga vídeo/audio con `yt-dlp.exe` (o toma el archivo local elegido) y prepara un WAV estéreo a 44,1 kHz en caché local para procesarlo sin pérdidas.
2. **Separación vocal Voice-Off (`step_separate_vocals`):**
   - Ejecuta **Demucs (`htdemucs`)** en GPU CUDA (o CPU como respaldo) en modo `--two-stems=vocals`, generando la pista vocal limpia y el acompañamiento instrumental.
3. **Detección de tempo (`step_detect_bpm`):**
   - Calcula el tempo del audio con `librosa.feature.tempo` y lo duplica/escala al rango óptimo UltraStar (`200–450 BPM`) para que cada beat represente un intervalo fino en el editor.
4. **Transcripción y alineación forzada (`step_transcribe_forced`):**
   - Determina el idioma efectivo a partir de la letra (`resolve_song_language`), transcribe las voces aisladas con **WhisperX (`large-v3-turbo` / fallback automático)** y alinea palabra a palabra con **wav2vec2**.
   - Ancla las frases exactas pegadas por el usuario mediante programación dinámica monotónica (`_anchor_known_lines_to_asr`) con protección frente a colapsos CTC.
5. **Silabeo y extracción melódica (`expand_words_to_syllables` + `step_detect_pitch`):**
   - Divide cada palabra en sílabas proporcionales (si el modo es *Sílabas*), estima el contorno F0 con `librosa.pyin` (`C2–C6`), convierte la frecuencia mediana de cada nota a semitonos UltraStar y suaviza saltos aislados de octava.
6. **Exportación canónica para UltraStage (`step_generate_txt`):**
   - Exporta `Artista - Título.mp3`, `vocals_voiceoff.mp3`, `instrumental_voiceoff.mp3`, `Artista - Título.mp4` (si hay vídeo), `Artista - Título.jpg` (carátula extraída con FFmpeg) y `Artista - Título.txt` en UTF-8 sin BOM listo para UltraStage y UltraStar.
7. **Ajuste fino en el Editor Timeline (`TimelineEditor.cs`):**
   - Lanza hasta 3 instancias sincronizadas de `mpv` (vídeo mudo con `#VIDEOGAP`, pista vocal y pista instrumental) controladas por Named Pipes, genera los picos de onda en segundo plano con `ffmpeg` y recalibra automáticamente `#GAP` si mueves notas hacia la introducción (`beat < 0`).

---

## En qué se basa y qué ocupa

| Componente | Función | Peso aprox. | Incluido en el repo |
| :--- | :--- | :---: | :---: |
| **UltraStage Song Creator** (`C# WinForms` + `pipeline_completo.py`) | App de escritorio Windows, Editor Timeline NLE, validador y script del pipeline IA | **~247 KB** (`.exe` autónomo) | Sí (código fuente + Release) |
| **[FFmpeg](https://ffmpeg.org/)** *(recomendado)* | Forma de onda en el Timeline, exportación MP3/WAV y captura de carátulas JPG | ~80–130 MB | No (descarga aparte) |
| **[mpv](https://mpv.io/)** *(recomendado)* | Reproducción sincronizada de vídeo + pistas Voice-Off dentro del Editor Timeline | ~110 MB | No (descarga aparte) |
| **[yt-dlp](https://github.com/yt-dlp/yt-dlp)** *(opcional)* | Detección de título y descarga directa desde YouTube | ~23 MB | No (descarga aparte) |
| **Entorno Python IA** (`PyTorch`, `Demucs`, `WhisperX`, `librosa`) *(opcional, solo para crear con IA)* | Separación vocal Voice-Off, alineación forzada y pitch F0 | ~3,5–6 GB (con CUDA) | No (instalación aparte vía `requirements.txt`) |
| **Modelos IA cacheados** (`htdemucs`, `whisper`, `wav2vec2`) | Descargados automáticamente la primera vez que ejecutas el pipeline IA | ~2–4 GB | No (caché local) |

- **Requisitos para solo editar canciones existentes:** Windows 10 / 11 (x64), ~50 MB de RAM + `mpv.exe` y `ffmpeg.exe` (no requiere Python ni GPU).
- **Requisitos para ejecutar el Pipeline Completo IA:** Python 3.10–3.12, 8 GB de RAM mínimo (16 GB recomendados) y ~10 GB libres. Funciona en CPU, pero se recomienda **GPU NVIDIA con CUDA (≥ 6 GB VRAM)** para procesar una canción completa en ~1–2 minutos.

---

## Descargas necesarias (links oficiales)

> **Opción rápida (1 clic dentro de la app):** Al abrir `UltraStageSongCreator.exe`, pulsa el botón **`⬇ Herramientas`** en la esquina superior derecha para descargar `mpv.exe`, `ffmpeg.exe` y `yt-dlp.exe` automáticamente en `tools\`, o ejecuta `.\scripts\setup-tools.ps1`.

Si prefieres descargarlos manualmente, aquí tienes todos los enlaces oficiales:

| Qué descargar | Para qué sirve | Obligatorio | Link directo oficial |
| :--- | :--- | :---: | :--- |
| **`UltraStageSongCreator.exe`** | Aplicación principal + Editor Timeline | Sí | [Descargar v1.0.0 (GitHub Releases)](https://github.com/kbroxxx/UltraStage_song_creator/releases/latest) |
| **`mpv.exe`** *(Windows x64)* | Reproducción de vídeo y pistas Voice-Off en el Editor Timeline | Sí *(para audio/vídeo)* | [shinchiro/mpv-winbuild-cmake (Releases)](https://github.com/shinchiro/mpv-winbuild-cmake/releases) · [mpv.io](https://mpv.io/installation/) |
| **`ffmpeg.exe`** *(Windows x64)* | Forma de onda, exportación MP3/WAV y carátulas JPG | Sí *(para onda/carátula)* | [Descargar FFmpeg Essentials ZIP (gyan.dev)](https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip) · [Builds](https://www.gyan.dev/ffmpeg/builds/) |
| **`yt-dlp.exe`** *(Windows x64)* | Botones `1. Detectar` y `2. Descargar` desde YouTube | Opcional *(para YouTube)* | [Descarga directa `yt-dlp.exe`](https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe) · [Releases](https://github.com/yt-dlp/yt-dlp/releases/latest) |
| **Python 3.12** *(Windows x64)* | Ejecutar el **Pipeline Completo IA** (`Demucs` + `WhisperX` + `librosa`) | Opcional *(solo creación IA)* | [python.org/downloads/windows](https://www.python.org/downloads/windows/) |
| **PyTorch CUDA** *(si tienes GPU NVIDIA)* | Acelerar Demucs y WhisperX en GPU NVIDIA | Opcional *(acelera IA)* | [pytorch.org/get-started/locally](https://pytorch.org/get-started/locally/) |
| **UltraStage** *(Reproductor)* | Cantar las canciones que crees con Voice-Off | Recomendado | [kbroxxx/UltraStage (Releases)](https://github.com/kbroxxx/UltraStage/releases) |

Coloca **`mpv.exe`**, **`ffmpeg.exe`** y **`yt-dlp.exe`** dentro de una subcarpeta `tools\` junto a `UltraStageSongCreator.exe` (o directamente al lado del `.exe`):

```text
UltraStageSongCreator/
├── UltraStageSongCreator.exe
├── tools/
│   ├── mpv.exe
│   ├── ffmpeg.exe
│   └── yt-dlp.exe
└── songs/
```

---

## Cómo usarlo (en 3 pasos)

1. Descarga **`UltraStageSongCreator.exe`** desde **[Releases](https://github.com/kbroxxx/UltraStage_song_creator/releases/latest)** (o compílalo con `.\scripts\build.ps1`).
2. Pulsa **`⬇ Herramientas`** dentro de la app (o ejecuta `.\scripts\setup-tools.ps1`) para instalar `mpv.exe`, `ffmpeg.exe` y `yt-dlp.exe` en `tools\`.
   - Si también quieres usar el **Pipeline Completo IA**, configura el entorno Python una vez con `.\scripts\setup-tools.ps1 -InstallPythonEnv` (añade `-Cuda` si tienes GPU NVIDIA).
3. Elige tu flujo:
   - **Crear una canción nueva:** pega un enlace de YouTube o elige un audio/vídeo local, pega la letra limpia, pulsa **`▶ PIPELINE COMPLETO IA`** y afina el resultado en el **Editor Timeline**.
   - **Arreglar una canción existente:** pulsa **`+ Abrir canción`** (`Ctrl+O`) o arrastra su carpeta encima de la ventana para abrirla directamente en el **Editor Timeline**.

### Carpeta de salida generada (lista para `songs/` de UltraStage)

```text
songs/
└── Artista - Canción/
    ├── Artista - Canción.txt          (formato UltraStar UTF-8 con #VOCALS / #INSTRUMENTAL)
    ├── Artista - Canción.mp4          (vídeo, si la fuente incluye vídeo)
    ├── Artista - Canción.mp3          (audio principal completo)
    ├── Artista - Canción.jpg          (carátula)
    ├── instrumental_voiceoff.mp3      (base instrumental Demucs -> activa Voice-Off)
    └── vocals_voiceoff.mp3            (voz aislada Demucs -> activa Voice-Off)
```

> Solo tienes que copiar la carpeta `Artista - Canción` dentro de la carpeta `songs\` de **UltraStage** para cantarla al instante con control de **Voice-Off**.

---

## Ecosistema UltraStage

**UltraStage Song Creator** es la aplicación complementaria oficial del reproductor de karaoke para Windows **[UltraStage](https://github.com/kbroxxx/UltraStage)**:

- **Reproductor principal:** **[https://github.com/kbroxxx/UltraStage](https://github.com/kbroxxx/UltraStage)**
- Todas las carpetas generadas o editadas con **UltraStage Song Creator** son 100% compatibles con la biblioteca instantánea, el barrido sílaba a sílaba, los duetos y el modo **Voice-Off** de **UltraStage** (así como con UltraStar Deluxe, WorldParty y Play).

---

## Atajos de teclado

| Contexto | Atajo | Acción |
| :--- | :--- | :--- |
| Estudio principal | `Ctrl + O` | Abrir carpeta de una canción existente en el Editor Timeline |
| Estudio principal | `Ctrl + S` | Guardar cambios de metadatos / borrador |
| Editor Timeline | `Espacio` | Reproducir / pausar |
| Editor Timeline | `←` / `→` (`Shift` fino) | Mover notas seleccionadas o navegar |
| Editor Timeline | `↑` / `↓` (`Shift ±12`) | Subir / bajar tono en semitonos u octavas |
| Editor Timeline | `N` (`Alt` libre) | Activar / desactivar imán magnético (*Snap*) |
| Editor Timeline | `S` o `Ctrl + K` | Cortar nota en el cabezal rojo |
| Editor Timeline | `Ctrl + D` / `Ctrl + J` | Dividir nota / Unir con la siguiente |
| Editor Timeline | `Ctrl + B` | Cortar frase en la nota seleccionada |
| Editor Timeline | `F` | Ajustar vista a toda la canción (`0:00` a `FIN`) |
| Editor Timeline | `I` / `O` | Marcar inicio (`[ In`) y fin (`Out ]`) de recorte de canción en el cabezal |
| Editor Timeline | `Ctrl + Z` / `Ctrl + S` | Deshacer / Guardar TXT (con backup `.bak`) |

---

## Compilar desde código fuente

No necesitas Visual Studio ni SDK pesados: utiliza el compilador C# de **.NET Framework 4.x** incluido de serie en Windows 10 / 11.

```powershell
# 1. Clonar el repositorio
git clone https://github.com/kbroxxx/UltraStage_song_creator.git
cd UltraStage_song_creator

# 2. Compilar el ejecutable portable con el icono Obsidian Glass incrustado
.\scripts\build.ps1

# 3. (Opcional) Descargar yt-dlp / FFmpeg en .\tools\ y preparar .venv Python IA
.\scripts\setup-tools.ps1
.\scripts\setup-tools.ps1 -InstallPythonEnv -Cuda
```

El ejecutable final se genera en `build\UltraStageSongCreator.exe`.

---

## Licencia y créditos

- El código fuente de **UltraStage Song Creator** se distribuye bajo licencia **[MIT](LICENSE)** (© 2026 Jordi Nieto).
- Consulta **[THIRD-PARTY.md](THIRD-PARTY.md)** para ver las licencias de FFmpeg, mpv, yt-dlp, Demucs, WhisperX, PyTorch y librosa.
- Este proyecto es una herramienta independiente compatible con el formato abierto `.txt` de UltraStar. **No incluye canciones, letras ni archivos con derechos de autor.**

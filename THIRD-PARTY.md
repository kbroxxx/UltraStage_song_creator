# Avisos de terceros y licencias (THIRD-PARTY)

**UltraStage Song Creator** se distribuye bajo licencia **MIT** (consulta [`LICENSE`](LICENSE)) y se apoya en herramientas y librerías externas de código abierto que se descargan o instalan por separado (no se redistribuyen sus binarios ni pesos de modelos dentro de este repositorio).

> **Aviso importante sobre contenidos:** Este repositorio **no incluye canciones, pistas de audio, vídeos, carátulas ni letras con derechos de autor**. Es una herramienta independiente compatible con el formato abierto `.txt` de UltraStar y con el reproductor **[UltraStage](https://github.com/kbroxxx/UltraStage)**.

---

## Herramientas externas (descarga aparte)

| Herramienta | Uso en UltraStage Song Creator | Licencia | Enlace oficial |
| :--- | :--- | :--- | :--- |
| **FFmpeg** (`ffmpeg.exe`) | Conversión WAV/MP3, extracción de carátulas JPG y generación de forma de onda en el Editor Timeline | LGPL 2.1+ / GPL 2+ *(según compilación)* | https://ffmpeg.org/ |
| **mpv** (`mpv.exe`) | Reproducción sincronizada de vídeo y pistas separadas Voice-Off (`vocals` + `instrumental`) mediante IPC Named Pipes en el Editor Timeline | GPL 2.0+ / LGPL 2.1+ | https://mpv.io/ |
| **yt-dlp** (`yt-dlp.exe`) | Detección de metadatos y descarga opcional desde YouTube | Unlicense (Dominio Público) | https://github.com/yt-dlp/yt-dlp |
| **Deno / Node.js** *(opcional)* | Runtime JavaScript opcional utilizado por `yt-dlp` para resolver firmas de YouTube | MIT | https://deno.com/ · https://nodejs.org/ |

---

## Librerías y modelos IA del pipeline Python (`pipeline/pipeline_completo.py`)

| Librería / Modelo | Función en el pipeline | Licencia | Enlace oficial |
| :--- | :--- | :--- | :--- |
| **Demucs (`htdemucs`)** | Separación de fuentes en pista vocal (`vocals_voiceoff.mp3`) e instrumental (`instrumental_voiceoff.mp3`) | MIT | https://github.com/facebookresearch/demucs |
| **WhisperX** (`faster-whisper` + `wav2vec2`) | Transcripción ASR y alineación forzada palabra a palabra sobre la pista vocal | BSD-4-Clause | https://github.com/m-bain/whisperX |
| **PyTorch & torchaudio** | Motor de inferencia GPU (CUDA) / CPU para Demucs y WhisperX | BSD-3-Clause | https://pytorch.org/ |
| **librosa** | Detección de BPM (tempo) y estimación del contorno de tono vocal F0 (`librosa.pyin`, rango `C2–C6`) | ISC | https://librosa.org/ |
| **NumPy & SciPy** | Cálculo numérico y procesamiento de señal de audio | BSD-3-Clause | https://numpy.org/ · https://scipy.org/ |
| **SoundFile** | Lectura/escritura auxiliar de archivos de audio | BSD-3-Clause | https://github.com/bastibe/python-soundfile |

---

## Plataforma de interfaz de usuario

| Componente | Función | Licencia |
| :--- | :--- | :--- |
| **.NET Framework 4.x / Windows Forms** | Interfaz nativa de escritorio Windows (`UltraStageSongCreator.exe`) y Editor Timeline NLE con GDI+ | Componente incluido en Windows 10/11 (Microsoft) |

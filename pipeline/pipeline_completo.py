#!python
"""
UltraStage Song Creator v1.0.0 — Pipeline IA completo
YouTube / Audio local -> Canción UltraStar / UltraStage con pistas Voice-Off
(separación vocal Demucs + transcripción y alineación forzada WhisperX + silabeo + pitch real F0)

Uso:
    python pipeline/pipeline_completo.py \
        --url "https://youtube.com/..." \
        --lyrics "letra.txt" \
        --artist "Artista" \
        --title "Cancion" \
        --output "./songs" \
        --language auto \
        --mode syllables
"""

import argparse
import difflib
import gc
import json
import math
import os
import re
import shutil
import subprocess
import sys
import time
import unicodedata
import warnings
import wave
from pathlib import Path

warnings.filterwarnings("ignore")

# Forzar UTF-8 en stdout/stderr (Windows)
if sys.stdout.encoding is None or sys.stdout.encoding.upper() not in ("UTF-8", "UTF8"):
    try:
        sys.stdout.reconfigure(encoding="utf-8")
    except AttributeError:
        pass
if sys.stderr.encoding is None or sys.stderr.encoding.upper() not in ("UTF-8", "UTF8"):
    try:
        sys.stderr.reconfigure(encoding="utf-8")
    except AttributeError:
        pass

# ──────────────────────────────────────────────────────────────────────
# Rutas y entorno
_SCRIPT_DIR = Path(__file__).parent.resolve()
_ULTRASINGER_SRC = _SCRIPT_DIR / "UltraSinger" / "src"
if _ULTRASINGER_SRC.exists():
    sys.path.insert(0, str(_ULTRASINGER_SRC))

# Buscar carpeta con ffmpeg/yt-dlp/node (portable: mismo dir; repo: ./tools o ../tools)
_REPO_ROOT = _SCRIPT_DIR.parent if _SCRIPT_DIR.name.lower() == "pipeline" else _SCRIPT_DIR
_DIST_DIR = _SCRIPT_DIR
for _cand_dir in (_SCRIPT_DIR, _SCRIPT_DIR / "tools", _REPO_ROOT / "tools", _REPO_ROOT / "dist", _SCRIPT_DIR / "dist"):
    if (_cand_dir / "ffmpeg.exe").exists():
        _DIST_DIR = _cand_dir
        break
if str(_DIST_DIR) not in os.environ.get("PATH", ""):
    os.environ["PATH"] = str(_DIST_DIR) + os.pathsep + os.environ.get("PATH", "")

# En modo portable (si existe python/ o models_cache/ junto al script), guardar cache de modelos en local
_PORTABLE_CACHE = _SCRIPT_DIR / "models_cache"
if (_SCRIPT_DIR / "python").exists() or _PORTABLE_CACHE.exists():
    _PORTABLE_CACHE.mkdir(parents=True, exist_ok=True)
    os.environ.setdefault("HF_HOME", str(_PORTABLE_CACHE / "huggingface"))
    os.environ.setdefault("TORCH_HOME", str(_PORTABLE_CACHE / "torch"))
    os.environ.setdefault("XDG_CACHE_HOME", str(_PORTABLE_CACHE))

import numpy as np
import torch
import torchaudio


def _wav_save(filepath, src, sample_rate, **kwargs):
    arr = src.detach().cpu().numpy()
    arr = np.clip(arr, -1.0, 1.0)
    arr = (arr * 32767.0).astype(np.int16)
    if arr.ndim == 1:
        arr = arr.reshape(-1, 1)
    elif arr.ndim == 2:
        arr = arr.T
    with wave.open(str(filepath), "wb") as wf:
        wf.setnchannels(arr.shape[1])
        wf.setsampwidth(2)
        wf.setframerate(sample_rate)
        wf.writeframes(arr.tobytes())


def _wav_load(filepath, frame_offset=0, num_frames=-1, **kwargs):
    with wave.open(str(filepath), "rb") as wf:
        ch = wf.getnchannels()
        sw = wf.getsampwidth()
        sr = wf.getframerate()
        nf = wf.getnframes()
        raw = wf.readframes(nf)
    if sw == 2:
        data = np.frombuffer(raw, dtype=np.int16).astype(np.float32) / 32768.0
    elif sw == 1:
        data = np.frombuffer(raw, dtype=np.uint8).astype(np.float32) / 128.0 - 1.0
    elif sw == 4:
        data = np.frombuffer(raw, dtype=np.int32).astype(np.float32) / 2147483648.0
    else:
        raise ValueError(f"sample width {sw} no soportado")
    data = data.reshape(-1, ch)
    tensor = torch.from_numpy(data.T.copy())
    if frame_offset > 0:
        tensor = tensor[:, frame_offset:]
    if num_frames > 0:
        tensor = tensor[:, :num_frames]
    return tensor, sr


torchaudio.save = _wav_save
torchaudio.load = _wav_load

# ──────────────────────────────────────────────────────────────────────
# Constantes
def _find_tool(name):
    for cand in [_DIST_DIR / name, _SCRIPT_DIR / name, _SCRIPT_DIR / "dist" / name]:
        if cand.exists():
            return cand
    return _DIST_DIR / name


FFMPEG_BIN = _find_tool("ffmpeg.exe")
FFPROBE_BIN = _find_tool("ffprobe.exe")
YTDLP_BIN = _find_tool("yt-dlp.exe")
DEMUCS_MODEL = "htdemucs"
DEFAULT_DEVICE = "cuda"

LANG_NAMES = {
    "es": "Español",
    "en": "English",
    "pt": "Português",
    "fr": "Français",
    "it": "Italiano",
    "de": "Deutsch",
}

_LANG_STOPWORDS = {
    "es": {
        "que", "de", "la", "el", "los", "las", "por", "para", "con", "una", "como",
        "pero", "porque", "cuando", "donde", "quiero", "tengo", "eres", "estoy",
        "todo", "nada", "nunca", "siempre", "sin", "mas", "más", "aqui", "aquí",
        "este", "esta", "eso", "ese", "esa", "mis", "tus", "sus", "nos", "te",
        "yo", "tu", "tú", "ella", "ellos", "mi", "ti", "ya", "muy", "bien", "hoy",
    },
    "en": {
        "the", "and", "you", "that", "for", "with", "this", "from", "your", "have",
        "are", "was", "were", "not", "but", "what", "all", "can", "when", "there",
        "out", "about", "who", "get", "which", "would", "make", "like", "just",
        "know", "take", "into", "could", "them", "other", "than", "then", "now",
        "only", "come", "over", "think", "also", "back", "after", "work", "want",
        "because", "these", "give", "most", "dont", "cant", "wont", "im", "youre",
        "thats", "its", "ive", "youve", "money", "love", "yeah", "little", "girl",
        "through", "night", "talk", "talks", "listen", "where", "they", "their",
    },
    "pt": {
        "não", "nao", "você", "voce", "com", "uma", "para", "que", "por", "mais",
        "como", "mas", "foi", "são", "sao", "tem", "seu", "sua", "isso", "aqui",
        "quando", "muito", "tudo", "bem", "agora", "sempre", "nunca", "meu", "minha",
        "teu", "tua", "ele", "ela", "eles", "nós", "nos", "também", "tambem",
    },
    "fr": {
        "les", "des", "pour", "avec", "dans", "vous", "nous", "pas", "plus", "mais",
        "tout", "être", "etre", "fait", "comme", "sur", "cette", "sont", "bien",
        "sans", "elle", "ils", "elles", "mon", "ton", "son", "mes", "tes", "ses",
        "qui", "quoi", "quand", "toujours", "jamais", "rien", "très", "tres", "je",
    },
    "it": {
        "che", "non", "per", "con", "una", "sono", "come", "più", "piu", "tutto",
        "quando", "dove", "sempre", "mai", "anche", "questo", "questa", "quello",
        "mio", "mia", "tuo", "tua", "suo", "sua", "noi", "voi", "loro", "della",
        "delle", "degli", "nella", "senza", "cuore", "amore", "oggi", "ancora",
    },
    "de": {
        "der", "die", "das", "und", "nicht", "ich", "du", "wir", "ihr", "sie",
        "ein", "eine", "mit", "auf", "für", "fur", "ist", "sind", "war", "haben",
        "aber", "oder", "wenn", "weil", "wie", "was", "wer", "hier", "immer",
        "mein", "dein", "sein", "auch", "noch", "nur", "schon", "jetzt", "dich",
    },
}


def detect_language_from_lyrics(known_lines):
    """Detecta el idioma dominante de la letra pegada sin dependencias externas."""
    text = " ".join(known_lines or [])
    if not text.strip():
        return None, 0.0, 0

    low = text.lower()
    raw_tokens = re.findall(r"[a-zA-Záéíóúüñàèìòùâêîôûäëïöüãõçß']+", low)
    if not raw_tokens:
        return None, 0.0, 0

    scores = {lc: 0.0 for lc in _LANG_STOPWORDS}
    # Pistas ortograficas muy fuertes
    if any(ch in low for ch in ("ñ", "¿", "¡")):
        scores["es"] += 6.0
    if any(ch in low for ch in ("ã", "õ")):
        scores["pt"] += 6.0
    if "ß" in low:
        scores["de"] += 6.0

    for tok in raw_tokens:
        clean = tok.replace("'", "")
        for lc, sw in _LANG_STOPWORDS.items():
            if tok in sw or clean in sw:
                scores[lc] += 1.0

    ranked = sorted(scores.items(), key=lambda kv: kv[1], reverse=True)
    best_lang, best_score = ranked[0]
    second_score = ranked[1][1] if len(ranked) > 1 else 0.0
    total_hits = sum(scores.values())
    if best_score <= 0 or total_hits <= 0:
        return None, 0.0, 0

    confidence = best_score / total_hits
    margin = (best_score - second_score) / max(1.0, best_score)
    return best_lang, confidence * (0.5 + 0.5 * margin), int(best_score)


def resolve_song_language(requested_lang, known_lines):
    """Resuelve el idioma real a usar: respeta 'auto' y corrige desajustes obvios."""
    req = (requested_lang or "auto").strip().lower()
    det_lang, conf, hits = detect_language_from_lyrics(known_lines)

    if req == "auto":
        if det_lang and hits >= 4 and conf >= 0.35:
            log_ok(f"Idioma auto-detectado desde la letra: {det_lang} ({LANG_NAMES.get(det_lang, det_lang)}, confianza {conf*100:.0f}%)")
            return det_lang
        log("Idioma en modo auto: Whisper detectara el idioma desde el audio")
        return "auto"

    # Proteccion anti-despiste: si la letra es inequivocamente de otro idioma, avisar y corregir
    if det_lang and det_lang != req and hits >= 10 and conf >= 0.65:
        log(f"AVISO: El idioma configurado era '{req}', pero la letra esta claramente en '{det_lang}' ({LANG_NAMES.get(det_lang, det_lang)}, {hits} coincidencias, {conf*100:.0f}%). Ajustando automaticamente a '{det_lang}'.")
        return det_lang

    return req


# ──────────────────────────────────────────────────────────────────────
# Logging helpers
def log(msg):
    ts = time.strftime("%H:%M:%S")
    print(f"[{ts}] {msg}", flush=True)


def log_ok(msg):
    log(f"OK {msg}")


def log_error(msg):
    log(f"ERROR: {msg}")


def auto_device(preferred="cuda"):
    """Detecta si CUDA esta disponible, si no usa CPU."""
    if preferred == "cpu":
        return "cpu"
    try:
        if torch.cuda.is_available():
            gpu_name = torch.cuda.get_device_name(0)
            log(f"CUDA detectado: {gpu_name}")
            return "cuda"
        log("CUDA no disponible, usando CPU")
        return "cpu"
    except Exception:
        return "cpu"


def ms_to_beat(ms, bpm, gap_ms):
    return max(0, int(round((ms - gap_ms) * bpm * 4.0 / 60000.0)))


def freq_to_ultrastar_pitch(freq_hz):
    """Convierte frecuencia (Hz) a pitch UltraStar (0 == C3 == MIDI 48, 12 == C4 == MIDI 60)."""
    if freq_hz <= 0 or math.isnan(freq_hz):
        return None
    midi = 12.0 * math.log2(freq_hz / 440.0) + 69.0
    us_pitch = int(round(midi)) - 48
    return max(-24, min(48, us_pitch))


def normalize_token(word):
    """Normaliza una palabra para comparacion (minusculas, sin tildes ni puntuacion)."""
    s = unicodedata.normalize("NFD", word.lower())
    s = "".join(ch for ch in s if unicodedata.category(ch) != "Mn")
    s = re.sub(r"[^a-z0-9]", "", s)
    return s


# ═══════════════════════════════════════════════════════════════════════
# SILABEADOR (Español fonetico RAE + heuristico/pyphen para otros idiomas)
# ═══════════════════════════════════════════════════════════════════════
_ES_STRONG = set("aeoáéó")
_ES_WEAK_ACC = set("íú")
_ES_WEAK = set("iuü")
_ES_VOWELS = _ES_STRONG | _ES_WEAK_ACC | _ES_WEAK
_ES_ONSETS = {
    "bl", "br", "cl", "cr", "dr", "fl", "fr", "gl", "gr",
    "kl", "kr", "pl", "pr", "tl", "tr", "ch", "ll", "rr",
}


def _split_spanish_core(core):
    """Divide una palabra espanola (solo letras) en silabas usando reglas foneticas."""
    low = core.lower()
    n = len(low)
    if n <= 2:
        return [core]

    # Encontrar nucleos vocalicos (diptongos/triptongos unidos, hiatos separados)
    # y posicion de cada nucleo como (start, end) exclusivo
    nuclei = []
    i = 0
    while i < n:
        ch = low[i]
        is_v = ch in _ES_VOWELS or (
            ch == "y"
            and i > 0
            and (i == n - 1 or low[i + 1] not in _ES_VOWELS)
            and low[i - 1] not in _ES_VOWELS
        )
        if not is_v:
            i += 1
            continue
        start = i
        i += 1
        while i < n:
            nxt = low[i]
            # Manejar 'h' muda intercalada? Mejor no romper visualmente silaba si hay h
            if nxt not in _ES_VOWELS:
                break
            prev = low[i - 1]
            # Hiato: fuerte+fuerte, o debil acentuada con cualquier vocal, o vocales iguales
            if prev == nxt:
                break
            if prev in _ES_STRONG and nxt in _ES_STRONG:
                break
            if prev in _ES_WEAK_ACC or nxt in _ES_WEAK_ACC:
                break
            # Caso 'qu' / 'gu' antes de e/i: la u es muda pero va con el mismo nucleo
            i += 1
        nuclei.append((start, i))

    if len(nuclei) <= 1:
        return [core]

    cuts = [0]
    for k in range(len(nuclei) - 1):
        v1_end = nuclei[k][1]
        v2_start = nuclei[k + 1][0]
        cons = low[v1_end:v2_start]
        c_len = len(cons)
        if c_len == 0:
            # Hiato directo entre vocales
            cut = v2_start
        elif c_len == 1:
            # V-CV (la consonante va con la siguiente silaba)
            cut = v1_end
        elif c_len == 2:
            # Si forman grupo inseparable -> V-CCV, si no -> VC-CV
            if cons in _ES_ONSETS:
                cut = v1_end
            else:
                cut = v1_end + 1
        elif c_len == 3:
            # Si las dos ultimas forman ataque inseparable -> VC-CCV, si no -> VCC-CV
            if cons[1:] in _ES_ONSETS:
                cut = v1_end + 1
            else:
                cut = v1_end + 2
        else:
            # 4 consonantes: las 2 ultimas suelen ser grupo inseparable -> VCC-CCV
            cut = v1_end + 2
        cuts.append(cut)
    cuts.append(n)

    syls = [core[cuts[j]:cuts[j + 1]] for j in range(len(cuts) - 1)]
    return [s for s in syls if s]


def _split_generic_core(core, lang="en"):
    """Silabeador para otros idiomas (usa pyphen si existe, si no heuristica vocalica)."""
    try:
        import pyphen
        dic = pyphen.Pyphen(lang=lang)
        parts = dic.inserted(core).split("-")
        parts = [p for p in parts if p]
        if parts:
            return parts
    except Exception:
        pass

    low = core.lower()
    if len(low) <= 3:
        return [core]

    vowels = set("aeiouyáéíóúàèìòùâêîôûäëïöüãõ")
    nuclei = []
    i = 0
    n = len(low)
    while i < n:
        if low[i] in vowels:
            st = i
            while i < n and low[i] in vowels:
                i += 1
            # En ingles una 'e' muda final no suele ser silaba aparte
            if lang == "en" and i == n and low[st:i] == "e" and len(nuclei) >= 1 and (st == 0 or low[st - 1] != "l"):
                break
            nuclei.append((st, i))
        else:
            i += 1

    if len(nuclei) <= 1:
        return [core]

    cuts = [0]
    for k in range(len(nuclei) - 1):
        v1_end = nuclei[k][1]
        v2_start = nuclei[k + 1][0]
        c_len = v2_start - v1_end
        if c_len <= 1:
            cuts.append(v1_end)
        else:
            cuts.append(v1_end + c_len // 2)
    cuts.append(n)
    syls = [core[cuts[j]:cuts[j + 1]] for j in range(len(cuts) - 1)]
    return [s for s in syls if s]


def split_word_into_syllables(word, lang="es"):
    """Separa una palabra preservando puntuacion inicial y final (ej. '¿Para' -> ['¿Pa', 'ra'])."""
    word = word.strip()
    if not word:
        return []

    m = re.match(r"^([^A-Za-zÁÉÍÓÚÜÑáéíóúüñÀ-ÿ]*)([A-Za-zÁÉÍÓÚÜÑáéíóúüñÀ-ÿ]+)([^A-Za-zÁÉÍÓÚÜÑáéíóúüñÀ-ÿ]*)$", word)
    if not m:
        return [word]

    prefix, core, suffix = m.group(1), m.group(2), m.group(3)
    if lang == "es":
        syls = _split_spanish_core(core)
    else:
        syls = _split_generic_core(core, lang=lang)

    if not syls:
        return [word]
    syls[0] = prefix + syls[0]
    syls[-1] = syls[-1] + suffix
    return syls


def expand_words_to_syllables(phrases, lang="es"):
    """Convierte frases de palabras [{word, start_ms, end_ms, is_word_start}] a silabas."""
    out_phrases = []
    for phrase in phrases:
        out_p = []
        for idx_w, ws in enumerate(phrase):
            word = ws["word"].strip()
            if not word:
                continue
            syls = split_word_into_syllables(word, lang=lang)
            if len(syls) <= 1:
                out_p.append({
                    "word": word,
                    "start_ms": ws["start_ms"],
                    "end_ms": ws["end_ms"],
                    "space_before": idx_w > 0,
                })
                continue

            total_ms = max(40.0, ws["end_ms"] - ws["start_ms"])
            # Peso proporcional a longitud de cada silaba (minimo 1.5 para evitar silabas diminutas)
            weights = [max(1.5, float(len(s))) for s in syls]
            w_sum = sum(weights)
            cur = ws["start_ms"]
            for si, syl in enumerate(syls):
                dur = total_ms * (weights[si] / w_sum)
                nxt = ws["end_ms"] if si == len(syls) - 1 else cur + dur
                out_p.append({
                    "word": syl,
                    "start_ms": cur,
                    "end_ms": max(cur + 25.0, nxt),
                    "space_before": (idx_w > 0 and si == 0),
                })
                cur = nxt
        if out_p:
            out_phrases.append(out_p)
    return out_phrases


# ═══════════════════════════════════════════════════════════════════════
# PASO 1: Descargar audio/video de YouTube
# ═══════════════════════════════════════════════════════════════════════
def _find_js_runtime():
    """Busca un runtime JS (deno o node) primero en la carpeta portable y luego en el sistema."""
    for name, fname in [("deno", "deno.exe"), ("node", "node.exe")]:
        for cand in [_SCRIPT_DIR / fname, _DIST_DIR / fname]:
            if cand.exists():
                return f"{name}:{cand}"
    for name in ("deno", "node"):
        found = shutil.which(name)
        if found:
            return f"{name}:{found}"
    win_node = Path(r"C:\Program Files\nodejs\node.exe")
    if win_node.exists():
        return f"node:{win_node}"
    return None


def step_download_youtube(url, output_dir):
    log(f"Descargando video desde YouTube: {url}")
    if not YTDLP_BIN.exists():
        log_error(f"No se encuentra yt-dlp.exe en {YTDLP_BIN}")
        return None

    os.makedirs(output_dir, exist_ok=True)
    output_template = os.path.join(output_dir, "video_original.%(ext)s")

    cmd = [
        str(YTDLP_BIN),
        "--no-playlist",
        "--no-update",
        "--ffmpeg-location", str(FFMPEG_BIN.parent),
    ]
    js_rt = _find_js_runtime()
    if js_rt:
        cmd.extend(["--js-runtimes", js_rt])
        log(f"JS runtime para YouTube: {js_rt}")

    cmd.extend([
        "-f", "bv*[height<=720][ext=mp4]+ba[ext=m4a]/b[height<=720][ext=mp4]/best",
        "--merge-output-format", "mp4",
        "-o", output_template,
        "--print", "after_move:filepath",
        url,
    ])

    result = subprocess.run(cmd, capture_output=True, text=True, timeout=600)
    if result.returncode != 0:
        err_tail = (result.stderr or "").strip()[-1200:]
        log_error(f"yt-dlp fallo:\n{err_tail}")
        return None

    out_path = result.stdout.strip().split("\n")[-1].strip()
    if out_path and os.path.exists(out_path):
        log_ok(f"Video descargado: {out_path}")
        return out_path

    for f in os.listdir(output_dir):
        if f.startswith("video_original") and f.endswith(".mp4"):
            return os.path.join(output_dir, f)
    return None


def step_convert_to_wav(input_path, output_dir, sr=44100, ac=2, name="audio"):
    log(f"Convirtiendo a WAV: {input_path}")
    os.makedirs(output_dir, exist_ok=True)
    output_path = os.path.join(output_dir, f"{name}.wav")

    if not FFMPEG_BIN.exists():
        log_error(f"No se encuentra ffmpeg.exe en {FFMPEG_BIN}")
        return None

    cmd = [
        str(FFMPEG_BIN), "-y", "-i", input_path,
        "-ar", str(sr), "-ac", str(ac), "-c:a", "pcm_s16le",
        output_path,
    ]
    subprocess.run(cmd, capture_output=True, timeout=180)
    if os.path.exists(output_path):
        log_ok(f"WAV creado: {output_path}")
        return output_path
    return None


# ═══════════════════════════════════════════════════════════════════════
# PASO 2: Separar voces con Demucs
# ═══════════════════════════════════════════════════════════════════════
def step_separate_vocals(audio_path, cache_dir, device=DEFAULT_DEVICE):
    log(f"Separando voces con Demucs ({DEMUCS_MODEL}, device={device})...")
    import demucs.separate

    separated_dir = os.path.join(cache_dir, "separated")
    os.makedirs(separated_dir, exist_ok=True)

    demucs.separate.main([
        "--two-stems", "vocals",
        "-d", device,
        "--float32",
        "-n", DEMUCS_MODEL,
        "--out", separated_dir,
        audio_path,
    ])

    base = os.path.splitext(os.path.basename(audio_path))[0]
    vocals_path = os.path.join(separated_dir, DEMUCS_MODEL, base, "vocals.wav")
    inst_path = os.path.join(separated_dir, DEMUCS_MODEL, base, "no_vocals.wav")

    if os.path.exists(vocals_path):
        log_ok(f"Voces separadas: {vocals_path}")
        return vocals_path, inst_path
    log_error("Demucs no genero archivos de voces; se usara audio original")
    return audio_path, None


# ═══════════════════════════════════════════════════════════════════════
# PASO 3: Detectar BPM (y escalar a resolucion optima UltraStar 200-400)
# ═══════════════════════════════════════════════════════════════════════
def scale_bpm_for_ultrastar(raw_bpm):
    """Escala el BPM real al rango ideal de UltraStar (200-400 BPM -> 37-75 ms/beat)."""
    bpm = float(raw_bpm)
    if bpm <= 0:
        return 300.0
    while bpm < 200.0:
        bpm *= 2.0
    while bpm > 450.0:
        bpm /= 2.0
    return round(bpm, 2)


def step_detect_bpm(audio_path):
    raw_bpm = 0.0
    try:
        from modules.Audio.bpm import get_bpm_from_file
        raw_bpm = float(get_bpm_from_file(audio_path))
    except Exception:
        try:
            import librosa
            y, sr = librosa.load(audio_path, sr=22050, mono=True)
            onset_env = librosa.onset.onset_strength(y=y, sr=sr)
            tempo = librosa.feature.tempo(onset_envelope=onset_env, sr=sr)
            raw_bpm = float(tempo[0]) if len(tempo) > 0 else 120.0
        except Exception as e:
            log_error(f"No se pudo detectar BPM: {e}")
            return 300.0

    us_bpm = scale_bpm_for_ultrastar(raw_bpm)
    log_ok(f"BPM real detectado: {raw_bpm:.1f} -> BPM UltraStar (alta resolucion): {us_bpm:.2f}")
    return us_bpm


# ═══════════════════════════════════════════════════════════════════════
# PASO 4: Transcripcion y alineacion forzada inteligente con letra conocida
# ═══════════════════════════════════════════════════════════════════════
def _load_whisper_model(preferred_model, device, lang):
    import whisperx

    compute_type = "int8_float16" if device == "cuda" else "int8"
    candidates = []
    if preferred_model:
        candidates.append(preferred_model)
    for m in ["large-v3-turbo", "large-v3", "medium", "small"]:
        if m not in candidates:
            candidates.append(m)

    for mn in candidates:
        try:
            log(f"Cargando Whisper {mn} (device={device}, compute={compute_type})...")
            kw = {"device": device, "compute_type": compute_type}
            if lang and lang != "auto":
                kw["language"] = lang
            model = whisperx.load_model(mn, **kw)
            log_ok(f"Modelo Whisper listo: {mn}")
            return model
        except Exception as e:
            log(f"  No se pudo cargar {mn}: {e}")
    return None


def _load_aligner(lang, device):
    import whisperx

    code = lang if (lang and lang != "auto") else "es"
    candidates = [(None, code)]
    if code == "es":
        candidates.insert(0, ("jonatasgrosman/wav2vec2-large-xlsr-53-spanish", "es"))
    for model_name, lc in candidates:
        try:
            kw = {"language_code": lc, "device": device}
            if model_name:
                kw["model_name"] = model_name
            align_model, metadata = whisperx.load_align_model(**kw)
            log_ok(f"Alineador wav2vec2 listo ({model_name or lc})")
            return align_model, metadata
        except Exception as e:
            log(f"  Alineador fallback ({model_name or lc}): {e}")
    return None, None


def _extract_asr_words(aligned_result):
    """Extrae lista ordenada de palabras ASR con timestamps validos."""
    asr_words = []
    for seg in aligned_result.get("segments", []):
        seg_start = float(seg.get("start", 0.0))
        seg_end = float(seg.get("end", seg_start + 0.1))
        words = seg.get("words", [])
        if not words:
            toks = seg.get("text", "").strip().split()
            if not toks:
                continue
            step = max(0.05, (seg_end - seg_start) / len(toks))
            for j, tok in enumerate(toks):
                asr_words.append({
                    "word": tok,
                    "norm": normalize_token(tok),
                    "start": seg_start + j * step,
                    "end": seg_start + (j + 1) * step,
                })
            continue

        # Completar posibles palabras sin timestamp interpolando dentro del segmento
        n = len(words)
        for j, w in enumerate(words):
            tok = w.get("word", "").strip()
            if not tok:
                continue
            ws = w.get("start", None)
            we = w.get("end", None)
            if ws is None or we is None:
                frac0 = j / max(1, n)
                frac1 = (j + 1) / max(1, n)
                ws = seg_start + frac0 * (seg_end - seg_start)
                we = seg_start + frac1 * (seg_end - seg_start)
            asr_words.append({
                "word": tok,
                "norm": normalize_token(tok),
                "start": float(ws),
                "end": max(float(ws) + 0.04, float(we)),
            })
    return asr_words


def _word_similarity(a, b):
    if not a or not b:
        return 0.0
    if a == b:
        return 1.0
    if a in b or b in a:
        shorter = min(len(a), len(b))
        longer = max(len(a), len(b))
        if shorter >= 3 and shorter / longer >= 0.6:
            return 0.85
    return difflib.SequenceMatcher(None, a, b).ratio()


def _anchor_known_lines_to_asr(known_lines, asr_words, total_sec):
    """
    Alinea las palabras de la letra conocida contra las palabras transcritas por Whisper
    mediante programacion dinamica monotonica con similitud fuzzy (resiste palabras parecidas
    en voces rasgadas y salta coros/ad-libs repetidos sin producir saltos gigantes).
    Devuelve 1 segmento por linea de letra conocida preservando saltos de linea exactos.
    """
    known_flat = []
    line_word_ranges = []
    for li, line in enumerate(known_lines):
        raw_words = [w for w in line.split() if w.strip()]
        st_idx = len(known_flat)
        for wi, w in enumerate(raw_words):
            known_flat.append({
                "line_idx": li,
                "word": w,
                "norm": normalize_token(w),
            })
        line_word_ranges.append((st_idx, len(known_flat)))

    if not known_flat:
        return []

    if not asr_words:
        per = total_sec / max(1, len(known_lines))
        return [
            {
                "start": i * per,
                "end": max(i * per + 0.2, (i + 1) * per - 0.05),
                "align_start": i * per,
                "align_end": max(i * per + 0.2, (i + 1) * per - 0.05),
                "text": line,
                "line_idx": i,
                "fallback_words": [],
            }
            for i, line in enumerate(known_lines)
        ]

    known_norms = [k["norm"] for k in known_flat]
    asr_norms = [a["norm"] for a in asr_words]
    m = len(known_norms)
    n = len(asr_norms)

    # Programacion dinamica global (Needleman-Wunsch asimetrico):
    # - Saltar una palabra ASR extra (coro de fondo, ad-lib) cuesta muy poco (-0.12)
    # - Saltar una palabra de la letra conocida cuesta -0.55
    # - Emparejar palabras iguales suma +3.0 (o +1.8 si <= 2 chars), y parecidas (>=0.60) suma hasta +2.2
    gap_asr = -0.12
    gap_known = -0.55
    dp = [[0.0] * (n + 1) for _ in range(m + 1)]
    bt = [[0] * (n + 1) for _ in range(m + 1)]  # 1=diag, 2=up(skip known), 3=left(skip asr)

    for i in range(1, m + 1):
        dp[i][0] = i * gap_known
        bt[i][0] = 2
    for j in range(1, n + 1):
        dp[0][j] = j * gap_asr
        bt[0][j] = 3

    for i in range(1, m + 1):
        kw = known_norms[i - 1]
        row_dp = dp[i]
        prev_dp = dp[i - 1]
        row_bt = bt[i]
        for j in range(1, n + 1):
            aw = asr_norms[j - 1]
            if kw and kw == aw:
                sub = 3.0 if len(kw) >= 3 else 1.8
            else:
                sim = _word_similarity(kw, aw)
                if sim >= 0.60:
                    sub = 2.4 * sim
                else:
                    sub = -1.2

            v_diag = prev_dp[j - 1] + sub
            v_up = prev_dp[j] + gap_known
            v_left = row_dp[j - 1] + gap_asr

            if v_diag >= v_up and v_diag >= v_left:
                row_dp[j] = v_diag
                row_bt[j] = 1
            elif v_up >= v_left:
                row_dp[j] = v_up
                row_bt[j] = 2
            else:
                row_dp[j] = v_left
                row_bt[j] = 3

    # Backtracking: solo aceptar anclas con coincidencia real (exacta o similitud >= 0.60)
    word_times = [None] * m
    word_sims = [0.0] * m
    i, j = m, n
    matched_exact = 0
    matched_fuzzy = 0
    while i > 0 or j > 0:
        move = bt[i][j]
        if move == 1 and i > 0 and j > 0:
            sim = _word_similarity(known_norms[i - 1], asr_norms[j - 1])
            if sim >= 0.60:
                a = asr_words[j - 1]
                word_times[i - 1] = (a["start"], a["end"])
                word_sims[i - 1] = sim
                if sim >= 0.999:
                    matched_exact += 1
                else:
                    matched_fuzzy += 1
            i -= 1
            j -= 1
        elif move == 2 and i > 0:
            i -= 1
        else:
            j -= 1

    # Filtrar anclas aisladas de palabras muy cortas que generan saltos imposibles respecto a sus vecinos
    anchored_indices = [idx for idx, t in enumerate(word_times) if t is not None]
    for pos, idx in enumerate(anchored_indices):
        if len(known_norms[idx]) <= 3 and word_sims[idx] < 1.0:
            prev_t = word_times[anchored_indices[pos - 1]][1] if pos > 0 else None
            next_t = word_times[anchored_indices[pos + 1]][0] if pos + 1 < len(anchored_indices) else None
            cur_s, cur_e = word_times[idx]
            if prev_t is not None and next_t is not None:
                if (cur_s - prev_t) > 15.0 and (next_t - cur_e) < 1.5:
                    word_times[idx] = None

    log(f"Anclaje letra<->Whisper: {matched_exact} exactas + {matched_fuzzy} parecidas / {m} palabras ({(matched_exact+matched_fuzzy)*100//max(1,m)}%)")

    # Rellenar palabras no ancladas interpolando suavemente entre anclas vecinas
    first_valid = next((idx for idx, t in enumerate(word_times) if t is not None), None)
    if first_valid is None:
        t_start = asr_words[0]["start"]
        t_end = max(t_start + 1.0, asr_words[-1]["end"])
        step = (t_end - t_start) / m
        for idx in range(m):
            word_times[idx] = (t_start + idx * step, t_start + (idx + 1) * step)
    else:
        if first_valid > 0:
            t_end = word_times[first_valid][0]
            t_start = max(asr_words[0]["start"], t_end - first_valid * 0.45)
            t_start = max(0.0, min(t_start, t_end - 0.1))
            step = (t_end - t_start) / first_valid
            for idx in range(first_valid):
                word_times[idx] = (t_start + idx * step, t_start + (idx + 1) * step)

        idx = first_valid
        while idx < m:
            if word_times[idx] is not None:
                idx += 1
                continue
            gap_start = idx
            while idx < m and word_times[idx] is None:
                idx += 1
            gap_end = idx
            cnt = gap_end - gap_start
            t0 = word_times[gap_start - 1][1]
            if gap_end < m:
                t1 = word_times[gap_end][0]
            else:
                t1 = min(total_sec, max(asr_words[-1]["end"], t0 + cnt * 0.45))
            if t1 <= t0 + 0.05:
                t1 = min(total_sec, t0 + cnt * 0.35)
            # Evitar estirar un hueco de pocas palabras sobre un solo instrumental largo
            max_span = max(3.0, cnt * 1.4)
            if (t1 - t0) > max_span and gap_end < m:
                # Repartir cerca del inicio o del final segun si pertencen a la linea previa o siguiente
                prev_li = known_flat[gap_start - 1]["line_idx"]
                first_li = known_flat[gap_start]["line_idx"]
                if first_li == prev_li:
                    t1 = t0 + min(t1 - t0, max_span)
                else:
                    t0 = max(t0, t1 - max_span)
            step = max(0.04, (t1 - t0) / cnt)
            for k in range(cnt):
                word_times[gap_start + k] = (t0 + k * step, t0 + (k + 1) * step)

    # Construir un segmento por cada linea conocida usando el rango [min_start, max_end]
    segments = []
    for li, (st_idx, en_idx) in enumerate(line_word_ranges):
        if st_idx >= en_idx:
            continue
        t0 = word_times[st_idx][0]
        t1 = word_times[en_idx - 1][1]
        if t1 <= t0:
            t1 = t0 + 0.25
        segments.append({
            "start": max(0.0, t0),
            "end": min(total_sec, t1),
            "text": known_lines[li],
            "line_idx": li,
            "fallback_words": [
                {
                    "word": known_flat[k]["word"],
                    "start": word_times[k][0],
                    "end": word_times[k][1],
                }
                for k in range(st_idx, en_idx)
            ],
        })

    # Asegurar que los segmentos no se solapen entre si y anadir margen suave donde haya silencio
    for i in range(len(segments)):
        prev_end = segments[i - 1]["end"] if i > 0 else 0.0
        next_start = segments[i + 1]["start"] if i + 1 < len(segments) else total_sec
        pad_left = min(0.20, max(0.0, (segments[i]["start"] - prev_end) * 0.4))
        pad_right = min(0.20, max(0.0, (next_start - segments[i]["end"]) * 0.4))
        segments[i]["align_start"] = max(prev_end, segments[i]["start"] - pad_left)
        segments[i]["align_end"] = min(next_start, segments[i]["end"] + pad_right)
        if segments[i]["align_end"] <= segments[i]["align_start"] + 0.08:
            segments[i]["align_end"] = min(total_sec, segments[i]["align_start"] + 0.25)

    return segments


def step_transcribe_forced(vocals_path, known_lines, cache_dir, device="cuda", lang="es", whisper_model="large-v3-turbo"):
    """
    Transcribe voces con WhisperX, ancla la letra conocida contra las palabras reales
    detectadas (sin desfase por intros/coros) y ejecuta forced alignment wav2vec2 por linea.
    Retorna lista de frases: cada frase es lista de dicts {word, start_ms, end_ms, space_before}.
    """
    log(f"Transcribiendo con WhisperX + alineacion forzada (idioma={lang}, device={device})...")
    import whisperx

    audio = whisperx.load_audio(vocals_path)
    total_sec = len(audio) / 16000.0
    log(f"Duracion audio vocal: {total_sec:.1f}s")

    model = _load_whisper_model(whisper_model, device, lang)
    if model is None:
        log_error("No se pudo cargar ningun modelo Whisper")
        return None, lang

    transcribe_kw = {"batch_size": 8 if device == "cuda" else 4}
    if lang and lang != "auto":
        transcribe_kw["language"] = lang
    result = model.transcribe(audio, **transcribe_kw)
    detected_lang = result.get("language", lang if lang != "auto" else "es")
    log_ok(f"Whisper detecto {len(result.get('segments', []))} segmentos (idioma: {detected_lang})")
    del model
    gc.collect()
    if device == "cuda":
        torch.cuda.empty_cache()

    align_model, metadata = _load_aligner(detected_lang, device)
    if align_model is None:
        log_error("No se pudo cargar el alineador wav2vec2")
        return None, detected_lang

    # 1) Alinear primero la transcripcion propia de Whisper para obtener timestamps precisos por palabra
    asr_words = []
    raw_segs = result.get("segments", [])
    if raw_segs:
        try:
            asr_aligned = whisperx.align(raw_segs, align_model, metadata, audio, device, return_char_alignments=False)
            asr_words = _extract_asr_words(asr_aligned)
        except Exception as e:
            log(f"Aviso: fallo alineacion preliminar ASR ({e}), usando segmentos crudos")
            asr_words = _extract_asr_words(result)

    # 2) Anclar cada linea de la letra conocida a las palabras ASR reales
    anchored_segs = _anchor_known_lines_to_asr(known_lines, asr_words, total_sec)
    if not anchored_segs:
        log_error("No se pudieron construir segmentos de letra")
        return None, detected_lang

    # 3) Ejecutar forced alignment wav2vec2 con la letra exacta del usuario en sus ventanas ancladas
    align_input = [
        {"start": s["align_start"], "end": s["align_end"], "text": s["text"]}
        for s in anchored_segs
    ]
    log(f"Refinando timestamps palabra por palabra ({len(align_input)} frases)...")
    try:
        result_aligned = whisperx.align(align_input, align_model, metadata, audio, device, return_char_alignments=False)
    except Exception as e:
        log(f"Aviso: wav2vec2 align fallo ({e}), usando timestamps anclados")
        result_aligned = {"segments": []}

    del align_model
    gc.collect()
    if device == "cuda":
        torch.cuda.empty_cache()

    aligned_segs = result_aligned.get("segments", [])
    phrases = []

    for idx, src in enumerate(anchored_segs):
        expected_words = [w for w in src["text"].split() if w.strip()]
        if not expected_words:
            continue

        a_words = aligned_segs[idx].get("words", []) if idx < len(aligned_segs) else []
        fb_words = src["fallback_words"]
        phrase = []

        # Usar los timestamps de wav2vec2 cuando existan y sean consistentes; si colapsaron, usar fallback anclado
        valid_a = 0
        degenerate_a = 0
        for wi in range(min(len(expected_words), len(a_words))):
            cand = a_words[wi]
            if "start" in cand and "end" in cand and cand["start"] is not None and cand["end"] is not None:
                valid_a += 1
                if (float(cand["end"]) - float(cand["start"])) < 0.055:
                    degenerate_a += 1
        use_wav2vec = (valid_a > 0) and not (len(expected_words) >= 3 and degenerate_a >= len(expected_words) * 0.45)

        # Si el propio fallback quedo absurdamente comprimido pero la ventana align_start..align_end tiene espacio,
        # repartir suavemente sobre la ventana real de la frase
        fb_span = (fb_words[-1]["end"] - fb_words[0]["start"]) if fb_words else 0.0
        win_span = src["align_end"] - src["align_start"]
        fb_compressed = (len(expected_words) >= 3 and fb_span < len(expected_words) * 0.11 and win_span > fb_span * 1.5)

        for wi, exp_w in enumerate(expected_words):
            w_start = None
            w_end = None
            if use_wav2vec and wi < len(a_words):
                cand = a_words[wi]
                if "start" in cand and "end" in cand and cand["start"] is not None and cand["end"] is not None:
                    w_start = float(cand["start"])
                    w_end = float(cand["end"])

            if w_start is None or w_end is None:
                if (not fb_compressed) and wi < len(fb_words):
                    w_start = fb_words[wi]["start"]
                    w_end = fb_words[wi]["end"]
                else:
                    t0 = src["align_start"] if fb_compressed else src["start"]
                    t1 = src["align_end"] if fb_compressed else src["end"]
                    step = max(0.08, (t1 - t0) / len(expected_words))
                    w_start = t0 + wi * step
                    w_end = t0 + (wi + 1) * step

            if w_end <= w_start:
                w_end = w_start + 0.08

            phrase.append({
                "word": exp_w,
                "start_ms": w_start * 1000.0,
                "end_ms": w_end * 1000.0,
                "space_before": wi > 0,
            })

        # Garantizar monotonicidad dentro de la frase
        for wi in range(1, len(phrase)):
            if phrase[wi]["start_ms"] < phrase[wi - 1]["end_ms"]:
                mid = (phrase[wi - 1]["end_ms"] + phrase[wi]["start_ms"]) / 2.0
                phrase[wi - 1]["end_ms"] = max(phrase[wi - 1]["start_ms"] + 30.0, mid)
                phrase[wi]["start_ms"] = phrase[wi - 1]["end_ms"]
                if phrase[wi]["end_ms"] <= phrase[wi]["start_ms"]:
                    phrase[wi]["end_ms"] = phrase[wi]["start_ms"] + 60.0

        phrases.append(phrase)

    # Garantizar monotonicidad entre frases consecutivas
    for pi in range(1, len(phrases)):
        prev_last = phrases[pi - 1][-1]
        curr_first = phrases[pi][0]
        if curr_first["start_ms"] < prev_last["end_ms"]:
            prev_last["end_ms"] = max(prev_last["start_ms"] + 30.0, curr_first["start_ms"] - 20.0)
            if curr_first["start_ms"] < prev_last["end_ms"]:
                curr_first["start_ms"] = prev_last["end_ms"] + 20.0
                if curr_first["end_ms"] <= curr_first["start_ms"]:
                    curr_first["end_ms"] = curr_first["start_ms"] + 60.0

    total_words = sum(len(p) for p in phrases)
    log_ok(f"{total_words} palabras alineadas en {len(phrases)} frases (idioma final: {detected_lang})")
    return phrases, detected_lang


# ═══════════════════════════════════════════════════════════════════════
# PASO 5: Detectar pitch real por nota (SwiftF0 si existe, o librosa.pyin)
# ═══════════════════════════════════════════════════════════════════════
def _compute_f0_track(vocals_path):
    """Retorna (times_sec_np, freqs_hz_np, probs_np) con el contorno F0 de la voz."""
    # 1) Intentar SwiftF0 si esta instalado
    try:
        from modules.Pitcher.pitcher import get_pitch_with_file
        pitched = get_pitch_with_file(vocals_path)
        times = np.asarray(pitched.times, dtype=np.float64)
        freqs = np.asarray(pitched.frequencies, dtype=np.float64)
        confs = np.asarray(pitched.confidence, dtype=np.float64)
        log_ok(f"Pitch detectado con SwiftF0 ({len(times)} frames)")
        return times, freqs, confs
    except Exception:
        pass

    # 2) Fallback robusto: librosa.pyin (incluido en el venv)
    log("Detectando contorno vocal F0 con librosa.pyin (C2-C6)...")
    import librosa

    sr = 16000
    hop_length = 512  # ~32 ms por frame
    y, _ = librosa.load(vocals_path, sr=sr, mono=True)
    f0, voiced_flag, voiced_prob = librosa.pyin(
        y,
        fmin=librosa.note_to_hz("C2"),
        fmax=librosa.note_to_hz("C6"),
        sr=sr,
        frame_length=2048,
        hop_length=hop_length,
        fill_na=np.nan,
    )
    times = librosa.times_like(f0, sr=sr, hop_length=hop_length)
    freqs = np.nan_to_num(f0, nan=0.0)
    probs = np.nan_to_num(voiced_prob, nan=0.0)
    voiced_cnt = int(np.sum(freqs > 0))
    log_ok(f"librosa.pyin completo: {voiced_cnt}/{len(times)} frames con voz afinada")
    return times, freqs, probs


def _smooth_octave_jumps(phrase):
    """Corrige saltos aislados de octava (+12/-12 semitonos) de una sola nota."""
    if len(phrase) < 3:
        return
    for i in range(1, len(phrase) - 1):
        p_prev = phrase[i - 1].get("pitch")
        p_curr = phrase[i].get("pitch")
        p_next = phrase[i + 1].get("pitch")
        if p_prev is None or p_curr is None or p_next is None:
            continue
        if abs(p_prev - p_next) <= 5:
            mid = (p_prev + p_next) / 2.0
            diff = p_curr - mid
            if 10 <= diff <= 14:
                phrase[i]["pitch"] = p_curr - 12
            elif -14 <= diff <= -10:
                phrase[i]["pitch"] = p_curr + 12


def step_detect_pitch(vocals_path, phrases):
    try:
        times, freqs, probs = _compute_f0_track(vocals_path)
    except Exception as e:
        log_error(f"Fallo deteccion de pitch: {e}")
        for phrase in phrases:
            for note in phrase:
                note["pitch"] = 0
        return phrases

    total_notes = 0
    detected_notes = 0
    all_valid_pitches = []

    for phrase in phrases:
        for note in phrase:
            total_notes += 1
            t0 = note["start_ms"] / 1000.0
            t1 = note["end_ms"] / 1000.0
            dur = max(0.03, t1 - t0)
            # Recortar 10% en extremos si la nota es suficientemente larga (evita consonantes)
            trim = dur * 0.10 if dur >= 0.14 else 0.0
            a, b = t0 + trim, t1 - trim

            i0 = int(np.searchsorted(times, a, side="left"))
            i1 = int(np.searchsorted(times, b, side="right"))

            # Ampliar ventana un frame si la silaba es muy corta
            if i1 <= i0:
                mid = (t0 + t1) / 2.0
                c = int(np.searchsorted(times, mid))
                i0 = max(0, c - 1)
                i1 = min(len(times), c + 2)

            seg_f = freqs[i0:i1]
            seg_p = probs[i0:i1]

            # Preferir frames de buena confianza; si no hay, bajar umbral
            mask = (seg_f > 0) & (seg_p >= 0.35)
            if not np.any(mask):
                mask = (seg_f > 0) & (seg_p >= 0.15)
            if not np.any(mask):
                mask = seg_f > 0

            if np.any(mask):
                med_hz = float(np.median(seg_f[mask]))
                pitch = freq_to_ultrastar_pitch(med_hz)
                note["pitch"] = pitch
                if pitch is not None:
                    detected_notes += 1
                    all_valid_pitches.append(pitch)
            else:
                note["pitch"] = None

        # Suavizar saltos de octava aislados
        _smooth_octave_jumps(phrase)

        # Rellenar silabas sin F0 (p.ej. consonantes rapidas) desde vecinas de la misma frase
        for idx, note in enumerate(phrase):
            if note["pitch"] is None:
                # Buscar vecina mas cercana con pitch valido
                best = None
                for dist in range(1, len(phrase)):
                    if idx - dist >= 0 and phrase[idx - dist]["pitch"] is not None:
                        best = phrase[idx - dist]["pitch"]
                        break
                    if idx + dist < len(phrase) and phrase[idx + dist]["pitch"] is not None:
                        best = phrase[idx + dist]["pitch"]
                        break
                note["pitch"] = best

    global_fallback = int(round(float(np.median(all_valid_pitches)))) if all_valid_pitches else 12
    for phrase in phrases:
        for note in phrase:
            if note["pitch"] is None:
                note["pitch"] = global_fallback

    if all_valid_pitches:
        log_ok(
            f"Pitch detectado en {detected_notes}/{total_notes} notas "
            f"(rango UltraStar: {min(all_valid_pitches)}..{max(all_valid_pitches)}, mediana: {global_fallback})"
        )
    else:
        log("No se detectaron frames vocales con tono; se uso pitch por defecto")
    return phrases


# ═══════════════════════════════════════════════════════════════════════
# PASO 6: Generar TXT UltraStar valido (v1.1.0)
# ═══════════════════════════════════════════════════════════════════════
def step_generate_txt(
    phrases, artist, title, bpm, gap_ms, source_url, output_path, base_name,
    lang="es", has_video=True, has_cover=True, has_vocals=False, has_inst=False,
    mp3_name=None
):
    log(f"Generando TXT UltraStar: {output_path}")
    bpm_str = f"{bpm:.2f}".rstrip("0").rstrip(".")
    lang_label = LANG_NAMES.get(lang, "Español")
    mp3_file = mp3_name or f"{base_name}.mp3"

    # Convertir todas las notas a beats asegurando monotonicidad estricta y sin solapamientos
    beat_phrases = []
    last_end_beat = -1
    for phrase in phrases:
        if not phrase:
            continue
        bp = []
        for idx, note in enumerate(phrase):
            sb = ms_to_beat(note["start_ms"], bpm, gap_ms)
            eb = ms_to_beat(note["end_ms"], bpm, gap_ms)
            if sb < last_end_beat:
                sb = last_end_beat
            dur = max(1, eb - sb)
            eb = sb + dur
            last_end_beat = eb
            word_text = note["word"].strip()
            if not word_text:
                continue
            # En UltraStar: espacio delante de cada nueva palabra tras la primera de la frase
            # (silabas internas de la misma palabra NO llevan espacio)
            if idx == 0:
                us_text = word_text
            else:
                us_text = (" " + word_text) if note.get("space_before", True) else word_text
            bp.append((sb, dur, int(note.get("pitch", 0)), us_text))
        if bp:
            beat_phrases.append(bp)

    with open(output_path, "w", encoding="utf-8", newline="\n") as f:
        f.write("#VERSION:1.1.0\n")
        f.write(f"#TITLE:{title}\n")
        f.write(f"#ARTIST:{artist}\n")
        f.write(f"#LANGUAGE:{lang_label}\n")
        f.write("#GENRE:Karaoke\n")
        f.write("#CREATOR:UltraStage Song Creator v1.0.0\n")
        f.write(f"#MP3:{mp3_file}\n")
        if has_cover:
            f.write(f"#COVER:{base_name}.jpg\n")
        if has_video:
            f.write(f"#VIDEO:{base_name}.mp4\n")
        if has_inst:
            f.write("#INSTRUMENTAL:instrumental_voiceoff.mp3\n")
        if has_vocals:
            f.write("#VOCALS:vocals_voiceoff.mp3\n")
        f.write(f"#BPM:{bpm_str}\n")
        f.write(f"#GAP:{int(round(gap_ms))}\n")
        f.write("#VIDEOGAP:0\n")
        if source_url:
            f.write(f"#SOURCE:{source_url}\n")

        for pi, bp in enumerate(beat_phrases):
            for sb, dur, pitch, us_text in bp:
                f.write(f": {sb} {dur} {pitch} {us_text}\n")
            if pi < len(beat_phrases) - 1:
                cur_end = bp[-1][0] + bp[-1][1]
                nxt_start = beat_phrases[pi + 1][0][0]
                # Colocar el corte '-' entre el fin de esta frase y el inicio de la siguiente
                if nxt_start > cur_end + 1:
                    break_beat = cur_end + 1
                else:
                    break_beat = cur_end
                f.write(f"- {break_beat}\n")

        f.write("E\n")

    if os.path.exists(output_path):
        total_notes = sum(len(bp) for bp in beat_phrases)
        log_ok(f"TXT creado: {output_path} ({total_notes} notas, {len(beat_phrases)} frases)")
        return True
    return False


# ═══════════════════════════════════════════════════════════════════════
# Exportacion de medios canonicos UltraStar
# ═══════════════════════════════════════════════════════════════════════
def _export_mp3(src, dst):
    if not FFMPEG_BIN.exists() or not src or not os.path.exists(src):
        return False
    res = subprocess.run([
        str(FFMPEG_BIN), "-y", "-i", src,
        "-vn", "-codec:a", "libmp3lame", "-b:a", "192k", dst
    ], capture_output=True, timeout=180)
    return res.returncode == 0 and os.path.exists(dst)


def _export_cover(video_path, cover_path):
    if not FFMPEG_BIN.exists() or not video_path or not os.path.exists(video_path):
        return False
    if os.path.exists(cover_path):
        return True
    for ts in ["00:00:10", "00:00:02", "00:00:00"]:
        res = subprocess.run([
            str(FFMPEG_BIN), "-y", "-ss", ts, "-i", video_path,
            "-frames:v", "1", "-q:v", "2", cover_path
        ], capture_output=True, timeout=60)
        if res.returncode == 0 and os.path.exists(cover_path) and os.path.getsize(cover_path) > 1000:
            return True
    return False


def _is_video_file(path):
    return os.path.splitext(path)[1].lower() in (".mp4", ".avi", ".mkv", ".webm", ".mov")


# ═══════════════════════════════════════════════════════════════════════
# Metadatos
# ═══════════════════════════════════════════════════════════════════════
def save_meta(song_dir, artist, title, url, audio, lyrics_path, lyrics_text, bpm, gap, lang="es", mode="syllables"):
    meta = {
        "artist": artist,
        "title": title,
        "url": url or "",
        "audio": audio or "",
        "lyrics_file": lyrics_path or "",
        "lyrics_text": lyrics_text or "",
        "bpm": bpm,
        "gap": gap,
        "language": lang,
        "mode": mode,
    }
    meta_path = os.path.join(song_dir, "meta.json")
    with open(meta_path, "w", encoding="utf-8") as f:
        json.dump(meta, f, indent=2, ensure_ascii=False)
    log_ok(f"Metadatos guardados: {meta_path}")


def load_meta(song_dir):
    meta_path = os.path.join(song_dir, "meta.json")
    if not os.path.exists(meta_path):
        log_error(f"No se encontro meta.json en {song_dir}")
        return None
    with open(meta_path, "r", encoding="utf-8") as f:
        meta = json.load(f)
    log_ok(f"Metadatos cargados: {meta_path}")
    return meta


# ═══════════════════════════════════════════════════════════════════════
# FUNCION PRINCIPAL
# ═══════════════════════════════════════════════════════════════════════
def main():
    parser = argparse.ArgumentParser(description="Pipeline YouTube/Local -> UltraStar TXT con IA")
    parser.add_argument("--url", help="URL de YouTube")
    parser.add_argument("--audio", help="Archivo de audio/video local (alternativa a --url)")
    parser.add_argument("--lyrics", help="Archivo de letra (.txt, una linea por frase)")
    parser.add_argument("--lyrics-text", help="Letra en linea (separada por |)")
    parser.add_argument("--artist", help="Nombre del artista")
    parser.add_argument("--title", help="Titulo de la cancion")
    parser.add_argument("--output", required=True, help="Carpeta de salida")
    parser.add_argument("--bpm", type=float, default=0, help="BPM (0=auto-detect)")
    parser.add_argument("--gap", type=int, default=-1, help="GAP en ms (-1=auto desde primera nota)")
    parser.add_argument("--device", default=DEFAULT_DEVICE, help="Dispositivo (cuda/cpu)")
    parser.add_argument("--language", default="auto", help="Idioma (auto, es, en, pt, fr, it, de)")
    parser.add_argument("--whisper-model", default="large-v3-turbo", help="Modelo Whisper")
    parser.add_argument("--mode", choices=["syllables", "words"], default="syllables",
                        help="Generar notas por silabas (estandar UltraStar) o por palabras")
    parser.add_argument("--from-dir", help="Recargar cancion existente desde meta.json")

    args = parser.parse_args()
    device = auto_device(args.device)
    log(f"Dispositivo: {device} | Idioma: {args.language} | Modo notas: {args.mode}")

    if args.from_dir:
        meta = load_meta(args.from_dir)
        if meta is None:
            sys.exit(1)
        args.artist = args.artist or meta.get("artist", "")
        args.title = args.title or meta.get("title", "")
        args.url = args.url or meta.get("url", "")
        args.audio = args.audio or meta.get("audio", "")
        if not args.lyrics and not args.lyrics_text:
            if meta.get("lyrics_file"):
                args.lyrics = meta["lyrics_file"]
            elif meta.get("lyrics_text"):
                args.lyrics_text = meta["lyrics_text"]
        if args.bpm == 0 and meta.get("bpm", 0) > 0:
            args.bpm = meta["bpm"]
        if args.gap < 0 and meta.get("gap", -1) >= 0:
            args.gap = meta["gap"]
        args.language = args.language or meta.get("language", "es")
        log(f"Modo recarga: {args.artist} - {args.title}")

    if not args.artist or not args.title:
        log_error("Debes proporcionar --artist y --title")
        sys.exit(1)
    if not args.url and not args.audio:
        log_error("Debes proporcionar --url o --audio")
        sys.exit(1)
    if not args.lyrics and not args.lyrics_text:
        log_error("Debes proporcionar --lyrics o --lyrics-text")
        sys.exit(1)

    # Leer y limpiar letra (eliminar etiquetas tipo [Coro], [Verso 1])
    if args.lyrics:
        with open(args.lyrics, "r", encoding="utf-8") as f:
            raw_lines = f.read().splitlines()
    else:
        raw_lines = args.lyrics_text.split("|")

    known_lines = []
    for raw in raw_lines:
        clean = re.sub(r"\[[^\]]*\]", " ", raw)
        clean = re.sub(r"\s+", " ", clean).strip()
        if clean:
            known_lines.append(clean)

    if not known_lines:
        log_error("La letra esta vacia")
        sys.exit(1)

    args.language = resolve_song_language(args.language, known_lines)
    log(f"Artista: {args.artist} | Titulo: {args.title} | Frases: {len(known_lines)} | Idioma efectivo: {args.language}")

    output_dir = os.path.abspath(args.output)
    safe_name = re.sub(r'[<>:"/\\|?*]', "-", f"{args.artist} - {args.title}")
    safe_name = re.sub(r"\s+", " ", safe_name).strip()
    song_dir = os.path.join(output_dir, safe_name)
    os.makedirs(song_dir, exist_ok=True)

    cache_dir = os.path.join(song_dir, ".cache")
    os.makedirs(cache_dir, exist_ok=True)

    save_meta(song_dir, args.artist, args.title, args.url, args.audio,
              args.lyrics, args.lyrics_text, args.bpm, args.gap, args.language, args.mode)

    # ── PASO 1: Obtener audio/video ─────────────────────────────────
    media_source = None
    cached_mp4 = os.path.join(cache_dir, "video_original.mp4")
    canonical_mp4 = os.path.join(song_dir, f"{safe_name}.mp4")

    if args.audio and os.path.exists(args.audio):
        media_source = os.path.abspath(args.audio)
        log_ok(f"Usando archivo local: {media_source}")
    elif os.path.exists(canonical_mp4):
        media_source = canonical_mp4
        log_ok(f"Usando video existente: {media_source}")
    elif os.path.exists(cached_mp4):
        media_source = cached_mp4
        log_ok(f"Usando video en cache: {media_source}")
    elif args.url:
        media_source = step_download_youtube(args.url, cache_dir)

    if not media_source or not os.path.exists(media_source):
        log_error("No se pudo obtener el audio/video")
        sys.exit(1)

    # Preparar WAV 44.1kHz stereo para Demucs
    if media_source.lower().endswith(".wav"):
        wav_for_demucs = media_source
    else:
        cached_wav = os.path.join(cache_dir, "for_demucs.wav")
        if os.path.exists(cached_wav):
            wav_for_demucs = cached_wav
            log_ok(f"WAV ya existe en cache: {wav_for_demucs}")
        else:
            wav_for_demucs = step_convert_to_wav(media_source, cache_dir, sr=44100, ac=2, name="for_demucs")
            if not wav_for_demucs:
                wav_for_demucs = media_source

    # ── PASO 2: Separar voces con Demucs ────────────────────────────
    base_wav = os.path.splitext(os.path.basename(wav_for_demucs))[0]
    sep_dir = os.path.join(cache_dir, "separated", DEMUCS_MODEL, base_wav)
    cached_vocals = os.path.join(sep_dir, "vocals.wav")
    cached_inst = os.path.join(sep_dir, "no_vocals.wav")
    if os.path.exists(cached_vocals):
        vocals_path = cached_vocals
        inst_path = cached_inst if os.path.exists(cached_inst) else None
        log_ok(f"Voces ya separadas en cache: {vocals_path}")
    else:
        vocals_path, inst_path = step_separate_vocals(wav_for_demucs, cache_dir, device)

    # ── PASO 3: Detectar BPM (escalado a resolucion UltraStar) ──────
    bpm = args.bpm if args.bpm > 0 else step_detect_bpm(wav_for_demucs)

    # ── PASO 4: Transcripcion y alineacion forzada ──────────────────
    phrases, effective_lang = step_transcribe_forced(
        vocals_path, known_lines, cache_dir,
        device=device, lang=args.language, whisper_model=args.whisper_model
    )
    if not phrases:
        log_error("Fallo en la transcripcion/alineacion")
        sys.exit(1)
    if effective_lang and effective_lang != "auto":
        args.language = effective_lang

    # ── PASO 4b: Silabeo opcional ───────────────────────────────────
    if args.mode == "syllables":
        log(f"Separando en silabas ({args.language})...")
        phrases = expand_words_to_syllables(phrases, lang=args.language)
        log_ok(f"Total silabas generadas: {sum(len(p) for p in phrases)}")

    # ── PASO 5: Detectar pitch real por nota/silaba ─────────────────
    phrases = step_detect_pitch(vocals_path, phrases)

    # Calcular GAP automatico (inicio de la primera nota -> beat 0)
    first_note_ms = phrases[0][0]["start_ms"]
    gap_ms = args.gap if args.gap >= 0 else max(0, int(round(first_note_ms)))
    log(f"BPM final: {bpm:.2f} | GAP final: {gap_ms} ms")

    # ── PASO 6: Exportar medios canonicos UltraStar ─────────────────
    has_video = False
    has_cover = False
    has_vocals = False
    has_inst = False

    if _is_video_file(media_source):
        if os.path.abspath(media_source) != os.path.abspath(canonical_mp4):
            if media_source.lower().endswith(".mp4"):
                shutil.copy2(media_source, canonical_mp4)
                log_ok(f"Video copiado: {canonical_mp4}")
            elif FFMPEG_BIN.exists():
                subprocess.run([
                    str(FFMPEG_BIN), "-y", "-i", media_source,
                    "-c:v", "copy", "-c:a", "aac", canonical_mp4
                ], capture_output=True, timeout=180)
        has_video = os.path.exists(canonical_mp4)
        if has_video:
            cover_path = os.path.join(song_dir, f"{safe_name}.jpg")
            has_cover = _export_cover(canonical_mp4, cover_path)
            if has_cover:
                log_ok(f"Caratula creada: {cover_path}")

    canonical_mp3 = os.path.join(song_dir, f"{safe_name}.mp3")
    if not os.path.exists(canonical_mp3):
        if media_source.lower().endswith(".mp3"):
            shutil.copy2(media_source, canonical_mp3)
        else:
            _export_mp3(media_source, canonical_mp3)
    if os.path.exists(canonical_mp3):
        log_ok(f"Audio principal MP3: {canonical_mp3}")

    mp3_vocals = os.path.join(song_dir, "vocals_voiceoff.mp3")
    mp3_inst = os.path.join(song_dir, "instrumental_voiceoff.mp3")
    if vocals_path and os.path.exists(vocals_path):
        has_vocals = _export_mp3(vocals_path, mp3_vocals)
        if has_vocals:
            log_ok(f"Pista vocal: {mp3_vocals}")
    if inst_path and os.path.exists(inst_path):
        has_inst = _export_mp3(inst_path, mp3_inst)
        if has_inst:
            log_ok(f"Pista instrumental: {mp3_inst}")

    mp3_tag = f"{safe_name}.mp3" if os.path.exists(canonical_mp3) else (
        "instrumental_voiceoff.mp3" if has_inst else f"{safe_name}.mp3"
    )

    # ── PASO 7: Generar TXT UltraStar ───────────────────────────────
    txt_path = os.path.join(song_dir, f"{safe_name}.txt")
    success = step_generate_txt(
        phrases, args.artist, args.title, bpm, gap_ms, args.url or "",
        txt_path, safe_name,
        lang=args.language, has_video=has_video, has_cover=has_cover,
        has_vocals=has_vocals, has_inst=has_inst, mp3_name=mp3_tag
    )
    if not success:
        log_error("No se pudo generar el TXT")
        sys.exit(1)

    save_meta(song_dir, args.artist, args.title, args.url, args.audio,
              args.lyrics, args.lyrics_text, bpm, gap_ms, args.language, args.mode)

    log(f"Cancion lista en: {song_dir}")
    print(f"OK:{txt_path}", flush=True)


if __name__ == "__main__":
    main()

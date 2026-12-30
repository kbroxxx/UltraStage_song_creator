using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

public static class UltraStarUtils
{
    public static string SafeName(string value)
    {
        if (value == null) return "";
        foreach (var c in Path.GetInvalidFileNameChars())
            value = value.Replace(c, '-');
        return Regex.Replace(value.Trim(), "\\s+", " ");
    }

    public static string CleanYouTubeUrl(string url)
    {
        if (string.IsNullOrEmpty(url)) return "";
        url = url.Replace("\"", "").Trim();
        var marker = "watch?v=";
        var index = url.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (index >= 0)
        {
            var idStart = index + marker.Length;
            var idEnd = url.IndexOf('&', idStart);
            if (idEnd > idStart)
                return "https://www.youtube.com/watch?v=" + url.Substring(idStart, idEnd - idStart);
        }
        return url;
    }

    public static int MsToBeat(int ms, double bpm, int gap)
    {
        return Math.Max(0, (int)Math.Round((ms - gap) * bpm * 4.0 / 60000.0));
    }

    public static double ParseDouble(string value, double fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        value = value.Trim().Replace(',', '.');
        double parsed;
        if (Double.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out parsed))
            return parsed;
        return fallback;
    }

    public static int ParseSrtTime(string value)
    {
        var parts = value.Replace(',', ':').Split(':');
        if (parts.Length < 4) return 0;
        return int.Parse(parts[0]) * 3600000 + int.Parse(parts[1]) * 60000 + int.Parse(parts[2]) * 1000 + int.Parse(parts[3]);
    }

    public static int NoteClassIndex(int pitch)
    {
        return ((pitch % 12) + 12) % 12;
    }

    public static string PitchToNoteName(int ultrastarPitch)
    {
        string[] notes = { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };
        // En UltraStar: 0 = C3 (MIDI 48), 12 = C4 (MIDI 60)
        int midi = ultrastarPitch + 48;
        int idx = ((midi % 12) + 12) % 12;
        int octave = (int)Math.Floor(midi / 12.0) - 1;
        return notes[idx] + octave;
    }

    public static string NormalizeSearchText(string value)
    {
        value = (value ?? "").ToLowerInvariant();
        value = Regex.Replace(value, "[^a-z0-9áéíóúüñ]+", " ");
        return Regex.Replace(value, "\\s+", " ").Trim();
    }

    public static string[] GetCleanedLyricLines(string lyricsText)
    {
        var rawLines = (lyricsText ?? "").Replace("\r\n", "\n").Split('\n');
        var result = new List<string>();
        foreach (var raw in rawLines)
        {
            var line = Regex.Replace(raw, "\\[[^\\]]*\\]", " ");
            line = Regex.Replace(line, "\\s+", " ").Trim();
            if (line.Length > 0) result.Add(line);
        }
        return result.ToArray();
    }

    public static string[] NormalizeWords(string text)
    {
        text = (text ?? "").ToLowerInvariant();
        text = text.Replace("\u00e1", "a").Replace("\u00e9", "e").Replace("\u00ed", "i").Replace("\u00f3", "o").Replace("\u00fa", "u").Replace("\u00f1", "n");
        text = Regex.Replace(text, "[^a-z0-9 ]", " ");
        text = Regex.Replace(text, "\\s+", " ").Trim();
        if (text.Length == 0) return new string[0];
        return text.Split(' ');
    }

    public static double TextSimilarity(string a, string b)
    {
        var aw = NormalizeWords(a);
        var bw = NormalizeWords(b);
        if (aw.Length == 0 || bw.Length == 0) return 0;
        var hits = 0;
        for (int i = 0; i < aw.Length; i++)
            for (int j = 0; j < bw.Length; j++)
                if (aw[i] == bw[j] || (aw[i].Length > 3 && bw[j].Length > 3 && (aw[i].StartsWith(bw[j]) || bw[j].StartsWith(aw[i]))))
                { hits++; break; }
        return hits / (double)Math.Max(aw.Length, bw.Length);
    }

    public static bool IsNoteLine(string line)
    {
        if (string.IsNullOrEmpty(line)) return false;
        char c = line[0];
        return c == ':' || c == '*' || c == 'F' || c == 'R' || c == 'G';
    }

    /// <summary>
    /// Lee un archivo de texto detectando automáticamente UTF-8 (con o sin BOM) o ANSI/Windows-1252.
    /// Evita romper tildes y eñes en canciones UltraStar clásicas guardadas en Latin-1/Windows-1252.
    /// </summary>
    public static string ReadAllTextSmart(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        try
        {
            var strictUtf8 = new UTF8Encoding(false, true);
            return strictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            try { return Encoding.GetEncoding(1252).GetString(bytes); }
            catch { return Encoding.Default.GetString(bytes); }
        }
    }

    public static string[] ReadAllLinesSmart(string path)
    {
        var text = ReadAllTextSmart(path);
        if (text.Length == 0) return new string[0];
        var list = new List<string>();
        using (var sr = new StringReader(text))
        {
            string line;
            while ((line = sr.ReadLine()) != null) list.Add(line);
        }
        return list.ToArray();
    }

    /// <summary>
    /// Busca archivos TXT UltraStar válidos dentro de una carpeta, ordenados por relevancia.
    /// Ignora borradores internos (_lyrics_temp.txt), copias .bak y archivos readme/license.
    /// </summary>
    public static string[] FindUltraStarTxtsInFolder(string folder)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            return new string[0];

        string folderName = Path.GetFileName(folder.TrimEnd('\\', '/')) ?? "";
        var candidates = new List<KeyValuePair<int, string>>();
        string[] files;
        try { files = Directory.GetFiles(folder, "*.txt"); }
        catch { return new string[0]; }

        foreach (var file in files)
        {
            string name = Path.GetFileName(file);
            if (name.Equals("_lyrics_temp.txt", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.Equals("readme.txt", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.Equals("license.txt", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.Equals("credits.txt", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.Equals("notes.txt", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)) continue;

            int score = ScoreUltraStarTxt(file, folderName);
            if (score > 0)
                candidates.Add(new KeyValuePair<int, string>(score, file));
        }

        candidates.Sort(delegate(KeyValuePair<int, string> a, KeyValuePair<int, string> b)
        {
            int cmp = b.Key.CompareTo(a.Key);
            if (cmp != 0) return cmp;
            return StringComparer.OrdinalIgnoreCase.Compare(Path.GetFileName(a.Value), Path.GetFileName(b.Value));
        });

        var result = new string[candidates.Count];
        for (int i = 0; i < candidates.Count; i++) result[i] = candidates[i].Value;
        return result;
    }

    private static int ScoreUltraStarTxt(string path, string folderName)
    {
        try
        {
            var lines = ReadAllLinesSmart(path);
            bool hasTitle = false, hasArtist = false, hasBpm = false, hasAudio = false, hasEnd = false;
            int noteCount = 0;
            for (int i = 0; i < lines.Length && i < 600; i++)
            {
                var line = lines[i].Trim();
                if (line.Length == 0) continue;
                if (line[0] == '#')
                {
                    if (line.StartsWith("#TITLE:", StringComparison.OrdinalIgnoreCase)) hasTitle = true;
                    else if (line.StartsWith("#ARTIST:", StringComparison.OrdinalIgnoreCase)) hasArtist = true;
                    else if (line.StartsWith("#BPM:", StringComparison.OrdinalIgnoreCase)) hasBpm = true;
                    else if (line.StartsWith("#MP3:", StringComparison.OrdinalIgnoreCase)
                        || line.StartsWith("#AUDIO:", StringComparison.OrdinalIgnoreCase)) hasAudio = true;
                }
                else if (IsNoteLine(line))
                {
                    noteCount++;
                }
                else if (line.Equals("E", StringComparison.OrdinalIgnoreCase))
                {
                    hasEnd = true;
                }
            }
            if (!hasTitle && !hasBpm && noteCount == 0) return 0;

            int score = 0;
            if (hasTitle) score += 20;
            if (hasArtist) score += 15;
            if (hasBpm) score += 20;
            if (hasAudio) score += 10;
            if (hasEnd) score += 5;
            if (noteCount > 0) score += 40 + Math.Min(30, noteCount);

            string baseNoExt = Path.GetFileNameWithoutExtension(path) ?? "";
            if (folderName.Length > 0 && baseNoExt.Equals(folderName, StringComparison.OrdinalIgnoreCase))
                score += 25;
            if (baseNoExt.IndexOf("duet", StringComparison.OrdinalIgnoreCase) >= 0)
                score -= 5;
            return score;
        }
        catch { return 0; }
    }

    public static string FindFileInFolderSmart(string folder, string preferredName)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder) || string.IsNullOrWhiteSpace(preferredName))
            return "";
        string clean = preferredName.Trim().Trim('"');
        string direct = Path.Combine(folder, clean);
        if (File.Exists(direct)) return direct;

        string justName = Path.GetFileName(clean);
        if (!string.IsNullOrEmpty(justName))
        {
            string byName = Path.Combine(folder, justName);
            if (File.Exists(byName)) return byName;
            try
            {
                foreach (var f in Directory.GetFiles(folder))
                    if (Path.GetFileName(f).Equals(justName, StringComparison.OrdinalIgnoreCase))
                        return f;
            }
            catch { }
        }
        return "";
    }
}

public class WhisperSegment
{
    public int StartMs;
    public int EndMs;
    public string Text;
    public WhisperSegment(int startMs, int endMs, string text)
    {
        StartMs = startMs; EndMs = endMs; Text = text;
    }
}

public class UltraNote
{
    public string Type = ":";
    public int Start;
    public int Duration = 1;
    public string Pitch = "0";
}

public class PhrasePeek
{
    public int StartBeat = -1;
    public string Text = "";
}

public static class UltraStarTxtBuilder
{
    public static string[] SplitLyricLineForKaraoke(string line)
    {
        var parts = new List<string>();
        var natural = Regex.Split(line, "(?<=[,;:!?])\\s+");
        foreach (var item in natural)
        {
            var clean = item.Trim();
            if (clean.Length == 0) continue;
            var words = clean.Split(' ');
            if (words.Length <= 7)
            {
                parts.Add(clean);
                continue;
            }
            var current = new StringBuilder();
            var count = 0;
            foreach (var word in words)
            {
                if (count >= 6)
                {
                    parts.Add(current.ToString().Trim());
                    current.Length = 0;
                    count = 0;
                }
                current.Append(word).Append(" ");
                count++;
            }
            if (current.Length > 0) parts.Add(current.ToString().Trim());
        }
        return parts.ToArray();
    }
}

public class UltraStarValidationReport
{
    public int TotalNotes;
    public int TotalPhrases;
    public int OverlappingNotes;
    public int InvalidDurations;
    public int LongPhrases;
    public int UniquePitches;
    public int ZeroPitchNotes;
    public double Bpm;
    public double GapMs;
    public bool HasEndMarker;
    public List<string> Errors = new List<string>();
    public List<string> Warnings = new List<string>();

    public string ToSummaryText()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Notas: " + TotalNotes + " | Frases: " + TotalPhrases
            + " | BPM: " + Bpm.ToString("0.##", CultureInfo.InvariantCulture)
            + " | GAP: " + GapMs.ToString("0", CultureInfo.InvariantCulture) + " ms");
        sb.AppendLine("Tonos distintos: " + UniquePitches + " (notas con pitch=0: " + ZeroPitchNotes + ")");
        if (Errors.Count == 0 && Warnings.Count == 0)
        {
            sb.AppendLine("Estado: OK — TXT listo para UltraStar.");
        }
        else
        {
            foreach (var err in Errors) sb.AppendLine("ERROR: " + err);
            foreach (var warn in Warnings) sb.AppendLine("AVISO: " + warn);
        }
        return sb.ToString();
    }
}

public static class UltraStarValidator
{
    public static UltraStarValidationReport Validate(string txtPath)
    {
        var rep = new UltraStarValidationReport();
        if (string.IsNullOrEmpty(txtPath) || !File.Exists(txtPath))
        {
            rep.Errors.Add("El archivo TXT no existe.");
            return rep;
        }

        string folder = Path.GetDirectoryName(txtPath) ?? "";
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pitches = new HashSet<int>();
        int prevEnd = -1;
        var curPhraseText = new StringBuilder();
        int curPhraseNotes = 0;

        foreach (var raw in UltraStarUtils.ReadAllLinesSmart(txtPath))
        {
            var line = raw.TrimEnd();
            if (line.Length == 0) continue;
            if (line[0] == '#')
            {
                int colon = line.IndexOf(':');
                if (colon > 1)
                    headers[line.Substring(1, colon - 1).Trim()] = line.Substring(colon + 1).Trim();
            }
            else if (UltraStarUtils.IsNoteLine(line))
            {
                var p = line.Split(new[] { ' ' }, 5);
                if (p.Length >= 4)
                {
                    int beat = 0, dur = 0, pitch = 0;
                    Int32.TryParse(p[1], out beat);
                    Int32.TryParse(p[2], out dur);
                    Int32.TryParse(p[3], out pitch);
                    rep.TotalNotes++;
                    curPhraseNotes++;
                    pitches.Add(pitch);
                    if (pitch == 0) rep.ZeroPitchNotes++;
                    if (dur <= 0) rep.InvalidDurations++;
                    if (prevEnd >= 0 && beat < prevEnd) rep.OverlappingNotes++;
                    prevEnd = Math.Max(prevEnd, beat + Math.Max(1, dur));
                    if (p.Length >= 5) curPhraseText.Append(p[4]);
                }
            }
            else if (line[0] == '-')
            {
                if (curPhraseNotes > 0)
                {
                    rep.TotalPhrases++;
                    if (curPhraseText.ToString().Trim().Length > 68) rep.LongPhrases++;
                    curPhraseText.Length = 0;
                    curPhraseNotes = 0;
                }
            }
            else if (line.Equals("E", StringComparison.OrdinalIgnoreCase))
            {
                rep.HasEndMarker = true;
            }
        }
        if (curPhraseNotes > 0)
        {
            rep.TotalPhrases++;
            if (curPhraseText.ToString().Trim().Length > 68) rep.LongPhrases++;
        }

        rep.UniquePitches = pitches.Count;
        string val;
        rep.Bpm = headers.TryGetValue("BPM", out val) ? UltraStarUtils.ParseDouble(val, 0) : 0;
        rep.GapMs = headers.TryGetValue("GAP", out val) ? UltraStarUtils.ParseDouble(val, 0) : 0;

        if (!headers.ContainsKey("TITLE") || string.IsNullOrWhiteSpace(headers["TITLE"]))
            rep.Errors.Add("Falta etiqueta #TITLE.");
        if (!headers.ContainsKey("ARTIST") || string.IsNullOrWhiteSpace(headers["ARTIST"]))
            rep.Errors.Add("Falta etiqueta #ARTIST.");
        if (rep.Bpm <= 0)
            rep.Errors.Add("Falta #BPM valido.");
        else if (rep.Bpm < 160)
            rep.Warnings.Add("BPM bajo (" + rep.Bpm.ToString("0.##", CultureInfo.InvariantCulture) + "): poca resolucion temporal (recomendado 200-400).");

        string audioVal = "";
        if (headers.TryGetValue("MP3", out val) && !string.IsNullOrWhiteSpace(val)) audioVal = val;
        else if (headers.TryGetValue("AUDIO", out val) && !string.IsNullOrWhiteSpace(val)) audioVal = val;

        if (string.IsNullOrWhiteSpace(audioVal))
            rep.Errors.Add("Falta etiqueta #MP3 o #AUDIO.");
        else if (UltraStarUtils.FindFileInFolderSmart(folder, audioVal).Length == 0)
            rep.Errors.Add("No existe el archivo de audio: " + audioVal);

        if (headers.TryGetValue("VIDEO", out val) && !string.IsNullOrWhiteSpace(val) && UltraStarUtils.FindFileInFolderSmart(folder, val).Length == 0)
            rep.Warnings.Add("No existe el archivo #VIDEO: " + val);
        if (headers.TryGetValue("COVER", out val) && !string.IsNullOrWhiteSpace(val) && UltraStarUtils.FindFileInFolderSmart(folder, val).Length == 0)
            rep.Warnings.Add("No existe el archivo #COVER: " + val);

        if (rep.TotalNotes == 0)
            rep.Errors.Add("El TXT no tiene notas.");
        if (!rep.HasEndMarker)
            rep.Errors.Add("Falta la marca de fin 'E'.");
        if (rep.OverlappingNotes > 0)
            rep.Warnings.Add(rep.OverlappingNotes + " nota(s) solapadas.");
        if (rep.InvalidDurations > 0)
            rep.Warnings.Add(rep.InvalidDurations + " nota(s) con duracion <= 0.");
        if (rep.TotalNotes > 10 && rep.UniquePitches <= 1)
            rep.Warnings.Add("Todas las notas tienen el mismo tono (sin melodia detectada).");
        if (rep.LongPhrases > 0)
            rep.Warnings.Add(rep.LongPhrases + " frase(s) muy largas (>68 caracteres).");

        return rep;
    }
}

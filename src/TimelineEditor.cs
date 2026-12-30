using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

public class TLNote
{
    public string Type;
    public int Beat;
    public int Duration;
    public int Pitch;
    public string Text;
    public int PhraseIndex;
}

public class TLPhrase
{
    public int Index;
    public double Bpm = 300;
    public double GapMs = 0;
    public int StartBeat;
    public int EndBeat;
    public double StartSeconds() { return GapMs / 1000.0 + StartBeat * 15.0 / Bpm; }
    public double EndSeconds()   { return GapMs / 1000.0 + EndBeat * 15.0 / Bpm; }
}

public class TLSong
{
    public string Title = "", Artist = "", Mp3 = "", Audio = "", Video = "", Vocals = "", Instrumental = "", Cover = "", Source = "";
    public double Bpm = 300, GapMs = 0, VideoGap = 0;
    public bool WasRelative = false;
    public List<string> RawHeader = new List<string>();
    public List<TLNote> Notes     = new List<TLNote>();
    public List<TLPhrase> Phrases = new List<TLPhrase>();
    public int TotalBeats;

    public void RebuildPhrases()
    {
        Phrases.Clear();
        if (Notes.Count == 0) { TotalBeats = 16; return; }
        var map = new Dictionary<int, TLPhrase>();
        var order = new List<int>();
        int maxEnd = 0;
        foreach (var n in Notes)
        {
            TLPhrase p;
            if (!map.TryGetValue(n.PhraseIndex, out p))
            {
                p = new TLPhrase
                {
                    Index = n.PhraseIndex,
                    Bpm = Bpm,
                    GapMs = GapMs,
                    StartBeat = n.Beat,
                    EndBeat = n.Beat + n.Duration
                };
                map[n.PhraseIndex] = p;
                order.Add(n.PhraseIndex);
            }
            else
            {
                if (n.Beat < p.StartBeat) p.StartBeat = n.Beat;
                if (n.Beat + n.Duration > p.EndBeat) p.EndBeat = n.Beat + n.Duration;
            }
            if (n.Beat + n.Duration > maxEnd) maxEnd = n.Beat + n.Duration;
        }
        // Renumerar PhraseIndex de forma continua 0..N-1 en orden de aparicion
        var remap = new Dictionary<int, int>();
        for (int i = 0; i < order.Count; i++)
        {
            remap[order[i]] = i;
            var p = map[order[i]];
            p.Index = i;
            Phrases.Add(p);
        }
        foreach (var n in Notes) n.PhraseIndex = remap[n.PhraseIndex];
        TotalBeats = maxEnd + 16;
    }

    public double BeatToSec(double beat)
    {
        return GapMs / 1000.0 + beat * 15.0 / Math.Max(1.0, Bpm);
    }

    public double SecToBeat(double sec)
    {
        return (sec - GapMs / 1000.0) * Math.Max(1.0, Bpm) / 15.0;
    }
}

public class TimelineEditorForm : Form
{
    public TLSong Song;
    public double PixPerBeat = 4.0;
    public double ScrollBeat = 0;
    public double CurrentSec = 0;
    public double AudioDurationSec = 0;
    private bool _userAdjustedZoom = false;
    public float[] WaveformPeaks;
    public TLNote SelectedNote;
    public List<TLNote> SelectedNotes = new List<TLNote>();
    public bool PianoRollMode = false;
    public bool SnapEnabled = true;
    public bool FollowPlayhead = true;

    private string txtPath, mpvPath;
    private string pipeName = "", pipeInst = "", pipeVoc = "";
    private Process mpv, mpvInst, mpvVoc;
    private bool _hasDualStems = false;
    private bool _usingSingleAudioInInst = false;
    public Action<string> OnSongChanged;
    public Action OnOpenToolsRequested;
    private int _syncTickCounter = 0;

    // Undo stack
    private readonly Stack<List<TLNote>> _undoStack = new Stack<List<TLNote>>();
    private const int UNDO_LIMIT = 40;

    // Sincronizacion canvas <-> editor de frases
    private List<int[]> _noteCharRanges = new List<int[]>();
    private bool _syncingSelection = false;
    private bool _updatingInspector = false;

    public int DisplayPhrase = 0;

    private bool _voiceFilter = true;
    private string _currentMedia = "";
    private static string _lastFolder = "";
    private Button _btnVoice, _btnPlay, _btnViewMode, _btnSnap, _btnFollow;
    private Button _btnTrimIn, _btnTrimOut, _btnTrimApply, _btnTrimClear;
    private TrackBar _zoomBar;
    private Label _lbZoomPct;
    private bool _syncingZoomBar = false;

    public double TrimStartSec = -1;
    public double TrimEndSec = -1;
    private bool _trimBusy = false;

    // Inspector UI
    private Panel inspectorPanel;
    private TextBox _txtNoteText;
    private ComboBox _cmbNoteType;
    private Label _lbPitchVal;
    private Label _lbGapVal;

    // UI principal
    public Panel mainPanel;
    private Panel videoPanel;
    private Panel toolPanel;
    private Panel trackLabelPanel;
    private KaraokeLyricsBar lyricsBar;
    private Label statusBar;
    private TimelineCanvas tlCanvas;
    private TimelineNavigatorBar navBar;
    private Label _lbNavTitle;
    private ToolTip _toolTip = new ToolTip { InitialDelay = 300, ReshowDelay = 100 };
    private TrackBar speedBar, volVoc, volInst, volMaster;
    public RichTextBox phraseEditor;
    private Panel _phraseSplitter;
    private System.Windows.Forms.Timer playTimer;

    private bool _isPlaying = false;
    private int _videoHeight = 180;
    private int _waveHeight = 180;
    private Label _lbTimecode, _lbAudio, _lbFrases, _lbNotas;

    public int UserWaveHeight
    {
        get { return _waveHeight; }
        set
        {
            _waveHeight = value;
            if (tlCanvas != null) tlCanvas.Invalidate();
            UpdateLabelHeights();
        }
    }

    void UpdateLabelHeights()
    {
        if (_lbAudio == null || _lbNotas == null || trackLabelPanel == null) return;
        int tlH = trackLabelPanel.Height;
        int rulerH = TimelineCanvas.RULER_H;
        int sepH = TimelineCanvas.SEP_H;
        int wh = Math.Max(30, Math.Min(_waveHeight, tlH - rulerH - sepH - 60));
        if (_lbTimecode != null) { _lbTimecode.Top = 0; _lbTimecode.Height = rulerH; }
        _lbAudio.Top = rulerH;
        _lbAudio.Height = wh;
        int notesTop = rulerH + wh + sepH;
        if (PianoRollMode)
        {
            if (_lbFrases != null) _lbFrases.Visible = false;
            _lbNotas.Top = notesTop;
            _lbNotas.Height = Math.Max(30, tlH - notesTop);
            _lbNotas.Text = "PIANO\nPITCH";
        }
        else
        {
            int ph = TimelineCanvas.PHRASE_LANE_H;
            if (_lbFrases != null)
            {
                _lbFrases.Visible = true;
                _lbFrases.Top = notesTop;
                _lbFrases.Height = ph;
            }
            _lbNotas.Top = notesTop + ph;
            _lbNotas.Height = Math.Max(30, tlH - _lbNotas.Top);
            _lbNotas.Text = "CLIPS\nSILABAS";
        }
    }

    private const int TOOL_H   = 36;
    private const int INSP_H   = 32;
    private const int LYRICS_H = 68;
    private const int HSCR_H   = 30;
    private const int STAT_H   = 26;
    private const int HDR_W    = 78;
    private const int SPLIT_H  = 4;

    private int _phraseHeight = 120;

    public TimelineEditorForm(string txtPath, string mpvPath)
    {
        this.txtPath = txtPath;
        this.mpvPath = mpvPath;
        Text          = "UltraStage Song Creator — Editor Timeline";
        Width         = 1440;
        Height        = 920;
        MinimumSize   = new Size(1020, 680);
        StartPosition = FormStartPosition.CenterScreen;
        Font          = new Font("Segoe UI", 9);
        BackColor     = Color.FromArgb(26, 26, 30);
        ForeColor     = Color.FromArgb(225, 225, 225);
        WindowState   = FormWindowState.Maximized;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        BuildUI();

        Shown += delegate { LoadLayout(); RelayoutMain(); FitAll(); tlCanvas.Invalidate(); LoadSong(); };
        FormClosing += delegate { StopMpv(); SaveLayout(); };
        KeyPreview = true;
        KeyDown += OnKeyDown;

        AllowDrop = true;
        DragEnter += delegate(object _ds, DragEventArgs _de)
        {
            if (_de.Data.GetDataPresent(DataFormats.FileDrop))
                _de.Effect = DragDropEffects.Copy;
        };
        DragDrop += delegate(object _ds, DragEventArgs _de)
        {
            var items = _de.Data.GetData(DataFormats.FileDrop) as string[];
            if (items == null || items.Length == 0) return;
            string p = items[0];
            if (Directory.Exists(p))
                OpenSongFromFolder(p);
            else if (File.Exists(p) && p.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                SwitchToTxt(p);
            else if (File.Exists(p))
                OpenSongFromFolder(Path.GetDirectoryName(p));
        };

        playTimer = new System.Windows.Forms.Timer { Interval = 60 };
        playTimer.Tick += TimerTick;
        playTimer.Start();
    }

    // ── Build UI ──────────────────────────────────────────────────────────────

    void BuildUI()
    {
        SuspendLayout();

        // Orden Dock=Top: primero inspectorPanel, luego toolPanel -> toolPanel queda arriba
        inspectorPanel = new Panel
        {
            Dock = DockStyle.Top,
            Height = INSP_H,
            BackColor = Color.FromArgb(26, 28, 38)
        };
        Controls.Add(inspectorPanel);
        BuildInspectorPanel();

        toolPanel = new Panel
        {
            Dock = DockStyle.Top,
            Height = TOOL_H,
            BackColor = Color.FromArgb(18, 18, 26)
        };
        Controls.Add(toolPanel);
        BuildToolPanel();

        mainPanel = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(24, 24, 30) };
        Controls.Add(mainPanel);
        mainPanel.BringToFront();

        videoPanel = new Panel
        {
            Left = 0, Top = 0, Height = _videoHeight,
            BackColor = Color.Black,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
        };
        mainPanel.Controls.Add(videoPanel);

        lyricsBar = new KaraokeLyricsBar
        {
            Left = 0, Top = _videoHeight, Height = LYRICS_H,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
        };
        mainPanel.Controls.Add(lyricsBar);

        var splitter = new Panel
        {
            Left = 0, Top = _videoHeight + LYRICS_H, Height = SPLIT_H,
            BackColor = Color.FromArgb(70, 70, 98),
            Cursor = Cursors.SizeNS,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
        };
        bool spDragging = false;
        splitter.MouseDown += delegate(object _s, MouseEventArgs _e)
        {
            if (_e.Button != MouseButtons.Left) return;
            spDragging = true; splitter.Capture = true;
        };
        splitter.MouseMove += delegate(object _s, MouseEventArgs _e)
        {
            if (!spDragging) return;
            int newH = _videoHeight + _e.Y;
            if (newH < 60) newH = 60;
            int maxH = mainPanel.ClientSize.Height - LYRICS_H - HSCR_H - STAT_H - 90;
            if (newH > maxH) newH = maxH;
            _videoHeight = newH;
            videoPanel.Height = _videoHeight;
            lyricsBar.Top = _videoHeight;
            splitter.Top = _videoHeight + LYRICS_H;
            RelayoutTimeline();
        };
        splitter.MouseUp += delegate
        {
            spDragging = false; splitter.Capture = false;
            SaveLayout();
        };
        mainPanel.Controls.Add(splitter);

        statusBar = new Label
        {
            Left = 0, Height = STAT_H,
            BackColor = Color.FromArgb(24, 24, 34),
            ForeColor = Color.FromArgb(165, 175, 195),
            TextAlign = ContentAlignment.MiddleLeft,
            Text = "  Arrastrar = mover | Borde = duracion | ↑/↓ = pitch (±1 / Shift ±12) | Ctrl+D = dividir | Ctrl+J = unir | Ctrl+B = cortar frase | Ctrl+Z = deshacer | Espacio = play/pausa",
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
        };
        statusBar.Click += delegate
        {
            if (statusBar.Text.IndexOf("no encontrado", StringComparison.OrdinalIgnoreCase) >= 0
                || statusBar.Text.IndexOf("Falta ", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (OnOpenToolsRequested != null) OnOpenToolsRequested();
                else
                {
                    try { Process.Start(new ProcessStartInfo("https://github.com/kbroxxx/UltraStage_song_creator#descargas-necesarias-links-oficiales") { UseShellExecute = true }); }
                    catch { }
                }
            }
        };
        mainPanel.Controls.Add(statusBar);

        _lbNavTitle = new Label
        {
            Text = "MAPA", Left = 0, Width = HDR_W, Height = HSCR_H,
            BackColor = Color.FromArgb(14, 16, 24), ForeColor = Color.FromArgb(100, 150, 200),
            Font = new Font("Segoe UI", 6.8f, FontStyle.Bold), TextAlign = ContentAlignment.MiddleCenter,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left
        };
        mainPanel.Controls.Add(_lbNavTitle);

        navBar = new TimelineNavigatorBar(this)
        {
            Left = HDR_W, Height = HSCR_H,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
        };
        mainPanel.Controls.Add(navBar);

        trackLabelPanel = new Panel
        {
            Left = 0, Top = _videoHeight + LYRICS_H, Width = HDR_W,
            BackColor = Color.FromArgb(22, 22, 32),
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left
        };
        mainPanel.Controls.Add(trackLabelPanel);
        BuildTrackLabels();

        tlCanvas = new TimelineCanvas(this)
        {
            Left = HDR_W, Top = _videoHeight + LYRICS_H,
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            BackColor = Color.FromArgb(16, 16, 22)
        };
        mainPanel.Controls.Add(tlCanvas);

        _phraseSplitter = new Panel
        {
            Height = SPLIT_H,
            BackColor = Color.FromArgb(70, 70, 98),
            Cursor = Cursors.SizeNS,
            Visible = false
        };
        {
            bool spDrag = false;
            _phraseSplitter.MouseDown += delegate(object _s, MouseEventArgs _e)
            {
                if (_e.Button != MouseButtons.Left) return;
                spDrag = true; _phraseSplitter.Capture = true;
            };
            _phraseSplitter.MouseMove += delegate(object _s, MouseEventArgs _e)
            {
                if (!spDrag) return;
                int h = mainPanel.ClientSize.Height;
                int newH = h - STAT_H - HSCR_H - (_phraseSplitter.Top + _e.Y);
                if (newH < 60) newH = 60;
                int maxH = h - STAT_H - HSCR_H - 80;
                if (newH > maxH) newH = maxH;
                _phraseHeight = newH;
                RelayoutTimeline();
            };
            _phraseSplitter.MouseUp += delegate
            {
                spDrag = false; _phraseSplitter.Capture = false;
                SaveLayout();
            };
        }
        mainPanel.Controls.Add(_phraseSplitter);

        mainPanel.Resize += delegate { RelayoutMain(); };
        ResumeLayout();
    }

    private Button MakeSmallBtn(Panel parent, string text, int x, int y, int w, int h, Color bg, EventHandler onClick)
    {
        var b = new Button
        {
            Text = text, Left = x, Top = y, Width = w, Height = h,
            FlatStyle = FlatStyle.Flat, BackColor = bg, ForeColor = Color.White,
            Font = new Font("Segoe UI", 7.5f)
        };
        b.FlatAppearance.BorderColor = Color.FromArgb(76, 76, 98);
        b.Click += onClick;
        parent.Controls.Add(b);
        return b;
    }

    void BuildInspectorPanel()
    {
        int x = 6;
        int y = (INSP_H - 22) / 2;
        Color btnBg = Color.FromArgb(46, 48, 64);

        inspectorPanel.Controls.Add(new Label
        {
            Text = "Nota:", Left = x, Top = y + 3, Width = 31, Height = 18,
            ForeColor = Color.FromArgb(165, 175, 200), BackColor = inspectorPanel.BackColor,
            Font = new Font("Segoe UI", 7.4f, FontStyle.Bold)
        });
        x += 31;

        _txtNoteText = new TextBox
        {
            Left = x, Top = y, Width = 94, Height = 22,
            BackColor = Color.FromArgb(16, 18, 28), ForeColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle, Font = new Font("Segoe UI", 8.3f)
        };
        _txtNoteText.KeyDown += delegate(object s, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                ApplyInspectorText();
                e.Handled = true;
                e.SuppressKeyPress = true;
                tlCanvas.Focus();
            }
        };
        _txtNoteText.Leave += delegate { ApplyInspectorText(); };
        inspectorPanel.Controls.Add(_txtNoteText);
        x += 97;

        _cmbNoteType = new ComboBox
        {
            Left = x, Top = y, Width = 74, Height = 22,
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = Color.FromArgb(24, 26, 38), ForeColor = Color.White,
            Font = new Font("Segoe UI", 7.4f)
        };
        _cmbNoteType.Items.AddRange(new object[] { ": Normal", "* Golden", "F Libre", "R Rap" });
        _cmbNoteType.SelectedIndexChanged += delegate { ApplyInspectorType(); };
        inspectorPanel.Controls.Add(_cmbNoteType);
        x += 77;

        // Pitch controls
        inspectorPanel.Controls.Add(new Label
        {
            Text = "Tono:", Left = x, Top = y + 3, Width = 32, Height = 18,
            ForeColor = Color.FromArgb(240, 200, 90), BackColor = inspectorPanel.BackColor,
            Font = new Font("Segoe UI", 7.4f, FontStyle.Bold)
        });
        x += 32;

        MakeSmallBtn(inspectorPanel, "-12", x, y, 30, 22, Color.FromArgb(65, 42, 75), delegate { ShiftSelectedPitch(-12); }); x += 32;
        MakeSmallBtn(inspectorPanel, "-1",  x, y, 24, 22, btnBg, delegate { ShiftSelectedPitch(-1); }); x += 26;
        _lbPitchVal = new Label
        {
            Text = "--", Left = x, Top = y + 3, Width = 48, Height = 18,
            ForeColor = Color.FromArgb(255, 235, 120), BackColor = Color.FromArgb(18, 20, 30),
            TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Consolas", 7.8f, FontStyle.Bold)
        };
        inspectorPanel.Controls.Add(_lbPitchVal);
        x += 50;
        MakeSmallBtn(inspectorPanel, "+1",  x, y, 24, 22, btnBg, delegate { ShiftSelectedPitch(1); }); x += 26;
        MakeSmallBtn(inspectorPanel, "+12", x, y, 30, 22, Color.FromArgb(65, 42, 75), delegate { ShiftSelectedPitch(12); }); x += 33;

        // Acciones de nota / frase
        MakeSmallBtn(inspectorPanel, "✂ Cabezal", x, y, 60, 22, Color.FromArgb(115, 58, 32), delegate { SplitNoteAtPlayhead(); }); x += 62;
        MakeSmallBtn(inspectorPanel, "Dividir", x, y, 42, 22, btnBg, delegate { SplitSelectedNote(); }); x += 44;
        MakeSmallBtn(inspectorPanel, "Unir", x, y, 34, 22, btnBg, delegate { MergeSelectedNotes(); }); x += 36;
        MakeSmallBtn(inspectorPanel, "Borrar", x, y, 42, 22, Color.FromArgb(95, 36, 40), delegate { DeleteSelectedNotes(); }); x += 45;

        MakeSmallBtn(inspectorPanel, "Cortar Frase", x, y, 64, 22, Color.FromArgb(35, 65, 88), delegate { SplitPhraseAtSelected(); }); x += 66;
        MakeSmallBtn(inspectorPanel, "Unir Frase", x, y, 56, 22, Color.FromArgb(35, 65, 88), delegate { MergeWithNextPhrase(); }); x += 58;
        MakeSmallBtn(inspectorPanel, "Auto-Frases", x, y, 64, 22, Color.FromArgb(42, 58, 82), delegate { AutoPhrases(); }); x += 66;
        MakeSmallBtn(inspectorPanel, "Pegar Letra", x, y, 62, 22, Color.FromArgb(42, 58, 82), delegate { PasteLyricsAlign(); }); x += 65;

        // Ajuste global GAP
        _lbGapVal = new Label
        {
            Text = "GAP: 0ms", Left = x, Top = y + 3, Width = 68, Height = 18,
            ForeColor = Color.FromArgb(140, 220, 170), BackColor = inspectorPanel.BackColor,
            Font = new Font("Consolas", 7.3f, FontStyle.Bold)
        };
        inspectorPanel.Controls.Add(_lbGapVal);
        x += 69;
        MakeSmallBtn(inspectorPanel, "-50ms", x, y, 38, 22, Color.FromArgb(32, 70, 52), delegate { AdjustGlobalGap(-50); }); x += 40;
        MakeSmallBtn(inspectorPanel, "+50ms", x, y, 38, 22, Color.FromArgb(32, 70, 52), delegate { AdjustGlobalGap(50); }); x += 42;

        // Toggle Piano Roll / Vista Clips NLE
        _btnViewMode = MakeSmallBtn(inspectorPanel, "♪ Piano Roll", x, y, 76, 22, Color.FromArgb(52, 42, 92), delegate
        {
            PianoRollMode = !PianoRollMode;
            _btnViewMode.Text = PianoRollMode ? "≡ Vista Clips" : "♪ Piano Roll";
            _btnViewMode.BackColor = PianoRollMode ? Color.FromArgb(110, 58, 158) : Color.FromArgb(52, 42, 92);
            UpdateLabelHeights();
            tlCanvas.Invalidate();
        });
        x += 80;

        // Recorte completo de canción (audio + vídeo + stems + tiempos TXT)
        _btnTrimIn = MakeSmallBtn(inspectorPanel, "[ In", x, y, 36, 22, Color.FromArgb(20, 96, 86), delegate { SetTrimStart(CurrentSec); });
        _toolTip.SetToolTip(_btnTrimIn, "Marcar INICIO de recorte en el cabezal [I] (para quitar intro larga)");
        x += 38;
        _btnTrimOut = MakeSmallBtn(inspectorPanel, "Out ]", x, y, 42, 22, Color.FromArgb(142, 76, 24), delegate { SetTrimEnd(CurrentSec); });
        _toolTip.SetToolTip(_btnTrimOut, "Marcar FIN de recorte en el cabezal [O] (para quitar outro largo)");
        x += 44;
        _btnTrimApply = MakeSmallBtn(inspectorPanel, "✂ Recortar", x, y, 70, 22, Color.FromArgb(54, 46, 56), delegate { ApplySongTrim(); });
        _btnTrimApply.Enabled = false;
        _toolTip.SetToolTip(_btnTrimApply, "Recorta audio, vídeo, stems Voice-Off y recalcula automáticamente el TXT y #GAP");
        x += 72;
        _btnTrimClear = MakeSmallBtn(inspectorPanel, "×", x, y, 22, 22, Color.FromArgb(50, 44, 54), delegate { ClearTrimMarkers(); });
        _btnTrimClear.Enabled = false;
        _toolTip.SetToolTip(_btnTrimClear, "Quitar marcas [ In / Out ]");
    }

    public void UpdateInspector()
    {
        _updatingInspector = true;
        try
        {
            if (Song != null && _lbGapVal != null)
                _lbGapVal.Text = "GAP:" + ((int)Math.Round(Song.GapMs)) + "ms";

            if (SelectedNote == null)
            {
                _txtNoteText.Text = "";
                _txtNoteText.Enabled = false;
                _cmbNoteType.SelectedIndex = -1;
                _cmbNoteType.Enabled = false;
                _lbPitchVal.Text = "--";
            }
            else
            {
                _txtNoteText.Enabled = true;
                _cmbNoteType.Enabled = true;
                _txtNoteText.Text = SelectedNote.Text;
                int ti = 0;
                if (SelectedNote.Type == "*") ti = 1;
                else if (SelectedNote.Type == "F") ti = 2;
                else if (SelectedNote.Type == "R" || SelectedNote.Type == "G") ti = 3;
                _cmbNoteType.SelectedIndex = ti;
                _lbPitchVal.Text = SelectedNote.Pitch + " " + UltraStarUtils.PitchToNoteName(SelectedNote.Pitch);
            }
        }
        finally
        {
            _updatingInspector = false;
        }
    }

    void ApplyInspectorText()
    {
        if (_updatingInspector || SelectedNote == null || Song == null) return;
        string newTxt = _txtNoteText.Text;
        if (newTxt == SelectedNote.Text) return;
        PushUndo();
        SelectedNote.Text = newTxt;
        RefreshPhraseEditor();
        tlCanvas.Invalidate();
        statusBar.Text = "  ✓ Texto de nota actualizado.";
    }

    void ApplyInspectorType()
    {
        if (_updatingInspector || SelectedNote == null || Song == null || _cmbNoteType.SelectedIndex < 0) return;
        string t = ":";
        if (_cmbNoteType.SelectedIndex == 1) t = "*";
        else if (_cmbNoteType.SelectedIndex == 2) t = "F";
        else if (_cmbNoteType.SelectedIndex == 3) t = "R";
        PushUndo();
        if (SelectedNotes.Count > 1)
            foreach (var sn in SelectedNotes) sn.Type = t;
        else
            SelectedNote.Type = t;
        tlCanvas.Invalidate();
    }

    public void ShiftSelectedPitch(int delta)
    {
        if (Song == null || SelectedNotes.Count == 0) return;
        PushUndo();
        foreach (var sn in SelectedNotes)
            sn.Pitch = Math.Max(-24, Math.Min(48, sn.Pitch + delta));
        UpdateInspector();
        tlCanvas.Invalidate();
        statusBar.Text = "  ✓ Tono ajustado (" + (delta > 0 ? "+" : "") + delta + " st) en " + SelectedNotes.Count + " nota(s).";
    }

    public void ShiftSelectedBeats(int delta)
    {
        if (Song == null || SelectedNotes.Count == 0) return;
        int minAllowed = (int)Math.Ceiling(MinTimelineBeat());
        int minSelBeat = int.MaxValue;
        foreach (var sn in SelectedNotes)
            if (sn.Beat < minSelBeat) minSelBeat = sn.Beat;
        if (minSelBeat + delta < minAllowed) delta = minAllowed - minSelBeat;
        if (delta == 0) return;

        PushUndo();
        foreach (var sn in SelectedNotes) sn.Beat += delta;
        Song.Notes.Sort(delegate(TLNote a, TLNote b2) { return a.Beat.CompareTo(b2.Beat); });
        Song.RebuildPhrases();
        UpdateInspector();
        tlCanvas.Invalidate();
        statusBar.Text = "  ✓ Selección movida (" + (delta > 0 ? "+" : "") + delta + " beat) en " + SelectedNotes.Count + " nota(s).";
    }

    public void MergeSelectedNotes()
    {
        if (Song == null || SelectedNote == null) return;
        var targets = new List<TLNote>();
        if (SelectedNotes.Count > 1)
        {
            targets.AddRange(SelectedNotes);
            targets.Sort(delegate(TLNote a, TLNote b) { return a.Beat.CompareTo(b.Beat); });
        }
        else
        {
            int idx = Song.Notes.IndexOf(SelectedNote);
            if (idx < 0 || idx + 1 >= Song.Notes.Count) { statusBar.Text = "  — No hay nota siguiente para unir."; return; }
            if (Song.Notes[idx + 1].PhraseIndex != SelectedNote.PhraseIndex)
            { statusBar.Text = "  — La siguiente nota pertenece a otra frase (usa 'Unir Frase')."; return; }
            targets.Add(SelectedNote);
            targets.Add(Song.Notes[idx + 1]);
        }

        PushUndo();
        var first = targets[0];
        int endBeat = first.Beat + first.Duration;
        var sb = new StringBuilder(first.Text);
        for (int i = 1; i < targets.Count; i++)
        {
            sb.Append(targets[i].Text);
            endBeat = Math.Max(endBeat, targets[i].Beat + targets[i].Duration);
            Song.Notes.Remove(targets[i]);
        }
        first.Text = sb.ToString();
        first.Duration = Math.Max(1, endBeat - first.Beat);
        Song.RebuildPhrases();
        OnNoteSelected(first, false);
        RefreshPhraseEditor();
        tlCanvas.Invalidate();
        statusBar.Text = "  ✓ " + targets.Count + " notas unidas en \"" + first.Text.Trim() + "\".";
    }

    public void DeleteSelectedNotes()
    {
        if (Song == null || SelectedNotes.Count == 0) return;
        if (Song.Notes.Count <= SelectedNotes.Count)
        { statusBar.Text = "  ⚠ No puedes eliminar todas las notas de la canción."; return; }
        PushUndo();
        int count = SelectedNotes.Count;
        foreach (var sn in SelectedNotes) Song.Notes.Remove(sn);
        SelectedNotes.Clear();
        SelectedNote = null;
        Song.RebuildPhrases();
        UpdateInspector();
        RefreshPhraseEditor();
        tlCanvas.Invalidate();
        statusBar.Text = "  ✓ " + count + " nota(s) eliminada(s) — Ctrl+Z para deshacer.";
    }

    public void SplitPhraseAtSelected()
    {
        if (Song == null || SelectedNote == null) return;
        int idx = Song.Notes.IndexOf(SelectedNote);
        if (idx <= 0) return;
        if (Song.Notes[idx - 1].PhraseIndex != SelectedNote.PhraseIndex)
        { statusBar.Text = "  — Esta nota ya es el inicio de su frase."; return; }

        PushUndo();
        for (int i = idx; i < Song.Notes.Count; i++)
            Song.Notes[i].PhraseIndex += 1;
        SelectedNote.Text = SelectedNote.Text.TrimStart();
        Song.RebuildPhrases();
        RefreshPhraseEditor();
        tlCanvas.Invalidate();
        statusBar.Text = "  ✓ Nueva frase iniciada en \"" + SelectedNote.Text + "\".";
    }

    public void MergeWithNextPhrase()
    {
        if (Song == null || SelectedNote == null) return;
        int pIdx = SelectedNote.PhraseIndex;
        bool hasNext = false;
        foreach (var n in Song.Notes) if (n.PhraseIndex == pIdx + 1) { hasNext = true; break; }
        if (!hasNext) { statusBar.Text = "  — No hay frase siguiente para unir."; return; }

        PushUndo();
        bool firstOfNext = true;
        foreach (var n in Song.Notes)
        {
            if (n.PhraseIndex == pIdx + 1)
            {
                n.PhraseIndex = pIdx;
                if (firstOfNext)
                {
                    if (!n.Text.StartsWith(" ")) n.Text = " " + n.Text;
                    firstOfNext = false;
                }
            }
            else if (n.PhraseIndex > pIdx + 1)
            {
                n.PhraseIndex -= 1;
            }
        }
        Song.RebuildPhrases();
        RefreshPhraseEditor();
        tlCanvas.Invalidate();
        statusBar.Text = "  ✓ Frase unida con la siguiente.";
    }

    void AdjustGlobalGap(int deltaMs)
    {
        if (Song == null) return;
        Song.GapMs = Math.Max(0, Song.GapMs + deltaMs);
        Song.RebuildPhrases();
        ScrollBeat = ClampScroll(ScrollBeat);
        UpdateScrollBar();
        UpdateInspector();
        tlCanvas.Invalidate();
        statusBar.Text = "  ✓ GAP ajustado a " + ((int)Math.Round(Song.GapMs)) + " ms (guarda el TXT para conservar).";
    }

    void PasteLyricsAlign()
    {
        if (Song == null) return;
        string clip = "";
        try { if (Clipboard.ContainsText()) clip = Clipboard.GetText(); } catch { }
        if (string.IsNullOrWhiteSpace(clip))
        {
            MessageBox.Show("Copia primero la letra (una frase por línea) al portapapeles y vuelve a pulsar 'Pegar Letra'.",
                "Portapapeles vacío", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        AlignWithLyrics(clip);
    }

    public void RelayoutMain()
    {
        int w = mainPanel.ClientSize.Width;
        int h = mainPanel.ClientSize.Height;
        if (w < 10 || h < 10) return;

        videoPanel.Height = _videoHeight;
        videoPanel.Width  = w;
        lyricsBar.Top     = _videoHeight;
        lyricsBar.Width   = w;

        statusBar.Top     = h - STAT_H;
        statusBar.Width   = w;

        if (_lbNavTitle != null) { _lbNavTitle.Top = h - STAT_H - HSCR_H; _lbNavTitle.Width = HDR_W; }
        navBar.Top        = h - STAT_H - HSCR_H;
        navBar.Width      = w - HDR_W;
        navBar.Left       = HDR_W;

        foreach (Control c in mainPanel.Controls)
            if (c is Panel && c != _phraseSplitter && c.Cursor == Cursors.SizeNS)
            { c.Top = _videoHeight + LYRICS_H; c.Width = w; break; }

        RelayoutTimeline();
    }

    void RelayoutTimeline()
    {
        int w = mainPanel.ClientSize.Width;
        int h = mainPanel.ClientSize.Height;
        if (w < 10 || h < 10) return;

        bool phraseVisible = phraseEditor != null && phraseEditor.Visible;
        int phraseH = phraseVisible ? _phraseHeight : 0;

        int tlTop = _videoHeight + LYRICS_H + SPLIT_H;
        int tlH   = h - tlTop - HSCR_H - STAT_H - phraseH - (phraseVisible ? SPLIT_H : 0);
        if (tlH < 40) tlH = 40;

        trackLabelPanel.Top    = tlTop;
        trackLabelPanel.Height = tlH;
        UpdateLabelHeights();

        tlCanvas.Left   = HDR_W;
        tlCanvas.Top    = tlTop;
        tlCanvas.Width  = w - HDR_W;
        tlCanvas.Height = tlH;

        if (_phraseSplitter != null)
        {
            _phraseSplitter.Left    = HDR_W;
            _phraseSplitter.Top     = tlTop + tlH;
            _phraseSplitter.Width   = w - HDR_W;
            _phraseSplitter.Visible = phraseVisible;
        }

        int phraseTop = h - STAT_H - HSCR_H - _phraseHeight;
        if (phraseEditor != null && phraseEditor.Visible)
        {
            phraseEditor.Left   = HDR_W;
            phraseEditor.Top    = phraseTop;
            phraseEditor.Width  = w - HDR_W;
            phraseEditor.Height = _phraseHeight;
        }
        if (Song != null)
        {
            if (PixPerBeat < MinZoomPpb()) PixPerBeat = MinZoomPpb();
            ScrollBeat = ClampScroll(ScrollBeat);
            UpdateScrollBar();
            tlCanvas.Invalidate();
        }
    }

    public void SaveLayout()
    {
        try
        {
            var dir = Path.GetDirectoryName(txtPath);
            if (dir == null) return;
            File.WriteAllText(Path.Combine(dir, ".tled_layout"),
                _videoHeight + "\n" +
                _waveHeight + "\n" +
                (volVoc != null ? volVoc.Value : 100) + "\n" +
                (volInst != null ? volInst.Value : 80) + "\n" +
                (_voiceFilter ? 1 : 0) + "\n" +
                (speedBar != null ? speedBar.Value : 100) + "\n" +
                _phraseHeight + "\n" +
                (PianoRollMode ? 1 : 0));
        }
        catch { }
    }

    void LoadLayout()
    {
        try
        {
            var dir = Path.GetDirectoryName(txtPath);
            if (dir == null) return;
            var path = Path.Combine(dir, ".tled_layout");
            if (File.Exists(path))
            {
                var lines = File.ReadAllLines(path);
                if (lines.Length > 0) { int v; if (Int32.TryParse(lines[0].Trim(), out v) && v >= 60 && v <= 800) _videoHeight = v; }
                if (lines.Length > 1) { int w; if (Int32.TryParse(lines[1].Trim(), out w) && w >= 30 && w <= 400) _waveHeight = w; }
                if (lines.Length > 2) { int vv; if (Int32.TryParse(lines[2].Trim(), out vv) && vv >= 0 && vv <= 200 && volVoc != null) volVoc.Value = vv; }
                if (lines.Length > 3) { int vi; if (Int32.TryParse(lines[3].Trim(), out vi) && vi >= 0 && vi <= 200 && volInst != null) volInst.Value = vi; }
                if (lines.Length > 4) { int vf; if (Int32.TryParse(lines[4].Trim(), out vf)) _voiceFilter = vf != 0; }
                if (lines.Length > 5) { int sp; if (Int32.TryParse(lines[5].Trim(), out sp) && sp >= 25 && sp <= 150 && speedBar != null) speedBar.Value = sp; }
                if (lines.Length > 6) { int ph; if (Int32.TryParse(lines[6].Trim(), out ph) && ph >= 60 && ph <= 400) _phraseHeight = ph; }
                if (lines.Length > 7) { int pr; if (Int32.TryParse(lines[7].Trim(), out pr)) PianoRollMode = pr != 0; }
            }
            if (_btnVoice != null)
            {
                _btnVoice.BackColor = _voiceFilter ? Color.FromArgb(110, 40, 160) : Color.FromArgb(38, 28, 55);
                _btnVoice.Text      = _voiceFilter ? "Voz ON" : "Voz";
            }
            if (_btnViewMode != null)
            {
                _btnViewMode.Text      = PianoRollMode ? "≡ Vista Clips" : "♪ Piano Roll";
                _btnViewMode.BackColor = PianoRollMode ? Color.FromArgb(110, 58, 158) : Color.FromArgb(52, 42, 92);
            }
        }
        catch { }
    }

    void BuildTrackLabels()
    {
        _lbTimecode = new Label
        {
            Text = "00:00.0", Left = 0, Top = 0, Width = HDR_W, Height = TimelineCanvas.RULER_H,
            Font = new Font("Consolas", 9.5f, FontStyle.Bold),
            BackColor = Color.FromArgb(13, 17, 26), ForeColor = Color.FromArgb(72, 220, 255),
            TextAlign = ContentAlignment.MiddleCenter
        };
        trackLabelPanel.Controls.Add(_lbTimecode);

        _lbAudio = new Label
        {
            Text = "AUDIO\nONDA", Left = 0, Top = TimelineCanvas.RULER_H, Width = HDR_W, Height = _waveHeight,
            Font = new Font("Segoe UI", 7.2f, FontStyle.Bold),
            BackColor = Color.FromArgb(11, 22, 40), ForeColor = Color.FromArgb(95, 175, 245),
            TextAlign = ContentAlignment.MiddleCenter
        };
        trackLabelPanel.Controls.Add(_lbAudio);

        _lbFrases = new Label
        {
            Text = "FRASES", Left = 0, Top = TimelineCanvas.RULER_H + _waveHeight + TimelineCanvas.SEP_H,
            Width = HDR_W, Height = TimelineCanvas.PHRASE_LANE_H,
            Font = new Font("Segoe UI", 7f, FontStyle.Bold),
            BackColor = Color.FromArgb(20, 26, 40), ForeColor = Color.FromArgb(165, 200, 245),
            TextAlign = ContentAlignment.MiddleCenter
        };
        trackLabelPanel.Controls.Add(_lbFrases);

        _lbNotas = new Label
        {
            Text = "CLIPS\nSILABAS", Left = 0, Top = TimelineCanvas.RULER_H + _waveHeight + TimelineCanvas.SEP_H + TimelineCanvas.PHRASE_LANE_H,
            Width = HDR_W, Height = 200,
            Font = new Font("Segoe UI", 7.2f, FontStyle.Bold),
            BackColor = Color.FromArgb(18, 19, 28), ForeColor = Color.FromArgb(238, 192, 68),
            TextAlign = ContentAlignment.MiddleCenter
        };
        trackLabelPanel.Controls.Add(_lbNotas);
    }

    void TogglePlayPause()
    {
        if (mpv == null && mpvInst == null && mpvVoc == null)
        {
            StartDualPlayback();
            return;
        }
        _isPlaying = !_isPlaying;
        string pauseVal = _isPlaying ? "false" : "true";
        SendMpv("{\"command\":[\"set_property\",\"pause\"," + pauseVal + "]}");
        if (_isPlaying) SyncDualTracksNow();
        if (_btnPlay != null) _btnPlay.Text = _isPlaying ? "⏸ Pausa" : "▶ Play";
        if (phraseEditor != null && phraseEditor.Visible)
            phraseEditor.ReadOnly = _isPlaying;
    }

    void BuildToolPanel()
    {
        int x = 6;
        int btnTop = (TOOL_H - 24) / 2;
        Func<string, int, EventHandler, Button> addBtn = (t, w, h) =>
        {
            var b = MakeSmallBtn(toolPanel, t, x, btnTop, w, 24, Color.FromArgb(50, 50, 62), h);
            x += w + 3;
            return b;
        };

        _btnPlay = addBtn("⏸ Pausa", 68, delegate { TogglePlayPause(); });
        addBtn("⏮", 30, delegate { SendMpvSeekTo(0); });
        addBtn("◀◀", 34, delegate { SendMpvSeekRelative(-5); });
        addBtn("▶▶", 34, delegate { SendMpvSeekRelative(5); });
        addBtn("◀", 26, delegate { SendMpvSeekRelative(-1); });
        addBtn("▶", 26, delegate { SendMpvSeekRelative(1); });

        x += 4;
        toolPanel.Controls.Add(new Label
        {
            Text = "Vel:", Left = x, Top = (TOOL_H - 18) / 2, Width = 26, Height = 18,
            ForeColor = Color.FromArgb(155, 155, 175), BackColor = toolPanel.BackColor,
            Font = new Font("Segoe UI", 7.5f)
        });
        x += 26;
        speedBar = new TrackBar
        {
            Left = x, Top = (TOOL_H - 20) / 2, Width = 85, Height = 20,
            Minimum = 25, Maximum = 150, Value = 100, TickFrequency = 25
        };
        speedBar.ValueChanged += delegate
        {
            SendMpv("{\"command\":[\"set_property\",\"speed\","
                + (speedBar.Value / 100.0).ToString("0.00", CultureInfo.InvariantCulture) + "]}");
        };
        toolPanel.Controls.Add(speedBar);
        x += 88;

        x += 4;
        toolPanel.Controls.Add(new Label
        {
            Text = "Voz:", Left = x, Top = (TOOL_H - 18) / 2, Width = 24, Height = 18,
            ForeColor = Color.FromArgb(175, 200, 255), BackColor = toolPanel.BackColor,
            Font = new Font("Segoe UI", 7.5f)
        });
        x += 24;
        volVoc = new TrackBar
        {
            Left = x, Top = (TOOL_H - 20) / 2, Width = 68, Height = 20,
            Minimum = 0, Maximum = 200, Value = 100, TickFrequency = 25
        };
        volVoc.ValueChanged += delegate
        {
            SendMpvToPipe(pipeVoc, "{\"command\":[\"set_property\",\"volume\"," + volVoc.Value + "]}");
        };
        toolPanel.Controls.Add(volVoc);
        x += 71;

        toolPanel.Controls.Add(new Label
        {
            Text = "Inst:", Left = x, Top = (TOOL_H - 18) / 2, Width = 24, Height = 18,
            ForeColor = Color.FromArgb(200, 255, 200), BackColor = toolPanel.BackColor,
            Font = new Font("Segoe UI", 7.5f)
        });
        x += 24;
        volInst = new TrackBar
        {
            Left = x, Top = (TOOL_H - 20) / 2, Width = 68, Height = 20,
            Minimum = 0, Maximum = 200, Value = 80, TickFrequency = 25
        };
        volInst.ValueChanged += delegate
        {
            SendMpvToPipe(pipeInst, "{\"command\":[\"set_property\",\"volume\"," + volInst.Value + "]}");
        };
        toolPanel.Controls.Add(volInst);
        x += 71;

        toolPanel.Controls.Add(new Label
        {
            Text = "Vol:", Left = x, Top = (TOOL_H - 18) / 2, Width = 24, Height = 18,
            ForeColor = Color.FromArgb(255, 220, 180), BackColor = toolPanel.BackColor,
            Font = new Font("Segoe UI", 7.5f)
        });
        x += 24;
        volMaster = new TrackBar
        {
            Left = x, Top = (TOOL_H - 20) / 2, Width = 68, Height = 20,
            Minimum = 0, Maximum = 200, Value = 100, TickFrequency = 25
        };
        volMaster.ValueChanged += delegate
        {
            int v = volMaster.Value;
            if (_usingSingleAudioInInst)
            {
                SendMpvToPipe(pipeInst, "{\"command\":[\"set_property\",\"volume\"," + v + "]}");
            }
            else if (_hasDualStems)
            {
                SendMpvToPipe(pipeVoc, "{\"command\":[\"set_property\",\"volume\"," + (int)(volVoc.Value * v / 100.0) + "]}");
                SendMpvToPipe(pipeInst, "{\"command\":[\"set_property\",\"volume\"," + (int)(volInst.Value * v / 100.0) + "]}");
            }
            else
            {
                SendMpvToPipe(pipeName, "{\"command\":[\"set_property\",\"volume\"," + v + "]}");
            }
        };
        toolPanel.Controls.Add(volMaster);
        x += 71;

        x += 4;
        addBtn("−", 24, delegate { ZoomAnchoredPlayhead(PixPerBeat / 1.4); });
        _zoomBar = new TrackBar
        {
            Left = x, Top = (TOOL_H - 20) / 2, Width = 84, Height = 20,
            Minimum = 0, Maximum = 100, Value = 25, TickStyle = TickStyle.None
        };
        _zoomBar.Scroll += delegate
        {
            if (_syncingZoomBar || Song == null) return;
            double minP = MinZoomPpb();
            double maxP = MaxZoomPpb();
            double ratio = _zoomBar.Value / 100.0;
            double targetPpb = minP * Math.Pow(maxP / Math.Max(0.05, minP), ratio);
            ZoomAnchoredPlayhead(targetPpb);
        };
        toolPanel.Controls.Add(_zoomBar);
        x += 86;
        addBtn("+", 24, delegate { ZoomAnchoredPlayhead(PixPerBeat * 1.4); });
        _lbZoomPct = new Label
        {
            Text = "100%", Left = x, Top = (TOOL_H - 18) / 2, Width = 40, Height = 18,
            ForeColor = Color.FromArgb(145, 210, 255), BackColor = toolPanel.BackColor,
            TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Consolas", 7.5f, FontStyle.Bold)
        };
        toolPanel.Controls.Add(_lbZoomPct);
        x += 42;
        var bFit = addBtn("↔", 26, delegate { FitAll(); });
        var bCen = addBtn("◎", 26, delegate { CenterOnPlayhead(); });
        _toolTip.SetToolTip(bFit, "Ver toda la canción (0:00 a FIN) [F]");
        _toolTip.SetToolTip(bCen, "Centrar vista en el cabezal rojo");
        _toolTip.SetToolTip(_zoomBar, "Zoom de la línea de tiempo (también: rueda en la regla, arrastrar ↑↓ en la regla o manijas del minimapa inferior)");

        _btnSnap = MakeSmallBtn(toolPanel, "Snap", x, btnTop, 38, 24, Color.FromArgb(24, 98, 128), delegate
        {
            SnapEnabled = !SnapEnabled;
            _btnSnap.BackColor = SnapEnabled ? Color.FromArgb(24, 98, 128) : Color.FromArgb(42, 44, 56);
            statusBar.Text = SnapEnabled ? "  Imán (Snap) ACTIVADO (mantén Alt para mover libre)." : "  Imán (Snap) DESACTIVADO.";
        });
        _toolTip.SetToolTip(_btnSnap, "Imán / Snap al cabezal y notas vecinas [N] (mantén Alt para mover libre)");
        x += 41;

        _btnFollow = MakeSmallBtn(toolPanel, "Seguir", x, btnTop, 44, 24, Color.FromArgb(36, 76, 132), delegate
        {
            FollowPlayhead = !FollowPlayhead;
            _btnFollow.BackColor = FollowPlayhead ? Color.FromArgb(36, 76, 132) : Color.FromArgb(42, 44, 56);
            statusBar.Text = FollowPlayhead ? "  Seguir cabezal ACTIVADO." : "  Seguir cabezal DESACTIVADO (vista fija al reproducir).";
        });
        _toolTip.SetToolTip(_btnFollow, "Seguir automáticamente el cabezal durante la reproducción");
        x += 47;

        _btnVoice = MakeSmallBtn(toolPanel, "Voz ON", x, btnTop, 50, 24, Color.FromArgb(110, 40, 160), delegate
        {
            _voiceFilter = !_voiceFilter;
            _btnVoice.BackColor = _voiceFilter ? Color.FromArgb(110, 40, 160) : Color.FromArgb(38, 28, 55);
            _btnVoice.Text      = _voiceFilter ? "Voz ON" : "Voz";
            WaveformPeaks = null;
            tlCanvas.Invalidate();
            if (_currentMedia.Length > 0) StartWaveform(_currentMedia);
        });
        x += 54;

        var saveBtn = addBtn("✓ Guardar", 68, delegate { SaveTxt(); });
        saveBtn.BackColor = Color.FromArgb(28, 92, 52);

        var openFolderBtn = addBtn("Carpeta", 58, delegate { BrowseAndOpenSongFolder(); });
        openFolderBtn.BackColor = Color.FromArgb(36, 74, 128);
        _toolTip.SetToolTip(openFolderBtn, "Abrir la carpeta de una canción UltraStar ya existente (también puedes arrastrar la carpeta aquí)");

        var loadTxtBtn = addBtn("TXT", 38, delegate
        {
            using (var dlg = new OpenFileDialog
            {
                Title = "Seleccionar TXT de karaoke",
                Filter = "UltraStar TXT|*.txt",
                InitialDirectory = _lastFolder
            })
            {
                if (dlg.ShowDialog() == DialogResult.OK)
                    SwitchToTxt(dlg.FileName);
            }
        });
        _toolTip.SetToolTip(loadTxtBtn, "Abrir un archivo .txt UltraStar directamente");

        x += 4;
        addBtn("FRASES ▾", 70, delegate { TogglePhrasePanel(); });

        phraseEditor = new RichTextBox
        {
            Left = 0, Height = 120,
            Multiline = true, ScrollBars = RichTextBoxScrollBars.Both, WordWrap = false,
            BackColor = Color.FromArgb(14, 22, 40), ForeColor = Color.FromArgb(210, 235, 255),
            Font = new Font("Segoe UI", 10.5f), BorderStyle = BorderStyle.FixedSingle,
            HideSelection = false, ReadOnly = false, TabStop = true, Visible = false
        };
        EventHandler syncFromEditor = delegate
        {
            if (_syncingSelection || Song == null || _noteCharRanges == null || _noteCharRanges.Count == 0) return;
            int pos = phraseEditor.SelectionStart;
            for (int ni = 0; ni < _noteCharRanges.Count && ni < Song.Notes.Count; ni++)
            {
                if (pos >= _noteCharRanges[ni][0] && pos < _noteCharRanges[ni][1])
                {
                    _syncingSelection = true;
                    SelectedNote = Song.Notes[ni];
                    SelectedNotes.Clear();
                    SelectedNotes.Add(Song.Notes[ni]);
                    UpdateInspector();
                    double nb = Song.Notes[ni].Beat;
                    double vb = VisibleBeats();
                    if (nb < ScrollBeat || nb > ScrollBeat + vb * 0.85)
                    {
                        ScrollBeat = ClampScroll(nb - vb * 0.3);
                        UpdateScrollBar();
                    }
                    tlCanvas.Invalidate();
                    _syncingSelection = false;
                    break;
                }
            }
        };
        phraseEditor.Click += delegate { phraseEditor.ReadOnly = false; };
        phraseEditor.Enter += delegate { phraseEditor.ReadOnly = false; };
        phraseEditor.MouseUp += delegate { syncFromEditor(phraseEditor, EventArgs.Empty); };
        phraseEditor.KeyUp += delegate(object _ks, KeyEventArgs _ke)
        {
            syncFromEditor(phraseEditor, EventArgs.Empty);
            if (_ke.Control && _ke.KeyCode == Keys.Enter && !_syncingSelection)
                RebuildPhrasesFromEditor();
        };
    }

    bool _phrasePanelVisible = false;
    void TogglePhrasePanel()
    {
        _phrasePanelVisible = !_phrasePanelVisible;
        if (_phrasePanelVisible)
        {
            if (phraseEditor != null)
            {
                if (phraseEditor.Parent == null) mainPanel.Controls.Add(phraseEditor);
                if (_phraseSplitter.Parent == null) mainPanel.Controls.Add(_phraseSplitter);
                phraseEditor.Visible = true;
                phraseEditor.ReadOnly = _isPlaying;
                RefreshPhraseEditor();
                phraseEditor.DeselectAll();
                phraseEditor.Focus();
            }
        }
        else if (phraseEditor != null)
        {
            phraseEditor.Visible = false;
        }
        RelayoutMain();
    }

    // ── Load song ─────────────────────────────────────────────────────────────

    public static string PickTxtInFolder(string folder, IWin32Window owner)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return "";
        var txts = UltraStarUtils.FindUltraStarTxtsInFolder(folder);
        if (txts.Length == 1) return txts[0];

        var choices = new List<KeyValuePair<string, string>>();
        if (txts.Length > 1)
        {
            foreach (var t in txts)
                choices.Add(new KeyValuePair<string, string>(Path.GetFileName(t), t));
        }
        else
        {
            // Revisar subcarpetas de nivel 1 por si el usuario seleccionó la carpeta raíz de canciones
            string[] subDirs;
            try { subDirs = Directory.GetDirectories(folder); }
            catch { subDirs = new string[0]; }
            Array.Sort(subDirs, StringComparer.OrdinalIgnoreCase);
            foreach (var sd in subDirs)
            {
                var subTxts = UltraStarUtils.FindUltraStarTxtsInFolder(sd);
                if (subTxts.Length > 0)
                {
                    string label = Path.GetFileName(sd) + "   (" + Path.GetFileName(subTxts[0]) + ")";
                    choices.Add(new KeyValuePair<string, string>(label, subTxts[0]));
                }
            }
        }

        if (choices.Count == 0)
        {
            MessageBox.Show(owner,
                "No se encontró ningún archivo TXT UltraStar válido en:\n" + folder
                + "\n\nAsegúrate de elegir la carpeta de una canción que contenga su archivo .txt.",
                "Sin TXT UltraStar en la carpeta", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return "";
        }

        if (choices.Count == 1) return choices[0].Value;

        using (var dlg = new Form())
        {
            dlg.Text = txts.Length > 1
                ? "Elige el archivo TXT de la canción"
                : "Elige una canción de la carpeta (" + choices.Count + " encontradas)";
            dlg.Width = 540;
            dlg.Height = 400;
            dlg.StartPosition = FormStartPosition.CenterParent;
            dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
            dlg.MaximizeBox = false;
            dlg.MinimizeBox = false;
            dlg.BackColor = Color.FromArgb(18, 21, 30);
            dlg.ForeColor = Color.FromArgb(232, 238, 248);
            dlg.Font = new Font("Segoe UI", 9.5f);

            var lb = new Label
            {
                Text = txts.Length > 1
                    ? "Se encontraron varios TXT UltraStar en esta carpeta. Elige cuál abrir:"
                    : "Seleccionaste una carpeta con varias canciones. Haz doble clic en la que quieres editar:",
                Left = 14, Top = 12, Width = 496, Height = 24,
                ForeColor = Color.FromArgb(165, 195, 230)
            };
            dlg.Controls.Add(lb);

            var list = new ListBox
            {
                Left = 14, Top = 40, Width = 496, Height = 272,
                BackColor = Color.FromArgb(12, 14, 21),
                ForeColor = Color.FromArgb(235, 242, 255),
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Segoe UI", 9.5f)
            };
            foreach (var c in choices) list.Items.Add(c.Key);
            list.SelectedIndex = 0;
            list.DoubleClick += delegate { if (list.SelectedIndex >= 0) { dlg.DialogResult = DialogResult.OK; dlg.Close(); } };
            dlg.Controls.Add(list);

            var okBtn = new Button
            {
                Text = "Abrir en Editor", Left = 304, Top = 322, Width = 126, Height = 30,
                FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(36, 92, 178), ForeColor = Color.White,
                DialogResult = DialogResult.OK
            };
            okBtn.FlatAppearance.BorderSize = 0;
            var cancelBtn = new Button
            {
                Text = "Cancelar", Left = 436, Top = 322, Width = 74, Height = 30,
                FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(44, 48, 62), ForeColor = Color.White,
                DialogResult = DialogResult.Cancel
            };
            cancelBtn.FlatAppearance.BorderSize = 0;
            dlg.Controls.Add(okBtn);
            dlg.Controls.Add(cancelBtn);
            dlg.AcceptButton = okBtn;
            dlg.CancelButton = cancelBtn;

            if (dlg.ShowDialog(owner) == DialogResult.OK && list.SelectedIndex >= 0)
                return choices[list.SelectedIndex].Value;
        }
        return "";
    }

    void BrowseAndOpenSongFolder()
    {
        using (var dlg = new FolderBrowserDialog())
        {
            dlg.Description = "Selecciona la carpeta de una canción UltraStar ya existente para editarla";
            dlg.ShowNewFolderButton = false;
            string startDir = !string.IsNullOrEmpty(_lastFolder) && Directory.Exists(_lastFolder)
                ? _lastFolder
                : Path.GetDirectoryName(txtPath);
            if (!string.IsNullOrEmpty(startDir) && Directory.Exists(startDir))
                dlg.SelectedPath = startDir;
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            OpenSongFromFolder(dlg.SelectedPath);
        }
    }

    void OpenSongFromFolder(string folder)
    {
        string foundTxt = PickTxtInFolder(folder, this);
        if (string.IsNullOrEmpty(foundTxt)) return;
        SwitchToTxt(foundTxt);
    }

    void SwitchToTxt(string newTxtPath)
    {
        if (string.IsNullOrEmpty(newTxtPath) || !File.Exists(newTxtPath)) return;
        txtPath = newTxtPath;
        _lastFolder = Path.GetDirectoryName(newTxtPath);
        LoadSong();
        if (OnSongChanged != null)
        {
            try { OnSongChanged(newTxtPath); } catch { }
        }
    }

    void LoadSong()
    {
        StopMpv();
        _undoStack.Clear();
        SelectedNote = null;
        SelectedNotes.Clear();
        AudioDurationSec = 0;
        TrimStartSec = -1;
        TrimEndSec = -1;
        UpdateTrimUi();
        _userAdjustedZoom = false;
        if (!File.Exists(txtPath)) { statusBar.Text = "  Error: no existe " + txtPath; return; }
        _lastFolder = Path.GetDirectoryName(txtPath);
        Song = ParseTxt(txtPath);
        if (Song == null) { statusBar.Text = "  Error al leer TXT (o sin notas)."; return; }
        Text = "UltraStage Song Creator — " + Song.Artist + " - " + Song.Title;
        statusBar.Text = "  " + Song.Artist + " — " + Song.Title
            + "   |   BPM: " + Song.Bpm.ToString("0.##", CultureInfo.InvariantCulture)
            + "   GAP: " + Song.GapMs.ToString("0", CultureInfo.InvariantCulture) + " ms"
            + "   Notas: " + Song.Notes.Count + "   Frases: " + Song.Phrases.Count
            + (Song.WasRelative ? "   [Convertido de #RELATIVE:YES]" : "");
        UpdateInspector();
        FitAll();
        StartDualPlayback();
        RefreshPhraseEditor();
        tlCanvas.Invalidate();
    }

    TLSong ParseTxt(string path)
    {
        var s = new TLSong();
        int pi = 0;
        bool phraseHasNotes = false;
        bool isRelative = false;
        int relOffset = 0;
        foreach (var raw in UltraStarUtils.ReadAllLinesSmart(path))
        {
            var line = raw.TrimEnd();
            if (line.Length == 0) continue;
            if (line[0] == '#')
            {
                if (line.StartsWith("#RELATIVE:", StringComparison.OrdinalIgnoreCase))
                {
                    string rv = line.Substring(10).Trim();
                    if (rv.Equals("YES", StringComparison.OrdinalIgnoreCase) || rv == "1" || rv.Equals("TRUE", StringComparison.OrdinalIgnoreCase))
                    {
                        isRelative = true;
                        s.WasRelative = true;
                        continue; // No copiar #RELATIVE:YES al header para guardar en formato absoluto estándar
                    }
                }
                s.RawHeader.Add(line);
                if (line.StartsWith("#TITLE:", StringComparison.OrdinalIgnoreCase))        s.Title        = line.Substring(7).Trim();
                if (line.StartsWith("#ARTIST:", StringComparison.OrdinalIgnoreCase))       s.Artist       = line.Substring(8).Trim();
                if (line.StartsWith("#MP3:", StringComparison.OrdinalIgnoreCase))          s.Mp3          = line.Substring(5).Trim();
                if (line.StartsWith("#AUDIO:", StringComparison.OrdinalIgnoreCase))        s.Audio        = line.Substring(7).Trim();
                if (line.StartsWith("#VIDEO:", StringComparison.OrdinalIgnoreCase))        s.Video        = line.Substring(7).Trim();
                if (line.StartsWith("#VOCALS:", StringComparison.OrdinalIgnoreCase))       s.Vocals       = line.Substring(8).Trim();
                if (line.StartsWith("#INSTRUMENTAL:", StringComparison.OrdinalIgnoreCase)) s.Instrumental = line.Substring(14).Trim();
                if (line.StartsWith("#COVER:", StringComparison.OrdinalIgnoreCase))        s.Cover        = line.Substring(7).Trim();
                if (line.StartsWith("#BPM:", StringComparison.OrdinalIgnoreCase))          s.Bpm          = UltraStarUtils.ParseDouble(line.Substring(5), 300);
                if (line.StartsWith("#GAP:", StringComparison.OrdinalIgnoreCase))          s.GapMs        = UltraStarUtils.ParseDouble(line.Substring(5), 0);
                if (line.StartsWith("#VIDEOGAP:", StringComparison.OrdinalIgnoreCase))     s.VideoGap     = UltraStarUtils.ParseDouble(line.Substring(10), 0);
                if (line.StartsWith("#SOURCE:", StringComparison.OrdinalIgnoreCase))       s.Source       = line.Substring(8).Trim();
            }
            else if (line[0] == '-')
            {
                if (isRelative)
                {
                    var rp = line.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    int step = 0;
                    if (rp.Length >= 3) Int32.TryParse(rp[2], out step);
                    else if (rp.Length >= 2) Int32.TryParse(rp[1], out step);
                    relOffset += step;
                }
                if (phraseHasNotes) { pi++; phraseHasNotes = false; }
            }
            else if (UltraStarUtils.IsNoteLine(line))
            {
                var p = line.Split(new char[] { ' ' }, 5);
                if (p.Length >= 4)
                {
                    int beat = 0, dur = 1, pitch = 0;
                    Int32.TryParse(p[1], out beat);
                    Int32.TryParse(p[2], out dur);
                    Int32.TryParse(p[3], out pitch);
                    if (isRelative) beat += relOffset;
                    s.Notes.Add(new TLNote
                    {
                        Type = p[0],
                        Beat = beat,
                        Duration = Math.Max(1, dur),
                        Pitch = pitch,
                        Text = p.Length >= 5 ? p[4] : "",
                        PhraseIndex = pi
                    });
                    phraseHasNotes = true;
                }
            }
        }
        if (s.Notes.Count == 0) return null;
        s.RebuildPhrases();
        return s;
    }

    // ── Media discovery ───────────────────────────────────────────────────────

    string FindVocals()
    {
        var folder = Path.GetDirectoryName(txtPath);
        if (folder == null) return "";
        if (Song != null && !string.IsNullOrEmpty(Song.Vocals))
        {
            var fromHdr = UltraStarUtils.FindFileInFolderSmart(folder, Song.Vocals);
            if (fromHdr.Length > 0) return fromHdr;
        }
        foreach (var name in new[] { "vocals_voiceoff.mp3", "vocals.mp3", "vocals.wav", "vocals.ogg" })
        {
            var p = Path.Combine(folder, name);
            if (File.Exists(p)) return p;
        }
        foreach (var pat in new[] { "*[Vocals]*.mp3", "*[Vocals]*.ogg", "*[Vocals]*.wav" })
        {
            try
            {
                var f = Directory.GetFiles(folder, pat);
                if (f.Length > 0) return f[0];
            }
            catch { }
        }
        return "";
    }

    string FindInstrumental()
    {
        var folder = Path.GetDirectoryName(txtPath);
        if (folder == null) return "";
        if (Song != null && !string.IsNullOrEmpty(Song.Instrumental))
        {
            var fromHdr = UltraStarUtils.FindFileInFolderSmart(folder, Song.Instrumental);
            if (fromHdr.Length > 0) return fromHdr;
        }
        foreach (var name in new[] { "instrumental_voiceoff.mp3", "instrumental.mp3", "instrumental.wav", "instrumental.ogg", "no_vocals.wav" })
        {
            var p = Path.Combine(folder, name);
            if (File.Exists(p)) return p;
        }
        foreach (var pat in new[] { "*[Instrumental]*.mp3", "*[Instrumental]*.ogg", "*[Instrumental]*.wav" })
        {
            try
            {
                var f = Directory.GetFiles(folder, pat);
                if (f.Length > 0) return f[0];
            }
            catch { }
        }
        return "";
    }

    string FindAudioFile()
    {
        var folder = Path.GetDirectoryName(txtPath);
        if (folder == null) return "";
        if (Song != null)
        {
            foreach (var name in new string[] { Song.Mp3, Song.Audio })
            {
                var found = UltraStarUtils.FindFileInFolderSmart(folder, name);
                if (found.Length > 0) return found;
            }
        }
        foreach (var ext in new[] { "*.mp3", "*.ogg", "*.m4a", "*.wav", "*.flac", "*.aac" })
        {
            try
            {
                var files = Directory.GetFiles(folder, ext);
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                foreach (var f in files)
                {
                    string n = Path.GetFileName(f);
                    if (n.IndexOf("voiceoff", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    if (n.IndexOf("[Vocals]", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    if (n.IndexOf("[Instrumental]", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    if (n.Equals("vocals.mp3", StringComparison.OrdinalIgnoreCase) || n.Equals("instrumental.mp3", StringComparison.OrdinalIgnoreCase)) continue;
                    return f;
                }
            }
            catch { }
        }
        return "";
    }

    string FindVideoFile()
    {
        var folder = Path.GetDirectoryName(txtPath);
        if (folder == null) return "";
        if (Song != null && !string.IsNullOrEmpty(Song.Video))
        {
            var found = UltraStarUtils.FindFileInFolderSmart(folder, Song.Video);
            if (found.Length > 0) return found;
        }
        foreach (var ext in new[] { "*.mp4", "*.mkv", "*.avi", "*.webm", "*.mpg", "*.mov" })
        {
            try
            {
                var f = Directory.GetFiles(folder, ext);
                if (f.Length > 0) return f[0];
            }
            catch { }
        }
        return "";
    }

    // ── Waveform & mpv playback ───────────────────────────────────────────────

    void StartWaveform(string media)
    {
        var baseDir = AppDomain.CurrentDomain.BaseDirectory;
        var parentDir = Path.GetFullPath(Path.Combine(baseDir, ".."));
        string ffmpeg = "";
        string[] ffCandidates = {
            Path.Combine(baseDir, "ffmpeg.exe"),
            Path.Combine(baseDir, "tools", "ffmpeg.exe"),
            Path.Combine(baseDir, "dist", "ffmpeg.exe"),
            Path.Combine(parentDir, "tools", "ffmpeg.exe"),
            Path.Combine(Environment.CurrentDirectory, "tools", "ffmpeg.exe"),
            Path.Combine(Environment.CurrentDirectory, "ffmpeg.exe")
        };
        foreach (var cand in ffCandidates)
            if (File.Exists(cand)) { ffmpeg = cand; break; }
        if (ffmpeg.Length == 0)
        {
            if (!IsDisposed) BeginInvoke((Action)delegate
            {
                statusBar.Cursor = Cursors.Hand;
                statusBar.Text = "  ⚠ Falta ffmpeg.exe (sin forma de onda) — haz clic aquí para descargar herramientas";
            });
            return;
        }
        var raw = Path.Combine(Path.GetTempPath(), "ks_wv_" + Process.GetCurrentProcess().Id + "_" + Environment.TickCount + ".raw");
        bool vf = _voiceFilter;
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                string ar = vf ? "8000" : "400";
                var psi = new ProcessStartInfo(ffmpeg, "-y -i \"" + media + "\" -f s16le -ar " + ar + " -ac 1 \"" + raw + "\"")
                { UseShellExecute = false, CreateNoWindow = true };
                var p = Process.Start(psi);
                if (p != null) p.WaitForExit(60000);
                if (!File.Exists(raw)) return;
                var bytes = File.ReadAllBytes(raw);
                try { File.Delete(raw); } catch { }
                var smp = new short[bytes.Length / 2];
                Buffer.BlockCopy(bytes, 0, smp, 0, bytes.Length);
                if (vf)
                {
                    float aHP = 0.810f, prevX = 0f, prevY = 0f;
                    for (int i = 0; i < smp.Length; i++)
                    {
                        float x = smp[i] / 32768f;
                        float y = aHP * (prevY + x - prevX);
                        prevX = x; prevY = y;
                        smp[i] = (short)Math.Max(-32767, Math.Min(32767, (int)(y * 32768f)));
                    }
                }
                int grp = vf ? 400 : 20;
                var peaks = new float[(smp.Length + grp - 1) / grp];
                for (int i = 0; i < peaks.Length; i++)
                {
                    float mx = 0;
                    int s2 = i * grp, e2 = Math.Min(s2 + grp, smp.Length);
                    for (int j = s2; j < e2; j++) mx = Math.Max(mx, Math.Abs(smp[j] / 32768f));
                    peaks[i] = mx;
                }
                WaveformPeaks = peaks;
                AudioDurationSec = peaks.Length / 20.0;
                if (!IsDisposed) BeginInvoke((Action)delegate
                {
                    if (!_userAdjustedZoom) FitAll();
                    else
                    {
                        ScrollBeat = ClampScroll(ScrollBeat);
                        UpdateScrollBar();
                        if (tlCanvas != null) tlCanvas.Invalidate();
                    }
                });
            }
            catch { }
        });
    }

    void WaitForPipe(string targetPipe, int timeoutMs)
    {
        var start = Environment.TickCount;
        while (Environment.TickCount - start < timeoutMs)
        {
            try { using (var p = new NamedPipeClientStream(".", targetPipe, PipeDirection.Out)) { p.Connect(60); return; } }
            catch { Thread.Sleep(30); }
        }
    }

    double EffectiveVideoGapSec()
    {
        if (Song == null) return 0;
        // En el estándar UltraStar, #VIDEOGAP está en segundos (p. ej. 3.5 o -1.2).
        // Si algún TXT heredado guardó milisegundos grandes (>600), convertirlo automáticamente a segundos.
        double vg = Song.VideoGap;
        if (Math.Abs(vg) > 600.0) vg = vg / 1000.0;
        return vg;
    }

    void StartDualPlayback()
    {
        string voc = FindVocals();
        string inst = FindInstrumental();
        string aud = FindAudioFile();
        string vid = FindVideoFile();

        if (voc.Length == 0 && inst.Length == 0 && aud.Length == 0 && vid.Length == 0)
        {
            statusBar.Text = "  ⚠ No se encontraron archivos de audio/video en la carpeta";
            return;
        }

        // Resolver mpv.exe tambien en tools\ por si se instalo despues de abrir el editor
        if (string.IsNullOrEmpty(mpvPath) || !File.Exists(mpvPath))
        {
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var parentDir = Path.GetFullPath(Path.Combine(baseDir, ".."));
            foreach (var c in new[] {
                Path.Combine(baseDir, "mpv.exe"),
                Path.Combine(baseDir, "tools", "mpv.exe"),
                Path.Combine(parentDir, "tools", "mpv.exe"),
                Path.Combine(Environment.CurrentDirectory, "tools", "mpv.exe")
            })
                if (File.Exists(c)) { mpvPath = c; break; }
        }

        if (string.IsNullOrEmpty(mpvPath) || !File.Exists(mpvPath))
        {
            // Aunque falte mpv.exe, generar igualmente la forma de onda si existe ffmpeg.exe
            string wvMedia = voc.Length > 0 ? voc : (inst.Length > 0 ? inst : (aud.Length > 0 ? aud : vid));
            _currentMedia = wvMedia;
            if (wvMedia.Length > 0) StartWaveform(wvMedia);
            statusBar.Cursor = Cursors.Hand;
            statusBar.Text = "  ⚠ Falta mpv.exe — haz clic aquí para abrir Herramientas y descargar mpv/ffmpeg en 1 clic";
            return;
        }
        statusBar.Cursor = Cursors.Default;

        bool hasStems = (voc.Length > 0 || inst.Length > 0);
        // Canción UltraStar clásica sin stems pero con audio (#MP3/#AUDIO) y video (#VIDEO) distintos:
        bool separateMp3AndVideo = !hasStems && aud.Length > 0 && vid.Length > 0
            && !string.Equals(aud, vid, StringComparison.OrdinalIgnoreCase);

        _usingSingleAudioInInst = separateMp3AndVideo;
        _hasDualStems = hasStems || separateMp3AndVideo;

        string instAudio = hasStems ? inst : (separateMp3AndVideo ? aud : "");
        string vocAudio = hasStems ? voc : "";

        double vidGapSec = EffectiveVideoGapSec();
        string vidStartArg = "";
        if (_hasDualStems && vidGapSec > 0.01)
            vidStartArg = " --start=" + vidGapSec.ToString("0.000", CultureInfo.InvariantCulture);

        string speedArg = " --speed=" + (speedBar.Value / 100.0).ToString("0.00", CultureInfo.InvariantCulture);
        string suffix = "_" + Process.GetCurrentProcess().Id + "_" + Environment.TickCount;

        try
        {
            string baseFlags = " --no-terminal --ao=wasapi,dsound,win32 --audio-exclusive=no" + speedArg;

            string mediaForVideo = vid.Length > 0 ? vid : (aud.Length > 0 ? aud : (instAudio.Length > 0 ? instAudio : vocAudio));
            videoPanel.CreateControl();
            videoPanel.Update();
            Application.DoEvents();
            pipeName = "tled_vid" + suffix;
            mpv = new Process();
            mpv.StartInfo.FileName = mpvPath;
            // Si hay pistas de audio separadas (stems o MP3 externo), el video va mudo; si NO, mediaForVideo reproduce el audio.
            string muteFlag = _hasDualStems ? " --mute=yes" : (" --mute=no --volume=" + volMaster.Value);
            mpv.StartInfo.Arguments = "--wid=" + videoPanel.Handle
                + " --input-ipc-server=\"\\\\.\\pipe\\" + pipeName + "\""
                + " --force-window=yes" + baseFlags + muteFlag
                + " --pause=yes --keep-open=yes" + vidStartArg + " \"" + mediaForVideo + "\"";
            mpv.StartInfo.UseShellExecute = false;
            mpv.StartInfo.CreateNoWindow = true;
            mpv.Start();

            if (instAudio.Length > 0)
            {
                int initInstVol = _usingSingleAudioInInst
                    ? volMaster.Value
                    : (int)(volInst.Value * volMaster.Value / 100.0);
                pipeInst = "tled_inst" + suffix;
                mpvInst = new Process();
                mpvInst.StartInfo.FileName = mpvPath;
                mpvInst.StartInfo.Arguments = "--no-video --vo=null --force-window=no"
                    + " --input-ipc-server=\"\\\\.\\pipe\\" + pipeInst + "\""
                    + baseFlags + " --volume=" + initInstVol
                    + " --pause=yes --keep-open=yes \"" + instAudio + "\"";
                mpvInst.StartInfo.UseShellExecute = false;
                mpvInst.StartInfo.CreateNoWindow = true;
                mpvInst.Start();
            }

            if (vocAudio.Length > 0)
            {
                int initVocVol = (int)(volVoc.Value * volMaster.Value / 100.0);
                pipeVoc = "tled_voc" + suffix;
                mpvVoc = new Process();
                mpvVoc.StartInfo.FileName = mpvPath;
                mpvVoc.StartInfo.Arguments = "--no-video --vo=null --force-window=no"
                    + " --input-ipc-server=\"\\\\.\\pipe\\" + pipeVoc + "\""
                    + baseFlags + " --volume=" + initVocVol
                    + " --pause=yes --keep-open=yes \"" + vocAudio + "\"";
                mpvVoc.StartInfo.UseShellExecute = false;
                mpvVoc.StartInfo.CreateNoWindow = true;
                mpvVoc.Start();
            }

            _currentMedia = vocAudio.Length > 0 ? vocAudio : (instAudio.Length > 0 ? instAudio : mediaForVideo);
            WaveformPeaks = null;
            if (_currentMedia.Length > 0) StartWaveform(_currentMedia);

            WaitForPipe(pipeName, 3000);
            if (pipeInst.Length > 0) WaitForPipe(pipeInst, 3000);
            if (pipeVoc.Length > 0) WaitForPipe(pipeVoc, 3000);
            Thread.Sleep(200);

            SendMpvSeekTo(0);
            SendMpv("{\"command\":[\"set_property\",\"pause\",false]}");
            _isPlaying = true;
            if (_btnPlay != null) _btnPlay.Text = "⏸ Pausa";
            if (phraseEditor != null && phraseEditor.Visible) phraseEditor.ReadOnly = true;

            string modeInfo = hasStems
                ? " (stems: voz + instrumental)"
                : (separateMp3AndVideo ? " (audio " + Path.GetFileName(aud) + " + video " + Path.GetFileName(vid) + ")" : " (pista única)");
            statusBar.Text = "  ▶ Reproduciendo: " + Path.GetFileName(_currentMedia) + modeInfo;
        }
        catch (Exception ex)
        {
            StopMpv();
            statusBar.Text = "  ⚠ Error al iniciar mpv: " + ex.Message;
        }
    }

    void StopMpv()
    {
        _isPlaying = false;
        if (_btnPlay != null) _btnPlay.Text = "▶ Play";
        if (phraseEditor != null && phraseEditor.Visible) phraseEditor.ReadOnly = false;
        try { if (mpv != null && !mpv.HasExited) mpv.Kill(); } catch { }
        try { if (mpvInst != null && !mpvInst.HasExited) mpvInst.Kill(); } catch { }
        try { if (mpvVoc != null && !mpvVoc.HasExited) mpvVoc.Kill(); } catch { }
        mpv = null; mpvInst = null; mpvVoc = null;
        pipeName = ""; pipeInst = ""; pipeVoc = "";
    }

    void SendMpv(string json)
    {
        SendMpvToPipe(pipeName, json);
        SendMpvToPipe(pipeInst, json);
        SendMpvToPipe(pipeVoc, json);
    }

    void SendMpvToPipe(string targetPipe, string json)
    {
        if (string.IsNullOrEmpty(targetPipe)) return;
        try
        {
            using (var p = new NamedPipeClientStream(".", targetPipe, PipeDirection.Out))
            {
                p.Connect(80);
                var b = Encoding.UTF8.GetBytes(json + "\n");
                p.Write(b, 0, b.Length);
            }
        }
        catch { }
    }

    void SendMpvSeekTo(double audioSec)
    {
        if (audioSec < 0) audioSec = 0;
        string audioCmd = "{\"command\":[\"set_property\",\"time-pos\","
            + audioSec.ToString("0.000", CultureInfo.InvariantCulture) + "]}";
        if (_hasDualStems)
        {
            double vidSec = Math.Max(0.0, audioSec + EffectiveVideoGapSec());
            string vidCmd = "{\"command\":[\"set_property\",\"time-pos\","
                + vidSec.ToString("0.000", CultureInfo.InvariantCulture) + "]}";
            SendMpvToPipe(pipeInst, audioCmd);
            SendMpvToPipe(pipeVoc, audioCmd);
            SendMpvToPipe(pipeName, vidCmd);
        }
        else
        {
            SendMpvToPipe(pipeName, audioCmd);
        }
    }

    void SendMpvSeekRelative(double deltaSec)
    {
        double cur = QueryMpvTime();
        if (cur < 0) cur = CurrentSec;
        SendMpvSeekTo(Math.Max(0, cur + deltaSec));
    }

    void SyncDualTracksNow()
    {
        if (!_hasDualStems) return;
        string master = !string.IsNullOrEmpty(pipeInst) ? pipeInst : (!string.IsNullOrEmpty(pipeVoc) ? pipeVoc : pipeName);
        double masterT = QueryMpvTime(master);
        if (masterT < 0) return;
        string posStr = masterT.ToString("0.000", CultureInfo.InvariantCulture);
        if (!string.IsNullOrEmpty(pipeVoc) && pipeVoc != master)
        {
            double tv = QueryMpvTime(pipeVoc);
            if (tv >= 0 && Math.Abs(tv - masterT) > 0.08)
                SendMpvToPipe(pipeVoc, "{\"command\":[\"set_property\",\"time-pos\"," + posStr + "]}");
        }
        if (!string.IsNullOrEmpty(pipeName) && pipeName != master)
        {
            double expectedVid = Math.Max(0.0, masterT + EffectiveVideoGapSec());
            double tvid = QueryMpvTime(pipeName);
            if (tvid >= 0 && Math.Abs(tvid - expectedVid) > 0.14)
                SendMpvToPipe(pipeName, "{\"command\":[\"set_property\",\"time-pos\"," + expectedVid.ToString("0.000", CultureInfo.InvariantCulture) + "]}");
        }
    }

    double QueryMpvTime()
    {
        if (!string.IsNullOrEmpty(pipeInst))
        {
            double t = QueryMpvTime(pipeInst);
            if (t >= 0) return t;
        }
        if (!string.IsNullOrEmpty(pipeVoc))
        {
            double t = QueryMpvTime(pipeVoc);
            if (t >= 0) return t;
        }
        return QueryMpvTime(pipeName);
    }

    double QueryMpvTime(string pipe)
    {
        if (string.IsNullOrEmpty(pipe)) return -1;
        try
        {
            using (var p = new NamedPipeClientStream(".", pipe, PipeDirection.InOut))
            {
                p.Connect(50);
                var b = Encoding.UTF8.GetBytes("{\"command\":[\"get_property\",\"time-pos\"],\"request_id\":1}\n");
                p.Write(b, 0, b.Length);
                p.Flush();
                var buf = new byte[4096];
                int n = p.Read(buf, 0, buf.Length);
                var m = Regex.Match(Encoding.UTF8.GetString(buf, 0, n), "\"data\"\\s*:\\s*([0-9.]+)");
                if (m.Success)
                {
                    double v;
                    if (Double.TryParse(m.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out v))
                        return v;
                }
            }
        }
        catch { }
        return -1;
    }

    // ── Timer ─────────────────────────────────────────────────────────────────

    void TimerTick(object sender, EventArgs e)
    {
        if (tlCanvas != null) tlCanvas.Invalidate();
        if (navBar != null) navBar.Invalidate();

        if (_isPlaying && _hasDualStems)
        {
            _syncTickCounter++;
            if (_syncTickCounter >= 35) { _syncTickCounter = 0; SyncDualTracksNow(); }
        }

        var sec = QueryMpvTime();
        if (sec < 0) return;
        if (sec < 0) sec = 0;
        CurrentSec = sec;

        if (_lbTimecode != null)
            _lbTimecode.Text = FormatTimecode(sec);

        if (Song != null)
        {
            double pb = Song.SecToBeat(sec);
            double vb = VisibleBeats();
            if (_isPlaying && FollowPlayhead && (pb < ScrollBeat || pb > ScrollBeat + vb * 0.85))
            {
                ScrollBeat = ClampScroll(pb - vb * 0.15);
                UpdateScrollBar();
            }
            UpdateLyricsBar(sec);
            UpdatePhraseEditorColors();
        }
        string info = "  " + FormatTime(sec);
        int nsel = SelectedNotes.Count;
        if (nsel > 1)
            info += "   |   " + nsel + " notas  (arrastra el cuadro o la frase para mover, Shift+←/→ paso fino, ↑/↓ tono, Esc deseleccionar)";
        else if (SelectedNote != null)
            info += "   |   beat=" + SelectedNote.Beat + " dur=" + SelectedNote.Duration
                  + " tono=" + SelectedNote.Pitch + " (" + UltraStarUtils.PitchToNoteName(SelectedNote.Pitch) + ")"
                  + "  \"" + SelectedNote.Text + "\"   |   Doble clic = editar texto  |  S = cortar en cabezal";
        else
            info += "   |   Rueda en regla o arrastra ↑↓ en regla = Zoom  |  Minimapa inferior = Zoom/Pan  |  Clic der. clip = menú";
        statusBar.Text = info;
    }

    public string FormatTimecode(double sec)
    {
        if (sec < 0) sec = 0;
        int m = (int)(sec / 60);
        int s2 = (int)(sec % 60);
        int d = (int)((sec - Math.Floor(sec)) * 10);
        return m.ToString("00") + ":" + s2.ToString("00") + "." + d;
    }

    List<TLNote> GetPhraseNotes(int phraseIdx)
    {
        var list = new List<TLNote>();
        if (Song == null) return list;
        foreach (var n in Song.Notes)
            if (n.PhraseIndex == phraseIdx) list.Add(n);
        return list;
    }

    void UpdateLyricsBar(double sec)
    {
        if (Song == null) { lyricsBar.SetIdle("♪"); return; }
        double beat = Song.SecToBeat(sec);
        int curPhrase = -1;
        foreach (var p in Song.Phrases)
        {
            if (beat >= p.StartBeat - 2 && beat <= p.EndBeat + 4) { curPhrase = p.Index; break; }
        }
        if (curPhrase < 0)
        {
            foreach (var p in Song.Phrases)
                if (p.StartBeat > beat && p.StartBeat < beat + 12) { curPhrase = p.Index; break; }
        }
        if (curPhrase < 0) { lyricsBar.SetIdle("♪"); return; }

        lyricsBar.SetPhrases(GetPhraseNotes(curPhrase), GetPhraseNotes(curPhrase + 1), Song, sec);
        if (DisplayPhrase != curPhrase) { DisplayPhrase = curPhrase; if (tlCanvas != null) tlCanvas.Invalidate(); }
    }

    // ── Zoom / scroll ─────────────────────────────────────────────────────────

    public double MinTimelineBeat()
    {
        if (Song == null) return 0.0;
        return Math.Min(0.0, Song.SecToBeat(0.0));
    }

    public double MaxTimelineBeat()
    {
        if (Song == null) return 200.0;
        double endBeat = Song.TotalBeats;
        if (AudioDurationSec > 0)
            endBeat = Math.Max(endBeat, Song.SecToBeat(AudioDurationSec));
        return Math.Max(MinTimelineBeat() + 16.0, endBeat);
    }

    public double MinZoomPpb()
    {
        double span = Math.Max(16.0, MaxTimelineBeat() - MinTimelineBeat());
        int w = (tlCanvas != null && tlCanvas.Width > 0) ? tlCanvas.Width : 1200;
        return Math.Max(0.15, Math.Min(4.0, (double)w / span));
    }

    public double MaxZoomPpb() { return 120.0; }

    public double ClampScroll(double sb)
    {
        double minB = MinTimelineBeat();
        double maxStart = Math.Max(minB, MaxTimelineBeat() - VisibleBeats());
        return Math.Max(minB, Math.Min(maxStart, sb));
    }

    public void MarkUserZoom() { _userAdjustedZoom = true; }

    public double VisibleBeats()
    {
        if (tlCanvas == null) return 200;
        return tlCanvas.Width / Math.Max(0.01, PixPerBeat);
    }

    public void ZoomAtBeat(double anchorBeat, double anchorPx, double newPpb)
    {
        _userAdjustedZoom = true;
        PixPerBeat = Math.Max(MinZoomPpb(), Math.Min(MaxZoomPpb(), newPpb));
        if (Song != null) ScrollBeat = ClampScroll(anchorBeat - anchorPx / PixPerBeat);
        UpdateScrollBar();
        if (tlCanvas != null) tlCanvas.Invalidate();
    }

    public void ZoomAnchoredPlayhead(double newPpb)
    {
        if (Song == null || tlCanvas == null) { SetZoom(newPpb); return; }
        double pb = Song.SecToBeat(CurrentSec);
        double vb = VisibleBeats();
        double anchorBeat, anchorPx;
        if (pb >= ScrollBeat && pb <= ScrollBeat + vb)
        {
            anchorBeat = pb;
            anchorPx = (pb - ScrollBeat) * PixPerBeat;
        }
        else
        {
            anchorBeat = ScrollBeat + vb * 0.5;
            anchorPx = tlCanvas.Width * 0.5;
        }
        ZoomAtBeat(anchorBeat, anchorPx, newPpb);
    }

    public void SetViewportBeats(double startBeat, double endBeat)
    {
        if (Song == null || tlCanvas == null) return;
        _userAdjustedZoom = true;
        double minB = MinTimelineBeat();
        double maxB = MaxTimelineBeat();
        int w = Math.Max(100, tlCanvas.Width);
        double minSpan = Math.Max(4.0, w / MaxZoomPpb());
        double maxSpan = Math.Max(minSpan, maxB - minB);

        startBeat = Math.Max(minB, Math.Min(maxB - minSpan, startBeat));
        endBeat = Math.Max(startBeat + minSpan, Math.Min(maxB, endBeat));
        double span = Math.Max(minSpan, Math.Min(maxSpan, endBeat - startBeat));

        PixPerBeat = Math.Max(MinZoomPpb(), Math.Min(MaxZoomPpb(), w / span));
        ScrollBeat = ClampScroll(startBeat);
        UpdateScrollBar();
        tlCanvas.Invalidate();
    }

    public void CenterOnPlayhead()
    {
        if (Song == null) return;
        double pb = Song.SecToBeat(CurrentSec);
        ScrollBeat = ClampScroll(pb - VisibleBeats() * 0.35);
        UpdateScrollBar();
        if (tlCanvas != null) tlCanvas.Invalidate();
    }

    void SetZoom(double ppb)
    {
        ZoomAnchoredPlayhead(ppb);
    }

    public void FitAll()
    {
        if (Song == null || tlCanvas == null) return;
        int w = tlCanvas.Width > 0 ? tlCanvas.Width : 1200;
        double minB = MinTimelineBeat();
        double span = Math.Max(16.0, MaxTimelineBeat() - minB);
        PixPerBeat = Math.Max(0.15, Math.Min(12.0, (double)w / span));
        ScrollBeat = minB;
        UpdateScrollBar();
        tlCanvas.Invalidate();
    }

    public void InvalidateTimeline()
    {
        if (tlCanvas != null) tlCanvas.Invalidate();
        if (navBar != null) navBar.Invalidate();
    }

    public void UpdateScrollBar()
    {
        if (Song == null) return;
        if (_zoomBar != null)
        {
            _syncingZoomBar = true;
            try
            {
                double minP = Math.Max(0.05, MinZoomPpb());
                double maxP = MaxZoomPpb();
                double ratio = Math.Log(Math.Max(minP, PixPerBeat) / minP) / Math.Max(0.01, Math.Log(maxP / minP));
                int v = (int)Math.Round(Math.Max(0, Math.Min(100, ratio * 100.0)));
                if (_zoomBar.Value != v) _zoomBar.Value = v;
                if (_lbZoomPct != null)
                {
                    double mult = PixPerBeat / minP;
                    _lbZoomPct.Text = mult < 10.0 ? mult.ToString("0.0", CultureInfo.InvariantCulture) + "x" : ((int)Math.Round(mult)) + "x";
                }
            }
            finally { _syncingZoomBar = false; }
        }
        if (navBar != null) navBar.Invalidate();
    }

    // ── Save ──────────────────────────────────────────────────────────────────

    void SaveTxt()
    {
        if (Song == null) { statusBar.Text = "  ⚠ No hay canción cargada."; return; }
        try
        {
            Song.Notes.Sort(delegate(TLNote a, TLNote b2) { return a.Beat.CompareTo(b2.Beat); });

            // Si el usuario movio notas hacia la intro (antes de beat 0), recalibrar GAP automaticamente
            int minNoteBeat = 0;
            foreach (var n in Song.Notes)
                if (n.Beat < minNoteBeat) minNoteBeat = n.Beat;
            if (minNoteBeat < 0)
            {
                double shiftMs = minNoteBeat * 15000.0 / Math.Max(1.0, Song.Bpm);
                Song.GapMs = Math.Max(0.0, Song.GapMs + shiftMs);
                int shiftBeats = -minNoteBeat;
                foreach (var n in Song.Notes) n.Beat += shiftBeats;
                ScrollBeat = ClampScroll(ScrollBeat + shiftBeats);
                UpdateInspector();
            }

            Song.RebuildPhrases();

            var sb = new StringBuilder();
            bool wroteBpm = false, wroteGap = false;
            string bpmStr = Song.Bpm.ToString("0.##", CultureInfo.InvariantCulture);
            string gapStr = ((int)Math.Round(Song.GapMs)).ToString(CultureInfo.InvariantCulture);

            foreach (var h in Song.RawHeader)
            {
                if (h.StartsWith("#BPM:", StringComparison.OrdinalIgnoreCase))
                { sb.AppendLine("#BPM:" + bpmStr); wroteBpm = true; }
                else if (h.StartsWith("#GAP:", StringComparison.OrdinalIgnoreCase))
                { sb.AppendLine("#GAP:" + gapStr); wroteGap = true; }
                else sb.AppendLine(h);
            }
            if (!wroteBpm) sb.AppendLine("#BPM:" + bpmStr);
            if (!wroteGap) sb.AppendLine("#GAP:" + gapStr);

            int cp = -1;
            for (int i = 0; i < Song.Notes.Count; i++)
            {
                var n = Song.Notes[i];
                if (cp >= 0 && n.PhraseIndex != cp)
                {
                    int prevEnd = Song.Notes[i - 1].Beat + Song.Notes[i - 1].Duration;
                    int breakBeat = (n.Beat > prevEnd + 1) ? prevEnd + 1 : prevEnd;
                    sb.AppendLine("- " + breakBeat);
                }
                sb.AppendLine(n.Type + " " + Math.Max(0, n.Beat) + " " + Math.Max(1, n.Duration) + " " + n.Pitch + " " + n.Text);
                cp = n.PhraseIndex;
            }
            sb.AppendLine("E");

            string bak = txtPath + ".bak";
            if (File.Exists(txtPath)) File.Copy(txtPath, bak, true);

            File.WriteAllText(txtPath, sb.ToString(), new UTF8Encoding(false));
            statusBar.Text = "  ✓ Guardado correctamente: " + txtPath;
        }
        catch (Exception ex)
        {
            MessageBox.Show("No se pudo guardar el archivo.\n\nRuta: " + txtPath + "\n\nError: " + ex.Message,
                "Error al guardar", MessageBoxButtons.OK, MessageBoxIcon.Error);
            statusBar.Text = "  ✗ Error al guardar.";
        }
    }

    // ── Recorte completo de canción (Audio + Vídeo + Stems + Tiempos TXT) ────

    public double GetSongTotalSec()
    {
        if (AudioDurationSec > 0.5) return AudioDurationSec;
        if (Song != null) return Math.Max(0.0, Song.BeatToSec(MaxTimelineBeat()));
        return 0.0;
    }

    public static string FormatTrimTime(double sec)
    {
        if (sec < 0) sec = 0;
        int m = (int)(sec / 60.0);
        double r = sec - m * 60.0;
        return m + ":" + r.ToString("00.00", CultureInfo.InvariantCulture);
    }

    public void SetTrimStart(double sec)
    {
        if (Song == null || _trimBusy) return;
        double total = GetSongTotalSec();
        if (sec < 0) sec = 0;
        if (total > 0 && sec > total - 2.0) sec = Math.Max(0.0, total - 2.0);
        if (TrimEndSec > 0 && sec > TrimEndSec - 2.0)
            sec = Math.Max(0.0, TrimEndSec - 2.0);
        TrimStartSec = (sec <= 0.05) ? -1 : sec;
        UpdateTrimUi();
        InvalidateTimeline();
    }

    public void SetTrimEnd(double sec)
    {
        if (Song == null || _trimBusy) return;
        double total = GetSongTotalSec();
        if (total > 0 && sec > total) sec = total;
        double minEnd = (TrimStartSec > 0 ? TrimStartSec : 0.0) + 2.0;
        if (sec < minEnd) sec = minEnd;
        if (total > 0 && sec >= total - 0.05)
            TrimEndSec = -1;
        else
            TrimEndSec = sec;
        UpdateTrimUi();
        InvalidateTimeline();
    }

    public void ClearTrimMarkers()
    {
        if (_trimBusy) return;
        TrimStartSec = -1;
        TrimEndSec = -1;
        UpdateTrimUi();
        InvalidateTimeline();
        if (statusBar != null) statusBar.Text = "  Marcas de recorte [ In / Out ] eliminadas.";
    }

    public void UpdateTrimUi()
    {
        bool hasIn = TrimStartSec > 0.05;
        bool hasOut = TrimEndSec > 0.05;
        bool active = (hasIn || hasOut) && !_trimBusy;
        if (_btnTrimApply != null)
        {
            _btnTrimApply.Enabled = active;
            _btnTrimApply.BackColor = active ? Color.FromArgb(196, 78, 34) : Color.FromArgb(54, 46, 56);
        }
        if (_btnTrimClear != null)
        {
            _btnTrimClear.Enabled = active;
            _btnTrimClear.BackColor = active ? Color.FromArgb(92, 42, 48) : Color.FromArgb(50, 44, 54);
        }
        if (_btnTrimIn != null)
        {
            _btnTrimIn.Enabled = !_trimBusy;
            _btnTrimIn.BackColor = hasIn ? Color.FromArgb(24, 138, 118) : Color.FromArgb(20, 96, 86);
        }
        if (_btnTrimOut != null)
        {
            _btnTrimOut.Enabled = !_trimBusy;
            _btnTrimOut.BackColor = hasOut ? Color.FromArgb(190, 96, 26) : Color.FromArgb(142, 76, 24);
        }

        if (active && statusBar != null && Song != null)
        {
            double total = GetSongTotalSec();
            double cIn = hasIn ? TrimStartSec : 0.0;
            double cOut = (hasOut && (total <= 0 || TrimEndSec < total)) ? TrimEndSec : total;
            double newDur = Math.Max(0.0, cOut - cIn);
            double cutTail = (total > cOut) ? (total - cOut) : 0.0;
            statusBar.Text = "  ✂ Recorte: " + FormatTrimTime(cIn) + " -> " + FormatTrimTime(cOut)
                + "  (Nueva duración: " + FormatTrimTime(newDur)
                + " | Quita " + cIn.ToString("0.0", CultureInfo.InvariantCulture) + "s inicio, "
                + cutTail.ToString("0.0", CultureInfo.InvariantCulture) + "s final) — Pulsa '✂ Recortar' para aplicar.";
        }
    }

    string FindFfmpegPath()
    {
        var baseDir = AppDomain.CurrentDomain.BaseDirectory;
        var parentDir = Path.GetFullPath(Path.Combine(baseDir, ".."));
        var candidates = new string[] {
            Path.Combine(baseDir, "ffmpeg.exe"),
            Path.Combine(baseDir, "tools", "ffmpeg.exe"),
            Path.Combine(baseDir, "dist", "ffmpeg.exe"),
            Path.Combine(parentDir, "tools", "ffmpeg.exe"),
            Path.Combine(parentDir, "ffmpeg.exe"),
            Path.Combine(Environment.CurrentDirectory, "ffmpeg.exe"),
            Path.Combine(Environment.CurrentDirectory, "tools", "ffmpeg.exe")
        };
        for (int i = 0; i < candidates.Length; i++)
            if (File.Exists(candidates[i])) return candidates[i];

        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string dir in pathEnv.Split(';'))
        {
            if (string.IsNullOrEmpty(dir)) continue;
            try
            {
                string full = Path.Combine(dir.Trim(), "ffmpeg.exe");
                if (File.Exists(full)) return full;
            }
            catch { }
        }
        return "";
    }

    static bool IsVideoExtension(string ext)
    {
        string e = (ext ?? "").ToLowerInvariant();
        return e == ".mp4" || e == ".mkv" || e == ".avi" || e == ".webm" || e == ".mov" || e == ".mpg" || e == ".mpeg" || e == ".m4v";
    }

    static string RunFfmpegTrim(string ffmpegPath, string srcPath, string dstPath, double startSec, double durSec, bool isVideo, bool fadeIn, bool fadeOut)
    {
        string ext = (Path.GetExtension(srcPath) ?? "").ToLowerInvariant();
        string ss = Math.Max(0.0, startSec).ToString("0.###", CultureInfo.InvariantCulture);
        string tt = Math.Max(0.5, durSec).ToString("0.###", CultureInfo.InvariantCulture);

        string args;
        if (isVideo)
        {
            string vCodec;
            if (ext == ".webm")
                vCodec = "-c:v libvpx -crf 10 -b:v 2M -c:a libopus -b:a 160k";
            else if (ext == ".avi")
                vCodec = "-c:v mpeg4 -qscale:v 3 -c:a libmp3lame -b:a 192k";
            else if (ext == ".mp4" || ext == ".mov" || ext == ".m4v")
                vCodec = "-c:v libx264 -preset fast -crf 20 -pix_fmt yuv420p -c:a aac -b:a 192k -movflags +faststart";
            else
                vCodec = "-c:v libx264 -preset fast -crf 20 -pix_fmt yuv420p -c:a aac -b:a 192k";

            args = "-y -hide_banner -loglevel error -ss " + ss + " -i \"" + srcPath + "\" -t " + tt
                + " -map 0:v:0 -map 0:a? " + vCodec + " \"" + dstPath + "\"";
        }
        else
        {
            var filters = new List<string>();
            if (fadeIn && durSec > 0.2)
                filters.Add("afade=t=in:st=0:d=0.02");
            if (fadeOut && durSec > 0.8)
            {
                double foDur = Math.Min(0.35, durSec * 0.15);
                double foSt = Math.Max(0.0, durSec - foDur);
                filters.Add("afade=t=out:st=" + foSt.ToString("0.###", CultureInfo.InvariantCulture)
                    + ":d=" + foDur.ToString("0.###", CultureInfo.InvariantCulture));
            }
            string afPart = filters.Count > 0 ? (" -af \"" + string.Join(",", filters.ToArray()) + "\"") : "";

            string aCodec;
            if (ext == ".mp3") aCodec = "-c:a libmp3lame -b:a 192k";
            else if (ext == ".wav") aCodec = "-c:a pcm_s16le";
            else if (ext == ".ogg") aCodec = "-c:a libvorbis -q:a 6";
            else if (ext == ".flac") aCodec = "-c:a flac";
            else if (ext == ".m4a" || ext == ".aac") aCodec = "-c:a aac -b:a 192k";
            else aCodec = "-c:a libmp3lame -b:a 192k";

            args = "-y -hide_banner -loglevel error -ss " + ss + " -i \"" + srcPath + "\" -t " + tt
                + " -vn" + afPart + " " + aCodec + " \"" + dstPath + "\"";
        }

        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            Arguments = args,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        using (var p = Process.Start(psi))
        {
            string err = p.StandardError.ReadToEnd();
            p.WaitForExit();
            if (p.ExitCode != 0)
                return string.IsNullOrEmpty(err) ? ("FFmpeg falló con código " + p.ExitCode) : err.Trim();
            if (!File.Exists(dstPath) || new FileInfo(dstPath).Length < 512)
                return "FFmpeg generó un archivo vacío o inválido.";
            return null;
        }
    }

    static void ReplaceFileWithRetry(string tmpPath, string targetPath)
    {
        Exception lastErr = null;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                if (File.Exists(targetPath)) File.Delete(targetPath);
                File.Move(tmpPath, targetPath);
                return;
            }
            catch (Exception ex)
            {
                lastErr = ex;
                Thread.Sleep(200);
            }
        }
        throw lastErr;
    }

    static void ApplyTrimToSongModel(TLSong song, double cutStart, double cutEnd, double origVideoGap, bool videoTrimmed, out int removedNotes, out int keptNotes)
    {
        removedNotes = 0;
        keptNotes = 0;
        if (song == null) return;

        double bpm = Math.Max(1.0, song.Bpm);
        double beatSec = 15.0 / bpm;
        bool anyStartTrimmed = false;
        var surviving = new List<TLNote>();
        var survStart = new List<double>();
        var survEnd = new List<double>();

        for (int i = 0; i < song.Notes.Count; i++)
        {
            var n = song.Notes[i];
            double t0 = song.BeatToSec(n.Beat);
            double t1 = song.BeatToSec(n.Beat + Math.Max(1, n.Duration));
            if (t1 <= cutStart + 0.015 || t0 >= cutEnd - 0.015)
            {
                removedNotes++;
                if (t1 <= cutStart + 0.015) anyStartTrimmed = true;
                continue;
            }
            double nt0 = t0;
            double nt1 = t1;
            if (nt0 < cutStart) { nt0 = cutStart; anyStartTrimmed = true; }
            if (nt1 > cutEnd) { nt1 = cutEnd; }
            if (nt1 - nt0 < beatSec * 0.4) nt1 = nt0 + beatSec;

            surviving.Add(n);
            survStart.Add(nt0);
            survEnd.Add(nt1);
        }

        keptNotes = surviving.Count;

        // Caso óptimo: el corte inicial cae dentro del #GAP original y no corta ninguna nota al inicio => 0 error de cuantización
        if (!anyStartTrimmed && cutStart * 1000.0 <= song.GapMs + 0.5)
        {
            song.GapMs = Math.Max(0.0, song.GapMs - cutStart * 1000.0);
            for (int i = 0; i < surviving.Count; i++)
            {
                double origEnd = song.BeatToSec(surviving[i].Beat + surviving[i].Duration);
                if (origEnd > cutEnd - cutStart)
                {
                    int newDur = Math.Max(1, (int)Math.Round((survEnd[i] - survStart[i]) / beatSec));
                    surviving[i].Duration = newDur;
                }
            }
            song.Notes = surviving;
        }
        else
        {
            // Recalibración exacta desde la primera nota superviviente
            double newGapMs = 0.0;
            if (surviving.Count > 0)
                newGapMs = Math.Max(0.0, (survStart[0] - cutStart) * 1000.0);

            song.GapMs = newGapMs;
            int prevEndBeat = 0;
            for (int i = 0; i < surviving.Count; i++)
            {
                double relStartSec = Math.Max(0.0, (survStart[i] - cutStart) - (newGapMs / 1000.0));
                double durSec = Math.Max(beatSec, survEnd[i] - survStart[i]);
                int newBeat = Math.Max(0, (int)Math.Round(relStartSec / beatSec));
                if (i > 0 && newBeat < prevEndBeat) newBeat = prevEndBeat;
                int newDur = Math.Max(1, (int)Math.Round(durSec / beatSec));
                surviving[i].Beat = newBeat;
                surviving[i].Duration = newDur;
                prevEndBeat = newBeat + newDur;
            }
            song.Notes = surviving;
        }

        // Actualizar encabezados #VIDEOGAP / eliminar #START y #END obsoletos
        double newVideoGap = origVideoGap;
        if (videoTrimmed)
            newVideoGap = (cutStart + origVideoGap < 0.0) ? (cutStart + origVideoGap) : 0.0;

        song.VideoGap = newVideoGap;
        var cleanHeaders = new List<string>();
        bool wroteVideoGap = false;
        for (int i = 0; i < song.RawHeader.Count; i++)
        {
            string h = song.RawHeader[i];
            if (h.StartsWith("#START:", StringComparison.OrdinalIgnoreCase) ||
                h.StartsWith("#END:", StringComparison.OrdinalIgnoreCase))
                continue;
            if (h.StartsWith("#VIDEOGAP:", StringComparison.OrdinalIgnoreCase))
            {
                if (Math.Abs(newVideoGap) > 0.005)
                    cleanHeaders.Add("#VIDEOGAP:" + newVideoGap.ToString("0.###", CultureInfo.InvariantCulture));
                wroteVideoGap = true;
                continue;
            }
            cleanHeaders.Add(h);
        }
        if (!wroteVideoGap && Math.Abs(newVideoGap) > 0.005)
            cleanHeaders.Add("#VIDEOGAP:" + newVideoGap.ToString("0.###", CultureInfo.InvariantCulture));
        song.RawHeader = cleanHeaders;
        song.RebuildPhrases();
    }

    sealed class TrimJobItem
    {
        public string Path;
        public string TempPath;
        public string Label;
        public bool IsVideo;
        public double StartSec;
    }

    public void ApplySongTrim()
    {
        if (Song == null || _trimBusy) return;

        double totalSec = GetSongTotalSec();
        if (totalSec <= 3.0)
        {
            MessageBox.Show("No se pudo determinar la duración total de la canción para recortar.",
                "Recortar canción", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        bool hasIn = TrimStartSec > 0.05;
        bool hasOut = TrimEndSec > 0.05 && TrimEndSec < totalSec - 0.05;
        if (!hasIn && !hasOut)
        {
            MessageBox.Show("Coloca primero al menos una marca de recorte:\n\n"
                + "• Pulsa '[ In' (o tecla I) donde quieres que empiece la canción.\n"
                + "• Pulsa 'Out ]' (o tecla O) donde quieres que termine.\n"
                + "• También puedes arrastrar las banderas IN / OUT en la regla.",
                "Sin marcas de recorte", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        double cutStart = hasIn ? TrimStartSec : 0.0;
        double cutEnd = hasOut ? TrimEndSec : totalSec;
        double newDur = cutEnd - cutStart;
        if (newDur < 3.0)
        {
            MessageBox.Show("El tramo seleccionado debe durar al menos 3 segundos.",
                "Tramo demasiado corto", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string ffmpegPath = FindFfmpegPath();
        if (string.IsNullOrEmpty(ffmpegPath))
        {
            var rTool = MessageBox.Show(
                "Se necesita ffmpeg.exe para recortar el audio y el vídeo.\n\n"
                + "¿Quieres abrir el gestor de Herramientas para descargarlo en 1 clic?",
                "Falta FFmpeg", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (rTool == DialogResult.Yes && OnOpenToolsRequested != null)
                OnOpenToolsRequested();
            return;
        }

        // Recopilar todos los archivos multimedia únicos de la canción
        var jobs = new List<TrimJobItem>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        double vgSec = EffectiveVideoGapSec();

        string aud = FindAudioFile();
        string voc = FindVocals();
        string inst = FindInstrumental();
        string vid = FindVideoFile();

        Action<string, string, bool> addMedia = delegate(string p, string lbl, bool isVid)
        {
            if (string.IsNullOrEmpty(p) || !File.Exists(p)) return;
            string full = Path.GetFullPath(p);
            if (!seenPaths.Add(full)) return;
            string dir = Path.GetDirectoryName(full);
            string baseName = Path.GetFileNameWithoutExtension(full);
            string ext = Path.GetExtension(full);
            bool videoSameAsAudio = isVid && !string.IsNullOrEmpty(aud) &&
                string.Equals(Path.GetFullPath(aud), full, StringComparison.OrdinalIgnoreCase);
            double start = (isVid && !videoSameAsAudio) ? Math.Max(0.0, cutStart + vgSec) : cutStart;
            jobs.Add(new TrimJobItem
            {
                Path = full,
                TempPath = Path.Combine(dir, baseName + ".__trim_tmp__" + ext),
                Label = lbl,
                IsVideo = isVid,
                StartSec = start
            });
        };

        if (!string.IsNullOrEmpty(vid)) addMedia(vid, "Vídeo (" + Path.GetFileName(vid) + ")", IsVideoExtension(Path.GetExtension(vid)));
        if (!string.IsNullOrEmpty(aud)) addMedia(aud, "Audio (" + Path.GetFileName(aud) + ")", IsVideoExtension(Path.GetExtension(aud)));
        if (!string.IsNullOrEmpty(voc)) addMedia(voc, "Voz / Stem (" + Path.GetFileName(voc) + ")", false);
        if (!string.IsNullOrEmpty(inst)) addMedia(inst, "Instrumental / Stem (" + Path.GetFileName(inst) + ")", false);

        if (jobs.Count == 0)
        {
            MessageBox.Show("No se encontraron archivos de audio o vídeo en la carpeta de la canción.",
                "Sin archivos multimedia", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        // Contar notas afectadas para el resumen de confirmación
        int previewOut = 0, previewKeep = 0;
        for (int i = 0; i < Song.Notes.Count; i++)
        {
            var n = Song.Notes[i];
            double t0 = Song.BeatToSec(n.Beat);
            double t1 = Song.BeatToSec(n.Beat + Math.Max(1, n.Duration));
            if (t1 <= cutStart + 0.015 || t0 >= cutEnd - 0.015) previewOut++;
            else previewKeep++;
        }

        var summary = new StringBuilder();
        summary.AppendLine("¿Recortar la canción completa con estas marcas?");
        summary.AppendLine();
        summary.AppendLine("• Tramo conservado: " + FormatTrimTime(cutStart) + "  →  " + FormatTrimTime(cutEnd));
        summary.AppendLine("• Nueva duración: " + FormatTrimTime(newDur) + "  (antes: " + FormatTrimTime(totalSec) + ")");
        summary.AppendLine("• Se quitan " + cutStart.ToString("0.0", CultureInfo.InvariantCulture) + "s al inicio y "
            + Math.Max(0.0, totalSec - cutEnd).ToString("0.0", CultureInfo.InvariantCulture) + "s al final.");
        summary.AppendLine("• Notas: " + previewKeep + " conservadas" + (previewOut > 0 ? (" (" + previewOut + " descartadas fuera del rango)") : " (todas conservadas)") + ".");
        summary.AppendLine();
        summary.AppendLine("Archivos que se recortarán:");
        for (int i = 0; i < jobs.Count; i++)
            summary.AppendLine("  - " + jobs[i].Label);
        summary.AppendLine("  - " + Path.GetFileName(txtPath) + " (se guardará copia .txt.bak)");
        summary.AppendLine();
        summary.AppendLine("Nota: los archivos de audio y vídeo se sobrescribirán con la versión recortada.");

        var confirm = MessageBox.Show(summary.ToString(), "Confirmar recorte de canción",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (confirm != DialogResult.Yes) return;

        // Detener reproducción para soltar bloqueos de archivo en Windows
        _trimBusy = true;
        UpdateTrimUi();
        StopMpv();
        Cursor = Cursors.WaitCursor;
        statusBar.Text = "  ✂ Preparando recorte de audio, vídeo y tiempos...";
        Application.DoEvents();

        bool doFadeIn = cutStart > 0.05;
        bool doFadeOut = hasOut;
        bool anyVideoTrimmed = false;
        for (int i = 0; i < jobs.Count; i++)
            if (jobs[i].IsVideo) anyVideoTrimmed = true;

        var worker = new Thread(delegate()
        {
            string failMsg = null;
            try
            {
                Thread.Sleep(350);

                // Paso 1: Generar todos los recortes en temporales (no tocamos los originales hasta que TODOS tengan éxito)
                for (int i = 0; i < jobs.Count; i++)
                {
                    var item = jobs[i];
                    int stepNum = i + 1;
                    int totalSteps = jobs.Count;
                    try
                    {
                        BeginInvoke((Action)delegate
                        {
                            statusBar.Text = "  ✂ Recortando (" + stepNum + "/" + totalSteps + "): " + item.Label + "...";
                        });
                    }
                    catch { }

                    if (File.Exists(item.TempPath))
                    {
                        try { File.Delete(item.TempPath); } catch { }
                    }

                    string err = RunFfmpegTrim(ffmpegPath, item.Path, item.TempPath, item.StartSec, newDur, item.IsVideo, doFadeIn, doFadeOut);
                    if (err != null)
                    {
                        failMsg = "Error al recortar " + item.Label + ":\n" + err;
                        break;
                    }
                }

                // Paso 2: Si TODOS los temporales son válidos, reemplazar los archivos reales
                if (failMsg == null)
                {
                    try
                    {
                        BeginInvoke((Action)delegate
                        {
                            statusBar.Text = "  ✂ Aplicando archivos recortados y recalculando tiempos del TXT...";
                        });
                    }
                    catch { }

                    for (int i = 0; i < jobs.Count; i++)
                        ReplaceFileWithRetry(jobs[i].TempPath, jobs[i].Path);
                }
            }
            catch (Exception ex)
            {
                failMsg = ex.Message;
            }
            finally
            {
                // Limpiar cualquier temporal sobrante si hubo fallo
                for (int i = 0; i < jobs.Count; i++)
                {
                    try { if (File.Exists(jobs[i].TempPath)) File.Delete(jobs[i].TempPath); } catch { }
                }
            }

            try
            {
                BeginInvoke((Action)delegate
                {
                    _trimBusy = false;
                    Cursor = Cursors.Default;
                    if (failMsg != null)
                    {
                        UpdateTrimUi();
                        StartDualPlayback();
                        MessageBox.Show("No se pudo completar el recorte. Los archivos originales permanecen intactos.\n\n" + failMsg,
                            "Error al recortar canción", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        statusBar.Text = "  ✗ Error al recortar la canción.";
                        return;
                    }

                    int removedN, keptN;
                    ApplyTrimToSongModel(Song, cutStart, cutEnd, vgSec, anyVideoTrimmed, out removedN, out keptN);
                    SaveTxt();
                    TrimStartSec = -1;
                    TrimEndSec = -1;
                    LoadSong();
                    statusBar.Text = "  ✓ Canción recortada (" + FormatTrimTime(newDur) + ") — Audio, vídeo y tiempos TXT actualizados"
                        + (removedN > 0 ? (" (" + removedN + " notas fuera de rango eliminadas).") : ".");
                });
            }
            catch { }
        });
        worker.IsBackground = true;
        worker.Start();
    }

    // ── Dividir nota (varias palabras o 1 palabra en 2 silabas/mitades) ───────

    public void SplitSelectedNote()
    {
        if (SelectedNote == null || Song == null) return;
        var n = SelectedNote;
        bool hadLeadingSpace = n.Text.StartsWith(" ");
        var trimmed = n.Text.Trim().Replace('·', ' ');
        var parts = trimmed.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);

        bool syllableSplit = false;
        if (parts.Length <= 1)
        {
            if (trimmed.Length < 2)
            { statusBar.Text = "  — La sílaba es demasiado corta para dividir."; return; }
            int mid = trimmed.Length / 2;
            parts = new string[] { trimmed.Substring(0, mid), trimmed.Substring(mid) };
            syllableSplit = true;
        }

        PushUndo();
        int idx = Song.Notes.IndexOf(n);
        if (idx < 0) return;
        int origBeat = n.Beat;
        int origDur = Math.Max(parts.Length, n.Duration);
        int durEach = Math.Max(1, origDur / parts.Length);

        n.Text = (hadLeadingSpace ? " " : "") + parts[0];
        n.Duration = durEach;

        for (int pi = 1; pi < parts.Length; pi++)
        {
            int nb = origBeat + pi * durEach;
            int nd = (pi == parts.Length - 1) ? Math.Max(1, origBeat + origDur - nb) : durEach;
            var nn = new TLNote
            {
                Type = n.Type,
                Beat = nb,
                Duration = nd,
                Pitch = n.Pitch,
                Text = syllableSplit ? parts[pi] : (" " + parts[pi]),
                PhraseIndex = n.PhraseIndex
            };
            Song.Notes.Insert(idx + pi, nn);
        }

        Song.RebuildPhrases();
        UpdateInspector();
        tlCanvas.Invalidate();
        RefreshPhraseEditor();
        statusBar.Text = "  ✓ Nota dividida en " + parts.Length + (syllableSplit ? " sílabas" : " palabras") + " — Ctrl+Z para deshacer.";
    }

    public void SplitNoteAtPlayhead()
    {
        if (Song == null) return;
        int cutBeat = (int)Math.Round(Song.SecToBeat(CurrentSec));
        TLNote target = null;
        if (SelectedNote != null && cutBeat > SelectedNote.Beat && cutBeat < SelectedNote.Beat + SelectedNote.Duration)
            target = SelectedNote;
        else
        {
            foreach (var n in Song.Notes)
                if (cutBeat > n.Beat && cutBeat < n.Beat + n.Duration) { target = n; break; }
        }
        if (target == null)
        {
            statusBar.Text = "  ⚠ Posiciona el cabezal rojo dentro de una nota para cortarla (tecla S).";
            return;
        }
        int idx = Song.Notes.IndexOf(target);
        if (idx < 0) return;

        PushUndo();
        int leftDur = Math.Max(1, cutBeat - target.Beat);
        int rightDur = Math.Max(1, (target.Beat + target.Duration) - cutBeat);

        bool leadSpace = target.Text.StartsWith(" ");
        string trim = target.Text.Trim();
        string leftTxt, rightTxt;
        if (trim.IndexOf(' ') > 0)
        {
            int sp = trim.IndexOf(' ');
            leftTxt = (leadSpace ? " " : "") + trim.Substring(0, sp);
            rightTxt = " " + trim.Substring(sp + 1).TrimStart();
        }
        else if (trim.Length >= 2)
        {
            int mid = Math.Max(1, (int)Math.Round(trim.Length * ((double)leftDur / Math.Max(1, target.Duration))));
            mid = Math.Min(trim.Length - 1, mid);
            leftTxt = (leadSpace ? " " : "") + trim.Substring(0, mid);
            rightTxt = trim.Substring(mid);
        }
        else
        {
            leftTxt = target.Text;
            rightTxt = "~";
        }

        target.Duration = leftDur;
        target.Text = leftTxt;
        var nn = new TLNote
        {
            Type = target.Type,
            Beat = cutBeat,
            Duration = rightDur,
            Pitch = target.Pitch,
            Text = rightTxt,
            PhraseIndex = target.PhraseIndex
        };
        Song.Notes.Insert(idx + 1, nn);
        Song.RebuildPhrases();
        SelectedNotes.Clear();
        SelectedNotes.Add(nn);
        OnNoteSelected(nn, true);
        RefreshPhraseEditor();
        tlCanvas.Invalidate();
        statusBar.Text = "  ✂ Nota cortada en cabezal (beat " + cutBeat + ") — Ctrl+Z para deshacer.";
    }

    public void SelectPhraseByIndex(int phraseIdx)
    {
        if (Song == null) return;
        SelectedNotes.Clear();
        foreach (var n in Song.Notes)
            if (n.PhraseIndex == phraseIdx) SelectedNotes.Add(n);
        if (SelectedNotes.Count > 0)
        {
            OnNoteSelected(SelectedNotes[0], true);
            statusBar.Text = "  ✓ Frase " + (phraseIdx + 1) + " seleccionada (" + SelectedNotes.Count + " notas) — arrastra para mover en bloque.";
        }
        tlCanvas.Invalidate();
    }

    public void SelectCurrentPhrase()
    {
        if (SelectedNote == null || Song == null) return;
        SelectPhraseByIndex(SelectedNote.PhraseIndex);
    }

    void OnKeyDown(object sender, KeyEventArgs e)
    {
        bool inTextControl = (ActiveControl is TextBox) || (ActiveControl is RichTextBox) || (ActiveControl is NumericUpDown) || (ActiveControl is ComboBox);

        if (e.Control && e.KeyCode == Keys.S)
        { SaveTxt(); e.Handled = true; return; }

        if (inTextControl)
        {
            if (e.Control && e.KeyCode == Keys.Enter && phraseEditor != null && phraseEditor.Focused && !_syncingSelection)
            {
                int pos = phraseEditor.SelectionStart;
                phraseEditor.Text = phraseEditor.Text.Insert(pos, "\r\n");
                RebuildPhrasesFromEditor();
                e.Handled = true;
            }
            return;
        }

        if (e.Control && e.KeyCode == Keys.Z) { UndoLastAction(); e.Handled = true; return; }
        if (e.Control && e.KeyCode == Keys.K) { SplitNoteAtPlayhead(); e.Handled = true; return; }
        if (!e.Control && !e.Alt && e.KeyCode == Keys.S) { SplitNoteAtPlayhead(); e.Handled = true; return; }
        if (!e.Control && !e.Alt && e.KeyCode == Keys.F) { FitAll(); e.Handled = true; return; }
        if (!e.Control && !e.Alt && e.KeyCode == Keys.I) { SetTrimStart(CurrentSec); e.Handled = true; return; }
        if (!e.Control && !e.Alt && e.KeyCode == Keys.O) { SetTrimEnd(CurrentSec); e.Handled = true; return; }
        if (!e.Control && !e.Alt && e.KeyCode == Keys.N)
        {
            SnapEnabled = !SnapEnabled;
            if (_btnSnap != null) _btnSnap.BackColor = SnapEnabled ? Color.FromArgb(24, 98, 128) : Color.FromArgb(42, 44, 56);
            statusBar.Text = SnapEnabled ? "  🧲 Imán (Snap) ACTIVADO." : "  Imán (Snap) DESACTIVADO.";
            e.Handled = true; return;
        }
        if (e.Control && e.KeyCode == Keys.D) { SplitSelectedNote(); e.Handled = true; return; }
        if (e.Control && e.KeyCode == Keys.J) { MergeSelectedNotes(); e.Handled = true; return; }
        if (e.Control && e.KeyCode == Keys.B) { SplitPhraseAtSelected(); e.Handled = true; return; }
        if (e.Control && e.KeyCode == Keys.M) { MergeWithNextPhrase(); e.Handled = true; return; }
        if (e.Control && e.KeyCode == Keys.G) { SelectCurrentPhrase(); e.Handled = true; return; }
        if (e.KeyCode == Keys.Delete)         { DeleteSelectedNotes(); e.Handled = true; return; }
        if (e.KeyCode == Keys.Escape)
        {
            SelectedNotes.Clear();
            OnNoteSelected(null);
            e.Handled = true;
            return;
        }
        if (e.KeyCode == Keys.Up)             { ShiftSelectedPitch(e.Shift ? 12 : 1); e.Handled = true; return; }
        if (e.KeyCode == Keys.Down)           { ShiftSelectedPitch(e.Shift ? -12 : -1); e.Handled = true; return; }
        if (e.KeyCode == Keys.Space)          { TogglePlayPause(); e.Handled = true; return; }
        if (e.KeyCode == Keys.Left)
        {
            if (e.Shift && SelectedNotes.Count > 0) ShiftSelectedBeats(e.Control ? -4 : -1);
            else SendMpvSeekRelative(-1);
            e.Handled = true;
            return;
        }
        if (e.KeyCode == Keys.Right)
        {
            if (e.Shift && SelectedNotes.Count > 0) ShiftSelectedBeats(e.Control ? 4 : 1);
            else SendMpvSeekRelative(1);
            e.Handled = true;
            return;
        }
        if (e.KeyCode == Keys.Oemplus || e.KeyCode == Keys.Add)           { SetZoom(PixPerBeat * 1.3); e.Handled = true; return; }
        if (e.KeyCode == Keys.OemMinus || e.KeyCode == Keys.Subtract)     { SetZoom(PixPerBeat / 1.3); e.Handled = true; return; }
    }

    // ── Note selection ────────────────────────────────────────────────────────

    public void OnNoteSelected(TLNote note, bool keepGroup = false)
    {
        SelectedNote = note;
        if (!keepGroup)
        {
            SelectedNotes.Clear();
            if (note != null) SelectedNotes.Add(note);
        }
        UpdateInspector();
        if (note == null) { if (tlCanvas != null) tlCanvas.Invalidate(); return; }

        if (DisplayPhrase != note.PhraseIndex) DisplayPhrase = note.PhraseIndex;
        if (tlCanvas != null) tlCanvas.Invalidate();

        if (!_syncingSelection && phraseEditor != null && phraseEditor.Visible && Song != null && _noteCharRanges != null)
        {
            int idx = Song.Notes.IndexOf(note);
            if (idx >= 0 && idx < _noteCharRanges.Count)
            {
                _syncingSelection = true;
                phraseEditor.SelectionStart  = _noteCharRanges[idx][0];
                phraseEditor.SelectionLength = _noteCharRanges[idx][1] - _noteCharRanges[idx][0];
                phraseEditor.ScrollToCaret();
                _syncingSelection = false;
            }
        }
    }

    // ── Editor de frases ──────────────────────────────────────────────────────

    public void RefreshPhraseEditor()
    {
        if (phraseEditor == null || Song == null) return;
        _lastColoredNote = -2;
        _noteCharRanges = new List<int[]>();
        var sb = new StringBuilder();
        int lastPhrase = -1;
        bool firstInPhrase = true;
        foreach (var n in Song.Notes)
        {
            if (n.PhraseIndex != lastPhrase)
            {
                if (lastPhrase >= 0) sb.Append("\r\n");
                lastPhrase = n.PhraseIndex;
                firstInPhrase = true;
            }
            string t = (firstInPhrase ? n.Text.TrimStart() : n.Text).Replace('·', ' ');
            string tDisp = t.Length > 0 ? t : "▪";
            int cs = sb.Length;
            sb.Append(tDisp);
            _noteCharRanges.Add(new int[] { cs, sb.Length });
            firstInPhrase = false;
        }
        phraseEditor.Text = sb.ToString();
        phraseEditor.SelectAll();
        phraseEditor.SelectionAlignment = HorizontalAlignment.Center;
        phraseEditor.DeselectAll();
        UpdatePhraseEditorColors();
    }

    private int _lastColoredNote = -2;
    void UpdatePhraseEditorColors()
    {
        if (phraseEditor == null || !phraseEditor.Visible || Song == null
            || _noteCharRanges == null || _noteCharRanges.Count == 0) return;
        double beat = Song.SecToBeat(CurrentSec);
        int curNote = -1;
        for (int i = 0; i < Song.Notes.Count; i++)
        {
            if (beat >= Song.Notes[i].Beat && beat < Song.Notes[i].Beat + Song.Notes[i].Duration)
            { curNote = i; break; }
        }
        if (curNote == _lastColoredNote) return;

        int savedStart = phraseEditor.SelectionStart;
        int savedLen = phraseEditor.SelectionLength;

        Action<int, Color> cn = (ni, c) =>
        {
            if (ni < 0 || ni >= _noteCharRanges.Count || ni >= Song.Notes.Count) return;
            var r = _noteCharRanges[ni];
            if (r == null || r.Length < 2) return;
            int cs = r[0], ce = r[1];
            if (cs < 0 || ce > phraseEditor.TextLength) return;
            phraseEditor.Select(cs, ce - cs);
            phraseEditor.SelectionColor = c;
        };

        if (_lastColoredNote == -2)
        {
            for (int i = 0; i < _noteCharRanges.Count && i < Song.Notes.Count; i++)
            {
                if (i < curNote) cn(i, Color.FromArgb(255, 20, 160));
                else if (i == curNote) cn(i, Color.FromArgb(255, 235, 80));
                else cn(i, Color.FromArgb(210, 235, 255));
            }
        }
        else
        {
            if (_lastColoredNote >= 0 && _lastColoredNote != curNote)
                cn(_lastColoredNote, Color.FromArgb(255, 20, 160));
            if (curNote >= 0)
                cn(curNote, Color.FromArgb(255, 235, 80));
        }

        _lastColoredNote = curNote;
        phraseEditor.Select(savedStart, savedLen);
    }

    void RebuildPhrasesFromEditor()
    {
        if (Song == null || phraseEditor == null) return;
        AlignWithLyrics(phraseEditor.Text);
    }

    void AutoPhrases()
    {
        if (Song == null || Song.Notes.Count < 2) return;
        PushUndo();

        // Buscar pausas reales >= 6 beats (o top-N gaps si es muy continua)
        int targetPhrases = Math.Max(4, Song.Notes.Count / 12);
        var gapList = new List<KeyValuePair<int, int>>();
        for (int i = 1; i < Song.Notes.Count; i++)
        {
            // No cortar en mitad de una palabra (solo en notas que empiezan con espacio)
            if (!Song.Notes[i].Text.StartsWith(" ")) continue;
            int gap = Song.Notes[i].Beat - (Song.Notes[i - 1].Beat + Song.Notes[i - 1].Duration);
            gapList.Add(new KeyValuePair<int, int>(gap, i));
        }
        gapList.Sort(delegate(KeyValuePair<int, int> a, KeyValuePair<int, int> b) { return b.Key.CompareTo(a.Key); });
        var breakPoints = new HashSet<int>();
        int nBreaks = Math.Min(targetPhrases - 1, gapList.Count);
        for (int k = 0; k < nBreaks; k++) breakPoints.Add(gapList[k].Value);

        int phraseIdx = 0;
        Song.Notes[0].PhraseIndex = phraseIdx;
        for (int i = 1; i < Song.Notes.Count; i++)
        {
            if (breakPoints.Contains(i))
            {
                phraseIdx++;
                Song.Notes[i].Text = Song.Notes[i].Text.TrimStart();
            }
            Song.Notes[i].PhraseIndex = phraseIdx;
        }

        Song.RebuildPhrases();
        if (tlCanvas != null) tlCanvas.Invalidate();
        RefreshPhraseEditor();
        statusBar.Text = "  ✓ Auto-frases: " + Song.Phrases.Count + " frases detectadas.";
    }

    string NormalizeForMatch(string s)
    {
        var sb2 = new StringBuilder();
        foreach (char c in s.ToLower())
            if (char.IsLetterOrDigit(c)) sb2.Append(c);
        return sb2.ToString();
    }

    void AlignWithLyrics(string lyricsText)
    {
        if (Song == null || Song.Notes.Count == 0) return;
        PushUndo();

        var rawLines = lyricsText.Split(new string[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);
        var lyricLines = new List<string>();
        foreach (var l in rawLines) { var t = l.Trim(); if (t.Length > 0) lyricLines.Add(t); }
        if (lyricLines.Count == 0) { statusBar.Text = "  ⚠ Letra vacía."; return; }

        var lineNorms = new List<string>();
        int totalLyrChars = 0;
        foreach (var l in lyricLines)
        {
            string n = NormalizeForMatch(l);
            lineNorms.Add(n);
            totalLyrChars += n.Length;
        }

        var noteNorms = new List<string>();
        int totalNoteChars = 0;
        foreach (var n in Song.Notes)
        {
            string norm = NormalizeForMatch(n.Text);
            noteNorms.Add(norm);
            totalNoteChars += norm.Length;
        }

        if (totalNoteChars == 0 || totalLyrChars == 0)
        { statusBar.Text = "  ⚠ No hay texto para alinear."; return; }

        double scale = (double)totalNoteChars / totalLyrChars;
        var lineEndInNoteChars = new int[lyricLines.Count];
        int cumLyr = 0;
        for (int li = 0; li < lyricLines.Count; li++)
        {
            cumLyr += lineNorms[li].Length;
            lineEndInNoteChars[li] = (int)Math.Round(cumLyr * scale);
        }
        lineEndInNoteChars[lyricLines.Count - 1] = totalNoteChars;

        int cumNote = 0;
        int lineIdx = 0;
        for (int i = 0; i < Song.Notes.Count; i++)
        {
            cumNote += noteNorms[i].Length;
            while (lineIdx < lyricLines.Count - 1 && cumNote > lineEndInNoteChars[lineIdx])
                lineIdx++;
            Song.Notes[i].PhraseIndex = lineIdx;
        }

        Song.RebuildPhrases();
        if (tlCanvas != null) tlCanvas.Invalidate();
        RefreshPhraseEditor();
        statusBar.Text = "  ✓ Alineado en " + Song.Phrases.Count + " frases. Revisa y guarda.";
    }

    // ── Undo (reconstruye lista completa) ─────────────────────────────────────

    public void PushUndo()
    {
        if (Song == null) return;
        var snap = new List<TLNote>(Song.Notes.Count);
        foreach (var n in Song.Notes)
        {
            snap.Add(new TLNote
            {
                Type = n.Type, Beat = n.Beat, Duration = n.Duration,
                Pitch = n.Pitch, Text = n.Text, PhraseIndex = n.PhraseIndex
            });
        }
        _undoStack.Push(snap);
        if (_undoStack.Count > UNDO_LIMIT)
        {
            var arr = _undoStack.ToArray();
            _undoStack.Clear();
            for (int ui = arr.Length - 2; ui >= 0; ui--) _undoStack.Push(arr[ui]);
        }
    }

    public void UndoLastAction()
    {
        if (Song == null || _undoStack.Count == 0)
        { statusBar.Text = "  — Sin acciones para deshacer."; return; }
        var snap = _undoStack.Pop();
        Song.Notes.Clear();
        Song.Notes.AddRange(snap);
        Song.RebuildPhrases();
        SelectedNote = null;
        SelectedNotes.Clear();
        UpdateInspector();
        if (tlCanvas != null) tlCanvas.Invalidate();
        RefreshPhraseEditor();
        statusBar.Text = "  ↩ Deshecho — " + _undoStack.Count + " nivel(es) restante(s).";
    }

    public void SeekToBeat(double beat)
    {
        if (Song == null) return;
        double clampedBeat = Math.Max(MinTimelineBeat(), Math.Min(MaxTimelineBeat(), beat));
        double sec = Math.Max(0.0, Song.BeatToSec(clampedBeat));
        if (AudioDurationSec > 0 && sec > AudioDurationSec) sec = AudioDurationSec;
        CurrentSec = sec;
        if (_lbTimecode != null) _lbTimecode.Text = FormatTimecode(sec);
        UpdateLyricsBar(sec);
        SendMpvSeekTo(sec);
        if (tlCanvas != null) tlCanvas.Invalidate();
        if (navBar != null) navBar.Invalidate();
    }

    public void SetNoteTypeDirect(TLNote note, string newType)
    {
        if (Song == null || note == null) return;
        PushUndo();
        if (SelectedNotes.Contains(note))
        {
            foreach (var sn in SelectedNotes) sn.Type = newType;
        }
        else note.Type = newType;
        UpdateInspector();
        if (tlCanvas != null) tlCanvas.Invalidate();
    }

    public void ApplyInlineNoteText(TLNote note, string newText)
    {
        if (Song == null || note == null) return;
        string trimmed = newText.Trim();
        if (trimmed.Length == 0) return;
        PushUndo();
        bool keepSpace = note.Text.StartsWith(" ");
        note.Text = (keepSpace ? " " : "") + trimmed;
        Song.RebuildPhrases();
        UpdateInspector();
        RefreshPhraseEditor();
        if (tlCanvas != null) tlCanvas.Invalidate();
    }

    public string FormatTime(double sec)
    {
        if (sec < 0) sec = 0;
        int m = (int)(sec / 60), s2 = (int)(sec % 60), ms = (int)((sec % 1) * 10);
        return m + ":" + s2.ToString("00") + "." + ms;
    }
}

// ─── Timeline Canvas ──────────────────────────────────────────────────────────

public class TimelineCanvas : Control
{
    public const int RULER_H       = 30;
    public const int SEP_H         = 3;
    public const int PHRASE_LANE_H = 26;
    private const int EDGE_ZONE    = 8;
    private const int WAVE_MIN     = 30;
    private const int WAVE_MAX     = 400;
    private int WaveH  { get { int a = Height - RULER_H - SEP_H; return Math.Max(WAVE_MIN, Math.Min(a - WAVE_MIN, host.UserWaveHeight)); } }
    private int NotesH { get { return Math.Max(40, Height - RULER_H - SEP_H - WaveH); } }

    private TimelineEditorForm host;

    private TLNote dragNote;
    private bool dragLeft, dragRight;
    private int dragAnchorX, dragAnchorY, dragOrigBeat, dragOrigDur;
    private Dictionary<TLNote, int> dragOrigBeats   = new Dictionary<TLNote, int>();
    private Dictionary<TLNote, int> dragOrigDurs    = new Dictionary<TLNote, int>();
    private Dictionary<TLNote, int> dragOrigPitches = new Dictionary<TLNote, int>();

    private bool dragGroupLeft, dragGroupRight, dragGroupMove;
    private int groupOrigStart, groupOrigEnd;

    // Scrubbing y zoom directo sobre la regla de tiempo (estilo Premiere / Ableton)
    private bool _rulerScrubbing;
    private bool _rulerZooming;
    private int _rulerAnchorX, _rulerAnchorY;
    private double _rulerAnchorBeat, _rulerAnchorPpb;

    // Hover y linea guia de Snap magnetico
    private int _hoverX = -1, _hoverY = -1;
    private TLNote _hoverNote = null;
    private double _snapGuideBeat = double.NaN;

    // Editor inline de texto sobre doble clic
    private TextBox _inlineEditBox;
    private TLNote _inlineEditNote;

    private bool _dragWaveSep;
    private int _dragWaveSepAnchor, _dragWaveSepOrig;
    private int _dragTrimMode = 0; // 1 = IN, 2 = OUT

    private bool panning;
    private int panAnchorX;
    private double panAnchorBeat;

    private bool rubberBand;
    private Point rubberStart, rubberCurrent;

    // Rango de pitch actual para Piano Roll
    private int _prMinPitch = 0, _prMaxPitch = 24;
    private double _prRowH = 14.0;

    private const int GROUP_HANDLE = 10;

    private struct NoteRect { public TLNote Note; public Rectangle Rect; }
    private struct PhraseRect { public int PhraseIdx; public Rectangle Rect; public int StartBeat; public int EndBeat; }
    private List<NoteRect> noteRects = new List<NoteRect>();
    private List<PhraseRect> phraseRects = new List<PhraseRect>();

    public TimelineCanvas(TimelineEditorForm host)
    {
        this.host = host;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        UpdateStyles();
        BackColor = Color.FromArgb(14, 16, 22);
        MouseDown += OnDown;
        MouseMove += OnMove;
        MouseUp += OnUp;
        MouseWheel += OnWheel;
        MouseDoubleClick += OnDoubleClick;
        MouseLeave += delegate { _hoverX = -1; _hoverY = -1; _hoverNote = null; Invalidate(); };
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var song = host.Song;
        double ppb = host.PixPerBeat, sb = host.ScrollBeat;
        g.Clear(BackColor);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        DrawRuler(g, song, ppb, sb);
        DrawWaveform(g, song, ppb, sb, RULER_H);

        int sepY = RULER_H + WaveH;
        using (var sepBg = new SolidBrush(Color.FromArgb(30, 34, 48)))
            g.FillRectangle(sepBg, 0, sepY, Width, SEP_H);
        using (var sepPen = new Pen(Color.FromArgb(72, 110, 160), 1f))
            g.DrawLine(sepPen, 0, sepY + 1, Width, sepY + 1);

        int notesY = RULER_H + WaveH + SEP_H;
        phraseRects.Clear();
        if (host.PianoRollMode)
            DrawPianoRollTrack(g, song, ppb, sb, notesY);
        else
            DrawNotesTrack(g, song, ppb, sb, notesY);

        if (host.SelectedNotes.Count > 1) DrawGroupBox(g, ppb, sb, host.PianoRollMode ? notesY : notesY + PHRASE_LANE_H);
        if (song != null) DrawSongBounds(g, song, ppb, sb);
        if (song != null) DrawTrimMarkers(g, song, ppb, sb);
        if (song != null) DrawSnapAndHover(g, song, ppb, sb);
        if (song != null) DrawPlayhead(g, song, ppb, sb);
        if (rubberBand) DrawRubberBand(g);
    }

    double ChooseTimeStepSec(TLSong song, double ppb)
    {
        double pixPerSec = ppb * Math.Max(1.0, song.Bpm) / 15.0;
        double[] steps = { 0.1, 0.2, 0.5, 1.0, 2.0, 5.0, 10.0, 15.0, 30.0, 60.0 };
        for (int i = 0; i < steps.Length; i++)
            if (steps[i] * pixPerSec >= 82.0) return steps[i];
        return 60.0;
    }

    string FmtSecRuler(double sec, double stepSec)
    {
        if (sec < 0) sec = 0;
        int m = (int)(sec / 60.0);
        double rem = sec - m * 60.0;
        if (stepSec < 1.0)
            return m + ":" + rem.ToString("00.0", CultureInfo.InvariantCulture);
        return m + ":" + ((int)Math.Round(rem)).ToString("00");
    }

    void DrawSongBounds(Graphics g, TLSong song, double ppb, double sb)
    {
        double maxB = host.MaxTimelineBeat();
        int endX = BX(maxB, ppb, sb);
        if (endX < Width)
        {
            int shadeX = Math.Max(0, endX);
            using (var shade = new SolidBrush(Color.FromArgb(205, 8, 9, 13)))
                g.FillRectangle(shade, shadeX, 0, Width - shadeX, Height);
            if (endX >= 0 && endX <= Width)
            {
                using (var endPen = new Pen(Color.FromArgb(225, 85, 85), 2f))
                    g.DrawLine(endPen, endX, 0, endX, Height);
                using (var bg = new SolidBrush(Color.FromArgb(165, 42, 46)))
                using (var fg = new SolidBrush(Color.White))
                using (var f = new Font("Segoe UI", 7f, FontStyle.Bold))
                {
                    string lbl = "FIN " + FmtBeat((int)Math.Round(maxB), song);
                    int lw = (int)g.MeasureString(lbl, f).Width + 8;
                    int lx = Math.Max(2, endX - lw - 2);
                    g.FillRectangle(bg, lx, 5, lw, 16);
                    g.DrawString(lbl, f, fg, lx + 4, 6);
                }
            }
        }

        // Marcador de GAP (inicio de voces) si existe intro
        if (song.GapMs > 100)
        {
            int gapX = BX(0.0, ppb, sb);
            if (gapX >= 0 && gapX <= Width)
            {
                using (var gp = new Pen(Color.FromArgb(165, 65, 220, 150), 1.5f))
                {
                    gp.DashStyle = DashStyle.Dash;
                    g.DrawLine(gp, gapX, RULER_H, gapX, Height);
                }
                using (var gbg = new SolidBrush(Color.FromArgb(22, 118, 76)))
                using (var gfg = new SolidBrush(Color.FromArgb(205, 255, 228)))
                using (var f = new Font("Segoe UI", 6.8f, FontStyle.Bold))
                {
                    g.FillRectangle(gbg, gapX + 1, RULER_H - 15, 28, 14);
                    g.DrawString("GAP", f, gfg, gapX + 4, RULER_H - 15);
                }
            }
        }
    }

    int HitTrimHandle(int mx, int my, double ppb, double sb)
    {
        if (host.Song == null) return 0;
        var song = host.Song;
        if (host.TrimStartSec > 0.05)
        {
            int inX = BX(song.SecToBeat(host.TrimStartSec), ppb, sb);
            bool onFlag = (my >= 0 && my <= RULER_H + 10 && mx >= inX - 4 && mx <= inX + 78);
            bool onLine = (Math.Abs(mx - inX) <= 5);
            if (onFlag || onLine) return 1;
        }
        if (host.TrimEndSec > 0.05)
        {
            int outX = BX(song.SecToBeat(host.TrimEndSec), ppb, sb);
            bool onFlag = (my >= 0 && my <= RULER_H + 10 && mx >= outX - 84 && mx <= outX + 4);
            bool onLine = (Math.Abs(mx - outX) <= 5);
            if (onFlag || onLine) return 2;
        }
        return 0;
    }

    void DrawTrimMarkers(Graphics g, TLSong song, double ppb, double sb)
    {
        bool hasIn = host.TrimStartSec > 0.05;
        bool hasOut = host.TrimEndSec > 0.05;
        if (!hasIn && !hasOut) return;

        using (var cutTint = new SolidBrush(Color.FromArgb(128, 46, 10, 14)))
        using (var cutHatch = new HatchBrush(HatchStyle.ForwardDiagonal, Color.FromArgb(48, 240, 74, 74), Color.Transparent))
        using (var flagFont = new Font("Segoe UI", 7.3f, FontStyle.Bold))
        {
            if (hasIn)
            {
                int zeroX = BX(song.SecToBeat(0.0), ppb, sb);
                int inX = BX(song.SecToBeat(host.TrimStartSec), ppb, sb);
                int x1 = Math.Max(0, zeroX);
                int x2 = Math.Min(Width, inX);
                if (x2 > x1)
                {
                    g.FillRectangle(cutTint, x1, RULER_H, x2 - x1, Height - RULER_H);
                    g.FillRectangle(cutHatch, x1, RULER_H, x2 - x1, Height - RULER_H);
                }
                if (inX >= -6 && inX <= Width + 6)
                {
                    using (var pen = new Pen(Color.FromArgb(52, 232, 198), 2f))
                        g.DrawLine(pen, inX, 0, inX, Height);

                    string lbl = "[ IN " + TimelineEditorForm.FormatTrimTime(host.TrimStartSec);
                    int fw = Math.Max(66, (int)g.MeasureString(lbl, flagFont).Width + 8);
                    int fx = Math.Max(0, Math.Min(Width - fw, inX));
                    using (var bg = new SolidBrush(Color.FromArgb(240, 38, 198, 168)))
                    using (var fg = new SolidBrush(Color.FromArgb(10, 20, 24)))
                    {
                        g.FillRectangle(bg, fx, 1, fw, 16);
                        g.DrawString(lbl, flagFont, fg, fx + 4, 2);
                    }
                }
            }

            if (hasOut)
            {
                int outX = BX(song.SecToBeat(host.TrimEndSec), ppb, sb);
                int endX = BX(host.MaxTimelineBeat(), ppb, sb);
                int x1 = Math.Max(0, outX);
                int x2 = Math.Min(Width, Math.Max(endX, outX));
                if (x2 > x1)
                {
                    g.FillRectangle(cutTint, x1, RULER_H, x2 - x1, Height - RULER_H);
                    g.FillRectangle(cutHatch, x1, RULER_H, x2 - x1, Height - RULER_H);
                }
                if (outX >= -6 && outX <= Width + 6)
                {
                    using (var pen = new Pen(Color.FromArgb(255, 148, 62), 2f))
                        g.DrawLine(pen, outX, 0, outX, Height);

                    string lbl = "OUT " + TimelineEditorForm.FormatTrimTime(host.TrimEndSec) + " ]";
                    int fw = Math.Max(72, (int)g.MeasureString(lbl, flagFont).Width + 8);
                    int fx = Math.Max(0, Math.Min(Width - fw, outX - fw));
                    using (var bg = new SolidBrush(Color.FromArgb(240, 242, 126, 46)))
                    using (var fg = new SolidBrush(Color.FromArgb(22, 12, 6)))
                    {
                        g.FillRectangle(bg, fx, 1, fw, 16);
                        g.DrawString(lbl, flagFont, fg, fx + 4, 2);
                    }
                }
            }
        }
    }

    void DrawRuler(Graphics g, TLSong song, double ppb, double sb)
    {
        using (var bg = new LinearGradientBrush(new Rectangle(0, 0, Math.Max(1, Width), RULER_H),
            Color.FromArgb(26, 30, 42), Color.FromArgb(19, 22, 32), 90f))
            g.FillRectangle(bg, 0, 0, Width, RULER_H);
        using (var bot = new Pen(Color.FromArgb(52, 60, 84)))
            g.DrawLine(bot, 0, RULER_H - 1, Width, RULER_H - 1);

        if (song == null) return;
        double minB = host.MinTimelineBeat();
        double maxB = host.MaxTimelineBeat();
        double minSec = Math.Max(0.0, song.BeatToSec(minB));
        double maxSec = Math.Max(minSec + 1.0, song.BeatToSec(maxB));
        double visStartSec = Math.Max(minSec, song.BeatToSec(sb));
        double visEndSec = Math.Min(maxSec, song.BeatToSec(sb + Width / ppb));

        double stepSec = ChooseTimeStepSec(song, ppb);
        int subDivs = (stepSec == 5.0 || stepSec == 10.0 || stepSec == 0.5) ? 5 : 4;
        double subStep = stepSec / subDivs;

        int endX = BX(maxB, ppb, sb);
        double firstSec = Math.Floor(visStartSec / subStep) * subStep;

        using (var majPen = new Pen(Color.FromArgb(95, 108, 138)))
        using (var minPen = new Pen(Color.FromArgb(52, 58, 78)))
        using (var txtBr = new SolidBrush(Color.FromArgb(182, 194, 218)))
        using (var f = new Font("Consolas", 7.8f))
        {
            for (double t = firstSec; t <= visEndSec + subStep * 0.5; t += subStep)
            {
                if (t < minSec - 0.001 || t > maxSec + 0.001) continue;
                int x = BX(song.SecToBeat(t), ppb, sb);
                if (x < -2 || x > Width + 2) continue;

                double rem = Math.Abs((t / stepSec) - Math.Round(t / stepSec));
                bool isMajor = rem < 0.02;
                if (isMajor)
                {
                    g.DrawLine(majPen, x, RULER_H - 13, x, RULER_H);
                    if (endX - x >= 56)
                        g.DrawString(FmtSecRuler(t, stepSec), f, txtBr, x + 3, 3);
                }
                else
                {
                    g.DrawLine(minPen, x, RULER_H - 6, x, RULER_H);
                }
            }
        }
    }

    void DrawWaveform(Graphics g, TLSong song, double ppb, double sb, int wy)
    {
        using (var bg = new LinearGradientBrush(new Rectangle(0, wy, Math.Max(1, Width), Math.Max(1, WaveH)),
            Color.FromArgb(9, 17, 30), Color.FromArgb(12, 24, 42), 90f))
            g.FillRectangle(bg, 0, wy, Width, WaveH);

        int cy = wy + WaveH / 2;
        double minB = host.MinTimelineBeat();
        double maxB = host.MaxTimelineBeat();

        // Tinte sutil en la zona de intro (antes del GAP)
        if (song != null && song.GapMs > 100)
        {
            int x0 = Math.Max(0, BX(minB, ppb, sb));
            int xGap = Math.Min(Width, BX(0.0, ppb, sb));
            if (xGap > x0)
            {
                using (var introBr = new SolidBrush(Color.FromArgb(30, 40, 120, 90)))
                    g.FillRectangle(introBr, x0, wy, xGap - x0, WaveH);
            }
        }

        // Rejilla vertical suave alineada con segundos de la regla
        if (song != null)
        {
            double stepSec = ChooseTimeStepSec(song, ppb);
            double minSec = Math.Max(0.0, song.BeatToSec(minB));
            double maxSec = Math.Max(minSec + 1.0, song.BeatToSec(maxB));
            double visStartSec = Math.Max(minSec, song.BeatToSec(sb));
            double visEndSec = Math.Min(maxSec, song.BeatToSec(sb + Width / ppb));
            double firstSec = Math.Floor(visStartSec / stepSec) * stepSec;
            using (var gp = new Pen(Color.FromArgb(20, 38, 62)))
            {
                for (double t = firstSec; t <= visEndSec + stepSec * 0.5; t += stepSec)
                {
                    if (t < minSec || t > maxSec) continue;
                    int x = BX(song.SecToBeat(t), ppb, sb);
                    if (x >= 0 && x <= Width) g.DrawLine(gp, x, wy, x, wy + WaveH);
                }
            }
        }

        int lineEndX = song != null ? Math.Min(Width, Math.Max(0, BX(maxB, ppb, sb))) : Width;
        using (var cl = new Pen(Color.FromArgb(36, 72, 108))) g.DrawLine(cl, 0, cy, lineEndX, cy);

        var peaks = host.WaveformPeaks;
        if (peaks == null)
        {
            using (var lb = new SolidBrush(Color.FromArgb(75, 130, 185)))
            using (var f = new Font("Segoe UI", 8.5f, FontStyle.Italic))
                g.DrawString("Generando forma de onda de audio…", f, lb, 12, cy - 8);
            return;
        }

        double amp = Math.Max(1.0, Math.Min(7.5, ppb / 4.0 + 0.6));
        int maxPh = WaveH / 2 - 4;
        const double pps = 20.0;
        using (var outerPen = new Pen(Color.FromArgb(145, 58, 165, 245), 1f))
        using (var innerPen = new Pen(Color.FromArgb(220, 115, 215, 255), 1f))
        {
            for (int px = 0; px < lineEndX; px++)
            {
                if (song == null) break;
                double sec0 = song.BeatToSec(sb + px / ppb);
                double sec1 = song.BeatToSec(sb + (px + 1) / ppb);
                int i0 = Math.Max(0, (int)(sec0 * pps));
                int i1 = Math.Min(peaks.Length - 1, Math.Max(i0, (int)(sec1 * pps)));
                if (i0 >= peaks.Length) continue;

                float pk = 0f;
                for (int k = i0; k <= i1; k++)
                    if (peaks[k] > pk) pk = peaks[k];

                int ph = Math.Max(1, Math.Min(maxPh, (int)(pk * amp * (WaveH / 2 - 4))));
                g.DrawLine(outerPen, px, cy - ph, px, cy + ph);
                int innerPh = Math.Max(1, (int)(ph * 0.58));
                g.DrawLine(innerPen, px, cy - innerPh, px, cy + innerPh);
            }
        }
    }

    void DrawBeatGrid(Graphics g, double ppb, double sb, int ny, int areaH)
    {
        var song = host.Song;
        if (song == null) return;
        double minB = host.MinTimelineBeat();
        double maxB = host.MaxTimelineBeat();

        // Lineas mayores en segundos
        double stepSec = ChooseTimeStepSec(song, ppb);
        double minSec = Math.Max(0.0, song.BeatToSec(minB));
        double maxSec = Math.Max(minSec + 1.0, song.BeatToSec(maxB));
        double visStartSec = Math.Max(minSec, song.BeatToSec(sb));
        double visEndSec = Math.Min(maxSec, song.BeatToSec(sb + Width / ppb));
        double firstSec = Math.Floor(visStartSec / stepSec) * stepSec;

        using (var secPen = new Pen(Color.FromArgb(26, 30, 44)))
        {
            for (double t = firstSec; t <= visEndSec + stepSec * 0.5; t += stepSec)
            {
                if (t < minSec || t > maxSec) continue;
                int x = BX(song.SecToBeat(t), ppb, sb);
                if (x >= 0 && x <= Width) g.DrawLine(secPen, x, ny, x, ny + areaH);
            }
        }

        // Sub-rejilla de beats sutil cuando hay zoom cercano
        if (ppb >= 8.0)
        {
            int tb = ppb >= 24.0 ? 1 : 4;
            double visStart = Math.Max(minB, sb);
            double visEnd = Math.Min(maxB, sb + Width / ppb + tb);
            int first = (int)Math.Floor(visStart / tb) * tb;
            using (var bp = new Pen(Color.FromArgb(20, 22, 34)))
            {
                for (int beat = first; beat <= visEnd; beat += tb)
                {
                    if (beat < minB || beat > maxB) continue;
                    int x = BX(beat, ppb, sb);
                    if (x >= 0 && x <= Width) g.DrawLine(bp, x, ny, x, ny + areaH);
                }
            }
        }
    }

    void DrawPianoRollTrack(Graphics g, TLSong song, double ppb, double sb, int ny)
    {
        using (var bg = new SolidBrush(Color.FromArgb(12, 12, 20))) g.FillRectangle(bg, 0, ny, Width, NotesH);
        if (song == null || song.Notes.Count == 0) return;

        noteRects.Clear();

        int minP = int.MaxValue, maxP = int.MinValue;
        foreach (var n in song.Notes)
        {
            if (n.Pitch < minP) minP = n.Pitch;
            if (n.Pitch > maxP) maxP = n.Pitch;
        }
        if (minP == int.MaxValue) { minP = 0; maxP = 24; }
        _prMinPitch = minP - 3;
        _prMaxPitch = Math.Max(maxP + 3, _prMinPitch + 12);
        int span = _prMaxPitch - _prMinPitch + 1;
        _prRowH = Math.Max(8.0, Math.Min(22.0, (double)(NotesH - 8) / span));

        // Bandas horizontales de semitonos
        using (var sharpBg = new SolidBrush(Color.FromArgb(18, 18, 28)))
        using (var cLine = new Pen(Color.FromArgb(48, 52, 78)))
        using (var gridLine = new Pen(Color.FromArgb(24, 24, 36)))
        using (var pf = new Font("Consolas", 6.5f))
        using (var pbr = new SolidBrush(Color.FromArgb(95, 105, 130)))
        {
            for (int p = _prMinPitch; p <= _prMaxPitch; p++)
            {
                int rowY = ny + 4 + (int)((_prMaxPitch - p) * _prRowH);
                int rh = Math.Max(6, (int)_prRowH);
                int cls = UltraStarUtils.NoteClassIndex(p);
                if (cls == 1 || cls == 3 || cls == 6 || cls == 8 || cls == 10)
                    g.FillRectangle(sharpBg, 0, rowY, Width, rh);
                g.DrawLine(cls == 0 ? cLine : gridLine, 0, rowY + rh, Width, rowY + rh);
                if (cls == 0 || cls == 7 || _prRowH >= 13)
                    g.DrawString(UltraStarUtils.PitchToNoteName(p), pf, pbr, 3, rowY + 1);
            }
        }

        DrawBeatGrid(g, ppb, sb, ny, NotesH);

        // Separadores visuales de frase
        using (var phrPen = new Pen(Color.FromArgb(55, 120, 180, 255), 1f))
        {
            phrPen.DashStyle = DashStyle.Dash;
            for (int i = 1; i < song.Phrases.Count; i++)
            {
                int x = BX(song.Phrases[i].StartBeat, ppb, sb);
                if (x >= 0 && x <= Width) g.DrawLine(phrPen, x, ny, x, ny + NotesH);
            }
        }

        using (var tf = new Font("Segoe UI", 8f, FontStyle.Bold))
        using (var pf = new Font("Consolas", 6.5f))
        using (var selP = new Pen(Color.FromArgb(255, 232, 80), 2f))
        using (var dimP = new Pen(Color.FromArgb(72, 82, 108), 1f))
        {
            foreach (var n in song.Notes)
            {
                int x1 = BX(n.Beat, ppb, sb);
                int x2 = BX(n.Beat + n.Duration, ppb, sb);
                if (x2 < 0 || x1 > Width) continue;
                int bx = Math.Max(0, x1);
                int bw = Math.Max(4, x2 - x1);
                int clipBw = Math.Min(bw, Width - bx);

                int wy = ny + 4 + (int)((_prMaxPitch - n.Pitch) * _prRowH);
                int rh = Math.Max(12, (int)_prRowH);

                DrawSingleNoteRect(g, n, bx, wy, clipBw, rh, bw, tf, pf, selP, dimP, true);
            }
        }
    }

    void DrawNotesTrack(Graphics g, TLSong song, double ppb, double sb, int ny)
    {
        using (var bg = new SolidBrush(Color.FromArgb(14, 16, 23))) g.FillRectangle(bg, 0, ny, Width, NotesH);

        // Banda superior de FRASES (clips de frase estilo editor de video)
        using (var pbg = new SolidBrush(Color.FromArgb(19, 23, 35)))
            g.FillRectangle(pbg, 0, ny, Width, PHRASE_LANE_H);
        using (var psep = new Pen(Color.FromArgb(46, 54, 76)))
            g.DrawLine(psep, 0, ny + PHRASE_LANE_H - 1, Width, ny + PHRASE_LANE_H - 1);

        int clipsY = ny + PHRASE_LANE_H;
        int clipsH = Math.Max(40, NotesH - PHRASE_LANE_H);

        if (song == null || song.Notes.Count == 0) return;

        noteRects.Clear();
        phraseRects.Clear();

        DrawBeatGrid(g, ppb, sb, ny, NotesH);

        // Agrupar notas por frase
        var phraseMap = new Dictionary<int, List<TLNote>>();
        var phraseOrder = new List<int>();
        foreach (var n in song.Notes)
        {
            List<TLNote> lst;
            if (!phraseMap.TryGetValue(n.PhraseIndex, out lst))
            {
                lst = new List<TLNote>();
                phraseMap[n.PhraseIndex] = lst;
                phraseOrder.Add(n.PhraseIndex);
            }
            lst.Add(n);
        }

        // 1) Dibujar banda superior de FRASES
        using (var pFont = new Font("Segoe UI", 8f, FontStyle.Bold))
        using (var pTxtBr = new SolidBrush(Color.FromArgb(228, 238, 255)))
        using (var pSelTxtBr = new SolidBrush(Color.FromArgb(22, 20, 14)))
        {
            for (int pi = 0; pi < phraseOrder.Count; pi++)
            {
                int pIdx = phraseOrder[pi];
                var lst = phraseMap[pIdx];
                if (lst.Count == 0) continue;

                int pStart = lst[0].Beat;
                int pEnd = lst[0].Beat + lst[0].Duration;
                bool anySel = false;
                var txtSb = new StringBuilder();
                foreach (var n in lst)
                {
                    if (n.Beat < pStart) pStart = n.Beat;
                    if (n.Beat + n.Duration > pEnd) pEnd = n.Beat + n.Duration;
                    if (host.SelectedNotes.Contains(n)) anySel = true;
                    txtSb.Append(n.Text);
                }
                string pText = txtSb.ToString().Trim();

                int x1 = BX(pStart, ppb, sb);
                int x2 = BX(pEnd, ppb, sb);
                if (x2 < 0 || x1 > Width) continue;
                int bx = Math.Max(0, x1);
                int bw = Math.Max(6, x2 - x1);
                int clipBw = Math.Min(bw, Width - bx);
                var pr = new Rectangle(bx, ny + 3, clipBw, PHRASE_LANE_H - 6);
                phraseRects.Add(new PhraseRect { PhraseIdx = pIdx, Rect = pr, StartBeat = pStart, EndBeat = pEnd });

                bool activeNow = (pIdx == host.DisplayPhrase);
                Color pBg = anySel
                    ? Color.FromArgb(225, 180, 48)
                    : (activeNow ? Color.FromArgb(44, 92, 142) : (pi % 2 == 0 ? Color.FromArgb(34, 48, 72) : Color.FromArgb(30, 42, 64)));
                Color pBorder = anySel
                    ? Color.FromArgb(255, 228, 110)
                    : (activeNow ? Color.FromArgb(92, 188, 255) : Color.FromArgb(66, 94, 136));

                using (var br = new SolidBrush(pBg)) g.FillRectangle(br, pr);
                using (var pen = new Pen(pBorder, 1f)) g.DrawRectangle(pen, pr);
                if (!anySel)
                {
                    using (var topBar = new SolidBrush(activeNow ? Color.FromArgb(80, 210, 255) : Color.FromArgb(72, 130, 200)))
                        g.FillRectangle(topBar, pr.X, pr.Y, pr.Width, 2);
                }
                if (clipBw > 18)
                {
                    var oldClip = g.Clip;
                    g.SetClip(pr);
                    g.DrawString(pText, pFont, anySel ? pSelTxtBr : pTxtBr, pr.X + 5, pr.Y + 3);
                    g.Clip = oldClip;
                }
            }
        }

        // 2) Dibujar pista principal de CLIPS / SILABAS (2 carriles alternos amplios estilo editor de video)
        int padY = 10;
        int laneGap = 10;
        int laneH = Math.Max(30, Math.Min(64, (clipsH - padY * 2 - laneGap) / 2));
        int lane0Y = clipsY + padY;
        int lane1Y = lane0Y + laneH + laneGap;

        // Fondo sutil de carriles NLE
        using (var l0 = new SolidBrush(Color.FromArgb(18, 21, 30)))
            g.FillRectangle(l0, 0, lane0Y - 3, Width, laneH + 6);
        using (var l1 = new SolidBrush(Color.FromArgb(16, 19, 27)))
            g.FillRectangle(l1, 0, lane1Y - 3, Width, laneH + 6);
        using (var lsep = new Pen(Color.FromArgb(30, 35, 50)))
        {
            g.DrawLine(lsep, 0, lane0Y + laneH + laneGap / 2, Width, lane0Y + laneH + laneGap / 2);
            g.DrawLine(lsep, 0, lane1Y + laneH + 4, Width, lane1Y + laneH + 4);
        }

        // Separadores verticales sutiles entre frases
        using (var phrPen = new Pen(Color.FromArgb(40, 110, 175, 240), 1f))
        {
            phrPen.DashStyle = DashStyle.Dot;
            for (int i = 1; i < song.Phrases.Count; i++)
            {
                int x = BX(song.Phrases[i].StartBeat, ppb, sb);
                if (x >= 0 && x <= Width) g.DrawLine(phrPen, x, clipsY, x, clipsY + clipsH);
            }
        }

        using (var tf = new Font("Segoe UI", laneH >= 42 ? 9.5f : 8.5f, FontStyle.Bold))
        using (var pf = new Font("Consolas", 7f))
        using (var selP = new Pen(Color.FromArgb(255, 232, 80), 2f))
        using (var dimP = new Pen(Color.FromArgb(62, 72, 96), 1f))
        {
            for (int pi = 0; pi < phraseOrder.Count; pi++)
            {
                int pIdx = phraseOrder[pi];
                var lst = phraseMap[pIdx];
                int wy = (pi % 2 == 0) ? lane0Y : lane1Y;

                foreach (var n in lst)
                {
                    int x1 = BX(n.Beat, ppb, sb);
                    int x2 = BX(n.Beat + n.Duration, ppb, sb);
                    if (x2 < 0 || x1 > Width) continue;
                    int bx = Math.Max(0, x1);
                    int bw = Math.Max(4, x2 - x1);
                    int clipBw = Math.Min(bw, Width - bx);

                    DrawSingleNoteRect(g, n, bx, wy, clipBw, laneH, bw, tf, pf, selP, dimP, false);
                }
            }
        }
    }

    void DrawSingleNoteRect(Graphics g, TLNote n, int bx, int wy, int clipBw, int rowH, int bw, Font tf, Font pf, Pen selP, Pen dimP, bool compact)
    {
        Color accent = NoteClassColor(n.Pitch);
        if (n.Type == "*") accent = Color.FromArgb(250, 206, 48);
        else if (n.Type == "F") accent = Color.FromArgb(120, 134, 156);
        else if (n.Type == "R" || n.Type == "G") accent = Color.FromArgb(225, 118, 52);

        bool inSel = host.SelectedNotes.Contains(n);
        bool isPrimary = (n == host.SelectedNote);
        bool isHover = (n == _hoverNote);

        int py = wy + 1;
        int ph = Math.Max(8, rowH - 2);

        // Cuerpo de clip NLE: fondo oscuro con tinte del color de acento (o iluminado al seleccionar)
        Color bodyTop, bodyBot;
        if (inSel)
        {
            bodyTop = Color.FromArgb(
                Math.Min(255, accent.R / 2 + 105),
                Math.Min(255, accent.G / 2 + 105),
                Math.Min(255, accent.B / 2 + 95));
            bodyBot = Color.FromArgb(
                Math.Min(255, accent.R / 2 + 65),
                Math.Min(255, accent.G / 2 + 65),
                Math.Min(255, accent.B / 2 + 65));
        }
        else if (isHover)
        {
            bodyTop = Color.FromArgb(30 + accent.R / 3, 34 + accent.G / 3, 44 + accent.B / 3);
            bodyBot = Color.FromArgb(20 + accent.R / 4, 24 + accent.G / 4, 34 + accent.B / 4);
        }
        else
        {
            bodyTop = Color.FromArgb(20 + accent.R / 4, 24 + accent.G / 4, 34 + accent.B / 4);
            bodyBot = Color.FromArgb(15 + accent.R / 6, 18 + accent.G / 6, 26 + accent.B / 6);
        }

        if (clipBw > 1 && ph > 1)
        {
            using (var grad = new LinearGradientBrush(new Rectangle(bx, py, clipBw, ph), bodyTop, bodyBot, 90f))
                g.FillRectangle(grad, bx, py, clipBw, ph);
        }
        else
        {
            using (var fill = new SolidBrush(accent))
                g.FillRectangle(fill, bx, py, Math.Max(2, clipBw), ph);
        }

        // Barra superior de color de acento (estilo clip de Premiere / CapCut)
        int topStripe = compact ? 2 : 4;
        using (var accBr = new SolidBrush(accent))
            g.FillRectangle(accBr, bx, py, clipBw, Math.Min(topStripe, ph));

        // Borde del clip
        if (isPrimary)
            g.DrawRectangle(selP, bx, py, Math.Max(1, clipBw - 1), Math.Max(1, ph - 1));
        else if (inSel)
        {
            using (var mp = new Pen(Color.FromArgb(255, 195, 55), 1.5f))
                g.DrawRectangle(mp, bx, py, Math.Max(1, clipBw - 1), Math.Max(1, ph - 1));
        }
        else if (isHover)
        {
            using (var hp = new Pen(Color.FromArgb(170, 215, 255), 1f))
                g.DrawRectangle(hp, bx, py, Math.Max(1, clipBw - 1), Math.Max(1, ph - 1));
        }
        else
            g.DrawRectangle(dimP, bx, py, Math.Max(1, clipBw - 1), Math.Max(1, ph - 1));

        // Manijas de recorte (trim) visibles en hover o seleccion si el clip tiene ancho
        if ((isHover || isPrimary) && clipBw >= 18)
        {
            int hh = Math.Max(6, ph - 10);
            int hy = py + (ph - hh) / 2;
            using (var hb = new SolidBrush(Color.FromArgb(210, 255, 255, 255)))
            {
                g.FillRectangle(hb, bx + 2, hy, 2, hh);
                g.FillRectangle(hb, bx + clipBw - 4, hy, 2, hh);
            }
        }

        // Texto de la silaba/palabra + badge de nota musical
        string word = n.Text.Trim();
        if (word.Length > 0 && bw > 10)
        {
            var oldClip = g.Clip;
            g.SetClip(new Rectangle(bx + 2, py + topStripe, Math.Max(1, clipBw - 4), Math.Max(1, ph - topStripe)));
            Color txtCol = (inSel && n.Type == "*") ? Color.Black : Color.FromArgb(245, 248, 255);
            using (var tb2 = new SolidBrush(txtCol))
            {
                int textY = compact
                    ? wy + Math.Max(0, (rowH - tf.Height) / 2)
                    : py + topStripe + Math.Max(1, (ph - topStripe - tf.Height) / 2 - (ph >= 36 ? 3 : 0));
                g.DrawString(word, tf, tb2, bx + 5, textY);
            }
            if (!compact && clipBw >= 46 && ph >= 32)
            {
                string pLbl = UltraStarUtils.PitchToNoteName(n.Pitch);
                if (n.Type == "*") pLbl = "★ " + pLbl;
                using (var pBr = new SolidBrush(Color.FromArgb(190, 210, 225, 245)))
                {
                    SizeF sz = g.MeasureString(pLbl, pf);
                    g.DrawString(pLbl, pf, pBr, bx + clipBw - sz.Width - 3, py + ph - sz.Height - 1);
                }
            }
            g.Clip = oldClip;
        }

        noteRects.Add(new NoteRect { Note = n, Rect = new Rectangle(bx, wy, clipBw, rowH) });
    }

    void DrawGroupBox(Graphics g, double ppb, double sb, int ny)
    {
        int gs, ge;
        GetGroupBounds(out gs, out ge);
        int x1 = BX(gs, ppb, sb);
        int x2 = BX(ge, ppb, sb);
        if (x2 < -GROUP_HANDLE || x1 > Width + GROUP_HANDLE) return;

        int boxH = Math.Max(30, Height - ny - 4);
        int boxW = Math.Max(4, x2 - x1);
        using (var fill = new SolidBrush(Color.FromArgb(22, 255, 210, 60)))
            g.FillRectangle(fill, x1, ny + 2, boxW, boxH);

        // Barra superior para mover el grupo completo
        int barH = 18;
        using (var barBg = new SolidBrush(Color.FromArgb(205, 225, 175, 42)))
            g.FillRectangle(barBg, x1, ny + 2, boxW, barH);
        using (var barTxt = new SolidBrush(Color.FromArgb(20, 20, 24)))
        using (var f = new Font("Segoe UI", 7.3f, FontStyle.Bold))
        {
            string lbl = boxW >= 140
                ? "↔ Mover bloque (" + host.SelectedNotes.Count + " notas)"
                : (boxW >= 54 ? "↔ Mover" : "↔");
            var oldClip = g.Clip;
            g.SetClip(new Rectangle(x1, ny + 2, boxW, barH));
            g.DrawString(lbl, f, barTxt, x1 + 5, ny + 4);
            g.Clip = oldClip;
        }

        using (var pen = new Pen(Color.FromArgb(225, 255, 215, 70), 1.5f))
        {
            pen.DashStyle = DashStyle.Dot;
            g.DrawRectangle(pen, x1, ny + 2, boxW, boxH);
        }

        int mid = ny + boxH / 2;
        int hh = Math.Min(28, boxH / 3), hw = 8;
        using (var hBrush = new SolidBrush(Color.FromArgb(230, 255, 205, 45)))
        {
            g.FillRectangle(hBrush, x1 - hw, mid - hh, hw, hh * 2);
            g.FillRectangle(hBrush, x2, mid - hh, hw, hh * 2);
        }
        using (var hPen = new Pen(Color.FromArgb(255, 255, 230, 110), 1.5f))
        {
            g.DrawRectangle(hPen, x1 - hw, mid - hh, hw, hh * 2);
            g.DrawRectangle(hPen, x2, mid - hh, hw, hh * 2);
        }
        using (var ab = new SolidBrush(Color.FromArgb(255, 40, 40, 40)))
        {
            g.FillPolygon(ab, new Point[] { new Point(x1 - 2, mid), new Point(x1 - hw + 3, mid - 7), new Point(x1 - hw + 3, mid + 7) });
            g.FillPolygon(ab, new Point[] { new Point(x2 + 2, mid), new Point(x2 + hw - 3, mid - 7), new Point(x2 + hw - 3, mid + 7) });
        }
    }

    void DrawSnapAndHover(Graphics g, TLSong song, double ppb, double sb)
    {
        // Guia vertical cyan cuando el iman (Snap) se engancha al arrastrar
        if (!double.IsNaN(_snapGuideBeat))
        {
            int sx = BX(_snapGuideBeat, ppb, sb);
            if (sx >= 0 && sx <= Width)
            {
                using (var sp = new Pen(Color.FromArgb(230, 60, 235, 255), 1.5f))
                    g.DrawLine(sp, sx, RULER_H, sx, Height);
            }
        }

        // Linea fantasma vertical + timecode al pasar el raton
        if (_hoverX >= 0 && _hoverX <= Width && !_rulerScrubbing && !_rulerZooming && !panning && !rubberBand)
        {
            using (var gp = new Pen(Color.FromArgb(55, 190, 220, 255), 1f))
                g.DrawLine(gp, _hoverX, RULER_H, _hoverX, Height);

            if (_hoverY >= 0 && _hoverY < RULER_H)
            {
                double hBeat = XB(_hoverX, ppb, sb);
                double hSec = Math.Max(0.0, song.BeatToSec(hBeat));
                string tLbl = host.FormatTimecode(hSec);
                using (var f = new Font("Consolas", 7.2f, FontStyle.Bold))
                using (var bg = new SolidBrush(Color.FromArgb(220, 18, 36, 56)))
                using (var fg = new SolidBrush(Color.FromArgb(120, 230, 255)))
                {
                    int lw = (int)g.MeasureString(tLbl, f).Width + 6;
                    int lx = Math.Max(2, Math.Min(Width - lw - 2, _hoverX - lw / 2));
                    g.FillRectangle(bg, lx, RULER_H - 16, lw, 15);
                    g.DrawString(tLbl, f, fg, lx + 3, RULER_H - 15);
                }
            }
        }
    }

    void DrawPlayhead(Graphics g, TLSong song, double ppb, double sb)
    {
        int x = BX(song.SecToBeat(host.CurrentSec), ppb, sb);
        if (x < -10 || x >= Width + 10) return;

        // Halo suave del cabezal
        using (var halo = new Pen(Color.FromArgb(55, 255, 75, 75), 5f))
            g.DrawLine(halo, x, RULER_H, x, Height);
        using (var p = new Pen(Color.FromArgb(255, 72, 72), 1.8f))
            g.DrawLine(p, x, 12, x, Height);

        // Escudo superior estilo Premiere Pro
        Point[] head = new Point[]
        {
            new Point(x - 7, 1),
            new Point(x + 7, 1),
            new Point(x + 7, 11),
            new Point(x, 19),
            new Point(x - 7, 11)
        };
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var hb = new SolidBrush(Color.FromArgb(245, 68, 68)))
            g.FillPolygon(hb, head);
        using (var hp = new Pen(Color.FromArgb(255, 195, 195), 1f))
            g.DrawPolygon(hp, head);
        g.SmoothingMode = SmoothingMode.Default;
    }

    void CloseInlineEditor(bool commit)
    {
        if (_inlineEditBox == null) return;
        var tb = _inlineEditBox;
        var note = _inlineEditNote;
        _inlineEditBox = null;
        _inlineEditNote = null;
        if (commit && note != null)
            host.ApplyInlineNoteText(note, tb.Text);
        if (Controls.Contains(tb)) Controls.Remove(tb);
        tb.Dispose();
        Focus();
        Invalidate();
    }

    void ShowInlineEditor(TLNote note, Rectangle rect)
    {
        CloseInlineEditor(true);
        if (note == null) return;
        _inlineEditNote = note;
        int w = Math.Max(90, Math.Min(240, rect.Width + 24));
        int x = Math.Max(2, Math.Min(Width - w - 2, rect.X));
        int y = Math.Max(RULER_H + 2, Math.Min(Height - 28, rect.Y + Math.Max(0, (rect.Height - 24) / 2)));
        _inlineEditBox = new TextBox
        {
            Text = note.Text.Trim(),
            Left = x, Top = y, Width = w, Height = 24,
            BackColor = Color.FromArgb(14, 22, 38),
            ForeColor = Color.FromArgb(255, 240, 140),
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
        };
        _inlineEditBox.KeyDown += delegate(object s2, KeyEventArgs ke)
        {
            if (ke.KeyCode == Keys.Enter) { ke.SuppressKeyPress = true; CloseInlineEditor(true); }
            else if (ke.KeyCode == Keys.Escape) { ke.SuppressKeyPress = true; CloseInlineEditor(false); }
        };
        _inlineEditBox.LostFocus += delegate { CloseInlineEditor(true); };
        Controls.Add(_inlineEditBox);
        _inlineEditBox.BringToFront();
        _inlineEditBox.Focus();
        _inlineEditBox.SelectAll();
    }

    void ShowClipContextMenu(TLNote note, Point pt)
    {
        if (note == null || host.Song == null) return;
        if (!host.SelectedNotes.Contains(note))
        {
            host.SelectedNotes.Clear();
            host.SelectedNotes.Add(note);
            host.OnNoteSelected(note, true);
        }
        var menu = new ContextMenuStrip();
        menu.Items.Add("✏ Editar texto (doble clic)", null, delegate
        {
            Rectangle r = new Rectangle(pt.X, pt.Y, 90, 28);
            foreach (var nr in noteRects) if (nr.Note == note) { r = nr.Rect; break; }
            ShowInlineEditor(note, r);
        });
        menu.Items.Add("✂ Cortar en cabezal (S)", null, delegate { host.SplitNoteAtPlayhead(); });
        menu.Items.Add("➗ Dividir nota (Ctrl+D)", null, delegate { host.SplitSelectedNote(); });
        menu.Items.Add("🔗 Unir notas (Ctrl+J)", null, delegate { host.MergeSelectedNotes(); });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("📑 Seleccionar frase completa (Ctrl+G)", null, delegate { host.SelectPhraseByIndex(note.PhraseIndex); });
        menu.Items.Add("↩ Cortar frase aquí (Ctrl+B)", null, delegate { host.SplitPhraseAtSelected(); });
        menu.Items.Add("↪ Unir con frase siguiente (Ctrl+M)", null, delegate { host.MergeWithNextPhrase(); });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Tipo: Normal (:)", null, delegate { host.SetNoteTypeDirect(note, ":"); });
        menu.Items.Add("Tipo: Golden ★ (*)", null, delegate { host.SetNoteTypeDirect(note, "*"); });
        menu.Items.Add("Tipo: Libre (F)", null, delegate { host.SetNoteTypeDirect(note, "F"); });
        menu.Items.Add("Tipo: Rap (R)", null, delegate { host.SetNoteTypeDirect(note, "R"); });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("🗑 Eliminar selección (Supr)", null, delegate { host.DeleteSelectedNotes(); });
        menu.Show(this, pt);
    }

    int ApplySnapBeat(int rawBeat, double ppb, HashSet<TLNote> ignoreNotes)
    {
        _snapGuideBeat = double.NaN;
        if (!host.SnapEnabled || (Control.ModifierKeys & Keys.Alt) != 0 || host.Song == null)
            return rawBeat;

        double maxBeatDiff = Math.Max(0.8, 7.0 / Math.Max(0.2, ppb));
        double bestDiff = maxBeatDiff;
        int bestBeat = rawBeat;
        bool snapped = false;

        // 1) Imantar al cabezal rojo (Playhead)
        double playBeat = host.Song.SecToBeat(host.CurrentSec);
        int playInt = (int)Math.Round(playBeat);
        double dPlay = Math.Abs(rawBeat - playInt);
        if (dPlay <= bestDiff)
        {
            bestDiff = dPlay;
            bestBeat = playInt;
            snapped = true;
        }

        // 2) Imantar al borde de inicio/fin de otras notas no seleccionadas
        foreach (var n in host.Song.Notes)
        {
            if (ignoreNotes != null && ignoreNotes.Contains(n)) continue;
            int[] edges = new int[] { n.Beat, n.Beat + n.Duration };
            for (int k = 0; k < 2; k++)
            {
                double d = Math.Abs(rawBeat - edges[k]);
                if (d < bestDiff)
                {
                    bestDiff = d;
                    bestBeat = edges[k];
                    snapped = true;
                }
            }
        }

        if (snapped) _snapGuideBeat = bestBeat;
        return bestBeat;
    }

    int HitTestPhrase(int mx, int my)
    {
        for (int i = phraseRects.Count - 1; i >= 0; i--)
            if (phraseRects[i].Rect.Contains(mx, my)) return phraseRects[i].PhraseIdx;
        return -1;
    }

    void OnDoubleClick(object s, MouseEventArgs e)
    {
        if (host.Song == null) return;
        if (e.Button != MouseButtons.Left) return;
        if (e.Y < RULER_H)
        {
            host.FitAll();
            return;
        }
        for (int i = noteRects.Count - 1; i >= 0; i--)
        {
            if (noteRects[i].Rect.Contains(e.X, e.Y))
            {
                ShowInlineEditor(noteRects[i].Note, noteRects[i].Rect);
                return;
            }
        }
    }

    void OnDown(object s, MouseEventArgs e)
    {
        if (host.Song == null) return;
        CloseInlineEditor(true);
        Focus();
        double ppb = host.PixPerBeat, sb = host.ScrollBeat;
        int sepY = RULER_H + WaveH;
        int notesY = sepY + SEP_H;
        int groupBoxTop = host.PianoRollMode ? notesY : notesY + PHRASE_LANE_H;
        bool ctrl = (Control.ModifierKeys & Keys.Control) != 0;

        // Separador entre forma de onda y pistas
        if (e.Button == MouseButtons.Left && e.Y >= sepY - 4 && e.Y <= sepY + 4 && e.Y >= RULER_H)
        {
            _dragWaveSep = true;
            _dragWaveSepAnchor = e.Y;
            _dragWaveSepOrig = host.UserWaveHeight;
            Cursor = Cursors.SizeNS;
            Capture = true;
            return;
        }

        // Boton central = pan estilo editor de video
        if (e.Button == MouseButtons.Middle)
        {
            panning = true;
            panAnchorX = e.X;
            panAnchorBeat = host.ScrollBeat;
            Cursor = Cursors.Hand;
            Capture = true;
            return;
        }

        // Boton derecho: sobre un clip abre menu contextual; en vacio hace pan
        if (e.Button == MouseButtons.Right)
        {
            var rHit = HitTest(e.X, e.Y);
            if (rHit != null)
            {
                ShowClipContextMenu(rHit, e.Location);
                return;
            }
            panning = true;
            panAnchorX = e.X;
            panAnchorBeat = host.ScrollBeat;
            Cursor = Cursors.Hand;
            Capture = true;
            return;
        }

        if (e.Button == MouseButtons.Left)
        {
            // Arrastrar directamente las marcas de recorte [ IN / OUT ]
            int trimHit = HitTrimHandle(e.X, e.Y, ppb, sb);
            if (trimHit != 0)
            {
                _dragTrimMode = trimHit;
                Cursor = Cursors.SizeWE;
                Capture = true;
                return;
            }

            // Clic en la REGLA DE TIEMPO: scrubbing continuo horizontal o zoom vertical al arrastrar arriba/abajo
            if (e.Y < RULER_H)
            {
                _rulerScrubbing = true;
                _rulerZooming = false;
                _rulerAnchorX = e.X;
                _rulerAnchorY = e.Y;
                _rulerAnchorBeat = XB(e.X, ppb, sb);
                _rulerAnchorPpb = ppb;
                host.SeekToBeat(_rulerAnchorBeat);
                Capture = true;
                return;
            }

            // Clic en la forma de onda: scrubbing directo del cabezal
            if (e.Y < sepY)
            {
                _rulerScrubbing = true;
                _rulerZooming = false;
                _rulerAnchorX = e.X;
                _rulerAnchorY = e.Y;
                _rulerAnchorBeat = XB(e.X, ppb, sb);
                _rulerAnchorPpb = ppb;
                host.SeekToBeat(_rulerAnchorBeat);
                Capture = true;
                return;
            }

            // Clic en la banda superior de FRASES (selecciona y permite arrastrar la frase completa en bloque)
            if (!host.PianoRollMode && e.Y >= notesY && e.Y < notesY + PHRASE_LANE_H)
            {
                int pIdx = HitTestPhrase(e.X, e.Y);
                if (pIdx >= 0)
                {
                    host.SelectPhraseByIndex(pIdx);
                    if (host.SelectedNotes.Count > 0)
                    {
                        int gs, ge;
                        GetGroupBounds(out gs, out ge);
                        host.PushUndo();
                        dragGroupMove = true;
                        groupOrigStart = gs;
                        groupOrigEnd = ge;
                        dragAnchorX = e.X;
                        dragAnchorY = e.Y;
                        dragOrigBeats.Clear();
                        dragOrigPitches.Clear();
                        foreach (var sn in host.SelectedNotes)
                        {
                            dragOrigBeats[sn] = sn.Beat;
                            dragOrigPitches[sn] = sn.Pitch;
                        }
                        Cursor = Cursors.SizeAll;
                        Capture = true;
                        Invalidate();
                    }
                    return;
                }
            }

            if (e.Y >= groupBoxTop)
            {
                if (host.SelectedNotes.Count > 1 && !ctrl)
                {
                    int gs, ge;
                    GetGroupBounds(out gs, out ge);
                    int gx1 = BX(gs, ppb, sb);
                    int gx2 = BX(ge, ppb, sb);
                    int boxH = Math.Max(30, Height - groupBoxTop - 4);
                    int mid = groupBoxTop + boxH / 2;
                    int hh = Math.Min(28, boxH / 3), hw = GROUP_HANDLE;
                    bool onLeft  = e.X >= gx1 - hw && e.X <= gx1 && e.Y >= mid - hh && e.Y <= mid + hh;
                    bool onRight = e.X >= gx2 && e.X <= gx2 + hw && e.Y >= mid - hh && e.Y <= mid + hh;
                    if (onLeft || onRight)
                    {
                        host.PushUndo();
                        dragGroupLeft = onLeft;
                        dragGroupRight = onRight;
                        groupOrigStart = gs;
                        groupOrigEnd = ge;
                        dragAnchorX = e.X;
                        dragOrigBeats.Clear();
                        dragOrigDurs.Clear();
                        foreach (var sn in host.SelectedNotes)
                        {
                            dragOrigBeats[sn] = sn.Beat;
                            dragOrigDurs[sn] = sn.Duration;
                        }
                        Capture = true;
                        Invalidate();
                        return;
                    }

                    // Clic en cualquier parte dentro del cuadro de seleccion => mover grupo completo en bloque
                    if (e.X >= gx1 && e.X <= Math.Max(gx1 + 4, gx2))
                    {
                        host.PushUndo();
                        dragGroupMove = true;
                        groupOrigStart = gs;
                        groupOrigEnd = ge;
                        dragAnchorX = e.X;
                        dragAnchorY = e.Y;
                        dragOrigBeats.Clear();
                        dragOrigPitches.Clear();
                        foreach (var sn in host.SelectedNotes)
                        {
                            dragOrigBeats[sn] = sn.Beat;
                            dragOrigPitches[sn] = sn.Pitch;
                        }
                        Cursor = Cursors.SizeAll;
                        Capture = true;
                        Invalidate();
                        return;
                    }
                }

                var hit = HitTest(e.X, e.Y);
                if (hit != null)
                {
                    if (ctrl)
                    {
                        if (host.SelectedNotes.Contains(hit)) host.SelectedNotes.Remove(hit);
                        else host.SelectedNotes.Add(hit);
                        host.OnNoteSelected(host.SelectedNotes.Count > 0 ? host.SelectedNotes[host.SelectedNotes.Count - 1] : null, true);
                    }
                    else
                    {
                        if (!host.SelectedNotes.Contains(hit))
                        {
                            host.SelectedNotes.Clear();
                            host.SelectedNotes.Add(hit);
                        }
                        host.OnNoteSelected(hit, true);

                        host.PushUndo();
                        dragNote = hit;
                        dragAnchorX = e.X;
                        dragAnchorY = e.Y;
                        dragOrigBeat = hit.Beat;
                        dragOrigDur = hit.Duration;

                        dragOrigBeats.Clear();
                        dragOrigPitches.Clear();
                        foreach (var sn in host.SelectedNotes)
                        {
                            dragOrigBeats[sn] = sn.Beat;
                            dragOrigPitches[sn] = sn.Pitch;
                        }

                        int nx1 = BX(hit.Beat, ppb, sb), nx2 = BX(hit.Beat + hit.Duration, ppb, sb);
                        int nw = nx2 - nx1;
                        if (host.SelectedNotes.Count > 1 || nw < 12)
                        {
                            dragLeft = false;
                            dragRight = false;
                        }
                        else
                        {
                            int ez = Math.Min(EDGE_ZONE, Math.Max(3, nw / 4));
                            dragLeft = (e.X - nx1) <= ez;
                            dragRight = (nx2 - e.X) <= ez && !dragLeft;
                        }
                        Capture = true;
                    }
                    Invalidate();
                }
                else
                {
                    if (!ctrl) { host.SelectedNotes.Clear(); host.OnNoteSelected(null, true); }
                    rubberBand = true;
                    rubberStart = rubberCurrent = e.Location;
                    Capture = true;
                    Invalidate();
                }
            }
        }
    }

    void OnMove(object s, MouseEventArgs e)
    {
        _hoverX = e.X;
        _hoverY = e.Y;
        double ppb = host.PixPerBeat, sb = host.ScrollBeat;
        int sepY = RULER_H + WaveH;
        int notesY = sepY + SEP_H;
        int groupBoxTop = host.PianoRollMode ? notesY : notesY + PHRASE_LANE_H;

        if (_dragTrimMode != 0 && host.Song != null)
        {
            double sec = host.Song.BeatToSec(XB(e.X, ppb, sb));
            if (_dragTrimMode == 1) host.SetTrimStart(sec);
            else if (_dragTrimMode == 2) host.SetTrimEnd(sec);
            return;
        }

        // Scrubbing horizontal / Zoom vertical al arrastrar desde la Regla (estilo Ableton / Premiere)
        if (_rulerScrubbing)
        {
            if (_rulerAnchorY < RULER_H && !_rulerZooming && Math.Abs(e.Y - _rulerAnchorY) > 10 && Math.Abs(e.Y - _rulerAnchorY) > Math.Abs(e.X - _rulerAnchorX) * 1.1)
            {
                _rulerZooming = true;
                Cursor = Cursors.SizeNS;
            }
            if (_rulerZooming)
            {
                // Bajar el raton = acercar zoom; subir = alejar zoom, anclado al punto donde hiciste clic
                double dy = e.Y - _rulerAnchorY;
                double factor = Math.Pow(1.012, dy);
                host.ZoomAtBeat(_rulerAnchorBeat, _rulerAnchorX, _rulerAnchorPpb * factor);
            }
            else
            {
                host.SeekToBeat(XB(e.X, ppb, sb));
            }
            return;
        }

        if (_dragWaveSep)
        {
            int delta = e.Y - _dragWaveSepAnchor;
            host.UserWaveHeight = Math.Max(WAVE_MIN, Math.Min(WAVE_MAX, _dragWaveSepOrig + delta));
            Invalidate();
            return;
        }

        if (panning)
        {
            double deltaBeat = (panAnchorX - e.X) / ppb;
            host.ScrollBeat = host.ClampScroll(panAnchorBeat + deltaBeat);
            host.UpdateScrollBar();
            Invalidate();
            return;
        }

        if (rubberBand) { rubberCurrent = e.Location; Invalidate(); return; }

        int minNoteBeat = (int)Math.Ceiling(host.MinTimelineBeat());

        if (dragGroupMove)
        {
            int rawDb = (int)Math.Round((e.X - dragAnchorX) / ppb);
            var ign = new HashSet<TLNote>(host.SelectedNotes);
            int snappedStart = ApplySnapBeat(groupOrigStart + rawDb, ppb, ign);
            int dbMove = snappedStart - groupOrigStart;
            if (groupOrigStart + dbMove < minNoteBeat) dbMove = minNoteBeat - groupOrigStart;
            int dpMove = host.PianoRollMode ? (int)Math.Round((dragAnchorY - e.Y) / Math.Max(6.0, _prRowH)) : 0;
            foreach (var sn in host.SelectedNotes)
            {
                int orig;
                if (dragOrigBeats.TryGetValue(sn, out orig))
                    sn.Beat = orig + dbMove;
                if (host.PianoRollMode)
                {
                    int op;
                    if (dragOrigPitches.TryGetValue(sn, out op))
                        sn.Pitch = Math.Max(-24, Math.Min(48, op + dpMove));
                }
            }
            Invalidate();
            return;
        }

        if (dragGroupLeft || dragGroupRight)
        {
            int gdelta = (int)Math.Round((e.X - dragAnchorX) / ppb);
            int origSpan = groupOrigEnd - groupOrigStart;
            if (origSpan >= 1)
            {
                if (dragGroupRight)
                {
                    int newEnd = groupOrigEnd + gdelta;
                    if (newEnd > groupOrigStart + 1)
                    {
                        double scale = (double)(newEnd - groupOrigStart) / origSpan;
                        foreach (var sn in host.SelectedNotes)
                        {
                            int ob, od;
                            if (dragOrigBeats.TryGetValue(sn, out ob) && dragOrigDurs.TryGetValue(sn, out od))
                            {
                                sn.Beat = Math.Max(minNoteBeat, groupOrigStart + (int)Math.Round((ob - groupOrigStart) * scale));
                                sn.Duration = Math.Max(1, (int)Math.Round(od * scale));
                            }
                        }
                    }
                }
                else
                {
                    int newStart = groupOrigStart + gdelta;
                    if (groupOrigEnd - newStart >= 1)
                    {
                        double scale = (double)(groupOrigEnd - newStart) / origSpan;
                        foreach (var sn in host.SelectedNotes)
                        {
                            int ob, od;
                            if (dragOrigBeats.TryGetValue(sn, out ob) && dragOrigDurs.TryGetValue(sn, out od))
                            {
                                sn.Beat = Math.Max(minNoteBeat, groupOrigEnd - (int)Math.Round((groupOrigEnd - ob) * scale));
                                sn.Duration = Math.Max(1, (int)Math.Round(od * scale));
                            }
                        }
                    }
                }
            }
            PreventNoteOverlaps();
            Invalidate();
            return;
        }

        if (!_dragWaveSep && !panning && !rubberBand && e.Y >= sepY - 4 && e.Y <= sepY + 4 && e.Y >= RULER_H)
        { Cursor = Cursors.SizeNS; Invalidate(); return; }

        if (dragNote == null)
        {
            _snapGuideBeat = double.NaN;
            if (HitTrimHandle(e.X, e.Y, ppb, sb) != 0)
            {
                _hoverNote = null;
                Cursor = Cursors.SizeWE;
                Invalidate();
                return;
            }
            if (e.Y < RULER_H)
            {
                _hoverNote = null;
                Cursor = Cursors.HSplit;
                Invalidate();
                return;
            }
            if (!host.PianoRollMode && e.Y >= notesY && e.Y < notesY + PHRASE_LANE_H)
            {
                _hoverNote = null;
                Cursor = HitTestPhrase(e.X, e.Y) >= 0 ? Cursors.SizeAll : Cursors.Default;
                Invalidate();
                return;
            }
            if (e.Y >= groupBoxTop)
            {
                if (host.SelectedNotes.Count > 1)
                {
                    int gs, ge;
                    GetGroupBounds(out gs, out ge);
                    int gx1 = BX(gs, ppb, sb), gx2 = BX(ge, ppb, sb);
                    int boxH = Math.Max(30, Height - groupBoxTop - 4);
                    int mid = groupBoxTop + boxH / 2;
                    int hh = Math.Min(28, boxH / 3), hw = GROUP_HANDLE;
                    bool nearLeft  = e.X >= gx1 - hw && e.X <= gx1 && e.Y >= mid - hh && e.Y <= mid + hh;
                    bool nearRight = e.X >= gx2 && e.X <= gx2 + hw && e.Y >= mid - hh && e.Y <= mid + hh;
                    if (nearLeft || nearRight) { _hoverNote = null; Cursor = Cursors.SizeWE; Invalidate(); return; }
                    if (e.X >= gx1 && e.X <= Math.Max(gx1 + 4, gx2)) { _hoverNote = null; Cursor = Cursors.SizeAll; Invalidate(); return; }
                }
                var hv = HitTest(e.X, e.Y);
                _hoverNote = hv;
                if (hv != null)
                {
                    int nx1 = BX(hv.Beat, ppb, sb), nx2 = BX(hv.Beat + hv.Duration, ppb, sb);
                    int nw = nx2 - nx1;
                    if (nw < 12) Cursor = Cursors.SizeAll;
                    else
                    {
                        int ez = Math.Min(EDGE_ZONE, Math.Max(3, nw / 4));
                        Cursor = ((e.X - nx1) <= ez || (nx2 - e.X) <= ez) ? Cursors.SizeWE : Cursors.SizeAll;
                    }
                }
                else Cursor = Cursors.Default;
                Invalidate();
                return;
            }
            _hoverNote = null;
            Cursor = Cursors.Default;
            Invalidate();
            return;
        }

        int db = (int)Math.Round((e.X - dragAnchorX) / ppb);
        var ignSingle = new HashSet<TLNote>(host.SelectedNotes);

        if (dragLeft)
        {
            int targetBeat = ApplySnapBeat(dragOrigBeat + db, ppb, ignSingle);
            int nb = Math.Max(minNoteBeat, targetBeat);
            int nd = dragOrigBeat + dragOrigDur - nb;
            if (nd >= 1) { dragNote.Beat = nb; dragNote.Duration = nd; PreventNoteOverlaps(); }
        }
        else if (dragRight)
        {
            int targetEnd = ApplySnapBeat(dragOrigBeat + dragOrigDur + db, ppb, ignSingle);
            dragNote.Duration = Math.Max(1, targetEnd - dragOrigBeat);
            PreventNoteOverlaps();
        }
        else
        {
            int targetStart = ApplySnapBeat(dragOrigBeat + db, ppb, ignSingle);
            int snappedDb = targetStart - dragOrigBeat;
            int dp = host.PianoRollMode ? (int)Math.Round((dragAnchorY - e.Y) / Math.Max(6.0, _prRowH)) : 0;
            foreach (var sn in host.SelectedNotes)
            {
                int orig;
                if (dragOrigBeats.TryGetValue(sn, out orig))
                    sn.Beat = Math.Max(minNoteBeat, orig + snappedDb);
                if (host.PianoRollMode)
                {
                    int op;
                    if (dragOrigPitches.TryGetValue(sn, out op))
                        sn.Pitch = Math.Max(-24, Math.Min(48, op + dp));
                }
            }
            PreventNoteOverlaps();
        }
        Invalidate();
    }

    void OnUp(object s, MouseEventArgs e)
    {
        _snapGuideBeat = double.NaN;

        if (_rulerScrubbing)
        {
            _rulerScrubbing = false;
            _rulerZooming = false;
            Capture = false;
            Cursor = Cursors.Default;
            Invalidate();
            return;
        }

        if (_dragTrimMode != 0)
        {
            _dragTrimMode = 0; Capture = false; Cursor = Cursors.Default;
            Invalidate(); return;
        }

        if (_dragWaveSep)
        {
            _dragWaveSep = false; Capture = false; Cursor = Cursors.Default;
            host.SaveLayout(); Invalidate(); return;
        }

        if (panning)
        { panning = false; Capture = false; Cursor = Cursors.Default; return; }

        if (rubberBand)
        {
            rubberBand = false;
            var r = GetRubberRect();
            bool ctrl = (Control.ModifierKeys & Keys.Control) != 0;
            if (r.Width > 4 || r.Height > 4)
            {
                if (!ctrl) host.SelectedNotes.Clear();
                foreach (var nr in noteRects)
                    if (r.IntersectsWith(nr.Rect) && !host.SelectedNotes.Contains(nr.Note))
                        host.SelectedNotes.Add(nr.Note);
                host.OnNoteSelected(host.SelectedNotes.Count > 0 ? host.SelectedNotes[0] : null, true);
            }
            Capture = false;
            Invalidate();
            return;
        }

        if (dragGroupMove || dragGroupLeft || dragGroupRight)
        {
            dragGroupMove = dragGroupLeft = dragGroupRight = false;
            Capture = false; Cursor = Cursors.Default;
            if (host.Song != null)
            {
                host.Song.Notes.Sort(delegate(TLNote a, TLNote b2) { return a.Beat.CompareTo(b2.Beat); });
                host.Song.RebuildPhrases();
            }
            host.UpdateInspector();
            Invalidate();
            return;
        }

        if (dragNote != null)
        {
            if (host.Song != null) host.Song.RebuildPhrases();
            host.OnNoteSelected(dragNote, true);
        }
        Capture = false; dragNote = null; Cursor = Cursors.Default;
        Invalidate();
    }

    static Color NoteClassColor(int pitch)
    {
        switch (UltraStarUtils.NoteClassIndex(pitch))
        {
            case 0:  return Color.FromArgb(232, 76, 60);   // C
            case 1:  return Color.FromArgb(200, 100, 50);  // C#
            case 2:  return Color.FromArgb(230, 126, 34);  // D
            case 3:  return Color.FromArgb(210, 170, 40);  // D#
            case 4:  return Color.FromArgb(230, 185, 25);  // E
            case 5:  return Color.FromArgb(120, 195, 60);  // F
            case 6:  return Color.FromArgb(46, 195, 113);  // F#
            case 7:  return Color.FromArgb(30, 175, 160);  // G
            case 8:  return Color.FromArgb(52, 148, 219);  // G#
            case 9:  return Color.FromArgb(100, 105, 205); // A
            case 10: return Color.FromArgb(155, 89, 182);  // A#
            case 11: return Color.FromArgb(200, 70, 150);  // B
            default: return Color.FromArgb(55, 100, 210);
        }
    }

    void OnWheel(object s, MouseEventArgs e)
    {
        if (host.Song == null) return;
        bool onRuler = (e.Y < RULER_H);
        bool ctrl = (Control.ModifierKeys & Keys.Control) != 0;
        bool shift = (Control.ModifierKeys & Keys.Shift) != 0;

        // Rueda sobre la REGLA o con Ctrl/Shift => ZOOM directo anclado al cursor
        if (onRuler || ctrl || shift)
        {
            double anchorBeat = host.ScrollBeat + e.X / host.PixPerBeat;
            double mult = e.Delta > 0 ? (shift ? 1.55 : 1.32) : (shift ? 1.0 / 1.55 : 1.0 / 1.32);
            host.ZoomAtBeat(anchorBeat, e.X, host.PixPerBeat * mult);
        }
        else
        {
            host.ScrollBeat = host.ClampScroll(host.ScrollBeat + (e.Delta > 0 ? -1 : 1) * host.VisibleBeats() * 0.16);
            host.UpdateScrollBar();
            Invalidate();
        }
    }

    int BX(int beat, double ppb, double sb)    { return (int)((beat - sb) * ppb); }
    int BX(double beat, double ppb, double sb) { return (int)((beat - sb) * ppb); }
    double XB(int x, double ppb, double sb)    { return sb + x / ppb; }

    TLNote HitTest(int mx, int my)
    {
        for (int i = noteRects.Count - 1; i >= 0; i--)
            if (noteRects[i].Rect.Contains(mx, my)) return noteRects[i].Note;
        return null;
    }

    string FmtBeat(int beat, TLSong song)
    {
        double sec = song.BeatToSec(beat);
        if (sec < 0) sec = 0;
        return (int)(sec / 60) + ":" + ((int)(sec % 60)).ToString("00");
    }

    void GetGroupBounds(out int start, out int end)
    {
        start = int.MaxValue;
        end = int.MinValue;
        foreach (var n in host.SelectedNotes)
        {
            if (n.Beat < start) start = n.Beat;
            int ne = n.Beat + n.Duration;
            if (ne > end) end = ne;
        }
        if (start == int.MaxValue) { start = 0; end = 0; }
    }

    // Evita solapamientos dentro de la misma frase SIN borrar pausas legitimas entre palabras
    void PreventNoteOverlaps()
    {
        if (host.Song == null) return;
        int minAllowed = (int)Math.Ceiling(host.MinTimelineBeat());
        var notes = host.Song.Notes;
        int i = 0;
        while (i < notes.Count)
        {
            int pi = notes[i].PhraseIndex;
            int j = i + 1;
            while (j < notes.Count && notes[j].PhraseIndex == pi) j++;
            if (notes[i].Beat < minAllowed)
            {
                int shift = minAllowed - notes[i].Beat;
                for (int k = i; k < j; k++) notes[k].Beat += shift;
            }
            for (int k = i + 1; k < j; k++)
            {
                int prevEnd = notes[k - 1].Beat + notes[k - 1].Duration;
                if (notes[k].Beat < prevEnd)
                    notes[k].Beat = prevEnd;
            }
            i = j;
        }
    }

    Rectangle GetRubberRect()
    {
        return new Rectangle(
            Math.Min(rubberStart.X, rubberCurrent.X),
            Math.Min(rubberStart.Y, rubberCurrent.Y),
            Math.Abs(rubberCurrent.X - rubberStart.X),
            Math.Abs(rubberCurrent.Y - rubberStart.Y));
    }

    void DrawRubberBand(Graphics g)
    {
        var r = GetRubberRect();
        if (r.Width < 2 && r.Height < 2) return;
        using (var fill = new SolidBrush(Color.FromArgb(40, 140, 180, 255)))
            g.FillRectangle(fill, r);
        using (var pen = new Pen(Color.FromArgb(200, 160, 210, 255), 1f))
        {
            pen.DashStyle = DashStyle.Dash;
            g.DrawRectangle(pen, r);
        }
    }
}

// ─── Timeline Navigator Bar (Minimapa + Zoom interactivo estilo Premiere Pro) ──

public class TimelineNavigatorBar : Control
{
    private TimelineEditorForm host;
    private int _dragMode = 0; // 0=none, 1=pan, 2=leftHandle(zoom), 3=rightHandle(zoom)
    private int _anchorX;
    private double _anchorStart, _anchorEnd;
    private const int HANDLE_W = 10;

    public TimelineNavigatorBar(TimelineEditorForm host)
    {
        this.host = host;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        UpdateStyles();
        BackColor = Color.FromArgb(14, 16, 24);
        MouseDown += OnNavDown;
        MouseMove += OnNavMove;
        MouseUp += OnNavUp;
        MouseDoubleClick += delegate { host.FitAll(); };
        MouseWheel += OnNavWheel;
    }

    void GetViewPixels(out int vx1, out int vx2)
    {
        vx1 = 0; vx2 = Math.Max(20, Width);
        if (host.Song == null || Width <= 4) return;
        double minB = host.MinTimelineBeat();
        double maxB = host.MaxTimelineBeat();
        double span = Math.Max(1.0, maxB - minB);

        double sB = host.ScrollBeat;
        double eB = Math.Min(maxB, sB + host.VisibleBeats());
        vx1 = (int)Math.Round(((sB - minB) / span) * Width);
        vx2 = (int)Math.Round(((eB - minB) / span) * Width);
        vx1 = Math.Max(0, Math.Min(Width - 22, vx1));
        vx2 = Math.Max(vx1 + 22, Math.Min(Width, vx2));
    }

    double XToBeat(int x)
    {
        double minB = host.MinTimelineBeat();
        double maxB = host.MaxTimelineBeat();
        double frac = Math.Max(0.0, Math.Min(1.0, (double)x / Math.Max(1, Width)));
        return minB + frac * (maxB - minB);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);

        using (var topBorder = new Pen(Color.FromArgb(46, 52, 72)))
            g.DrawLine(topBorder, 0, 0, Width, 0);

        var song = host.Song;
        if (song == null || Width < 20) return;

        double minB = host.MinTimelineBeat();
        double maxB = host.MaxTimelineBeat();
        double span = Math.Max(1.0, maxB - minB);

        // 1) Mini-onda de toda la cancion
        var peaks = host.WaveformPeaks;
        if (peaks != null && peaks.Length > 0)
        {
            int cy = Height / 2;
            int maxPh = Math.Max(3, Height / 2 - 4);
            const double pps = 20.0;
            using (var wp = new Pen(Color.FromArgb(75, 70, 155, 225), 1f))
            {
                for (int px = 0; px < Width; px += 2)
                {
                    double b = minB + (px / (double)Width) * span;
                    double sec = song.BeatToSec(b);
                    int idx = (int)(sec * pps);
                    if (idx < 0 || idx >= peaks.Length) continue;
                    int ph = Math.Max(1, Math.Min(maxPh, (int)(peaks[idx] * maxPh * 2.2)));
                    g.DrawLine(wp, px, cy - ph, px, cy + ph);
                }
            }
        }

        // 2) Mini-clips de notas en el borde inferior
        using (var nb = new SolidBrush(Color.FromArgb(140, 235, 190, 68)))
        {
            int ny = Height - 6;
            foreach (var n in song.Notes)
            {
                int x1 = (int)(((n.Beat - minB) / span) * Width);
                int x2 = (int)(((n.Beat + n.Duration - minB) / span) * Width);
                int bw = Math.Max(1, x2 - x1);
                g.FillRectangle(nb, x1, ny, bw, 3);
            }
        }

        // 3) Ventana de viewport + sombreado exterior + manijas de zoom
        int vx1, vx2;
        GetViewPixels(out vx1, out vx2);
        using (var dim = new SolidBrush(Color.FromArgb(135, 6, 8, 12)))
        {
            if (vx1 > 0) g.FillRectangle(dim, 0, 1, vx1, Height - 1);
            if (vx2 < Width) g.FillRectangle(dim, vx2, 1, Width - vx2, Height - 1);
        }

        int vw = Math.Max(22, vx2 - vx1);
        using (var vFill = new SolidBrush(Color.FromArgb(42, 78, 185, 255)))
            g.FillRectangle(vFill, vx1, 2, vw, Height - 4);
        using (var vPen = new Pen(Color.FromArgb(195, 95, 200, 255), 1.5f))
            g.DrawRectangle(vPen, vx1, 2, vw - 1, Height - 5);

        // Manijas laterales redondas para hacer ZOOM estirando/encogiendo la ventana
        using (var hFill = new SolidBrush(Color.FromArgb(230, 88, 195, 255)))
        using (var grip = new Pen(Color.FromArgb(18, 28, 42), 1.2f))
        {
            int hy = 3, hh = Height - 6;
            g.FillRectangle(hFill, vx1, hy, HANDLE_W, hh);
            g.FillRectangle(hFill, vx2 - HANDLE_W, hy, HANDLE_W, hh);
            g.DrawLine(grip, vx1 + 3, hy + 4, vx1 + 3, hy + hh - 4);
            g.DrawLine(grip, vx1 + 6, hy + 4, vx1 + 6, hy + hh - 4);
            g.DrawLine(grip, vx2 - HANDLE_W + 3, hy + 4, vx2 - HANDLE_W + 3, hy + hh - 4);
            g.DrawLine(grip, vx2 - HANDLE_W + 6, hy + 4, vx2 - HANDLE_W + 6, hy + hh - 4);
        }

        // 4) Zonas de recorte [ IN / OUT ] en el minimapa global
        if (host.TrimStartSec > 0.05)
        {
            int inPx = (int)Math.Round(((song.SecToBeat(host.TrimStartSec) - minB) / span) * Width);
            int wCut = Math.Max(0, Math.Min(Width, inPx));
            if (wCut > 0)
            {
                using (var cutB = new SolidBrush(Color.FromArgb(110, 180, 28, 38)))
                    g.FillRectangle(cutB, 0, 1, wCut, Height - 2);
            }
            if (inPx >= 0 && inPx <= Width)
            {
                using (var inP = new Pen(Color.FromArgb(52, 232, 198), 2f))
                    g.DrawLine(inP, inPx, 1, inPx, Height - 1);
            }
        }
        if (host.TrimEndSec > 0.05)
        {
            int outPx = (int)Math.Round(((song.SecToBeat(host.TrimEndSec) - minB) / span) * Width);
            int sx = Math.Max(0, Math.Min(Width, outPx));
            if (sx < Width)
            {
                using (var cutB = new SolidBrush(Color.FromArgb(110, 180, 28, 38)))
                    g.FillRectangle(cutB, sx, 1, Width - sx, Height - 2);
            }
            if (outPx >= 0 && outPx <= Width)
            {
                using (var outP = new Pen(Color.FromArgb(255, 148, 62), 2f))
                    g.DrawLine(outP, outPx, 1, outPx, Height - 1);
            }
        }

        // 5) Linea roja del Playhead en vivo
        int phX = (int)Math.Round(((song.SecToBeat(host.CurrentSec) - minB) / span) * Width);
        if (phX >= 0 && phX <= Width)
        {
            using (var pp = new Pen(Color.FromArgb(255, 72, 72), 1.8f))
                g.DrawLine(pp, phX, 1, phX, Height - 1);
        }
    }

    void OnNavDown(object s, MouseEventArgs e)
    {
        if (host.Song == null || e.Button != MouseButtons.Left) return;
        int vx1, vx2;
        GetViewPixels(out vx1, out vx2);
        _anchorX = e.X;
        _anchorStart = host.ScrollBeat;
        _anchorEnd = Math.Min(host.MaxTimelineBeat(), host.ScrollBeat + host.VisibleBeats());

        if (e.X >= vx1 - 3 && e.X <= vx1 + HANDLE_W + 2)
        {
            _dragMode = 2; // Zoom borde izquierdo
            Cursor = Cursors.SizeWE;
        }
        else if (e.X >= vx2 - HANDLE_W - 2 && e.X <= vx2 + 3)
        {
            _dragMode = 3; // Zoom borde derecho
            Cursor = Cursors.SizeWE;
        }
        else if (e.X > vx1 + HANDLE_W && e.X < vx2 - HANDLE_W)
        {
            _dragMode = 1; // Desplazar ventana (Pan)
            Cursor = Cursors.SizeAll;
        }
        else
        {
            // Clic fuera => centrar viewport ahi y comenzar pan
            double targetCenter = XToBeat(e.X);
            double vis = host.VisibleBeats();
            host.ScrollBeat = host.ClampScroll(targetCenter - vis * 0.5);
            host.UpdateScrollBar();
            _anchorStart = host.ScrollBeat;
            _anchorEnd = Math.Min(host.MaxTimelineBeat(), host.ScrollBeat + vis);
            _dragMode = 1;
            Cursor = Cursors.SizeAll;
            host.InvalidateTimeline();
        }
        Capture = true;
    }

    void OnNavMove(object s, MouseEventArgs e)
    {
        if (host.Song == null) return;
        if (_dragMode == 0)
        {
            int vx1, vx2;
            GetViewPixels(out vx1, out vx2);
            if ((e.X >= vx1 - 3 && e.X <= vx1 + HANDLE_W + 2) || (e.X >= vx2 - HANDLE_W - 2 && e.X <= vx2 + 3))
                Cursor = Cursors.SizeWE;
            else if (e.X > vx1 + HANDLE_W && e.X < vx2 - HANDLE_W)
                Cursor = Cursors.SizeAll;
            else
                Cursor = Cursors.Hand;
            return;
        }

        double minB = host.MinTimelineBeat();
        double maxB = host.MaxTimelineBeat();
        double span = Math.Max(1.0, maxB - minB);
        double deltaBeats = ((e.X - _anchorX) / (double)Math.Max(1, Width)) * span;

        if (_dragMode == 1)
        {
            host.ScrollBeat = host.ClampScroll(_anchorStart + deltaBeats);
            host.UpdateScrollBar();
            host.InvalidateTimeline();
        }
        else if (_dragMode == 2)
        {
            host.SetViewportBeats(_anchorStart + deltaBeats, _anchorEnd);
        }
        else if (_dragMode == 3)
        {
            host.SetViewportBeats(_anchorStart, _anchorEnd + deltaBeats);
        }
    }

    void OnNavUp(object s, MouseEventArgs e)
    {
        _dragMode = 0;
        Capture = false;
        Cursor = Cursors.Default;
    }

    void OnNavWheel(object s, MouseEventArgs e)
    {
        if (host.Song == null) return;
        double mult = e.Delta > 0 ? 1.3 : 1.0 / 1.3;
        host.ZoomAnchoredPlayhead(host.PixPerBeat * mult);
    }
}

// ─── Karaoke Lyrics Bar (respeta silabas y espacios UltraStar reales) ─────────

public class KaraokeLyricsBar : Control
{
    private List<TLNote> _notes     = new List<TLNote>();
    private List<TLNote> _nextNotes = new List<TLNote>();
    private TLSong _song;
    private double _sec;
    private string _idle = "♪";
    private bool _hasPhrase;

    public KaraokeLyricsBar()
    {
        DoubleBuffered = true;
        BackColor = Color.FromArgb(6, 6, 16);
        Font = new Font("Segoe UI", 15f, FontStyle.Bold);
    }

    public void SetIdle(string text)
    {
        _idle = text; _hasPhrase = false; Invalidate();
    }

    public void SetPhrases(List<TLNote> current, List<TLNote> next, TLSong song, double sec)
    {
        _notes = current ?? new List<TLNote>();
        _nextNotes = next ?? new List<TLNote>();
        _song = song;
        _sec = sec;
        _hasPhrase = _notes.Count > 0;
        Invalidate();
    }

    static List<string> BuildNoteDisplays(List<TLNote> notes)
    {
        var displays = new List<string>();
        if (notes == null) return displays;
        for (int i = 0; i < notes.Count; i++)
        {
            // Respetar los espacios exactos del formato UltraStar (las silabas internas no llevan espacio)
            string raw = (i == 0) ? notes[i].Text.TrimStart() : notes[i].Text;
            displays.Add(raw);
        }
        return displays;
    }

    static string BuildPhraseText(List<TLNote> notes)
    {
        var displays = BuildNoteDisplays(notes);
        var sb = new StringBuilder();
        foreach (var d in displays) sb.Append(d);
        return sb.ToString();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.Clear(BackColor);

        if (!_hasPhrase || _song == null)
        {
            using (var f = new Font("Segoe UI", 14f, FontStyle.Bold))
            using (var br = new SolidBrush(Color.FromArgb(255, 235, 80)))
            using (var fmt = new StringFormat())
            {
                fmt.Alignment = StringAlignment.Center;
                fmt.LineAlignment = StringAlignment.Center;
                g.DrawString(_idle, f, br, new RectangleF(0, 0, Width, Height), fmt);
            }
            return;
        }

        int halfH = Height / 2;
        DrawPhrase(g, _notes, _song, _sec, 0, halfH, 14.5f, true);

        if (_nextNotes.Count > 0)
        {
            string nextText = BuildPhraseText(_nextNotes);
            if (nextText.Length > 0)
            {
                using (var fmt = new StringFormat(StringFormat.GenericTypographic))
                using (var smallFont = new Font("Segoe UI", 11f, FontStyle.Italic))
                using (var dim = new SolidBrush(Color.FromArgb(120, 140, 160)))
                {
                    fmt.Alignment = StringAlignment.Center;
                    fmt.LineAlignment = StringAlignment.Center;
                    fmt.Trimming = StringTrimming.EllipsisCharacter;
                    g.DrawString(nextText, smallFont, dim, new RectangleF(0, halfH, Width, halfH), fmt);
                }
            }
        }
    }

    void DrawPhrase(Graphics g, List<TLNote> notes, TLSong song, double sec, int y, int h, float fontSize, bool showFill)
    {
        if (notes == null || notes.Count == 0) return;

        var displays = BuildNoteDisplays(notes);
        var sbFull = new StringBuilder();
        foreach (var d in displays) sbFull.Append(d);
        string fullText = sbFull.ToString();
        if (fullText.Length == 0) return;

        using (var font = new Font("Segoe UI", fontSize, FontStyle.Bold))
        using (var fmt = new StringFormat(StringFormat.GenericTypographic))
        {
            fmt.Alignment = StringAlignment.Near;
            fmt.LineAlignment = StringAlignment.Center;
            fmt.Trimming = StringTrimming.None;
            fmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;

            var fullSize = g.MeasureString(fullText, font, 99999, fmt);
            float cx = Math.Max(0f, (Width - fullSize.Width) / 2f);
            var drawRect = new RectangleF(cx, y, fullSize.Width + 6, h);

            using (var wb = new SolidBrush(Color.White))
                g.DrawString(fullText, font, wb, drawRect, fmt);

            if (showFill)
            {
                var savedClip = g.Clip;
                var sbPfx = new StringBuilder();

                for (int di = 0; di < notes.Count; di++)
                {
                    var n = notes[di];
                    string display = displays[di];
                    double t0 = song.BeatToSec(n.Beat);
                    double t1 = song.BeatToSec(n.Beat + n.Duration);
                    double dt = Math.Max(0.01, t1 - t0);

                    float fill;
                    if (sec >= t1) fill = 1f;
                    else if (sec > t0) fill = (float)((sec - t0) / dt);
                    else fill = 0f;

                    if (fill > 0f)
                    {
                        string prefix = sbPfx.ToString();
                        string withNote = prefix + display;
                        float prefixW = prefix.Length > 0 ? g.MeasureString(prefix, font, 99999, fmt).Width : 0f;
                        float withW = g.MeasureString(withNote, font, 99999, fmt).Width;
                        float fillW = Math.Max(0f, withW - prefixW) * fill;

                        if (fillW > 0.5f)
                        {
                            g.SetClip(new RectangleF(cx + prefixW, y, fillW, h));
                            using (var fb = new SolidBrush(Color.FromArgb(255, 20, 160)))
                                g.DrawString(fullText, font, fb, drawRect, fmt);
                            g.Clip = savedClip;
                        }
                    }

                    sbPfx.Append(display);
                }
            }
        }
    }
}

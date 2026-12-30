using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

public class UltraStageSongCreatorForm : Form
{
    private readonly TextBox urlBox = new TextBox();
    private readonly TextBox artistBox = new TextBox();
    private readonly TextBox titleBox = new TextBox();
    private readonly TextBox bpmBox = new TextBox();
    private readonly TextBox gapBox = new TextBox();
    private readonly ComboBox langBox = new ComboBox();
    private readonly ComboBox modeBox = new ComboBox();
    private readonly TextBox lyricsBox = new TextBox();
    private readonly TextBox outputBox = new TextBox();
    private readonly TextBox logBox = new TextBox();
    private readonly TextBox stepsBox = new TextBox();
    private readonly PictureBox coverPreview = new PictureBox();
    private readonly Label status = new Label();
    private Label lyricsHeaderLabel;
    private Button cancelButton;
    private Button hdrToolsBtn;
    private Label activeLabel;
    private System.Windows.Forms.Timer activityTimer;
    private Process activeProcess;
    private string loadedTxtPath;
    private string loadedCoverHint = "";
    private string lastSongFolderBrowse = "";
    private string localAudioPath = "";
    private bool pendingPipelineLoad;
    private string activeTaskName = "";
    private int activityDots = 0;

    // Paleta oscura profesional (mismo sistema visual que TimelineEditor)
    private static readonly Color BG_MAIN     = Color.FromArgb(14, 16, 22);
    private static readonly Color BG_HEADER   = Color.FromArgb(19, 22, 32);
    private static readonly Color BG_CARD     = Color.FromArgb(20, 24, 34);
    private static readonly Color BG_INPUT    = Color.FromArgb(11, 14, 21);
    private static readonly Color BG_BTN      = Color.FromArgb(34, 40, 56);
    private static readonly Color BG_BTN_HOV  = Color.FromArgb(46, 54, 76);
    private static readonly Color BORDER_SUB  = Color.FromArgb(48, 56, 78);
    private static readonly Color TXT_MAIN    = Color.FromArgb(236, 242, 255);
    private static readonly Color TXT_MUTED   = Color.FromArgb(146, 164, 196);
    private static readonly Color ACCENT_CYAN = Color.FromArgb(72, 220, 255);

    private static readonly string[] LangCodes = { "auto", "es", "en", "pt", "fr", "it", "de" };

    public UltraStageSongCreatorForm()
    {
        Text = "UltraStage Song Creator v1.0.0";
        Width = 1260;
        Height = 880;
        MinimumSize = new Size(1100, 760);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9.2f);
        BackColor = BG_MAIN;
        ForeColor = TXT_MAIN;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        KeyPreview = true;
        KeyDown += delegate(object s, KeyEventArgs ke)
        {
            if (ke.Control && ke.KeyCode == Keys.S)
            {
                SaveCurrentWork();
                ke.Handled = true;
                ke.SuppressKeyPress = true;
            }
            else if (ke.Control && ke.KeyCode == Keys.O)
            {
                OpenExistingSongFolder(true);
                ke.Handled = true;
                ke.SuppressKeyPress = true;
            }
        };

        AllowDrop = true;
        DragEnter += delegate(object ds, DragEventArgs de)
        {
            if (de.Data.GetDataPresent(DataFormats.FileDrop))
                de.Effect = DragDropEffects.Copy;
        };
        DragDrop += delegate(object ds, DragEventArgs de)
        {
            var items = de.Data.GetData(DataFormats.FileDrop) as string[];
            if (items == null || items.Length == 0) return;
            string p = items[0];
            if (Directory.Exists(p))
                LoadExistingSongFolderPath(p, true);
            else if (File.Exists(p) && p.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            {
                LoadSongFromTxt(p);
                OpenTimelineEditor();
            }
            else if (File.Exists(p))
                LoadExistingSongFolderPath(Path.GetDirectoryName(p), true);
        };

        const int L = 20;
        const int BH = 30;
        int cw = ClientSize.Width;
        int ch = ClientSize.Height;

        // ── Header profesional estilo NLE ──
        var headerPanel = new Panel
        {
            Left = 0, Top = 0, Width = cw, Height = 68,
            BackColor = BG_HEADER,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
        };
        headerPanel.Paint += delegate(object s, PaintEventArgs pe)
        {
            using (var pen = new Pen(BORDER_SUB))
                pe.Graphics.DrawLine(pen, 0, headerPanel.Height - 1, headerPanel.Width, headerPanel.Height - 1);
        };
        Controls.Add(headerPanel);

        var title = new Label
        {
            Text = "ULTRASTAGE SONG CREATOR",
            Font = new Font("Segoe UI", 16f, FontStyle.Bold),
            ForeColor = TXT_MAIN,
            BackColor = BG_HEADER,
            Left = L, Top = 6, AutoSize = true
        };
        headerPanel.Controls.Add(title);

        var badge = new Label
        {
            Text = "v1.0.0",
            Font = new Font("Consolas", 8.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(11, 16, 32),
            BackColor = Color.FromArgb(56, 226, 199),
            Left = L + title.PreferredWidth + 12, Top = 12, Width = 58, Height = 20,
            TextAlign = ContentAlignment.MiddleCenter
        };
        headerPanel.Controls.Add(badge);

        var hint = new Label
        {
            Text = "Creador oficial para UltraStage  •  Demucs Voice-Off + WhisperX + Silabeo + Pitch + Editor Timeline",
            ForeColor = TXT_MUTED,
            BackColor = BG_HEADER,
            Font = new Font("Segoe UI", 8.5f),
            Left = L, Top = 42, AutoSize = true
        };
        headerPanel.Controls.Add(hint);

        hdrToolsBtn = MakeAccentButton("⬇ Herramientas", cw - 526, 17, 150, 32, Color.FromArgb(164, 96, 24), Color.FromArgb(196, 118, 34));
        hdrToolsBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        hdrToolsBtn.Click += delegate { OpenToolsDialog(); };
        headerPanel.Controls.Add(hdrToolsBtn);

        var hdrOpenFolderBtn = MakeAccentButton("+ Abrir canción", cw - 368, 17, 146, 32, Color.FromArgb(46, 86, 164), Color.FromArgb(62, 108, 198));
        hdrOpenFolderBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        hdrOpenFolderBtn.Click += delegate { OpenExistingSongFolder(true); };
        headerPanel.Controls.Add(hdrOpenFolderBtn);

        var hdrSaveBtn = MakeAccentButton("✓ Guardar", cw - 214, 17, 112, 32, Color.FromArgb(26, 118, 78), Color.FromArgb(34, 142, 95));
        hdrSaveBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        hdrSaveBtn.Click += delegate { SaveCurrentWork(); };
        headerPanel.Controls.Add(hdrSaveBtn);

        var resetButton = MakeButton("↺ Reset", cw - 94, 17, 74, 32);
        resetButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        resetButton.Click += delegate { ResetForm(); };
        headerPanel.Controls.Add(resetButton);

        int y = 78;

        // ── Tarjeta 1: Fuente y Metadatos ──
        var metaCard = MakeCardPanel(L, y, cw - 2 * L, 118);
        metaCard.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        Controls.Add(metaCard);

        int cy = 12;
        int cL = 14;
        int cW = metaCard.Width;

        // Fila 1: YouTube / Archivo
        AddCardLabel(metaCard, "YouTube / Archivo", cL, cy + 4, 114);
        StyleInput(urlBox);
        urlBox.Left = cL + 116;
        urlBox.Top = cy;
        urlBox.Width = cW - 434;
        urlBox.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        urlBox.TextChanged += delegate
        {
            if (urlBox.Text.Trim().StartsWith("http", StringComparison.OrdinalIgnoreCase))
                localAudioPath = "";
        };
        metaCard.Controls.Add(urlBox);

        var localAudioBtn = MakeButton("Archivo...", cW - 306, cy - 2, 92, BH);
        localAudioBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        localAudioBtn.Click += delegate { PickLocalMediaFile(); };
        metaCard.Controls.Add(localAudioBtn);

        var detectButton = MakeButton("1. Detectar", cW - 208, cy - 2, 92, BH);
        detectButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        detectButton.Click += delegate { DetectVideoInfo(); };
        metaCard.Controls.Add(detectButton);

        var downloadButton = MakeButton("2. Descargar", cW - 110, cy - 2, 96, BH);
        downloadButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        downloadButton.Click += delegate { DownloadVideo(); };
        metaCard.Controls.Add(downloadButton);
        cy += 34;

        // Fila 2: Artista / Título
        AddCardLabel(metaCard, "Artista", cL, cy + 4, 58);
        StyleInput(artistBox);
        artistBox.Left = cL + 60;
        artistBox.Top = cy;
        artistBox.Width = 360;
        metaCard.Controls.Add(artistBox);

        AddCardLabel(metaCard, "Título", cL + 436, cy + 4, 46);
        StyleInput(titleBox);
        titleBox.Left = cL + 484;
        titleBox.Top = cy;
        titleBox.Width = cW - cL - 484 - 14;
        titleBox.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        metaCard.Controls.Add(titleBox);
        cy += 34;

        // Fila 3: BPM / GAP / Idioma / Notas / Salida
        AddCardLabel(metaCard, "BPM", cL, cy + 4, 34);
        StyleInput(bpmBox);
        bpmBox.Left = cL + 36;
        bpmBox.Top = cy;
        bpmBox.Width = 64;
        bpmBox.Text = "auto";
        metaCard.Controls.Add(bpmBox);

        AddCardLabel(metaCard, "GAP", cL + 108, cy + 4, 34);
        StyleInput(gapBox);
        gapBox.Left = cL + 144;
        gapBox.Top = cy;
        gapBox.Width = 64;
        gapBox.Text = "auto";
        metaCard.Controls.Add(gapBox);

        AddCardLabel(metaCard, "Idioma", cL + 218, cy + 4, 46);
        StyleCombo(langBox);
        langBox.Left = cL + 266;
        langBox.Top = cy;
        langBox.Width = 118;
        langBox.Items.AddRange(new object[] { "Auto (detectar)", "Español (es)", "English (en)", "Português (pt)", "Français (fr)", "Italiano (it)", "Deutsch (de)" });
        langBox.SelectedIndex = 0;
        metaCard.Controls.Add(langBox);

        AddCardLabel(metaCard, "Notas", cL + 394, cy + 4, 42);
        StyleCombo(modeBox);
        modeBox.Left = cL + 438;
        modeBox.Top = cy;
        modeBox.Width = 148;
        modeBox.Items.AddRange(new object[] { "Sílabas (UltraStar)", "Palabras completas" });
        modeBox.SelectedIndex = 0;
        metaCard.Controls.Add(modeBox);

        AddCardLabel(metaCard, "Salida", cL + 596, cy + 4, 44);
        StyleInput(outputBox);
        outputBox.Left = cL + 642;
        outputBox.Top = cy;
        outputBox.Width = cW - cL - 642 - 64;
        outputBox.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        outputBox.Text = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "songs");
        metaCard.Controls.Add(outputBox);

        var browseButton = MakeButton("...", cW - 56, cy - 2, 42, BH);
        browseButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        browseButton.Click += delegate { PickOutputFolder(); };
        metaCard.Controls.Add(browseButton);

        y += metaCard.Height + 12;

        // ── Sección central: Letra + Guía + Carátula ──
        lyricsHeaderLabel = new Label
        {
            Text = "LETRA  (una frase por línea)",
            Left = L, Top = y, Width = 360, Height = 18,
            ForeColor = ACCENT_CYAN, BackColor = BG_MAIN,
            Font = new Font("Segoe UI", 8.2f, FontStyle.Bold)
        };
        Controls.Add(lyricsHeaderLabel);

        var guideLbl = new Label
        {
            Text = "FLUJO DE TRABAJO",
            Left = cw - L - 368, Top = y, Width = 180, Height = 18,
            ForeColor = TXT_MUTED, BackColor = BG_MAIN,
            Font = new Font("Segoe UI", 8f, FontStyle.Bold),
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        Controls.Add(guideLbl);

        var coverLbl = new Label
        {
            Text = "CARÁTULA",
            Left = cw - L - 178, Top = y, Width = 178, Height = 18,
            ForeColor = TXT_MUTED, BackColor = BG_MAIN,
            Font = new Font("Segoe UI", 8f, FontStyle.Bold),
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        Controls.Add(coverLbl);

        y += 20;
        int mainH = ch - y - 280;
        if (mainH < 180) mainH = 180;

        StyleInput(lyricsBox);
        lyricsBox.Left = L;
        lyricsBox.Top = y;
        lyricsBox.Width = cw - 2 * L - 380;
        lyricsBox.Height = mainH;
        lyricsBox.Multiline = true;
        lyricsBox.ScrollBars = ScrollBars.Vertical;
        lyricsBox.AcceptsReturn = true;
        lyricsBox.AcceptsTab = true;
        lyricsBox.Font = new Font("Segoe UI", 10f);
        lyricsBox.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        lyricsBox.TextChanged += delegate { UpdateLyricsCounter(); };
        Controls.Add(lyricsBox);

        stepsBox.Left = cw - L - 368;
        stepsBox.Top = y;
        stepsBox.Width = 180;
        stepsBox.Height = mainH;
        stepsBox.Multiline = true;
        stepsBox.ReadOnly = true;
        stepsBox.ScrollBars = ScrollBars.Vertical;
        stepsBox.BackColor = BG_CARD;
        stepsBox.ForeColor = TXT_MUTED;
        stepsBox.BorderStyle = BorderStyle.FixedSingle;
        stepsBox.Font = new Font("Segoe UI", 8.6f);
        stepsBox.Text =
            "1. Pega link YouTube o elige Archivo local\r\n\r\n" +
            "2. Pulsa Detectar (o escribe Artista / Título)\r\n\r\n" +
            "3. Pega la letra limpia\r\n\r\n" +
            "4. Deja Idioma en Auto y elige Sílabas o Palabras\r\n\r\n" +
            "5. Pulsa PIPELINE COMPLETO IA\r\n\r\n" +
            "6. Afina tiempos y tonos en el Editor Timeline\r\n\r\n" +
            "7. Pulsa Guardar (Ctrl+S) y Valida el TXT";
        stepsBox.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Right;
        Controls.Add(stepsBox);

        coverPreview.Left = cw - L - 178;
        coverPreview.Top = y;
        coverPreview.Width = 178;
        coverPreview.Height = mainH;
        coverPreview.BackColor = Color.FromArgb(10, 12, 18);
        coverPreview.BorderStyle = BorderStyle.FixedSingle;
        coverPreview.SizeMode = PictureBoxSizeMode.Zoom;
        coverPreview.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Right;
        Controls.Add(coverPreview);
        y += mainH + 12;

        // ── Barra de Acciones Principal (estilo NLE Toolbar) ──
        var actionCard = MakeCardPanel(L, y, cw - 2 * L, 86);
        actionCard.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        Controls.Add(actionCard);

        int ax = 12, ay1 = 9, ay2 = 47;

        var pipelineButton = MakeAccentButton("▶ PIPELINE COMPLETO IA", ax, ay1, 196, 32, Color.FromArgb(30, 138, 76), Color.FromArgb(38, 162, 90));
        pipelineButton.Font = new Font("Segoe UI", 9.2f, FontStyle.Bold);
        pipelineButton.Click += delegate { RunPipelineCompleto(); };
        actionCard.Controls.Add(pipelineButton);
        ax += 204;

        var openFolderEditButton = MakeAccentButton("Abrir carpeta (Editar)", ax, ay1, 188, 32, Color.FromArgb(62, 86, 178), Color.FromArgb(78, 106, 208));
        openFolderEditButton.Font = new Font("Segoe UI", 9.2f, FontStyle.Bold);
        openFolderEditButton.Click += delegate { OpenExistingSongFolder(true); };
        actionCard.Controls.Add(openFolderEditButton);
        ax += 196;

        var playerButton = MakeAccentButton("≡ Editor Timeline", ax, ay1, 150, 32, Color.FromArgb(36, 92, 178), Color.FromArgb(48, 110, 206));
        playerButton.Font = new Font("Segoe UI", 9.2f, FontStyle.Bold);
        playerButton.Click += delegate { OpenTimelineEditor(); };
        actionCard.Controls.Add(playerButton);
        ax += 158;

        var saveButton = MakeAccentButton("✓ Guardar", ax, ay1, 100, 32, Color.FromArgb(24, 110, 88), Color.FromArgb(32, 134, 108));
        saveButton.Font = new Font("Segoe UI", 9.2f, FontStyle.Bold);
        saveButton.Click += delegate { SaveCurrentWork(); };
        actionCard.Controls.Add(saveButton);
        ax += 108;

        var validateButton = MakeButton("✓ Validar TXT", ax, ay1 + 1, 108, BH);
        validateButton.Click += delegate { ValidateCurrentTxt(); };
        actionCard.Controls.Add(validateButton);
        ax += 116;

        var draftButton = MakeButton("TXT base rápido", ax, ay1 + 1, 118, BH);
        draftButton.Click += delegate { GenerateTxt(); };
        actionCard.Controls.Add(draftButton);
        ax += 126;

        var loadButton = MakeButton("Cargar TXT", ax, ay1 + 1, 104, BH);
        loadButton.Click += delegate { LoadExistingSong(); };
        actionCard.Controls.Add(loadButton);

        // Fila 2 de herramientas secundarias
        ax = 12;
        var openButton = MakeButton("Ver en Explorer", ax, ay2, 134, BH);
        openButton.Click += delegate { OpenSongFolder(); };
        actionCard.Controls.Add(openButton);
        ax += 142;

        var coverButton = MakeButton("Carátula JPG", ax, ay2, 116, BH);
        coverButton.Click += delegate { OpenCoverTool(); };
        actionCard.Controls.Add(coverButton);
        ax += 124;

        var previewButton = MakeButton("▶ Vista video", ax, ay2, 108, BH);
        previewButton.Click += delegate { PreviewVideo(); };
        actionCard.Controls.Add(previewButton);
        ax += 116;

        var alignButton = MakeButton("↻ Re-aplicar letra al TXT", ax, ay2, 170, BH);
        alignButton.Click += delegate { ForceAlignLyrics(); };
        actionCard.Controls.Add(alignButton);
        ax += 178;

        var updateYtBtn = MakeButton("⬇ Actualizar yt-dlp", ax, ay2, 138, BH);
        updateYtBtn.Click += delegate { UpdateYtDlp(); };
        actionCard.Controls.Add(updateYtBtn);
        ax += 146;

        cancelButton = MakeAccentButton("■ Cancelar proceso", ax, ay2, 146, BH, Color.FromArgb(148, 42, 50), Color.FromArgb(178, 52, 62));
        cancelButton.Enabled = false;
        cancelButton.BackColor = Color.FromArgb(46, 30, 34);
        cancelButton.ForeColor = Color.FromArgb(165, 125, 130);
        cancelButton.Click += delegate { CancelActiveProcess(); };
        actionCard.Controls.Add(cancelButton);

        y += actionCard.Height + 10;

        // ── Consola de Log ──
        int statusH = 26;
        int logH = ch - y - statusH - 10;
        if (logH < 100) logH = 100;
        logBox.Left = L;
        logBox.Top = y;
        logBox.Width = cw - 2 * L;
        logBox.Height = logH;
        logBox.Multiline = true;
        logBox.ScrollBars = ScrollBars.Vertical;
        logBox.ReadOnly = true;
        logBox.BorderStyle = BorderStyle.FixedSingle;
        logBox.BackColor = Color.FromArgb(10, 12, 18);
        logBox.ForeColor = Color.FromArgb(176, 210, 240);
        logBox.Font = new Font("Consolas", 8.8f);
        logBox.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        Controls.Add(logBox);

        // ── Barra inferior de estado ──
        var statusPanel = new Panel
        {
            Dock = DockStyle.Bottom, Height = statusH,
            BackColor = BG_HEADER
        };
        statusPanel.Paint += delegate(object s, PaintEventArgs pe)
        {
            using (var pen = new Pen(BORDER_SUB))
                pe.Graphics.DrawLine(pen, 0, 0, statusPanel.Width, 0);
        };
        Controls.Add(statusPanel);

        status.Left = L;
        status.Top = 4;
        status.Width = cw - 2 * L - 250;
        status.Height = 18;
        status.BackColor = BG_HEADER;
        status.ForeColor = TXT_MUTED;
        status.Font = new Font("Segoe UI", 8.5f);
        status.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        status.Text = "Listo. Crea una canción nueva o pulsa 'Abrir canción' / arrastra una carpeta UltraStar para editarla.";
        statusPanel.Controls.Add(status);

        activeLabel = new Label
        {
            Left = cw - L - 240, Top = 4,
            Width = 240, Height = 18,
            BackColor = BG_HEADER,
            ForeColor = ACCENT_CYAN,
            TextAlign = ContentAlignment.MiddleRight,
            Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Text = ""
        };
        statusPanel.Controls.Add(activeLabel);

        activityTimer = new System.Windows.Forms.Timer { Interval = 500 };
        activityTimer.Tick += delegate
        {
            if (string.IsNullOrEmpty(activeTaskName))
            {
                activityTimer.Stop();
                activeLabel.Text = "";
                return;
            }
            activityDots = (activityDots + 1) % 4;
            activeLabel.Text = "Trabajando: " + activeTaskName + new string('.', activityDots);
        };

        LoadPortableConfig();
        RefreshToolsBadge();
        FormClosing += delegate { SavePortableConfig(); };
    }

    private string ConfigPath()
    {
        return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.ini");
    }

    private void LoadPortableConfig()
    {
        try
        {
            var cfg = ConfigPath();
            if (!File.Exists(cfg)) return;
            foreach (var raw in File.ReadAllLines(cfg, Encoding.UTF8))
            {
                var line = raw.Trim();
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var k = line.Substring(0, eq).Trim().ToUpperInvariant();
                var v = line.Substring(eq + 1).Trim();
                if (k == "OUTPUT_DIR" && v.Length > 0)
                {
                    if (v.Equals("songs", StringComparison.OrdinalIgnoreCase) || v.Equals("Canciones", StringComparison.OrdinalIgnoreCase))
                        outputBox.Text = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "songs");
                    else
                        outputBox.Text = v;
                }
                else if (k == "LANGUAGE")
                {
                    int idx = Array.IndexOf(LangCodes, v);
                    if (idx >= 0 && idx < langBox.Items.Count) langBox.SelectedIndex = idx;
                }
                else if (k == "MODE")
                {
                    modeBox.SelectedIndex = (v == "words") ? 1 : 0;
                }
            }
        }
        catch { }
    }

    private void SavePortableConfig()
    {
        try
        {
            string outVal = outputBox.Text.Trim();
            string defaultLocal = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "songs");
            if (string.Equals(outVal.TrimEnd('\\'), defaultLocal.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                outVal = "songs";
            var sb = new StringBuilder();
            sb.AppendLine("OUTPUT_DIR=" + outVal);
            sb.AppendLine("LANGUAGE=" + SelectedLangCode());
            sb.AppendLine("MODE=" + SelectedModeCode());
            File.WriteAllText(ConfigPath(), sb.ToString(), new UTF8Encoding(false));
        }
        catch { }
    }

    private string FindJsRuntimeArg()
    {
        foreach (var pair in new[] { new[] { "deno", "deno.exe" }, new[] { "node", "node.exe" } })
        {
            var local = LocalTool(pair[1]);
            if (File.Exists(local))
                return " --js-runtimes \"" + pair[0] + ":" + local + "\"";
        }
        var winNode = @"C:\Program Files\nodejs\node.exe";
        if (File.Exists(winNode))
            return " --js-runtimes \"node:" + winNode + "\"";
        return "";
    }

    private void UpdateYtDlp()
    {
        var ytdlp = LocalTool("yt-dlp.exe");
        if (!File.Exists(ytdlp))
        {
            PromptMissingTool("yt-dlp.exe", "actualizar o descargar vídeos desde YouTube");
            return;
        }
        activeTaskName = "Actualizar yt-dlp";
        RunProcess(ytdlp, "-U", "Actualizando yt-dlp a la última versión...");
    }

    private static Panel MakeCardPanel(int left, int top, int width, int height)
    {
        var p = new Panel { Left = left, Top = top, Width = width, Height = height, BackColor = BG_CARD };
        p.Paint += delegate(object s, PaintEventArgs pe)
        {
            using (var pen = new Pen(BORDER_SUB))
                pe.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
        };
        return p;
    }

    private static void AddCardLabel(Panel parent, string text, int left, int top, int width)
    {
        parent.Controls.Add(new Label
        {
            Text = text, Left = left, Top = top, Width = width, Height = 22,
            AutoSize = false, BackColor = BG_CARD, ForeColor = TXT_MUTED,
            Font = new Font("Segoe UI", 8.6f, FontStyle.Bold)
        });
    }

    private static void StyleInput(TextBox tb)
    {
        tb.BackColor = BG_INPUT;
        tb.ForeColor = TXT_MAIN;
        tb.BorderStyle = BorderStyle.FixedSingle;
    }

    private static void StyleCombo(ComboBox cb)
    {
        cb.DropDownStyle = ComboBoxStyle.DropDownList;
        cb.FlatStyle = FlatStyle.Flat;
        cb.BackColor = BG_INPUT;
        cb.ForeColor = TXT_MAIN;
    }

    private static Button MakeButton(string text, int left, int top, int width, int height)
    {
        var b = new Button
        {
            Text = text, Left = left, Top = top, Width = width, Height = height,
            FlatStyle = FlatStyle.Flat, BackColor = BG_BTN, ForeColor = TXT_MAIN,
            Font = new Font("Segoe UI", 8.8f), UseVisualStyleBackColor = false,
            Cursor = Cursors.Hand
        };
        b.FlatAppearance.BorderColor = BORDER_SUB;
        b.FlatAppearance.MouseOverBackColor = BG_BTN_HOV;
        b.FlatAppearance.MouseDownBackColor = Color.FromArgb(26, 32, 46);
        return b;
    }

    private static Button MakeAccentButton(string text, int left, int top, int width, int height, Color bg, Color hover)
    {
        var b = new Button
        {
            Text = text, Left = left, Top = top, Width = width, Height = height,
            FlatStyle = FlatStyle.Flat, BackColor = bg, ForeColor = Color.White,
            Font = new Font("Segoe UI", 9f, FontStyle.Bold), UseVisualStyleBackColor = false,
            Cursor = Cursors.Hand
        };
        b.FlatAppearance.BorderColor = ControlPaint.Light(bg, 0.25f);
        b.FlatAppearance.MouseOverBackColor = hover;
        b.FlatAppearance.MouseDownBackColor = ControlPaint.Dark(bg, 0.15f);
        return b;
    }

    private void UpdateLyricsCounter()
    {
        if (lyricsHeaderLabel == null) return;
        int lines = 0;
        foreach (var raw in lyricsBox.Lines)
            if (raw.Trim().Length > 0) lines++;
        lyricsHeaderLabel.Text = lines > 0
            ? "LETRA  (una frase por línea)   •   " + lines + " frases"
            : "LETRA  (una frase por línea)";
    }

    private void SaveCurrentWork()
    {
        try
        {
            SavePortableConfig();

            var txtPath = ResolveCurrentTxtPath();
            if (!string.IsNullOrEmpty(txtPath) && File.Exists(txtPath))
            {
                // Backup y actualizacion segura de headers en el TXT existente sin perder notas/tiempos
                File.Copy(txtPath, txtPath + ".bak", true);
                var lines = new List<string>(UltraStarUtils.ReadAllLinesSmart(txtPath));

                var artist = artistBox.Text.Trim();
                var titleVal = titleBox.Text.Trim();
                var bpmVal = bpmBox.Text.Trim().Replace(',', '.');
                var gapVal = gapBox.Text.Trim().Replace(',', '.');
                var urlVal = urlBox.Text.Trim();
                double numTest;
                bool validBpm = !string.IsNullOrEmpty(bpmVal) && !bpmVal.Equals("auto", StringComparison.OrdinalIgnoreCase)
                    && Double.TryParse(bpmVal, NumberStyles.Any, CultureInfo.InvariantCulture, out numTest) && numTest > 0;
                bool validGap = !string.IsNullOrEmpty(gapVal) && !gapVal.Equals("auto", StringComparison.OrdinalIgnoreCase)
                    && Double.TryParse(gapVal, NumberStyles.Any, CultureInfo.InvariantCulture, out numTest) && numTest >= 0;

                var langCode = SelectedLangCode();
                string langHeader = null;
                if (langCode == "es") langHeader = "Español";
                else if (langCode == "en") langHeader = "English";
                else if (langCode == "pt") langHeader = "Português";
                else if (langCode == "fr") langHeader = "Français";
                else if (langCode == "it") langHeader = "Italiano";
                else if (langCode == "de") langHeader = "Deutsch";

                bool hasArtist = false, hasTitle = false, hasBpm = false, hasGap = false, hasLang = false, hasSource = false;
                for (int i = 0; i < lines.Count; i++)
                {
                    var ln = lines[i];
                    if (!ln.StartsWith("#")) continue;
                    if (ln.StartsWith("#ARTIST:", StringComparison.OrdinalIgnoreCase) && artist.Length > 0) { lines[i] = "#ARTIST:" + artist; hasArtist = true; }
                    else if (ln.StartsWith("#TITLE:", StringComparison.OrdinalIgnoreCase) && titleVal.Length > 0) { lines[i] = "#TITLE:" + titleVal; hasTitle = true; }
                    else if (ln.StartsWith("#BPM:", StringComparison.OrdinalIgnoreCase) && validBpm) { lines[i] = "#BPM:" + bpmVal; hasBpm = true; }
                    else if (ln.StartsWith("#GAP:", StringComparison.OrdinalIgnoreCase) && validGap) { lines[i] = "#GAP:" + gapVal; hasGap = true; }
                    else if (ln.StartsWith("#LANGUAGE:", StringComparison.OrdinalIgnoreCase) && langHeader != null) { lines[i] = "#LANGUAGE:" + langHeader; hasLang = true; }
                    else if (ln.StartsWith("#SOURCE:", StringComparison.OrdinalIgnoreCase) && urlVal.StartsWith("http", StringComparison.OrdinalIgnoreCase)) { lines[i] = "#SOURCE:" + urlVal; hasSource = true; }
                }

                int insertAt = 0;
                while (insertAt < lines.Count && lines[insertAt].StartsWith("#")) insertAt++;
                if (!hasArtist && artist.Length > 0) { lines.Insert(insertAt++, "#ARTIST:" + artist); }
                if (!hasTitle && titleVal.Length > 0) { lines.Insert(insertAt++, "#TITLE:" + titleVal); }
                if (!hasBpm && validBpm) { lines.Insert(insertAt++, "#BPM:" + bpmVal); }
                if (!hasGap && validGap) { lines.Insert(insertAt++, "#GAP:" + gapVal); }
                if (!hasLang && langHeader != null) { lines.Insert(insertAt++, "#LANGUAGE:" + langHeader); }
                if (!hasSource && urlVal.StartsWith("http", StringComparison.OrdinalIgnoreCase)) { lines.Insert(insertAt++, "#SOURCE:" + urlVal); }

                File.WriteAllLines(txtPath, lines.ToArray(), new UTF8Encoding(false));
                RepairTxtForUltraStar(txtPath);

                // Guardar tambien la letra editada en _lyrics_temp.txt en la carpeta de la cancion
                var dir = Path.GetDirectoryName(txtPath);
                if (!string.IsNullOrEmpty(dir) && lyricsBox.Text.Trim().Length > 0)
                    File.WriteAllText(Path.Combine(dir, "_lyrics_temp.txt"), lyricsBox.Text, new UTF8Encoding(false));

                status.Text = "✓ Guardado correctamente: " + Path.GetFileName(txtPath) + " (backup .bak creado)";
                AppendLog("✓ Guardado: " + txtPath);
                return;
            }

            // Si aun no hay TXT generado, guardar borrador de proyecto (letra + configuracion) en la carpeta de la cancion
            if (artistBox.Text.Trim().Length > 0 && titleBox.Text.Trim().Length > 0)
            {
                var folder = SongFolder();
                Directory.CreateDirectory(folder);
                if (lyricsBox.Text.Trim().Length > 0)
                    File.WriteAllText(Path.Combine(folder, "_lyrics_temp.txt"), lyricsBox.Text, new UTF8Encoding(false));

                var sbMeta = new StringBuilder();
                sbMeta.AppendLine("{");
                sbMeta.AppendLine("  \"artist\": \"" + artistBox.Text.Trim().Replace("\\", "\\\\").Replace("\"", "\\\"") + "\",");
                sbMeta.AppendLine("  \"title\": \"" + titleBox.Text.Trim().Replace("\\", "\\\\").Replace("\"", "\\\"") + "\",");
                sbMeta.AppendLine("  \"url\": \"" + urlBox.Text.Trim().Replace("\\", "\\\\").Replace("\"", "\\\"") + "\",");
                sbMeta.AppendLine("  \"language\": \"" + SelectedLangCode() + "\",");
                sbMeta.AppendLine("  \"mode\": \"" + SelectedModeCode() + "\"");
                sbMeta.AppendLine("}");
                File.WriteAllText(Path.Combine(folder, "meta.json"), sbMeta.ToString(), new UTF8Encoding(false));

                status.Text = "✓ Borrador guardado en " + folder + " (letra + metadatos + config.ini)";
                AppendLog("✓ Borrador de proyecto guardado en: " + folder);
                return;
            }

            status.Text = "✓ Configuración guardada (config.ini). Escribe Artista y Título para guardar un proyecto o carga un TXT.";
            AppendLog("✓ Configuración guardada en config.ini");
        }
        catch (Exception ex)
        {
            MessageBox.Show("Error al guardar: " + ex.Message, "Error al guardar", MessageBoxButtons.OK, MessageBoxIcon.Error);
            status.Text = "✗ Error al guardar.";
        }
    }

    private string SelectedLangCode()
    {
        int idx = langBox.SelectedIndex;
        return (idx >= 0 && idx < LangCodes.Length) ? LangCodes[idx] : "auto";
    }

    private string SelectedModeCode()
    {
        return modeBox.SelectedIndex == 1 ? "words" : "syllables";
    }

    private void PickOutputFolder()
    {
        using (var dialog = new FolderBrowserDialog())
        {
            dialog.Description = "Elige donde guardar las canciones UltraStar";
            dialog.SelectedPath = outputBox.Text;
            if (dialog.ShowDialog() == DialogResult.OK)
                outputBox.Text = dialog.SelectedPath;
        }
    }

    private void PickLocalMediaFile()
    {
        using (var dialog = new OpenFileDialog())
        {
            dialog.Title = "Elegir archivo de audio o video local";
            dialog.Filter = "Audio/Video|*.mp3;*.mp4;*.wav;*.flac;*.m4a;*.mkv;*.webm;*.avi|Todos|*.*";
            if (dialog.ShowDialog() != DialogResult.OK) return;
            localAudioPath = dialog.FileName;
            urlBox.Text = localAudioPath;
            var nameNoExt = Path.GetFileNameWithoutExtension(localAudioPath);
            FillArtistAndTitleFromYoutubeTitle(nameNoExt);
            status.Text = "Archivo local seleccionado: " + Path.GetFileName(localAudioPath);
        }
    }

    private void DownloadVideo()
    {
        if (File.Exists(urlBox.Text.Trim()))
        {
            MessageBox.Show("Ya seleccionaste un archivo local. Pulsa directamente 'PIPELINE COMPLETO IA'.",
                "Archivo local", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (artistBox.Text.Trim().Length == 0 || titleBox.Text.Trim().Length == 0)
        {
            var url = urlBox.Text.Trim();
            status.Text = "Detectando artista/título...";
            RunAsync(() =>
            {
                var result = DetectTitleFromYouTube(url);
                BeginInvoke((Action)(() =>
                {
                    if (result != null) FillArtistAndTitleFromYoutubeTitle(result);
                }));
            }, () => { BeginDownload(); });
            return;
        }
        BeginDownload();
    }

    private void BeginDownload()
    {
        if (!ValidateBasics(false)) return;
        var ytdlp = LocalTool("yt-dlp.exe");
        if (!File.Exists(ytdlp))
        {
            PromptMissingTool("yt-dlp.exe", "descargar audio/vídeo desde YouTube");
            return;
        }
        Directory.CreateDirectory(SongFolder());
        var baseName = UltraStarUtils.SafeName(artistBox.Text + " - " + titleBox.Text);
        var outputTemplate = Path.Combine(SongFolder(), baseName + ".%(ext)s");
        var ffmpegDir = Path.GetDirectoryName(LocalTool("ffmpeg.exe")) ?? AppDomain.CurrentDomain.BaseDirectory;
        var args = "--newline --no-playlist --no-update --ffmpeg-location \"" + ffmpegDir + "\"" + FindJsRuntimeArg()
            + " -f \"bv*[height<=720][ext=mp4]+ba[ext=m4a]/b[height<=720][ext=mp4]/best\" --merge-output-format mp4 -o \""
            + outputTemplate + "\" \"" + UltraStarUtils.CleanYouTubeUrl(urlBox.Text.Trim()) + "\"";
        activeTaskName = "Descarga de video";
        RunProcess(ytdlp, args, "Descargando video desde YouTube...");
    }

    private void RunAsync(Action bgAction, Action uiCallback)
    {
        Enabled = false;
        System.Threading.Tasks.Task.Run(() =>
        {
            try { bgAction(); }
            catch (Exception ex) { BeginInvoke((Action)(() => AppendLog("ERROR: " + ex.Message))); }
            BeginInvoke((Action)(() =>
            {
                Enabled = true;
                if (uiCallback != null) uiCallback();
            }));
        });
    }

    private void DetectVideoInfo()
    {
        var url = urlBox.Text.Trim();
        if (url.Length == 0)
        {
            MessageBox.Show("Pega primero el link de YouTube.", "Falta link", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (File.Exists(url))
        {
            FillArtistAndTitleFromYoutubeTitle(Path.GetFileNameWithoutExtension(url));
            status.Text = "Artista y título extraídos del nombre del archivo.";
            return;
        }
        if (!File.Exists(LocalTool("yt-dlp.exe")))
        {
            status.Text = "Falta yt-dlp.exe — pulsa 'Herramientas' arriba para descargarlo en 1 clic.";
            PromptMissingTool("yt-dlp.exe", "detectar automáticamente artista y título desde YouTube");
            return;
        }
        status.Text = "Detectando información desde YouTube...";
        RunAsync(() =>
        {
            var result = DetectTitleFromYouTube(url);
            BeginInvoke((Action)(() =>
            {
                if (result != null)
                {
                    FillArtistAndTitleFromYoutubeTitle(result);
                    status.Text = "Artista y título detectados. Revisa si quedaron bien.";
                }
                else
                    status.Text = "No se pudo detectar. Escribe artista y título manualmente.";
            }));
        }, null);
    }

    private void ResetForm()
    {
        urlBox.Text = "";
        localAudioPath = "";
        artistBox.Text = "";
        titleBox.Text = "";
        bpmBox.Text = "auto";
        gapBox.Text = "auto";
        lyricsBox.Text = "";
        logBox.Text = "";
        coverPreview.Image = null;
        loadedTxtPath = null;
        loadedCoverHint = "";
        pendingPipelineLoad = false;
        status.Text = "Listo para una nueva canción.";
    }

    private string DetectTitleFromYouTube(string url)
    {
        var ytdlp = LocalTool("yt-dlp.exe");
        if (!File.Exists(ytdlp)) return null;
        try
        {
            using (var p = new Process())
            {
                p.StartInfo.FileName = ytdlp;
                p.StartInfo.Arguments = "--no-playlist --no-update" + FindJsRuntimeArg() + " --print \"%(title)s\" \"" + UltraStarUtils.CleanYouTubeUrl(url) + "\"";
                p.StartInfo.UseShellExecute = false;
                p.StartInfo.CreateNoWindow = true;
                p.StartInfo.RedirectStandardOutput = true;
                p.StartInfo.RedirectStandardError = true;
                p.Start();
                var t = p.StandardOutput.ReadLine();
                p.WaitForExit(15000);
                return string.IsNullOrEmpty(t) ? null : t.Trim();
            }
        }
        catch { return null; }
    }

    private void FillArtistAndTitleFromYoutubeTitle(string youtubeTitle)
    {
        var cleaned = Regex.Replace(youtubeTitle, "\\s*\\((official|video oficial|official video|lyrics|lyric video|audio|visualizer|hd|4k).*?\\)", "", RegexOptions.IgnoreCase);
        cleaned = Regex.Replace(cleaned, "\\s*\\[(official|video oficial|official video|lyrics|lyric video|audio|visualizer|hd|4k).*?\\]", "", RegexOptions.IgnoreCase);
        cleaned = Regex.Replace(cleaned, "\\s+", " ").Trim();

        string artist = "";
        string song = cleaned;
        var separators = new[] { " - ", " – ", " — ", " | " };
        foreach (var separator in separators)
        {
            var index = cleaned.IndexOf(separator, StringComparison.Ordinal);
            if (index > 0)
            {
                artist = cleaned.Substring(0, index).Trim();
                song = cleaned.Substring(index + separator.Length).Trim();
                break;
            }
        }
        if (artist.Length == 0)
        {
            var dash = cleaned.IndexOf("-");
            if (dash > 0)
            {
                artist = cleaned.Substring(0, dash).Trim();
                song = cleaned.Substring(dash + 1).Trim();
            }
        }
        if (artistBox.Text.Trim().Length == 0 && artist.Length > 0) artistBox.Text = artist;
        if (titleBox.Text.Trim().Length == 0 && song.Length > 0) titleBox.Text = song;
    }

    // ── TXT Base rápido ───────────────────────────────────────────────────────

    private void GenerateTxt()
    {
        if (!ValidateBasics(true)) return;
        Directory.CreateDirectory(SongFolder());

        var baseName = UltraStarUtils.SafeName(artistBox.Text + " - " + titleBox.Text);
        var txtPath = Path.Combine(SongFolder(), baseName + ".txt");
        var videoName = FindVideoFileName(baseName);
        var lines = BuildUltraStarTxt(baseName, videoName);
        File.WriteAllText(txtPath, lines, new UTF8Encoding(false));
        loadedTxtPath = txtPath;
        PrepareUltraStarMediaSequential(baseName);
        LoadMainCoverPreview();
        MarkTaskDone("TXT base", "Archivo creado: " + txtPath);
    }

    private string BuildUltraStarTxt(string baseName, string videoName)
    {
        int beat = 0;
        double bpm = UltraStarUtils.ParseDouble(bpmBox.Text, 300.0);
        if (bpm <= 0) bpm = 300.0;
        int gap = (int)UltraStarUtils.ParseDouble(gapBox.Text, 0.0);
        if (gap < 0) gap = 0;

        var sb = new StringBuilder();
        sb.AppendLine("#VERSION:1.1.0");
        sb.AppendLine("#TITLE:" + titleBox.Text.Trim());
        sb.AppendLine("#ARTIST:" + artistBox.Text.Trim());
        sb.AppendLine("#LANGUAGE:Español");
        sb.AppendLine("#GENRE:Karaoke");
        sb.AppendLine("#CREATOR:UltraStage Song Creator v1.0.0");
        sb.AppendLine("#MP3:" + baseName + ".mp3");
        sb.AppendLine("#COVER:" + baseName + ".jpg");
        if (videoName.Length > 0) sb.AppendLine("#VIDEO:" + videoName);
        sb.AppendLine("#BPM:" + bpm.ToString("0.##", CultureInfo.InvariantCulture));
        sb.AppendLine("#GAP:" + gap);
        var src = urlBox.Text.Trim();
        if (src.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            sb.AppendLine("#SOURCE:" + UltraStarUtils.CleanYouTubeUrl(src));

        foreach (var line in UltraStarUtils.GetCleanedLyricLines(lyricsBox.Text))
        {
            var words = line.Split(' ');
            for (int i = 0; i < words.Length; i++)
            {
                var word = i == 0 ? words[i] : " " + words[i];
                sb.AppendLine(": " + beat + " 4 12 " + word);
                beat += 4;
            }
            sb.AppendLine("- " + beat);
            beat += 8;
        }
        sb.AppendLine("E");
        return sb.ToString();
    }

    private string FindVideoFileName(string baseName)
    {
        var folder = SongFolder();
        if (!Directory.Exists(folder)) return "";
        foreach (var ext in new[] { ".mp4", ".avi", ".webm", ".mkv" })
        {
            var path = Path.Combine(folder, baseName + ext);
            if (File.Exists(path)) return Path.GetFileName(path);
        }
        return "";
    }

    private void PrepareUltraStarMediaSequential(string baseName)
    {
        var folder = SongFolder();
        var mp3 = Path.Combine(folder, baseName + ".mp3");
        var jpg = Path.Combine(folder, baseName + ".jpg");
        var source = Path.Combine(folder, baseName + ".mp4");
        if (!File.Exists(source) && !string.IsNullOrEmpty(localAudioPath) && File.Exists(localAudioPath))
            source = localAudioPath;

        if (!File.Exists(source)) return;
        var ffmpeg = LocalTool("ffmpeg.exe");
        if (!File.Exists(ffmpeg)) return;

        var cmds = new List<string>();
        if (!File.Exists(mp3))
            cmds.Add("\"" + ffmpeg + "\" -y -i \"" + source + "\" -vn -codec:a libmp3lame -b:a 192k \"" + mp3 + "\"");
        if (!File.Exists(jpg))
            cmds.Add("\"" + ffmpeg + "\" -y -ss 00:00:10 -i \"" + source + "\" -frames:v 1 -q:v 2 \"" + jpg + "\"");

        if (cmds.Count == 0) return;
        activeTaskName = "Generar MP3/Carátula";
        RunProcess("cmd.exe", "/c \"" + string.Join(" && ", cmds.ToArray()) + "\"", "Generando MP3 y carátula...");
    }

    // ── Pipeline Completo IA ──────────────────────────────────────────────────

    private void RunPipelineCompleto()
    {
        if (!ValidateBasics(true)) return;
        var input = urlBox.Text.Trim();
        if (input.Length == 0)
        {
            MessageBox.Show("Pega un link de YouTube o elige un archivo local con el botón 'Archivo...'.",
                "Falta fuente de audio", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var songFolder = SongFolder();
        Directory.CreateDirectory(songFolder);

        var lyricsTemp = Path.Combine(songFolder, "_lyrics_temp.txt");
        File.WriteAllText(lyricsTemp, lyricsBox.Text.Replace("\r\n", "\n"), new UTF8Encoding(false));

        var batchFile = LocalTool("pipeline_completo.bat");
        string pipelineScript = FindPipelineScript();
        string pythonExe = FindPythonExecutable();

        if (!File.Exists(batchFile) && (pipelineScript.Length == 0 || !HasAiPythonReady(pythonExe)))
        {
            var r = MessageBox.Show(
                "Falta instalar el entorno Python IA (PyTorch + Demucs + WhisperX + librosa)"
                + (pipelineScript.Length == 0 ? " y pipeline_completo.py." : ".")
                + "\n\n¿Quieres abrir 'Herramientas y Descargas' y pulsar '⬇ Instalar IA' para configurarlo automáticamente en 1 clic?",
                "Falta entorno IA (.venv)", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (r == DialogResult.Yes) OpenToolsDialog();
            return;
        }

        bool isLocal = File.Exists(input);
        var sbArgs = new StringBuilder();
        if (isLocal)
            sbArgs.AppendFormat("--audio \"{0}\" ", input);
        else
            sbArgs.AppendFormat("--url \"{0}\" ", UltraStarUtils.CleanYouTubeUrl(input));

        sbArgs.AppendFormat("--lyrics \"{0}\" --artist \"{1}\" --title \"{2}\" --output \"{3}\" --language {4} --mode {5}",
            lyricsTemp,
            artistBox.Text.Trim(),
            titleBox.Text.Trim(),
            outputBox.Text.Trim(),
            SelectedLangCode(),
            SelectedModeCode());

        double parsedBpm = UltraStarUtils.ParseDouble(bpmBox.Text, 0);
        if (parsedBpm > 0)
            sbArgs.Append(" --bpm " + parsedBpm.ToString("0.##", CultureInfo.InvariantCulture));

        int parsedGap;
        if (Int32.TryParse(gapBox.Text.Trim(), out parsedGap) && parsedGap >= 0)
            sbArgs.Append(" --gap " + parsedGap);

        pendingPipelineLoad = true;
        activeTaskName = "Pipeline Completo IA (" + SelectedModeCode() + ", " + SelectedLangCode() + ")";
        if (File.Exists(batchFile))
            RunProcess(batchFile, sbArgs.ToString(), "Pipeline IA en ejecución (Demucs + WhisperX + Pitch)...");
        else
            RunProcess(pythonExe, "-u \"" + pipelineScript + "\" " + sbArgs.ToString(), "Pipeline IA en ejecución (Demucs + WhisperX + Pitch)...");
        status.Text = "Pipeline IA iniciado. Puede demorar unos minutos (puedes ver el progreso abajo).";
    }

    private void OnPipelineCompleted()
    {
        pendingPipelineLoad = false;
        var baseName = UltraStarUtils.SafeName(artistBox.Text + " - " + titleBox.Text);
        var expectedTxt = Path.Combine(SongFolder(), baseName + ".txt");
        if (File.Exists(expectedTxt))
        {
            RepairTxtForUltraStar(expectedTxt);
            LoadSongFromTxt(expectedTxt);
            var rep = UltraStarValidator.Validate(expectedTxt);
            AppendLog("--- VALIDACIÓN AUTOMÁTICA ---\r\n" + rep.ToSummaryText());
            status.Text = "Pipeline completado (" + rep.TotalNotes + " notas, " + rep.UniquePitches + " tonos). Pulsa 'Abrir Editor Timeline' para revisar.";
        }
    }

    // ── Re-aplicar letra manteniendo tiempos existentes ───────────────────────

    private void ForceAlignLyrics()
    {
        if (!ValidateBasics(false)) return;
        var txtPath = ResolveCurrentTxtPath();
        if (txtPath.Length == 0 || !File.Exists(txtPath))
        {
            MessageBox.Show("Primero carga o genera un TXT.", "Falta TXT", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var lyricsLines = UltraStarUtils.GetCleanedLyricLines(lyricsBox.Text);
        if (lyricsLines.Length == 0)
        {
            MessageBox.Show("Escribe la letra en el cuadro antes de re-aplicar.", "Falta letra", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!RewriteTxtWithVisibleLyricsKeepingTimings(txtPath, lyricsLines))
        {
            MessageBox.Show("El TXT no tiene notas válidas.", "Sin notas", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        LoadSongFromTxt(txtPath);
        status.Text = "Letra re-aplicada sobre los tiempos existentes. Abre el Editor Timeline para revisar.";
    }

    private bool RewriteTxtWithVisibleLyricsKeepingTimings(string txtPath, string[] visibleLines)
    {
        var original = new List<string>(UltraStarUtils.ReadAllLinesSmart(txtPath));
        var prefix = new List<string>();
        var phraseGroups = new List<List<UltraNote>>();
        var currentGroup = new List<UltraNote>();
        bool beforeNotes = true;

        foreach (var raw in original)
        {
            var line = raw.TrimEnd();
            if (line.Length == 0) continue;
            if (UltraStarUtils.IsNoteLine(line))
            {
                beforeNotes = false;
                var parts = line.Split(new[] { ' ' }, 5);
                if (parts.Length >= 4)
                {
                    int start = 0, dur = 1;
                    Int32.TryParse(parts[1], out start);
                    Int32.TryParse(parts[2], out dur);
                    currentGroup.Add(new UltraNote { Type = parts[0], Start = start, Duration = Math.Max(1, dur), Pitch = parts[3] });
                }
            }
            else if (line[0] == '-' && !beforeNotes)
            {
                if (currentGroup.Count > 0) { phraseGroups.Add(currentGroup); currentGroup = new List<UltraNote>(); }
            }
            else if (beforeNotes && !line.Equals("E", StringComparison.OrdinalIgnoreCase))
            {
                prefix.Add(line);
            }
        }
        if (currentGroup.Count > 0) phraseGroups.Add(currentGroup);
        if (phraseGroups.Count == 0) return false;

        var allNotes = new List<UltraNote>();
        foreach (var g in phraseGroups) allNotes.AddRange(g);

        var lineWordLists = new List<string[]>();
        int totalWords = 0;
        foreach (var vl in visibleLines)
        {
            var cleaned = Regex.Replace(vl, "~+", "").Trim();
            if (cleaned.Length == 0) continue;
            var ws = Regex.Split(cleaned, "\\s+");
            if (ws.Length > 0) { lineWordLists.Add(ws); totalWords += ws.Length; }
        }
        if (totalWords == 0) return false;

        File.Copy(txtPath, txtPath + ".bak", true);
        var sb = new StringBuilder();
        foreach (var h in prefix) if (h.Length > 0) sb.AppendLine(h);

        int wordCursor = 0;
        int totalNotes = allNotes.Count;
        for (int li = 0; li < lineWordLists.Count; li++)
        {
            var ws = lineWordLists[li];
            int nStartIdx = Math.Min(totalNotes - 1, (int)Math.Floor((double)wordCursor * totalNotes / totalWords));
            int nEndIdx = Math.Min(totalNotes - 1, (int)Math.Floor((double)(wordCursor + ws.Length - 1) * totalNotes / totalWords));
            int spanStart = allNotes[nStartIdx].Start;
            int spanEnd = allNotes[nEndIdx].Start + allNotes[nEndIdx].Duration;
            int span = Math.Max(ws.Length, spanEnd - spanStart);

            int phraseFinalBeat = spanStart;
            for (int w = 0; w < ws.Length; w++)
            {
                int wb = spanStart + (int)Math.Round((double)w * span / ws.Length);
                int nwb = spanStart + (int)Math.Round((double)(w + 1) * span / ws.Length);
                int dur = Math.Max(1, nwb - wb);
                int ni = Math.Min(totalNotes - 1, (int)Math.Round((double)(wordCursor + w) * (totalNotes - 1) / Math.Max(1, totalWords - 1)));
                var refNote = allNotes[ni];
                var text = (w == 0) ? ws[w] : (" " + ws[w]);
                sb.AppendLine(refNote.Type + " " + wb + " " + dur + " " + refNote.Pitch + " " + text);
                phraseFinalBeat = Math.Max(phraseFinalBeat, wb + dur);
            }
            if (li < lineWordLists.Count - 1) sb.AppendLine("- " + phraseFinalBeat);
            wordCursor += ws.Length;
        }
        sb.AppendLine("E");
        File.WriteAllText(txtPath, sb.ToString(), new UTF8Encoding(false));
        return true;
    }

    // ── Reparar TXT sin borrar headers válidos ────────────────────────────────

    private void RepairTxtForUltraStar(string txtPath)
    {
        if (!File.Exists(txtPath)) return;
        var folder = Path.GetDirectoryName(txtPath);
        var allLines = new List<string>(UltraStarUtils.ReadAllLinesSmart(txtPath));
        var body = new List<string>();
        var headerOrder = new List<string>();
        var existing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool inBody = false;

        foreach (var raw in allLines)
        {
            var line = raw.TrimEnd();
            if (line.StartsWith("#"))
            {
                int colon = line.IndexOf(':');
                if (colon > 1)
                {
                    var key = line.Substring(1, colon - 1).Trim().ToUpperInvariant();
                    var value = line.Substring(colon + 1).Trim();
                    if (!existing.ContainsKey(key)) headerOrder.Add(key);
                    existing[key] = value;
                }
                continue;
            }
            if (UltraStarUtils.IsNoteLine(line) || line.StartsWith("-") || line.StartsWith("P"))
                inBody = true;
            if (inBody && line.Length > 0 && !line.Equals("E", StringComparison.OrdinalIgnoreCase))
            {
                if (Regex.IsMatch(line, "^P\\s*[12]$", RegexOptions.IgnoreCase)) continue;
                body.Add(line);
            }
        }
        if (body.Count == 0) return;

        // Asegurar TITLE / ARTIST
        if (!existing.ContainsKey("TITLE") || string.IsNullOrWhiteSpace(existing["TITLE"]))
            existing["TITLE"] = titleBox.Text.Trim();
        if (!existing.ContainsKey("ARTIST") || string.IsNullOrWhiteSpace(existing["ARTIST"]))
            existing["ARTIST"] = artistBox.Text.Trim();

        // Validar #MP3: preferir audio completo si existe, NO pisar con instrumental_voiceoff.mp3
        string curMp3 = existing.ContainsKey("MP3") ? existing["MP3"] : "";
        if (string.IsNullOrEmpty(curMp3) || !File.Exists(Path.Combine(folder, curMp3))
            || curMp3.IndexOf("voiceoff", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            var mainMp3 = PickSongFile(folder, "*.mp3", "voiceoff", "[Vocals]", "[Instrumental]");
            if (mainMp3.Length > 0) existing["MP3"] = mainMp3;
            else if (string.IsNullOrEmpty(curMp3))
            {
                var anyMp3 = PickSongFile(folder, "*.mp3", "", "", "");
                if (anyMp3.Length > 0) existing["MP3"] = anyMp3;
            }
        }

        // Detectar #COVER, #VIDEO, #INSTRUMENTAL, #VOCALS si faltan o no existen
        if (!existing.ContainsKey("COVER") || !File.Exists(Path.Combine(folder, existing["COVER"])))
        {
            var cov = PickSongFile(folder, "*.jpg;*.png", "", "", "");
            if (cov.Length > 0) existing["COVER"] = cov;
        }
        if (!existing.ContainsKey("VIDEO") || !File.Exists(Path.Combine(folder, existing["VIDEO"])))
        {
            var vid = PickSongFile(folder, "*.mp4;*.avi;*.mkv;*.webm", "", "", "");
            if (vid.Length > 0) existing["VIDEO"] = vid;
        }
        if (!existing.ContainsKey("INSTRUMENTAL") && File.Exists(Path.Combine(folder, "instrumental_voiceoff.mp3")))
            existing["INSTRUMENTAL"] = "instrumental_voiceoff.mp3";
        if (!existing.ContainsKey("VOCALS") && File.Exists(Path.Combine(folder, "vocals_voiceoff.mp3")))
            existing["VOCALS"] = "vocals_voiceoff.mp3";

        if (!existing.ContainsKey("BPM") || string.IsNullOrWhiteSpace(existing["BPM"])) existing["BPM"] = "300";
        else existing["BPM"] = existing["BPM"].Replace(',', '.');
        if (!existing.ContainsKey("GAP") || string.IsNullOrWhiteSpace(existing["GAP"])) existing["GAP"] = "0";
        if (!existing.ContainsKey("CREATOR")) existing["CREATOR"] = "UltraStage Song Creator v1.0.0";
        if (!existing.ContainsKey("LANGUAGE")) existing["LANGUAGE"] = "Español";

        var preferredOrder = new[] { "VERSION", "TITLE", "ARTIST", "LANGUAGE", "GENRE", "CREATOR", "MP3", "COVER", "VIDEO", "INSTRUMENTAL", "VOCALS", "BPM", "GAP", "VIDEOGAP", "SOURCE" };
        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        foreach (var k in preferredOrder)
        {
            if (existing.ContainsKey(k) && !string.IsNullOrWhiteSpace(existing[k]))
            {
                sb.AppendLine("#" + k + ":" + existing[k]);
                written.Add(k);
            }
        }
        foreach (var k in headerOrder)
        {
            if (!written.Contains(k) && existing.ContainsKey(k) && !string.IsNullOrWhiteSpace(existing[k]))
            {
                sb.AppendLine("#" + k + ":" + existing[k]);
                written.Add(k);
            }
        }
        foreach (var line in body) sb.AppendLine(line);
        sb.AppendLine("E");
        File.WriteAllText(txtPath, sb.ToString(), new UTF8Encoding(false));
    }

    private string PickSongFile(string folder, string patterns, string ex1, string ex2, string ex3)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return "";
        foreach (var pattern in patterns.Split(';'))
        {
            var files = Directory.GetFiles(folder, pattern);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                var name = Path.GetFileName(file);
                if (ex1.Length > 0 && name.IndexOf(ex1, StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (ex2.Length > 0 && name.IndexOf(ex2, StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (ex3.Length > 0 && name.IndexOf(ex3, StringComparison.OrdinalIgnoreCase) >= 0) continue;
                return name;
            }
        }
        return "";
    }

    // ── Carga, Validación, Editor y Herramientas ──────────────────────────────

    private void OpenExistingSongFolder(bool openEditorAfterLoad)
    {
        using (var dlg = new FolderBrowserDialog())
        {
            dlg.Description = "Elige la carpeta de una canción UltraStar ya existente para cargarla y ajustarla en el editor";
            dlg.ShowNewFolderButton = false;
            string startDir = lastSongFolderBrowse;
            if (string.IsNullOrEmpty(startDir) || !Directory.Exists(startDir))
                startDir = outputBox.Text.Trim();
            if (Directory.Exists(startDir))
                dlg.SelectedPath = startDir;
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            LoadExistingSongFolderPath(dlg.SelectedPath, openEditorAfterLoad);
        }
    }

    private void LoadExistingSongFolderPath(string folder, bool openEditorAfterLoad)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
        lastSongFolderBrowse = folder;
        string foundTxt = TimelineEditorForm.PickTxtInFolder(folder, this);
        if (string.IsNullOrEmpty(foundTxt)) return;
        LoadSongFromTxt(foundTxt);
        if (openEditorAfterLoad)
            OpenTimelineEditor();
    }

    private void LoadExistingSong()
    {
        using (var dialog = new OpenFileDialog())
        {
            dialog.Title = "Elige el TXT de una canción UltraStar";
            dialog.Filter = "UltraStar TXT (*.txt)|*.txt";
            string startDir = !string.IsNullOrEmpty(lastSongFolderBrowse) && Directory.Exists(lastSongFolderBrowse)
                ? lastSongFolderBrowse
                : outputBox.Text.Trim();
            if (Directory.Exists(startDir)) dialog.InitialDirectory = startDir;
            if (dialog.ShowDialog() != DialogResult.OK) return;
            LoadSongFromTxt(dialog.FileName);
        }
    }

    private void SelectLanguageFromHeader(string rawLang)
    {
        if (string.IsNullOrWhiteSpace(rawLang)) return;
        string l = rawLang.Trim().ToLowerInvariant();
        string code = "auto";
        if (l.StartsWith("esp") || l.StartsWith("spa") || l == "es") code = "es";
        else if (l.StartsWith("eng") || l.StartsWith("ing") || l == "en") code = "en";
        else if (l.StartsWith("por") || l == "pt") code = "pt";
        else if (l.StartsWith("fra") || l.StartsWith("fre") || l == "fr") code = "fr";
        else if (l.StartsWith("ita") || l == "it") code = "it";
        else if (l.StartsWith("deu") || l.StartsWith("ger") || l.StartsWith("ale") || l == "de") code = "de";
        int idx = Array.IndexOf(LangCodes, code);
        if (idx >= 0 && idx < langBox.Items.Count) langBox.SelectedIndex = idx;
    }

    private string ActiveSongFolder()
    {
        if (!string.IsNullOrEmpty(loadedTxtPath) && File.Exists(loadedTxtPath))
            return Path.GetDirectoryName(loadedTxtPath);
        return SongFolder();
    }

    private void LoadSongFromTxt(string txtPath)
    {
        if (string.IsNullOrEmpty(txtPath) || !File.Exists(txtPath)) return;
        loadedTxtPath = txtPath;
        loadedCoverHint = "";
        localAudioPath = "";
        artistBox.Text = "";
        titleBox.Text = "";
        bpmBox.Text = "auto";
        gapBox.Text = "auto";
        urlBox.Text = "";

        var folder = Path.GetDirectoryName(txtPath);
        if (!string.IsNullOrEmpty(folder))
        {
            lastSongFolderBrowse = folder;
            var parent = Path.GetDirectoryName(folder);
            if (!string.IsNullOrEmpty(parent)) outputBox.Text = parent;
        }

        string hdrMp3 = "", hdrAudio = "", hdrVideo = "";
        var lyricLines = new List<string>();
        var currentLine = new StringBuilder();
        foreach (var raw in UltraStarUtils.ReadAllLinesSmart(txtPath))
        {
            if (raw.StartsWith("#ARTIST:", StringComparison.OrdinalIgnoreCase)) artistBox.Text = raw.Substring(8).Trim();
            else if (raw.StartsWith("#TITLE:", StringComparison.OrdinalIgnoreCase)) titleBox.Text = raw.Substring(7).Trim();
            else if (raw.StartsWith("#BPM:", StringComparison.OrdinalIgnoreCase)) bpmBox.Text = raw.Substring(5).Trim().Replace(',', '.');
            else if (raw.StartsWith("#GAP:", StringComparison.OrdinalIgnoreCase)) gapBox.Text = raw.Substring(5).Trim().Replace(',', '.');
            else if (raw.StartsWith("#SOURCE:", StringComparison.OrdinalIgnoreCase)) urlBox.Text = raw.Substring(8).Trim();
            else if (raw.StartsWith("#LANGUAGE:", StringComparison.OrdinalIgnoreCase)) SelectLanguageFromHeader(raw.Substring(10).Trim());
            else if (raw.StartsWith("#COVER:", StringComparison.OrdinalIgnoreCase)) loadedCoverHint = raw.Substring(7).Trim();
            else if (raw.StartsWith("#MP3:", StringComparison.OrdinalIgnoreCase)) hdrMp3 = raw.Substring(5).Trim();
            else if (raw.StartsWith("#AUDIO:", StringComparison.OrdinalIgnoreCase)) hdrAudio = raw.Substring(7).Trim();
            else if (raw.StartsWith("#VIDEO:", StringComparison.OrdinalIgnoreCase)) hdrVideo = raw.Substring(7).Trim();
            else if (UltraStarUtils.IsNoteLine(raw))
            {
                var parts = raw.Split(new[] { ' ' }, 5);
                if (parts.Length >= 5) currentLine.Append(parts[4]);
            }
            else if (raw.StartsWith("-") && currentLine.Length > 0)
            {
                lyricLines.Add(Regex.Replace(currentLine.ToString(), "\\s+", " ").Trim());
                currentLine.Length = 0;
            }
        }
        if (currentLine.Length > 0) lyricLines.Add(Regex.Replace(currentLine.ToString(), "\\s+", " ").Trim());
        lyricsBox.Text = string.Join(Environment.NewLine, lyricLines.ToArray()).Trim();

        if (urlBox.Text.Trim().Length == 0 && folder != null)
        {
            var metaPath = Path.Combine(folder, "meta.json");
            if (File.Exists(metaPath))
            {
                try
                {
                    var metaJson = UltraStarUtils.ReadAllTextSmart(metaPath);
                    var m = Regex.Match(metaJson, "\"url\"\\s*:\\s*\"([^\"]+)\"");
                    if (m.Success) urlBox.Text = m.Groups[1].Value;
                }
                catch { }
            }
        }

        // Si no hay URL, apuntar al archivo local de audio/video encontrado en la carpeta
        if (urlBox.Text.Trim().Length == 0 && folder != null)
        {
            string localMedia = UltraStarUtils.FindFileInFolderSmart(folder, hdrVideo);
            if (localMedia.Length == 0) localMedia = UltraStarUtils.FindFileInFolderSmart(folder, hdrMp3);
            if (localMedia.Length == 0) localMedia = UltraStarUtils.FindFileInFolderSmart(folder, hdrAudio);
            if (localMedia.Length == 0)
            {
                var anyMedia = PickSongFile(folder, "*.mp4;*.mkv;*.avi;*.webm;*.mp3;*.ogg;*.m4a;*.wav;*.flac", "voiceoff", "[Vocals]", "[Instrumental]");
                if (anyMedia.Length > 0) localMedia = Path.Combine(folder, anyMedia);
            }
            if (localMedia.Length > 0 && File.Exists(localMedia))
            {
                localAudioPath = localMedia;
                urlBox.Text = localMedia;
            }
        }

        LoadMainCoverPreview();
        var rep = UltraStarValidator.Validate(txtPath);
        string mediaSummary = "";
        if (folder != null)
        {
            bool hasAud = UltraStarUtils.FindFileInFolderSmart(folder, hdrMp3).Length > 0
                || UltraStarUtils.FindFileInFolderSmart(folder, hdrAudio).Length > 0
                || PickSongFile(folder, "*.mp3;*.ogg;*.m4a;*.wav;*.flac", "voiceoff", "", "").Length > 0;
            bool hasVid = UltraStarUtils.FindFileInFolderSmart(folder, hdrVideo).Length > 0
                || PickSongFile(folder, "*.mp4;*.mkv;*.avi;*.webm", "", "", "").Length > 0;
            bool hasStems = File.Exists(Path.Combine(folder, "vocals_voiceoff.mp3")) || File.Exists(Path.Combine(folder, "instrumental_voiceoff.mp3"));
            mediaSummary = "  |  " + (hasAud ? "Audio OK" : "Sin audio") + ", " + (hasVid ? "Video OK" : "Sin video") + (hasStems ? ", Stems IA" : "");
        }
        status.Text = "Cargado: " + Path.GetFileName(txtPath) + "  |  " + rep.TotalNotes + " notas, " + rep.TotalPhrases + " frases" + mediaSummary;
        AppendLog("=== Cargado desde carpeta: " + txtPath + " ===\r\n" + rep.ToSummaryText());
    }

    private void ValidateCurrentTxt()
    {
        var txtPath = ResolveCurrentTxtPath();
        if (txtPath.Length == 0 || !File.Exists(txtPath))
        {
            MessageBox.Show("Primero carga o genera un TXT UltraStar.", "Sin TXT", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var rep = UltraStarValidator.Validate(txtPath);
        var summary = rep.ToSummaryText();
        AppendLog("=== VALIDACIÓN TXT ===\r\n" + summary);
        MessageBoxIcon icon = rep.Errors.Count > 0 ? MessageBoxIcon.Error
            : (rep.Warnings.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        MessageBox.Show(summary, "Validación UltraStar — " + Path.GetFileName(txtPath), MessageBoxButtons.OK, icon);
    }

    private void OpenTimelineEditor()
    {
        var txtPath = ResolveCurrentTxtPath();
        if (txtPath.Length == 0 || !File.Exists(txtPath))
        {
            var r = MessageBox.Show(
                "No hay ninguna canción cargada todavía.\n\n¿Quieres elegir ahora la carpeta de una canción UltraStar ya existente para abrirla en el Editor?",
                "Abrir canción existente", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (r == DialogResult.Yes) OpenExistingSongFolder(true);
            return;
        }
        var editor = new TimelineEditorForm(txtPath, LocalTool("mpv.exe"));
        editor.OnSongChanged = delegate(string newTxt)
        {
            if (!IsDisposed)
                BeginInvoke((Action)delegate { LoadSongFromTxt(newTxt); });
        };
        editor.OnOpenToolsRequested = delegate
        {
            if (!IsDisposed)
                BeginInvoke((Action)delegate { OpenToolsDialog(); });
        };
        editor.Show();
    }

    private void OpenSongFolder()
    {
        var folder = ActiveSongFolder();
        Directory.CreateDirectory(folder);
        Process.Start("explorer.exe", "\"" + folder + "\"");
    }

    private void LoadMainCoverPreview()
    {
        try
        {
            var folder = ActiveSongFolder();
            string cover = "";
            if (!string.IsNullOrEmpty(loadedCoverHint))
                cover = UltraStarUtils.FindFileInFolderSmart(folder, loadedCoverHint);
            if (cover.Length == 0)
            {
                var baseName = UltraStarUtils.SafeName(artistBox.Text + " - " + titleBox.Text);
                var candidate = Path.Combine(folder, baseName + ".jpg");
                if (File.Exists(candidate)) cover = candidate;
            }
            if (cover.Length == 0)
            {
                var found = PickSongFile(folder, "*.jpg;*.jpeg;*.png", "", "", "");
                if (found.Length > 0) cover = Path.Combine(folder, found);
            }
            if (cover.Length == 0 || !File.Exists(cover)) { coverPreview.Image = null; return; }
            using (var img = Image.FromFile(cover))
                coverPreview.Image = new Bitmap(img);
        }
        catch { coverPreview.Image = null; }
    }

    private void PreviewVideo()
    {
        var mpv = LocalTool("mpv.exe");
        if (!File.Exists(mpv))
        {
            PromptMissingTool("mpv.exe", "previsualizar vídeos y reproducir audio en el Editor Timeline");
            return;
        }
        var folder = ActiveSongFolder();
        var baseName = UltraStarUtils.SafeName(artistBox.Text + " - " + titleBox.Text);
        var video = Path.Combine(folder, FindVideoFileName(baseName));
        if (!File.Exists(video))
        {
            var anyVid = PickSongFile(folder, "*.mp4;*.mkv;*.avi;*.webm;*.mpg;*.mov", "", "", "");
            if (anyVid.Length > 0) video = Path.Combine(folder, anyVid);
        }
        if (!File.Exists(video))
        {
            MessageBox.Show("No se encontró video en la carpeta de la canción.", "No hay video", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        Process.Start(mpv, "\"" + video + "\"");
    }

    private void OpenCoverTool()
    {
        if (!ValidateBasics(false)) return;
        var folder = ActiveSongFolder();
        var baseName = UltraStarUtils.SafeName(artistBox.Text + " - " + titleBox.Text);
        var videoPath = Path.Combine(folder, FindVideoFileName(baseName));
        if (!File.Exists(videoPath))
        {
            var anyVid = PickSongFile(folder, "*.mp4;*.mkv;*.avi;*.webm;*.mpg;*.mov", "", "", "");
            if (anyVid.Length > 0) videoPath = Path.Combine(folder, anyVid);
        }
        var coverPath = !string.IsNullOrEmpty(loadedCoverHint)
            ? Path.Combine(folder, Path.GetFileName(loadedCoverHint))
            : Path.Combine(folder, baseName + ".jpg");
        var tool = new CoverToolForm(videoPath, coverPath, LocalTool("ffmpeg.exe"));
        tool.ShowDialog();
        LoadMainCoverPreview();
    }

    private string ResolveCurrentTxtPath()
    {
        if (!string.IsNullOrEmpty(loadedTxtPath) && File.Exists(loadedTxtPath)) return loadedTxtPath;
        if (artistBox.Text.Trim().Length > 0 && titleBox.Text.Trim().Length > 0)
        {
            var baseName = UltraStarUtils.SafeName(artistBox.Text + " - " + titleBox.Text);
            var txtPath = Path.Combine(SongFolder(), baseName + ".txt");
            if (File.Exists(txtPath)) return txtPath;
        }
        return "";
    }

    // ── Process runner con cancelación de árbol completo ──────────────────────

    private void RunProcess(string fileName, string args, string runningText)
    {
        if (activeProcess != null && !activeProcess.HasExited)
        {
            MessageBox.Show("Ya hay un proceso en ejecución (" + activeTaskName + "). Espera o cancélalo primero.",
                "Proceso activo", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        try
        {
            status.Text = runningText;
            AppendLog("=== INICIO: " + CurrentTaskLabel() + " ===");
            string workDir = (artistBox.Text.Trim().Length > 0 && titleBox.Text.Trim().Length > 0)
                ? SongFolder()
                : AppDomain.CurrentDomain.BaseDirectory;
            Directory.CreateDirectory(workDir);
            var process = new Process();
            process.StartInfo.FileName = fileName;
            process.StartInfo.Arguments = args;
            process.StartInfo.WorkingDirectory = workDir;
            process.StartInfo.UseShellExecute = false;
            process.StartInfo.CreateNoWindow = true;
            process.StartInfo.RedirectStandardError = true;
            process.StartInfo.RedirectStandardOutput = true;
            process.StartInfo.StandardOutputEncoding = Encoding.UTF8;
            process.StartInfo.StandardErrorEncoding = Encoding.UTF8;
            process.EnableRaisingEvents = true;
            process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e) { AppendLog(e.Data); };
            process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e) { AppendLog(e.Data); };
            process.Exited += delegate
            {
                if (IsDisposed) return;
                BeginInvoke((Action)delegate
                {
                    var task = CurrentTaskLabel();
                    int code = 0;
                    try { code = process.ExitCode; } catch { }
                    status.Text = code == 0 ? "TERMINADO: " + task : "ERROR (" + code + "): " + task + ". Revisa el log.";
                    AppendLog(code == 0 ? "=== TERMINADO: " + task + " ===" : "=== ERROR (" + code + "): " + task + " ===");
                    if (code == 0 && pendingPipelineLoad) OnPipelineCompleted();
                    else pendingPipelineLoad = false;

                    cancelButton.Enabled = false;
                    cancelButton.BackColor = Color.FromArgb(46, 30, 34);
                    cancelButton.ForeColor = Color.FromArgb(165, 125, 130);
                    activityTimer.Stop();
                    activeLabel.Text = "";
                    activeProcess = null;
                    activeTaskName = "";
                    try { process.Dispose(); } catch { }
                });
            };
            process.Start();
            activeProcess = process;
            cancelButton.Enabled = true;
            cancelButton.BackColor = Color.FromArgb(148, 42, 50);
            cancelButton.ForeColor = Color.White;
            activityDots = 0;
            activeLabel.Text = "Trabajando: " + CurrentTaskLabel() + "...";
            activityTimer.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void CancelActiveProcess()
    {
        try
        {
            if (activeProcess != null && !activeProcess.HasExited)
            {
                // Matar el árbol completo de subprocesos (cmd -> python -> ffmpeg/demucs)
                var kill = Process.Start(new ProcessStartInfo("taskkill", "/T /F /PID " + activeProcess.Id)
                { UseShellExecute = false, CreateNoWindow = true });
                if (kill != null) kill.WaitForExit(3000);
                status.Text = "Proceso cancelado.";
                AppendLog("=== PROCESO CANCELADO POR EL USUARIO ===");
            }
        }
        catch { status.Text = "No se pudo cancelar el proceso."; }
        pendingPipelineLoad = false;
        cancelButton.Enabled = false;
        cancelButton.BackColor = Color.FromArgb(46, 30, 34);
        cancelButton.ForeColor = Color.FromArgb(165, 125, 130);
        activityTimer.Stop();
        activeLabel.Text = "";
        activeProcess = null;
        activeTaskName = "";
    }

    private string CurrentTaskLabel() { return string.IsNullOrEmpty(activeTaskName) ? "Proceso" : activeTaskName; }

    private void MarkTaskDone(string title, string detail)
    {
        status.Text = "TERMINADO: " + title;
        AppendLog("=== TERMINADO: " + title + " ===");
        if (!string.IsNullOrEmpty(detail)) AppendLog(detail);
    }

    private void AppendLog(string line)
    {
        if (string.IsNullOrEmpty(line) || !IsHandleCreated || IsDisposed) return;
        BeginInvoke((Action)delegate
        {
            logBox.AppendText(line + Environment.NewLine);
            logBox.SelectionStart = logBox.TextLength;
            logBox.ScrollToCaret();
            if (line.IndexOf("[download]", StringComparison.OrdinalIgnoreCase) >= 0)
                status.Text = line.Length > 120 ? line.Substring(0, 120) : line;
        });
    }

    private bool ValidateBasics(bool requireLyrics)
    {
        if (artistBox.Text.Trim().Length == 0 || titleBox.Text.Trim().Length == 0)
        {
            MessageBox.Show("Completa artista y título.", "Faltan datos", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
        if (requireLyrics && lyricsBox.Text.Trim().Length == 0)
        {
            MessageBox.Show("Pega la letra antes de continuar.", "Falta letra", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
        return true;
    }

    private string SongFolder()
    {
        return Path.Combine(outputBox.Text.Trim(), UltraStarUtils.SafeName(artistBox.Text + " - " + titleBox.Text));
    }

    private void RefreshToolsBadge()
    {
        if (hdrToolsBtn == null) return;
        int missing = 0;
        if (!File.Exists(LocalTool("mpv.exe"))) missing++;
        if (!File.Exists(LocalTool("ffmpeg.exe"))) missing++;
        if (!File.Exists(LocalTool("yt-dlp.exe"))) missing++;
        if (missing > 0)
        {
            hdrToolsBtn.Text = "⬇ Herramientas (" + missing + ")";
            hdrToolsBtn.BackColor = Color.FromArgb(164, 96, 24);
        }
        else
        {
            hdrToolsBtn.Text = "✓ Herramientas";
            hdrToolsBtn.BackColor = Color.FromArgb(34, 48, 66);
        }
    }

    private void PromptMissingTool(string toolName, string purpose)
    {
        var res = MessageBox.Show(
            "No se encontró " + toolName + " (necesario para " + purpose + ").\n\n"
            + "¿Quieres abrir 'Herramientas y Descargas' para bajarlo en 1 clic o abrir su link oficial?",
            "Falta " + toolName, MessageBoxButtons.YesNo, MessageBoxIcon.Information);
        if (res == DialogResult.Yes)
            OpenToolsDialog();
    }

    private void OpenToolsDialog()
    {
        using (var dlg = new ToolsSetupForm(AppDomain.CurrentDomain.BaseDirectory, LocalTool, FindPipelineScript, FindPythonExecutable))
        {
            dlg.ShowDialog(this);
        }
        RefreshToolsBadge();
    }

    private string LocalTool(string fileName)
    {
        var dir = AppDomain.CurrentDomain.BaseDirectory;
        var parent = Path.GetFullPath(Path.Combine(dir, ".."));
        string[] candidates = {
            Path.Combine(dir, fileName),
            Path.Combine(dir, "tools", fileName),
            Path.Combine(dir, "dist", fileName),
            Path.Combine(parent, "tools", fileName),
            Path.Combine(Environment.CurrentDirectory, "tools", fileName),
            Path.Combine(Environment.CurrentDirectory, fileName)
        };
        foreach (var path in candidates)
            if (File.Exists(path)) return path;
        return Path.Combine(dir, fileName);
    }

    private string FindPipelineScript()
    {
        var dir = AppDomain.CurrentDomain.BaseDirectory;
        var parent = Path.GetFullPath(Path.Combine(dir, ".."));
        string[] candidates = {
            Path.Combine(dir, "pipeline_completo.py"),
            Path.Combine(dir, "pipeline", "pipeline_completo.py"),
            Path.Combine(parent, "pipeline", "pipeline_completo.py"),
            Path.Combine(Environment.CurrentDirectory, "pipeline", "pipeline_completo.py"),
            Path.Combine(Environment.CurrentDirectory, "pipeline_completo.py")
        };
        foreach (var p in candidates)
            if (File.Exists(p)) return p;
        return "";
    }

    private string FindPythonExecutable()
    {
        var dir = AppDomain.CurrentDomain.BaseDirectory;
        var parent = Path.GetFullPath(Path.Combine(dir, ".."));
        string[] candidates = {
            Path.Combine(dir, ".venv", "Scripts", "python.exe"),
            Path.Combine(parent, ".venv", "Scripts", "python.exe"),
            Path.Combine(dir, "python", "python.exe"),
            Path.Combine(Environment.CurrentDirectory, ".venv", "Scripts", "python.exe")
        };
        foreach (var p in candidates)
            if (File.Exists(p)) return p;
        return "";
    }

    public static bool HasAiPythonReady(string pythonExe)
    {
        if (string.IsNullOrEmpty(pythonExe) || !File.Exists(pythonExe)) return false;
        try
        {
            // .venv\Scripts\python.exe -> .venv\Lib\site-packages\{torch,demucs,whisperx}
            string pyDir = Path.GetDirectoryName(pythonExe);
            string envRoot = Path.GetFileName(pyDir).Equals("Scripts", StringComparison.OrdinalIgnoreCase)
                ? Path.GetDirectoryName(pyDir)
                : pyDir;
            string sp = Path.Combine(envRoot, "Lib", "site-packages");
            return Directory.Exists(Path.Combine(sp, "torch"))
                && Directory.Exists(Path.Combine(sp, "demucs"))
                && Directory.Exists(Path.Combine(sp, "whisperx"));
        }
        catch { return false; }
    }

    [STAThread]
    public static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new UltraStageSongCreatorForm());
    }
}

public class CoverToolForm : Form
{
    private readonly string videoPath;
    private readonly string coverPath;
    private readonly string ffmpegPath;
    private readonly PictureBox preview = new PictureBox();
    private readonly Label status = new Label();
    private double currentSecond = 10;
    private string tempFrame;

    public CoverToolForm(string videoPath, string coverPath, string ffmpegPath)
    {
        this.videoPath = videoPath;
        this.coverPath = coverPath;
        this.ffmpegPath = ffmpegPath;

        Text = "UltraStage Song Creator — Carátula JPG";
        Width = 620;
        Height = 500;
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 9.5f);
        BackColor = Color.FromArgb(14, 16, 22);
        ForeColor = Color.FromArgb(236, 242, 255);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        Func<string, int, int, Color, Button> mk = delegate(string t, int x, int w, Color bg)
        {
            var b = new Button
            {
                Text = t, Left = x, Top = 12, Width = w, Height = 30,
                FlatStyle = FlatStyle.Flat, BackColor = bg, ForeColor = Color.White,
                Cursor = Cursors.Hand, UseVisualStyleBackColor = false
            };
            b.FlatAppearance.BorderColor = Color.FromArgb(52, 62, 86);
            Controls.Add(b);
            return b;
        };

        Color btnBg = Color.FromArgb(34, 40, 56);
        var backBig = mk("<< 5s", 18, 75, btnBg);
        backBig.Click += delegate { MoveFrame(-5); };

        var backSmall = mk("< 1s", 100, 65, btnBg);
        backSmall.Click += delegate { MoveFrame(-1); };

        var useButton = mk("💾 Usar esta imagen", 173, 140, Color.FromArgb(26, 118, 78));
        useButton.Click += delegate { UseCurrentFrame(); };

        var fwdSmall = mk("1s >", 321, 65, btnBg);
        fwdSmall.Click += delegate { MoveFrame(1); };

        var fwdBig = mk("5s >>", 393, 75, btnBg);
        fwdBig.Click += delegate { MoveFrame(5); };

        var imageButton = mk("📂 Elegir archivo", 475, 115, btnBg);
        imageButton.Click += delegate { PickImage(); };

        preview.Left = 18;
        preview.Top = 58;
        preview.Width = 572;
        preview.Height = 348;
        preview.BackColor = Color.FromArgb(9, 11, 16);
        preview.BorderStyle = BorderStyle.FixedSingle;
        preview.SizeMode = PictureBoxSizeMode.Zoom;
        Controls.Add(preview);

        status.Left = 18;
        status.Top = 416;
        status.Width = 572;
        status.Height = 34;
        status.ForeColor = Color.FromArgb(146, 164, 196);
        status.BackColor = BackColor;
        Controls.Add(status);

        tempFrame = Path.Combine(Path.GetTempPath(), "karaoke_cover_" + Guid.NewGuid().ToString("N") + ".jpg");
        FormClosed += delegate { try { if (File.Exists(tempFrame)) File.Delete(tempFrame); } catch { } };
        RenderCurrentFrame();
        LoadPreview(tempFrame);
    }

    private void MoveFrame(double seconds)
    {
        currentSecond = Math.Max(0, currentSecond + seconds);
        RenderCurrentFrame();
        LoadPreview(tempFrame);
    }

    private void RenderCurrentFrame()
    {
        if (!File.Exists(videoPath)) { status.Text = "No encontré el video de la canción."; return; }
        if (!File.Exists(ffmpegPath)) { status.Text = "No encontré ffmpeg.exe."; return; }
        using (var process = new Process())
        {
            process.StartInfo.FileName = ffmpegPath;
            process.StartInfo.Arguments = "-y -ss " + currentSecond.ToString("0.###", CultureInfo.InvariantCulture)
                + " -i \"" + videoPath + "\" -frames:v 1 -q:v 2 \"" + tempFrame + "\"";
            process.StartInfo.UseShellExecute = false;
            process.StartInfo.CreateNoWindow = true;
            process.Start();
            process.WaitForExit();
        }
        status.Text = "Fotograma: " + currentSecond.ToString("0.0") + "s";
    }

    private void UseCurrentFrame()
    {
        if (!File.Exists(tempFrame)) RenderCurrentFrame();
        if (File.Exists(tempFrame)) File.Copy(tempFrame, coverPath, true);
        status.Text = "Carátula guardada: " + coverPath;
        LoadPreview(coverPath);
    }

    private void PickImage()
    {
        using (var dialog = new OpenFileDialog())
        {
            dialog.Filter = "Imágenes|*.jpg;*.jpeg;*.png;*.bmp";
            if (dialog.ShowDialog() != DialogResult.OK) return;
            File.Copy(dialog.FileName, coverPath, true);
            status.Text = "Imagen copiada como carátula.";
            LoadPreview(coverPath);
        }
    }

    private void LoadPreview(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            using (var img = Image.FromFile(path))
                preview.Image = new Bitmap(img);
        }
        catch { status.Text = "No pude cargar la vista previa de la carátula."; }
    }
}

public class ToolsSetupForm : Form
{
    private readonly string baseDir;
    private readonly string toolsDir;
    private readonly Func<string, string> resolveTool;
    private readonly Func<string> resolvePipeline;
    private readonly Func<string> resolvePython;

    private readonly TextBox logBox = new TextBox();
    private readonly Label lbMpv = new Label();
    private readonly Label lbFfmpeg = new Label();
    private readonly Label lbYtdlp = new Label();
    private readonly Label lbPython = new Label();
    private readonly Button btnAll;
    private bool busy = false;

    public ToolsSetupForm(string baseDir, Func<string, string> resolveTool, Func<string> resolvePipeline, Func<string> resolvePython)
    {
        this.baseDir = baseDir;
        this.toolsDir = Path.Combine(baseDir, "tools");
        this.resolveTool = resolveTool;
        this.resolvePipeline = resolvePipeline;
        this.resolvePython = resolvePython;

        Text = "UltraStage Song Creator — Herramientas y Descargas";
        Width = 790;
        Height = 580;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        Font = new Font("Segoe UI", 9.2f);
        BackColor = Color.FromArgb(14, 16, 22);
        ForeColor = Color.FromArgb(236, 242, 255);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        var title = new Label
        {
            Text = "HERRAMIENTAS EXTERNAS Y LINKS DE DESCARGA",
            Font = new Font("Segoe UI", 12.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(236, 242, 255),
            Left = 18, Top = 14, AutoSize = true
        };
        Controls.Add(title);

        var sub = new Label
        {
            Text = "Descarga en 1 clic a la carpeta tools\\ (o usa los links oficiales para bajarlas manualmente):",
            ForeColor = Color.FromArgb(150, 170, 202),
            Font = new Font("Segoe UI", 8.8f),
            Left = 18, Top = 40, AutoSize = true
        };
        Controls.Add(sub);

        int y = 72;
        AddToolRow(y, "mpv.exe", "Reproductor vídeo/audio sincronizado (Editor Timeline)", lbMpv,
            "GitHub shinchiro/mpv-winbuild-cmake", "https://github.com/shinchiro/mpv-winbuild-cmake/releases",
            delegate { RunDownload("mpv"); });
        y += 58;

        AddToolRow(y, "ffmpeg.exe", "Forma de onda, exportación MP3/WAV y carátulas JPG", lbFfmpeg,
            "gyan.dev FFmpeg Essentials (ZIP)", "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip",
            delegate { RunDownload("ffmpeg"); });
        y += 58;

        AddToolRow(y, "yt-dlp.exe", "Detección de artista/título y descarga desde YouTube", lbYtdlp,
            "GitHub yt-dlp/yt-dlp (descarga directa)", "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe",
            delegate { RunDownload("ytdlp"); });
        y += 58;

        AddInfoRow(y, "Python 3.12 + IA", "Opcional (Pipeline IA: Demucs + WhisperX + librosa)", lbPython,
            "Descargar Python (Windows)", "https://www.python.org/downloads/windows/",
            "PyTorch / CUDA", "https://pytorch.org/get-started/locally/");
        y += 58;

        AddUltraStageRow(y);
        y += 54;

        btnAll = new Button
        {
            Text = "⬇ Descargar todo (mpv + ffmpeg + yt-dlp)",
            Left = 18, Top = y, Width = 310, Height = 34,
            FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(30, 138, 76), ForeColor = Color.White,
            Font = new Font("Segoe UI", 9.3f, FontStyle.Bold), Cursor = Cursors.Hand
        };
        btnAll.FlatAppearance.BorderSize = 0;
        btnAll.Click += delegate { RunDownload("all"); };
        Controls.Add(btnAll);

        var btnFolder = new Button
        {
            Text = "Abrir carpeta tools\\",
            Left = 338, Top = y, Width = 152, Height = 34,
            FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(34, 40, 56), ForeColor = Color.FromArgb(236, 242, 255),
            Cursor = Cursors.Hand
        };
        btnFolder.FlatAppearance.BorderColor = Color.FromArgb(56, 66, 92);
        btnFolder.Click += delegate
        {
            Directory.CreateDirectory(toolsDir);
            Process.Start("explorer.exe", "\"" + toolsDir + "\"");
        };
        Controls.Add(btnFolder);

        var btnRefresh = new Button
        {
            Text = "↻ Comprobar",
            Left = 498, Top = y, Width = 112, Height = 34,
            FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(34, 40, 56), ForeColor = Color.FromArgb(236, 242, 255),
            Cursor = Cursors.Hand
        };
        btnRefresh.FlatAppearance.BorderColor = Color.FromArgb(56, 66, 92);
        btnRefresh.Click += delegate { RefreshStatuses(); };
        Controls.Add(btnRefresh);

        var btnClose = new Button
        {
            Text = "Cerrar",
            Left = 668, Top = y, Width = 92, Height = 34,
            FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(44, 48, 62), ForeColor = Color.White,
            DialogResult = DialogResult.OK, Cursor = Cursors.Hand
        };
        btnClose.FlatAppearance.BorderSize = 0;
        Controls.Add(btnClose);
        y += 44;

        logBox.Left = 18;
        logBox.Top = y;
        logBox.Width = 742;
        logBox.Height = 122;
        logBox.Multiline = true;
        logBox.ReadOnly = true;
        logBox.ScrollBars = ScrollBars.Vertical;
        logBox.BorderStyle = BorderStyle.FixedSingle;
        logBox.BackColor = Color.FromArgb(10, 12, 18);
        logBox.ForeColor = Color.FromArgb(176, 214, 246);
        logBox.Font = new Font("Consolas", 8.5f);
        logBox.Text = "Carpeta de destino: " + toolsDir + "\r\nPulsa 'Descargar todo' o cualquier botón '⬇ Bajar' para instalar automáticamente.";
        Controls.Add(logBox);

        RefreshStatuses();
    }

    private void AddToolRow(int y, string name, string desc, Label statusLbl, string linkText, string url, Action onDownload)
    {
        var card = new Panel
        {
            Left = 18, Top = y, Width = 742, Height = 50,
            BackColor = Color.FromArgb(20, 24, 34)
        };
        card.Paint += delegate(object s, PaintEventArgs pe)
        {
            using (var pen = new Pen(Color.FromArgb(44, 52, 74)))
                pe.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
        };
        Controls.Add(card);

        statusLbl.Left = 10; statusLbl.Top = 14; statusLbl.Width = 86; statusLbl.Height = 22;
        statusLbl.TextAlign = ContentAlignment.MiddleCenter;
        statusLbl.Font = new Font("Consolas", 8.5f, FontStyle.Bold);
        card.Controls.Add(statusLbl);

        var lbName = new Label
        {
            Text = name, Left = 104, Top = 6, Width = 140, Height = 19,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), ForeColor = Color.FromArgb(236, 242, 255)
        };
        card.Controls.Add(lbName);

        var lbDesc = new Label
        {
            Text = desc, Left = 104, Top = 26, Width = 310, Height = 18,
            Font = new Font("Segoe UI", 8.2f), ForeColor = Color.FromArgb(148, 166, 198)
        };
        card.Controls.Add(lbDesc);

        var link = new LinkLabel
        {
            Text = linkText, Left = 420, Top = 16, Width = 226, Height = 20,
            LinkColor = Color.FromArgb(56, 226, 199),
            ActiveLinkColor = Color.FromArgb(155, 107, 255),
            VisitedLinkColor = Color.FromArgb(56, 226, 199),
            Font = new Font("Segoe UI", 8.4f)
        };
        link.LinkClicked += delegate { OpenUrl(url); };
        card.Controls.Add(link);

        var btn = new Button
        {
            Text = "⬇ Bajar", Left = 652, Top = 10, Width = 80, Height = 30,
            FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(46, 86, 164), ForeColor = Color.White,
            Font = new Font("Segoe UI", 8.6f, FontStyle.Bold), Cursor = Cursors.Hand
        };
        btn.FlatAppearance.BorderSize = 0;
        btn.Click += delegate { onDownload(); };
        card.Controls.Add(btn);
    }

    private void AddInfoRow(int y, string name, string desc, Label statusLbl, string link1Text, string url1, string link2Text, string url2)
    {
        var card = new Panel
        {
            Left = 18, Top = y, Width = 742, Height = 50,
            BackColor = Color.FromArgb(20, 24, 34)
        };
        card.Paint += delegate(object s, PaintEventArgs pe)
        {
            using (var pen = new Pen(Color.FromArgb(44, 52, 74)))
                pe.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
        };
        Controls.Add(card);

        statusLbl.Left = 10; statusLbl.Top = 14; statusLbl.Width = 86; statusLbl.Height = 22;
        statusLbl.TextAlign = ContentAlignment.MiddleCenter;
        statusLbl.Font = new Font("Consolas", 8.5f, FontStyle.Bold);
        card.Controls.Add(statusLbl);

        card.Controls.Add(new Label
        {
            Text = name, Left = 104, Top = 6, Width = 180, Height = 19,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), ForeColor = Color.FromArgb(236, 242, 255)
        });
        card.Controls.Add(new Label
        {
            Text = desc, Left = 104, Top = 26, Width = 310, Height = 18,
            Font = new Font("Segoe UI", 8.2f), ForeColor = Color.FromArgb(148, 166, 198)
        });

        var lk1 = new LinkLabel
        {
            Text = link1Text, Left = 420, Top = 7, Width = 210, Height = 18,
            LinkColor = Color.FromArgb(56, 226, 199), ActiveLinkColor = Color.FromArgb(155, 107, 255),
            VisitedLinkColor = Color.FromArgb(56, 226, 199), Font = new Font("Segoe UI", 8.3f)
        };
        lk1.LinkClicked += delegate { OpenUrl(url1); };
        card.Controls.Add(lk1);

        var lk2 = new LinkLabel
        {
            Text = link2Text, Left = 420, Top = 27, Width = 210, Height = 18,
            LinkColor = Color.FromArgb(155, 107, 255), ActiveLinkColor = Color.FromArgb(56, 226, 199),
            VisitedLinkColor = Color.FromArgb(155, 107, 255), Font = new Font("Segoe UI", 8.3f)
        };
        lk2.LinkClicked += delegate { OpenUrl(url2); };
        card.Controls.Add(lk2);

        var btnGuide = new Button
        {
            Text = "⬇ IA", Left = 652, Top = 10, Width = 80, Height = 30,
            FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(108, 56, 178), ForeColor = Color.White,
            Font = new Font("Segoe UI", 8.6f, FontStyle.Bold), Cursor = Cursors.Hand
        };
        btnGuide.FlatAppearance.BorderSize = 0;
        btnGuide.Click += delegate { RunInstallAiEnv(); };
        card.Controls.Add(btnGuide);
    }

    private void AddUltraStageRow(int y)
    {
        var card = new Panel
        {
            Left = 18, Top = y, Width = 742, Height = 44,
            BackColor = Color.FromArgb(17, 22, 36)
        };
        card.Paint += delegate(object s, PaintEventArgs pe)
        {
            using (var pen = new Pen(Color.FromArgb(56, 120, 140)))
                pe.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
        };
        Controls.Add(card);

        card.Controls.Add(new Label
        {
            Text = "Ecosistema UltraStage — Reproductor oficial de karaoke (Windows):",
            Left = 14, Top = 12, Width = 420, Height = 20,
            Font = new Font("Segoe UI", 9f, FontStyle.Bold), ForeColor = Color.FromArgb(200, 225, 250)
        });

        var lk = new LinkLabel
        {
            Text = "github.com/kbroxxx/UltraStage (Releases)",
            Left = 438, Top = 13, Width = 290, Height = 20,
            LinkColor = Color.FromArgb(56, 226, 199), ActiveLinkColor = Color.FromArgb(155, 107, 255),
            VisitedLinkColor = Color.FromArgb(56, 226, 199), Font = new Font("Segoe UI", 9f, FontStyle.Bold)
        };
        lk.LinkClicked += delegate { OpenUrl("https://github.com/kbroxxx/UltraStage/releases"); };
        card.Controls.Add(lk);
    }

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { }
    }

    private void SetBadge(Label lb, bool ok, string okText, string missText)
    {
        lb.Text = ok ? okText : missText;
        lb.BackColor = ok ? Color.FromArgb(24, 98, 66) : Color.FromArgb(132, 46, 46);
        lb.ForeColor = Color.White;
    }

    private void RefreshStatuses()
    {
        SetBadge(lbMpv, File.Exists(resolveTool("mpv.exe")), "✓ OK", "✗ Falta");
        SetBadge(lbFfmpeg, File.Exists(resolveTool("ffmpeg.exe")), "✓ OK", "✗ Falta");
        SetBadge(lbYtdlp, File.Exists(resolveTool("yt-dlp.exe")), "✓ OK", "✗ Falta");

        bool hasPy = resolvePipeline().Length > 0 && UltraStageSongCreatorForm.HasAiPythonReady(resolvePython());
        SetBadge(lbPython, hasPy, "✓ IA OK", "✗ Falta IA");
    }

    private void AppendLine(string msg)
    {
        if (IsDisposed) return;
        BeginInvoke((Action)delegate
        {
            logBox.AppendText("\r\n" + msg);
            logBox.SelectionStart = logBox.TextLength;
            logBox.ScrollToCaret();
        });
    }

    private void RunInstallAiEnv()
    {
        if (busy)
        {
            MessageBox.Show(this, "Ya hay una descarga o instalación en curso. Espera a que termine.", "Proceso activo", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var confirm = MessageBox.Show(this,
            "Esto creará un entorno virtual .venv e instalará PyTorch (con CUDA automático si tienes GPU NVIDIA), Demucs, WhisperX y librosa.\n\n"
            + "La descarga pesa ~3–5 GB y puede tardar varios minutos según tu conexión.\n\n¿Deseas iniciar la instalación ahora?",
            "Instalar entorno Python IA", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (confirm != DialogResult.Yes) return;

        busy = true;
        btnAll.Enabled = false;

        string parentDir = Path.GetFullPath(Path.Combine(baseDir, ".."));
        bool isRepoBuild = File.Exists(Path.Combine(parentDir, "pipeline", "pipeline_completo.py"));
        string envParent = isRepoBuild ? parentDir : baseDir;
        string venvDir = Path.Combine(envParent, ".venv");
        string safeVenv = venvDir.Replace("'", "''");
        string safeBase = baseDir.Replace("'", "''");
        string safePipe = resolvePipeline().Replace("'", "''");

        var ps = new StringBuilder();
        ps.AppendLine("$ErrorActionPreference = 'Continue'");
        ps.AppendLine("$ProgressPreference = 'SilentlyContinue'");
        ps.AppendLine("$venvDir = '" + safeVenv + "'");
        ps.AppendLine("$baseDir = '" + safeBase + "'");
        ps.AppendLine("$existingPipe = '" + safePipe + "'");
        ps.AppendLine("if ([string]::IsNullOrWhiteSpace($existingPipe) -or -not (Test-Path $existingPipe)) {");
        ps.AppendLine("  Write-Output 'Descargando pipeline_completo.py desde GitHub...'");
        ps.AppendLine("  Invoke-WebRequest -Uri 'https://raw.githubusercontent.com/kbroxxx/UltraStage_song_creator/main/pipeline/pipeline_completo.py' -OutFile (Join-Path $baseDir 'pipeline_completo.py') -UseBasicParsing");
        ps.AppendLine("  Write-Output 'OK: pipeline_completo.py descargado.'");
        ps.AppendLine("}");
        ps.AppendLine("# Buscar Python 3.12 / 3.11 / 3.10 (optimo para Demucs + WhisperX)");
        ps.AppendLine("$pyExe = $null");
        ps.AppendLine("$pyCands = @(");
        ps.AppendLine("  (Join-Path $env:LOCALAPPDATA 'Programs\\Python\\Python312\\python.exe'),");
        ps.AppendLine("  (Join-Path $env:LOCALAPPDATA 'Programs\\Python\\Python311\\python.exe'),");
        ps.AppendLine("  (Join-Path $env:LOCALAPPDATA 'Programs\\Python\\Python310\\python.exe'),");
        ps.AppendLine("  'C:\\Program Files\\Python312\\python.exe',");
        ps.AppendLine("  'C:\\Program Files\\Python311\\python.exe',");
        ps.AppendLine("  'C:\\Python312\\python.exe'");
        ps.AppendLine(")");
        ps.AppendLine("foreach ($c in $pyCands) { if (Test-Path $c) { $pyExe = $c; break } }");
        ps.AppendLine("if (-not $pyExe) { $cmd = Get-Command python -ErrorAction SilentlyContinue; if ($cmd) { $pyExe = $cmd.Source } }");
        ps.AppendLine("if (-not $pyExe) { Write-Output 'ERROR: No se encontro Python instalado. Descarga Python 3.12 desde el enlace de arriba.'; exit 1 }");
        ps.AppendLine("Write-Output ('Usando Python: ' + $pyExe)");
        ps.AppendLine("& $pyExe --version");
        ps.AppendLine("if (-not (Test-Path (Join-Path $venvDir 'Scripts\\python.exe'))) {");
        ps.AppendLine("  Write-Output ('Creando entorno virtual en ' + $venvDir + ' ...')");
        ps.AppendLine("  & $pyExe -m venv $venvDir");
        ps.AppendLine("  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }");
        ps.AppendLine("}");
        ps.AppendLine("$vPy = Join-Path $venvDir 'Scripts\\python.exe'");
        ps.AppendLine("Write-Output 'Actualizando pip...'");
        ps.AppendLine("& $vPy -m pip install --no-input --upgrade pip");
        ps.AppendLine("$hasNvidia = $false");
        ps.AppendLine("try { $nv = & nvidia-smi --query-gpu=name --format=csv,noheader 2>$null; if ($LASTEXITCODE -eq 0 -and $nv) { $hasNvidia = $true; Write-Output ('GPU NVIDIA detectada: ' + ($nv | Select-Object -First 1)) } } catch { }");
        ps.AppendLine("if ($hasNvidia) {");
        ps.AppendLine("  Write-Output 'Instalando PyTorch 2.8 + torchaudio con CUDA 12.6...'");
        ps.AppendLine("  & $vPy -m pip install --no-input 'torch==2.8.0+cu126' 'torchaudio==2.8.0+cu126' --index-url https://download.pytorch.org/whl/cu126");
        ps.AppendLine("  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }");
        ps.AppendLine("  Write-Output 'Instalando Demucs, WhisperX y librosa...'");
        ps.AppendLine("  & $vPy -m pip install --no-input 'transformers<5' demucs whisperx librosa numpy scipy soundfile --extra-index-url https://download.pytorch.org/whl/cu126");
        ps.AppendLine("  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }");
        ps.AppendLine("} else {");
        ps.AppendLine("  Write-Output 'Sin GPU NVIDIA detectada: instalando PyTorch CPU + Demucs + WhisperX + librosa...'");
        ps.AppendLine("  & $vPy -m pip install --no-input 'transformers<5' torch torchaudio demucs whisperx librosa numpy scipy soundfile");
        ps.AppendLine("  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }");
        ps.AppendLine("}");
        ps.AppendLine("Write-Output 'OK: Entorno IA instalado correctamente.'");

        string tempPs = Path.Combine(Path.GetTempPath(), "ussc_ai_" + Guid.NewGuid().ToString("N") + ".ps1");
        File.WriteAllText(tempPs, ps.ToString(), new UTF8Encoding(false));
        AppendLine("--- Iniciando instalacion de entorno Python IA (.venv) ---");

        System.Threading.ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                using (var p = new Process())
                {
                    p.StartInfo.FileName = "powershell.exe";
                    p.StartInfo.Arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + tempPs + "\"";
                    p.StartInfo.UseShellExecute = false;
                    p.StartInfo.CreateNoWindow = true;
                    p.StartInfo.RedirectStandardOutput = true;
                    p.StartInfo.RedirectStandardError = true;
                    p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) AppendLine(e.Data); };
                    p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) AppendLine(e.Data); };
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    p.WaitForExit();
                    AppendLine(p.ExitCode == 0 ? "✓ Entorno IA listo. Ya puedes ejecutar PIPELINE COMPLETO IA." : "⚠ La instalación terminó con código " + p.ExitCode + ". Revisa el log de arriba.");
                }
            }
            catch (Exception ex)
            {
                AppendLine("ERROR: " + ex.Message);
            }
            finally
            {
                try { if (File.Exists(tempPs)) File.Delete(tempPs); } catch { }
                if (!IsDisposed)
                {
                    BeginInvoke((Action)delegate
                    {
                        busy = false;
                        btnAll.Enabled = true;
                        RefreshStatuses();
                    });
                }
            }
        });
    }

    private void RunDownload(string target)
    {
        if (busy)
        {
            MessageBox.Show(this, "Ya hay una descarga en curso. Espera a que termine.", "Descarga activa", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        busy = true;
        btnAll.Enabled = false;
        Directory.CreateDirectory(toolsDir);
        string safeTools = toolsDir.Replace("'", "''");

        var ps = new StringBuilder();
        ps.AppendLine("$ErrorActionPreference = 'Stop'");
        ps.AppendLine("$ProgressPreference = 'SilentlyContinue'");
        ps.AppendLine("$tools = '" + safeTools + "'");
        ps.AppendLine("New-Item -ItemType Directory -Force -Path $tools | Out-Null");

        if (target == "ytdlp" || target == "all")
        {
            ps.AppendLine("Write-Output 'Descargando yt-dlp.exe desde GitHub...'");
            ps.AppendLine("Invoke-WebRequest -Uri 'https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe' -OutFile (Join-Path $tools 'yt-dlp.exe') -UseBasicParsing");
            ps.AppendLine("Write-Output 'OK: yt-dlp.exe instalado.'");
        }
        if (target == "ffmpeg" || target == "all")
        {
            ps.AppendLine("Write-Output 'Descargando FFmpeg Essentials (~85 MB) desde gyan.dev...'");
            ps.AppendLine("$z = Join-Path $env:TEMP 'ussc_ff.zip'; $d = Join-Path $env:TEMP 'ussc_ff_d'");
            ps.AppendLine("if (Test-Path $d) { Remove-Item $d -Recurse -Force }");
            ps.AppendLine("Invoke-WebRequest -Uri 'https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip' -OutFile $z -UseBasicParsing");
            ps.AppendLine("Write-Output 'Extrayendo ffmpeg.exe...'");
            ps.AppendLine("Expand-Archive -Path $z -DestinationPath $d -Force");
            ps.AppendLine("$f = Get-ChildItem -Path $d -Filter 'ffmpeg.exe' -Recurse | Select-Object -First 1");
            ps.AppendLine("if ($f) { Copy-Item $f.FullName (Join-Path $tools 'ffmpeg.exe') -Force }");
            ps.AppendLine("$fp = Get-ChildItem -Path $d -Filter 'ffprobe.exe' -Recurse | Select-Object -First 1");
            ps.AppendLine("if ($fp) { Copy-Item $fp.FullName (Join-Path $tools 'ffprobe.exe') -Force }");
            ps.AppendLine("Remove-Item $z,$d -Recurse -Force -ErrorAction SilentlyContinue");
            ps.AppendLine("Write-Output 'OK: ffmpeg.exe instalado.'");
        }
        if (target == "mpv" || target == "all")
        {
            ps.AppendLine("Write-Output 'Consultando ultima release de mpv (shinchiro/mpv-winbuild-cmake)...'");
            ps.AppendLine("$rel = Invoke-RestMethod -Uri 'https://api.github.com/repos/shinchiro/mpv-winbuild-cmake/releases/latest' -Headers @{'User-Agent'='UltraStageSongCreator'}");
            ps.AppendLine("$asset = $rel.assets | Where-Object { $_.name -match '^mpv-x86_64-[0-9].*\\.7z$' -and $_.name -notmatch 'v3|dev|debug' } | Select-Object -First 1");
            ps.AppendLine("if (-not $asset) { $asset = $rel.assets | Where-Object { $_.name -match 'mpv-x86_64.*\\.7z$' } | Select-Object -First 1 }");
            ps.AppendLine("if (-not $asset) { throw 'No se encontro paquete mpv-x86_64 en GitHub Releases.' }");
            ps.AppendLine("Write-Output ('Descargando ' + $asset.name + ' (~35 MB)...')");
            ps.AppendLine("$a7 = Join-Path $env:TEMP 'ussc_mpv.7z'; $md = Join-Path $env:TEMP 'ussc_mpv_d'");
            ps.AppendLine("if (Test-Path $md) { Remove-Item $md -Recurse -Force }; New-Item -ItemType Directory -Force -Path $md | Out-Null");
            ps.AppendLine("Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $a7 -UseBasicParsing");
            ps.AppendLine("Write-Output 'Extrayendo mpv.exe con tar...'");
            ps.AppendLine("& tar -xf $a7 -C $md");
            ps.AppendLine("$me = Get-ChildItem -Path $md -Filter 'mpv.exe' -Recurse | Select-Object -First 1");
            ps.AppendLine("if (-not $me) { throw 'No se pudo extraer mpv.exe (usa el link oficial y copialo en tools\\).' }");
            ps.AppendLine("Copy-Item $me.FullName (Join-Path $tools 'mpv.exe') -Force");
            ps.AppendLine("Remove-Item $a7,$md -Recurse -Force -ErrorAction SilentlyContinue");
            ps.AppendLine("Write-Output 'OK: mpv.exe instalado.'");
        }

        string tempPs = Path.Combine(Path.GetTempPath(), "ussc_dl_" + Guid.NewGuid().ToString("N") + ".ps1");
        File.WriteAllText(tempPs, ps.ToString(), new UTF8Encoding(false));
        AppendLine("--- Iniciando descarga (" + target + ") ---");

        System.Threading.ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                using (var p = new Process())
                {
                    p.StartInfo.FileName = "powershell.exe";
                    p.StartInfo.Arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + tempPs + "\"";
                    p.StartInfo.UseShellExecute = false;
                    p.StartInfo.CreateNoWindow = true;
                    p.StartInfo.RedirectStandardOutput = true;
                    p.StartInfo.RedirectStandardError = true;
                    p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) AppendLine(e.Data); };
                    p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) AppendLine("ERROR: " + e.Data); };
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    p.WaitForExit();
                    AppendLine(p.ExitCode == 0 ? "✓ Descarga finalizada correctamente." : "⚠ Terminó con código " + p.ExitCode + ". También puedes usar los links oficiales de arriba.");
                }
            }
            catch (Exception ex)
            {
                AppendLine("ERROR: " + ex.Message);
            }
            finally
            {
                try { if (File.Exists(tempPs)) File.Delete(tempPs); } catch { }
                if (!IsDisposed)
                {
                    BeginInvoke((Action)delegate
                    {
                        busy = false;
                        btnAll.Enabled = true;
                        RefreshStatuses();
                    });
                }
            }
        });
    }
}

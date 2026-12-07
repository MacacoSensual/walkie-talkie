using System.Runtime.InteropServices;
using NAudio.Wave;

namespace WalkieTalkie;

/// <summary>Definições: name, keys, microphone (with live level meter), speakers, volume, options.</summary>
sealed class SettingsForm : Form
{
    sealed record Device(int Id, string Name) { public override string ToString() => Name; }

    readonly Config draft;
    readonly Action<int, float> testSound;
    readonly Action checkUpdates;

    readonly TextBox nameBox = new() { Width = 260 };
    readonly KeyButton talkKey = new(allowNone: false);
    readonly KeyButton buzzKey = new(allowNone: true);
    readonly ComboBox micBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
    readonly ComboBox spkBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
    readonly TrackBar gainBar = new() { Minimum = 50, Maximum = 300, TickFrequency = 50, Width = 220, SmallChange = 10, LargeChange = 25 };
    readonly TrackBar volBar = new() { Minimum = 0, Maximum = 200, TickFrequency = 25, Width = 220, SmallChange = 5, LargeChange = 25 };
    readonly Label gainLbl = new() { AutoSize = true }, volLbl = new() { AutoSize = true };
    readonly ProgressBar meter = new() { Width = 300, Height = 14, Maximum = 100 };
    readonly CheckBox beeps = new() { Text = "Bipes ao começar e acabar de falar", AutoSize = true };
    readonly CheckBox mute = new() { Text = "Silenciar mensagens recebidas", AutoSize = true };
    readonly CheckBox autostart = new() { Text = "Iniciar com o Windows", AutoSize = true };
    readonly CheckBox autoUpdate = new() { Text = "Atualizar automaticamente", AutoSize = true };

    WaveInEvent? monitor;
    volatile float peak;
    readonly System.Windows.Forms.Timer meterTimer = new() { Interval = 50 };

    public Config Result => draft;
    public bool AutostartChecked => autostart.Checked;

    public SettingsForm(Config current, Action<int, float> testSound, Action checkUpdates)
    {
        draft = current.Clone();
        this.testSound = testSound;
        this.checkUpdates = checkUpdates;

        Text = "Walkie-Talkie — Definições";
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Font;
        Font = new Font("Segoe UI", 9.5f);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(14);
        TopMost = true;

        var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        void Row(string label, Control c)
        {
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 12, 3) });
            c.Margin = new Padding(3, 4, 3, 4);
            grid.Controls.Add(c);
        }
        Control Flow(params Control[] cs)
        {
            var f = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            foreach (var c in cs) { c.Anchor = AnchorStyles.Left; f.Controls.Add(c); }
            return f;
        }
        void Section(string title)
        {
            var l = new Label { Text = title, AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 14, 3, 2) };
            grid.Controls.Add(l);
            grid.SetColumnSpan(l, 2);
        }

        // ── Geral
        Section("Geral");
        nameBox.Text = draft.Name;
        Row("O teu nome:", nameBox);
        talkKey.Key = draft.HotkeyKey;
        Row("Tecla para falar:", Flow(talkKey, Hint("mantém carregada")));
        buzzKey.Key = draft.BuzzKey;
        Row("Tecla para chamar:", Flow(buzzKey, Hint("toca a campainha nos outros PCs")));

        // ── Microfone
        Section("Microfone");
        micBox.Items.Add(new Device(-1, "Predefinido do Windows"));
        for (int i = 0; i < WaveInEvent.DeviceCount; i++)
            micBox.Items.Add(new Device(i, SafeName(() => WaveInEvent.GetCapabilities(i).ProductName, i)));
        Select(micBox, draft.MicDevice);
        Row("Dispositivo:", micBox);
        Row("Nível:", Flow(meter, Hint("fala para testar")));
        gainBar.Value = Math.Clamp((int)Math.Round(draft.MicGain * 100), gainBar.Minimum, gainBar.Maximum);
        Row("Ganho:", Flow(gainBar, gainLbl));

        // ── Som
        Section("Som");
        spkBox.Items.Add(new Device(-1, "Predefinido do Windows"));
        for (int i = 0; i < waveOutGetNumDevs(); i++)
            spkBox.Items.Add(new Device(i, SafeName(() => OutputName(i), i)));
        Select(spkBox, draft.SpeakerDevice);
        Row("Colunas / auscultadores:", spkBox);
        volBar.Value = Math.Clamp((int)Math.Round(draft.Volume * 100), volBar.Minimum, volBar.Maximum);
        var testBtn = new Button { Text = "Testar som", AutoSize = true };
        testBtn.Click += (_, _) => testSound(((Device)spkBox.SelectedItem!).Id, volBar.Value / 100f);
        Row("Volume:", Flow(volBar, volLbl, testBtn));

        // ── Opções
        Section("Opções");
        beeps.Checked = draft.Beeps;
        mute.Checked = draft.MuteIncoming;
        autostart.Checked = Autostart.IsEnabled;
        autoUpdate.Checked = draft.AutoUpdate;
        var opts = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Margin = new Padding(3, 2, 3, 2) };
        opts.Controls.AddRange(new Control[] { beeps, mute, autostart, autoUpdate });
        grid.Controls.Add(opts);
        grid.SetColumnSpan(opts, 2);

        // ── Versão + botões
        var checkBtn = new Button { Text = "Procurar atualizações", AutoSize = true };
        checkBtn.Click += (_, _) => checkUpdates();
        var ver = new Label { Text = $"Versão {Updater.Current}", AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(3, 8, 8, 3) };
        var save = new Button { Text = "Guardar", AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancelar", AutoSize = true, DialogResult = DialogResult.Cancel };
        save.Click += OnSave;
        AcceptButton = null; // Enter must not close the window while choosing a key
        CancelButton = cancel;

        var bottom = new TableLayoutPanel { ColumnCount = 4, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 16, 0, 0) };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.Controls.Add(Flow(ver, checkBtn), 0, 0);
        bottom.Controls.Add(new Panel { Size = new Size(10, 1) }, 1, 0);
        bottom.Controls.Add(save, 2, 0);
        bottom.Controls.Add(cancel, 3, 0);
        grid.Controls.Add(bottom);
        grid.SetColumnSpan(bottom, 2);

        Controls.Add(grid);

        gainBar.ValueChanged += (_, _) => UpdateLabels();
        volBar.ValueChanged += (_, _) => UpdateLabels();
        micBox.SelectedIndexChanged += (_, _) => StartMonitor();
        UpdateLabels();

        meterTimer.Tick += (_, _) =>
        {
            float level = Math.Min(1f, peak * gainBar.Value / 100f);
            peak *= 0.6f;
            meter.Value = (int)(Math.Sqrt(level) * 100); // sqrt so quiet speech still moves the bar
        };
        Shown += (_, _) => { StartMonitor(); meterTimer.Start(); TopMost = false; Activate(); };
        FormClosed += (_, _) => { meterTimer.Stop(); StopMonitor(); };
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WAVEOUTCAPSW
    {
        public ushort wMid, wPid;
        public uint vDriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname;
        public uint dwFormats;
        public ushort wChannels, wReserved1;
        public uint dwSupport;
    }
    [DllImport("winmm.dll")] static extern int waveOutGetNumDevs();
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern int waveOutGetDevCapsW(IntPtr id, out WAVEOUTCAPSW caps, int size);

    static string OutputName(int i) =>
        waveOutGetDevCapsW(i, out var c, Marshal.SizeOf<WAVEOUTCAPSW>()) == 0 ? c.szPname : $"Dispositivo {i}";

    static Label Hint(string text) => new() { Text = text, AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(6, 6, 3, 3) };

    static string SafeName(Func<string> f, int i)
    {
        try { return f(); } catch { return $"Dispositivo {i}"; }
    }

    static void Select(ComboBox box, int id)
    {
        box.SelectedIndex = 0;
        for (int i = 0; i < box.Items.Count; i++)
            if (((Device)box.Items[i]!).Id == id) { box.SelectedIndex = i; break; }
    }

    void UpdateLabels()
    {
        gainLbl.Text = $"{gainBar.Value}%";
        volLbl.Text = $"{volBar.Value}%";
    }

    void StartMonitor()
    {
        StopMonitor();
        try
        {
            var w = new WaveInEvent { DeviceNumber = ((Device)micBox.SelectedItem!).Id, WaveFormat = AudioFormat.Pcm, BufferMilliseconds = 50 };
            w.DataAvailable += (_, e) =>
            {
                float max = 0;
                for (int i = 0; i + 1 < e.BytesRecorded; i += 2)
                    max = Math.Max(max, Math.Abs(BitConverter.ToInt16(e.Buffer, i) / 32768f));
                if (max > peak) peak = max;
            };
            w.RecordingStopped += (s, _) => ((IDisposable)s!).Dispose();
            w.StartRecording();
            monitor = w;
        }
        catch { meter.Value = 0; }
    }

    void StopMonitor()
    {
        var w = monitor;
        monitor = null;
        try { w?.StopRecording(); } catch { }
    }

    void OnSave(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(nameBox.Text))
        {
            Fail("Escreve um nome.");
            return;
        }
        if (buzzKey.Key != Keys.None && buzzKey.Key == talkKey.Key)
        {
            Fail("A tecla para chamar tem de ser diferente da tecla para falar.");
            return;
        }
        draft.Name = nameBox.Text.Trim();
        draft.Hotkey = talkKey.Key.ToString();
        draft.BuzzHotkey = buzzKey.Key == Keys.None ? "None" : buzzKey.Key.ToString();
        draft.MicDevice = ((Device)micBox.SelectedItem!).Id;
        draft.SpeakerDevice = ((Device)spkBox.SelectedItem!).Id;
        draft.MicGain = gainBar.Value / 100f;
        draft.Volume = volBar.Value / 100f;
        draft.Beeps = beeps.Checked;
        draft.MuteIncoming = mute.Checked;
        draft.AutoUpdate = autoUpdate.Checked;
    }

    void Fail(string msg)
    {
        MessageBox.Show(this, msg, "Definições", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        DialogResult = DialogResult.None;
    }

    /// <summary>Button that shows a key and, when clicked, captures the next key pressed.</summary>
    sealed class KeyButton : Button
    {
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);

        readonly bool allowNone;
        bool capturing;
        Keys key;

        public KeyButton(bool allowNone)
        {
            this.allowNone = allowNone;
            AutoSize = true;
            MinimumSize = new Size(140, 0);
            Click += (_, _) => { capturing = true; Text = "Carrega numa tecla…"; };
            LostFocus += (_, _) => { if (capturing) { capturing = false; Refresh(); } };
        }

        public Keys Key
        {
            get => key;
            set { key = value; capturing = false; Refresh(); }
        }

        public override void Refresh()
        {
            if (!capturing) Text = key == Keys.None ? "(nenhuma)" : Describe(key);
            base.Refresh();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (!capturing) return base.ProcessCmdKey(ref msg, keyData);
            var k = keyData & Keys.KeyCode;
            if (k == Keys.Escape) { capturing = false; Refresh(); return true; }
            if (allowNone && (k == Keys.Delete || k == Keys.Back)) { Key = Keys.None; return true; }
            // WinForms reports Ctrl/Shift/Alt without left/right; the keyboard hook needs the exact one.
            k = k switch
            {
                Keys.ControlKey => GetAsyncKeyState((int)Keys.RControlKey) < 0 ? Keys.RControlKey : Keys.LControlKey,
                Keys.ShiftKey => GetAsyncKeyState((int)Keys.RShiftKey) < 0 ? Keys.RShiftKey : Keys.LShiftKey,
                Keys.Menu => GetAsyncKeyState((int)Keys.RMenu) < 0 ? Keys.RMenu : Keys.LMenu,
                _ => k,
            };
            Key = k;
            return true;
        }

        static string Describe(Keys k) => k switch
        {
            Keys.RControlKey => "Ctrl direito",
            Keys.LControlKey => "Ctrl esquerdo",
            Keys.RShiftKey => "Shift direito",
            Keys.LShiftKey => "Shift esquerdo",
            Keys.RMenu => "Alt Gr",
            Keys.LMenu => "Alt",
            Keys.Scroll => "Scroll Lock",
            Keys.Pause => "Pause",
            Keys.Space => "Espaço",
            Keys.Capital => "Caps Lock",
            _ => k.ToString(),
        };

        public static string Label(Keys k) => k == Keys.None ? "(nenhuma)" : Describe(k);
    }

    public static string KeyName(Keys k) => KeyButton.Label(k);
}

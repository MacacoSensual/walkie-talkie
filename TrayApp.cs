using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Net;
using System.Net.Sockets;

namespace WalkieTalkie;

sealed class TrayApp : ApplicationContext
{
    sealed class Peer
    {
        public string Name = "";
        public IPAddress? Ip;
        public DateTime LastSeen;
        public DateTime LastAudio = DateTime.MinValue;
        public bool WasTalking;
    }

    static readonly Color Blue = Color.FromArgb(52, 120, 200);
    static readonly Color Red = Color.FromArgb(220, 53, 69);
    static readonly Color Green = Color.FromArgb(40, 167, 69);
    static readonly Color Grey = Color.FromArgb(120, 120, 120);
    static readonly Color Orange = Color.FromArgb(245, 140, 20);

    static readonly (double, int)[] ToneStart = { (1100, 45), (0, 15), (1500, 55) };
    static readonly (double, int)[] ToneRoger = { (1500, 60), (0, 20), (1000, 90) };
    static readonly (double, int)[] ToneBuzz =
        { (880, 90), (660, 90), (880, 90), (660, 90), (0, 120), (880, 90), (660, 90), (880, 90), (660, 90) };
    static readonly (double, int)[] ToneBuzzSent = { (990, 60), (0, 30), (990, 60) };
    static readonly (double, int)[] ToneTest = { (660, 150), (880, 150), (1320, 250) };

    Config cfg;
    readonly Network? net;
    readonly Player player;
    readonly Recorder recorder = new();
    readonly PushToTalkHook? hook;
    readonly Overlay overlay = new();
    readonly NotifyIcon tray;
    readonly System.Windows.Forms.Timer uiTimer = new() { Interval = 100 };
    readonly System.Windows.Forms.Timer helloTimer = new() { Interval = 3000 };
    readonly Dictionary<Guid, Peer> peers = new();
    readonly Icon iconIdle, iconTalk, iconRx, iconOff;

    readonly System.Windows.Forms.Timer updateTimer = new() { Interval = 6 * 60 * 60 * 1000 };

    ToolStripMenuItem headerItem = null!, onlineItem = null!, muteItem = null!, beepsItem = null!, autostartItem = null!;

    bool talking;
    DateTime talkStart;

    // Buzz
    DateTime lastBuzzSent = DateTime.MinValue;
    string? incomingBuzz;                    // set by the network thread, read by the UI thread
    readonly Dictionary<Guid, DateTime> lastBuzzFrom = new();
    string? notice;                          // short message in the overlay (orange)
    DateTime noticeUntil = DateTime.MinValue;

    // Updates
    SettingsForm? settings;
    string? pendingUpdate;
    Version? pendingVersion;
    bool updateBusy;
    DateTime lastVoiceActivity = DateTime.MinValue;

    public TrayApp(bool justUpdated)
    {
        (cfg, var cfgError) = Config.Load();
        _ = overlay.Handle; // create the window so BeginInvoke works

        iconIdle = MakeIcon(Blue);
        iconTalk = MakeIcon(Red);
        iconRx = MakeIcon(Green);
        iconOff = MakeIcon(Grey);

        tray = new NotifyIcon { Icon = iconIdle, Visible = true, Text = "Walkie-Talkie" };
        tray.ContextMenuStrip = BuildMenu();

        player = new Player(cfg.SpeakerDevice, cfg.Volume);
        recorder.Gain = cfg.MicGain;

        try
        {
            net = new Network(cfg.Port, cfg.Name);
            net.PacketReceived += OnPacket;
            recorder.Frame += f => net.Send(Network.TypeAudio, f);
        }
        catch (SocketException ex)
        {
            tray.Icon = iconOff;
            Balloon("Sem rede", $"Não foi possível abrir a porta UDP {cfg.Port}: {ex.Message}", ToolTipIcon.Error);
        }

        try
        {
            hook = new PushToTalkHook(cfg.HotkeyKey, cfg.BuzzKey);
            hook.TalkPressed += () => overlay.BeginInvoke(StartTalk);
            hook.TalkReleased += () => overlay.BeginInvoke(StopTalk);
            hook.BuzzPressed += () => overlay.BeginInvoke(SendBuzz);
        }
        catch (Exception ex)
        {
            Balloon("Tecla de falar", "Não foi possível registar a tecla: " + ex.Message, ToolTipIcon.Error);
        }

        uiTimer.Tick += (_, _) => UiTick();
        uiTimer.Start();
        helloTimer.Tick += (_, _) => net?.Send(Network.TypeHello);
        helloTimer.Start();
        net?.Send(Network.TypeHello);

        tray.DoubleClick += (_, _) => OpenSettings();

        Updater.CleanupLater();
        updateTimer.Tick += (_, _) => { if (cfg.AutoUpdate) _ = CheckForUpdates(manual: false); };
        updateTimer.Start();
        Task.Delay(TimeSpan.FromSeconds(30)).ContinueWith(_ =>
            overlay.BeginInvoke(() => { if (cfg.AutoUpdate) _ = CheckForUpdates(manual: false); }));

        if (justUpdated)
            Balloon("Walkie-Talkie atualizado", $"Agora tens a versão {Updater.Current}.");

        if (!cfg.FirstRunDone)
        {
            Autostart.Set(true);
            cfg.FirstRunDone = true;
            cfg.Save();
            Balloon("Walkie-Talkie está ligado",
                $"Mantém {SettingsForm.KeyName(cfg.HotkeyKey)} carregado para falar. Duplo clique no ícone para as definições.");
        }
        else Autostart.RepairPath();

        autostartItem.Checked = Autostart.IsEnabled;

        if (cfgError != null)
            Balloon("Erro nas definições", "config.json inválido, a usar valores por defeito: " + cfgError, ToolTipIcon.Warning);
    }

    // ───────────── Menu ─────────────

    ContextMenuStrip BuildMenu()
    {
        var m = new ContextMenuStrip();
        headerItem = new ToolStripMenuItem { Enabled = false };
        onlineItem = new ToolStripMenuItem("Ligados");
        muteItem = new ToolStripMenuItem("Silenciar mensagens recebidas") { CheckOnClick = true, Checked = cfg.MuteIncoming };
        beepsItem = new ToolStripMenuItem("Bipes de início/fim") { CheckOnClick = true, Checked = cfg.Beeps };
        autostartItem = new ToolStripMenuItem("Iniciar com o Windows") { CheckOnClick = true };

        muteItem.CheckedChanged += (_, _) => { cfg.MuteIncoming = muteItem.Checked; cfg.Save(); };
        beepsItem.CheckedChanged += (_, _) => { cfg.Beeps = beepsItem.Checked; cfg.Save(); };
        autostartItem.Click += (_, _) => Autostart.Set(autostartItem.Checked);

        m.Items.Add(headerItem);
        m.Items.Add(onlineItem);
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Chamar (campainha)", null, (_, _) => SendBuzz());
        m.Items.Add(muteItem);
        m.Items.Add(beepsItem);
        m.Items.Add(autostartItem);
        m.Items.Add(new ToolStripSeparator());
        var settingsItem = new ToolStripMenuItem("Definições…", null, (_, _) => OpenSettings()) { Font = new Font(m.Font, FontStyle.Bold) };
        m.Items.Add(settingsItem);
        m.Items.Add("Procurar atualizações", null, (_, _) => _ = CheckForUpdates(manual: true));
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Sair", null, (_, _) => Quit());

        m.Opening += (_, _) => RefreshMenu();
        RefreshMenu();
        return m;
    }

    void RefreshMenu()
    {
        headerItem.Text = $"{cfg.Name} — mantém {SettingsForm.KeyName(cfg.HotkeyKey)} para falar · v{Updater.Current}";
        autostartItem.Checked = Autostart.IsEnabled;

        onlineItem.DropDownItems.Clear();
        List<Peer> list;
        lock (peers) list = peers.Values.OrderBy(p => p.Name).ToList();
        onlineItem.Text = $"Ligados ({list.Count})";
        if (list.Count == 0)
            onlineItem.DropDownItems.Add(new ToolStripMenuItem("Nenhum outro computador encontrado") { Enabled = false });
        foreach (var p in list)
            onlineItem.DropDownItems.Add(new ToolStripMenuItem($"{p.Name}   ({p.Ip})") { Enabled = false });
    }

    void OpenSettings()
    {
        if (settings != null) { settings.Activate(); return; }
        if (talking) StopTalk();
        if (hook != null) hook.Suspended = true; // let the keys reach the window while choosing them

        settings = new SettingsForm(cfg,
            testSound: (dev, vol) => { player.Configure(dev, vol); player.PlayTone(ToneTest); },
            checkUpdates: () => _ = CheckForUpdates(manual: true));
        settings.FormClosed += (_, _) =>
        {
            var f = settings!;
            settings = null;
            if (hook != null) hook.Suspended = false;
            if (f.DialogResult == DialogResult.OK)
            {
                ApplyConfig(f.Result);
                Autostart.Set(f.AutostartChecked);
            }
            else player.Configure(cfg.SpeakerDevice, cfg.Volume); // undo "Testar som" changes
        };
        settings.Show();
    }

    void ApplyConfig(Config c)
    {
        cfg = c;
        cfg.Save();
        if (net != null) net.Name = cfg.Name;
        if (hook != null) { hook.TalkKey = cfg.HotkeyKey; hook.BuzzKey = cfg.BuzzKey; }
        recorder.Gain = cfg.MicGain;
        player.Configure(cfg.SpeakerDevice, cfg.Volume);
        muteItem.Checked = cfg.MuteIncoming;
        beepsItem.Checked = cfg.Beeps;
        RefreshMenu();
        net?.Send(Network.TypeHello); // others see the new name straight away
    }

    // ───────────── Buzz ─────────────

    void SendBuzz()
    {
        if (net == null) return;
        var now = DateTime.UtcNow;
        if (now - lastBuzzSent < TimeSpan.FromSeconds(3)) return; // no spamming
        lastBuzzSent = now;
        net.Send(Network.TypeBuzz);
        Task.Delay(40).ContinueWith(_ => net.Send(Network.TypeBuzz)); // second copy in case one is lost
        if (cfg.Beeps) player.PlayTone(ToneBuzzSent);
        ShowNotice("Chamada enviada", 1.5);
    }

    void ShowNotice(string text, double seconds)
    {
        notice = text;
        noticeUntil = DateTime.UtcNow.AddSeconds(seconds);
        UiTick();
    }

    // ───────────── Updates ─────────────

    async Task CheckForUpdates(bool manual)
    {
        if (updateBusy) return;
        if (pendingUpdate != null)
        {
            if (manual) Balloon("Atualização", $"A versão {pendingVersion} já foi transferida e instala-se assim que ninguém estiver a falar.");
            return;
        }
        if (string.IsNullOrWhiteSpace(cfg.UpdateRepo)) return;

        updateBusy = true;
        try
        {
            var release = await Updater.CheckAsync(cfg.UpdateRepo.Trim());
            if (release == null)
            {
                if (manual) Balloon("Atualizações", $"Já tens a versão mais recente ({Updater.Current}).");
                return;
            }
            if (manual) Balloon("Atualização", $"A transferir a versão {release.Version}…");
            var path = await Updater.DownloadAsync(release);
            pendingUpdate = path;
            pendingVersion = release.Version;
            // Applied by UiTick when nobody is talking.
        }
        catch (Exception ex)
        {
            if (manual) Balloon("Atualizações", "Não foi possível verificar: " + ex.Message, ToolTipIcon.Warning);
        }
        finally
        {
            updateBusy = false;
        }
    }

    void ApplyPendingUpdate()
    {
        var path = pendingUpdate!;
        pendingUpdate = null;
        try
        {
            Updater.ApplyAndRestart(path);
            Quit();
        }
        catch (Exception ex)
        {
            Balloon("Atualização falhou", ex.Message, ToolTipIcon.Warning);
        }
    }

    // ───────────── Talking ─────────────

    void StartTalk()
    {
        if (talking || net == null) return;
        if (!recorder.Start(cfg.MicDevice))
        {
            Balloon("Microfone", "Não foi possível abrir o microfone. Verifica se está ligado e se o Windows permite o acesso ao microfone.", ToolTipIcon.Warning);
            return;
        }
        talking = true;
        talkStart = DateTime.UtcNow;
        if (cfg.Beeps) player.PlayTone(ToneStart);
        UiTick();
    }

    void StopTalk()
    {
        if (!talking) return;
        talking = false;
        recorder.Stop();
        var n = net;
        // Let the last audio frames go out first, then tell everyone we're done.
        Task.Delay(80).ContinueWith(_ => { n?.Send(Network.TypeEnd); n?.Send(Network.TypeEnd); });
        UiTick();
    }

    // ───────────── Incoming (network thread) ─────────────

    void OnPacket(Packet p)
    {
        var now = DateTime.UtcNow;
        bool isNew;
        lock (peers)
        {
            isNew = !peers.TryGetValue(p.Sender, out var peer);
            if (peer == null) peers[p.Sender] = peer = new Peer();
            peer.Name = p.Name;
            peer.Ip = p.From;
            peer.LastSeen = now;
            if (p.Type == Network.TypeAudio) peer.LastAudio = now;
            else if (p.Type == Network.TypeEnd) peer.LastAudio = DateTime.MinValue;
        }

        if (p.Type == Network.TypeAudio && !cfg.MuteIncoming)
            player.AddAudio(p.Sender, p.Payload.Span);

        if (p.Type == Network.TypeBuzz)
        {
            lock (lastBuzzFrom)
            {
                if (lastBuzzFrom.TryGetValue(p.Sender, out var t) && now - t < TimeSpan.FromSeconds(3)) return;
                lastBuzzFrom[p.Sender] = now;
            }
            incomingBuzz = p.Name;
        }

        // Say hello back straight away so new computers appear in each other's list quickly.
        if (isNew && p.Type == Network.TypeHello) net?.Send(Network.TypeHello);
    }

    // ───────────── UI refresh (UI thread, every 100 ms) ─────────────

    Icon? currentIcon;

    void UiTick()
    {
        var now = DateTime.UtcNow;
        var talkers = new List<string>();
        bool someoneFinished = false;
        int online;

        lock (peers)
        {
            foreach (var (id, p) in peers.ToArray())
            {
                bool active = now - p.LastAudio < TimeSpan.FromMilliseconds(500);
                if (active) talkers.Add(p.Name);
                if (p.WasTalking && !active) someoneFinished = true;
                p.WasTalking = active;
                if (now - p.LastSeen > TimeSpan.FromSeconds(12)) peers.Remove(id);
            }
            online = peers.Count;
        }

        if (someoneFinished && cfg.Beeps && !cfg.MuteIncoming) player.PlayTone(ToneRoger);

        var buzzName = Interlocked.Exchange(ref incomingBuzz, null);
        if (buzzName != null)
        {
            if (!cfg.MuteIncoming) player.PlayTone(ToneBuzz);
            notice = $"{buzzName} está a chamar-te!";
            noticeUntil = now.AddSeconds(5);
        }

        if (talking || talkers.Count > 0) lastVoiceActivity = now;
        if (pendingUpdate != null && settings == null && now - lastVoiceActivity > TimeSpan.FromSeconds(10)
            && now > noticeUntil)
        {
            ApplyPendingUpdate();
            return;
        }

        // Safety net: a stuck key never transmits for more than 2 minutes.
        if (talking && now - talkStart > TimeSpan.FromMinutes(2)) StopTalk();

        Icon icon;
        if (net == null)
        {
            icon = iconOff;
            overlay.HideMessage();
        }
        else if (talking)
        {
            icon = iconTalk;
            overlay.ShowMessage(online == 0 ? "A transmitir… (ninguém ligado)" : "A transmitir…", Red);
        }
        else if (talkers.Count > 0 && !cfg.MuteIncoming)
        {
            icon = iconRx;
            overlay.ShowMessage(string.Join(", ", talkers), Green);
        }
        else if (notice != null && now < noticeUntil)
        {
            icon = iconIdle;
            overlay.ShowMessage(notice, Orange);
        }
        else
        {
            icon = iconIdle;
            overlay.HideMessage();
        }

        if (!ReferenceEquals(icon, currentIcon)) { tray.Icon = icon; currentIcon = icon; }

        var tip = $"Walkie-Talkie · {online} ligado{(online == 1 ? "" : "s")} · {SettingsForm.KeyName(cfg.HotkeyKey)} para falar";
        if (tray.Text != tip) tray.Text = tip.Length > 127 ? tip[..127] : tip;

        player.Tick();
    }

    // ───────────── Helpers ─────────────

    void Balloon(string title, string text, ToolTipIcon icon = ToolTipIcon.Info) =>
        tray.ShowBalloonTip(5000, title, text, icon);

    void Quit()
    {
        if (talking) StopTalk();
        uiTimer.Stop();
        helloTimer.Stop();
        updateTimer.Stop();
        settings?.Close();
        hook?.Dispose();
        recorder.Stop();
        net?.Dispose();
        player.Dispose();
        tray.Visible = false;
        tray.Dispose();
        overlay.Close();
        ExitThread();
    }

    /// <summary>Little walkie-talkie silhouette in the given colour.</summary>
    static Icon MakeIcon(Color c)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var b = new SolidBrush(c);
            g.FillRectangle(b, 19, 1, 4, 10);                       // antenna
            using (var body = new GraphicsPath())
            {
                var r = new Rectangle(7, 8, 19, 23); int d = 8;
                body.AddArc(r.X, r.Y, d, d, 180, 90);
                body.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                body.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                body.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                body.CloseFigure();
                g.FillPath(b, body);
            }
            using var white = new Pen(Color.FromArgb(230, Color.White), 2f);
            for (int y = 13; y <= 22; y += 3) g.DrawLine(white, 11, y, 22, y); // speaker grille
            using var wb = new SolidBrush(Color.FromArgb(230, Color.White));
            g.FillEllipse(wb, 14, 24, 5, 5);                         // button
        }
        return Icon.FromHandle(bmp.GetHicon());
    }
}

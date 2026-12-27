using System.IO;
using System.Net.Http;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Ellipse = System.Windows.Shapes.Ellipse;
using Rectangle = System.Windows.Shapes.Rectangle;
using System.Windows.Threading;
using Windows.Media.Control;

namespace LyricSky;

public partial class MainWindow : Window
{
    static readonly HttpClient Http = CreateHttp();
    static readonly string AppDir = Path.GetDirectoryName(Environment.ProcessPath!)!;
    static readonly string LogPath = Path.Combine(AppInfo.Sub("logs"), "lyricsky.log");
    static readonly string SettingsPath = AppInfo.Sub("settings.json");

    class Word
    {
        public string Text = ""; public double Start, End;
        public List<GlyphRunDrawing>? Ink; public Brush? Paint;   // petite fenêtre : les morceaux de texte dessinés de ce mot, et leur couleur du moment
        // plein écran : chaque mot est un bloc à part, avec sa couleur et son rebond
        public TextBlock? Tb; public ScaleTransform? Sc; public Color Col; public int State;
    }
    class Line { public double Start; public string Text = ""; public List<Word> Words = new(); }

    GlobalSystemMediaTransportControlsSessionManager? _mgr;
    GlobalSystemMediaTransportControlsSession? _session;
    bool _hover, _autoMin, _userMin;
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    readonly AudioLevel _audio = new();
    double _level, _peakMax, _lastPeak; DateTime _lastSound = DateTime.MinValue; readonly double[] _barH = new double[5];
    readonly Stopwatch _clock = Stopwatch.StartNew();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    struct POINT { public int X, Y; }
    struct RECT { public int L, T, R, B; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
    struct MONITORINFO { public int Size; public RECT Monitor, Work; public uint Flags; }
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    bool _ticking;

    string _trackKey = "", _title = "", _artist = "";
    DateTime _trackChangedAt = DateTime.MinValue;
    bool _firstTrack = true, _guardActive;
    DateTime? _sessionMissingSince;
    string _coverHash = ""; DateTime _lastCoverCheck = DateTime.MinValue;

    List<Line> _lines = new();
    bool _isSynced;
    int _curIdx = int.MinValue;
    string _message = "";

    double _clockPos; DateTime _clockRef = DateTime.UtcNow, _playStartedAt = DateTime.MinValue; bool _playing;
    DateTimeOffset _lastTimelineUpdate; TimeSpan _lastTimelinePos = TimeSpan.MinValue;
    double _duration, _prevEnd; bool _durKnown;
    string _oldCoverHash = "", _thumbMatched = "";

    Settings _settings = new();
    DateTime _lastLogPos = DateTime.MinValue;

    static readonly Color DimColor = Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF);
    static readonly Brush Dim = Freeze(new SolidColorBrush(DimColor));
    static Brush Freeze(Brush b) { b.Freeze(); return b; }

    public MainWindow()
    {
        InitializeComponent();
        LoadSettings();
        Loaded += OnLoaded;
        Closing += (_, _) => SaveSettings();
        // remise en avant à la main depuis la barre des tâches
        StateChanged += (_, _) => { if (WindowState == WindowState.Normal) { _userMin = false; _autoMin = false; } Pace(); };
        DpiChanged += (_, e) => BackdropCache.RenderAtScale = e.NewDpi.DpiScaleX;
        SourceInitialized += (_, _) => MiniRender();
        Card.SizeChanged += (_, _) => UpdateClip();
        // écran débranché ou résolution changée : la fenêtre revient en partie sur un écran
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(() => { if (!_karaoke && WindowState == WindowState.Normal) { FreeMove.Rescue(this); SaveSettings(); } });
        MouseLeftButtonDown += OnMouseDown;
        Grip.MouseLeftButtonDown += OnGripDown;
        _timer.Tick += async (_, _) => await Tick();
        SetupSeek();
        _idle.Tick += (_, _) => OnFrame(null, EventArgs.Empty);
        CompositionTarget.Rendering += OnFrame; _paced = true;
        SetMessage(Strings.WaitingForMusic);
        if (AppInfo.LogEnabled)
            try { Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!); if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 2_000_000) File.Move(LogPath, LogPath + ".old", true); } catch { }
        Log($"=== LyricSky {AppInfo.VersionText} ===");
        PruneLyricsCache();
    }

    static HttpClient CreateHttp()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2), AutomaticDecompression = System.Net.DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(4),
        };
        // réponses limitées à 8 Mo : une pochette ou une recherche de paroles n'en approche jamais
        var h = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 8 << 20 };
        h.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.UserAgent);
        return h;
    }

    static readonly object LogLock = new();
    static int _logWrites;
    static void Log(string msg)
    {
        if (!AppInfo.LogEnabled) return;
        try
        {
            lock (LogLock)
            {
                // le journal ne dépasse jamais 2 Mo, même pendant une très longue session (l'ancien est gardé en .old)
                if (++_logWrites % 500 == 0 && File.Exists(LogPath) && new FileInfo(LogPath).Length > 2_000_000) File.Move(LogPath, LogPath + ".old", true);
                File.AppendAllText(LogPath, $"{DateTime.Now:HH:mm:ss.fff} {msg}\n");
            }
        }
        catch { }
    }

    // ---------- fenêtre ----------
    void UpdateClip() => Card.Clip = _karaoke && !_webMode ? null : new RectangleGeometry(new Rect(0, 0, Card.ActualWidth, Card.ActualHeight), 14, 14);

    // La petite fenêtre est transparente : avec la carte graphique, chaque image devait être recopiée vers la mémoire. Dessinée
    // directement par le processeur, elle ne prend plus rien à la carte graphique (jeux) et bien moins de mémoire. Le décor
    // animé (page web) et le plein écran de secours gardent la carte graphique ; le plein écran a sa propre fenêtre.
    void MiniRender()
    {
        if (PresentationSource.FromVisual(this) is System.Windows.Interop.HwndSource { CompositionTarget: { } t })
            t.RenderMode = _settings.Anim ? System.Windows.Interop.RenderMode.Default : System.Windows.Interop.RenderMode.SoftwareOnly;
    }

    static void Fade(UIElement el, double to) =>
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(180)));

    void OnMouseDown(object s, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement fe && (fe == Grip || fe.TemplatedParent is System.Windows.Controls.Button)) return;
        if (_karaoke) return; // en plein écran la fenêtre ne se déplace pas
        e.Handled = true;
        FreeMove.Drag(this, SaveSettings);
    }

    // redimensionnement par la petite poignée en bas à droite
    void OnGripDown(object s, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var start = PointToScreen(e.GetPosition(this));
        double w0 = ActualWidth, h0 = ActualHeight;
        var src = PresentationSource.FromVisual(this);
        double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1, sy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1;
        Grip.CaptureMouse();
        void Move(object _, MouseEventArgs a)
        {
            var p = PointToScreen(a.GetPosition(this));
            Width = Math.Max(MinWidth, w0 + (p.X - start.X) / sx);
            Height = Math.Max(MinHeight, h0 + (p.Y - start.Y) / sy);
        }
        void Up(object _, MouseButtonEventArgs a)
        {
            Grip.ReleaseMouseCapture();
            Grip.MouseMove -= Move; Grip.MouseLeftButtonUp -= Up;
            SaveSettings();
        }
        Grip.MouseMove += Move; Grip.MouseLeftButtonUp += Up;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    static void MediaKey(byte vk) { keybd_event(vk, 0, 1, UIntPtr.Zero); keybd_event(vk, 0, 3, UIntPtr.Zero); }

    bool LiveSession => _session != null && _sessionMissingSince == null;

    // Les commandes passent par la session média suivie (celle de l'appli qui joue). La touche multimédia du clavier ne sert
    // que quand aucune session n'est ouverte : jamais en plus d'une demande à la session, même si l'appli tarde à répondre
    // (sinon la commande partirait deux fois : deux morceaux sautés, ou lecture puis pause).
    async void Prev_Click(object s, RoutedEventArgs e)
    {
        bool ok = false, live = LiveSession;
        if (live) try { ok = await Timed(_session!.TrySkipPreviousAsync()); } catch { }
        else MediaKey(0xB1);
        Log($"previous: {(live ? $"session ok={ok}" : "media key")}");
    }
    async void Next_Click(object s, RoutedEventArgs e)
    {
        bool ok = false, live = LiveSession;
        if (live) try { ok = await Timed(_session!.TrySkipNextAsync()); } catch { }
        else MediaKey(0xB0);
        Log($"next: {(live ? $"session ok={ok}" : "media key")}");
    }
    async void PlayPause_Click(object s, RoutedEventArgs e)
    {
        bool wasPlaying = _playing, ok = false, live = LiveSession;
        // certaines applis retirent leur session pendant la pause : la touche lecture/pause la leur renvoie
        if (live) try { ok = await Timed(_session!.TryTogglePlayPauseAsync()); } catch { }
        else MediaKey(0xB3);
        // l'icône change tout de suite, l'appli confirme ensuite
        _clockPos = Current(); _clockRef = DateTime.UtcNow; _playing = !wasPlaying; if (_playing) _playStartedAt = DateTime.UtcNow;
        if (_playing) _playClickedAt = DateTime.UtcNow;
        PublishState();
        Log($"play/pause -> {_playing} {(live ? $"session ok={ok}" : "media key")}");
    }

    // ---------- barre de progression ----------
    bool _seeking; double _seekPreview, _seekTarget; DateTime _seekedAt = DateTime.MinValue;
    static string Fmt(double sec) { if (sec < 0 || double.IsNaN(sec)) sec = 0; var t = TimeSpan.FromSeconds(sec); return $"{(int)t.TotalMinutes}:{t.Seconds:00}"; }

    void UpdateSeekBar()
    {
        double dur = _duration;
        double pos = _seeking ? _seekPreview : Math.Min(Current(), dur > 0 ? dur : double.MaxValue);
        double w = SeekTrack.ActualWidth;
        double f = dur > 0 ? Math.Clamp(pos / dur, 0, 1) : 0;
        SeekFill.Width = w * f;
        SeekThumb.Margin = new Thickness(Math.Max(0, w * f - 5), 0, 0, 0);
        ElapsedText.Text = Fmt(pos);
        TotalText.Text = dur > 0 ? Fmt(dur) : "--:--";
        // certaines applis (sites web surtout) ne donnent pas la durée : pas de barre qu'on ne pourrait pas utiliser
        var vis = dur > 0 ? Visibility.Visible : Visibility.Hidden;
        if (SeekTrack.Visibility != vis) SeekTrack.Visibility = TotalText.Visibility = vis;
    }

    double SeekAt(MouseEventArgs e)
    {
        double dur = _duration;
        if (dur <= 0) try { if (_session != null) dur = _session.GetTimelineProperties().EndTime.TotalSeconds; } catch { }
        return dur * Math.Clamp(e.GetPosition(SeekTrack).X / Math.Max(1, SeekTrack.ActualWidth), 0, 1);
    }

    void SetupSeek()
    {
        SeekTrack.MouseLeftButtonDown += (_, e) => { e.Handled = true; _seeking = true; _seekPreview = SeekAt(e); SeekTrack.CaptureMouse(); };
        SeekTrack.MouseMove += (_, e) => { if (_seeking) _seekPreview = SeekAt(e); };
        SeekTrack.MouseLeftButtonUp += async (_, e) =>
        {
            if (!_seeking) return;
            double target = SeekAt(e);
            _seeking = false; SeekTrack.ReleaseMouseCapture();
            await SeekTo(target);
        };
    }

    async Task SeekTo(double target)
    {
        // certaines applis ignorent une demande à 0:00 pile : on vise 0,3 s
        target = Math.Max(0.3, target);
        bool ok = false;
        try { if (LiveSession) ok = await Timed(_session!.TryChangePlaybackPositionAsync(TimeSpan.FromSeconds(target).Ticks)); } catch { }
        Log($"seek to {target:0.0} ok={ok}");
        if (ok) { _clockPos = target; _clockRef = DateTime.UtcNow; _curIdx = int.MinValue; _seekTarget = target; _seekedAt = DateTime.UtcNow; PublishState(); }
        PushSync();
    }

    // survol détecté par la position de la souris (fiable même si la fenêtre n'a pas le focus)
    void UpdateHover()
    {
        Window win = _karaoke && _kWin != null ? _kWin : this;
        var h = new System.Windows.Interop.WindowInteropHelper(win).Handle;
        if (h == IntPtr.Zero || !GetCursorPos(out var p) || !GetWindowRect(h, out var r)) return;
        bool over = p.X >= r.L && p.X < r.R && p.Y >= r.T && p.Y < r.B;
        if (_karaoke)
        {
            // en plein écran la souris est toujours dessus : les commandes n'apparaissent que quand elle bouge,
            // et restent tant qu'elle est posée sur elles (bande du bas, coin des boutons)
            if (p.X != _lastCursor.X || p.Y != _lastCursor.Y) { _lastCursor = p; _lastMove = DateTime.UtcNow; }
            bool recent = DateTime.UtcNow - _lastMove < TimeSpan.FromSeconds(2.5);
            double rw = r.R - r.L, rh = r.B - r.T;
            bool onControls = p.Y > r.B - rh * 0.12 || (p.Y < r.T + rh * 0.1 && p.X > r.R - rw * 0.15);
            over = over && (_seeking || recent || (_hover && onControls));
        }
        if (over == _hover) return;
        _hover = over;
        win.Cursor = _karaoke && !over ? Cursors.None : null; // souris cachée pendant le karaoké
        Fade(Buttons, over ? 1 : 0); Buttons.IsHitTestVisible = over;
        Fade(Controls, over ? 1 : 0); Controls.IsHitTestVisible = over;
        Fade(Bars, over ? 0 : 1);
        Fade(Grip, over ? 1 : 0);
    }

    // barres façon égaliseur : suivent le volume réel de la sortie son
    void UpdateBars(double dt)
    {
        double raw = _playing ? _audio.Peak() : 0;
        _lastPeak = raw;
        if (raw > 0.0005) _lastSound = DateTime.UtcNow;
        double peak;
        if (raw < 0 || (_playing && DateTime.UtcNow - _lastSound > TimeSpan.FromSeconds(3)))
            peak = _playing ? 0.45 + 0.25 * Math.Sin(_clock.Elapsed.TotalSeconds * 3.3) : 0; // pas de mesure : animation simple
        else
        {
            // s'adapte au volume : le plus fort récent = barres pleines
            _peakMax = Math.Max(raw, _peakMax * Math.Pow(0.5, dt / 4));
            peak = raw / Math.Max(_peakMax, 0.01);
        }
        _level += (peak - _level) * Math.Min(1, dt * (peak > _level ? 25 : 6));
        // battement : ce qui dépasse du niveau moyen récent (sert au fond qui pulse en plein écran)
        _slow += (peak - _slow) * Math.Min(1, dt * 1.2);
        double beat = Math.Clamp((peak - _slow) * 5, 0, 1);
        _beat += (beat - _beat) * Math.Min(1, dt * (beat > _beat ? 30 : 5));
        double t = _clock.Elapsed.TotalSeconds;
        double[] speed = { 7.1, 9.7, 5.3, 11.3, 8.2 }, phase = { 0, 1.7, 3.1, 0.9, 2.4 };
        for (int i = 0; i < 5; i++)
        {
            double wobble = 0.55 + 0.45 * Math.Sin(t * speed[i] + phase[i]);
            double target = _playing ? 4 + 22 * Math.Clamp(_level * 1.15, 0, 1) * wobble : 4;
            _barH[i] += (target - _barH[i]) * Math.Min(1, dt * 18);
            if (_karaoke) ((System.Windows.Shapes.Rectangle)KBars.Children[i]).Height = Math.Round(_barH[i], 1);
            else ((Bar)Bars.Children[i]).Level = Math.Round(_barH[i], 1);
        }
    }

    void Minimize_Click(object s, RoutedEventArgs e)
    {
        SaveSettings();
        if (_karaoke && _kWin != null) { _kWin.WindowState = WindowState.Minimized; return; }
        _userMin = true; WindowState = WindowState.Minimized;
    }

    IntPtr Hwnd => new System.Windows.Interop.WindowInteropHelper(this).Handle;

    // pas de paroles : on se range dans la barre des tâches ; paroles trouvées : on revient, sans voler le focus
    // Tant qu'aucune parole n'a été affichée depuis le lancement, la fenêtre reste visible avec son message :
    // on ne disparaît jamais sans que l'utilisateur ait compris à quoi sert la fenêtre.
    bool _everShown; DispatcherTimer? _hideTimer;
    void AutoHide()
    {
        if (!_everShown || WindowState == WindowState.Minimized || Hwnd == IntPtr.Zero) return;
        // en plein écran on reste affiché (sinon l'écran clignote entre deux chansons) ; on se rangera en en sortant
        if (_karaoke) { _hidePending = true; return; }
        // le message reste lisible quelques secondes avant que la fenêtre se range
        _hideTimer?.Stop();
        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer?.Stop(); _hideTimer = null;
            if (_lines.Count > 0 || _karaoke || WindowState == WindowState.Minimized || Hwnd == IntPtr.Zero) return;
            SaveSettings();
            _autoMin = true;
            ShowWindow(Hwnd, 7); // SW_SHOWMINNOACTIVE
        };
        _hideTimer.Start();
    }
    // LyricSky lancé une deuxième fois : la fenêtre déjà ouverte revient au premier plan
    public void BringBack()
    {
        if (_karaoke && _kWin != null)
        {
            if (_kWin.WindowState == WindowState.Minimized) _kWin.WindowState = WindowState.Normal;
            try { _kWin.Activate(); } catch { }
            return;
        }
        _userMin = false; _autoMin = false;
        _hideTimer?.Stop(); _hideTimer = null;
        if (WindowState == WindowState.Minimized && Hwnd != IntPtr.Zero) ShowWindow(Hwnd, 9);   // SW_RESTORE
        Show();
        try { Activate(); } catch { }
        Topmost = false; Topmost = true;
        Log("second launch: window brought back");
    }

    // démarrage avec Windows : rangée dès le départ, elle revient d'elle-même avec les premières paroles (AutoShow)
    public void StartHidden() => _autoMin = true;
    void AutoShow()
    {
        _hidePending = false;
        _everShown = true;
        _hideTimer?.Stop(); _hideTimer = null;
        if (!_autoMin || _userMin || Hwnd == IntPtr.Zero) return;
        _autoMin = false;
        ShowWindow(Hwnd, 4); // SW_SHOWNOACTIVATE
        Topmost = false; Topmost = true;
    }
    void Close_Click(object s, RoutedEventArgs e) { SaveSettings(); _closing = true; Application.Current.Shutdown(); }

    // ---------- plein écran façon karaoké ----------
    bool _karaoke, _hidePending;
    double _ks = 1; // échelle du plein écran (1 = écran 1920 × 1080)
    Rect _restore;
    POINT _lastCursor; DateTime _lastMove = DateTime.MinValue;
    BitmapSource? _cover;
    int _frames; double _slow, _beat; TimeSpan _lastRenderTime; long _tHover, _tBars, _tKara;
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern bool EnumDisplaySettingsW(string? device, int mode, byte[] devMode);
    // fréquence de l'écran principal, pour le journal
    static string ScreenMode()
    {
        try
        {
            var dm = new byte[220]; BitConverter.GetBytes((ushort)220).CopyTo(dm, 68);
            if (!EnumDisplaySettingsW(null, -1, dm)) return "?";
            return $"{BitConverter.ToInt32(dm, 172)}x{BitConverter.ToInt32(dm, 176)} {BitConverter.ToInt32(dm, 184)} Hz, render tier {RenderCapability.Tier >> 16}";
        }
        catch { return "?"; }
    }
    // fréquence de l'écran (images par seconde), donnée à la page pour qu'elle sache quoi viser
    static int ScreenHz()
    {
        try { var dm = new byte[220]; BitConverter.GetBytes((ushort)220).CopyTo(dm, 68); return EnumDisplaySettingsW(null, -1, dm) ? BitConverter.ToInt32(dm, 184) : 0; }
        catch { return 0; }
    }
    string PageUrl() => "https://" + WebHost + "/karaoke.html?v=" + DateTime.UtcNow.Ticks + "&hz=" + ScreenHz() + "&lang=" + Strings.Lang
        + (_settings.Styles is string st ? "&set=" + Uri.EscapeDataString(st) : "");

    // styles du décor choisis dans la page (plein écran ou petite fenêtre) : retenus ici pour que l'autre fenêtre les reprenne
    void KeepStyles(JsonElement m)
    {
        if (!m.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.String) return;
        string json = v.GetString() ?? "";
        if (json.Length > 300) return;
        try { using var d = JsonDocument.Parse(json); if (d.RootElement.ValueKind != JsonValueKind.Object) return; } catch { return; }
        _settings.Styles = json; SaveSettings();
    }

    void Full_Click(object s, RoutedEventArgs e) { if (_karaoke) ExitKaraoke(); else EnterKaraoke(); }

    void EnterKaraoke()
    {
        if (_karaoke || WindowState != WindowState.Normal) return;
        SaveSettings();
        _restore = new Rect(Left, Top, ActualWidth, ActualHeight);
        // l'écran sur lequel se trouve la fenêtre, barre des tâches comprise
        var area = new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
        try
        {
            var mi = new MONITORINFO { Size = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
            var m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
            if (GetMonitorInfo(MonitorFromWindow(Hwnd, 2), ref mi) && mi.Monitor.R > mi.Monitor.L)
                area = new Rect(mi.Monitor.L * m.M11, mi.Monitor.T * m.M22, (mi.Monitor.R - mi.Monitor.L) * m.M11, (mi.Monitor.B - mi.Monitor.T) * m.M22);
        }
        catch { }
        _kArea = area;
        StopMini(); _edges.Hide();
        _kWin ??= MakeKaraokeWindow();
        _karaoke = true;
        _lastMove = DateTime.UtcNow;
        // moteur web (Edge WebView2) si la page est là ; sinon l'ancien affichage, moins fluide, prend le relais
        _webMode = !_webBroken && File.Exists(HtmlPath);
        if (_webMode) { if (_web == null) { _web = MakeWeb(); _kWin.Content = _web; } }
        else { HideCard(); Content = null; _kWin.Content = Card; } // tout le contenu passe dans la fenêtre plein écran
        _kWin.Left = area.X; _kWin.Top = area.Y; _kWin.Width = area.Width; _kWin.Height = area.Height;
        _kWin.WindowState = WindowState.Normal;
        _kWin.Show();
        Hide();
        // minuterie de Windows à 1 ms : sans ça l'affichage est cadencé par pas de 15,6 ms, soit 64 images par seconde au mieux
        if (!_finePeriod) { try { _finePeriod = timeBeginPeriod(1) == 0; } catch { } }
        if (_webMode) _ = StartWeb(); else ApplyMode();
        LoadHdCover();
        try { _kWin.Activate(); } catch { }
        Log($"full screen {area.Width:0}x{area.Height:0} scale={_ks:0.00} screen={ScreenMode()}");
    }

    void ExitKaraoke()
    {
        if (!_karaoke || _kWin == null) return;
        _karaoke = false;
        if (_webMode)
        {
            // la page s'arrête (plus rien à dessiner) ; elle sera rechargée à la prochaine ouverture
            _webMode = false; _webReady = false;
            Boost(false);
            try { _web?.CoreWebView2?.Navigate("about:blank"); } catch { }
        }
        else { HideCard(); _kWin.Cursor = null; _kWin.Content = null; Content = Card; }
        Show();
        _kWin.Hide();
        if (_finePeriod) { try { timeEndPeriod(1); } catch { } _finePeriod = false; }
        ApplyMode();
        Topmost = false; Topmost = true;
        Log("back to the small window");
        if (_settings.Anim) _ = StartMini();
        if (_settings.Edges) _edges.Show();
        if (_hidePending) { _hidePending = false; AutoHide(); }
    }

    // ---------- plein écran : moteur web ----------
    // La page karaoke.html (posée à côté de l'appli) dessine le plein écran dans une fenêtre WebView2, le moteur d'Edge :
    // texte, lumières et décor 3D sont rendus par la carte graphique à la fréquence de l'écran. L'appli lui envoie
    // le titre, la pochette, les paroles, la position et le volume ; la page renvoie les clics sur les commandes.
    static readonly string WebDir = Path.Combine(AppDir, "web");
    static readonly string HtmlPath = Path.Combine(WebDir, "karaoke.html");
    Microsoft.Web.WebView2.Wpf.WebView2? _web; bool _webMode, _webReady, _webBroken;
    byte[]? _hdBytes; DateTime _lastSync = DateTime.MinValue;

    // la petite fenêtre animée a son propre moteur web (dossier à part) : partager celui du plein écran l'empêchait de démarrer
    static Task<Microsoft.Web.WebView2.Core.CoreWebView2Environment> WebEnv(string folder = "WebView2") => Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null,
        AppInfo.Sub(folder));

    // La page n'a accès qu'au dossier web\ de l'appli, ne peut aller nulle part ailleurs ni ouvrir de fenêtre,
    // et l'appli n'écoute que les messages venus de cette page.
    const string WebHost = "lyricsky.example";
    static void LockDown(Microsoft.Web.WebView2.Core.CoreWebView2 c)
    {
        c.Settings.AreDefaultContextMenusEnabled = false; c.Settings.AreDevToolsEnabled = false; c.Settings.IsZoomControlEnabled = false;
        c.Settings.IsStatusBarEnabled = false; c.Settings.AreBrowserAcceleratorKeysEnabled = false;
        c.SetVirtualHostNameToFolderMapping(WebHost, WebDir, Microsoft.Web.WebView2.Core.CoreWebView2HostResourceAccessKind.Allow);
        c.NavigationStarting += (_, e) => { if (!IsOurs(e.Uri) && e.Uri != "about:blank") e.Cancel = true; };
        c.NewWindowRequested += (_, e) => e.Handled = true;
    }
    static bool IsOurs(string? uri) => uri != null && uri.StartsWith("https://" + WebHost + "/", StringComparison.OrdinalIgnoreCase);

    static Microsoft.Web.WebView2.Wpf.WebView2 MakeWeb() => new() { DefaultBackgroundColor = System.Drawing.Color.Black };

    async Task StartWeb()
    {
        try
        {
            var web = _web!;
            if (web.CoreWebView2 == null)
            {
                var env = await WebEnv();
                await web.EnsureCoreWebView2Async(env);
                var c = web.CoreWebView2!;
                LockDown(c);
                c.WebMessageReceived += OnWebMessage;
                Log("web engine ready: " + env.BrowserVersionString);
            }
            _webReady = false;
            web.CoreWebView2!.Navigate(PageUrl());
            web.Focus();
        }
        catch (Exception ex)
        {
            Log("web engine unavailable: " + ex.Message);
            _webBroken = true;
            if (_karaoke && _webMode && _kWin != null)
            {
                _webMode = false; _web = null;
                HideCard(); Content = null; _kWin.Content = Card; ApplyMode();
            }
        }
    }

    void OnWebMessage(object? s, Microsoft.Web.WebView2.Core.CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!IsOurs(e.Source)) return;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var m = doc.RootElement;
            string a = m.GetProperty("a").GetString() ?? "";
            var none = new RoutedEventArgs();
            switch (a)
            {
                case "ready":
                    _webReady = true; PushAll(); Boost(true);
                    _spec.Start();
                    Log(_spec.Running ? "sound capture: running" : "sound capture unavailable: " + _spec.Error);
                    break;
                case "fps": Log($"web full screen: {m.GetProperty("v").GetInt32()} fps at {m.GetProperty("w").GetInt32()}x{m.GetProperty("h").GetInt32()}"); break;
                case "log": Log("page: " + m.GetProperty("v").GetString()); break;
                case "exit": ExitKaraoke(); break;
                case "min": Minimize_Click(this, none); break;
                case "close": Close_Click(this, none); break;
                case "prev": Prev_Click(this, none); break;
                case "next": Next_Click(this, none); break;
                case "toggle": PlayPause_Click(this, none); break;
                case "seek": _ = SeekTo(m.GetProperty("v").GetDouble()); break;
                case "styles": KeepStyles(m); break;
            }
        }
        catch (Exception ex) { Log("page message: " + ex.Message); }
    }

    void Push(object o)
    {
        bool full = _webMode && _webReady, mini = _miniReady && _mini?.CoreWebView2 != null;
        if (!full && !mini) return;
        string json = JsonSerializer.Serialize(o);
        if (full) try { _web?.CoreWebView2?.PostWebMessageAsJson(json); } catch { }
        if (mini) try { _mini!.CoreWebView2!.PostWebMessageAsJson(json); } catch { }
    }
    void PushTrack() => Push(new { t = "track", title = KTitle.Text, artist = KArtist.Text });
    void PushCover()
    {
        var bytes = _hdBytes != null && _hdHash == _coverHash && _cover != null ? _hdBytes : _cover != null ? _coverBytes : null;
        Push(new { t = "cover", url = bytes == null ? "" : "data:image/jpeg;base64," + Convert.ToBase64String(bytes) });
    }
    void PushLyrics()
    {
        if (_lines.Count == 0) { Push(new { t = "msg", text = _message }); return; }
        Push(new
        {
            t = "lyrics", synced = _isSynced, hue = _hueBase,
            lines = _lines.Select(l => new { s = l.Start, x = l.Text, w = l.Words.Select(w => new object[] { w.Text, w.Start, w.End }) }),
        });
    }
    void PushSync() { _lastSync = DateTime.UtcNow; Push(new { t = "sync", pos = Current(), playing = _playing, dur = _duration }); }
    void PushAll() { PushTrack(); PushCover(); PushLyrics(); PushSync(); Push(new { t = "off", v = OffsetOf(_trackKey), show = false }); }

    bool _sentPlaying;
    readonly Spectrum _spec = new();
    readonly float[] _specBuf = new float[Spectrum.BandCount];
    void WebFrame()
    {
        if (!_webReady && !_miniReady) return;
        if (_playing != _sentPlaying || DateTime.UtcNow - _lastSync > TimeSpan.FromMilliseconds(250)) { _sentPlaying = _playing; PushSync(); }
        Push(new { t = "lvl", v = Math.Round(Math.Clamp(_level, 0, 1), 3), b = Math.Round(_beat, 3) });
        // le spectre du son en direct : c'est lui qui fait réagir le décor à la musique
        if (_playing && _spec.Read(_specBuf, out float bass, out float mid, out float treble, out int kicks))
            Push(new { t = "fx", b = Math.Round(bass, 3), m = Math.Round(mid, 3), h = Math.Round(treble, 3), k = kicks, s = _specBuf.Select(x => Math.Round(x, 2)) });
    }

    // Pendant le plein écran, l'appli et son moteur d'affichage passent devant les autres programmes pour le processeur.
    void Boost(bool on)
    {
        var level = on ? ProcessPriorityClass.AboveNormal : ProcessPriorityClass.Normal;
        try { using var me = Process.GetCurrentProcess(); me.PriorityClass = level; } catch { }
        try
        {
            var env = _web?.CoreWebView2?.Environment; if (env == null) return;
            foreach (var pi in env.GetProcessInfos())
                try { using var p = Process.GetProcessById(pi.ProcessId); p.PriorityClass = level; } catch { }
        }
        catch { }
    }

    // Le plein écran a sa propre fenêtre, opaque : contrairement à la petite fenêtre transparente, Windows l'affiche
    // directement avec la carte graphique, à la fréquence de l'écran.
    Window? _kWin; Rect _kArea; bool _closing, _finePeriod;
    [System.Runtime.InteropServices.DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
    [System.Runtime.InteropServices.DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);
    Window MakeKaraokeWindow()
    {
        var w = new Window
        {
            Title = Title, Icon = Icon, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Background = Brushes.Black,
            Topmost = true, ShowInTaskbar = true, WindowStartupLocation = WindowStartupLocation.Manual, FontFamily = FontFamily,
        };
        w.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && _karaoke) ExitKaraoke(); };
        w.Closing += (_, e) => { if (_karaoke && !_closing) { e.Cancel = true; ExitKaraoke(); } };
        // « toujours au premier plan » seulement tant que le plein écran est la fenêtre active :
        // avec Alt+Tab, une autre fenêtre peut passer devant, et le plein écran reprend sa place quand on y revient
        w.Deactivated += (_, _) => w.Topmost = false;
        w.Activated += (_, _) => w.Topmost = true;
        return w;
    }

    // le contenu disparaît le temps que la fenêtre change de taille, puis revient en fondu (ApplyMode)
    void HideCard() { Card.BeginAnimation(OpacityProperty, null); Card.Opacity = 0; }

    // tout ce qui change entre la petite fenêtre et le plein écran
    void ApplyMode()
    {
        bool k = _karaoke && !_webMode;
        _ks = k ? Math.Clamp(Math.Min(_kArea.Width / 1920, _kArea.Height / 1080), 0.5, 2.5) : 1;
        double s = _ks;
        Main.Visibility = k ? Visibility.Collapsed : Visibility.Visible;
        KFx.Visibility = KStage.Visibility = KHeader.Visibility = KProgress.Visibility = k ? Visibility.Visible : Visibility.Collapsed;
        KHeader.LayoutTransform = new ScaleTransform(s, s);
        KHeader.Margin = new Thickness(44 * s, 40 * s, 0, 0);
        KProgress.Height = Math.Max(2, 3 * s); KProgress.Fill = _accent;
        if (!k) { KFx.Children.Clear(); _fxW = 0; }
        Outline.Visibility = Grip.Visibility = k ? Visibility.Collapsed : Visibility.Visible;
        // en plein écran, le fond complet (couleur de base, pochette floutée, voile sombre) tient en une seule image :
        // sur un grand écran rapide, chaque couche plein écran en moins compte pour la carte graphique
        BaseFill.Visibility = Veil.Visibility = BgImage.Visibility = k ? Visibility.Collapsed : Visibility.Visible;
        KBg.Visibility = k ? Visibility.Visible : Visibility.Collapsed;
        KBg.Source = k ? BakeBackground(_cover) : null;
        ClearStage();

        double ui = k ? Math.Max(1.2, 1.5 * s) : 1; // boutons et commandes un peu plus gros en plein écran
        Buttons.LayoutTransform = ControlsInner.LayoutTransform = new ScaleTransform(ui, ui);
        Buttons.Margin = k ? new Thickness(0, 22 * s, 22 * s, 0) : new Thickness(0, 12, 12, 0);
        Controls.Height = k ? 60 * ui : 52;
        ControlsInner.Margin = k ? new Thickness(40 * s, 0, 40 * s, 22 * s) : new Thickness(12, 0, 22, 8);
        FullButton.Content = k ? "\uE73F" : "\uE740";
        FullButton.ToolTip = k ? Strings.ExitFullScreen : Strings.FullScreen;
        if (!k) Cursor = null;

        UpdateClip();
        Card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
        _curIdx = int.MinValue; _shownWidth = -1; // les paroles se redessinent à la nouvelle taille
        if (_lines.Count == 0 && !k) RenderMessage();
    }

    // le fond du plein écran, calculé une fois en petit puis étiré : couleur de base, pochette floutée et voile sombre
    // dans une seule image opaque, donc aucun flou ni mélange de couches à refaire pendant le karaoké
    static BitmapSource? BakeBackground(BitmapSource? cover)
    {
        try
        {
            const int w = 384, h = 216;
            var host = new Grid { Width = w, Height = h, ClipToBounds = true };
            host.Children.Add(new Rectangle { Fill = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x18)) });
            if (cover != null)
                host.Children.Add(new Image
                {
                    Source = cover, Stretch = Stretch.UniformToFill, Margin = new Thickness(-48), Opacity = 0.9,
                    Effect = new System.Windows.Media.Effects.BlurEffect { Radius = 28, KernelType = System.Windows.Media.Effects.KernelType.Gaussian },
                });
            var veil = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            veil.GradientStops.Add(new GradientStop(Color.FromArgb(0x99, 0, 0, 0), 0));
            veil.GradientStops.Add(new GradientStop(Color.FromArgb(0xC8, 0, 0, 0), 1));
            host.Children.Add(new Rectangle { Fill = veil });
            host.Measure(new Size(w, h)); host.Arrange(new Rect(0, 0, w, h)); host.UpdateLayout();
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(host); rtb.Freeze();
            return rtb;
        }
        catch { return null; }
    }

    void SetTrackText(string title, string artist)
    {
        TitleText.Text = KTitle.Text = title;
        ArtistText.Text = KArtist.Text = artist;
        PushTrack();
    }

    void SetCover(BitmapSource? bmp)
    {
        _cover = bmp;
        CoverBrush.ImageSource = bmp; KCoverBrush.ImageSource = bmp; BgImage.Source = bmp;
        KBg.Source = _karaoke ? BakeBackground(bmp) : null;
        if (_hd != null && _hdHash == _coverHash && bmp != null) KCoverBrush.ImageSource = _hd;
        PushCover();
        LoadHdCover();
    }

    // la pochette que l'appli donne à Windows est souvent petite : en plein écran on va chercher la même en grand
    // (recherche iTunes d'Apple), et on ne la garde que si c'est bien la même image (comparaison avec la petite)
    byte[]? _coverBytes; BitmapSource? _hd; string _hdHash = "", _hdTried = "";

    async void LoadHdCover()
    {
        string hash = _coverHash; byte[]? thumb = _coverBytes;
        if (!_karaoke || thumb == null || hash.Length == 0 || hash == _hdTried || _cover == null) return;
        if (_cover.PixelWidth >= 600) return;   // la pochette donnée par l'appli est déjà assez grande : rien à demander
        _hdTried = hash;
        try
        {
            var sig = Signature(thumb);
            if (sig == null) return;
            string title = CleanTitle(_title);
            string artist = Regex.Split(_artist, @"\s*(?:,|&| feat\.? | ft\.? | x )\s*", RegexOptions.IgnoreCase)[0].Trim();
            var urls = new List<string>();
            var r = await GetJson($"https://itunes.apple.com/search?media=music&entity=song&limit=10&term={U(artist + " " + title)}");
            if (r is JsonElement root && root.TryGetProperty("results", out var data) && data.ValueKind == JsonValueKind.Array)
                foreach (var item in data.EnumerateArray())
                    if (item.TryGetProperty("artworkUrl100", out var c) && c.ValueKind == JsonValueKind.String && c.GetString() is string u
                        && u.StartsWith("https://") && u.Contains("100x100") && !urls.Contains(u = u.Replace("100x100", "1000x1000"))) urls.Add(u);
            foreach (var u in urls.Take(5))
            {
                var bytes = await Http.GetByteArrayAsync(u);
                if (hash != _coverHash) return; // la chanson a changé entre-temps
                var sig2 = Signature(bytes);
                if (sig2 == null) continue;
                double diff = 0; for (int i = 0; i < sig.Length; i++) diff += Math.Abs(sig[i] - sig2[i]);
                diff /= sig.Length;
                if (diff > 18) continue;
                var bmp = new BitmapImage();
                bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.DecodePixelWidth = 1000; bmp.StreamSource = new MemoryStream(bytes); bmp.EndInit(); bmp.Freeze();
                _hd = bmp; _hdHash = hash; _hdBytes = bytes;
                PushCover();
                KCoverBrush.ImageSource = bmp;
                Log($"large cover found ({bytes.Length / 1024} KB, difference {diff:0.0}) for {_title}");
                return;
            }
            Log($"no large cover for {_title} ({urls.Count} tried)");
        }
        catch (Exception ex) { Log("large cover: " + ex.Message); }
    }

    // l'image réduite à 16 × 16 points : deux pochettes identiques donnent presque les mêmes valeurs
    static byte[]? Signature(byte[] data)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.DecodePixelWidth = 16; bmp.DecodePixelHeight = 16; bmp.StreamSource = new MemoryStream(data); bmp.EndInit();
            var conv = new FormatConvertedBitmap(bmp, PixelFormats.Bgr32, null, 0);
            if (conv.PixelWidth != 16 || conv.PixelHeight != 16) return null;
            var px = new byte[16 * 16 * 4];
            conv.CopyPixels(px, 64, 0);
            for (int i = 3; i < px.Length; i += 4) px[i] = 0;
            return px;
        }
        catch { return null; }
    }

    async void OnLoaded(object? s, RoutedEventArgs e)
    {
        var wa = SystemParameters.WorkArea;
        if (_settings.Left is double l && _settings.Top is double t &&
            l > SystemParameters.VirtualScreenLeft - 20000 && l < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth + 20000 &&
            t > SystemParameters.VirtualScreenTop - 20000 && t < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight + 20000)
        { Left = l; Top = t; FreeMove.Rescue(this); }   // place gardée, même à moitié hors de l'écran ; un dixième reste visible
        else { Left = wa.Right - Width - 24; Top = wa.Bottom - Height - 24; }
        UpdateClip();
        BackdropCache.RenderAtScale = VisualTreeHelper.GetDpi(this).DpiScaleX;   // même finesse que l'écran : rien ne change à l'œil
        LoadAlignDone();
        try
        {
            _mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            // changement d'appli ou de session : on regarde tout de suite, sans attendre le prochain tour
            _mgr.CurrentSessionChanged += (_, _) => Dispatcher.BeginInvoke(async () => await Tick());
            _mgr.SessionsChanged += (_, _) => Dispatcher.BeginInvoke(async () => await Tick());
        }
        catch (Exception ex) { Log("media sessions (SMTC) unavailable: " + ex.Message); SetMessage(Strings.MediaUnavailable); }
        _timer.Start();
        StartTranscriber();
        StartVoiceSync();   // seulement si Whisper manque
        _ = KeepModelsReady();
        _ = CheckForUpdate();
        if (_settings.Anim) _ = StartMini();
        if (_settings.Edges) { _edges.Show(); _spec.Start(); }
        ShowToggles();
    }

    // ---------- lecture en cours ----------
    // N'importe quelle appli qui s'affiche dans le panneau multimédia de Windows (Spotify, Apple Music, un navigateur…).
    // Une seule joue : c'est elle. Plusieurs jouent : celle qui s'est mise à jouer en dernier (celle qu'on vient de lancer
    // ou de reprendre), à égalité celle qu'on suit déjà, puis celle que Windows met en avant. Rien ne joue : on garde
    // celle qu'on suit. Les sessions sont comparées en tant qu'objets : deux onglets d'un même navigateur ont le même
    // identifiant d'appli. Une session qui vient de démarrer doit jouer 1,5 s avant de prendre la place d'une autre qui joue
    // (un aperçu de vidéo au survol ne vole pas l'affichage).
    readonly Dictionary<GlobalSystemMediaTransportControlsSession, DateTime> _playSince = new(ReferenceEqualityComparer.Instance);
    bool _sessionsSeen;
    static bool IsPlaying(GlobalSystemMediaTransportControlsSession x)
    {
        try { return x.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing; }
        catch { return false; }
    }
    GlobalSystemMediaTransportControlsSession? PickSession()
    {
        var all = _mgr!.GetSessions().ToList();
        var now = DateTime.UtcNow;
        foreach (var gone in _playSince.Keys.Where(k => !all.Contains(k, ReferenceEqualityComparer.Instance)).ToList()) _playSince.Remove(gone);
        var playing = new List<GlobalSystemMediaTransportControlsSession>();
        foreach (var x in all)
        {
            if (IsPlaying(x)) { playing.Add(x); if (!_playSince.ContainsKey(x)) _playSince[x] = _sessionsSeen ? now : DateTime.MinValue; }
            else _playSince.Remove(x);
        }
        _sessionsSeen = true;
        if (all.Count == 0) return null;

        // une session qui vient de se fermer peut refuser de répondre : son identifiant vaut alors ""
        static string Id(GlobalSystemMediaTransportControlsSession? x) { try { return x?.SourceAppUserModelId ?? ""; } catch { return ""; } }
        string followedId = Id(_session);
        var followed = _session == null ? null : all.FirstOrDefault(x => ReferenceEquals(x, _session))
            // repli si Windows redonne un autre objet pour la même session : même appli, et elle seule a cet identifiant
            ?? (followedId.Length > 0 && all.Count(x => Id(x) == followedId) == 1 ? all.First(x => Id(x) == followedId) : null);
        GlobalSystemMediaTransportControlsSession? cur = null;
        try { cur = _mgr.GetCurrentSession(); } catch { }
        string curId = Id(cur);
        cur = cur == null ? null : all.FirstOrDefault(x => ReferenceEquals(x, cur)) ?? (curId.Length > 0 ? all.FirstOrDefault(x => Id(x) == curId) : null);

        if (playing.Count == 0) return followed ?? cur ?? all[0];
        bool followedPlays = followed != null && playing.Contains(followed, ReferenceEqualityComparer.Instance);
        var best = playing
            .Where(x => !followedPlays || ReferenceEquals(x, followed) || now - _playSince[x] >= TimeSpan.FromSeconds(1.5))
            .OrderByDescending(x => _playSince[x])
            .ThenByDescending(x => ReferenceEquals(x, followed))
            .ThenByDescending(x => ReferenceEquals(x, cur))
            .First();
        return best;
    }

    // L'écoute du son du PC (calage des paroles, décor) s'arrête quand rien ne joue depuis 30 s, ou quand plus rien ne s'en
    // sert depuis 10 s (morceau déjà calé), et reprend au besoin.
    DateTime _lastPlayingAt = DateTime.UtcNow, _soundNeededAt = DateTime.UtcNow;
    void IdleListening()
    {
        if (_playing) _lastPlayingAt = DateTime.UtcNow;
        bool needed = _karaoke || _miniReady || _edges.On;
        _spec.Analysing = needed;
        bool listening = _tr?.On == true || (_vs != null && _tr?.Ready != true && _regime != NoListening);
        if (needed || listening) _soundNeededAt = DateTime.UtcNow;
        if (_playing && !_spec.Running && (listening || needed)) _spec.Start();
        else if (_spec.Running && DateTime.UtcNow - _soundNeededAt > TimeSpan.FromSeconds(10)) { _spec.Stop(); Log("sound capture paused: not needed"); }
        else if (!_playing && _spec.Running && !needed && DateTime.UtcNow - _lastPlayingAt > TimeSpan.FromSeconds(30))
        { _spec.Stop(); Log("sound capture paused: nothing is playing"); }
    }

    // ---------- artiste et titre ----------
    // Les applis de musique donnent l'artiste et le titre tels quels. Seuls les navigateurs ont besoin d'aide : une vidéo
    // YouTube s'appelle souvent « Artiste - Titre (Official Video) » et son « artiste » est le nom de la chaîne, alors
    // qu'un lecteur web (Spotify, Apple Music, SoundCloud…) donne le bon artiste et un titre comme « Titre - Remastered 2011 ».
    // Identifiants des navigateurs dans le panneau multimédia : Chrome « Chrome » (« Chrome.XXXX » si installé pour un
    // seul utilisateur, « ChromeBeta »…), Edge « MSEdge », Brave « Brave » ou « Brave.XXXX », Opera « Opera… », Vivaldi
    // « Vivaldi.XXXX », et Firefox une empreinte de 16 chiffres hexadécimaux tirée de son dossier d'installation
    // (308046B0AF4A39CB pour C:\Program Files\Mozilla Firefox).
    static readonly Regex BrowserId = new(@"^(google\s*chrome|chrome|chromium|msedge|microsoftedge|microsoft\.microsoftedge|brave|opera|vivaldi|arc|firefox|mozilla|librewolf|waterfox|zen)|(chrome|msedge|brave|opera|vivaldi|firefox)\.exe$|^[0-9a-f]{16}$", RegexOptions.IgnoreCase);
    public static bool IsBrowser(string app) => BrowserId.IsMatch(app.Trim());

    // mentions de clip entre parenthèses ou crochets : « (Official Video) », « [Lyrics] », « (Audio) », « 【MV】 »…
    // (mots entiers seulement : « (feat. Audiomachine) » reste)
    static readonly Regex VideoNoise = new(@"\s*[\(\[【][^\)\]】]*\b(official|officiel(le)?|video|vid[ée]o|videoclip|clip|audio|lyrics?|paroles|visuali[sz]er|hd|hq|4k|mv|m/v)\b[^\)\]】]*[\)\]】]", RegexOptions.IgnoreCase);
    static readonly Regex VideoTail = new(@"\s+[-–—|]\s+(official\b.*|(music\s+)?video|lyrics?(\s+video)?|audio|clip\s+officiel)\s*$|\s+\|\s+.*$", RegexOptions.IgnoreCase);
    // ce qui suit « - » dans un titre de lecteur web et n'est pas un titre : version, remaster, live, remix, année…
    static readonly Regex VersionPart = new(@"^((\d{4}\s+)?(digital(ly)?\s+)?re-?master(ed)?(\s+\d{4})?(\s+version)?|.*\b(remix|mix|edit|version|live|acoustic|unplugged|mono|stereo|demo|instrumental|remaster(ed)?|session|take|bonus\s+track|re-?recorded|extended|radio)\b.*|(from|feat\.?|ft\.?|with)\s.+|\d{4})$", RegexOptions.IgnoreCase);
    static readonly Regex ChannelName = new(@"vevo$|\b(official|officiel|records|recordings|music|musique|tv|channel|lyrics?|topic)\b", RegexOptions.IgnoreCase);

    // Renvoie l'artiste et le titre à chercher, et, quand on ne peut pas trancher, l'autre lecture possible (essayée aussi).
    public static (string artist, string title, (string artist, string title)? alt) SplitArtistTitle(string artist, string title, string app)
    {
        artist = artist.Trim(); title = title.Trim();
        if (!IsBrowser(app)) return (artist, title, null);
        bool topic = artist.EndsWith(" - Topic", StringComparison.OrdinalIgnoreCase);
        if (topic) artist = artist[..^8].Trim();                       // chaîne « Artiste - Topic » de YouTube : l'artiste est sûr
        string cleaned = VideoTail.Replace(VideoNoise.Replace(title, ""), "").Trim();
        bool video = cleaned.Length != title.Length;
        if (cleaned.Length > 0) title = cleaned;
        string plainArtist = Regex.Replace(artist, @"\s*vevo$", "", RegexOptions.IgnoreCase).Trim();
        var m = Regex.Match(title, @"^(.+?)\s+[-–—]\s+(.+)$");
        if (!m.Success || topic) return (plainArtist, title, null);
        string left = m.Groups[1].Value.Trim(), right = m.Groups[2].Value.Trim();
        string a = Norm(plainArtist), l = Norm(left), r = Norm(right);
        bool Same(string x) => a.Length >= 2 && x.Length >= 2 && (x.Contains(a) || a.Contains(x));
        if (Same(l)) return (left, right, null);                        // « Artiste - Titre » chez l'artiste (ou sa chaîne VEVO)
        if (Same(r)) return (right, left, null);                        // « Titre - Artiste »
        if (VersionPart.IsMatch(right)) return (plainArtist, title, null);   // « Titre - Remastered 2011 » d'un lecteur web
        if (plainArtist.Length == 0 || video || ChannelName.IsMatch(artist)) return (left, right, (plainArtist, title));
        return (plainArtist, title, (left, right));                    // on ne sait pas : on garde ce que dit l'appli, et on essaie aussi l'autre lecture
    }

    async Task Tick()
    {
        if (_ticking || _mgr == null) return;
        _ticking = true;
        try
        {
            var session = PickSession();
            Regime();
            IdleListening();
            if (session == null)
            {
                _sessionMissingSince ??= DateTime.UtcNow;
                if (_playing && DateTime.UtcNow - _playClickedAt > TimeSpan.FromSeconds(2.5))
                { _clockPos = Current(); _clockRef = DateTime.UtcNow; _playing = false; Log($"session gone -> paused at {_clockPos:0.0}"); }
                // certaines applis retirent leur session pendant une pause : on attend un peu avant d'oublier le morceau
                if (DateTime.UtcNow - _sessionMissingSince > TimeSpan.FromSeconds(20) && _trackKey != "")
                {
                    Log("no media session any more");
                    _playing = false;
                    ForgetTrack();
                }
                return;
            }
            _sessionMissingSince = null;
            _session = session;

            var props = await Timed(session.TryGetMediaPropertiesAsync());
            if (props == null) { Log("media properties: no answer"); return; }
            string title = props?.Title ?? "";
            string artist = props?.Artist ?? "";
            if (artist.Length == 0) artist = props?.AlbumArtist ?? "";
            var (sa, st, alt) = SplitArtistTitle(artist, title, session.SourceAppUserModelId);
            artist = sa; title = st;
            string key = artist + "\u0001" + title;

            var info = session.GetPlaybackInfo();
            bool playing = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            double now = Current();

            // session sans titre (appel, appli qui ne publie qu'un état) : ce n'est pas un morceau. Les paroles d'avant
            // ne défilent pas sur son horloge ; elles s'effacent si elle reste sans titre plus d'une seconde et demie
            // (certaines applis passent un instant par un titre vide entre deux morceaux).
            if (title.Length == 0)
            {
                _noTitleSince ??= DateTime.UtcNow;
                if (_trackKey != "" && DateTime.UtcNow - _noTitleSince > TimeSpan.FromSeconds(1.5)) { Log("session without a title: lyrics cleared"); ForgetTrack(); }
                if (_trackKey == "") _playing = playing;
                return;
            }
            _noTitleSince = null;

            if (TitleText.Text != title || ArtistText.Text != artist) SetTrackText(title, artist);

            if (key != _trackKey && title.Length > 0)
            {
                Log($"new title: {artist} — {title} (app={session.SourceAppUserModelId})");
                _trackKey = key; _title = title; _artist = artist;
                _trackChangedAt = DateTime.UtcNow;
                // au lancement de l'appli, la chanson est déjà en cours : sa position est la bonne
                _guardActive = !_firstTrack; _firstTrack = false;
                _prevEnd = _duration; _durKnown = false;
                _clockPos = 0; _clockRef = DateTime.UtcNow; _duration = 0;
                _lastCoverCheck = DateTime.MinValue; // vérifie la pochette tout de suite
                SetTrackText(title, artist);
                // l'ancienne pochette s'efface tout de suite (certaines applis donnent la nouvelle à Windows avec retard)
                _oldCoverHash = _coverHash; _thumbMatched = "";
                if (_cover != null) { _coverHash = ""; SetCover(null); }
                _tr?.Stop(); _trSegs.Clear(); _alignKey = ""; _listenKey = "";
                _ = FetchLyrics(key, artist, title, alt);
            }
            else if (playing != _playing) { _clockPos = now; _clockRef = DateTime.UtcNow; if (playing) _playStartedAt = DateTime.UtcNow; Log($"playing={playing} pos={now:0.0}"); }
            _playing = playing;

            // certaines applis changent la pochette quelques secondes après le titre : on revérifie souvent au début
            // du morceau (toutes les 0,6 s pendant 10 s), puis toutes les 3 s, et on remplace dès qu'elle diffère
            double sinceTrack = (DateTime.UtcNow - _trackChangedAt).TotalSeconds;
            var every = sinceTrack < 6 ? TimeSpan.FromSeconds(0.25) : sinceTrack < 12 ? TimeSpan.FromSeconds(0.6) : TimeSpan.FromSeconds(3);
            if (props?.Thumbnail != null && DateTime.UtcNow - _lastCoverCheck > every)
            {
                _lastCoverCheck = DateTime.UtcNow;
                await LoadCover(props.Thumbnail, key);
            }

            var tl = session.GetTimelineProperties();
            if (tl != null && tl.EndTime.TotalSeconds > 1 &&
                (tl.LastUpdatedTime != _lastTimelineUpdate || tl.Position != _lastTimelinePos))
            {
                bool tsChanged = tl.LastUpdatedTime != _lastTimelineUpdate;
                _lastTimelineUpdate = tl.LastUpdatedTime; _lastTimelinePos = tl.Position;
                double age = (DateTimeOffset.Now - tl.LastUpdatedTime).TotalSeconds;
                double p = tl.Position.TotalSeconds;
                // on n'ajoute le temps écoulé que si l'horodatage est frais : sinon Windows a juste mis à jour la position
                // …et seulement si la lecture tournait déjà à ce moment-là : une position notée pendant la pause, puis relue à la reprise,
                // ferait sinon avancer les paroles trop tôt
                double playingFor = (DateTime.UtcNow - _playStartedAt).TotalSeconds;
                if (_playing && tsChanged && age >= 0 && age < 3) p += Math.Min(age, playingFor);
                double sinceChange = (DateTime.UtcNow - _trackChangedAt).TotalSeconds;
                bool justSeeked = DateTime.UtcNow - _seekedAt < TimeSpan.FromSeconds(1.5) && Math.Abs(p - _seekTarget) > 3;
                bool stale = justSeeked || (_guardActive && sinceChange < 2.5 && p > sinceChange + 4) || p > tl.EndTime.TotalSeconds + 2;
                Log($"timeline pos={tl.Position.TotalSeconds:0.00} end={tl.EndTime.TotalSeconds:0} age={age:0.00} -> {p:0.00} clock={now:0.00} {(stale ? "IGNORED" : "")}");
                if (!stale)
                {
                    double end = (tl.EndTime - tl.StartTime).TotalSeconds;
                    bool oldEnd = !_durKnown && sinceChange < 5 && _prevEnd > 0 && Math.Abs(end - _prevEnd) < .6;
                    if (!oldEnd) { _duration = end; _durKnown = true; }
                    _clockPos = p; _clockRef = DateTime.UtcNow;
                }
            }

            if (DateTime.UtcNow - _lastLogPos > TimeSpan.FromSeconds(5))
            {
                _lastLogPos = DateTime.UtcNow;
                double perFrame = 1000.0 / Stopwatch.Frequency / Math.Max(1, _frames);
                Log($"time per frame (ms): hover={_tHover * perFrame:0.00} bars={_tBars * perFrame:0.00} karaoke={_tKara * perFrame:0.00}");
                _tHover = _tBars = _tKara = 0;
                Log($"state fps={_frames / 5} pos={Current():0.0} peak={_lastPeak:0.000} max={_peakMax:0.000} playing={_playing} line={_curIdx}/{_lines.Count} synced={_isSynced} fullScreen={_karaoke}");
                _frames = 0;
            }
        }
        catch (Exception ex) { Log("tick error: " + ex.Message); }
        finally { _ticking = false; PublishState(); }
    }

    DateTime? _noTitleSince;
    // plus de morceau suivi : titre, pochette et paroles s'effacent, l'écoute de Whisper s'arrête
    void ForgetTrack()
    {
        _trackKey = ""; _title = _artist = "";
        _clockPos = 0; _clockRef = DateTime.UtcNow; _duration = 0; _durKnown = false;
        _tr?.Stop(); _trSegs.Clear(); _alignKey = ""; _listenKey = "";
        SetTrackText("LyricSky", "");
        SetCover(null); _coverHash = "";
        SetMessage(Strings.WaitingForMusic);
        AutoHide();
    }

    // une appli peut laisser un appel Windows sans réponse quand elle retire sa session : jamais d'attente > 1,2 s
    static async Task<T?> Timed<T>(Windows.Foundation.IAsyncOperation<T> op, int ms = 1200)
    {
        var t = op.AsTask();
        if (await Task.WhenAny(t, Task.Delay(ms)) == t) return await t;
        try { op.Cancel(); } catch { }
        return default;
    }

    DateTime _playClickedAt = DateTime.MinValue;

    double Current() => _clockPos + (_playing ? (DateTime.UtcNow - _clockRef).TotalSeconds : 0);

    // Le fil de capture du son demande où en est la lecture : il lit une photo figée de l'état, publiée par le fil de
    // l'interface (à chaque tour et à chaque image), jamais les champs que l'interface est en train de modifier.
    sealed record PlayState(string Key, double Pos, DateTime At, bool Playing, double Dur);
    volatile PlayState _shared = new("", 0, DateTime.UtcNow, false, 0);
    void PublishState()
    {
        var st = _shared;
        if (st.Key != _trackKey || st.Pos != _clockPos || st.At != _clockRef || st.Playing != _playing || st.Dur != _duration)
            _shared = new(_trackKey, _clockPos, _clockRef, _playing, _duration);
    }
    (string key, double pos, bool playing, double dur) SharedNow()
    {
        var st = _shared;
        return (st.Key, st.Pos + (st.Playing ? (DateTime.UtcNow - st.At).TotalSeconds : 0), st.Playing, st.Dur);
    }

    async Task LoadCover(Windows.Storage.Streams.IRandomAccessStreamReference thumb, string key)
    {
        try
        {
            using var ras = await Timed(thumb.OpenReadAsync(), 2000);
            if (ras == null) return;
            using var s = ras.AsStreamForRead();
            var ms = new MemoryStream();
            await s.CopyToAsync(ms);
            if (ms.Length < 100 || key != _trackKey) return;
            string hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(ms.ToArray()));
            if (hash == _coverHash || hash == _thumbMatched) return; // même image : rien à faire
            if (hash == _oldCoverHash && (DateTime.UtcNow - _trackChangedAt).TotalSeconds < 8) return; // encore la pochette du morceau d'avant
            _coverHash = hash; _coverBytes = ms.ToArray();
            Log($"cover updated ({ms.Length / 1024} KB) for {_title}");
            ms.Position = 0;
            var bmp = new BitmapImage();
            bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.StreamSource = ms; bmp.EndInit(); bmp.Freeze();
            SetCover(bmp);
        }
        catch { }
    }

    // ---------- paroles ----------
    async Task FetchLyrics(string key, string artist, string title, (string artist, string title)? alt = null)
    {
        // aucune attente : toutes les sources sont interrogées en même temps, et les premières paroles synchronisées
        // trouvées s'affichent aussitôt. Quand la durée exacte du morceau est connue, on vérifie que c'est la bonne
        // version (single, remix, version d'album…) et on la remplace sinon. Les paroles retenues sont gardées sur le PC.
        var t0 = DateTime.UtcNow;
        SetMessage("");
        var cached = ReadLyricsCache(key);
        if (cached != null) { if (cached.Synced != null || cached.Instrumental || !Listen(key)) ApplyLyrics(key, cached, t0); return; }
        _ = SearchingLater(key);
        string cleanTitle = CleanTitle(title);
        string mainArtist = Regex.Split(artist, @"\s*(?:,|&| feat\.? | ft\.? | x )\s*", RegexOptions.IgnoreCase)[0].Trim();
        async Task<List<Lyrics>> Safe(Func<Task<List<Lyrics>>> f, string name = "")
        {
            var w = Stopwatch.StartNew();
            try { var r = await f(); Log($"lyrics: {name} answered in {w.Elapsed.TotalSeconds:0.0} s ({r.Count(x => x.Synced != null)} synced)"); return r; }
            catch (Exception ex) { Log($"lyrics: {name} failed after {w.Elapsed.TotalSeconds:0.0} s: {ex.Message}"); return new(); }
        }
        var tasks = new List<Task<List<Lyrics>>>();
        // au plus 5 demandes à LRCLIB par nouveau titre : 2 ou 3 directes (titre tel quel, titre nettoyé, autre lecture), 2 recherches
        var direct = new List<(string, string)> { (artist, title), (mainArtist, cleanTitle) };
        if (alt is { } other && other.artist.Length > 0 && other.title.Length > 0) direct.Add((other.artist, CleanTitle(other.title)));
        foreach (var (a, t) in direct.Distinct())
            if (a.Length > 0) tasks.Add(Safe(async () =>
            {
                var r = await GetJson($"https://lrclib.net/api/get?artist_name={U(a)}&track_name={U(t)}");
                return r is JsonElement el && el.ValueKind == JsonValueKind.Object ? new List<Lyrics> { ToLyrics(el) } : new();
            }, "lrclib get"));
        var queries = new List<string>();
        if (mainArtist.Length > 0) queries.Add($"track_name={U(cleanTitle)}&artist_name={U(mainArtist)}");
        queries.Add($"q={U((cleanTitle + " " + mainArtist).Trim())}");
        foreach (var q in queries) tasks.Add(Safe(async () =>
        {
            var r = await GetJson($"https://lrclib.net/api/search?{q}");
            return r is JsonElement arr && arr.ValueKind == JsonValueKind.Array ? arr.EnumerateArray().Select(ToLyrics).ToList() : new();
        }, "lrclib search"));

        var found = new List<Lyrics>(); Lyrics? shown = null;
        while (tasks.Count > 0)
        {
            var done = await Task.WhenAny(tasks); tasks.Remove(done);
            if (key != _trackKey) return;
            found.AddRange(done.Result);
            var best = BestLyrics(found, true);
            if (best != null && !SameLyrics(best, shown)) { ApplyLyrics(key, best, t0); shown = best; }
        }
        if (shown == null)
        {
            var any = BestLyrics(found, false);
            if (any == null || (any.Synced == null && !any.Instrumental))
            {
                // aucune base n'a les paroles minutées : l'appli les écoute elle-même
                if (Listen(key)) return;
            }
            if (any == null) { Log("no lyrics"); SetMessage(Strings.NoLyrics); AutoHide(); return; }
            ApplyLyrics(key, any, t0); shown = any;
        }
        // la durée du morceau arrive parfois quelques secondes après : alors on vérifie que c'est la bonne version
        for (int i = 0; i < 80 && !_durKnown && key == _trackKey; i++) await Task.Delay(100);
        if (key != _trackKey) return;
        var final = BestLyrics(found, false);
        if (final != null && !SameLyrics(final, shown)) { Log("lyrics closer to the song length replace the first ones"); ApplyLyrics(key, final, t0); }
        if (final != null && _durKnown) WriteLyricsCache(key, final);
    }

    // ---------- petite fenêtre animée et bords de l'écran ----------
    readonly EdgeGlow _edges = new(); readonly float[] _edgeBuf = new float[Spectrum.BandCount];
    Microsoft.Web.WebView2.Wpf.WebView2CompositionControl? _mini; bool _miniReady;
    void ShowToggles()
    {
        var on = new SolidColorBrush(Color.FromRgb(0xC3, 0x4B, 0xFF)); var off = new SolidColorBrush(Color.FromArgb(0xD0, 255, 255, 255));
        AnimButton.Foreground = _settings.Anim ? on : off; EdgeButton.Foreground = _settings.Edges ? on : off;
        ListenButton.Foreground = _settings.Listen ? on : off;
        ListenButton.Content = _settings.Listen ? "\uE767" : "\uE74F";   // haut-parleur, ou haut-parleur barré
        ListenButton.ToolTip = _settings.Listen ? Strings.ListenOn : Strings.ListenOff;
    }
    void Anim_Click(object s, RoutedEventArgs e)
    {
        _settings.Anim = !_settings.Anim; SaveSettings(); ShowToggles(); MiniRender();
        if (_settings.Anim) _ = StartMini(); else StopMini();
    }
    // Interrupteur de l'écoute du son du PC : coupée, aucune capture ne tourne (ni calage sur la voix, ni Whisper,
    // ni décor qui suit la musique). Retenu d'une fois sur l'autre.
    void Listen_Click(object s, RoutedEventArgs e)
    {
        _settings.Listen = !_settings.Listen; SaveSettings(); ShowToggles();
        _spec.Enabled = _settings.Listen;
        if (!_settings.Listen) { _spec.Stop(); _tr?.Stop(); _alignKey = ""; _listenKey = ""; Log("listening to the PC sound: off"); }
        else { Log("listening to the PC sound: on"); IdleListening(); }
    }
    void Edge_Click(object s, RoutedEventArgs e)
    {
        _settings.Edges = !_settings.Edges; SaveSettings(); ShowToggles();
        if (_settings.Edges && !_karaoke) { _edges.Show(); _spec.Start(); } else _edges.Hide();
    }
    async Task StartMini()
    {
        if (_karaoke || !File.Exists(HtmlPath)) return;
        try
        {
            Log("animated mini window: starting");
            MiniHost.Visibility = Visibility.Visible;   // le contrôle doit être affiché pour pouvoir démarrer
            if (_mini == null)
            {
                _mini = new Microsoft.Web.WebView2.Wpf.WebView2CompositionControl { DefaultBackgroundColor = System.Drawing.Color.Black };
                MiniHost.Children.Add(_mini);
                var env = await WebEnv("WebView2-mini");
                await _mini.EnsureCoreWebView2Async(env);
                var c = _mini.CoreWebView2!;
                LockDown(c);
                c.WebMessageReceived += (_, ev) =>
                {
                    if (!IsOurs(ev.Source)) return;
                    try
                    {
                        using var doc = JsonDocument.Parse(ev.WebMessageAsJson);
                        string a = doc.RootElement.GetProperty("a").GetString() ?? "";
                        if (a == "ready") { _miniReady = true; PushAll(); _spec.Start(); Log("animated mini window: ready"); }
                        else if (a == "log") Log("mini: " + doc.RootElement.GetProperty("v").GetString());
                        else if (a == "styles") KeepStyles(doc.RootElement);
                    }
                    catch { }
                };
            }
            _miniReady = false;
            MiniHost.Visibility = Visibility.Visible; Main.Visibility = Visibility.Collapsed;
            _mini.CoreWebView2!.Navigate(PageUrl() + "&mini=1");
        }
        catch (Exception ex) { Log("animated mini window unavailable: " + ex.Message); StopMini(); }
    }
    void StopMini()
    {
        _miniReady = false;
        try { _mini?.CoreWebView2?.Navigate("about:blank"); } catch { }
        MiniHost.Visibility = Visibility.Collapsed; Main.Visibility = Visibility.Visible;
    }

    // ---------- ce que l'écoute a le droit de prendre au processeur ----------
    // Plein écran : tout (c'est le spectacle). Petite fenêtre : seulement un calage court, avec le petit modèle et deux fils ;
    // jamais l'écriture de paroles à l'oreille (elle prenait la moitié du processeur pendant toute la chanson). Un jeu tourne :
    // plus rien du tout. Ce qui a été remis à plus tard est repris si l'affichage change pendant le même morceau.
    const int NoListening = 0, ShortAlign = 1, FullListening = 2;
    const int MiniSlices = 8;   // tranches écoutées au plus par morceau en petite fenêtre
    volatile int _regime = ShortAlign; bool _game; DateTime _gameCheck = DateTime.MinValue;
    string _wantListen = "", _wantAlign = ""; int _slices; double _listenFrom; readonly HashSet<string> _alignTried = new();
    void Regime()
    {
        if (DateTime.UtcNow - _gameCheck > TimeSpan.FromSeconds(5))
        {
            _gameCheck = DateTime.UtcNow; bool g = Game.Running(_karaoke);
            if (g != _game) { _game = g; Log(g ? "a game is running: no listening" : "no game any more: listening allowed"); }
        }
        int r = _karaoke ? FullListening : _game ? NoListening : ShortAlign;
        if (_tr != null) _tr.Light = r != FullListening;
        if (r == _regime) return;
        _regime = r;
        if (r != FullListening && _listenKey != "") { _wantListen = _listenKey; _listenKey = ""; _tr?.Stop(); }
        if (r == NoListening && _alignKey != "") { _wantAlign = _alignKey; _alignKey = ""; _tr?.Stop(); }
        if (_trackKey == "") return;
        if (r == FullListening && _wantListen == _trackKey && _listenKey == "") Listen(_trackKey);
        else if (r != NoListening && _wantAlign == _trackKey && _alignKey == "" && _isSynced) StartAlign(_trackKey);
    }

    // ---------- paroles à l'écoute (Whisper), pour les morceaux qu'aucune base n'a ----------
    Transcriber? _tr;
    readonly List<Transcriber.Seg> _trSegs = new(); string _listenKey = "";
    void StartTranscriber()
    {
        if (_tr != null || !Models.WhisperSupported || !Models.IsReady(Models.WhisperSmall)) return;
        var tr = new Transcriber();
        tr.Log = m => Dispatcher.BeginInvoke(() => Log(m));
        tr.Now = SharedNow;
        tr.Got = (key, segs) => Dispatcher.BeginInvoke(() => OnHeard(key, segs));
        tr.Failed = () => Dispatcher.BeginInvoke(() => { _alignKey = ""; _listenKey = ""; StartVoiceSync(); });
        tr.Sliced = key => Dispatcher.BeginInvoke(() => Sliced(key));
        _tr = tr;
        _spec.Raw += tr.Feed;
        tr.Load(Models.PathOf(Models.WhisperSmall), Models.IsReady(Models.WhisperTurbo) ? Models.PathOf(Models.WhisperTurbo) : null);
        DropVoiceSync();
    }
    bool Listen(string key)
    {
        if (_tr == null || !_tr.Ready || !_settings.Listen) return false;
        _wantListen = key;
        if (_regime != FullListening) return false;   // petite fenêtre : écrites plus tard, si le plein écran s'ouvre pendant ce morceau
        _listenFrom = Current();
        _trSegs.Clear(); _alignKey = ""; _listenKey = key;
        _tr.Start(key); _spec.Start();
        Log($"no synced lyrics online: listening to the song with Whisper ({_tr.Status})");
        SetMessage(Strings.Listening);
        return true;
    }
    // ---------- calage par les mots : les mots que Whisper entend sont retrouvés dans les paroles ----------
    string _alignKey = ""; readonly List<double> _alignDeltas = new(); HashSet<string> _alignDone = new(); string _alignSig = ""; int _alignWords, _alignConfirmed; double _alignPrev = double.NaN;
    // morceaux dont le calage est confirmé (avec l'empreinte des paroles) : gardés d'un lancement à l'autre, on ne les réécoute pas
    static readonly string AlignDonePath = AppInfo.Sub("aligned.json");
    void LoadAlignDone() { try { if (File.Exists(AlignDonePath)) _alignDone = JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(AlignDonePath)) ?? new(); } catch { } }
    string AlignId(string key) => key + "\u0001" + _alignSig;
    void StartAlign(string key)
    {
        if (_tr == null || !_tr.Ready || !_settings.Listen) return;
        _wantAlign = key;
        if (_regime == NoListening || (_regime == ShortAlign && _alignTried.Contains(AlignId(key)))) return;
        _slices = 0;
        _alignKey = key; _listenKey = ""; _alignDeltas.Clear(); _alignWords = 0; _alignConfirmed = 0; _alignPrev = double.NaN;
        _tr.Start(key, true); _spec.Start();
        Log($"word alignment: listening to {_title}");
    }
    // petite fenêtre : toujours rien de sûr après quelques tranches, on laisse les paroles comme elles sont
    void Sliced(string key)
    {
        if (key != _alignKey || _regime != ShortAlign || ++_slices < MiniSlices) return;
        Log("word alignment: not found, listening stopped"); _alignTried.Add(AlignId(key)); _alignKey = _wantAlign = ""; _tr?.Stop();
    }
    void Align(string key, List<Transcriber.Seg> segs)
    {
        if (key != _trackKey || key != _alignKey || !_isSynced) return;
        // chaque mot des paroles, avec son moment approximatif (réparti dans sa ligne quand la base ne donne que le début de ligne)
        var lyr = new List<(string w, double t)>();
        for (int i = 0; i < _lines.Count; i++)
        {
            var l = _lines[i]; double next = i + 1 < _lines.Count ? _lines[i + 1].Start : l.Start + 4;
            var ws = l.Words.Count > 0 ? l.Words.Select(w => w.Text).ToList() : l.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            double span = Math.Min(next - l.Start, 1.0 + ws.Count * .45);
            for (int k = 0; k < ws.Count; k++)
            {
                double t = l.Words.Count == ws.Count && l.Words[k].Start > 0 ? l.Words[k].Start : l.Start + span * k / Math.Max(1, ws.Count);
                string n = Norm(ws[k]); if (n.Length >= 3) lyr.Add((n, t));
            }
        }
        int heard = 0, known = 0;
        foreach (var sg in segs) foreach (var w in sg.Words)
        {
            string n = Norm(w.Text); if (n.Length < 3) continue; heard++;
            int before = _alignDeltas.Count;
            foreach (var (lw, lt) in lyr) if (lw == n && Math.Abs(w.Start - lt) < 10) _alignDeltas.Add(w.Start - lt);
            if (_alignDeltas.Count > before) known++;
        }
        if (known >= 3) _tr?.KeepLanguage(key);
        _alignWords += heard;
        if (_alignDeltas.Count < 6) { Log($"word alignment: {_alignWords} words heard, {_alignDeltas.Count} matched, not enough yet"); return; }
        // le décalage où le plus de mots tombent d'accord (à 0,15 s près), puis la médiane de ces mots-là
        double best = 0; int bestN = 0, second = 0;
        for (double d = -10; d <= 10; d += .05)
        {
            int c = _alignDeltas.Count(x => Math.Abs(x - d) <= .15);
            if (c > bestN) { if (Math.Abs(d - best) > .6) second = bestN; bestN = c; best = d; }
            else if (Math.Abs(d - best) > .6 && c > second) second = c;
        }
        var near = _alignDeltas.Where(x => Math.Abs(x - best) <= .3).OrderBy(x => x).ToList();
        double delta = near[near.Count / 2];
        // sûr si le pic domine nettement, ou s'il retombe au même endroit deux fois de suite (le rap répète des mots : des pics voisins existent)
        bool sure = (bestN >= 6 && bestN >= second * 2 + 1) || (OffsetOf(key) == 0 && bestN >= 10 && bestN >= second * 1.25 && Math.Abs(delta - _alignPrev) <= .15);   // un calage déjà trouvé ne change que sur une preuve nette
        _alignPrev = delta;
        double cur = OffsetOf(key);
        Log($"word alignment: {_alignWords} words heard, {bestN} agree on {delta:+0.00;-0.00;0} s (runner-up: {second}), current offset {cur:+0.00;-0.00;0} s: {(sure ? "sure" : "not sure yet")}");
        if (!sure) return;
        // corrigé tout de suite ; on écoute encore une tranche pour confirmer, puis on laisse le processeur tranquille
        if (Math.Abs(delta) >= .12) { SetOffset(cur + delta); _alignDeltas.Clear(); _alignConfirmed = 0; _alignPrev = double.NaN; return; }
        if (++_alignConfirmed >= 1)
        {
            Log("word alignment: confirmed");
            if (_alignDone.Count >= 2000) _alignDone.Clear();   // la liste ne grossit pas sans fin sur une très longue session
            _alignDone.Add(AlignId(key));
            try { Directory.CreateDirectory(AppInfo.DataDir); File.WriteAllText(AlignDonePath, JsonSerializer.Serialize(_alignDone)); } catch { }
            _alignKey = _wantAlign = ""; _tr?.Stop();
        }
    }

    void OnHeard(string key, List<Transcriber.Seg> segs)
    {
        if (key == _alignKey) { Align(key, segs); return; }
        if (key != _trackKey || key != _listenKey) return;   // une tranche finie après le calage ne remplace jamais les paroles
        // une tranche réécoutée (retour en arrière) remplace ce qui avait été entendu au même endroit
        double a = segs[0].Start, b = segs[^1].End;
        _trSegs.RemoveAll(x => x.End > a - .2 && x.Start < b + .2);
        _trSegs.AddRange(segs); _trSegs.Sort((x, y) => x.Start.CompareTo(y.Start));
        string T(double t) => $"{(int)(t / 60):00}:{t % 60:00.00}".Replace(',', '.');
        var lrc = string.Join("\n", _trSegs.Select(x => $"[{T(x.Start)}]" + string.Join(" ", x.Words.Select(w => $"<{T(w.Start)}>{w.Text}"))));
        var lines = ParseLrc(lrc);
        double off = OffsetOf(key); if (off != 0) MoveLines(lines, off);
        _message = ""; _isSynced = true; _lines = lines;
        BuildLyrics(); AutoShow(); _curIdx = int.MinValue;
        double heard = _trSegs[^1].End;
        Log($"lyrics by listening: {_lines.Count} lines up to {heard:0} s of {_duration:0} s");
        // le morceau a été entendu presque en entier : ses paroles sont gardées, la prochaine fois elles seront là dès le début
        if (_durKnown && _duration > 0 && _listenFrom < 15 && heard >= _duration * .8) WriteLyricsCache(key, new Lyrics(lrc, null, false, _duration, HeardSource));
    }

    async Task SearchingLater(string key)
    {
        await Task.Delay(1500);
        if (key == _trackKey && _lines.Count == 0 && _message.Length == 0) SetMessage(Strings.Searching);
    }

    // la meilleure version trouvée : synchronisée, de la durée du morceau si on la connaît
    Lyrics? BestLyrics(List<Lyrics> all, bool early)
    {
        double Gap(Lyrics l) => _durKnown && _duration > 0 ? (l.Duration > 0 ? Math.Abs(l.Duration - _duration) : 5) : 0;
        var synced = all.Where(l => l.Synced != null).OrderBy(Gap).FirstOrDefault();
        if (synced != null && (!_durKnown || Gap(synced) <= 8 || early)) return synced;
        var instr = all.FirstOrDefault(l => l.Instrumental);
        if (instr != null) return instr;
        if (synced != null) return synced;
        return early ? null : all.FirstOrDefault(l => l.Plain != null);
    }
    static bool SameLyrics(Lyrics? a, Lyrics? b) => a != null && b != null && a.Synced == b.Synced && a.Plain == b.Plain && a.Instrumental == b.Instrumental;

    void ApplyLyrics(string key, Lyrics found, DateTime t0)
    {
        if (found.Instrumental && found.Synced == null) { SetMessage(Strings.Instrumental); AutoHide(); return; }
        var lines = found.Synced != null ? ParseLrc(found.Synced) : new List<Line>();
        _message = "";
        if (lines.Count > 0) { _isSynced = true; double off = OffsetOf(key); if (off != 0) { MoveLines(lines, off); Log($"saved offset: {off:+0.00;-0.00} s"); } _lines = lines; }
        else
        {
            _isSynced = false;
            _lines = (found.Plain ?? "").Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).Select(x => new Line { Text = x }).ToList();
        }
        Log($"lyrics: {_lines.Count} lines in {(DateTime.UtcNow - t0).TotalSeconds:0.0} s, synced={_isSynced} source={found.Source}, {found.Duration:0} s version for a {(_durKnown ? _duration : 0):0} s song");
        BuildLyrics();
        Push(new { t = "off", v = OffsetOf(key), show = false });
        if (_lines.Count == 0) { SetMessage(Strings.NoLyrics); AutoHide(); return; }
        AutoShow();
        _curIdx = int.MinValue;
        // paroles venues d'une base en ligne : Whisper écoute les mots chantés pour vérifier qu'elles tombent pile dessus
        _alignSig = found.Synced == null ? "" : Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(found.Synced)), 0, 6);
        if (_isSynced && !IsHeard(found.Source) && !_alignDone.Contains(AlignId(key))) StartAlign(key);
    }

    // paroles déjà trouvées : gardées sur le PC, elles s'affichent sans aucune attente la fois suivante
    // (les 3 000 morceaux les plus récents : le reste est effacé au démarrage)
    static readonly string LyricsCacheDir = AppInfo.Sub("lyrics");
    static void PruneLyricsCache()
    {
        _ = Task.Run(() =>
        {
            try
            {
                if (!Directory.Exists(LyricsCacheDir)) return;
                foreach (var f in new DirectoryInfo(LyricsCacheDir).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Skip(3000)) f.Delete();
            }
            catch { }
        });
    }
    static string CachePath(string key) => Path.Combine(LyricsCacheDir, Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(key))) + ".json");
    Lyrics? ReadLyricsCache(string key)
    {
        try { var f = CachePath(key); return File.Exists(f) ? JsonSerializer.Deserialize<Lyrics>(File.ReadAllText(f)) is Lyrics l ? l with { Source = l.Source + " (cached)" } : null : null; }
        catch { return null; }
    }
    void WriteLyricsCache(string key, Lyrics l)
    {
        try { Directory.CreateDirectory(LyricsCacheDir); File.WriteAllText(CachePath(key), JsonSerializer.Serialize(l)); } catch { }
    }

    // ---------- décalage des paroles, réglé à la main et gardé pour chaque morceau ----------
    static readonly string OffsetsPath = AppInfo.Sub("offsets.json");
    Dictionary<string, double>? _offsets;
    double OffsetOf(string key)
    {
        if (_offsets == null)
        {
            try { _offsets = File.Exists(OffsetsPath) ? JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(OffsetsPath)) : null; } catch { }
            _offsets ??= new();
        }
        return _offsets.TryGetValue(key, out var v) ? v : 0;
    }
    static void MoveLines(List<Line> lines, double d)
    {
        foreach (var l in lines) { l.Start += d; foreach (var w in l.Words) { w.Start += d; w.End += d; } }
    }
    void SetOffset(double now)
    {
        if (!_isSynced || _lines.Count == 0 || _trackKey.Length == 0) return;
        double old = OffsetOf(_trackKey); now = Math.Round(now, 2);
        MoveLines(_lines, now - old);
        if (now == 0) _offsets!.Remove(_trackKey); else _offsets![_trackKey] = now;
        try { Directory.CreateDirectory(AppInfo.DataDir); File.WriteAllText(OffsetsPath, JsonSerializer.Serialize(_offsets)); } catch { }
        Log($"voice alignment: lyrics shifted by {now:+0.00;-0.00;0} s for {_title}");
        BuildLyrics();
        Push(new { t = "off", v = now, show = false });   // recalage discret : pas de message à l'écran
    }

    // ---------- calage automatique sur la voix ----------
    VoiceSync? _vs;
    DateTime _vsPauseUntil = DateTime.MinValue; string _vsGateKey = "";
    double _vsCand = double.NaN, _vsCandHeard; string _vsCandKey = "";
    // Kim Vocal 2, plus précis, sert dès qu'il est là ; sinon (pas encore téléchargé, ou qui ne se charge pas),
    // le modèle de voix inclus (Spleeter).
    // Le calage par les mots (Whisper) est bien plus sûr : quand il est là, ce réseau n'est pas chargé, son réglage serait ignoré.
    void StartVoiceSync() => _ = StartVoiceSyncAsync();
    void DropVoiceSync()
    {
        var vs = _vs; if (vs == null || _tr?.Ready != true) return;
        _vs = null; _spec.Raw -= vs.Feed; vs.Dispose();
    }
    async Task StartVoiceSyncAsync()
    {
        if (_tr?.Ready == true) return;
        if (Models.IsReady(Models.KimVocal2) && await UseModel(Models.PathOf(Models.KimVocal2), true)) return;
        string spl = Path.Combine(AppDir, "vocals.onnx");
        if (File.Exists(spl)) await UseModel(spl, false); else Log("voice alignment: vocals.onnx is missing");
    }

    // ---------- modèles de voix : ceux qui manquent sont téléchargés seuls, en arrière-plan ----------
    // L'installeur les télécharge d'habitude ; il en manque avec la version portable, ou si Internet manquait à l'installation.
    // Rien n'est demandé : une petite ligne discrète (qui ne prend pas la souris) montre l'avancement dans la fenêtre,
    // chaque modèle sert dès qu'il est arrivé, et un échec est réessayé plus tard (le téléchargement reprend là où il
    // s'était arrêté), puis au prochain lancement.
    async Task KeepModelsReady()
    {
        await Task.Delay(TimeSpan.FromSeconds(20));   // le démarrage et le premier morceau passent d'abord
        var wait = TimeSpan.FromMinutes(2);
        var refused = new HashSet<ModelFile>();   // fichier faux à la source (taille, empreinte) : plus d'essai avant le prochain lancement
        while (!_closing)
        {
            var missing = Models.All.Where(m => !Models.IsReady(m) && !refused.Contains(m)).ToList();
            if (missing.Count == 0) return;
            long total = missing.Sum(m => m.Bytes), done = 0;
            bool failed = false;
            foreach (var m in missing)
            {
                long before = done;
                ShowModelsProgress((double)before / total);
                try
                {
                    // le téléchargement tourne hors du fil de l'interface : la fenêtre et le plein écran restent fluides
                    await Task.Run(() => Models.Download(m, got => Dispatcher.BeginInvoke(() => ShowModelsProgress((double)(before + got) / total)), CancellationToken.None));
                    Log($"voice models: {m.Name} downloaded and verified");
                    ModelArrived(m);
                }
                catch (InvalidDataException ex) { refused.Add(m); Log($"voice models: {m.Name}: {ex.Message}"); }
                catch (Exception ex) { failed = true; Log($"voice models: {m.Name}: {ex.Message}"); }
                done += m.Bytes;
            }
            DownloadText.Visibility = Visibility.Collapsed;
            if (!failed) return;
            Log($"voice models: next try in {wait.TotalMinutes:0} min");
            await Task.Delay(wait);
            wait = TimeSpan.FromMinutes(Math.Min(wait.TotalMinutes * 2, 60));
        }
    }
    void ShowModelsProgress(double f)
    {
        DownloadText.Text = string.Format(Strings.Downloading, (int)Math.Clamp(f * 100, 0, 99));
        DownloadText.Visibility = Visibility.Visible;
    }
    // un modèle arrivé sert tout de suite, sans relancer l'appli
    void ModelArrived(ModelFile m)
    {
        if (m == Models.KimVocal2) _ = StartVoiceSyncAsync();
        else if (m == Models.WhisperSmall) StartTranscriber();
        else if (m == Models.WhisperTurbo) _tr?.OfferFull(Models.PathOf(m));
    }

    async Task<bool> UseModel(string path, bool mdx)
    {
        VoiceSync vs;
        try { vs = await Task.Run(() => new VoiceSync(path, mdx)); }
        catch (Exception ex) { Log($"voice alignment: {(mdx ? "Kim Vocal 2" : "Spleeter")} unavailable: {ex.Message}"); return false; }
        if (_tr?.Ready == true) { vs.Dispose(); return true; }   // Whisper est arrivé pendant le chargement
        vs.Log = m => Dispatcher.BeginInvoke(() => Log(m));
        vs.Now = SharedNow;
        vs.ChunkDone = k => Dispatcher.BeginInvoke(() => AutoAlign(k));
        // l'écoute se met en pause quand le réglage est trouvé ; à chaque nouveau morceau elle repart
        vs.Active = () =>
        {
            if (_trackKey != _vsGateKey) { _vsGateKey = _trackKey; _vsPauseUntil = DateTime.MinValue; }
            return _regime != NoListening && DateTime.UtcNow >= _vsPauseUntil;
        };
        var old = _vs;
        if (old != null) { _spec.Raw -= old.Feed; old.Dispose(); }   // libéré dès que l'analyse en cours est finie
        _vs = vs; _vsPauseUntil = DateTime.MinValue;
        _spec.Raw += vs.Feed;
        _spec.Start();
        Log(_spec.Running ? $"voice alignment: ready, with {vs.Name}" : "voice alignment: sound capture unavailable: " + _spec.Error);
        return true;
    }
    void AutoAlign(string key)
    {
        if (_vs == null || key != _trackKey || !_isSynced || _lines.Count == 0) return;
        if (_tr != null && _tr.Ready) return;   // le calage par les mots (Whisper) est bien plus sûr : il a la main
        var t = _vs.Get(key); if (t == null) return;
        double cur = OffsetOf(key);
        var lines = _lines.Where(l => l.Text.Length > 0 && l.Text != "♪")
                          .Select(l => (l.Start - cur, l.Text.Count(char.IsLetterOrDigit))).ToList();
        var fit = _vs.Solve(t, lines, cur);
        if (fit == null) return;
        // un réglage n'est retenu que s'il gagne nettement sur tous les autres (sinon : chanson trop ambiguë, on ne touche à rien),
        // et qu'il se confirme sur au moins 12 s d'écoute de plus
        bool good = fit.Score >= 0.4 && fit.Margin >= 0.12;
        string verdict;
        if (!good)
        {
            verdict = "not sure yet";
            // toujours ambigu après une minute : on laisse souffler le PC une minute avant de réessayer
            if (fit.Heard >= 60 * VoiceSync.PerSec) { _vsPauseUntil = DateTime.UtcNow.AddSeconds(60); verdict += ", listening paused for 60 s"; }
        }
        else if (Math.Abs(fit.Best - cur) < 0.15)
        {
            verdict = "already aligned"; _vsCand = double.NaN;
            // réglage confirmé : on arrête d'écouter 45 s, puis on revérifie sur un petit passage
            if (fit.Heard >= 20 * VoiceSync.PerSec) { _vsPauseUntil = DateTime.UtcNow.AddSeconds(45); verdict += ", listening paused for 45 s"; }
        }
        else if (_vsCandKey == key && !double.IsNaN(_vsCand) && Math.Abs(fit.Best - _vsCand) <= 0.25)
        {
            if (fit.Heard - _vsCandHeard >= 12 * VoiceSync.PerSec && fit.Score - fit.AtCurrent >= 0.04) { verdict = "realigned"; _vsCand = double.NaN; SetOffset(fit.Best); }
            else verdict = "to be confirmed";
        }
        else { verdict = "to be confirmed"; _vsCand = fit.Best; _vsCandKey = key; _vsCandHeard = fit.Heard; }
        Log($"voice alignment ({_vs.Name}): {fit.Heard / VoiceSync.PerSec} s heard, best {fit.Best:+0.00;-0.00;0} s (score {fit.Score:0.00}, margin {fit.Margin:0.00}, at current offset {fit.AtCurrent:0.00}), current {cur:+0.00;-0.00;0} s: {verdict}");
    }
    record Lyrics(string? Synced, string? Plain, bool Instrumental, double Duration, string Source = "lrclib");
    // source des paroles écrites par Whisper ; « écoute » : nom donné par les versions précédentes, encore dans le cache
    const string HeardSource = "heard";
    static bool IsHeard(string source) => source.StartsWith(HeardSource) || source.StartsWith("écoute");

    static string Norm(string s) => Regex.Replace(s.ToLowerInvariant(), @"[^\p{L}\p{N}]+", "");

    static Lyrics ToLyrics(JsonElement el)
    {
        string? S(string n) => el.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String && v.GetString()!.Trim().Length > 0 ? v.GetString() : null;
        bool instr = el.TryGetProperty("instrumental", out var i) && i.ValueKind == JsonValueKind.True;
        double dur = el.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : 0;
        return new Lyrics(S("syncedLyrics"), S("plainLyrics"), instr, dur);
    }

    // Un service qui répond 429 (trop de demandes) ou 503 dit combien de temps attendre (Retry-After) :
    // on ne lui demande plus rien d'ici là. LRCLIB l'exige de ses clients.
    static readonly Dictionary<string, DateTime> BlockedUntil = new();
    static async Task<JsonElement?> GetJson(string url)
    {
        string host = new Uri(url).Host;
        lock (BlockedUntil) if (BlockedUntil.TryGetValue(host, out var until) && DateTime.UtcNow < until) return null;
        using var resp = await Http.GetAsync(url);
        if (resp.StatusCode is System.Net.HttpStatusCode.TooManyRequests or System.Net.HttpStatusCode.ServiceUnavailable)
        {
            var ra = resp.Headers.RetryAfter;
            var wait = ra?.Delta ?? (ra?.Date is DateTimeOffset d ? d - DateTimeOffset.UtcNow : TimeSpan.FromSeconds(60));
            wait = TimeSpan.FromSeconds(Math.Clamp(wait.TotalSeconds, 1, 3600));
            lock (BlockedUntil) BlockedUntil[host] = DateTime.UtcNow + wait;
            Log($"{host} asks to wait {wait.TotalSeconds:0} s");
            return null;
        }
        if (!resp.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    // Nouvelle version ? Une fois par jour, on lit la dernière version publiée sur GitHub et on propose d'ouvrir sa page.
    // Rien n'est téléchargé ni lancé par l'appli.
    async Task CheckForUpdate()
    {
        // version 0.0.0 : construction d'essai (lancée à la main dans le workflow) ; elle ne propose jamais de mise à jour
        if (!AppInfo.RepoConfigured || AppInfo.Version.Major + AppInfo.Version.Minor + Math.Max(0, AppInfo.Version.Build) == 0
            || DateTime.UtcNow - _settings.LastUpdateCheck < TimeSpan.FromDays(1)) return;
        try
        {
            _settings.LastUpdateCheck = DateTime.UtcNow; SaveSettings();
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{AppInfo.Repo}/releases/latest");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var resp = await Http.SendAsync(req);
            if (!resp.IsSuccessStatusCode) return;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            string tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
            string page = doc.RootElement.GetProperty("html_url").GetString() ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V').Split('-')[0], out var latest) || latest <= AppInfo.Version) return;
            if (tag == _settings.SkippedVersion || !page.StartsWith(AppInfo.RepoUrl + "/releases/", StringComparison.OrdinalIgnoreCase)) return;
            var answer = MessageBox.Show(this, string.Format(Strings.UpdatePrompt, tag.TrimStart('v', 'V'), AppInfo.VersionText),
                Strings.UpdateTitle, MessageBoxButton.YesNo, MessageBoxImage.Information);
            if (answer == MessageBoxResult.Yes) Process.Start(new ProcessStartInfo(page) { UseShellExecute = true });
            else { _settings.SkippedVersion = tag; SaveSettings(); }
        }
        catch (Exception ex) { Log("update check: " + ex.Message); }
    }

    static string U(string s) => Uri.EscapeDataString(s);

    static string CleanTitle(string t)
    {
        // pour la recherche : sans parenthèses ni crochets, sans « - Remastered 2011 » et sans les artistes invités
        string full = t.Trim();
        t = Regex.Replace(t, @"\s*[\(\[【][^\)\]】]*[\)\]】]", "");
        t = Regex.Replace(t, @"\s+[-–—]\s+.*$", "");
        t = Regex.Replace(t, @"\s+(feat\.?|ft\.?)\s+.*$", "", RegexOptions.IgnoreCase);
        t = t.Trim();
        return t.Length > 0 ? t : full;
    }

    static double ParseTime(string m, string s) =>
        int.Parse(m) * 60 + double.Parse(s.Replace(':', '.'), System.Globalization.CultureInfo.InvariantCulture);

    static readonly Regex LineTag = new(@"\[(\d+):(\d+(?:[.:]\d+)?)\]");
    static readonly Regex WordTag = new(@"<(\d+):(\d+(?:[.:]\d+)?)>");

    static List<Line> ParseLrc(string lrc)
    {
        var res = new List<Line>();
        foreach (var raw in lrc.Split('\n'))
        {
            var ms = LineTag.Matches(raw);
            if (ms.Count == 0) continue;
            string body = LineTag.Replace(raw, "").Trim();
            if (Regex.IsMatch(body, @"^(作词|作曲|编曲|制作人|制作|词|曲|混音|母带|录音|和声|吉他|贝斯|鼓|监制|出品|OP|SP)\s*[:：]")) continue;
            foreach (Match m in ms)
            {
                var ln = new Line { Start = ParseTime(m.Groups[1].Value, m.Groups[2].Value) };
                if (WordTag.IsMatch(body))
                {
                    var parts = WordTag.Split(body);
                    double t = ln.Start;
                    for (int i = 0; i < parts.Length; i++)
                    {
                        if (i % 3 == 1) { t = ParseTime(parts[i], parts[i + 1]); i++; continue; }
                        foreach (var w in parts[i].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                            ln.Words.Add(new Word { Text = w, Start = t, End = -1 });
                    }
                    ln.Text = string.Join(" ", ln.Words.Select(w => w.Text));
                }
                else ln.Text = body;
                res.Add(ln);
            }
        }
        res.Sort((a, b) => a.Start.CompareTo(b.Start));
        var clean = new List<Line>();
        foreach (var l in res)
        {
            if (l.Text.Length == 0) { if (clean.Count > 0 && clean[^1].Text != "♪") clean.Add(new Line { Start = l.Start, Text = "♪" }); continue; }
            clean.Add(l);
        }
        while (clean.Count > 0 && clean[^1].Text == "♪") clean.RemoveAt(clean.Count - 1);

        for (int i = 0; i < clean.Count; i++)
        {
            var ln = clean[i];
            double next = i + 1 < clean.Count ? clean[i + 1].Start : ln.Start + 6;
            double gap = Math.Max(0.3, next - ln.Start);
            if (ln.Words.Count > 0)
            {
                for (int w = 0; w < ln.Words.Count; w++)
                    ln.Words[w].End = w + 1 < ln.Words.Count ? ln.Words[w + 1].Start : Math.Min(next, ln.Words[w].Start + 1.2);
                continue;
            }
            var words = ln.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            int chars = words.Sum(w => w.Length + 1);
            double sung = Math.Min(gap * 0.95, chars / 11.0 + 0.5);
            double t = ln.Start;
            foreach (var w in words)
            {
                double d = sung * (w.Length + 1) / chars;
                ln.Words.Add(new Word { Text = w, Start = t, End = t + d });
                t += d;
            }
        }
        return clean;
    }

    // ---------- affichage : ligne en cours + ligne suivante ----------
    const double LyricSize = 20;
    const double RowH = 27; // hauteur fixe d'une rangée de texte
    static readonly System.Windows.Media.Effects.DropShadowEffect Shadow = MakeShadow();
    static System.Windows.Media.Effects.DropShadowEffect MakeShadow()
    { var e = new System.Windows.Media.Effects.DropShadowEffect { ShadowDepth = 0, BlurRadius = 6, Opacity = 0.55 }; e.Freeze(); return e; }

    void SetMessage(string msg)
    {
        _message = msg; _lines = new(); _isSynced = false; _curIdx = int.MinValue;
        RenderMessage();
    }

    void RenderMessage()
    {
        _shownWidth = LyricsArea.ActualWidth; _shownHeight = LyricsArea.ActualHeight;
        double width = Math.Max(50, LyricsArea.ActualWidth);
        LyricsStack.Children.Clear();
        LyricsStack.Width = width;
        LyricsStack.Children.Add(new TextBlock { Text = _message, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap });
        Scroll.BeginAnimation(TranslateTransform.YProperty, null);
        Scroll.Y = 0;
        ClearStage(); // en plein écran le message est redessiné au centre à l'image suivante
        if (_lines.Count == 0) PushLyrics();
    }

    // seules les lignes visibles existent à l'écran (plus de liste géante)
    void BuildLyrics() { _curIdx = int.MinValue; _shownHover = !_hover; ClearStage(); _hueBase = Math.Abs(_trackKey.GetHashCode() % 360); PushLyrics(); }

    bool _shownHover; double _shownWidth, _shownHeight;

    // Rythme de l'affichage : à chaque image tant que quelque chose bouge ; au repos (pause, ou fenêtre réduite), quelques
    // passages par seconde suffisent pour voir arriver la souris ou la reprise, et la carte graphique n'a plus rien à faire.
    readonly DispatcherTimer _idle = new(DispatcherPriority.Render); bool _paced;
    void Pace()
    {
        bool min = !_karaoke && WindowState == WindowState.Minimized;
        bool rest = !_karaoke && !_edges.On && !_miniReady && (min || _game || (!_playing && !_hover && _barH.All(h => h < 4.05)));
        if (rest)
        {
            var every = TimeSpan.FromMilliseconds(min ? 200 : 33);
            if (_idle.Interval != every) _idle.Interval = every;
        }
        if (rest != _paced) return;
        _paced = !rest;
        if (rest) { CompositionTarget.Rendering -= OnFrame; _idle.Start(); }
        else { _idle.Stop(); CompositionTarget.Rendering += OnFrame; }
    }

    DateTime _lastFrame = DateTime.UtcNow;
    void OnFrame(object? s, EventArgs e) { Frame(e); Pace(); }
    void Frame(EventArgs e)
    {
        PublishState();
        if (_karaoke ? _kWin?.WindowState == WindowState.Minimized : WindowState == WindowState.Minimized) return;
        // Windows peut appeler ceci plusieurs fois pour la même image : on ne travaille (et on ne compte) qu'une fois par image
        // petite fenêtre : 60 à 80 images par seconde suffisent (une image sur deux sur un écran 144 Hz), comme avant en pratique
        if (e is RenderingEventArgs re)
        {
            if (re.RenderingTime == _lastRenderTime) return;
            if (!_karaoke && !_miniReady && !_edges.On && (re.RenderingTime - _lastRenderTime).TotalMilliseconds is > 0 and < 12) return;
            _lastRenderTime = re.RenderingTime;
        }
        var nowF = DateTime.UtcNow; double dt = Math.Clamp((nowF - _lastFrame).TotalSeconds, 0, 0.1); _lastFrame = nowF;
        _frames++;
        long t0 = Stopwatch.GetTimestamp();
        if (!_webMode) UpdateHover();
        long t1 = Stopwatch.GetTimestamp();
        UpdateBars(dt);
        long t2 = Stopwatch.GetTimestamp();
        _tHover += t1 - t0; _tBars += t2 - t1;
        PlayButton.Content = _playing ? "" : "";
        if (_hover) UpdateSeekBar();
        if (_edges.On) { _spec.Read(_edgeBuf, out _, out _, out _, out int kk); _edges.Frame(dt, _edgeBuf, kk, _level, _playing); }
        if (_webMode) { WebFrame(); return; }
        if (_miniReady && !_karaoke) WebFrame();
        if (_karaoke) { long t3 = Stopwatch.GetTimestamp(); KaraokeFrame(dt); _tKara += Stopwatch.GetTimestamp() - t3; return; }
        if (_lines.Count == 0)
        {
            // le message suit la taille de la zone (changement de mode, redimensionnement)
            if (Math.Abs(LyricsArea.ActualWidth - _shownWidth) > 0.5 || Math.Abs(LyricsArea.ActualHeight - _shownHeight) > 0.5) RenderMessage();
            return;
        }
        double pos = Current();

        int idx;
        if (_isSynced)
        {
            idx = -1;
            for (int i = 0; i < _lines.Count; i++) { if (_lines[i].Start <= pos) idx = i; else break; }
        }
        else
        {
            double frac = _duration > 0 ? Math.Clamp(pos / _duration, 0, 0.999) : 0;
            idx = (int)(frac * _lines.Count);
        }

        bool layoutChanged = _hover != _shownHover || Math.Abs(LyricsArea.ActualWidth - _shownWidth) > 0.5 || Math.Abs(LyricsArea.ActualHeight - _shownHeight) > 0.5;
        if (idx != _curIdx || layoutChanged)
        {
            bool slide = idx == _curIdx + 1 && !layoutChanged && _curIdx >= 0;
            _curIdx = idx;
            ShowLines(idx, slide);
        }
        if (_isSynced && idx >= 0) PaintKaraoke(_lines[idx], pos);
    }

    FrameworkElement MakeLine(Line ln, bool current)
    {
        var tb = new TextBlock
        {
            FontSize = LyricSize, FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight, LineHeight = RowH,
            Foreground = Brushes.White,
        };
        if (current && _isSynced && ln.Words.Count > 0)
        {
            var marks = new Brush[ln.Words.Count];
            for (int i = 0; i < ln.Words.Count; i++)
            {
                // chaque mot est composé avec sa propre couleur repère, pour retrouver ensuite ses morceaux dans le dessin
                marks[i] = Freeze(new SolidColorBrush(Color.FromArgb(255, 1, (byte)(i >> 8), (byte)i)));
                ln.Words[i].Ink = null; ln.Words[i].Paint = Dim;
                tb.Inlines.Add(new Run(ln.Words[i].Text + (i + 1 < ln.Words.Count ? " " : "")) { Foreground = marks[i] });
            }
            foreach (var w in ln.Words) w.Ink = new();
            return new SungLine(tb, marks, Shadow, (i, d) => { var w = ln.Words[i]; d.ForegroundBrush = w.Paint; w.Ink!.Add(d); }) { Margin = new Thickness(0, 0, 0, 3) };
        }
        tb.Text = ln.Text.Length == 0 ? " " : ln.Text;
        tb.Margin = new Thickness(0, 0, 0, 3); tb.Effect = Shadow;
        return tb;
    }

    // la ligne en cours en haut, puis les suivantes tant qu'elles tiennent en entier
    void ShowLines(int idx, bool slide)
    {
        _shownHover = _hover; _shownWidth = LyricsArea.ActualWidth; _shownHeight = LyricsArea.ActualHeight;
        double width = Math.Max(50, LyricsArea.ActualWidth);
        LyricsStack.Width = width;
        double avail = LyricsArea.ActualHeight - (_hover ? 46 : 0);
        LyricsStack.Children.Clear();
        Scroll.BeginAnimation(TranslateTransform.YProperty, null);
        Scroll.Y = 0;

        // glissement : l'ancienne ligne reste un instant en haut puis remonte en s'effaçant
        double prevH = 0;
        if (slide && idx - 1 >= 0)
        {
            var prev = MakeLine(_lines[idx - 1], false);
            prev.Measure(new Size(width, double.PositiveInfinity));
            prevH = prev.DesiredSize.Height;
            LyricsStack.Children.Add(prev);
            prev.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(300)));
        }

        int first = Math.Max(idx, 0);
        double used = 0;
        for (int i = first, k = 0; i < _lines.Count && k < 40; i++, k++)
        {
            bool current = i == idx;
            var tb = MakeLine(_lines[i], current);
            tb.Measure(new Size(width, double.PositiveInfinity));
            double h = tb.DesiredSize.Height;
            if (k > 0 && used + h - 3 > avail)
            {
                // la ligne ne tient pas en entier : on montre ses premières rangées, la fin viendra quand elle sera en cours
                int rows = (int)Math.Floor((avail - used) / RowH);
                if (rows >= 1)
                {
                    tb.MaxHeight = rows * RowH;
                    int dist0 = idx < 0 ? k + 1 : k;
                    tb.Opacity = Math.Max(0.3, 0.62 - 0.06 * (dist0 - 1));
                    LyricsStack.Children.Add(tb);
                    used += rows * RowH;
                }
                break;
            }
            used += h;
            int dist = idx < 0 ? k + 1 : k;
            double target = dist == 0 ? 1 : Math.Max(0.3, 0.62 - 0.06 * (dist - 1));
            if (slide)
            {
                double from = dist == 0 ? 0.62 : Math.Max(0.3, 0.62 - 0.06 * dist);
                tb.Opacity = target;
                tb.BeginAnimation(OpacityProperty, new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(320)));
            }
            else tb.Opacity = target;
            LyricsStack.Children.Add(tb);
        }

        Log($"display line={idx} area={LyricsArea.ActualWidth:0}x{LyricsArea.ActualHeight:0} available={avail:0} used={used:0} lines={LyricsStack.Children.Count} slide={slide} window={ActualWidth:0}x{ActualHeight:0} hover={_hover}");
        if (slide && prevH > 0)
            Scroll.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, -prevH, TimeSpan.FromMilliseconds(320))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    // ---------- plein écran façon karaoké ----------
    // Deux lignes seulement, en très grand au centre : celle qu'on chante et la suivante en attente.
    // Chaque mot se colore au moment où il est chanté (dégradé violet → rose → orange le long de la ligne),
    // grossit un instant avec un halo, et à chaque changement la ligne suivante monte prendre la place.
    const double KFont = 80;       // taille du texte pour un écran 1920 × 1080, mise à l'échelle
    const double KAnchor = 0.46;   // hauteur du milieu de la ligne chantée
    static readonly Color KDimColor = Color.FromArgb(0x58, 0xFF, 0xFF, 0xFF);
    static readonly Brush KDim = Freeze(new SolidColorBrush(KDimColor));
    static readonly Brush KNext = Freeze(new SolidColorBrush(Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF))); // ligne en attente

    // Couleurs : un arc-en-ciel qui avance. Chaque ligne couvre un morceau de l'arc-en-ciel, la suivante est décalée,
    // et la couleur de départ dépend de la chanson. Les lumières autour suivent la couleur de la ligne chantée.
    double _hueBase, _accentHue = -1;
    readonly SolidColorBrush _accent = new(Colors.White);
    double LineHue(int line) => (_hueBase + line * 26) % 360;

    static Color Hsv(double h, double s, double v, byte a = 255)
    {
        h = ((h % 360) + 360) % 360;
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        var (r, g, b) = h < 60 ? (c, x, 0d) : h < 120 ? (x, c, 0d) : h < 180 ? (0d, c, x) : h < 240 ? (0d, x, c) : h < 300 ? (x, 0d, c) : (c, 0d, x);
        return Color.FromArgb(a, (byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }

    FrameworkElement? _kPanel; TranslateTransform? _kMove;
    int _kLine = -2; double _kNextTop; string _kShownMsg = "";

    void ClearStage() { KStage.Children.Clear(); _cues.Clear(); _kPanel = null; _kMove = null; _kLine = -2; _kShownMsg = ""; }

    void KaraokeFrame(double dt)
    {
        double w = KStage.ActualWidth, h = KStage.ActualHeight;
        if (w < 10 || h < 10) return;
        double pos = Current();

        // le fond respire avec la musique, la ligne du bas suit l'avancement de la chanson
        KBgScale.ScaleX = KBgScale.ScaleY = 1.06 + 0.05 * _beat;
        KProgress.Width = _duration > 0 ? w * Math.Clamp(pos / _duration, 0, 1) : 0;
        if (Math.Abs(w - _fxW) > 0.5 || Math.Abs(h - _fxH) > 0.5) BuildFx(w, h);
        UpdateFx(dt, w, h);

        bool sizeChanged = Math.Abs(w - _shownWidth) > 0.5 || Math.Abs(h - _shownHeight) > 0.5;
        if (_lines.Count == 0)
        {
            if (sizeChanged || _kShownMsg != _message || _kPanel == null) ShowStageMessage(w, h);
            return;
        }

        int idx;
        if (_isSynced)
        {
            idx = -1;
            for (int i = 0; i < _lines.Count; i++) { if (_lines[i].Start <= pos) idx = i; else break; }
        }
        else
        {
            double frac = _duration > 0 ? Math.Clamp(pos / _duration, 0, 0.999) : 0;
            idx = (int)(frac * _lines.Count);
        }
        _curIdx = idx;
        int cur = Math.Max(idx, 0); // avant la première ligne, elle attend déjà à sa place, éteinte
        if (cur != _kLine || sizeChanged || _kPanel == null)
            ShowStageLines(cur, w, h, slide: cur == _kLine + 1 && !sizeChanged && _kPanel != null);
        _spotActive = false;
        if (_isSynced) { PaintWords(_lines[cur], idx >= 0 ? pos : double.NegativeInfinity); UpdateCues(pos); }
        if (!_spotActive && _spot != null && _spot.Opacity > 0) _spot.Opacity = Math.Max(0, _spot.Opacity - dt * 4);
    }

    // ---------- lumières du plein écran ----------
    class Mote { public TranslateTransform T = new(); public Ellipse E = new(); public double X, Y, Vy, Amp, Freq, Ph, Base, R; }
    readonly List<Mote> _motes = new();
    readonly List<(ScaleTransform sc, SolidColorBrush br)> _wave = new();
    Rectangle? _aura; RadialGradientBrush? _auraBrush, _moteBrush;
    double _fxW, _fxH, _paintedHue = -1;
    readonly Random _rnd = new(7);

    void BuildFx(double w, double h)
    {
        _fxW = w; _fxH = h; _paintedHue = -1;
        KFx.Children.Clear(); _motes.Clear(); _wave.Clear();
        double s = _ks;

        // grand halo coloré derrière les paroles
        _auraBrush = new RadialGradientBrush { Center = new Point(0.5, 0.5), GradientOrigin = new Point(0.5, 0.5), RadiusX = 0.5, RadiusY = 0.5 };
        _auraBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 0));
        _auraBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 0.55));
        _auraBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
        _aura = new Rectangle { Fill = _auraBrush, Width = w * 0.92, Height = h * 0.78, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, h * 0.09, 0, 0) };
        KFx.Children.Add(_aura);

        // vague lumineuse le long du bas de l'écran, qui suit le volume
        var waveCanvas = new Canvas();
        int n = 96; double step = w / n, bw = step * 0.5, maxH = h * 0.14;
        for (int i = 0; i < n; i++)
        {
            var br = new SolidColorBrush(Colors.White);
            var sc = new ScaleTransform(1, 0.03);
            var r = new Rectangle { Width = bw, Height = maxH, RadiusX = bw / 2, RadiusY = bw / 2, Fill = br, RenderTransform = sc, RenderTransformOrigin = new Point(0.5, 1) };
            Canvas.SetLeft(r, i * step + (step - bw) / 2); Canvas.SetTop(r, h - maxH + bw / 2);
            waveCanvas.Children.Add(r); _wave.Add((sc, br));
        }
        KFx.Children.Add(waveCanvas);

        // points de lumière qui montent lentement
        _moteBrush = new RadialGradientBrush();
        _moteBrush.GradientStops.Add(new GradientStop(Colors.White, 0));
        _moteBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 0.35));
        _moteBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
        var moteCanvas = new Canvas();
        for (int i = 0; i < 46; i++)
        {
            double r = (6 + 30 * Math.Pow(_rnd.NextDouble(), 2.2)) * s;
            var m = new Mote
            {
                R = r, X = _rnd.NextDouble() * w, Y = _rnd.NextDouble() * h, Vy = -(7 + 26 * _rnd.NextDouble()) * s,
                Amp = (6 + 22 * _rnd.NextDouble()) * s, Freq = 0.15 + 0.5 * _rnd.NextDouble(), Ph = _rnd.NextDouble() * 6.28, Base = 0.25 + 0.6 * _rnd.NextDouble(),
            };
            m.E = new Ellipse { Width = r * 2, Height = r * 2, Fill = _moteBrush, RenderTransform = m.T };
            moteCanvas.Children.Add(m.E); _motes.Add(m);
        }
        KFx.Children.Add(moteCanvas);

        // tache de lumière derrière le mot en train d'être chanté
        _spotBrush = new RadialGradientBrush();
        _spotBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 0));
        _spotBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 0.5));
        _spotBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
        _spot = new Ellipse { Fill = _spotBrush, Opacity = 0, RenderTransform = _spotMove };
        var spotCanvas = new Canvas();
        spotCanvas.Children.Add(_spot);
        KFx.Children.Add(spotCanvas);
    }

    Ellipse? _spot; RadialGradientBrush? _spotBrush; readonly TranslateTransform _spotMove = new(); Word? _spotWord; bool _spotActive;

    void Spotlight(Word wd, double bump)
    {
        if (_spot == null || _spotBrush == null || wd.Tb == null || wd.Tb.ActualWidth < 1) return;
        double fs = KFont * _ks;
        if (!ReferenceEquals(_spotWord, wd))
        {
            _spotWord = wd;
            _spot.Width = wd.Tb.ActualWidth * 1.35 + fs * 1.3; _spot.Height = fs * 2.5;
            _spotBrush.GradientStops[0].Color = Color.FromArgb(0x95, wd.Col.R, wd.Col.G, wd.Col.B);
            _spotBrush.GradientStops[1].Color = Color.FromArgb(0x30, wd.Col.R, wd.Col.G, wd.Col.B);
            _spotBrush.GradientStops[2].Color = Color.FromArgb(0, wd.Col.R, wd.Col.G, wd.Col.B);
        }
        try
        {
            var c = wd.Tb.TranslatePoint(new Point(wd.Tb.ActualWidth / 2, wd.Tb.ActualHeight * 0.56), KStage);
            _spotMove.X = c.X - _spot.Width / 2; _spotMove.Y = c.Y - _spot.Height / 2;
        }
        catch { return; }
        _spot.Opacity = 0.55 + 0.45 * bump;
        _spotActive = true;
    }

    void UpdateFx(double dt, double w, double h)
    {
        // la couleur des lumières glisse vers celle de la ligne chantée
        double target = LineHue(Math.Max(_kLine, 0)) + 35;
        if (_accentHue < 0) _accentHue = target % 360;
        double diff = ((target - _accentHue) % 360 + 540) % 360 - 180;
        _accentHue = ((_accentHue + diff * Math.Min(1, dt * 2.2)) % 360 + 360) % 360;
        if (Math.Abs(_accentHue - _paintedHue) > 0.3 && _auraBrush != null && _moteBrush != null)
        {
            _paintedHue = _accentHue;
            _accent.Color = Hsv(_accentHue, 0.62, 1);
            _auraBrush.GradientStops[0].Color = Hsv(_accentHue, 0.75, 1, 0x60);
            _auraBrush.GradientStops[1].Color = Hsv(_accentHue + 40, 0.8, 1, 0x1C);
            _auraBrush.GradientStops[2].Color = Hsv(_accentHue + 60, 0.8, 1, 0);
            _moteBrush.GradientStops[0].Color = Hsv(_accentHue + 20, 0.35, 1, 0xF0);
            _moteBrush.GradientStops[1].Color = Hsv(_accentHue + 20, 0.7, 1, 0x50);
            _moteBrush.GradientStops[2].Color = Hsv(_accentHue + 20, 0.7, 1, 0);
            for (int i = 0; i < _wave.Count; i++) _wave[i].br.Color = Hsv(_accentHue - 45 + 110.0 * i / Math.Max(1, _wave.Count - 1), 0.65, 1, 0x6B);
        }
        double t = _clock.Elapsed.TotalSeconds;
        if (_aura != null) _aura.Opacity = 0.5 + 0.5 * _beat;

        double lvl = _playing ? Math.Clamp(_level, 0, 1) : 0;
        for (int i = 0; i < _wave.Count; i++)
        {
            double a = 0.5 + 0.5 * Math.Sin(i * 0.33 + t * 2.3), b = 0.5 + 0.5 * Math.Sin(i * 0.12 - t * 1.4 + 1.7), c = 0.5 + 0.5 * Math.Sin(i * 0.71 + t * 3.9);
            double v = 0.03 + lvl * (0.12 + 0.62 * a * b + 0.14 * c) + 0.18 * _beat * a;
            var sc = _wave[i].sc;
            sc.ScaleY += (Math.Clamp(v, 0.03, 1) - sc.ScaleY) * Math.Min(1, dt * 14);
        }

        double speed = _playing ? 1 + 1.2 * _beat : 0.35;
        foreach (var m in _motes)
        {
            m.Y += m.Vy * dt * speed;
            if (m.Y < -2 * m.R) { m.Y = h + m.R; m.X = _rnd.NextDouble() * w; }
            m.T.X = m.X + m.Amp * Math.Sin(t * m.Freq + m.Ph) - m.R; m.T.Y = m.Y - m.R;
            m.E.Opacity = m.Base * (0.55 + 0.45 * Math.Sin(t * (0.6 + m.Freq) + m.Ph * 2)) * (0.75 + 0.5 * _beat);
        }
    }

    // ---------- repère de départ ----------
    // Quand une ligne arrive après un silence, trois petits points s'allument au-dessus de son premier mot
    // et s'éteignent un par un : quand le dernier s'éteint, on chante.
    readonly List<(int line, Ellipse[] dots, double lead)> _cues = new();

    double LeadIn(int li)
    {
        if (!_isSynced || li < 0 || li >= _lines.Count || _lines[li].Text == "♪") return 0;
        double prevEnd = li == 0 ? 0 : _lines[li - 1].Words.Count > 0 ? _lines[li - 1].Words[^1].End : _lines[li - 1].Start;
        double wait = _lines[li].Start - prevEnd;
        return wait >= 1.6 ? Math.Min(wait, 3.0) : 0;
    }

    void UpdateCues(double pos)
    {
        foreach (var (line, dots, lead) in _cues)
        {
            double t = _lines[line].Start - pos; // temps restant avant de chanter
            for (int i = 0; i < dots.Length; i++)
            {
                double dies = lead * (dots.Length - 1 - i) / dots.Length; // le point de droite s'éteint en premier
                double o = t > lead || t < -0.3 ? 0 : Math.Clamp((lead - t) / 0.25, 0, 1) * Math.Clamp(1 - (dies - t) / 0.16, 0, 1);
                if (Math.Abs(dots[i].Opacity - o) > 0.004) dots[i].Opacity = o;
            }
        }
    }

    void ShowStageMessage(double w, double h)
    {
        ClearStage();
        _shownWidth = w; _shownHeight = h; _kShownMsg = _message;
        var tb = new TextBlock
        {
            Text = _message, FontSize = 40 * _ks, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = w * 0.8,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        KStage.Children.Add(tb);
        _kPanel = tb;
    }

    // une ligne = des rangées centrées de mots ; chaque mot est un bloc à part pour pouvoir grossir tout seul
    StackPanel MakeStageLine(int li, double fontSize, double maxWidth, bool current)
    {
        var ln = _lines[li];
        var rows = new StackPanel();
        var texts = ln.Words.Count > 0 ? ln.Words.Select(x => x.Text).ToList()
                                       : ln.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (texts.Count == 0) texts.Add(" ");
        bool track = current && _isSynced && ln.Words.Count > 0;
        double space = fontSize * 0.14;
        StackPanel? row = null; double rowW = 0;
        for (int i = 0; i < texts.Count; i++)
        {
            var tb = new TextBlock
            {
                Text = texts[i], FontSize = fontSize, FontWeight = FontWeights.Bold, Margin = new Thickness(space, 0, space, 0),
                Foreground = track ? KDim : current ? Brushes.White : KNext,
            };
            tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double tw = tb.DesiredSize.Width;
            if (row == null || (rowW + tw > maxWidth && row.Children.Count > 0))
            {
                row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                rows.Children.Add(row); rowW = 0;
            }
            row.Children.Add(tb); rowW += tw;
            if (track)
            {
                var wd = ln.Words[i];
                var sc = new ScaleTransform(1, 1);
                tb.RenderTransform = sc; tb.RenderTransformOrigin = new Point(0.5, 0.72);
                wd.Tb = tb; wd.Sc = sc; wd.State = 0;
                wd.Col = Hsv(LineHue(li) + 70.0 * (texts.Count > 1 ? (double)i / (texts.Count - 1) : 0.5), 0.5, 1);
            }
        }
        // repère de départ : trois points au-dessus du premier mot, dans la marge haute de la rangée (ils ne décalent rien)
        double lead = LeadIn(li);
        if (lead > 0 && rows.Children.Count > 0)
        {
            var col = Hsv(LineHue(li), 0.5, 1);
            double d = fontSize * 0.3; // cœur lumineux + halo, dessinés dans le même dégradé
            var glow = new RadialGradientBrush();
            glow.GradientStops.Add(new GradientStop(Colors.White, 0));
            glow.GradientStops.Add(new GradientStop(col, 0.3));
            glow.GradientStops.Add(new GradientStop(Color.FromArgb(0x70, col.R, col.G, col.B), 0.42));
            glow.GradientStops.Add(new GradientStop(Color.FromArgb(0, col.R, col.G, col.B), 1));
            glow.Freeze();
            var holder = new Canvas { Width = 0, Height = 0, VerticalAlignment = VerticalAlignment.Top };
            var dots = new Ellipse[3];
            for (int i = 0; i < 3; i++)
            {
                dots[i] = new Ellipse
                {
                    Width = d, Height = d, Fill = glow, Opacity = 0,
                };
                Canvas.SetLeft(dots[i], space - d * 0.3 + i * d * 0.72); Canvas.SetTop(dots[i], fontSize * 0.0);
                holder.Children.Add(dots[i]);
            }
            ((StackPanel)rows.Children[0]).Children.Insert(0, holder);
            _cues.Add((li, dots, lead));
        }
        return rows;
    }

    void ShowStageLines(int cur, double w, double h, bool slide)
    {
        _shownWidth = w; _shownHeight = h; _kShownMsg = "";
        double s = _ks, fontSize = KFont * s, maxWidth = w * 0.84, gap = 30 * s;

        _cues.Clear();
        var curLine = MakeStageLine(cur, fontSize, maxWidth, true);
        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        panel.Children.Add(curLine);
        if (cur + 1 < _lines.Count)
        {
            var next = MakeStageLine(cur + 1, fontSize, maxWidth, false);
            next.Margin = new Thickness(0, gap, 0, 0);
            panel.Children.Add(next);
        }
        curLine.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double curH = curLine.DesiredSize.Height;
        double top = Math.Max(h * 0.16, h * KAnchor - curH / 2);

        var move = new TranslateTransform(0, top);
        var zoom = new ScaleTransform(1, 1);
        panel.RenderTransformOrigin = new Point(0.5, 0.25);
        panel.RenderTransform = new TransformGroup { Children = { zoom, move } };

        var old = _kPanel; var oldMove = _kMove;
        // ce qui reste d'un changement précédent pas encore fini disparaît tout de suite
        for (int i = KStage.Children.Count - 1; i >= 0; i--) if (KStage.Children[i] != old) KStage.Children.RemoveAt(i);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        if (slide && old != null && oldMove != null)
        {
            // la ligne suivante monte prendre la place de la ligne chantée ; l'ancienne s'efface en montant
            double delta = _kNextTop - top;
            var dur = TimeSpan.FromMilliseconds(420);
            oldMove.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(oldMove.Y - delta, dur) { EasingFunction = ease });
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(300));
            fade.Completed += (_, _) => KStage.Children.Remove(old);
            old.BeginAnimation(OpacityProperty, fade);
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(top + delta, top, dur) { EasingFunction = ease });
            panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300)));
        }
        else
        {
            // saut dans la chanson, nouvelle chanson : apparition en fondu avec un léger zoom
            if (old != null) KStage.Children.Remove(old);
            var dur = TimeSpan.FromMilliseconds(380);
            panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur));
            zoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.92, 1, dur) { EasingFunction = ease });
            zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.92, 1, dur) { EasingFunction = ease });
        }
        KStage.Children.Add(panel);
        _kPanel = panel; _kMove = move; _kLine = cur; _kNextTop = top + curH + gap;
    }

    // mot pas encore chanté : éteint ; mot en cours : il se remplit de sa couleur, grossit et brille ; mot chanté : il garde sa couleur
    void PaintWords(Line ln, double pos)
    {
        foreach (var wd in ln.Words)
        {
            if (wd.Tb == null || wd.Sc == null) continue;
            if (pos >= wd.End)
            {
                if (wd.State == 2) continue;
                wd.State = 2; wd.Tb.Foreground = Freeze(new SolidColorBrush(wd.Col)); wd.Sc.ScaleX = wd.Sc.ScaleY = 1;
            }
            else if (pos <= wd.Start)
            {
                if (wd.State == 0) continue;
                wd.State = 0; wd.Tb.Foreground = KDim; wd.Sc.ScaleX = wd.Sc.ScaleY = 1;
            }
            else
            {
                double f = (pos - wd.Start) / Math.Max(0.01, wd.End - wd.Start);
                if (wd.State != 1 || wd.Tb.Foreground is not LinearGradientBrush g)
                {
                    wd.State = 1;
                    g = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
                    g.GradientStops.Add(new GradientStop(wd.Col, 0));
                    g.GradientStops.Add(new GradientStop(wd.Col, 0));
                    g.GradientStops.Add(new GradientStop(KDimColor, 0));
                    g.GradientStops.Add(new GradientStop(KDimColor, 1));
                    wd.Tb.Foreground = g;
                }
                const double edge = 0.15;
                g.GradientStops[1].Offset = Math.Clamp(f * (1 + edge) - edge, 0, 1);
                g.GradientStops[2].Offset = Math.Clamp(f * (1 + edge), 0, 1);
                // le mot gonfle vite puis revient doucement à sa taille, avec une tache de lumière derrière lui
                double bump = Math.Sin(Math.PI * Math.Pow(f, 0.55));
                wd.Sc.ScaleX = wd.Sc.ScaleY = 1 + 0.11 * bump;
                Spotlight(wd, bump);
            }
        }
    }

    static void Ink(Word w, Brush b)
    {
        if (ReferenceEquals(w.Paint, b)) return;
        w.Paint = b; foreach (var d in w.Ink!) d.ForegroundBrush = b;
    }

    void PaintKaraoke(Line ln, double pos)
    {
        foreach (var w in ln.Words)
        {
            if (w.Ink == null) return;
            if (pos >= w.End) Ink(w, Brushes.White);
            else if (pos <= w.Start) Ink(w, Dim);
            else
            {
                double f = (pos - w.Start) / Math.Max(0.01, w.End - w.Start);
                if (w.Paint is not LinearGradientBrush g || g.IsFrozen)
                {
                    g = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
                    g.GradientStops.Add(new GradientStop(Colors.White, 0));
                    g.GradientStops.Add(new GradientStop(Colors.White, 0));
                    g.GradientStops.Add(new GradientStop(DimColor, 0));
                    g.GradientStops.Add(new GradientStop(DimColor, 1));
                    Ink(w, g);
                }
                const double edge = 0.15;
                g.GradientStops[1].Offset = Math.Clamp(f * (1 + edge) - edge, 0, 1);
                g.GradientStops[2].Offset = Math.Clamp(f * (1 + edge), 0, 1);
            }
        }
    }

    // ---------- réglages ----------
    class Settings
    {
        public int Version { get; set; }
        public double? Left { get; set; }
        public double? Top { get; set; }
        public double Width { get; set; } = 460;
        public double Height { get; set; } = 226;
        public bool Anim { get; set; }
        public bool Edges { get; set; }
        public bool Listen { get; set; } = true;
        public string? Styles { get; set; }   // styles du décor (JSON de la page), partagés entre plein écran et petite fenêtre   // écoute du son du PC (calage sur la voix, Whisper, décor)
        public DateTime LastUpdateCheck { get; set; }
        public string? SkippedVersion { get; set; }
    }

    void LoadSettings()
    {
        try { if (File.Exists(SettingsPath)) _settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath)) ?? new(); } catch { }
        if (_settings.Version < 7) { _settings = new Settings { Version = 7, Left = _settings.Left, Top = _settings.Top }; }
        Width = _settings.Width; Height = _settings.Height;
        _spec.Enabled = _settings.Listen;
    }

    void SaveSettings()
    {
        try
        {
            // en plein écran, c'est la place de la petite fenêtre qu'on retient
            if (_karaoke) { _settings.Left = _restore.X; _settings.Top = _restore.Y; _settings.Width = _restore.Width; _settings.Height = _restore.Height; }
            else if (WindowState == WindowState.Normal) { _settings.Left = Left; _settings.Top = Top; _settings.Width = ActualWidth; _settings.Height = ActualHeight; }
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(_settings));
        }
        catch { }
    }
}

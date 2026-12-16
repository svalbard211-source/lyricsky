using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace LyricSky;

// Bords de l'écran lumineux : quatre bandes tout autour de l'écran, par-dessus les autres applis mais transparentes
// aux clics. Chaque bord est un égaliseur : la lumière monte et descend avec le son (les graves dans les coins, les aigus
// au milieu des bords), une vague part des coins à chaque coup de grosse caisse et court le long des bords, et les
// couleurs font le tour de l'écran en continu.
sealed class EdgeGlow
{
    const double T = 30;                    // épaisseur maximale de la lumière (elle s'estompe vers l'intérieur)
    const int N = 56;                       // points le long de chaque bord
    readonly Polygon[] _poly = new Polygon[4];
    readonly double[][] _lv = new double[4][];
    readonly List<double> _waves = new();   // vagues parties des coins (leur âge en secondes)
    int _lastKicks;
    readonly Window[] _w = new Window[4];
    readonly LinearGradientBrush[] _fill = new LinearGradientBrush[4];
    const int Stops = 9;
    Rect _area; double _hue, _flash;
    public bool On { get; private set; }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);

    public void Show()
    {
        if (On) return;
        _area = new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
        for (int k = 0; k < 4; k++)
        {
            if (_w[k] == null) _w[k] = Make(k);
            var r = Place(k);
            _w[k].Left = r.X; _w[k].Top = r.Y; _w[k].Width = r.Width; _w[k].Height = r.Height;
            _w[k].Show();
        }
        On = true;
    }
    public void Hide() { if (!On) return; foreach (var w in _w) w?.Hide(); On = false; }

    Rect Place(int k) => k switch
    {
        0 => new Rect(_area.X, _area.Y, _area.Width, T),                            // haut
        1 => new Rect(_area.Right - T, _area.Y, T, _area.Height),                   // droite
        2 => new Rect(_area.X, _area.Bottom - T, _area.Width, T),                   // bas
        _ => new Rect(_area.X, _area.Y, T, _area.Height),                           // gauche
    };

    Window Make(int k)
    {
        bool horiz = k % 2 == 0;
        var fill = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = horiz ? new Point(1, 0) : new Point(0, 1) };
        for (int i = 0; i < Stops; i++) fill.GradientStops.Add(new GradientStop(Colors.White, i / (double)(Stops - 1)));
        _fill[k] = fill;
        // la lumière est franche au ras du bord de l'écran et s'efface vers l'intérieur
        var mask = new LinearGradientBrush
        {
            StartPoint = k == 0 ? new Point(0, 0) : k == 1 ? new Point(1, 0) : k == 2 ? new Point(0, 1) : new Point(0, 0),
            EndPoint = k == 0 ? new Point(0, 1) : k == 1 ? new Point(0, 0) : k == 2 ? new Point(0, 0) : new Point(1, 0),
        };
        mask.GradientStops.Add(new GradientStop(Color.FromArgb(255, 0, 0, 0), 0));
        mask.GradientStops.Add(new GradientStop(Color.FromArgb(150, 0, 0, 0), .3));
        mask.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 1));
        var poly = new Polygon { Fill = fill, OpacityMask = mask, IsHitTestVisible = false };
        _poly[k] = poly; _lv[k] = new double[N];
        var rect = new System.Windows.Controls.Canvas { IsHitTestVisible = false }; rect.Children.Add(poly);
        var w = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true,
            ShowInTaskbar = false, ShowActivated = false, Focusable = false, ResizeMode = ResizeMode.NoResize, Content = rect, IsHitTestVisible = false,
        };
        w.SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(w).Handle;
            // transparente aux clics (0x20), fenêtre outil hors Alt+Tab (0x80), jamais active (0x08000000)
            SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x20 | 0x80000 | 0x80 | 0x08000000);
        };
        return w;
    }

    static Color Hsv(double h, double v, double a)
    {
        h = ((h % 360) + 360) % 360 / 60; int i = (int)h; double f = h - i, q = v * (1 - f), t = v * f;
        var (r, g, b) = i switch { 0 => (v, t, 0.0), 1 => (q, v, 0.0), 2 => (0.0, v, t), 3 => (0.0, q, v), 4 => (t, 0.0, v), _ => (v, 0.0, q) };
        return Color.FromArgb((byte)(a * 255), (byte)(r * 255), (byte)(g * 255), (byte)(b * 255));
    }

    // une image : bands = spectre (24 bandes, 0-1), kicks = compteur de coups de grosse caisse, playing = la musique joue
    public void Frame(double dt, float[] bands, int kicks, double level, bool playing)
    {
        if (!On) return;
        _hue += dt * (playing ? 30 + 90 * level : 10);
        if (playing && kicks != _lastKicks) { _waves.Add(0); _flash = 1; }
        _lastKicks = kicks;
        for (int i = _waves.Count - 1; i >= 0; i--) { _waves[i] += dt; if (_waves[i] > 1.6) _waves.RemoveAt(i); }
        _flash *= Math.Exp(-dt * 4);
        double W = _area.Width, H = _area.Height, P = 2 * (W + H);
        for (int k = 0; k < 4; k++)
        {
            double len = k % 2 == 0 ? W : H;
            var pts = new PointCollection(N + 2);
            var lv = _lv[k];
            for (int j = 0; j < N; j++)
            {
                double u = j / (double)(N - 1), x = u * len;
                // distance au coin le plus proche (0 = coin, 1 = milieu du bord) : graves dans les coins, aigus au milieu
                double c = 1 - Math.Abs(u - .5) * 2;
                int b = Math.Clamp((int)(c * 23), 0, 23);
                double v = playing ? bands[b] : 0;
                // vagues : elles partent des deux coins du bord et se rejoignent au milieu
                foreach (var age in _waves) { double front = age / 1.2, d = Math.Abs(c - front); v += Math.Max(0, 1 - d * 9) * (1 - age / 1.6) * .8; }
                v = Math.Clamp(v, 0, 1);
                lv[j] += (v - lv[j]) * Math.Min(1, dt * (v > lv[j] ? 22 : 5));
                double depth = T * (.18 + .82 * lv[j]);
                pts.Add(k switch { 0 => new Point(x, depth), 1 => new Point(T - depth, x), 2 => new Point(x, T - depth), _ => new Point(depth, x) });
            }
            pts.Add(k switch { 0 => new Point(len, 0), 1 => new Point(T, len), 2 => new Point(len, T), _ => new Point(0, len) });
            pts.Add(k switch { 0 => new Point(0, 0), 1 => new Point(T, 0), 2 => new Point(0, T), _ => new Point(0, 0) });
            pts.Freeze(); _poly[k].Points = pts;
            var st = _fill[k].GradientStops;
            for (int i = 0; i < Stops; i++)
            {
                double u = i / (double)(Stops - 1);
                double p = k switch { 0 => u * W, 1 => W + u * H, 2 => W + H + (1 - u) * W, _ => 2 * W + H + (1 - u) * H };
                st[i].Color = Hsv(_hue + 720 * p / P, .85 + .15 * _flash, Math.Clamp((playing ? .75 : .35) + .25 * _flash, 0, 1));
            }
        }
    }
}

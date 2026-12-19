using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace LyricSky;

// Dessin léger de la petite fenêtre : ce qui bouge à chaque image (barres, mot chanté) est changé directement dans le dessin
// déjà en place, sans refaire la mise en page ni recomposer le texte, et les halos ne sont pas recalculés pour rien.

// une barre de l'égaliseur : arrondie, posée en bas de son emplacement, avec son halo. Chaque hauteur (au quart de point
// d'écran près) est dessinée une seule fois, à sa place exacte sur les points de l'écran, puis gardée.
public sealed class Bar : FrameworkElement
{
    public Brush? Fill { get; set; }
    public Effect? Glow { get; set; }
    double _h = 4, _scale, _fx, _fy; int _shown = -1;
    readonly Dictionary<int, BitmapSource> _done = new();
    readonly DrawingVisual _v = new();
    public Bar() { AddVisualChild(_v); RenderOptions.SetBitmapScalingMode(_v, BitmapScalingMode.NearestNeighbor); }
    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int i) => _v;
    public double Level { get => _h; set { _h = value; Put(); } }
    protected override Size ArrangeOverride(Size s) { _shown = -1; Dispatcher.BeginInvoke(Put, System.Windows.Threading.DispatcherPriority.Loaded); return s; }

    void Put()
    {
        if (ActualHeight <= 0 || PresentationSource.FromVisual(this) is not { CompositionTarget: { } ct, RootVisual: { } root }) return;
        double s = ct.TransformToDevice.M11; var o = TransformToAncestor(root).Transform(new Point());
        double fx = Math.Round(o.X * s - Math.Floor(o.X * s), 3), fy = Math.Round(o.Y * s - Math.Floor(o.Y * s), 3);
        if (s != _scale || Math.Abs(fx - _fx) > .002 || Math.Abs(fy - _fy) > .002) { _scale = s; _fx = fx; _fy = fy; _done.Clear(); _shown = -1; }
        int key = (int)Math.Round(_h * s * 4);
        if (key == _shown) return;
        _shown = key;
        int pad = (int)Math.Ceiling(9 * s);
        if (!_done.TryGetValue(key, out var bmp)) _done[key] = bmp = Paint(key / (4 * s), pad);
        using var dc = _v.RenderOpen();
        dc.DrawImage(bmp, new Rect(-(pad + _fx) / s, -(pad + _fy) / s, bmp.PixelWidth / s, bmp.PixelHeight / s));
    }

    public BitmapSource Paint(double h, int pad)
    {
        double s = _scale; int w = (int)Math.Ceiling(ActualWidth * s) + 2 * pad + 1, ht = (int)Math.Ceiling(ActualHeight * s) + 2 * pad + 1;
        var v = new DrawingVisual { Effect = Glow, Offset = new Vector((pad + _fx) / s, (pad + _fy) / s + ActualHeight - h) };
        using (var dc = v.RenderOpen()) dc.DrawRoundedRectangle(Fill, null, new Rect(0, 0, ActualWidth, h), ActualWidth / 2, ActualWidth / 2);
        var box = new ContainerVisual(); box.Children.Add(v);
        var rtb = new RenderTargetBitmap(w, ht, 96 * s, 96 * s, PixelFormats.Pbgra32); rtb.Render(box);
        var px = new byte[w * ht * 4]; rtb.CopyPixels(px, w * 4, 0);
        var b = BitmapSource.Create(w, ht, 96 * s, 96 * s, PixelFormats.Pbgra32, null, px, w * 4); b.Freeze();
        return b;
    }
}

// la ligne chantée : composée une seule fois par un TextBlock, dont on reprend le dessin mot par mot ; changer la couleur
// d'un mot ne redessine que lui (et son ombre)
sealed class SungLine : FrameworkElement
{
    readonly TextBlock _tb; readonly IReadOnlyList<Brush> _marks; readonly Action<int, GlyphRunDrawing> _ink; readonly Effect? _shadow;
    readonly VisualCollection _words;

    // marks : une couleur repère par mot (objets distincts) ; ink : reçoit chaque morceau de texte dessiné avec le numéro de son mot
    public SungLine(TextBlock tb, IReadOnlyList<Brush> marks, Effect? shadow, Action<int, GlyphRunDrawing> ink) { _tb = tb; _marks = marks; _shadow = shadow; _ink = ink; _words = new(this); }

    protected override int VisualChildrenCount => _words.Count;
    protected override Visual GetVisualChild(int i) => _words[i];
    protected override Size MeasureOverride(Size available) { _tb.Measure(available); return _tb.DesiredSize; }
    protected override Size ArrangeOverride(Size final)
    {
        _tb.Arrange(new Rect(final));
        _words.Clear();
        if (VisualTreeHelper.GetDrawing(_tb) is { } d) Walk(d, Matrix.Identity, null);
        return final;
    }
    void Walk(DrawingGroup g, Matrix m, GuidelineSet? lines)
    {
        lines = g.GuidelineSet ?? lines;   // repères qui calent la base des lettres sur un point entier de l'écran : sans eux le texte est plus flou
        if (g.Transform != null) m = g.Transform.Value * m;
        foreach (var c in g.Children)
            if (c is DrawingGroup sub) Walk(sub, m, lines);
            else if (c is GlyphRunDrawing r && r.ForegroundBrush is SolidColorBrush b)
                for (int i = 0; i < _marks.Count; i++)
                    if (((SolidColorBrush)_marks[i]).Color == b.Color)
                    {
                        var mine = new GlyphRunDrawing(b, r.GlyphRun);
                        if (mine.Bounds.IsEmpty) break;   // rien à voir (espace, caractère invisible)
                        _ink(i, mine);
                        var v = new DrawingVisual { Effect = _shadow, Transform = m.IsIdentity ? null : new MatrixTransform(m) };
                        using (var dc = v.RenderOpen())
                        {
                            // cadre invisible calé sur des points entiers de l'écran (à 100, 125, 150, 175 ou 200 %) : le texte reste aussi net
                            var k = mine.Bounds; double x0 = Math.Floor(k.Left / 4) * 4, y0 = Math.Floor(k.Top / 4) * 4;
                            dc.DrawRectangle(Brushes.Transparent, null, new Rect(x0, y0, Math.Ceiling(k.Right / 4) * 4 - x0, Math.Ceiling(k.Bottom / 4) * 4 - y0));
                            dc.DrawDrawing(new DrawingGroup { GuidelineSet = lines, Children = { mine } });
                        }
                        _words.Add(v); break;
                    }
    }
}

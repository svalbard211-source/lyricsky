using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
namespace LyricSky;

// Calage automatique des paroles sur le vrai son.
// Le son qui sort du PC est découpé en morceaux de 6 s ; un réseau entraîné à séparer la voix des instruments
// (Spleeter 2stems, voir THIRD-PARTY-NOTICES.md) dit, toutes les 23 ms, quelle part du son est de la voix. On range ces mesures
// selon la position dans le morceau, puis on cherche le décalage des paroles qui fait tomber les lignes chantées
// sur les moments où l'on entend chanter et les blancs sur les passages instrumentaux.
sealed class VoiceSync : IDisposable
{
    public const int Rate = 44100, Hop = 1024, Frames = 256, PerSec = 20;
    // deux réseaux possibles : Kim Vocal 2 (MDX-Net, plus précis) ou Spleeter (plus léger, de secours)
    public readonly bool Mdx;
    public string Name => Mdx ? "Kim Vocal 2" : "Spleeter";
    readonly int Win, Bins, Need;                        // fenêtre d'analyse, fréquences gardées, échantillons pour 256 tranches

    public Action<string>? Log;
    public Func<(string key, double pos, bool playing, double dur)>? Now;
    public Func<bool>? Active;                          // faux = on n'écoute pas (réglage déjà trouvé, ou l'affichage a besoin de souffler)
    public Action<string>? ChunkDone;                    // appelé (sur le fil de calcul) après chaque morceau analysé

    InferenceSession? _net;
    public bool Ready => _net != null;
    readonly float[] _win;

    // morceau de son en attente (déjà au bon débit), avec la position dans le morceau de son premier échantillon
    readonly float[] _l, _r;
    int _n; double _segPos; long _segDone; string _segKey = ""; bool _seg;
    double _phase; float _lastL, _lastR;
    int _busy;

    // mesures rangées par position (20 cases par seconde) pour chaque morceau
    public sealed class Track { public string Key = ""; public float[] Voice = new float[0], Mix = new float[0]; public int Heard; }
    readonly Dictionary<string, Track> _tracks = new();
    readonly Queue<string> _order = new();
    const int KeepTracks = 12;   // mesures gardées pour les 12 derniers morceaux (environ 40 Ko chacun), pas pour toute la session
    public readonly object Lock = new();

    public VoiceSync(string modelPath, bool mdx)
    {
        Mdx = mdx; Win = mdx ? 7680 : 4096; Bins = mdx ? 3072 : 1024; Need = Frames * Hop + Win - Hop;
        _win = new float[Win]; _l = new float[Need + Rate]; _r = new float[Need + Rate];
        for (int i = 0; i < Win; i++) _win[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / Win));
        try
        {
            var o = new SessionOptions { IntraOpNumThreads = 2, InterOpNumThreads = 1, GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
            o.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
            _net = new InferenceSession(modelPath, o);
            if (mdx) _blue = new Bluestein(Win, Bins);
        }
        catch (Exception ex) { _net = null; Log?.Invoke("voice alignment: network unavailable: " + ex.Message); throw; }
    }

    // Libéré seulement quand aucune analyse ne tourne : le réseau n'est jamais fermé en plein calcul.
    // Si une analyse est en cours, c'est elle qui le libère en finissant.
    volatile bool _disposed;
    public void Dispose()
    {
        _disposed = true;
        if (Interlocked.CompareExchange(ref _busy, 1, 0) == 0) Release();
    }
    void Release() { var n = _net; _net = null; try { n?.Dispose(); } catch { } }
    public Track? Get(string key) { lock (Lock) return _tracks.TryGetValue(key, out var t) ? t : null; }

    // appelé par la capture du son, sur son fil à elle
    public void Feed(float[] L, float[] R, int n, int rate)
    {
        if (_disposed || _net == null || Now == null) return;
        if (Active != null && !Active()) { _seg = false; _n = 0; return; }
        var (key, pos, playing, dur) = Now();
        if (!playing || key.Length == 0) { _seg = false; return; }
        // au bon débit (44,1 kHz), par interpolation si la carte son tourne à 48 kHz
        int added = 0;
        if (rate == Rate)
        {
            for (int i = 0; i < n && _n < _l.Length; i++) { _l[_n] = L[i]; _r[_n] = R[i]; _n++; added++; }
        }
        else
        {
            double step = (double)rate / Rate;
            float pl = _lastL, pr = _lastR;
            for (int i = 0; i < n; i++)
            {
                while (_phase <= 1 && _n < _l.Length)
                {
                    float a = (float)_phase; _l[_n] = pl + (L[i] - pl) * a; _r[_n] = pr + (R[i] - pr) * a; _n++; added++; _phase += step;
                }
                _phase -= 1; pl = L[i]; pr = R[i];
            }
            _lastL = pl; _lastR = pr;
        }
        // où en est-on dans le morceau ? un saut (avance rapide, retour, nouveau titre, reprise) recommence un tronçon
        double expectEnd = _segPos + (_segDone + _n) / (double)Rate;
        if (!_seg || key != _segKey || Math.Abs(expectEnd - pos) > 0.3)
        {
            // on garde seulement ce qui vient d'arriver
            if (added < _n) { Array.Copy(_l, _n - added, _l, 0, added); Array.Copy(_r, _n - added, _r, 0, added); }
            _n = added; _segDone = 0; _segKey = key; _seg = true; _segPos = pos - added / (double)Rate;
            lock (Lock) if (!_tracks.ContainsKey(key))
            {
                int len = (int)((dur > 1 ? dur : 600) * PerSec) + 20 * PerSec;
                _tracks[key] = new Track { Key = key, Voice = new float[len], Mix = new float[len] };
                _order.Enqueue(key);
                while (_order.Count > KeepTracks) _tracks.Remove(_order.Dequeue());
            }
        }
        else _segPos += 0.02 * (pos - expectEnd);       // petite dérive des horloges : on suit doucement
        if (_n < Need || Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return;
        // assez de son pour 256 tranches : on les analyse à côté, sans bloquer la capture
        var cl = new float[Need]; var cr = new float[Need];
        Array.Copy(_l, cl, Need); Array.Copy(_r, cr, Need);
        double startPos = _segPos + _segDone / (double)Rate; string k = _segKey;
        int used = Frames * Hop;
        Array.Copy(_l, used, _l, 0, _n - used); Array.Copy(_r, used, _r, 0, _n - used); _n -= used; _segDone += used;
        Task.Run(() => { try { Analyze(cl, cr, startPos, k); } catch (Exception ex) { Log?.Invoke("voice alignment: " + ex.Message); } finally { Volatile.Write(ref _busy, 0); if (_disposed && Interlocked.CompareExchange(ref _busy, 1, 0) == 0) Release(); } });
    }

    void Analyze(float[] cl, float[] cr, double startPos, string key)
    {
        var (ev, ex) = Mdx ? RunMdx(cl, cr) : RunSpleeter(cl, cr);
        lock (Lock)
        {
            if (!_tracks.TryGetValue(key, out var t)) return;
            for (int f = 0; f < Frames; f++)
            {
                double p = startPos + (f * Hop + Win / 2) / (double)Rate;
                int b = (int)Math.Round(p * PerSec);
                if (b < 0 || b >= t.Voice.Length) continue;
                if (ex[f] < 1e-2f) continue;             // silence : rien à apprendre
                if (t.Mix[b] == 0) t.Heard++;
                t.Voice[b] += ev[f]; t.Mix[b] += ex[f];
            }
        }
        ChunkDone?.Invoke(key);
    }

    // Spleeter : amplitudes (fenêtre de 4096), le réseau rend directement l'énergie de la voix et du mélange
    (float[] ev, float[] ex) RunSpleeter(float[] cl, float[] cr)
    {
        var mag = new DenseTensor<float>(new[] { 1, 2, Frames, Bins });
        var re = new float[Win]; var im = new float[Win];
        for (int c = 0; c < 2; c++)
        {
            var src = c == 0 ? cl : cr;
            for (int f = 0; f < Frames; f++)
            {
                int o = f * Hop;
                for (int i = 0; i < Win; i++) { re[i] = src[o + i] * _win[i]; im[i] = 0; }
                Fft(re, im);
                for (int b = 0; b < Bins; b++) mag[0, c, f, b] = MathF.Sqrt(re[b] * re[b] + im[b] * im[b]);
            }
        }
        using var res = _net!.Run(new[] { NamedOnnxValue.CreateFromTensor("mag", mag) });
        var e = res.First().AsTensor<float>();
        var ev = new float[Frames]; var ex = new float[Frames];
        for (int f = 0; f < Frames; f++) { ev[f] = e[f, 0]; ex[f] = e[f, 1]; }
        return (ev, ex);
    }

    // Kim Vocal 2 : spectre complet (fenêtre de 7680), gauche et droite, parties réelle et imaginaire ;
    // le réseau rend le spectre de la voix seule, dont on compare l'énergie à celle du mélange
    (float[] ev, float[] ex) RunMdx(float[] cl, float[] cr)
    {
        var inp = new DenseTensor<float>(new[] { 1, 4, Bins, Frames });
        var xr = new float[Win];
        // ce réseau se trompe quand le son est faible (volume de Windows baissé) : on remet chaque tronçon à un niveau normal
        float peak = 0; foreach (var v in cl) peak = Math.Max(peak, Math.Abs(v)); foreach (var v in cr) peak = Math.Max(peak, Math.Abs(v));
        if (peak < 1e-4f) return (new float[Frames], new float[Frames]);
        float gain = 0.9f / peak;
        for (int c = 0; c < 2; c++)
        {
            var src = c == 0 ? cl : cr;
            for (int f = 0; f < Frames; f++)
            {
                int o = f * Hop;
                for (int i = 0; i < Win; i++) xr[i] = src[o + i] * _win[i] * gain;
                _blue!.Run(xr, out var outRe, out var outIm);
                for (int b = 3; b < Bins; b++) { inp[0, 2 * c, b, f] = outRe[b]; inp[0, 2 * c + 1, b, f] = outIm[b]; }   // les 3 plus basses fréquences restent à zéro
            }
        }
        using var res = _net!.Run(new[] { NamedOnnxValue.CreateFromTensor("input", inp) });
        var o2 = res.First().AsTensor<float>();
        var ev = new float[Frames]; var ex = new float[Frames];
        for (int ch = 0; ch < 4; ch++)
            for (int b = 3; b < Bins; b++)
                for (int f = 0; f < Frames; f++)
                {
                    float v = o2[0, ch, b, f], m = inp[0, ch, b, f];
                    ev[f] += v * v; ex[f] += m * m;
                }
        return (ev, ex);
    }

    // transformée de Fourier de taille quelconque (méthode de Bluestein : ramenée à des transformées de taille 2^k)
    sealed class Bluestein
    {
        readonly int N, M, K; readonly float[] wr, wi, br, bi;
        readonly float[] ar, ai;
        public Bluestein(int n, int keep)
        {
            N = n; K = keep; M = 1; while (M < 2 * n - 1) M <<= 1;
            wr = new float[n]; wi = new float[n];
            for (int i = 0; i < n; i++) { long q = (long)i * i % (2L * n); double a = -Math.PI * q / n; wr[i] = (float)Math.Cos(a); wi[i] = (float)Math.Sin(a); }
            br = new float[M]; bi = new float[M];
            br[0] = wr[0]; bi[0] = -wi[0];
            for (int i = 1; i < n; i++) { br[i] = br[M - i] = wr[i]; bi[i] = bi[M - i] = -wi[i]; }
            Fft(br, bi);
            ar = new float[M]; ai = new float[M]; Re = new float[K]; Im = new float[K];
        }
        readonly float[] Re, Im;
        public void Run(float[] x, out float[] re, out float[] im)
        {
            Array.Clear(ar); Array.Clear(ai);
            for (int i = 0; i < N; i++) { ar[i] = x[i] * wr[i]; ai[i] = x[i] * wi[i]; }
            Fft(ar, ai);
            for (int i = 0; i < M; i++) { float r = ar[i] * br[i] - ai[i] * bi[i], j = ar[i] * bi[i] + ai[i] * br[i]; ar[i] = r; ai[i] = -j; }
            Fft(ar, ai);                                    // transformée inverse = conjugué de la transformée du conjugué
            float s = 1f / M;
            for (int k = 0; k < K; k++)
            {
                float cr = ar[k] * s, ci = -ai[k] * s;
                Re[k] = cr * wr[k] - ci * wi[k]; Im[k] = cr * wi[k] + ci * wr[k];
            }
            re = Re; im = Im;
        }
    }
    Bluestein? _blue;

    // transformée de Fourier en place (taille puissance de 2) ; tables gardées pour chaque taille
    static readonly System.Collections.Concurrent.ConcurrentDictionary<int, (float[] c, float[] s)> _tabs = new();
    static void Fft(float[] re, float[] im)
    {
        int n = re.Length;
        var (_cos, _sin) = _tabs.GetOrAdd(n, m =>
        {
            var c = new float[m / 2]; var s = new float[m / 2];
            for (int i = 0; i < m / 2; i++) { c[i] = (float)Math.Cos(-2 * Math.PI * i / m); s[i] = (float)Math.Sin(-2 * Math.PI * i / m); }
            return (c, s);
        });
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            int half = len >> 1, step = n / len;
            for (int i = 0; i < n; i += len)
                for (int k = 0; k < half; k++)
                {
                    float wr = _cos[k * step], wi = _sin[k * step];
                    int a = i + k, b = a + half;
                    float xr = re[b] * wr - im[b] * wi, xi = re[b] * wi + im[b] * wr;
                    re[b] = re[a] - xr; im[b] = im[a] - xi; re[a] += xr; im[a] += xi;
                }
        }
    }

    // ---------- le calage ----------
    // lignes : (début d'origine, nombre de lettres). Renvoie le meilleur décalage et la qualité de l'accord.
    public record Fit(double Best, double Score, double Margin, double AtCurrent, int Heard);
    public Fit? Solve(Track t, List<(double start, int letters)> lines, double current)
    {
        float[] v, m; lock (Lock) { v = (float[])t.Voice.Clone(); m = (float[])t.Mix.Clone(); }
        int len = v.Length;
        // part de voix en dB, lissée sur 150 ms
        var r = new double[len]; var has = new bool[len]; int heard = 0;
        for (int i = 0; i < len; i++) if (m[i] > 0) { has[i] = true; heard++; r[i] = Math.Clamp(10 * Math.Log10((v[i] + 1e-9) / (m[i] + 1e-9)), -40, 0); }
        if (heard < 15 * PerSec || lines.Count < 4) return null;
        var rs = new double[len];
        for (int i = 0; i < len; i++) { if (!has[i]) continue; double s = 0; int c = 0; for (int j = i - 1; j <= i + 1; j++) if (j >= 0 && j < len && has[j]) { s += r[j]; c++; } rs[i] = s / c; }
        double mean = 0; for (int i = 0; i < len; i++) if (has[i]) mean += rs[i]; mean /= heard;
        double var = 0; for (int i = 0; i < len; i++) if (has[i]) var += (rs[i] - mean) * (rs[i] - mean);
        double sd = Math.Sqrt(var / heard); if (sd < 1e-6) return null;
        // ce que disent les paroles : on chante pendant chaque ligne (durée estimée d'après sa longueur), sinon c'est instrumental
        var act = new byte[len];
        for (int i = 0; i < lines.Count; i++)
        {
            double s = lines[i].start, next = i + 1 < lines.Count ? lines[i + 1].start : s + 8;
            double est = Math.Clamp(0.075 * lines[i].letters + 0.3, 0.7, 6.0), e = Math.Min(s + est, next - 0.1);
            for (int b = (int)Math.Round(s * PerSec); b < (int)Math.Round(e * PerSec); b++) if (b >= 0 && b < len) act[b] = 1;
        }
        const int Range = 10 * PerSec;
        var score = new double[2 * Range + 1];
        for (int k = -Range; k <= Range; k++)
        {
            double sz = 0; int on = 0;
            for (int i = 0; i < len; i++)
            {
                if (!has[i]) continue;
                int j = i - k; if (j < 0 || j >= len || act[j] == 0) continue;
                sz += (rs[i] - mean) / sd; on++;
            }
            double p = (double)on / heard;
            score[k + Range] = p <= 0.05 || p >= 0.95 ? -1 : sz / (heard * Math.Sqrt(p * (1 - p)));
        }
        int bi = 0; for (int i = 1; i < score.Length; i++) if (score[i] > score[bi]) bi = i;
        double far = -1; for (int i = 0; i < score.Length; i++) if (Math.Abs(i - bi) > PerSec && score[i] > far) far = score[i];
        int ci = Math.Clamp((int)Math.Round(current * PerSec) + Range, 0, score.Length - 1);
        return new Fit((bi - Range) / (double)PerSec, score[bi], score[bi] - far, score[ci], heard);
    }
}

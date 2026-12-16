using System.IO;
using System.Text.RegularExpressions;
using Whisper.net;

namespace LyricSky;

// Paroles « à l'écoute » : quand aucune base en ligne n'a les paroles synchronisées d'un morceau, l'appli écoute le son
// qui sort du PC et le fait transcrire par Whisper (large-v3-turbo, d'OpenAI, via whisper.cpp), mot par mot avec le minutage.
// Le son est découpé en tranches de 10 à 15 s (Whisper ne calcule alors que 15 s au lieu de 30 : deux fois plus vite), coupées dans un creux du son ; chaque tranche transcrite
// donne des lignes datées dans le morceau. Tout tourne sur le processeur, pour laisser la carte graphique au plein écran.
sealed class Transcriber : IDisposable
{
    public const int SR = 16000;
    public Action<string>? Log;
    public Func<(string key, double pos, bool playing, double dur)>? Now;
    public record W(string Text, double Start, double End);
    public record Seg(double Start, double End, List<W> Words);
    public Action<string, List<Seg>>? Got;      // appelé sur le fil de calcul : morceau, lignes trouvées (temps dans le morceau)

    readonly object _lock = new();
    string _key = ""; bool _on;
    readonly List<float> _buf = new(); double _bufPos = -1;
    double _acc; float _sum; int _sumN;
    readonly Queue<(string key, float[] pcm, double pos, bool fast)> _queue = new(); bool _fast;
    readonly SemaphoreSlim _work = new(0);
    WhisperFactory? _factory, _fastFactory; WhisperProcessor? _proc, _fastProc;
    public bool Ready => _fastProc != null;
    public string Status = "not loaded";

    // Fin de vie : les modèles (mémoire de whisper.cpp) ne sont libérés que lorsque plus aucun calcul ne tourne.
    // Le fil de calcul les libère en sortant ; s'il n'a pas démarré, Dispose s'en charge ; un modèle qui finit de se charger
    // après Dispose est libéré aussitôt.
    readonly object _life = new();
    volatile bool _disposed; bool _workerStarted;

    // les modèles sont téléchargés à part (voir Models.cs) : ici on ne fait que les ouvrir
    public async Task Load(string fastPath, string? fullPath)
    {
        try
        {
            int threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
            // petit modèle : sert à caler les paroles trouvées en ligne, en quelques secondes
            var (ff, fp) = await Task.Run(() =>
            {
                var f = WhisperFactory.FromPath(fastPath);
                return (f, f.CreateBuilder().WithLanguage("auto").WithTokenTimestamps().WithThreads(threads).WithAudioContextSize(400).WithProbabilities().Build());
            });
            lock (_life)
            {
                if (_disposed) { fp.Dispose(); ff.Dispose(); return; }
                _fastFactory = ff; _fastProc = fp; _workerStarted = true;
            }
            Log?.Invoke("Whisper: small model ready (alignment)");
            _ = Task.Run(Worker);
            // le grand modèle (environ 600 Mo en mémoire) n'est chargé que la première fois qu'un morceau sans paroles en ligne
            // doit être écouté : beaucoup de sessions n'en ont jamais besoin
            if (fullPath != null && File.Exists(fullPath)) _fullPath = fullPath;   // sinon OfferFull le donnera à son arrivée
            _threads = threads;
            Status = "ready"; Log?.Invoke($"Whisper ready ({threads} threads) — {WhisperFactory.GetRuntimeInfo()?.Trim()}");
        }
        catch (Exception ex) { Status = "error"; Log?.Invoke("Whisper: " + ex.Message); }
    }

    // grand modèle : écrit les paroles des morceaux qu'aucune base n'a ; tant qu'il se charge (ou sans lui), le petit fait le travail
    string? _fullPath; int _threads = 2, _fullLoading;
    void EnsureFull()
    {
        string? path = _fullPath;
        if (path == null || _proc != null || _disposed || Interlocked.Exchange(ref _fullLoading, 1) == 1) return;
        _ = Task.Run(() =>
        {
            try
            {
                var f = WhisperFactory.FromPath(path);
                var p = f.CreateBuilder().WithLanguage("auto").WithTokenTimestamps().WithThreads(_threads).WithAudioContextSize(768).WithProbabilities().Build();
                lock (_life)
                {
                    if (_disposed) { p.Dispose(); f.Dispose(); return; }
                    _factory = f; _proc = p;
                }
                Log?.Invoke("Whisper: large model ready");
            }
            catch (Exception ex) { _fullPath = null; Log?.Invoke("Whisper: large model unavailable: " + ex.Message); }
        });
    }

    // grand modèle arrivé après le petit (téléchargé en arrière-plan) : il servira au prochain morceau à écrire
    public void OfferFull(string path) { if (_proc == null && File.Exists(path)) _fullPath = path; }

    public void Start(string key, bool fast = false) { lock (_lock) { _key = key; _on = true; _fast = fast; _buf.Clear(); _bufPos = -1; _queue.Clear(); } if (!fast) EnsureFull(); }
    public void Stop() { lock (_lock) { _on = false; _key = ""; _buf.Clear(); _bufPos = -1; _queue.Clear(); } }
    public bool Listening(string key) { lock (_lock) return _on && _key == key; }

    // le son du PC, tel qu'il sort : ramené en mono à 16 kHz et rangé avec sa position dans le morceau
    public void Feed(float[] L, float[] R, int n, int rate)
    {
        if (!_on || Now == null) return;
        var (key, pos, playing, dur) = Now();
        lock (_lock)
        {
            if (!_on || key != _key) return;
            if (!playing) return;
            double blockStart = pos - (double)n / rate;
            // saut dans le morceau (ou reprise après une pause) : la tranche en cours est transcrite telle quelle, et on repart d'ici
            if (_bufPos >= 0 && Math.Abs(blockStart - (_bufPos + _buf.Count / (double)SR)) > 1.5) Flush(4);
            if (_bufPos < 0) _bufPos = Math.Max(0, blockStart);
            double step = rate / (double)SR;
            for (int i = 0; i < n; i++)
            {
                _sum += (L[i] + R[i]) * .5f; _sumN++; _acc += 1;
                if (_acc >= step) { _acc -= step; _buf.Add(_sum / _sumN); _sum = 0; _sumN = 0; }
            }
            if (_buf.Count >= (_fast ? 8 : 15) * SR) Cut();
            else if (dur > 0 && pos > dur - .8 && _buf.Count > 2 * SR) Flush(2);   // fin du morceau
        }
    }

    // coupe la tranche dans le passage le plus calme entre 10 et 15 s, pour ne pas couper un mot
    void Cut()
    {
        int lo = _fast ? 5 * SR : 10 * SR, hi = _fast ? 8 * SR : 15 * SR;
        int win = SR * 2 / 5, best = hi - SR; double low = double.MaxValue;
        for (int s = lo; s + win <= Math.Min(_buf.Count, hi); s += SR / 20)
        {
            double e = 0; for (int i = s; i < s + win; i += 4) e += _buf[i] * _buf[i];
            if (e < low) { low = e; best = s + win / 2; }
        }
        var pcm = _buf.GetRange(0, best).ToArray();
        _queue.Enqueue((_key, pcm, _bufPos, _fast)); _work.Release();
        _buf.RemoveRange(0, best); _bufPos += best / (double)SR;
    }
    void Flush(double minSec)
    {
        if (_buf.Count >= minSec * SR) { _queue.Enqueue((_key, _buf.ToArray(), _bufPos, _fast)); _work.Release(); }
        _buf.Clear(); _bufPos = -1;
    }

    static readonly Regex Junk = new(@"^\s*[\[\(].*[\]\)]\s*$|sous-titr|amara\.org|merci d'avoir regard|thanks? for watching|subscribe|abonnez|^\W*$", RegexOptions.IgnoreCase);

    async Task Worker()
    {
        try { await Work(); }
        finally { FreeModels(); }
    }
    async Task Work()
    {
        while (!_disposed)
        {
            await _work.WaitAsync();
            if (_disposed) return;
            (string key, float[] pcm, double pos, bool fast) job;
            lock (_lock) { if (_queue.Count == 0) continue; job = _queue.Dequeue(); if (job.key != _key) continue; }
            var t0 = DateTime.UtcNow;
            var segs = new List<Seg>();
            try
            {
                var proc = job.fast || _proc == null ? _fastProc! : _proc;
                await foreach (var s in proc.ProcessAsync(job.pcm))
                {
                    if (s.Probability < .3f || Junk.IsMatch(s.Text)) continue;
                    var words = new List<W>();
                    foreach (var tk in s.Tokens ?? Array.Empty<WhisperToken>())
                    {
                        string tx = tk.Text ?? "";
                        if (tx.StartsWith("[_") || tx.StartsWith("<|") || tx.Length == 0) continue;
                        double a = job.pos + tk.Start / 100.0, b = job.pos + tk.End / 100.0;
                        if (words.Count == 0 || tx.StartsWith(' ')) words.Add(new W(tx.Trim(), a, b));
                        else { var w = words[^1]; words[^1] = w with { Text = w.Text + tx, End = b }; }
                    }
                    words.RemoveAll(w => w.Text.Length == 0);
                    if (words.Count == 0) continue;
                    // une ligne de karaoké ne dépasse pas une dizaine de mots : les longs passages sont coupés aux pauses
                    var line = new List<W>();
                    foreach (var w in words)
                    {
                        bool gap = line.Count > 0 && w.Start - line[^1].End > .6;
                        if (line.Count > 0 && (line.Count >= 10 || (gap && line.Count >= 3))) { segs.Add(new Seg(line[0].Start, line[^1].End, line)); line = new(); }
                        line.Add(w);
                    }
                    if (line.Count > 0) segs.Add(new Seg(line[0].Start, line[^1].End, line));
                }
            }
            catch (Exception ex) { Log?.Invoke("Whisper: " + ex.Message); continue; }
            Log?.Invoke($"Whisper: {job.pcm.Length / SR} s of sound transcribed in {(DateTime.UtcNow - t0).TotalSeconds:0.0} s, {segs.Count} lines (at {job.pos:0.0} s)");
            if (segs.Count > 0) Got?.Invoke(job.key, segs);
        }
    }

    public void Dispose()
    {
        bool free;
        lock (_life) { _disposed = true; free = !_workerStarted; }
        Stop();
        if (free) FreeModels(); else _work.Release();   // le fil de calcul finit sa tranche, sort, et libère les modèles
    }
    void FreeModels()
    {
        WhisperProcessor? p, fp; WhisperFactory? f, ff;
        lock (_life) { p = _proc; fp = _fastProc; f = _factory; ff = _fastFactory; _proc = _fastProc = null; _factory = _fastFactory = null; }
        try { p?.Dispose(); } catch { }
        try { fp?.Dispose(); } catch { }
        try { f?.Dispose(); } catch { }
        try { ff?.Dispose(); } catch { }
    }
}

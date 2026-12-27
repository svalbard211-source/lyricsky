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
    DateTime _fastUsed, _bigUsed; volatile bool _ready; int _fastN;
    public bool Ready => _ready;
    CancellationTokenSource _cut = new();        // annulé dès que le morceau change ou que l'écoute s'arrête : une tranche devenue inutile n'est pas finie
    // Petite fenêtre : le calage se contente de deux fils et ne garde jamais de tranche en retard. Plein écran : tout ce qu'il faut.
    public volatile bool Light = true;
    public bool On { get { lock (_lock) return _on; } }
    public Action<string>? Sliced;               // une tranche est finie, qu'on y ait entendu des mots ou non
    public Action? Failed;                       // Whisper ne marche pas sur ce PC : le calage sur la voix prend le relais
    public string Status = "not loaded";

    // Fin de vie : les modèles (mémoire de whisper.cpp) ne sont libérés que lorsque plus aucun calcul ne tourne.
    // Le fil de calcul les libère en sortant ; s'il n'a pas démarré, Dispose s'en charge ; un modèle qui finit de se charger
    // après Dispose est libéré aussitôt.
    readonly object _life = new();
    volatile bool _disposed; bool _workerStarted;

    // Les modèles sont téléchargés à part (voir Models.cs). Ils ne sont ouverts que quand un morceau en a besoin, puis
    // libérés : ouverts en permanence, ils occuperaient plus d'un Go de mémoire pour rien.
    string _fastPath = ""; volatile string? _fullPath;
    public void Load(string fastPath, string? fullPath)
    {
        _fastPath = fastPath;
        if (fullPath != null && File.Exists(fullPath)) _fullPath = fullPath;   // sinon OfferFull le donnera à son arrivée
        lock (_life) { if (_disposed) return; _workerStarted = true; }
        _ready = true; Status = "ready"; Log?.Invoke("Whisper ready (loaded only when a song needs it)");
        _ = Task.Run(Worker);
    }
    void Fail(Exception ex) { _ready = false; Status = "error"; Stop(); Log?.Invoke("Whisper: " + ex.Message); Failed?.Invoke(); }

    // petit modèle : un quart des fils du processeur suffit à suivre la musique en direct, et coûte bien moins de calcul
    static readonly int Threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8), FullFastThreads = Math.Clamp(Environment.ProcessorCount / 4, Math.Min(4, Math.Max(2, Environment.ProcessorCount / 2)), 8);
    int FastThreads => Light ? 2 : FullFastThreads;
    int _fastBuilt;   // nombre de fils du petit modèle en service

    // ouvre le modèle demandé s'il ne l'est pas déjà (toujours sur le fil de calcul). Petit modèle : cale les paroles trouvées
    // en ligne. Grand modèle : écrit celles qu'aucune base n'a ; sans lui, le petit fait le travail.
    WhisperProcessor Get(bool fast)
    {
        string? full = _fullPath;
        if (!fast && full != null)
        {
            try
            {
                if (_proc == null)
                {
                    _factory = WhisperFactory.FromPath(full);
                    _proc = _factory.CreateBuilder().WithLanguage("auto").WithTokenTimestamps().WithThreads(Threads).WithAudioContextSize(768).WithProbabilities().Build();
                    Log?.Invoke("Whisper: large model loaded");
                }
                _bigUsed = DateTime.UtcNow;
                return _proc;
            }
            catch (Exception ex) { _fullPath = null; _factory?.Dispose(); _factory = null; Log?.Invoke("Whisper: large model unavailable: " + ex.Message); }
        }
        int threads = FastThreads;
        if (_fastProc != null && _fastBuilt != threads) { _fastProc.Dispose(); _fastProc = null; }   // on vient de changer d'affichage
        if (_fastProc == null)
        {
            _fastFactory ??= WhisperFactory.FromPath(_fastPath);
            _fastProc = _fastFactory.CreateBuilder().WithLanguage("auto").WithTokenTimestamps().WithThreads(threads).WithAudioContextSize(400).WithProbabilities().Build(); _fastBuilt = threads;
            Log?.Invoke("Whisper: small model loaded");
        }
        _fastUsed = DateTime.UtcNow;
        return _fastProc;
    }
    // un modèle qui n'a pas servi depuis 45 s est retiré de la mémoire
    void Trim()
    {
        var lim = DateTime.UtcNow.AddSeconds(-45);
        if (_fastProc != null && _fastUsed < lim) { _fastProc.Dispose(); _fastFactory?.Dispose(); _fastProc = null; _fastFactory = null; Log?.Invoke("Whisper: small model released"); }
        if (_proc != null && _bigUsed < lim) { _proc.Dispose(); _factory?.Dispose(); _proc = null; _factory = null; Log?.Invoke("Whisper: large model released"); }
    }

    // grand modèle arrivé après le petit (téléchargé en arrière-plan) : il servira au prochain morceau à écrire
    public void OfferFull(string path) { if (File.Exists(path)) _fullPath = path; }

    public void Start(string key, bool fast = false) { lock (_lock) { Abort(); _key = key; _on = true; _fast = fast; _fastN = 0; _lang = null; _buf.Clear(); _bufPos = -1; _queue.Clear(); _busy = false; } _work.Release(); }
    // Langue du morceau, retenue dès que des mots entendus sont bien ceux des paroles : la chercher à chaque tranche coûte quatre
    // fois le reste du calcul. Trois tranches vides de suite et on la cherche à nouveau.
    string? _lang, _heardLang; int _empty; bool _busy;
    public void KeepLanguage(string key) { lock (_lock) if (_key == key) _lang ??= _heardLang; }

    // Le son capté suit le volume de l'appli de musique : réglée bas, Whisper n'entendait que du silence. Il est remonté au même
    // niveau pour tous. Rien du tout (volume à zéro) : pas de calcul.
    static bool Loud(float[] pcm)
    {
        float peak = 0; foreach (var v in pcm) peak = Math.Max(peak, Math.Abs(v));
        if (peak < 1e-4f) return false;
        float g = .6f / peak; for (int i = 0; i < pcm.Length; i++) pcm[i] *= g;
        return true;
    }

    void Abort() { _cut.Cancel(); _cut = new(); }
    public void Stop() { lock (_lock) { Abort(); _on = false; _key = ""; _buf.Clear(); _bufPos = -1; _queue.Clear(); _busy = false; } }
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
            if (Light && _busy) { _buf.Clear(); _bufPos = -1; return; }   // une tranche à la fois : on ne prend jamais de retard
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
        _busy = true; _queue.Enqueue((_key, pcm, _bufPos, _fast)); _work.Release();
        _buf.RemoveRange(0, best); _bufPos += best / (double)SR;
    }
    void Flush(double minSec)
    {
        if (_buf.Count >= minSec * SR) { _busy = true; _queue.Enqueue((_key, _buf.ToArray(), _bufPos, _fast)); _work.Release(); }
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
            bool woken = await _work.WaitAsync(_proc != null || _fastProc != null ? 15000 : Timeout.Infinite);
            if (_disposed) return;
            (string key, float[] pcm, double pos, bool fast) job = default; bool any = false, on, fastNow; CancellationToken cut;
            lock (_lock)
            {
                on = _on; fastNow = _fast; cut = _cut.Token;
                if (_queue.Count > 0)
                {
                    job = _queue.Dequeue(); any = job.key == _key;
                    // calage toujours pas trouvé après dix tranches (plus d'une minute) : on n'en écoute plus qu'une sur trois
                    if (any && job.fast && ++_fastN > 10 && _fastN % 3 != 0) any = false;
                }
                if (!any && _queue.Count == 0) _busy = false;
            }
            try
            {
                Trim();
                // un morceau vient de demander l'écoute : le modèle est chargé d'avance, pendant que la première tranche s'enregistre
                if (!any) { if (woken && on) Get(fastNow); continue; }
            }
            catch (Exception ex) { Fail(ex); return; }
            var t0 = DateTime.UtcNow;
            var segs = new List<Seg>(); string? spoken = null;
            try
            {
                if (!Loud(job.pcm)) continue;
                var proc = Get(job.fast);
                string? lang; lock (_lock) lang = job.fast && job.key == _key ? _lang : null;
                proc.ChangeLanguage(lang ?? "auto");
                await foreach (var s in proc.ProcessAsync(job.pcm, cut))
                {
                    if (s.Probability < .3f || Junk.IsMatch(s.Text)) continue;
                    spoken ??= s.Language;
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
            catch (OperationCanceledException) { continue; }
            catch (Exception ex) { Log?.Invoke("Whisper: " + ex.Message); continue; }
            finally { lock (_lock) if (_queue.Count == 0) _busy = false; }
            if (cut.IsCancellationRequested) continue;
            Log?.Invoke($"Whisper: {job.pcm.Length / SR} s of sound transcribed in {(DateTime.UtcNow - t0).TotalSeconds:0.0} s, {segs.Count} lines (at {job.pos:0.0} s)");
            lock (_lock)
            {
                if (segs.Count > 0) { _empty = 0; _heardLang = spoken; }
                else if (++_empty >= 3 && job.key == _key) { _empty = 0; _lang = null; }
            }
            if (segs.Count > 0) Got?.Invoke(job.key, segs);
            Sliced?.Invoke(job.key);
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

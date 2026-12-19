using NAudio.Dsp;
using NAudio.Wave;
namespace LyricSky;

// Écoute ce que le PC est en train de jouer (capture « en boucle » de la sortie son) et en tire le spectre en direct :
// 24 bandes du grave à l'aigu, les niveaux de graves / médiums / aigus, et les coups de grosse caisse.
// Sert au décor du plein écran. L'analyse tourne sur le fil de capture, pas sur celui de l'affichage.
class Spectrum
{
    public const int BandCount = 24;
    const int N = 2048, M = 11; // 2048 échantillons : assez fin pour séparer les graves, assez court pour rester réactif

    volatile WasapiLoopbackCapture? _cap;
    readonly float[] _ring = new float[N];
    readonly Complex[] _fft = new Complex[N];
    readonly float[] _mag = new float[BandCount], _bands = new float[BandCount];
    int _pos, _since, _kicks;
    float _max = 1e-5f, _bassAvg;
    long _lastData, _lastKick;

    public bool Running { get; private set; }
    // le son brut (gauche, droite) tel qu'il sort, pour qui veut l'écouter aussi (calage des paroles)
    public event Action<float[], float[], int, int>? Raw;
    public string? Error { get; private set; }
    public bool Analysing = true;   // faux = personne n'affiche le spectre : on transmet le son brut sans calculer la transformée de Fourier

    // Interrupteur de l'utilisateur : faux = le son du PC n'est jamais écouté (aucune capture ne démarre).
    public bool Enabled { get; set; } = true;

    public void Start()
    {
        if (Running) return;
        if (!Enabled) { Error = "turned off"; return; }
        WasapiLoopbackCapture? cap = null;
        try
        {
            cap = new WasapiLoopbackCapture();
            cap.DataAvailable += OnData;
            // Une capture arrêtée (par Stop, ou par Windows : sortie son débranchée) prévient ici. Seule la capture en cours
            // compte : l'arrêt tardif d'une ancienne capture ne doit pas faire croire que la nouvelle est arrêtée.
            cap.RecordingStopped += (src, _) =>
            {
                if (!ReferenceEquals(src, _cap)) return;
                _cap = null; Running = false;
                Task.Run(() => { try { cap.Dispose(); } catch { } });
            };
            _cap = cap;
            cap.StartRecording();
            Running = true; Error = null;
        }
        catch (Exception ex)
        {
            Error = ex.Message; Running = false; _cap = null;
            try { cap?.Dispose(); } catch { }
        }
    }

    public void Stop()
    {
        var c = _cap; _cap = null; Running = false;
        if (c == null) return;
        Task.Run(() => { try { c.StopRecording(); } catch { } try { c.Dispose(); } catch { } });
    }

    void OnData(object? s, WaveInEventArgs e)
    {
        var cap = _cap; if (cap == null || !ReferenceEquals(s, cap)) return;   // les derniers sons d'une capture arrêtée sont ignorés
        var f = cap.WaveFormat;
        int ch = f.Channels, bps = f.BitsPerSample / 8;
        if (ch < 1 || (bps != 4 && bps != 2)) return;
        int frames = e.BytesRecorded / (bps * ch);
        if (frames <= 0) return;
        if (Raw != null)
        {
            var L = new float[frames]; var R = new float[frames];
            for (int i = 0; i < frames; i++)
            {
                int o = i * bps * ch;
                float S(int c) => bps == 4 ? BitConverter.ToSingle(e.Buffer, o + c * 4) : BitConverter.ToInt16(e.Buffer, o + c * 2) / 32768f;
                L[i] = S(0); R[i] = ch > 1 ? S(1) : L[i];
            }
            try { Raw(L, R, frames, f.SampleRate); } catch { }
        }
        if (!Analysing) return;
        for (int i = 0; i < frames; i++)
        {
            float v = 0; int o = i * bps * ch;
            for (int c = 0; c < ch; c++)
                v += bps == 4 ? BitConverter.ToSingle(e.Buffer, o + c * 4) : BitConverter.ToInt16(e.Buffer, o + c * 2) / 32768f;
            _ring[_pos] = v / ch; _pos = (_pos + 1) % N; _since++;
        }
        _lastData = Environment.TickCount64;
        if (_since < 256) return; // une analyse toutes les 5 ms de son environ
        _since = 0;
        try { Analyze(f.SampleRate); } catch { }
    }

    void Analyze(int rate)
    {
        for (int i = 0; i < N; i++)
        {
            _fft[i].X = _ring[(_pos + i) % N] * (float)FastFourierTransform.HannWindow(i, N);
            _fft[i].Y = 0;
        }
        FastFourierTransform.FFT(true, M, _fft);

        double hz = (double)rate / N; float frameMax = 0, bass = 0;
        for (int b = 0; b < BandCount; b++)
        {
            // bandes de 40 Hz à 16 kHz, de plus en plus larges vers l'aigu (comme l'oreille)
            double f0 = 40 * Math.Pow(400, b / (double)BandCount), f1 = 40 * Math.Pow(400, (b + 1) / (double)BandCount);
            int i0 = Math.Max(1, (int)(f0 / hz)), i1 = Math.Min(N / 2, Math.Max(i0 + 1, (int)(f1 / hz)));
            double sum = 0;
            for (int i = i0; i < i1; i++) sum += _fft[i].X * _fft[i].X + _fft[i].Y * _fft[i].Y;
            // les aigus portent moins d'énergie que les graves : on les remonte pour que tout le spectre vive
            float m = (float)(Math.Sqrt(sum / (i1 - i0)) * Math.Sqrt((f0 + f1) / 200));
            _mag[b] = m; if (m > frameMax) frameMax = m; if (b < 5) bass += m;
        }
        // tout est ramené au plus fort entendu récemment : le décor réagit pareil quel que soit le volume
        _max = Math.Max(frameMax, Math.Max(1e-5f, _max * 0.9995f));
        for (int b = 0; b < BandCount; b++)
        {
            float target = MathF.Pow(Math.Min(1f, _mag[b] / _max), 0.7f);
            _bands[b] += (target - _bands[b]) * (target > _bands[b] ? 0.6f : 0.16f);
        }
        // coup de grosse caisse : les graves bondissent nettement au-dessus de leur moyenne récente
        long now = Environment.TickCount64;
        if (bass > _bassAvg * 1.5f && bass > _max * 1.1f && now - _lastKick > 170) { _kicks++; _lastKick = now; }
        _bassAvg += (bass - _bassAvg) * 0.03f;
    }

    // Dernière analyse. Renvoie false s'il n'y a pas de son en ce moment (ou si l'écoute n'a pas pu démarrer).
    public bool Read(float[] bands, out float bass, out float mid, out float treble, out int kicks)
    {
        kicks = _kicks; bass = mid = treble = 0;
        if (!Running || Environment.TickCount64 - _lastData > 250) return false;
        for (int b = 0; b < BandCount; b++)
        {
            float v = _bands[b]; bands[b] = v;
            if (b < 5) bass += v / 5; else if (b >= 8 && b < 16) mid += v / 8; else if (b >= 17) treble += v / 7;
        }
        return true;
    }
}

using NAudio.CoreAudioApi;
namespace LyricSky;

// Niveau sonore (crête) de la sortie son par défaut : marche quelle que soit l'appli qui joue
class AudioLevel
{
    MMDeviceEnumerator? _enum;
    MMDevice? _dev;
    DateTime _refreshed = DateTime.MinValue;

    public double Peak()
    {
        try
        {
            // la sortie par défaut peut changer (casque branché…) : on la relit de temps en temps
            if (_dev == null || DateTime.UtcNow - _refreshed > TimeSpan.FromSeconds(5))
            {
                if (_dev == null && DateTime.UtcNow - _refreshed < TimeSpan.FromSeconds(5)) return -1;
                _refreshed = DateTime.UtcNow;
                _enum ??= new MMDeviceEnumerator();
                var d = _enum.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                if (_dev == null || _dev.ID != d.ID) { _dev?.Dispose(); _dev = d; } else d.Dispose();
            }
            return _dev.AudioMeterInformation.MasterPeakValue;
        }
        catch { _dev = null; return -1; }
    }
}

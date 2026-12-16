using System.Globalization;
namespace LyricSky;

// Textes de l'interface : français si Windows est en français, anglais sinon.
public static class Strings
{
    public static readonly bool French = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "fr";
    public static string Lang => French ? "fr" : "en";
    static string T(string en, string fr) => French ? fr : en;

    // fenêtre
    public static string Minimize => T("Minimize", "Réduire");
    public static string FullScreen => T("Full screen", "Plein écran");
    public static string ExitFullScreen => T("Exit full screen", "Quitter le plein écran");
    public static string Close => T("Close", "Fermer");
    public static string AnimatedWindow => T("Animated mini window", "Petite fenêtre animée");
    public static string GlowingEdges => T("Glowing screen edges", "Bords de l'écran lumineux");
    public static string ListenOn => T(
        "Listening to the PC's sound: on. It lines the lyrics up with the singing and moves the scenery with the music; the sound is analyzed in memory and never saved. Click to turn it off.",
        "Écoute du son du PC : activée. Elle cale les paroles sur la voix et fait bouger le décor avec la musique ; le son est analysé en mémoire et jamais enregistré. Cliquer pour la couper.");
    public static string ListenOff => T(
        "Listening to the PC's sound: off. Lyrics follow the player's clock only and the scenery moves on its own. Click to turn it back on.",
        "Écoute du son du PC : coupée. Les paroles suivent seulement l'horloge du lecteur et le décor bouge tout seul. Cliquer pour la réactiver.");
    public static string Previous => T("Previous", "Précédente");
    public static string PlayPause => T("Play / pause", "Lecture / pause");
    public static string Next => T("Next", "Suivante");

    // messages
    public static string WaitingForMusic => T(
        "Play a song in your music app (Spotify, Apple Music, a web browser…). The lyrics will show up here.",
        "Lancez un morceau dans votre appli de musique (Spotify, Apple Music, un navigateur…). Les paroles s'afficheront ici.");
    public static string MediaUnavailable => T(
        "Windows won't say what's playing on this PC (Windows 10 version 1809 or later is needed).",
        "Windows ne donne pas la lecture en cours sur ce PC (il faut Windows 10 version 1809 ou plus récent).");
    public static string Searching => T("Looking for lyrics…", "Recherche des paroles…");
    public static string NoLyrics => T("No lyrics found for this song", "Pas de paroles pour ce titre");
    public static string Instrumental => T("♪ Instrumental", "♪ Instrumental");
    public static string Listening => T("♪ Listening to the song to write its lyrics…", "♪ Écoute du morceau pour en écrire les paroles…");

    // modèles de voix téléchargés en arrière-plan
    public static string Downloading => T("Downloading voice models… {0} %", "Téléchargement des modèles de voix… {0} %");

    // mise à jour
    public static string UpdateTitle => T("Update available", "Nouvelle version");
    public static string UpdatePrompt => T("LyricSky {0} is available (you have {1}).\n\nOpen the download page?",
        "LyricSky {0} est disponible (vous avez la {1}).\n\nOuvrir la page de téléchargement ?");

    // plantage
    public static string CrashTitle => T("LyricSky stopped", "LyricSky s'est arrêté");
    public static string Crash => T("Something went wrong and LyricSky has to close.\n\nDetails were saved in:\n{0}",
        "Un problème est survenu et LyricSky doit se fermer.\n\nLes détails sont dans :\n{0}");
}

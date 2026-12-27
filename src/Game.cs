using System.Diagnostics;
using System.Runtime.InteropServices;
namespace LyricSky;

// Un jeu tourne-t-il ? Alors LyricSky lui laisse tout le processeur (voir Regime dans MainWindow).
// Deux signes : une appli occupe tout l'écran (Windows le dit lui-même), ou un jeu connu tourne, même en fenêtre ou derrière.
static class Game
{
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    static readonly string[] Known = { "fm" };   // Football Manager

    // ownFullScreen : c'est LyricSky qui occupe l'écran, le premier signe ne veut alors rien dire
    public static bool Running(bool ownFullScreen)
    {
        try
        {
            // 2 = une appli en plein écran, 3 = un jeu Direct3D en plein écran exclusif
            if (!ownFullScreen && SHQueryUserNotificationState(out int s) == 0 && s is 2 or 3) return true;
        }
        catch { }
        foreach (var name in Known)
            try { var p = Process.GetProcessesByName(name); foreach (var x in p) x.Dispose(); if (p.Length > 0) return true; } catch { }
        return false;
    }
}

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace LyricSky;

// Déplacement de la petite fenêtre à la souris. Celui de Windows (DragMove) la bloque au bord de l'écran : ici elle peut en
// sortir jusqu'à 90 % de chaque côté, mais un dixième reste toujours visible sur l'écran le plus proche, pour la rattraper.
static class FreeMove
{
    const double Keep = 0.10; const int MinKeep = 24;   // part toujours visible (au moins 24 pixels)

    // à appeler sur un clic gauche : suit la souris jusqu'au relâchement, puis appelle done
    public static void Drag(Window w, Action done)
    {
        var h = new WindowInteropHelper(w).Handle;
        if (h == IntPtr.Zero || !GetCursorPos(out var c0) || !GetWindowRect(h, out var r0)) return;
        void Move(object? _, MouseEventArgs e)
        {
            if (!GetCursorPos(out var c)) return;
            var (x, y) = Fit(r0.L + c.X - c0.X, r0.T + c.Y - c0.Y, r0.R - r0.L, r0.B - r0.T, MonitorFromPoint(c, 2));
            SetWindowPos(h, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010);   // ni taille, ni ordre, ni activation
        }
        void End(object? _, EventArgs e)
        {
            w.MouseMove -= Move; w.MouseLeftButtonUp -= Up; w.LostMouseCapture -= End;
            done();
        }
        void Up(object? _, MouseButtonEventArgs e) => w.ReleaseMouseCapture();   // déclenche End
        w.MouseMove += Move; w.MouseLeftButtonUp += Up; w.LostMouseCapture += End;
        if (!w.CaptureMouse()) End(null, EventArgs.Empty);
    }

    // remet la fenêtre en partie sur un écran si elle en est trop sortie (démarrage, écran débranché, résolution changée)
    public static void Rescue(Window w)
    {
        var h = new WindowInteropHelper(w).Handle;
        if (h == IntPtr.Zero || !GetWindowRect(h, out var r)) return;
        var (x, y) = Fit(r.L, r.T, r.R - r.L, r.B - r.T, MonitorFromWindow(h, 2));
        if (x != r.L || y != r.T) SetWindowPos(h, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010);
    }

    static (int x, int y) Fit(int x, int y, int w, int h, IntPtr mon)
    {
        var mi = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(mon, ref mi)) return (x, y);
        var m = mi.Monitor;
        int kw = Math.Min(w, Math.Max(MinKeep, (int)(w * Keep))), kh = Math.Min(h, Math.Max(MinKeep, (int)(h * Keep)));
        return (Math.Clamp(x, m.L - (w - kw), m.R - kw), Math.Clamp(y, m.T - (h - kh), m.B - kh));
    }

    [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct RC { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int Size; public RC Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out PT p);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RC r);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(PT p, uint flags);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
}

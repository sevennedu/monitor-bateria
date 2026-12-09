using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace MonitorBateria {
    // Strip with every device's battery (and a compact Spotify player when it is open), drawn over the empty part of the taskbar, left of the tray icons.
    // shortcut: a topmost window re-raised every second, not a real taskbar band (Windows 11 has no API for those).
    class BarraTarefas : Window {
        readonly List<Dispositivo> dispositivos;
        readonly StackPanel linha = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        readonly Border fundo;
        readonly HudSpotify musica = new HudSpotify(() => { }, true);
        readonly DispatcherTimer relogio = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) }; // fast enough to slide in with an auto-hidden taskbar
        static readonly FontFamily Icones = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        IntPtr hwnd;

        public BarraTarefas(List<Dispositivo> dispositivos, Action clique) {
            this.dispositivos = dispositivos;
            Title = "Monitor de Bateria - barra";
            WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
            ShowInTaskbar = false; Topmost = true; ResizeMode = ResizeMode.NoResize; ShowActivated = false;
            SizeToContent = SizeToContent.Width; FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            fundo = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(0, 5, 0, 5),
                Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), Child = linha, Cursor = Cursors.Hand }; // alpha 1 keeps it clickable
            fundo.MouseEnter += delegate { fundo.Background = new SolidColorBrush(Color.FromArgb(28, 128, 128, 128)); };
            fundo.MouseLeave += delegate { fundo.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)); };
            fundo.MouseLeftButtonUp += delegate { clique(); };
            var tudo = new StackPanel { Orientation = Orientation.Horizontal };
            tudo.Children.Add(musica); tudo.Children.Add(fundo);
            Content = tudo;
            SourceInitialized += delegate {
                hwnd = new WindowInteropHelper(this).Handle;
                SetWindowLong(hwnd, -20, GetWindowLong(hwnd, -20) | 0x80 | 0x08000000); // tool window, never takes focus
            };
            relogio.Tick += delegate { try { Encaixar(); } catch (Exception e) { Log.Erro(e); } };
            relogio.Start();
            Atualizar();
        }

        // Rides along with the taskbar (also while an auto-hidden one slides in) and stays above it.
        void Encaixar() {
            RECT tb = new RECT(), bandeja = new RECT();
            IntPtr barra = FindWindow("Shell_TrayWnd", null);
            if (Config.Barra != 1 || barra == IntPtr.Zero || !GetWindowRect(barra, out tb) || !(dispositivos.Any(d => d.Visivel) || musica.Ativo)) {
                if (IsVisible) Hide(); return;
            }
            var abd = new AppBarData(); abd.cbSize = Marshal.SizeOf(abd);
            bool autoOculta = (SHAppBarMessage(4, ref abd) & 1) != 0; // ABM_GETSTATE, ABS_AUTOHIDE
            int fundoTela = System.Windows.Forms.Screen.FromHandle(barra).Bounds.Bottom;
            // Auto-hidden taskbar: just follow it (a screen-sized app window is not a game). Fixed taskbar: step aside for full screen.
            if (autoOculta ? tb.Top >= fundoTela - 4 : TelaCheia()) { if (IsVisible) Hide(); return; }
            double esc = GetDpiForWindow(barra) / 96.0;
            IntPtr tray = FindWindowEx(barra, IntPtr.Zero, "TrayNotifyWnd", null);
            int direita = tray != IntPtr.Zero && GetWindowRect(tray, out bandeja) ? bandeja.Left : tb.Right - (int)(300 * esc);
            double altura = (tb.Bottom - tb.Top) / esc;
            if (Height != altura) Height = altura;
            if (!IsVisible) Show();
            int x = direita - (int)Math.Round((ActualWidth + 4) * esc);
            SetWindowPos(hwnd, new IntPtr(-1), x, tb.Top, 0, 0, 0x1 | 0x10); // move + stay on top, no resize, no focus
        }

        // shortcut: SHQueryUserNotificationState reports "busy" for any screen-sized window, so check the window itself.
        static bool TelaCheia() {
            IntPtr fg = GetForegroundWindow(); RECT r = new RECT();
            if (fg == IntPtr.Zero || IsZoomed(fg) || !GetWindowRect(fg, out r)) return false; // maximized windows overflow the screen by a few px
            var c = new StringBuilder(64); GetClassName(fg, c, 64);
            if (c.ToString() == "Progman" || c.ToString() == "WorkerW") return false; // the desktop itself
            var t = System.Windows.Forms.Screen.FromHandle(fg).Bounds;
            return r.Left <= t.Left && r.Top <= t.Top && r.Right >= t.Right && r.Bottom >= t.Bottom;
        }

        public void Atualizar() {
            bool claro;
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                claro = k != null && (k.GetValue("SystemUsesLightTheme") as int? ?? 0) == 1;
            var texto = claro ? Color.FromRgb(27, 27, 27) : Colors.White;
            var apagado = Color.FromArgb(120, texto.R, texto.G, texto.B);
            musica.Tingir(claro);
            fundo.Visibility = dispositivos.Any(d => d.Visivel) ? Visibility.Visible : Visibility.Collapsed;
            linha.Children.Clear();
            var dicas = new List<string>();
            foreach (var d in dispositivos.Where(x => x.Visivel)) {
                bool ativo = d.Nivel.HasValue && d.Estado != Estado.SemSinal && d.Estado != Estado.Procurando;
                bool carregando = d.Estado == Estado.Carregando || d.Estado == Estado.Carregado;
                bool fraco = ativo && !carregando && Config.Aviso > 0 && d.Nivel < Config.Aviso;
                var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(5, 0, 5, 0) };
                item.Children.Add(new TextBlock { Text = d.Icone, FontFamily = Icones, FontSize = 14, VerticalAlignment = VerticalAlignment.Center,
                    Foreground = new SolidColorBrush(ativo ? texto : apagado), Margin = new Thickness(0, 0, 5, 0) });
                if (carregando) item.Children.Add(new TextBlock { Text = "", FontFamily = Icones, FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
                    Foreground = new SolidColorBrush(Cores.Hex(claro ? "#2563EB" : "#60A5FA")), Margin = new Thickness(0, 0, 2, 0) });
                item.Children.Add(new TextBlock { Text = ativo ? d.Nivel + "%" : "--", FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                    Foreground = new SolidColorBrush(fraco ? Cores.Hex(claro ? "#DC2626" : "#F87171") : ativo ? texto : apagado) });
                linha.Children.Add(item);
                dicas.Add(d.Nome + ": " + (ativo ? d.Nivel + "% · " : "") + Cores.Texto(d.Estado));
            }
            fundo.ToolTip = string.Join("\n", dicas) + "\nClique para abrir o painel";
        }

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct AppBarData { public int cbSize; public IntPtr hWnd; public uint msg, edge; public RECT rc; public IntPtr lParam; }
        [DllImport("shell32.dll")] static extern uint SHAppBarMessage(uint msg, ref AppBarData d);
        [DllImport("user32.dll")] static extern IntPtr FindWindow(string c, string w);
        [DllImport("user32.dll")] static extern IntPtr FindWindowEx(IntPtr pai, IntPtr depois, string c, string w);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr depois, int x, int y, int cx, int cy, uint f);
    }
}

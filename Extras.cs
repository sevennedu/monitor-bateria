using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MonitorBateria {
    // Small card in the corner when Spotify starts a new song.
    class AvisoMusica : Window {
        static AvisoMusica atual;

        public static void Mostrar(Faixa f) {
            if (atual != null) atual.Close();
            atual = new AvisoMusica(f); atual.Show();
        }

        AvisoMusica(Faixa f) {
            WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false; Topmost = true; ShowActivated = false; Focusable = false; SizeToContent = SizeToContent.WidthAndHeight;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var capa = new Border { Width = 48, Height = 48, CornerRadius = new CornerRadius(6), Background = Cores.B("#2A2D35"), Margin = new Thickness(0, 0, 12, 0) };
            try {
                if (f.Capa != null) {
                    var img = new BitmapImage(); img.BeginInit(); img.CacheOption = BitmapCacheOption.OnLoad; img.DecodePixelWidth = 96; img.StreamSource = new MemoryStream(f.Capa); img.EndInit();
                    capa.Background = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
                }
            } catch (Exception e) { Log.Erro(e); }
            g.Children.Add(capa);
            var t = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 240 };
            t.Children.Add(new TextBlock { Text = "Tocando agora", FontSize = 11, Foreground = Cores.B("#1ED760") });
            t.Children.Add(new TextBlock { Text = f.Titulo, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis });
            t.Children.Add(new TextBlock { Text = f.Artista, FontSize = 12, Foreground = Cores.B("#A7A7A7"), TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(t, 1); g.Children.Add(t);
            Content = new Border { Child = g, Background = Cores.B("#1C1F27"), CornerRadius = new CornerRadius(12), Padding = new Thickness(12),
                BorderBrush = Cores.B("#2C313C"), BorderThickness = new Thickness(1), Margin = new Thickness(8) };
            IsHitTestVisible = false; // never steals a click
            Opacity = 0;
            Loaded += delegate {
                var a = SystemParameters.WorkArea;
                double baixo = a.Bottom; if (a.Height >= SystemParameters.PrimaryScreenHeight - 1) baixo -= 52; // auto-hidden taskbar: stay above it, like the panel
                Left = a.Right - ActualWidth - 8; Top = baixo - ActualHeight - 8;
                BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)));
                var fim = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
                fim.Tick += delegate {
                    fim.Stop();
                    var sai = new DoubleAnimation(0, TimeSpan.FromMilliseconds(300));
                    sai.Completed += delegate { Close(); };
                    BeginAnimation(OpacityProperty, sai);
                };
                fim.Start();
            };
            Closed += delegate { if (atual == this) atual = null; };
        }
    }

    // Battery samples per device (historico.csv next to the exe, last 7 days) and how long the charge should last.
    static class Historico {
        public class Ponto { public DateTime Em; public int Nivel; public bool Carregando; }
        static readonly Dictionary<string, List<Ponto>> pontos = new Dictionary<string, List<Ponto>>();
        static bool carregado;
        static string Arquivo { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "historico.csv"); } }
        const string Formato = "yyyy-MM-dd HH:mm";

        static void Carregar() {
            if (carregado) return; carregado = true;
            try {
                if (!File.Exists(Arquivo)) return;
                var limite = DateTime.Now.AddDays(-7); int velhos = 0;
                foreach (var l in File.ReadAllLines(Arquivo)) {
                    var p = l.Split(new[] { ',' }, 4); DateTime em; int n;
                    if (p.Length != 4 || !DateTime.TryParseExact(p[0], Formato, CultureInfo.InvariantCulture, DateTimeStyles.None, out em) || !int.TryParse(p[1], out n)) continue;
                    if (em < limite) { velhos++; continue; }
                    Lista(p[3]).Add(new Ponto { Em = em, Nivel = n, Carregando = p[2] == "1" });
                }
                if (velhos > 0) File.WriteAllLines(Arquivo, pontos.SelectMany(kv => kv.Value.Select(x => Linha(kv.Key, x))));
            } catch (Exception e) { Log.Erro(e); }
        }

        static List<Ponto> Lista(string nome) { List<Ponto> l; if (!pontos.TryGetValue(nome, out l)) pontos[nome] = l = new List<Ponto>(); return l; }
        static string Linha(string nome, Ponto p) { return p.Em.ToString(Formato, CultureInfo.InvariantCulture) + "," + p.Nivel + "," + (p.Carregando ? 1 : 0) + "," + nome; }

        // A sample on every change, otherwise one every 15 minutes.
        public static void Registrar(string nome, int nivel, bool carregando) {
            Carregar();
            var l = Lista(nome); var u = l.LastOrDefault();
            if (u != null && u.Nivel == nivel && u.Carregando == carregando && (DateTime.Now - u.Em).TotalMinutes < 15) return;
            var p = new Ponto { Em = DateTime.Now, Nivel = nivel, Carregando = carregando };
            l.Add(p);
            try { File.AppendAllText(Arquivo, Linha(nome, p) + Environment.NewLine); } catch (Exception e) { Log.Erro(e); }
        }

        public static List<Ponto> Ultimas(string nome, TimeSpan janela) {
            Carregar(); var desde = DateTime.Now - janela;
            return Lista(nome).Where(p => p.Em >= desde).ToList();
        }

        // Hours left, from the discharge since the last charge (needs at least 30 min and 2% of drop).
        public static double? HorasRestantes(List<Ponto> l) {
            if (l.Count < 2 || l[l.Count - 1].Carregando) return null;
            int i = l.Count - 1;
            while (i > 0 && !l[i - 1].Carregando && l[i - 1].Nivel >= l[i].Nivel - 1) i--; // 1% of jitter is not a charge
            Ponto ini = l[i], fim = l[l.Count - 1];
            double horas = (fim.Em - ini.Em).TotalHours, queda = ini.Nivel - fim.Nivel;
            if (horas < 0.5 || queda < 2) return null;
            return fim.Nivel / (queda / horas);
        }

        public static string Duracao(double h) {
            return h < 1 ? "menos de 1 h" : h < 48 ? "~" + Math.Round(h) + " h" : "~" + Math.Round(h / 24) + " dias";
        }
    }

    // Checks the GitHub releases and swaps the exe in place when the user clicks Atualizar.
    static class Atualizador {
        public const string Versao = "1.9.2";
        const string Repo = "https://api.github.com/repos/sevennedu/monitor-bateria/releases/latest";
        public static string Nova, Url; public static long Tamanho;
        public static event Action Disponivel; // background thread

        public static void Iniciar() {
            Limpar();
            var t = new Thread(() => { Thread.Sleep(TimeSpan.FromSeconds(30)); while (true) { Verificar(); Thread.Sleep(TimeSpan.FromHours(12)); } });
            t.IsBackground = true; t.Start();
        }

        static HttpWebRequest Pedido(string url) {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var r = (HttpWebRequest)WebRequest.Create(url);
            r.UserAgent = "MonitorBateria/" + Versao; r.Timeout = 30000;
            return r;
        }

        static void Verificar() {
            try {
                Dictionary<string, object> d;
                using (var resp = Pedido(Repo).GetResponse()) using (var l = new StreamReader(resp.GetResponseStream()))
                    d = new JavaScriptSerializer().DeserializeObject(l.ReadToEnd()) as Dictionary<string, object>;
                var tag = SpotifyConta.Texto(d, "tag_name");
                var exe = SpotifyConta.Lista(d, "assets").FirstOrDefault(a => SpotifyConta.Texto(a, "name") == "MonitorBateria.exe");
                if (tag == null || exe == null || !MaisNova(tag, Versao)) return;
                Nova = tag.TrimStart('v'); Url = SpotifyConta.Texto(exe, "browser_download_url"); Tamanho = Convert.ToInt64(SpotifyConta.Campo(exe, "size"));
                var e = Disponivel; if (e != null) e();
            } catch (WebException) { } // offline: try again later
            catch (Exception e) { Log.Erro(e); }
        }

        public static bool MaisNova(string tag, string atual) {
            Version a, b;
            return Version.TryParse(tag.TrimStart('v'), out a) && Version.TryParse(atual, out b) && a > b;
        }

        // Blocks (run off the UI thread). Null = the new version was started and this one must exit.
        public static string Aplicar() {
            var exe = Process.GetCurrentProcess().MainModule.FileName; var pasta = Path.GetDirectoryName(exe);
            string novo = Path.Combine(pasta, "MonitorBateria.novo.exe"), antigo = Path.Combine(pasta, "MonitorBateria.antigo.exe");
            try {
                using (var resp = Pedido(Url).GetResponse()) using (var s = resp.GetResponseStream()) using (var f = File.Create(novo)) s.CopyTo(f);
                var b = File.ReadAllBytes(novo);
                if (b.Length != Tamanho || b.Length < 2 || b[0] != 'M' || b[1] != 'Z') { File.Delete(novo); return "O download veio incompleto. Tente de novo."; }
                if (File.Exists(antigo)) File.Delete(antigo);
                File.Move(exe, antigo); // Windows lets a running exe be renamed, not overwritten
                try { File.Move(novo, exe); } catch { File.Move(antigo, exe); throw; }
                Process.Start(exe, "--apos " + Process.GetCurrentProcess().Id);
                return null;
            } catch (Exception e) { Log.Erro(e); return "NÃ£o foi possÃ­vel atualizar: " + e.Message; }
        }

        static void Limpar() {
            try { var a = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "MonitorBateria.antigo.exe"); if (File.Exists(a)) File.Delete(a); } catch (Exception e) { Log.Erro(e); }
        }
    }
}

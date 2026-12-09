using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Windows.Foundation;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace MonitorBateria {
    // What Spotify is playing, as Windows' media session reports it (no login or Spotify API needed).
    class Faixa {
        public string Titulo, Artista;
        public bool Tocando;
        public TimeSpan Posicao, Duracao;
        public DateTimeOffset LidoEm; // when Spotify last reported Posicao
        public byte[] Capa;
        public float? Volume; // Spotify in the Windows mixer, 0..1; null until it has played some sound

        // Spotify only reports the position on changes, so the bar moves by the time elapsed since then.
        public TimeSpan PosicaoEm(DateTimeOffset agora) {
            var p = Tocando ? Posicao + (agora - LidoEm) : Posicao;
            return p < TimeSpan.Zero ? TimeSpan.Zero : Duracao > TimeSpan.Zero && p > Duracao ? Duracao : p;
        }

        public static string Tempo(TimeSpan t) {
            return t.TotalHours >= 1 ? string.Format("{0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds)
                                     : string.Format("{0}:{1:00}", (int)t.TotalMinutes, t.Seconds);
        }
    }

    static class Spotify {
        public static event Action<Faixa> Mudou; // null when Spotify is closed; raised on a background thread
        static GlobalSystemMediaTransportControlsSession sessao;
        static readonly AutoResetEvent acordar = new AutoResetEvent(false);

        // The WinRT awaiter lives in an SDK-only assembly, so wait on the operation directly (only on background threads).
        static T Esperar<T>(IAsyncOperation<T> op) {
            while (op.Status == AsyncStatus.Started) Thread.Sleep(5);
            return op.GetResults();
        }

        public static void Iniciar() { var t = new Thread(Laco); t.IsBackground = true; t.Start(); }

        static void Laco() {
            GlobalSystemMediaTransportControlsSessionManager gerente = null;
            string capaDe = null; byte[] capa = null;
            while (true) {
                try {
                    if (gerente == null) gerente = Esperar(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
                    var s = gerente.GetSessions().FirstOrDefault(x => x.SourceAppUserModelId.IndexOf("spotify", StringComparison.OrdinalIgnoreCase) >= 0);
                    sessao = s;
                    Faixa f = null;
                    if (s != null) {
                        var p = Esperar(s.TryGetMediaPropertiesAsync());
                        var t = s.GetTimelineProperties();
                        f = new Faixa { Titulo = p.Title, Artista = p.Artist, Posicao = t.Position, Duracao = t.EndTime - t.StartTime, LidoEm = t.LastUpdatedTime,
                                        Tocando = s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing };
                        if (f.Titulo + f.Artista != capaDe) { capaDe = f.Titulo + f.Artista; capa = LerCapa(p.Thumbnail); }
                        f.Capa = capa;
                        try { f.Volume = VolumeSpotify.Ler(); } catch (Exception e) { Log.Erro(e); }
                        if (string.IsNullOrEmpty(f.Titulo)) f = null; // Spotify open but nothing loaded
                    }
                    var m = Mudou; if (m != null) m(f);
                } catch (Exception e) { Log.Erro(e); gerente = null; }
                acordar.WaitOne(1000);
            }
        }

        static byte[] LerCapa(IRandomAccessStreamReference r) {
            if (r == null) return null;
            try {
                using (var s = Esperar(r.OpenReadAsync())) {
                    var leitor = new DataReader(s);
                    var b = new byte[Esperar(leitor.LoadAsync((uint)s.Size))];
                    leitor.ReadBytes(b); return b;
                }
            } catch (Exception e) { Log.Erro(e); return null; }
        }

        // Commands run off the UI thread, then the loop re-reads right away so the HUD reacts at once.
        static void Comando(Func<GlobalSystemMediaTransportControlsSession, IAsyncOperation<bool>> c) {
            var s = sessao; if (s == null) return;
            ThreadPool.QueueUserWorkItem(delegate {
                try { Esperar(c(s)); Thread.Sleep(150); acordar.Set(); } catch (Exception e) { Log.Erro(e); }
            });
        }
        public static void Anterior() { Comando(s => s.TrySkipPreviousAsync()); }
        public static void Alternar() { Comando(s => s.TryTogglePlayPauseAsync()); }
        public static void Proxima() { Comando(s => s.TrySkipNextAsync()); }
        public static void Ir(TimeSpan t) { Comando(s => s.TryChangePlaybackPositionAsync(t.Ticks)); }

        // Dragging fires many changes: one worker applies only the latest, off the UI thread (Core Audio needs MTA).
        static readonly object travaVolume = new object();
        static float? volumePendente; static bool aplicandoVolume;
        public static void DefinirVolume(float v) {
            lock (travaVolume) { volumePendente = v; if (aplicandoVolume) return; aplicandoVolume = true; }
            ThreadPool.QueueUserWorkItem(delegate {
                while (true) {
                    float p;
                    lock (travaVolume) { if (volumePendente == null) { aplicandoVolume = false; return; } p = volumePendente.Value; volumePendente = null; }
                    try { VolumeSpotify.Definir(p); } catch (Exception e) { Log.Erro(e); }
                }
            });
        }
    }

    // Mini player: in the panel (full size) or in the taskbar strip (compact). Cover, song,
    // previous / play-pause / next and a seek bar like Spotify's.
    class HudSpotify : Border {
        static readonly FontFamily Icones = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        static readonly Brush Verde = Cores.B("#1ED760");
        readonly bool compacto;
        readonly Border capa, trilho = new Border { CornerRadius = new CornerRadius(2) };
        readonly TextBlock titulo = new TextBlock { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly TextBlock artista = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        readonly TextBlock tocar = new TextBlock { FontFamily = Icones, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        readonly Ellipse circulo = new Ellipse();
        readonly List<TextBlock> setas = new List<TextBlock>();
        readonly TextBlock atual = new TextBlock { FontSize = 11, Width = 38, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock total = new TextBlock { FontSize = 11, Width = 38, VerticalAlignment = VerticalAlignment.Center };
        readonly Grid barra = new Grid { Background = Brushes.Transparent, Cursor = Cursors.Hand };
        readonly Border preenchido = new Border { CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left };
        readonly Ellipse bolinha = new Ellipse { HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Hidden };
        Brush texto = Brushes.White, secundario = Cores.B("#A7A7A7");
        Faixa faixa;
        // Volume (taskbar only): speaker icon toggles mute, bar drags, mouse wheel steps 5%.
        readonly StackPanel volume = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, Background = Brushes.Transparent };
        readonly TextBlock volIcone = new TextBlock { FontFamily = Icones, FontSize = 11, Width = 20, Height = 14, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, Background = Brushes.Transparent };
        readonly Grid volBarra = new Grid { Width = 64, Height = 14, Background = Brushes.Transparent, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
        readonly Border volTrilho = new Border { Height = 3, CornerRadius = new CornerRadius(2) };
        readonly Border volPreenchido = new Border { Height = 3, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left };
        readonly Ellipse volBolinha = new Ellipse { Width = 9, Height = 9, HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Hidden };
        float? volumeAtual; float antesDoMudo = 0.5f; bool volArrastando; DateTime volMexidoEm;
        double? arrastando; // fraction while the user drags the bar
        string capaDe;
        readonly Action aoMudarAltura;

        public HudSpotify(Action aoMudarAltura, bool compacto) {
            this.aoMudarAltura = aoMudarAltura; this.compacto = compacto;
            double lado = compacto ? 30 : 46;
            capa = new Border { Width = lado, Height = lado, CornerRadius = new CornerRadius(compacto ? 4 : 6), Background = Cores.B("#2A2D35"), VerticalAlignment = VerticalAlignment.Center };
            titulo.FontSize = compacto ? 12 : 13.5; artista.FontSize = compacto ? 11 : 12;
            trilho.Height = preenchido.Height = compacto ? 3 : 4;
            bolinha.Width = bolinha.Height = compacto ? 9 : 12;
            barra.Height = compacto ? 10 : 14;
            Visibility = Visibility.Collapsed;
            if (compacto) { Padding = new Thickness(4, 0, 2, 0); Margin = new Thickness(0, 0, 12, 0); VerticalAlignment = VerticalAlignment.Center; } // gap before the battery
            else { CornerRadius = new CornerRadius(12); Padding = new Thickness(10, 10, 10, 6); Margin = new Thickness(0, 4, 0, 4); Background = Cores.B("#22252D"); }

            var linha = new Grid();
            linha.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            linha.ColumnDefinitions.Add(new ColumnDefinition { Width = compacto ? new GridLength(150) : new GridLength(1, GridUnitType.Star) });
            linha.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            linha.Children.Add(capa);
            var textos = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(compacto ? 8 : 10, 0, compacto ? 4 : 8, 0) };
            textos.Children.Add(titulo); textos.Children.Add(artista);
            if (compacto) { barra.Margin = new Thickness(0, 3, 0, 0); textos.Children.Add(barra); } // no room for the times: they go in the tooltip
            Grid.SetColumn(textos, 1); linha.Children.Add(textos);
            var controles = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            controles.Children.Add(Botao("", "Faixa anterior", Spotify.Anterior, false));
            controles.Children.Add(Botao(null, "Tocar ou pausar", Spotify.Alternar, true));
            controles.Children.Add(Botao("", "Próxima faixa", Spotify.Proxima, false));
            Grid.SetColumn(controles, 2); linha.Children.Add(controles);
            if (compacto) {
                // Volume goes under the buttons, level with the seek bar, so the strip stays narrow.
                volBarra.Children.Add(volTrilho); volBarra.Children.Add(volPreenchido); volBarra.Children.Add(volBolinha);
                volume.Children.Add(volIcone); volume.Children.Add(volBarra); volume.HorizontalAlignment = HorizontalAlignment.Center;
                AutomationProperties.SetName(volBarra, "Volume do Spotify"); AutomationProperties.SetName(volIcone, "Silenciar o Spotify");
                linha.Children.Remove(controles);
                var direita = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                direita.Children.Add(controles); direita.Children.Add(volume);
                Grid.SetColumn(direita, 2); linha.Children.Add(direita);
                volBarra.MouseEnter += delegate { DesenharVolume(); };
                volBarra.MouseLeave += delegate { DesenharVolume(); };
                volBarra.MouseLeftButtonDown += (s, e) => { volBarra.CaptureMouse(); volArrastando = true; AplicarVolume(FracaoDe(volBarra, e)); e.Handled = true; };
                volBarra.MouseMove += (s, e) => { if (volArrastando) AplicarVolume(FracaoDe(volBarra, e)); };
                volBarra.MouseLeftButtonUp += (s, e) => { volArrastando = false; volBarra.ReleaseMouseCapture(); DesenharVolume(); e.Handled = true; };
                volume.MouseWheel += (s, e) => { if (volumeAtual != null) AplicarVolume(volumeAtual.Value + (e.Delta > 0 ? 0.05f : -0.05f)); e.Handled = true; };
                volIcone.MouseLeftButtonUp += (s, e) => {
                    if (volumeAtual == null) return;
                    if (volumeAtual > 0) { antesDoMudo = volumeAtual.Value; AplicarVolume(0); } else AplicarVolume(antesDoMudo > 0 ? antesDoMudo : 0.5f);
                    e.Handled = true;
                };
            }

            barra.Children.Add(trilho); barra.Children.Add(preenchido); barra.Children.Add(bolinha);
            AutomationProperties.SetName(barra, "Posição da música");
            if (compacto) Child = linha;
            else {
                var pilha = new StackPanel(); Child = pilha;
                pilha.Children.Add(linha);
                var tempo = new Grid { Margin = new Thickness(0, 6, 0, 0) };
                tempo.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                tempo.ColumnDefinitions.Add(new ColumnDefinition());
                tempo.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                tempo.Children.Add(atual);
                barra.Margin = new Thickness(8, 0, 8, 0);
                Grid.SetColumn(barra, 1); tempo.Children.Add(barra);
                Grid.SetColumn(total, 2); tempo.Children.Add(total);
                pilha.Children.Add(tempo);
            }
            Tingir(false);

            barra.MouseEnter += delegate { Destacar(true); };
            barra.MouseLeave += delegate { if (arrastando == null) Destacar(false); };
            barra.MouseLeftButtonDown += (s, e) => { barra.CaptureMouse(); arrastando = Fracao(e); Desenhar(); e.Handled = true; };
            barra.MouseMove += (s, e) => { if (arrastando != null) { arrastando = Fracao(e); Desenhar(); } };
            barra.MouseLeftButtonUp += (s, e) => {
                e.Handled = true;
                if (arrastando == null) return;
                if (faixa != null) {
                    var alvo = TimeSpan.FromTicks((long)(faixa.Duracao.Ticks * arrastando.Value));
                    faixa.Posicao = alvo; faixa.LidoEm = DateTimeOffset.Now; // show the new spot until Spotify confirms it
                    Spotify.Ir(alvo);
                }
                arrastando = null; barra.ReleaseMouseCapture();
                if (!barra.IsMouseOver) Destacar(false);
                Desenhar();
            };
            barra.SizeChanged += delegate { Desenhar(); };

            var relogio = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            relogio.Tick += delegate { if (IsVisible) Desenhar(); };
            relogio.Start();
            Spotify.Mudou += f => Dispatcher.BeginInvoke(new Action(() => Mostrar(f)));
        }

        public bool Ativo { get { return Visibility == Visibility.Visible; } }

        // Colours for the background behind it: the panel is always dark, the taskbar follows the Windows theme.
        public void Tingir(bool claro) {
            texto = claro ? Cores.B("#1B1B1B") : Brushes.White;
            secundario = claro ? Cores.B("#5F5F5F") : Cores.B("#A7A7A7");
            titulo.Foreground = texto; artista.Foreground = secundario; atual.Foreground = total.Foreground = secundario;
            trilho.Background = claro ? Cores.B("#C8C8C8") : Cores.B("#4D4D4D");
            circulo.Fill = texto; tocar.Foreground = claro ? Brushes.White : Brushes.Black;
            bolinha.Fill = texto;
            foreach (var t in setas) t.Foreground = secundario;
            Escrever();
            volTrilho.Background = trilho.Background; volIcone.Foreground = secundario;
            DesenharVolume();
            Destacar(barra.IsMouseOver || arrastando != null);
        }

        double Fracao(MouseEventArgs e) { return FracaoDe(barra, e); }
        static double FracaoDe(FrameworkElement el, MouseEventArgs e) {
            var w = el.ActualWidth; return w <= 0 ? 0 : Math.Max(0, Math.Min(1, e.GetPosition(el).X / w));
        }

        void AplicarVolume(double v) {
            volumeAtual = (float)Math.Max(0, Math.Min(1, Math.Round(v, 2)));
            volMexidoEm = DateTime.Now; // keep the local value until the mixer has caught up
            Spotify.DefinirVolume(volumeAtual.Value);
            DesenharVolume();
        }

        void DesenharVolume() {
            if (volumeAtual == null) return;
            double v = volumeAtual.Value, w = volBarra.ActualWidth > 0 ? volBarra.ActualWidth : volBarra.Width;
            bool destaque = volArrastando || volBarra.IsMouseOver;
            volPreenchido.Width = v * w; volPreenchido.Background = destaque ? Verde : texto;
            volBolinha.Fill = texto; volBolinha.Visibility = destaque ? Visibility.Visible : Visibility.Hidden;
            volBolinha.Margin = new Thickness(Math.Max(0, Math.Min(w - 9, v * w - 4.5)), 0, 0, 0);
            volIcone.Text = v <= 0 ? "\uE74F" : v < 0.34 ? "\uE993" : v < 0.67 ? "\uE994" : "\uE995";
            volume.ToolTip = "Volume do Spotify: " + Math.Round(v * 100) + "%" + (v <= 0 ? " (sem som)" : "") + "\nClique no alto-falante para silenciar · role a roda do mouse para ajustar";
        }

        void Destacar(bool sim) { preenchido.Background = sim ? Verde : texto; bolinha.Visibility = sim ? Visibility.Visible : Visibility.Hidden; }

        void Mostrar(Faixa f) {
            bool antes = Ativo;
            if (arrastando == null) faixa = f;
            Visibility = f == null ? Visibility.Collapsed : Visibility.Visible;
            if (antes != (f != null)) aoMudarAltura();
            if (f == null) return;
            Escrever();
            if (compacto && !volArrastando && (DateTime.Now - volMexidoEm).TotalSeconds > 2) volumeAtual = f.Volume;
            volume.Visibility = compacto && volumeAtual != null ? Visibility.Visible : Visibility.Collapsed;
            DesenharVolume();
            tocar.Text = f.Tocando ? "" : ""; // pause / solid play
            if (f.Titulo + f.Artista != capaDe) { capaDe = f.Titulo + f.Artista; capa.Background = Imagem(f.Capa) ?? Cores.B("#2A2D35"); }
            Desenhar();
        }

        void Escrever() { if (faixa != null) { titulo.Text = faixa.Titulo; artista.Text = faixa.Artista; } }

        static Brush Imagem(byte[] b) {
            if (b == null || b.Length == 0) return null;
            try {
                var img = new BitmapImage();
                img.BeginInit(); img.CacheOption = BitmapCacheOption.OnLoad; img.DecodePixelWidth = 92; img.StreamSource = new MemoryStream(b); img.EndInit();
                var pincel = new ImageBrush(img) { Stretch = Stretch.UniformToFill }; pincel.Freeze(); return pincel;
            } catch (Exception e) { Log.Erro(e); return null; }
        }

        void Desenhar() {
            if (faixa == null) return;
            var dur = faixa.Duracao;
            var pos = arrastando != null ? TimeSpan.FromTicks((long)(dur.Ticks * arrastando.Value)) : faixa.PosicaoEm(DateTimeOffset.Now);
            double frac = dur.Ticks > 0 ? (double)pos.Ticks / dur.Ticks : 0, w = barra.ActualWidth, b = bolinha.Width;
            preenchido.Width = Math.Max(0, frac * w);
            bolinha.Margin = new Thickness(Math.Max(0, Math.Min(w - b, frac * w - b / 2)), 0, 0, 0);
            atual.Text = Faixa.Tempo(pos); total.Text = Faixa.Tempo(dur);
            ToolTip = faixa.Titulo + " · " + faixa.Artista + "\n" + atual.Text + " / " + total.Text;
        }

        Button Botao(string glifo, string dica, Action acao, bool principal) {
            UIElement conteudo;
            double d = compacto ? 22 : 32;
            if (principal) {
                tocar.FontSize = compacto ? 10 : 15;
                var g = new Grid { Width = d, Height = d };
                g.Children.Add(circulo); g.Children.Add(tocar); conteudo = g;
            } else {
                var t = new TextBlock { Text = glifo, FontFamily = Icones, FontSize = compacto ? 11 : 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                setas.Add(t); conteudo = t;
            }
            var b = new Button { Content = conteudo, Width = principal ? d + 6 : 30, Height = compacto ? 28 : 36, Cursor = Cursors.Hand, ToolTip = dica,
                                 Template = SemBorda(), Background = Brushes.Transparent };
            AutomationProperties.SetName(b, dica);
            b.Click += delegate { acao(); };
            if (!principal) {
                var t = (TextBlock)conteudo;
                b.MouseEnter += delegate { t.Foreground = texto; };
                b.MouseLeave += delegate { t.Foreground = secundario; };
            }
            return b;
        }

        static ControlTemplate SemBorda() {
            var t = new ControlTemplate(typeof(Button));
            var f = new FrameworkElementFactory(typeof(Border));
            f.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            f.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
            t.VisualTree = f; return t;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using Draw = System.Drawing;

namespace MonitorBateria {
    static class Programa {
        [STAThread]
        static int Main(string[] args) {
            if (args.Contains("--teste")) return Teste.Rodar();
            if (args.Contains("--hid")) return Diagnostico.Rodar();
            int i = Array.IndexOf(args, "--apos"), pid; // started by an update: wait for the old version to exit
            if (i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out pid))
                try { Process.GetProcessById(pid).WaitForExit(15000); } catch (ArgumentException) { }
            bool novo; var mutex = new Mutex(true, "MonitorBateria.Instancia", out novo);
            var sinal = new EventWaitHandle(false, EventResetMode.AutoReset, "MonitorBateria.Mostrar");
            if (!novo) { sinal.Set(); return 0; } // already running: ask it to show the panel
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Erro(e.ExceptionObject);
            Config.Carregar();
            try { if (Inicializacao.Ativa) Inicializacao.Ativa = true; } catch (Exception e) { Log.Erro(e); } // repairs entries from older versions and a moved exe
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) => { Log.Erro(e.Exception); e.Handled = true; };
            var bandeja = new Bandeja(app, !args.Contains("--bandeja"));
            var ouvinte = new Thread(() => { while (sinal.WaitOne()) app.Dispatcher.BeginInvoke(new Action(bandeja.MostrarPainel)); });
            ouvinte.IsBackground = true; ouvinte.Start();
            app.Run();
            bandeja.Dispose(); GC.KeepAlive(mutex);
            return 0;
        }
    }

    static class Cores {
        public static Color Hex(string h) { return (Color)ColorConverter.ConvertFromString(h); }
        public static SolidColorBrush B(string h) { var b = new SolidColorBrush(Hex(h)); b.Freeze(); return b; }
        public static Color PorNivel(int? n, Estado e) {
            if (n == null || e == Estado.SemSinal || e == Estado.Procurando) return Hex("#7C8594");
            if (e == Estado.Carregando || e == Estado.Carregado) return Hex("#60A5FA");
            if (n >= 50) return Hex("#34D399");
            if (n >= 20) return Hex("#FBBF24");
            return Hex("#F87171");
        }
        public static string Texto(Estado e) {
            switch (e) {
                case Estado.Procurando: return "Receptor não encontrado";
                case Estado.SemSinal: return "Desligado ou fora de alcance";
                case Estado.Carregando: return "Carregando";
                case Estado.Carregado: return "Carga completa";
                case Estado.Dormindo: return "Em repouso";
                default: return "Conectado";
            }
        }
    }

    class Bandeja : IDisposable {
        readonly Application app;
        readonly Forms.NotifyIcon icone = new Forms.NotifyIcon();
        readonly List<Dispositivo> dispositivos = new List<Dispositivo> { new MouseAttackShark(), new FoneMchoseV9Pro(),
            new Logitech(1), new Logitech(2), new Logitech(3), new Logitech(4), new Logitech(5), new Logitech(6), new Logitech(0xFF) };
        readonly HashSet<Dispositivo> avisados = new HashSet<Dispositivo>();
        readonly Painel painel;
        readonly BarraTarefas barra;

        public Bandeja(Application app, bool abrirPainel) {
            this.app = app;
            painel = new Painel(dispositivos, Sair, Atualizar);
            barra = new BarraTarefas(dispositivos, AlternarPainel);
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Abrir painel", null, delegate { MostrarPainel(); });
            menu.Items.Add("Atualizar agora", null, delegate { foreach (var d in dispositivos) d.Consultar(); });
            menu.Items.Add("Sair", null, delegate { Sair(); });
            icone.ContextMenuStrip = menu;
            // The app's own icon, embedded by instalar.ps1 in several sizes so the tray gets a sharp one; the numbers live in the taskbar strip.
            try { using (var s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("icone.ico")) icone.Icon = new Draw.Icon(s, Forms.SystemInformation.SmallIconSize); }
            catch (Exception e) { Log.Erro(e); icone.Icon = Draw.SystemIcons.Application; }
            icone.MouseClick += (s, e) => { if (e.Button == Forms.MouseButtons.Left) AlternarPainel(); };
            icone.Visible = true;
            foreach (var d in dispositivos) { d.Mudou += () => app.Dispatcher.BeginInvoke(new Action(Atualizar)); d.Iniciar(); }
            var bt = new Thread(LacoBluetooth); bt.IsBackground = true; bt.Start();
            Spotify.Iniciar();
            Spotify.Trocou += f => app.Dispatcher.BeginInvoke(new Action(() => { if (Config.AvisoMusica == 1) AvisoMusica.Mostrar(f); }));
            Atualizador.Disponivel += () => app.Dispatcher.BeginInvoke(new Action(() => {
                painel.MostrarAtualizacao();
                icone.ShowBalloonTip(8000, "Nova versão do Monitor de Bateria", "A versão " + Atualizador.Nova + " está disponível. Abra o painel para atualizar.", Forms.ToolTipIcon.Info);
            }));
            Atualizador.Iniciar();
            Atualizar();
            if (abrirPainel) app.Dispatcher.BeginInvoke(new Action(MostrarPainel));
        }

        void LacoBluetooth() {
            while (true) {
                try { var lidos = Bluetooth.Ler(); app.Dispatcher.BeginInvoke(new Action(() => MesclarBluetooth(lidos))); }
                catch (Exception e) { Log.Erro(e); }
                Thread.Sleep(TimeSpan.FromSeconds(Math.Max(30, Config.Intervalo)));
            }
        }

        // Runs on the UI thread: adds new Bluetooth devices, updates known ones, hides the ones that went away.
        void MesclarBluetooth(List<Bluetooth.Leitura> lidos) {
            var conhecidos = dispositivos.OfType<DispositivoBluetooth>().ToList();
            foreach (var d in conhecidos) if (!lidos.Any(l => l.Id == d.Id) && d.Estado != Estado.Procurando) { d.Estado = Estado.Procurando; d.Nivel = null; }
            foreach (var l in lidos) {
                var d = conhecidos.FirstOrDefault(c => c.Id == l.Id);
                if (d == null) { d = new DispositivoBluetooth(l.Id, l.Nome); dispositivos.Add(d); }
                d.Nivel = l.Nivel; d.Estado = Estado.Ligado; d.Atualizado = DateTime.Now;
            }
            Atualizar();
        }

        void AlternarPainel() { if (painel.IsVisible) painel.Hide(); else MostrarPainel(); }
        public void MostrarPainel() { painel.Posicionar(); painel.Show(); painel.Activate(); }

        void Atualizar() {
            painel.Atualizar(); barra.Atualizar();
            var visiveis = dispositivos.Where(d => d.Visivel).ToList();
            var partes = visiveis.Select(d => (d.Nome.StartsWith("Fone") ? "Fone" : d.Nome) + " " + (d.Nivel.HasValue && d.Estado != Estado.SemSinal && d.Estado != Estado.Procurando ? d.Nivel + "%" : "--"));
            var dica = visiveis.Count == 0 ? "Monitor de Bateria: nenhum dispositivo" : string.Join("  ·  ", partes);
            icone.Text = dica.Length > 63 ? dica.Substring(0, 63) : dica;
            foreach (var d in dispositivos) {
                bool carregando = d.Estado == Estado.Carregando || d.Estado == Estado.Carregado;
                if (d.Visivel && d.Nivel.HasValue && (d.Estado == Estado.Ligado || carregando)) Historico.Registrar(d.Nome, d.Nivel.Value, carregando);
                if (Config.Aviso > 0 && d.Nivel.HasValue && d.Nivel < Config.Aviso && !carregando && d.Estado != Estado.SemSinal && !avisados.Contains(d)) {
                    avisados.Add(d);
                    icone.ShowBalloonTip(8000, "Bateria fraca", d.Nome + " está com " + d.Nivel + "%. Hora de carregar.", Forms.ToolTipIcon.Warning);
                }
                if (d.Nivel.HasValue && (d.Nivel >= Config.Aviso + 5 || carregando)) avisados.Remove(d);
            }
        }

        void Sair() { icone.Visible = false; app.Shutdown(); }
        public void Dispose() { icone.Visible = false; icone.Dispose(); }
    }

    class Painel : Window {
        readonly List<Dispositivo> dispositivos;
        readonly StackPanel lista = new StackPanel();
        readonly TextBlock subtitulo = new TextBlock();
        static readonly FontFamily Fonte = new FontFamily("Segoe UI Variable Display, Segoe UI");
        static readonly FontFamily Icones = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        readonly Border raiz;
        readonly StackPanel ajustes = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(2, 4, 0, 2) };
        static readonly string[][] FundosTema = { new[] { "#1C1F27", "#14161C" }, new[] { "#16203A", "#0C1222" }, new[] { "#261C30", "#16111C" } };

        public Painel(List<Dispositivo> dispositivos, Action sair, Action aoMudar) {
            this.dispositivos = dispositivos;
            Title = "Monitor de Bateria"; Width = 384; SizeToContent = SizeToContent.Height;
            WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true; FontFamily = Fonte;
            Deactivated += delegate { Hide(); };
            KeyDown += (s, e) => { if (e.Key == Key.Escape) Hide(); };
            Closing += (s, e) => { e.Cancel = true; Hide(); };

            raiz = new Border {
                Margin = new Thickness(14), CornerRadius = new CornerRadius(18), Padding = new Thickness(18),
                BorderBrush = Cores.B("#2C313C"), BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.45, Color = Colors.Black }
            };
            AplicarTema();
            var corpo = new StackPanel(); raiz.Child = corpo;

            var topo = new Grid { Margin = new Thickness(2, 0, 0, 14) };
            topo.ColumnDefinitions.Add(new ColumnDefinition());
            topo.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var titulos = new StackPanel();
            titulos.Children.Add(new TextBlock { Text = "Bateria", FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
            subtitulo.FontSize = 12; subtitulo.Foreground = Cores.B("#8B93A1"); subtitulo.Margin = new Thickness(0, 2, 0, 0);
            titulos.Children.Add(subtitulo);
            topo.Children.Add(titulos);
            var botoes = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            botoes.Children.Add(BotaoIcone("", "Atualizar agora", delegate { foreach (var d in dispositivos) d.Consultar(); }));
            botoes.Children.Add(BotaoIcone("", "Personalizar", delegate {
                ajustes.Visibility = ajustes.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
                Dispatcher.BeginInvoke(new Action(Posicionar));
            }));
            botoes.Children.Add(BotaoIcone("", "Fechar painel", delegate { Hide(); }));
            Grid.SetColumn(botoes, 1); topo.Children.Add(botoes);
            corpo.Children.Add(topo);
            corpo.Children.Add(lista);
            corpo.Children.Add(new HudSpotify(() => Dispatcher.BeginInvoke(new Action(() => { if (IsVisible) Posicionar(); })), false));

            ajustes.Children.Add(new TextBlock { Text = "PERSONALIZAR", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Cores.B("#6B7383"), Margin = new Thickness(0, 4, 0, 6) });
            ajustes.Children.Add(Ajuste("Aviso de bateria fraca", () => Config.Aviso == 0 ? "Desligado" : "Abaixo de " + Config.Aviso + "%",
                () => Config.Aviso = Config.Proximo(Config.Avisos, Config.Aviso), aoMudar));
            ajustes.Children.Add(Ajuste("Mostrar na barra de tarefas", () => Config.Barra == 1 ? "Sim" : "Não",
                () => Config.Barra = 1 - Config.Barra, aoMudar));
            ajustes.Children.Add(Ajuste("Atualizar o fone a cada", () => Config.Intervalo + " segundos",
                () => Config.Intervalo = Config.Proximo(Config.Intervalos, Config.Intervalo), aoMudar));
            ajustes.Children.Add(Ajuste("Aviso de música nova", () => Config.AvisoMusica == 1 ? "Sim" : "Não", () => Config.AvisoMusica = 1 - Config.AvisoMusica, aoMudar));
            ajustes.Children.Add(Ajuste("Volume do Spotify", () => !SpotifyConta.Conectada ? "Mixer do Windows" : SpotifyConta.Completa ? "Conta Spotify" : "Reconectar conta", () => {
                if (SpotifyConta.Completa) SpotifyConta.Desconectar();
                else { Hide(); new ConectarSpotify(delegate { }).Show(); }
            }, aoMudar));
            ajustes.Children.Add(Ajuste("Cor do painel", () => Config.Temas[Config.Tema],
                () => { Config.Tema = (Config.Tema + 1) % Config.Temas.Length; AplicarTema(); }, aoMudar));
            corpo.Children.Add(ajustes);

            var rodape = new Grid { Margin = new Thickness(2, 10, 0, 0) };
            rodape.ColumnDefinitions.Add(new ColumnDefinition());
            rodape.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var inicio = new CheckBox { Content = "Iniciar com o Windows", Foreground = Cores.B("#B4BCC8"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, IsChecked = Inicializacao.Ativa };
            inicio.Checked += delegate { Inicializacao.Ativa = true; };
            inicio.Unchecked += delegate { Inicializacao.Ativa = false; };
            rodape.Children.Add(inicio);
            var sairBtn = BotaoTexto("Sair", sair); Grid.SetColumn(sairBtn, 1); rodape.Children.Add(sairBtn);
            novidade.Child = new StackPanel { Children = { novidadeTexto, novidadeBotao } };
            novidadeBotao.Click += delegate {
                novidadeBotao.IsEnabled = false; novidadeTexto.Text = "Baixando a versão " + Atualizador.Nova + "…";
                var t = new Thread(() => {
                    var erro = Atualizador.Aplicar();
                    Dispatcher.BeginInvoke(new Action(() => { if (erro == null) sair(); else { novidadeTexto.Text = erro; novidadeBotao.IsEnabled = true; } }));
                });
                t.IsBackground = true; t.Start();
            };
            corpo.Children.Add(novidade);
            corpo.Children.Add(rodape);
            Content = raiz;
            Atualizar();
        }

        readonly Border novidade = new Border { Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10, 14, 12), Margin = new Thickness(0, 6, 0, 0),
            Background = Cores.B("#14321F"), BorderBrush = Cores.B("#1F6B3A"), BorderThickness = new Thickness(1) };
        readonly TextBlock novidadeTexto = new TextBlock { FontSize = 12.5, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap };
        readonly Button novidadeBotao = new Button { Content = "Atualizar agora", Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(12, 5, 12, 5), HorizontalAlignment = HorizontalAlignment.Left,
            Background = Cores.B("#1ED760"), Foreground = Brushes.Black, BorderThickness = new Thickness(0), Cursor = Cursors.Hand };

        public void MostrarAtualizacao() {
            novidadeTexto.Text = "Versão " + Atualizador.Nova + " disponível (" + Math.Round(Atualizador.Tamanho / 1024.0) + " KB, do GitHub sevennedu/monitor-bateria). Você está na " + Atualizador.Versao + ".";
            novidade.Visibility = Visibility.Visible;
            if (IsVisible) Dispatcher.BeginInvoke(new Action(Posicionar));
        }

        void AplicarTema() {
            var f = FundosTema[Config.Tema];
            raiz.Background = new LinearGradientBrush(Cores.Hex(f[0]), Cores.Hex(f[1]), 90);
        }

        // One settings row: label on the left, a pill on the right that cycles through the options.
        UIElement Ajuste(string rotulo, Func<string> valor, Action proximo, Action aoMudar) {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new TextBlock { Text = rotulo, FontSize = 12.5, Foreground = Cores.B("#B4BCC8"), VerticalAlignment = VerticalAlignment.Center });
            var texto = new TextBlock { Text = valor(), FontSize = 12, Foreground = Brushes.White };
            var pilula = new Border { CornerRadius = new CornerRadius(10), Background = Cores.B("#2A303B"), Padding = new Thickness(12, 5, 12, 5), Child = texto };
            var b = BotaoBase(pilula, delegate { proximo(); Config.Salvar(); texto.Text = valor(); aoMudar(); });
            b.ToolTip = "Clique para mudar"; b.Padding = new Thickness(0);
            b.IsVisibleChanged += delegate { texto.Text = valor(); }; // values that change outside the panel (Spotify login)
            AutomationProperties.SetName(b, rotulo);
            Grid.SetColumn(b, 1); g.Children.Add(b);
            return g;
        }

        public void Posicionar() {
            var area = SystemParameters.WorkArea;
            double baixo = area.Bottom;
            if (area.Height >= SystemParameters.PrimaryScreenHeight - 1) baixo -= 52; // auto-hidden taskbar: keep clear of it
            UpdateLayout();
            double h = ActualHeight > 0 ? ActualHeight : 360;
            Left = area.Right - Width - 4; Top = baixo - h - 4;
        }

        public void Atualizar() {
            lista.Children.Clear();
            foreach (var d in dispositivos.Where(x => x.Visivel)) lista.Children.Add(Cartao(d));
            if (lista.Children.Count == 0) lista.Children.Add(new TextBlock { Text = "Nenhum dispositivo compatível encontrado.\nConecte o receptor USB ou pareie o aparelho Bluetooth.",
                FontSize = 12.5, Foreground = Cores.B("#8B93A1"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 12) });
            var ultimo = dispositivos.Where(d => d.Atualizado.HasValue).Select(d => d.Atualizado.Value).DefaultIfEmpty().Max();
            subtitulo.Text = ultimo == default(DateTime) ? "Procurando dispositivos…" : "Atualizado às " + ultimo.ToString("HH:mm:ss");
            if (IsVisible) Dispatcher.BeginInvoke(new Action(Posicionar));
        }

        UIElement Cartao(Dispositivo d) {
            bool ativo = d.Nivel.HasValue && d.Estado != Estado.SemSinal && d.Estado != Estado.Procurando;
            var cor = Cores.PorNivel(d.Nivel, d.Estado);
            var card = new Border {
                CornerRadius = new CornerRadius(14), Padding = new Thickness(16, 14, 16, 16), Margin = new Thickness(0, 0, 0, 10),
                Background = Cores.B("#20242D"), BorderBrush = Cores.B("#2A2F3A"), BorderThickness = new Thickness(1)
            };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition());
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var bolha = new Border { Width = 46, Height = 46, CornerRadius = new CornerRadius(23), Margin = new Thickness(0, 0, 14, 0), Background = new SolidColorBrush(Color.FromArgb(38, cor.R, cor.G, cor.B)) };
            bolha.Child = new TextBlock { Text = d.Icone, FontFamily = Icones, FontSize = 21, Foreground = new SolidColorBrush(cor), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(bolha);

            var textos = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            textos.Children.Add(new TextBlock { Text = d.Nome, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis });
            var status = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 0) };
            status.Children.Add(new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(ativo ? Cores.Hex("#34D399") : Cores.Hex("#6B7280")), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            string extra = d.Estado == Estado.Dormindo && d.Nivel.HasValue ? " · último " + d.Nivel + "%" : "";
            var historico = Historico.Ultimas(d.Nome, TimeSpan.FromHours(48));
            var resta = ativo && d.Estado == Estado.Ligado ? Historico.HorasRestantes(historico) : null;
            if (resta != null) extra += " · dura " + Historico.Duracao(resta.Value);
            status.Children.Add(new TextBlock { Text = Cores.Texto(d.Estado) + extra, FontSize = 12, Foreground = Cores.B("#8B93A1") });
            textos.Children.Add(status);
            Grid.SetColumn(textos, 1); g.Children.Add(textos);

            var pct = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            pct.Children.Add(new TextBlock { Text = ativo ? d.Nivel.ToString() : "--", FontSize = 34, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(cor) });
            pct.Children.Add(new TextBlock { Text = "%", FontSize = 15, Foreground = new SolidColorBrush(cor), Margin = new Thickness(2, 0, 0, 6), VerticalAlignment = VerticalAlignment.Bottom, Opacity = 0.85 });
            Grid.SetColumn(pct, 2); g.Children.Add(pct);

            var trilho = new Grid { Height = 6, Margin = new Thickness(0, 12, 0, 0) };
            trilho.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = Cores.B("#2E333E") });
            if (ativo) {
                var cheio = new Border { CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left,
                    Background = new LinearGradientBrush(Color.FromArgb(200, cor.R, cor.G, cor.B), cor, 0) };
                trilho.SizeChanged += (s, e) => cheio.Width = Math.Max(6, e.NewSize.Width * Math.Min(100, d.Nivel.Value) / 100.0);
                trilho.Children.Add(cheio);
            }
            Grid.SetRow(trilho, 1); Grid.SetColumnSpan(trilho, 3); g.Children.Add(trilho);
            var dia = historico.Where(p => p.Em >= DateTime.Now.AddHours(-24)).ToList();
            if (dia.Count >= 2) { // last 24 h
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var grafico = new Grid { Height = 30, Margin = new Thickness(0, 10, 0, 0), ToolTip = "Bateria nas últimas 24 horas", Background = Brushes.Transparent };
                var linha = new Polyline { Stroke = new SolidColorBrush(Color.FromArgb(200, cor.R, cor.G, cor.B)), StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round };
                grafico.Children.Add(linha);
                var legenda = new TextBlock { Text = "24 h", FontSize = 10, Foreground = Cores.B("#6B7280"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
                grafico.Children.Add(legenda);
                grafico.SizeChanged += (s, e) => {
                    var pts = new PointCollection(); var inicio = DateTime.Now.AddHours(-24);
                    foreach (var p in dia) pts.Add(new Point((p.Em - inicio).TotalHours / 24 * e.NewSize.Width, (1 - p.Nivel / 100.0) * (e.NewSize.Height - 2) + 1));
                    pts.Add(new Point(e.NewSize.Width, pts[pts.Count - 1].Y));
                    linha.Points = pts;
                };
                Grid.SetRow(grafico, 2); Grid.SetColumnSpan(grafico, 3); g.Children.Add(grafico);
            }
            card.Child = g;
            return card;
        }

        static Button BotaoIcone(string glifo, string dica, RoutedEventHandler acao) {
            var b = BotaoBase(new TextBlock { Text = glifo, FontFamily = Icones, FontSize = 14, Foreground = Cores.B("#C9D1DC") }, acao);
            b.Width = 34; b.Height = 34; b.ToolTip = dica; b.Margin = new Thickness(4, 0, 0, 0);
            return b;
        }

        static Button BotaoTexto(string texto, Action acao) {
            var b = BotaoBase(new TextBlock { Text = texto, FontSize = 12.5, Foreground = Cores.B("#C9D1DC") }, delegate { acao(); });
            b.Padding = new Thickness(14, 6, 14, 6);
            return b;
        }

        // Flat rounded button with hover highlight; keyboard focusable for accessibility.
        static Button BotaoBase(UIElement conteudo, RoutedEventHandler acao) {
            var t = new ControlTemplate(typeof(Button));
            var borda = new FrameworkElementFactory(typeof(Border), "b");
            borda.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
            borda.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            borda.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            borda.AppendChild(cp); t.VisualTree = borda;
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Control.BackgroundProperty, Cores.B("#2D323D")));
            t.Triggers.Add(hover);
            var b = new Button { Content = conteudo, Template = t, Background = Cores.B("#00000000"), Cursor = Cursors.Hand };
            b.Click += acao;
            return b;
        }
    }

    static class Inicializacao {
        const string Chave = @"Software\Microsoft\Windows\CurrentVersion\Run", Nome = "MonitorBateria";
        // Windows 11 skips Run entries that are not marked as enabled here (the toggle in Settings > Apps > Startup).
        const string Aprovados = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        public static bool Ativa {
            get {
                using (var k = Registry.CurrentUser.OpenSubKey(Chave))
                using (var a = Registry.CurrentUser.OpenSubKey(Aprovados)) {
                    var marca = a == null ? null : a.GetValue(Nome) as byte[];
                    return k != null && k.GetValue(Nome) != null && (marca == null || marca.Length == 0 || (marca[0] & 1) == 0); // odd = turned off by the user
                }
            }
            set {
                using (var k = Registry.CurrentUser.CreateSubKey(Chave))
                using (var a = Registry.CurrentUser.CreateSubKey(Aprovados)) {
                    if (value) {
                        k.SetValue(Nome, "\"" + System.Reflection.Assembly.GetExecutingAssembly().Location + "\" --bandeja");
                        a.SetValue(Nome, new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
                    } else { k.DeleteValue(Nome, false); a.DeleteValue(Nome, false); }
                }
            }
        }
    }

    // Self-check of the two battery parsers: MonitorBateria.exe --teste
    static class Teste {
        static void Certo(bool c, string m) { if (!c) throw new Exception("falhou: " + m); }
        public static int Rodar() {
            try {
                var fx = new Faixa { Tocando = true, Posicao = TimeSpan.FromSeconds(10), Duracao = TimeSpan.FromSeconds(271), LidoEm = DateTimeOffset.Now.AddSeconds(-5) };
                Certo(Math.Abs((fx.PosicaoEm(DateTimeOffset.Now) - TimeSpan.FromSeconds(15)).TotalSeconds) < 1, "spotify avança enquanto toca");
                Certo(fx.PosicaoEm(DateTimeOffset.Now.AddHours(1)) == fx.Duracao, "spotify não passa do fim");
                fx.Tocando = false; Certo(fx.PosicaoEm(DateTimeOffset.Now) == TimeSpan.FromSeconds(10), "spotify parado");
                Certo(Faixa.Tempo(TimeSpan.FromSeconds(271)) == "4:31" && Faixa.Tempo(TimeSpan.FromSeconds(3725)) == "1:02:05", "formato do tempo");
                Certo(SpotifyConta.VolumeDe("{\"device\":{\"id\":\"x\",\"volume_percent\":37},\"is_playing\":true}") == 37, "volume da api");
                Certo(SpotifyConta.VolumeDe("{\"device\":{\"volume_percent\":null}}") == null && SpotifyConta.VolumeDe("") == null, "api sem volume");
                var h0 = DateTime.Now.AddHours(-4);
                var desc = new List<Historico.Ponto> { new Historico.Ponto { Em = h0.AddHours(-1), Nivel = 30, Carregando = true }, new Historico.Ponto { Em = h0, Nivel = 100 },
                    new Historico.Ponto { Em = h0.AddHours(2), Nivel = 91 }, new Historico.Ponto { Em = h0.AddHours(3), Nivel = 92 }, new Historico.Ponto { Em = h0.AddHours(4), Nivel = 80 } };
                Certo(Math.Abs(Historico.HorasRestantes(desc).Value - 16) < 0.01, "estimativa da bateria");
                desc.Add(new Historico.Ponto { Em = DateTime.Now, Nivel = 81, Carregando = true });
                Certo(Historico.HorasRestantes(desc) == null, "sem estimativa carregando");
                Certo(Atualizador.MaisNova("v1.10.0", "1.9.0") && !Atualizador.MaisNova("v1.9.0", "1.9.0") && !Atualizador.MaisNova("lixo", "1.9.0"), "comparar versões");
                Certo(Spotify.ProximoRepetir("off") == "context" && Spotify.ProximoRepetir("track") == "off", "ciclo do repetir");
                var m = new MouseAttackShark();
                Certo(!m.Interpretar(new byte[] { 0x03, 0x55, 0x40, 0x01, 0x64 }, 5) && m.Nivel == null, "mouse ignora 100% falso");
                m.Interpretar(new byte[] { 0x03, 0x55, 0x40, 0x01, 0x39 }, 5);
                Certo(m.Interpretar(new byte[] { 0x03, 0x55, 0x40, 0x01, 0x39 }, 5) && m.Nivel == 57 && m.Estado == Estado.Ligado, "mouse 57%");
                m.Interpretar(new byte[] { 0x03, 0xE5, 0x40, 0x03, 0x50 }, 5);
                Certo(m.Interpretar(new byte[] { 0x03, 0xE5, 0x40, 0x03, 0x50 }, 5) && m.Nivel == 80 && m.Estado == Estado.Carregando, "outro modelo carregando");
                Certo(m.Interpretar(new byte[] { 0x03, 0x55, 0x40, 0x00, 0x39 }, 5) && m.Estado == Estado.SemSinal, "mouse desligado");
                Certo(!m.Interpretar(new byte[] { 0x01, 0x00, 0x00, 0x00, 0x00 }, 5), "mouse ignora outros relatórios");
                var f = new FoneMchoseV9Pro();
                var r = new byte[64]; r[0] = 0x55; r[1] = 0x65; r[2] = 80; r[3] = 2;
                Certo(f.Interpretar(r, 64) && f.Nivel == 80 && f.Estado == Estado.Ligado, "fone 80%");
                r[3] = 3; Certo(f.Interpretar(r, 64) && f.Estado == Estado.Carregando, "fone carregando");
                r[2] = 0; r[3] = 26; Certo(f.Interpretar(r, 64) && f.Estado == Estado.Dormindo && f.Nivel == 80, "fone dormindo mantém nível");
                r[1] = 0x66; Certo(!f.Interpretar(r, 64), "fone ignora outros comandos");
                var l = new Logitech(1);
                Certo(!l.Visivel, "logitech oculto antes de identificar");
                Certo(l.Interpretar(new byte[] { 0x11, 1, 0, 0x0A, 3, 0, 0 }, 7), "logitech recurso de nome");
                Certo(l.Interpretar(new byte[] { 0x11, 1, 0, 0x0A, 0, 0, 0 }, 7), "logitech sem 0x1004");
                Certo(l.Interpretar(new byte[] { 0x11, 1, 0, 0x0A, 5, 0, 0 }, 7), "logitech com 0x1000");
                Certo(l.Interpretar(new byte[] { 0x11, 1, 3, 0x0A, 7, 0, 0 }, 7), "logitech tamanho do nome");
                Certo(!l.Interpretar(new byte[] { 0x11, 2, 3, 0x1A, 0x47, 0, 0 }, 7), "logitech ignora outro slot");
                var nome = new byte[20]; nome[0] = 0x11; nome[1] = 1; nome[2] = 3; nome[3] = 0x1A;
                System.Text.Encoding.ASCII.GetBytes("G Pro X").CopyTo(nome, 4);
                Certo(l.Interpretar(nome, 20), "logitech nome");
                Certo(l.Interpretar(new byte[] { 0x11, 1, 3, 0x2A, 3, 0, 0 }, 7) && l.Nome == "Logitech G Pro X" && l.Icone == Glifo.Mouse, "logitech tipo mouse");
                Certo(l.Interpretar(new byte[] { 0x11, 1, 5, 0x0A, 64, 0, 1 }, 7) && l.Nivel == 64 && l.Estado == Estado.Carregando, "logitech 64% carregando");
                Certo(Logitech.PorTensao(3922) == 70 && Logitech.PorTensao(4300) == 100 && Logitech.PorTensao(3000) == 0 && Logitech.PorTensao(3835) == 55, "curva de tensão");
                Certo(Bluetooth.Ler() != null, "leitura bluetooth não quebra");
                Console.WriteLine("OK"); return 0;
            } catch (Exception e) { Console.WriteLine(e.Message); return 1; }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MonitorBateria {
    // Spotify's own volume through the Web API (the desktop app exposes it nowhere else).
    // Login is OAuth with PKCE: no client secret, each user brings the Client ID of a free app they create
    // at developer.spotify.com. Changing the volume needs Premium; reading works on any account.
    static class SpotifyConta {
        public const int Porta = 43821;
        public const string Retorno = "http://127.0.0.1:43821/callback";
        const string Escopos = "user-read-playback-state user-modify-playback-state user-library-read user-library-modify playlist-read-private";
        public const string Api = "https://api.spotify.com/v1/";
        static readonly object trava = new object();
        static string clientId, renovacao, acesso, escopo = "";
        static DateTime expiraEm, lidoEm;
        static Dictionary<string, object> player;
        static bool carregado;

        // csc builds carry no target-framework stamp, so .NET falls back to old TLS that Spotify refuses.
        static SpotifyConta() {
            try { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288; } // 12288 = TLS 1.3
            catch (NotSupportedException) { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; }
        }

        // Tokens are encrypted for this Windows user (DPAPI) next to the exe.
        static string Arquivo { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "spotify.dat"); } }

        public static string ClientId { get { lock (trava) { Carregar(); return clientId; } } }
        // Logins from before 1.9 lack the library and playlist permissions.
        public static bool Completa { get { lock (trava) { Carregar(); return renovacao != null && escopo.Contains("playlist-read-private"); } } }
        public static bool Conectada { get { lock (trava) { Carregar(); return renovacao != null; } } }

        static void Carregar() {
            if (carregado) return; carregado = true;
            try {
                if (!File.Exists(Arquivo)) return;
                var t = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(Arquivo), null, DataProtectionScope.CurrentUser)).Split('\n');
                if (t.Length >= 2) { clientId = t[0]; renovacao = t[1]; escopo = t.Length > 2 ? t[2] : ""; }
            } catch (Exception e) { Log.Erro(e); }
        }

        static void Salvar() {
            File.WriteAllBytes(Arquivo, ProtectedData.Protect(Encoding.UTF8.GetBytes(clientId + "\n" + renovacao + "\n" + escopo), null, DataProtectionScope.CurrentUser));
        }

        public static void Desconectar() {
            lock (trava) { clientId = renovacao = acesso = null; player = null; }
            try { File.Delete(Arquivo); } catch (Exception e) { Log.Erro(e); }
        }

        // Blocks until the browser login finishes (run it off the UI thread). Returns an error for the user, or null.
        public static string Conectar(string id) {
            id = (id ?? "").Trim();
            if (id.Length != 32) return "O Client ID tem 32 letras e números. Copie de novo do painel do Spotify.";
            var verificador = Base64Url(Aleatorio(48));
            string desafio; using (var sha = SHA256.Create()) desafio = Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verificador)));
            var estado = Base64Url(Aleatorio(12));
            var ouvinte = new TcpListener(IPAddress.Loopback, Porta);
            try { ouvinte.Start(); } catch (SocketException) { return "A porta " + Porta + " está ocupada por outro programa."; }
            try {
                Process.Start("https://accounts.spotify.com/authorize?response_type=code&client_id=" + id
                    + "&redirect_uri=" + Uri.EscapeDataString(Retorno) + "&scope=" + Uri.EscapeDataString(Escopos)
                    + "&code_challenge_method=S256&code_challenge=" + desafio + "&state=" + estado);
                var espera = ouvinte.AcceptTcpClientAsync();
                if (!espera.Wait(TimeSpan.FromMinutes(5))) return "O login não terminou em 5 minutos.";
                Dictionary<string, string> q;
                using (var c = espera.Result) {
                    var fluxo = c.GetStream(); fluxo.ReadTimeout = 5000;
                    var linha = new StreamReader(fluxo).ReadLine() ?? ""; // GET /callback?code=...&state=... HTTP/1.1
                    q = Consulta(linha);
                    bool ok = q.ContainsKey("code") && q.ContainsKey("state") && q["state"] == estado;
                    var html = "<html><meta charset=utf-8><body style='font-family:Segoe UI;background:#121212;color:#fff;text-align:center;padding-top:80px'><h2>"
                        + (ok ? "Monitor de Bateria conectado ao Spotify" : "Não foi possível conectar") + "</h2><p>Pode fechar esta aba.</p></body></html>";
                    var corpo = Encoding.UTF8.GetBytes(html);
                    var cab = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + corpo.Length + "\r\nConnection: close\r\n\r\n");
                    fluxo.Write(cab, 0, cab.Length); fluxo.Write(corpo, 0, corpo.Length);
                }
                if (q.ContainsKey("error")) return q["error"] == "access_denied" ? "Você recusou o acesso no Spotify." : "O Spotify recusou o login (" + q["error"] + ").";
                if (!q.ContainsKey("code") || !q.ContainsKey("state") || q["state"] != estado) return "Resposta do login inválida.";
                var t = Token("grant_type=authorization_code&code=" + Uri.EscapeDataString(q["code"]) + "&redirect_uri=" + Uri.EscapeDataString(Retorno)
                    + "&client_id=" + id + "&code_verifier=" + verificador);
                lock (trava) { clientId = id; Guardar(t); Salvar(); }
                return null;
            } catch (WebException e) { Log.Erro(e); return "O Spotify recusou o login. Confira o Client ID e o Redirect URI do app."; }
            catch (Exception e) { Log.Erro(e); return "Erro ao conectar: " + e.Message; }
            finally { ouvinte.Stop(); }
        }

        static Dictionary<string, string> Consulta(string linhaHttp) {
            var r = new Dictionary<string, string>();
            int i = linhaHttp.IndexOf('?'), f = linhaHttp.LastIndexOf(' ');
            if (i < 0 || f <= i) return r;
            foreach (var par in linhaHttp.Substring(i + 1, f - i - 1).Split('&')) {
                var kv = par.Split(new[] { '=' }, 2);
                if (kv.Length == 2) r[kv[0]] = Uri.UnescapeDataString(kv[1].Replace('+', ' '));
            }
            return r;
        }

        static Dictionary<string, object> Token(string corpo) {
            var req = (HttpWebRequest)WebRequest.Create("https://accounts.spotify.com/api/token");
            req.Method = "POST"; req.ContentType = "application/x-www-form-urlencoded"; req.Timeout = 15000;
            var b = Encoding.ASCII.GetBytes(corpo);
            using (var s = req.GetRequestStream()) s.Write(b, 0, b.Length);
            using (var resp = req.GetResponse()) using (var l = new StreamReader(resp.GetResponseStream()))
                return (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(l.ReadToEnd());
        }

        static void Guardar(Dictionary<string, object> t) {
            acesso = (string)t["access_token"];
            expiraEm = DateTime.UtcNow.AddSeconds(Convert.ToInt32(t["expires_in"]) - 60);
            object r; if (t.TryGetValue("refresh_token", out r) && r is string) renovacao = (string)r; // Spotify may rotate it
            if (t.TryGetValue("scope", out r) && r is string) escopo = (string)r;
        }

        static string Acesso() {
            lock (trava) {
                Carregar();
                if (renovacao == null) return null;
                if (acesso != null && DateTime.UtcNow < expiraEm) return acesso;
                try { Guardar(Token("grant_type=refresh_token&refresh_token=" + Uri.EscapeDataString(renovacao) + "&client_id=" + clientId)); Salvar(); return acesso; }
                catch (WebException e) {
                    var r = e.Response as HttpWebResponse;
                    if (r != null && r.StatusCode == HttpStatusCode.BadRequest) { Log.Erro("Spotify: acesso revogado, desconectando"); clientId = renovacao = acesso = null; try { File.Delete(Arquivo); } catch { } }
                    else Log.Erro(e);
                    return null;
                }
            }
        }

        // Status code and body; a 401 drops the cached token and tries once more.
        static string Pedir(string metodo, string url, out HttpStatusCode codigo, string json = null) {
            for (int tentativa = 0; ; tentativa++) {
                codigo = 0;
                var token = Acesso(); if (token == null) return null;
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = metodo; req.Timeout = 8000; req.Headers["Authorization"] = "Bearer " + token;
                if (metodo != "GET") {
                    var b = Encoding.UTF8.GetBytes(json ?? ""); req.ContentType = "application/json"; req.ContentLength = b.Length;
                    if (b.Length > 0) using (var s = req.GetRequestStream()) s.Write(b, 0, b.Length);
                }
                try {
                    using (var resp = (HttpWebResponse)req.GetResponse()) using (var l = new StreamReader(resp.GetResponseStream())) { codigo = resp.StatusCode; return l.ReadToEnd(); }
                } catch (WebException e) {
                    var r = e.Response as HttpWebResponse; if (r == null) throw;
                    codigo = r.StatusCode; r.Close();
                    if (codigo == HttpStatusCode.Unauthorized && tentativa == 0) { lock (trava) acesso = null; continue; }
                    return null;
                }
            }
        }

        // Playback state, read at most every 2 s (the HUD polls every second); null = no active Spotify device.
        public static Dictionary<string, object> Player() {
            lock (trava) if ((DateTime.UtcNow - lidoEm).TotalSeconds < 2) return player;
            var d = Ler("me/player");
            lock (trava) { player = d; lidoEm = DateTime.UtcNow; }
            return d;
        }
        // Paused for a while, Spotify has no active device and /me/player is empty: use this PC's device instead.
        static string aparelhoPc; static int? volumePc; static DateTime pcLidoEm;
        public static int? Volume() {
            var v = VolumeDe(Player());
            if (v != null) { lock (trava) aparelhoPc = null; return v; }
            lock (trava) if ((DateTime.UtcNow - pcLidoEm).TotalSeconds < 10) return volumePc;
            var pc = Lista(Ler("me/player/devices"), "devices").FirstOrDefault(d => string.Equals(Texto(d, "name"), Environment.MachineName, StringComparison.OrdinalIgnoreCase));
            var vol = Campo(pc, "volume_percent");
            lock (trava) { aparelhoPc = Texto(pc, "id"); volumePc = vol == null ? (int?)null : Convert.ToInt32(vol); pcLidoEm = DateTime.UtcNow; return volumePc; }
        }

        public static int? VolumeDe(string json) { return VolumeDe(Json(json) as Dictionary<string, object>); }
        public static int? VolumeDe(Dictionary<string, object> d) { var v = Campo(Sub(d, "device"), "volume_percent"); return v == null ? (int?)null : Convert.ToInt32(v); }

        static object Json(string s) { return string.IsNullOrEmpty(s) ? null : new JavaScriptSerializer().DeserializeObject(s); }
        public static object Campo(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) ? v : null; }
        public static Dictionary<string, object> Sub(Dictionary<string, object> d, string k) { return Campo(d, k) as Dictionary<string, object>; }
        public static string Texto(Dictionary<string, object> d, string k) { return Campo(d, k) as string; }
        public static IEnumerable<Dictionary<string, object>> Lista(Dictionary<string, object> d, string k) {
            var a = Campo(d, k) as object[]; if (a == null) yield break;
            foreach (var x in a) { var i = x as Dictionary<string, object>; if (i != null) yield return i; }
        }
        public static string Artistas(Dictionary<string, object> item) {
            var n = Lista(item, "artists").Select(a => Texto(a, "name")).Where(x => x != null).ToArray();
            return n.Length > 0 ? string.Join(", ", n) : Texto(Sub(item, "show"), "name") ?? "";
        }
        public static string CapaDe(Dictionary<string, object> item) {
            var imgs = Lista(Sub(item, "album") ?? item, "images").ToList(); // widest first
            return imgs.Count == 0 ? null : Texto(imgs[Math.Min(1, imgs.Count - 1)], "url");
        }

        static Dictionary<string, object> Ler(string caminho) {
            HttpStatusCode codigo;
            var corpo = Pedir("GET", Api + caminho, out codigo);
            return codigo == HttpStatusCode.OK ? Json(corpo) as Dictionary<string, object> : null;
        }

        // A command; the next Player() reads fresh state so the HUD shows the result.
        public static void Enviar(string metodo, string caminho, string json = null) {
            HttpStatusCode codigo; Pedir(metodo, Api + caminho, out codigo, json);
            if (codigo == HttpStatusCode.Forbidden) Log.Erro("Spotify recusou " + metodo + " " + caminho + " (Premium ou permissão faltando)");
            lock (trava) lidoEm = DateTime.MinValue;
        }

        public static bool? Curtida(string id) {
            if (!Completa) return null;
            HttpStatusCode codigo;
            var r = Json(Pedir("GET", Api + "me/library/contains?uris=" + Uri.EscapeDataString("spotify:track:" + id), out codigo)) as object[];
            return r != null && r.Length == 1 && r[0] is bool ? (bool)r[0] : (bool?)null;
        }
        public static void Curtir(string id, bool sim) { Enviar(sim ? "PUT" : "DELETE", "me/library?uris=" + Uri.EscapeDataString("spotify:track:" + id)); }

        // {id, name, active}
        public static List<string[]> Aparelhos() {
            return Lista(Ler("me/player/devices"), "devices").Select(d => new[] { Texto(d, "id"), Texto(d, "name"), true.Equals(Campo(d, "is_active")) ? "1" : "" })
                .Where(d => d[0] != null).ToList();
        }
        public static void Transferir(string id) { Enviar("PUT", "me/player", "{\"device_ids\":[\"" + id + "\"],\"play\":true}"); }

        public static List<string> Fila() {
            return Lista(Ler("me/player/queue"), "queue").Take(4).Select(i => Texto(i, "name") + " · " + Artistas(i)).ToList();
        }

        // {uri, name}
        public static List<string[]> Playlists() {
            return Lista(Ler("me/playlists?limit=30"), "items").Select(p => new[] { Texto(p, "uri"), Texto(p, "name") }).Where(p => p[0] != null).ToList();
        }
        public static void TocarPlaylist(string uri) { Enviar("PUT", "me/player/play", "{\"context_uri\":\"" + uri + "\"}"); }

        public static byte[] Baixar(string url) {
            if (url == null) return null;
            try { using (var w = new WebClient()) return w.DownloadData(url); } catch (Exception e) { Log.Erro(e); return null; }
        }

        public static void DefinirVolume(int pct) {
            pct = Math.Max(0, Math.Min(100, pct));
            string alvo;
            lock (trava) { var d = Sub(player, "device"); if (d != null) d["volume_percent"] = pct; lidoEm = DateTime.UtcNow; alvo = d == null ? aparelhoPc : null; if (alvo != null) { volumePc = pct; pcLidoEm = DateTime.UtcNow; } }
            HttpStatusCode codigo;
            Pedir("PUT", Api + "me/player/volume?volume_percent=" + pct + (alvo != null ? "&device_id=" + Uri.EscapeDataString(alvo) : ""), out codigo);
            if (codigo == HttpStatusCode.Forbidden) Log.Erro("Spotify: mudar o volume pela API exige conta Premium");
            Thread.Sleep(120); // stay well under the API rate limit while dragging
        }

        static byte[] Aleatorio(int n) { var b = new byte[n]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(b); return b; }
        static string Base64Url(byte[] b) { return Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }
    }

    // Asks for the Client ID once, with the steps to create the free Spotify app.
    class ConectarSpotify : Window {
        public ConectarSpotify(Action concluido) {
            Title = "Conectar ao Spotify"; Width = 460; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen; Topmost = true;
            Background = Cores.B("#1C1F27"); FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            var p = new StackPanel { Margin = new Thickness(22) }; Content = p;
            p.Children.Add(new TextBlock { Text = "Volume do próprio Spotify", FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
            p.Children.Add(Texto("O Spotify só libera o volume pela API oficial. Faça isto uma vez (precisa de conta Premium para mudar o volume):", 6));
            p.Children.Add(Texto("1. Abra o painel de desenvolvedor e entre com a sua conta.\n2. Clique em Create app. Dê qualquer nome e descrição.\n3. Em Redirect URI, cole o endereço abaixo e clique em Add.\n4. Marque Web API, aceite os termos e salve.\n5. Copie o Client ID do app e cole aqui.", 10));
            var botaoPainel = Botao("Abrir painel do Spotify", false);
            botaoPainel.Click += delegate { Process.Start("https://developer.spotify.com/dashboard"); };
            p.Children.Add(botaoPainel);
            p.Children.Add(Texto("Redirect URI", 12));
            p.Children.Add(Campo(SpotifyConta.Retorno, true));
            p.Children.Add(Texto("Client ID", 10));
            var id = Campo(SpotifyConta.ClientId ?? "", false); p.Children.Add(id);
            var aviso = Texto("", 10); aviso.Foreground = Cores.B("#FBBF24"); p.Children.Add(aviso);
            var conectar = Botao("Conectar", true); conectar.Margin = new Thickness(0, 12, 0, 0); p.Children.Add(conectar);
            conectar.Click += delegate {
                var valor = id.Text; conectar.IsEnabled = false; aviso.Text = "Termine o login no navegador que abriu...";
                var t = new Thread(() => {
                    var erro = SpotifyConta.Conectar(valor);
                    Dispatcher.BeginInvoke(new Action(() => {
                        if (erro == null) { concluido(); Close(); }
                        else { aviso.Text = erro; conectar.IsEnabled = true; }
                    }));
                });
                t.IsBackground = true; t.Start();
            };
            Loaded += delegate { id.Focus(); };
        }

        static TextBlock Texto(string t, double topo) {
            return new TextBlock { Text = t, FontSize = 12.5, Foreground = Cores.B("#B4BCC8"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, topo, 0, 4), LineHeight = 19 };
        }

        static TextBox Campo(string valor, bool soLeitura) {
            return new TextBox { Text = valor, IsReadOnly = soLeitura, FontSize = 13, Padding = new Thickness(8, 6, 8, 6), Foreground = Brushes.White,
                Background = Cores.B("#2A303B"), BorderBrush = Cores.B("#3A4150"), CaretBrush = Brushes.White, SelectionBrush = Cores.B("#1ED760") };
        }

        static Button Botao(string t, bool principal) {
            return new Button { Content = t, Padding = new Thickness(14, 7, 14, 7), HorizontalAlignment = HorizontalAlignment.Left, Cursor = Cursors.Hand, FontSize = 12.5,
                Foreground = principal ? Brushes.Black : Brushes.White, Background = principal ? Cores.B("#1ED760") : Cores.B("#2A303B"), BorderThickness = new Thickness(0), IsDefault = principal };
        }
    }
}

using System;
using System.IO;

namespace MonitorBateria {
    // User choices, saved as key=value lines next to the exe.
    static class Config {
        public static readonly int[] Avisos = { 0, 10, 20, 30 };      // 0 = no warning
        public static readonly string[] Icones = { "Menor nível", "Mouse", "Fone" };
        public static readonly int[] Intervalos = { 15, 30, 60 };
        public static readonly string[] Temas = { "Grafite", "Meia-noite", "Ameixa" };

        public static int Aviso = 20, Icone = 0, Intervalo = 30, Tema = 0, Barra = 1;

        static string Arquivo { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.ini"); } }

        public static void Carregar() {
            try {
                if (!File.Exists(Arquivo)) return;
                foreach (var linha in File.ReadAllLines(Arquivo)) {
                    var p = linha.Split('='); int v;
                    if (p.Length != 2 || !int.TryParse(p[1], out v)) continue;
                    // Only accept known values so a hand-edited file cannot break the app.
                    if (p[0] == "aviso" && Array.IndexOf(Avisos, v) >= 0) Aviso = v;
                    if (p[0] == "icone" && v >= 0 && v < Icones.Length) Icone = v;
                    if (p[0] == "intervalo" && Array.IndexOf(Intervalos, v) >= 0) Intervalo = v;
                    if (p[0] == "barra" && (v == 0 || v == 1)) Barra = v;
                    if (p[0] == "tema" && v >= 0 && v < Temas.Length) Tema = v;
                }
            } catch (Exception e) { Log.Erro(e); }
        }

        public static void Salvar() {
            try { File.WriteAllLines(Arquivo, new[] { "aviso=" + Aviso, "icone=" + Icone, "intervalo=" + Intervalo, "tema=" + Tema, "barra=" + Barra }); }
            catch (Exception e) { Log.Erro(e); }
        }

        public static int Proximo(int[] lista, int atual) { return lista[(Array.IndexOf(lista, atual) + 1) % lista.Length]; }
    }

    static class Log {
        public static void Erro(object e) {
            try {
                var f = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "erros.log");
                if (File.Exists(f) && new FileInfo(f).Length > 200000) File.Delete(f); // keep the log small
                File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + e + Environment.NewLine);
            } catch { }
        }
    }
}

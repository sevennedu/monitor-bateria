using System;
using System.IO;
using System.Threading;

namespace MonitorBateria {
    enum Estado { Procurando, SemSinal, Ligado, Carregando, Carregado, Dormindo }

    // One wireless device read through its USB receiver.
    // Protocols found on this PC (27/11/2026):
    //  - Mouse Attack Shark, receiver 1D57:FA60, collection page 0x000A: pushes "03 55 xx online level" every ~2 s.
    //  - Headset MCHOSE V9 PRO, receiver 291D:385D, page 0xFF90: query report 55 65 01, reply 55 65 level status
    //    (status 2 discharging, 3 charging, 4 full, 26 asleep), same as MCHOSE HUB's "audio.blk.readBattery".
    abstract class Dispositivo {
        public string Nome, Icone;
        public int? Nivel;
        public Estado Estado = Estado.Procurando;
        public DateTime? Atualizado;
        public event Action Mudou;

        protected abstract string VidPid { get; }
        protected abstract ushort Pagina { get; }
        protected abstract int Tamanho { get; }
        protected virtual byte[] Consulta { get { return null; } }
        public abstract bool Interpretar(byte[] b, int n); // true when the report was a battery report

        protected DateTime ultimoRelatorio = DateTime.MinValue;
        protected virtual TimeSpan Silencio { get { return TimeSpan.FromSeconds(15); } }
        FileStream fs;
        readonly object trava = new object();

        public void Iniciar() {
            var t = new Thread(Laco); t.IsBackground = true; t.Start();
            var c = new Thread(LacoConsulta); c.IsBackground = true; c.Start();
        }

        protected void Avisar() { Atualizado = DateTime.Now; var m = Mudou; if (m != null) m(); }

        void Laco() {
            var buf = new byte[Tamanho];
            while (true) {
                FileStream s = null;
                // Right after boot the receiver may still be enumerating and opening it can throw.
                try { string path = Hid.Find(VidPid, Pagina, Tamanho); s = path == null ? null : Hid.Open(path, Tamanho); }
                catch (Exception e) { Log.Erro(e); }
                if (s == null) {
                    if (Estado != Estado.Procurando) { Estado = Estado.Procurando; Nivel = null; Avisar(); }
                    Thread.Sleep(5000); continue;
                }
                lock (trava) fs = s;
                var primeira = new Thread(() => { Thread.Sleep(300); Consultar(); }); // ask right away instead of waiting a full cycle
                primeira.IsBackground = true; primeira.Start();
                try {
                    while (true) {
                        int n = s.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        if (Interpretar(buf, n)) { ultimoRelatorio = DateTime.Now; Avisar(); }
                    }
                } catch (Exception) { }
                lock (trava) { fs = null; }
                try { s.Dispose(); } catch { }
                Thread.Sleep(2000);
            }
        }

        // Sends the query (if the device needs one) and marks the device as silent when nothing arrives.
        void LacoConsulta() {
            while (true) {
                try {
                    Thread.Sleep(Consulta == null ? 5000 : 3000);
                    Consultar();
                    Thread.Sleep(Consulta == null ? 0 : 2000);
                    bool vivo = DateTime.Now - ultimoRelatorio < Silencio;
                    lock (trava) {
                        if (fs != null && !vivo && Estado != Estado.SemSinal) { Estado = Estado.SemSinal; Avisar(); }
                    }
                    if (Consulta != null) Thread.Sleep(TimeSpan.FromSeconds(Math.Max(5, Intervalo - 5)));
                } catch (Exception e) { Log.Erro(e); Thread.Sleep(5000); }
            }
        }

        public static int Intervalo { get { return Config.Intervalo; } }

        public void Consultar() {
            var q = Consulta; if (q == null) return;
            lock (trava) {
                if (fs == null) return;
                var pkt = new byte[Tamanho]; Array.Copy(q, pkt, q.Length);
                try { fs.Write(pkt, 0, pkt.Length); } catch { }
            }
        }
    }

    class MouseAttackShark : Dispositivo {
        public MouseAttackShark() { Nome = "Mouse"; Icone = ""; }
        protected override string VidPid { get { return "vid_1d57&pid_fa60"; } }
        protected override ushort Pagina { get { return 0x000A; } }
        protected override int Tamanho { get { return 5; } }
        public override bool Interpretar(byte[] b, int n) {
            if (n < 5 || b[0] != 0x03 || b[1] != 0x55) return false;
            if (b[3] == 0 || b[4] > 100) { Estado = Estado.SemSinal; return true; }
            Nivel = b[4]; Estado = Estado.Ligado; return true;
        }
    }

    class FoneMchoseV9Pro : Dispositivo {
        public FoneMchoseV9Pro() { Nome = "Fone MCHOSE V9 PRO"; Icone = ""; }
        protected override string VidPid { get { return "vid_291d&pid_385d"; } }
        protected override ushort Pagina { get { return 0xFF90; } }
        protected override int Tamanho { get { return 64; } }
        protected override byte[] Consulta { get { return new byte[] { 0x55, 0x65, 0x01 }; } }
        protected override TimeSpan Silencio { get { return TimeSpan.FromSeconds(Intervalo * 2 + 5); } }
        public override bool Interpretar(byte[] b, int n) {
            if (n < 4 || b[0] != 0x55 || b[1] != 0x65) return false;
            switch (b[3]) {
                case 26: Estado = Estado.Dormindo; return true; // keeps last known level
                case 3: Estado = Estado.Carregando; break;
                case 4: Estado = Estado.Carregado; break;
                default: Estado = Estado.Ligado; break;
            }
            if (b[2] <= 100) Nivel = b[2];
            return true;
        }
    }
}

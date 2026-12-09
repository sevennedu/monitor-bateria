using System;
using System.IO;
using System.Threading;

namespace MonitorBateria {
    enum Estado { Procurando, SemSinal, Ligado, Carregando, Carregado, Dormindo }

    static class Glifo { // Segoe Fluent / MDL2 icons
        public const string Mouse = "", Fone = "", Teclado = "", Bluetooth = "", Generico = "";
    }

    // Anything with a battery shown in the app.
    class Dispositivo {
        public string Nome, Icone = Glifo.Generico;
        public int? Nivel;
        public Estado Estado = Estado.Procurando;
        public DateTime? Atualizado;
        public event Action Mudou;
        public virtual bool Visivel { get { return Estado != Estado.Procurando; } } // hidden while its receiver is not plugged in
        public virtual void Iniciar() { }
        public virtual void Consultar() { }
        public void Avisar() { Atualizado = DateTime.Now; var m = Mudou; if (m != null) m(); }
        public static int Intervalo { get { return Config.Intervalo; } }
    }

    // One wireless device read through its USB receiver.
    // Protocols found on the author's PC (27/11/2026):
    //  - Mouse Attack Shark, receiver 1D57:FA60, collection page 0x000A: pushes "03 55 xx online level" every ~2 s.
    //  - Headset MCHOSE V9 PRO, receiver 291D:385D, page 0xFF90: query report 55 65 01, reply 55 65 level status
    //    (status 2 discharging, 3 charging, 4 full, 26 asleep), same as MCHOSE HUB's "audio.blk.readBattery".
    abstract class DispositivoHid : Dispositivo {
        protected abstract string VidPid { get; }
        protected abstract ushort Pagina { get; }
        protected abstract int Tamanho { get; }
        protected virtual byte[] Consulta { get { return null; } }
        public abstract bool Interpretar(byte[] b, int n); // true when the report was meant for this device
        protected virtual void AoAbrir() { }

        protected DateTime ultimoRelatorio = DateTime.MinValue;
        protected virtual TimeSpan Silencio { get { return TimeSpan.FromSeconds(15); } }
        FileStream fs;
        readonly object trava = new object();

        public override void Iniciar() {
            var t = new Thread(Laco); t.IsBackground = true; t.Start();
            var c = new Thread(LacoConsulta); c.IsBackground = true; c.Start();
        }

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
                AoAbrir();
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

        public override void Consultar() {
            var q = Consulta; if (q == null) return;
            lock (trava) {
                if (fs == null) return;
                var pkt = new byte[Tamanho]; Array.Copy(q, pkt, q.Length);
                try { fs.Write(pkt, 0, pkt.Length); } catch { }
            }
        }
    }

    class MouseAttackShark : DispositivoHid {
        public MouseAttackShark() { Nome = "Mouse Attack Shark"; Icone = Glifo.Mouse; }
        // Any Xenta (1d57) Attack Shark: 2.4G receiver fa60 (X11, X5...) or the mouse on its USB cable (fa55).
        protected override string VidPid { get { return "vid_1d57&"; } }
        protected override ushort Pagina { get { return 0x000A; } }
        protected override int Tamanho { get { return 5; } }
        readonly byte[] ultimo = new byte[2];
        // Frame 03 MM 40 ST NN: MM is a per-model byte (0x55 on the X11, 0xE5 on others), ST 1 battery / 2 powered / 3 charging.
        public override bool Interpretar(byte[] b, int n) {
            if (n < 5 || b[0] != 0x03 || b[2] != 0x40) return false;
            bool repetido = b[3] == ultimo[0] && b[4] == ultimo[1];
            ultimo[0] = b[3]; ultimo[1] = b[4];
            if (b[3] == 0 || b[4] > 100) { Estado = Estado.SemSinal; return true; }
            if (!repetido) return false; // every link-up sends one bogus "100%" frame; the real one repeats every 2 s
            Nivel = b[4]; Estado = b[3] == 3 ? Estado.Carregando : b[3] == 2 ? Estado.Carregado : Estado.Ligado; return true;
        }
    }

    class FoneMchoseV9Pro : DispositivoHid {
        public FoneMchoseV9Pro() { Nome = "Fone MCHOSE V9 PRO"; Icone = Glifo.Fone; }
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

    // Logitech HID++ 2.0 device: one receiver slot (1-6) of a Unifying/Lightspeed/Bolt receiver, or 0xFF for a device
    // plugged in directly. Written from the public HID++ notes of the Solaar project; not tested on real hardware.
    // shortcut: only the first Logitech HID++ interface found is used, add per-path instances if people have two receivers.
    class Logitech : DispositivoHid {
        const byte Sw = 0x0A; // our software id, echoed back in replies
        readonly byte idx;
        int etapa, tamNome, tipoBat;
        byte fNome, fBat;
        string nome = "";

        public Logitech(byte idx) { this.idx = idx; Icone = Glifo.Mouse; }
        protected override string VidPid { get { return "vid_046d"; } }
        protected override ushort Pagina { get { return 0xFF00; } }
        protected override int Tamanho { get { return 20; } } // HID++ long report
        protected override TimeSpan Silencio { get { return TimeSpan.FromSeconds(Intervalo * 2 + 5); } }
        public override bool Visivel { get { return Nome != null && etapa != 99 && Estado != Estado.Procurando; } }
        protected override void AoAbrir() { etapa = 0; Nome = null; nome = ""; }

        byte[] Pedido(byte feature, int funcao, params byte[] p) {
            var r = new byte[7 + p.Length]; r[0] = 0x11; r[1] = idx; r[2] = feature; r[3] = (byte)(funcao << 4 | Sw);
            Array.Copy(p, 0, r, 4, p.Length); return r;
        }

        // Setup asks, in order: name feature, a battery feature (unified 0x1004, status 0x1000 or voltage 0x1001), name, type.
        protected override byte[] Consulta { get {
            switch (etapa) {
                case 0: return Pedido(0, 0, 0x00, 0x05);
                case 1: return Pedido(0, 0, 0x10, 0x04);
                case 2: return Pedido(0, 0, 0x10, 0x00);
                case 3: return Pedido(0, 0, 0x10, 0x01);
                case 4: return Pedido(fNome, 0);
                case 5: return Pedido(fNome, 1, (byte)nome.Length);
                case 6: return Pedido(fNome, 2);
                case 7: return Pedido(fBat, tipoBat == 0x1004 ? 1 : 0);
                default: return null; // 99: no battery feature
            }
        } }

        bool Resposta(byte[] b, byte feature, int funcao) { return b[2] == feature && b[3] == (funcao << 4 | Sw); }

        public override bool Interpretar(byte[] b, int n) {
            if (n < 7 || b[0] != 0x11 || b[1] != idx) return false;
            switch (etapa) {
                case 0:
                    if (!Resposta(b, 0, 0)) return false;
                    fNome = b[4]; etapa = 1; break;
                case 1: case 2: case 3:
                    if (!Resposta(b, 0, 0)) return false;
                    if (b[4] != 0) {
                        fBat = b[4]; tipoBat = etapa == 1 ? 0x1004 : etapa == 2 ? 0x1000 : 0x1001;
                        if (fNome != 0) etapa = 4; else { Nome = "Dispositivo Logitech"; etapa = 7; }
                    } else etapa = etapa == 3 ? 99 : etapa + 1;
                    break;
                case 4:
                    if (!Resposta(b, fNome, 0)) return false;
                    tamNome = b[4]; nome = ""; etapa = tamNome > 0 ? 5 : 6; break;
                case 5:
                    if (!Resposta(b, fNome, 1)) return false;
                    for (int i = 4; i < n && nome.Length < tamNome; i++) nome += (char)b[i];
                    if (nome.Length >= tamNome) etapa = 6;
                    break;
                case 6:
                    if (!Resposta(b, fNome, 2)) return false;
                    int t = b[4]; // 0 keyboard, 2 numpad, 3 mouse, 4 touchpad, 5 trackball, 8 headset
                    Icone = t == 0 || t == 2 ? Glifo.Teclado : t == 8 ? Glifo.Fone : t >= 3 && t <= 5 ? Glifo.Mouse : Glifo.Generico;
                    string limpo = nome.Trim('\0', ' ');
                    Nome = limpo.Length == 0 ? "Dispositivo Logitech" : "Logitech " + limpo;
                    etapa = 7; break;
                case 7:
                    if (!Resposta(b, fBat, tipoBat == 0x1004 ? 1 : 0)) return false;
                    LerBateria(b); return true;
                default: return false;
            }
            Consultar(); // next setup step right away
            return true;
        }

        void LerBateria(byte[] b) {
            if (tipoBat == 0x1004) { // unified battery: soc %, level flags, charging status
                int nivel = b[4] != 0 ? b[4] : (b[5] & 8) != 0 ? 100 : (b[5] & 4) != 0 ? 60 : (b[5] & 2) != 0 ? 20 : 5;
                Nivel = Math.Min(100, nivel);
                Estado = b[6] == 3 ? Estado.Carregado : b[6] == 1 || b[6] == 2 ? Estado.Carregando : Estado.Ligado;
            } else if (tipoBat == 0x1000) { // battery status: level %, next level, status
                Nivel = Math.Min(100, (int)b[4]);
                Estado = b[6] == 3 ? Estado.Carregado : b[6] == 1 || b[6] == 2 || b[6] == 4 ? Estado.Carregando : Estado.Ligado;
            } else { // battery voltage: mV (big endian), flags (bit 7 charging, low bits 1 = full)
                Nivel = PorTensao(b[4] << 8 | b[5]);
                bool carregando = (b[6] & 0x80) != 0;
                Estado = carregando && (b[6] & 7) == 1 ? Estado.Carregado : carregando ? Estado.Carregando : Estado.Ligado;
            }
        }

        // Li-ion discharge curve, mV -> %, interpolated (values from Solaar).
        static readonly int[,] Curva = { { 4186, 100 }, { 4067, 90 }, { 3989, 80 }, { 3922, 70 }, { 3859, 60 }, { 3811, 50 },
            { 3778, 40 }, { 3751, 30 }, { 3717, 20 }, { 3671, 10 }, { 3646, 5 }, { 3579, 2 }, { 3500, 0 } };
        public static int PorTensao(int mv) {
            if (mv >= Curva[0, 0]) return 100;
            for (int i = 1; i < Curva.GetLength(0); i++)
                if (mv >= Curva[i, 0]) {
                    double f = (mv - Curva[i, 0]) / (double)(Curva[i - 1, 0] - Curva[i, 0]);
                    return (int)Math.Round(Curva[i, 1] + f * (Curva[i - 1, 1] - Curva[i, 1]));
                }
            return 0;
        }
    }
}

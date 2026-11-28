using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace MonitorBateria {
    // Any Bluetooth device whose battery Windows already knows (the % shown in Settings > Bluetooth), any brand.
    // shortcut: Windows keeps the last value after the device disconnects, so it is shown as connected; check
    // DEVPKEY_Device_IsConnected if people ask for an offline state.
    class DispositivoBluetooth : Dispositivo {
        public readonly string Id;
        public DispositivoBluetooth(string id, string nome) { Id = id; Nome = nome; Icone = Glifo.Bluetooth; }
    }

    static class Bluetooth {
        public class Leitura { public string Id, Nome; public int Nivel; }

        [StructLayout(LayoutKind.Sequential)] struct PropKey { public Guid Fmt; public uint Pid; public PropKey(string g, uint p) { Fmt = new Guid(g); Pid = p; } }
        [StructLayout(LayoutKind.Sequential)] struct DevInfo { public int cbSize; public Guid Classe; public uint Inst; public IntPtr Reservado; }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetClassDevsW")]
        static extern IntPtr GetClassDevs(IntPtr classe, string enumerador, IntPtr janela, int flags);
        [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInfo(IntPtr s, int i, ref DevInfo d);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDevicePropertyW(IntPtr s, ref DevInfo d, ref PropKey k, out uint tipo, byte[] buf, int tam, out int req, int flags);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInstanceIdW(IntPtr s, ref DevInfo d, StringBuilder id, int tam, out int req);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);

        static PropKey Bateria = new PropKey("104EA319-6EE2-4701-BD47-8DDBF425BBE5", 2); // DEVPKEY_Bluetooth_Battery, byte 0-100
        static PropKey NomeAmigavel = new PropKey("A45C254E-DF1C-4EFD-8020-67D146A850E0", 14); // DEVPKEY_Device_FriendlyName

        public static List<Leitura> Ler() {
            var res = new List<Leitura>(); var nomes = new HashSet<string>();
            IntPtr s = GetClassDevs(IntPtr.Zero, null, IntPtr.Zero, 0x6); // ALLCLASSES | PRESENT
            if (s == new IntPtr(-1)) return res;
            try {
                var d = new DevInfo(); d.cbSize = Marshal.SizeOf(d);
                var buf = new byte[512]; uint tipo; int req;
                for (int i = 0; SetupDiEnumDeviceInfo(s, i, ref d); i++) {
                    if (!SetupDiGetDevicePropertyW(s, ref d, ref Bateria, out tipo, buf, buf.Length, out req, 0) || req < 1 || buf[0] > 100) continue;
                    int nivel = buf[0];
                    if (!SetupDiGetDevicePropertyW(s, ref d, ref NomeAmigavel, out tipo, buf, buf.Length, out req, 0)) continue;
                    string nome = Encoding.Unicode.GetString(buf, 0, Math.Max(0, req - 2));
                    if (!nomes.Add(nome)) continue; // a BLE device shows up on several nodes
                    var id = new StringBuilder(512); SetupDiGetDeviceInstanceIdW(s, ref d, id, 512, out req);
                    res.Add(new Leitura { Id = id.ToString(), Nome = nome, Nivel = nivel });
                }
            } finally { SetupDiDestroyDeviceInfoList(s); }
            return res;
        }
    }
}

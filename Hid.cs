using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MonitorBateria {
    // Minimal Windows HID access (setupapi + hid.dll), no external dependencies.
    static class Hid {
        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, out Caps c);
        [DllImport("hid.dll", CharSet = CharSet.Unicode)] static extern bool HidD_GetProductString(SafeFileHandle h, StringBuilder b, int len);
        [DllImport("setupapi.dll")] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr w, int f);
        [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int i, ref IfaceData data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr s, ref IfaceData d, IntPtr detail, int size, out int req, IntPtr di);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern SafeFileHandle CreateFile(string n, uint a, uint s, IntPtr sa, uint c, uint f, IntPtr t);

        [StructLayout(LayoutKind.Sequential)] struct IfaceData { public int cbSize; public Guid g; public int Flags; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)] public struct Caps {
            public ushort Usage, UsagePage, InLen, OutLen, FeatLen;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 27)] public ushort[] rest;
        }

        static List<string> Paths() {
            var res = new List<string>(); Guid g; HidD_GetHidGuid(out g);
            IntPtr s = SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, 0x12); // PRESENT | DEVICEINTERFACE
            var d = new IfaceData(); d.cbSize = Marshal.SizeOf(d);
            for (int i = 0; SetupDiEnumDeviceInterfaces(s, IntPtr.Zero, ref g, i, ref d); i++) {
                int req; SetupDiGetDeviceInterfaceDetail(s, ref d, IntPtr.Zero, 0, out req, IntPtr.Zero);
                IntPtr buf = Marshal.AllocHGlobal(req); Marshal.WriteInt32(buf, 8);
                if (SetupDiGetDeviceInterfaceDetail(s, ref d, buf, req, out req, IntPtr.Zero)) res.Add(Marshal.PtrToStringUni(buf + 4));
                Marshal.FreeHGlobal(buf);
            }
            SetupDiDestroyDeviceInfoList(s); return res;
        }

        public class Info { public string Path, Nome; public Caps Caps; }

        // Every HID collection present, with its usage page and report sizes (used by --hid to learn a new device).
        public static List<Info> Todos() {
            var res = new List<Info>();
            foreach (var p in Paths()) {
                using (var h = CreateFile(p, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero)) {
                    if (h.IsInvalid) continue;
                    IntPtr pre; if (!HidD_GetPreparsedData(h, out pre)) continue;
                    Caps c; HidP_GetCaps(pre, out c); HidD_FreePreparsedData(pre);
                    var sb = new StringBuilder(126); HidD_GetProductString(h, sb, 252);
                    res.Add(new Info { Path = p, Nome = sb.ToString(), Caps = c });
                }
            }
            return res;
        }

        // Finds the collection of a VID/PID with the given usage page and input length.
        public static string Find(string vidPid, ushort usagePage, int inLen) {
            foreach (var p in Paths()) {
                if (!p.ToLower().Contains(vidPid)) continue;
                using (var h = CreateFile(p, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero)) {
                    if (h.IsInvalid) continue;
                    IntPtr pre; if (!HidD_GetPreparsedData(h, out pre)) continue;
                    Caps c; HidP_GetCaps(pre, out c); HidD_FreePreparsedData(pre);
                    if (c.UsagePage == usagePage && c.InLen == inLen) return p;
                }
            }
            return null;
        }

        // Overlapped handle so a pending read never blocks a write.
        public static FileStream Open(string path, int reportLen) {
            var h = CreateFile(path, 0xC0000000u, 3, IntPtr.Zero, 3, 0x40000000u, IntPtr.Zero);
            if (h.IsInvalid) return null;
            return new FileStream(h, FileAccess.ReadWrite, reportLen, true);
        }
    }
    // MonitorBateria.exe --hid: lists every HID collection and records what each one sends for 40 s into hid.txt,
    // so the protocol of a new wireless device (VID:PID, usage page, report bytes) can be worked out.
    static class Diagnostico {
        public static int Rodar() {
            var sb = new StringBuilder(); var trava = new object();
            Action<string> log = s => { lock (trava) sb.AppendLine(s); };
            string arquivo = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "hid.txt");
            System.Windows.Forms.MessageBox.Show("Diagnóstico de dispositivos.\n\nDepois de clicar em OK, por 40 segundos: mexa o mouse, clique nos botões, aperte o botão de DPI e, se der, desligue e ligue o mouse.\n\nO resultado abre sozinho no Bloco de Notas.", "Monitor de Bateria");
            log("Monitor de Bateria - diagnostico HID - " + DateTime.Now);
            var todos = Hid.Todos();
            foreach (var d in todos)
                log(string.Format("[{0}] page=0x{1:X4} usage=0x{2:X4} in={3} out={4} feat={5} | {6}", d.Nome, d.Caps.UsagePage, d.Caps.Usage, d.Caps.InLen, d.Caps.OutLen, d.Caps.FeatLen, d.Path));
            var inicio = DateTime.Now; int n = 0;
            foreach (var d in todos) {
                var c = d.Caps; var path = d.Path; var nome = d.Nome;
                if (c.InLen == 0 || (c.UsagePage == 1 && (c.Usage == 2 || c.Usage == 6))) continue; // plain mouse/keyboard: the movement would drown the rest
                n++;
                var t = new Thread(() => {
                    string rotulo = string.Format("{0} page=0x{1:X4} in={2}", nome, c.UsagePage, c.InLen);
                    FileStream s = null;
                    try { s = Hid.Open(path, c.InLen); } catch (Exception e) { log("nao abriu " + rotulo + ": " + e.Message); return; }
                    if (s == null) { log("nao abriu " + rotulo); return; }
                    var buf = new byte[c.InLen]; int linhas = 0;
                    try {
                        while (linhas < 80) {
                            int k = s.Read(buf, 0, buf.Length); if (k <= 0) break; linhas++;
                            log(string.Format("{0,6} ms  {1}  {2}", (int)(DateTime.Now - inicio).TotalMilliseconds, rotulo, BitConverter.ToString(buf, 0, k)));
                        }
                    } catch (Exception) { }
                });
                t.IsBackground = true; t.Start();
            }
            log("escutando " + n + " interfaces...");
            Thread.Sleep(40000);
            log("fim");
            string texto; lock (trava) texto = sb.ToString();
            File.WriteAllText(arquivo, texto, Encoding.UTF8);
            try { Process.Start("notepad.exe", arquivo); } catch (Exception) { }
            return 0;
        }
    }
}

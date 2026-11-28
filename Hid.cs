using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MonitorBateria {
    // Minimal Windows HID access (setupapi + hid.dll), no external dependencies.
    static class Hid {
        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, out Caps c);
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
}

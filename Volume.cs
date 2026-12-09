using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MonitorBateria {
    // Spotify's volume in the Windows mixer (Core Audio), the same one as Settings > Sound > Volume mixer.
    // Spotify's own slider has no public control without a login, and both multiply, so this works the same for the ear.
    // shortcut: only the default output device, add the others if Spotify is sent to a different one.
    static class VolumeSpotify {
        public static float? Ler() {
            if (SpotifyConta.Conectada) { var p = SpotifyConta.Volume(); return p == null ? (float?)null : p.Value / 100f; } // Spotify's own slider
            float? v = null;
            Percorrer(s => { float f; if (v == null && s.GetMasterVolume(out f) == 0) v = f; });
            return v;
        }

        public static void Definir(float v) {
            if (SpotifyConta.Conectada) { SpotifyConta.DefinirVolume((int)Math.Round(v * 100)); return; }
            var ctx = Guid.Empty; v = Math.Max(0, Math.Min(1, v));
            Percorrer(s => s.SetMasterVolume(v, ref ctx));
        }

        static void Percorrer(Action<ISimpleAudioVolume> acao) {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            IMMDevice dispositivo;
            if (en.GetDefaultAudioEndpoint(0, 1, out dispositivo) != 0) return; // render, multimedia
            var iid = typeof(IAudioSessionManager2).GUID; object o;
            if (dispositivo.Activate(ref iid, 1, IntPtr.Zero, out o) != 0) return;
            IAudioSessionEnumerator sessoes;
            if (((IAudioSessionManager2)o).GetSessionEnumerator(out sessoes) != 0) return;
            int n; sessoes.GetCount(out n);
            for (int i = 0; i < n; i++) {
                IAudioSessionControl2 c;
                if (sessoes.GetSession(i, out c) != 0) continue;
                uint pid; c.GetProcessId(out pid);
                string nome;
                try { using (var p = Process.GetProcessById((int)pid)) nome = p.ProcessName; } catch { continue; }
                if (string.Equals(nome, "Spotify", StringComparison.OrdinalIgnoreCase)) acao((ISimpleAudioVolume)c); // Spotify may hold more than one session
            }
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator {
            int EnumAudioEndpoints(int fluxo, int estado, out IntPtr lista);
            int GetDefaultAudioEndpoint(int fluxo, int papel, out IMMDevice d);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice {
            int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionManager2 {
            int GetAudioSessionControl(IntPtr g, int f, out IntPtr c);
            int GetSimpleAudioVolume(IntPtr g, int f, out IntPtr v);
            int GetSessionEnumerator(out IAudioSessionEnumerator e);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionEnumerator {
            int GetCount(out int n);
            int GetSession(int i, out IAudioSessionControl2 c);
        }

        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionControl2 {
            // IAudioSessionControl, kept only for the vtable order
            int GetState(out int s); int GetDisplayName(out IntPtr n); int SetDisplayName(IntPtr n, IntPtr g);
            int GetIconPath(out IntPtr p); int SetIconPath(IntPtr p, IntPtr g); int GetGroupingParam(out Guid g); int SetGroupingParam(IntPtr g, IntPtr c);
            int RegisterAudioSessionNotification(IntPtr n); int UnregisterAudioSessionNotification(IntPtr n);
            int GetSessionIdentifier(out IntPtr s); int GetSessionInstanceIdentifier(out IntPtr s);
            int GetProcessId(out uint pid);
        }

        [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISimpleAudioVolume {
            int SetMasterVolume(float v, ref Guid ctx);
            int GetMasterVolume(out float v);
        }
    }
}

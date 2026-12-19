using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace SisyaTools
{
    internal static class WirelessInfo
    {
        // WLAN_CONNECTION_ATTRIBUTES through wlanSignalQuality. No pointers on x86 or x64.
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Connection
        {
            public uint State, Mode;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Profile;
            public uint Length;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Ssid;
            public uint BssType;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)] public byte[] Bssid;
            public uint PhyType, PhyIndex, Quality;
        }

        [DllImport("wlanapi.dll")]
        private static extern int WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out IntPtr client);
        [DllImport("wlanapi.dll")]
        private static extern int WlanQueryInterface(IntPtr client, ref Guid id, int opcode, IntPtr reserved,
            out uint size, out IntPtr data, IntPtr valueType);
        [DllImport("wlanapi.dll")]
        private static extern void WlanFreeMemory(IntPtr data);
        [DllImport("wlanapi.dll")]
        private static extern int WlanCloseHandle(IntPtr client, IntPtr reserved);

        internal static bool LayoutValid()
        {
            return Marshal.OffsetOf(typeof(Connection), "Ssid").ToInt32() == 524 &&
                Marshal.OffsetOf(typeof(Connection), "Quality").ToInt32() == 576;
        }

        internal static string Name(byte[] bytes)
        {
            try { return NetworkAdapter.Clean(new UTF8Encoding(false, true).GetString(bytes)); }
            catch (DecoderFallbackException) { return BitConverter.ToString(bytes); }
        }

        internal static string Read(Guid id, out uint? signal)
        {
            signal = null;
            const int currentConnection = 7;
            IntPtr client, data;
            uint version, size;
            int code = WlanOpenHandle(2, IntPtr.Zero, out version, out client);
            if (code != 0) throw new Win32Exception(code);
            try
            {
                code = WlanQueryInterface(client, ref id, currentConnection, IntPtr.Zero, out size, out data, IntPtr.Zero);
                if (code != 0) throw new Win32Exception(code);
                try
                {
                    if (data == IntPtr.Zero || !LayoutValid() || size < Marshal.SizeOf(typeof(Connection))) return null;
                    var link = (Connection)Marshal.PtrToStructure(data, typeof(Connection));
                    if (link.Length > link.Ssid.Length || link.Quality > 100) return null;
                    Array.Resize(ref link.Ssid, (int)link.Length);
                    signal = link.Quality;
                    return (link.Length == 0 ? "Скрытая сеть" : Name(link.Ssid)) + " / сигнал " + link.Quality + "%";
                }
                finally { if (data != IntPtr.Zero) WlanFreeMemory(data); }
            }
            finally { WlanCloseHandle(client, IntPtr.Zero); }
        }
    }
}

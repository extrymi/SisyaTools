using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace SisyaTools
{
    internal static class LanOptions
    {
        private const int PerConnection = 75, Refresh = 37, SettingsChanged = 39;
        private const int Flags = 1, Server = 2, Bypass = 3, Url = 4, FlagsUI = 10;

        // The native union also contains FILETIME (8 bytes even on x86).
        [StructLayout(LayoutKind.Explicit, Size = 8)]
        private struct Value
        {
            [FieldOffset(0)] public IntPtr Text;
            [FieldOffset(0)] public int Number;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Option { public int Id; public Value Data; }

        [StructLayout(LayoutKind.Sequential)]
        private struct OptionList
        {
            public int Size;
            public IntPtr Connection;
            public int Count, Error;
            public IntPtr Options;
        }

        [DllImport("wininet.dll", SetLastError = true, ExactSpelling = true)]
        private static extern bool InternetQueryOptionW(IntPtr handle, int option, ref OptionList list, ref int length);
        [DllImport("wininet.dll", SetLastError = true, ExactSpelling = true)]
        private static extern bool InternetSetOptionW(IntPtr handle, int option, ref OptionList list, int length);
        [DllImport("wininet.dll", SetLastError = true, ExactSpelling = true)]
        private static extern bool InternetSetOptionW(IntPtr handle, int option, IntPtr data, int length);
        [DllImport("kernel32.dll")]
        private static extern IntPtr GlobalFree(IntPtr pointer);

        internal static bool ValidLayout()
        {
            return Marshal.SizeOf(typeof(Option)) == (IntPtr.Size == 4 ? 12 : 16) &&
                Marshal.SizeOf(typeof(OptionList)) == (IntPtr.Size == 4 ? 20 : 32);
        }

        private static void CheckPolicy()
        {
            const string root = @"SOFTWARE\Policies\Microsoft\Windows\CurrentVersion\Internet Settings";
            const string restrictions = @"SOFTWARE\Policies\Microsoft\Internet Explorer\Control Panel";
            using (var machine = Profiles.Machine())
            using (var settings = machine.OpenSubKey(root))
            using (var computer = machine.OpenSubKey(restrictions))
            using (var user = Registry.CurrentUser.OpenSubKey(restrictions))
            {
                if (settings != null && Convert.ToInt32(settings.GetValue("ProxySettingsPerUser", 1)) == 0)
                    throw new InvalidOperationException("Прокси задан для всего компьютера политикой.");
                foreach (var key in new[] { computer, user })
                    if (key != null)
                        foreach (string field in new[] { "Proxy", "Autoconfig", "ConnectionsTab", "Connection Settings" })
                            if (Convert.ToInt32(key.GetValue(field, 0)) != 0)
                                throw new InvalidOperationException("Параметры LAN ограничены политикой.");
            }
        }

        internal static ProxySettings Read() { return Options(null); }

        internal static ProxySettings Save(ProxySettings expected, ProxySettings next)
        {
            if (!Read().Same(expected)) throw new InvalidOperationException("Параметры прокси изменились. Обновите список.");
            if (expected.Same(next)) return expected;
            Options(next, expected);
            if (!InternetSetOptionW(IntPtr.Zero, SettingsChanged, IntPtr.Zero, 0) ||
                !InternetSetOptionW(IntPtr.Zero, Refresh, IntPtr.Zero, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Запись выполнена, уведомление Windows не подтверждено");
            return Read();
        }

        internal static int[] Changed(ProxySettings old, ProxySettings next)
        {
            var ids = new List<int>();
            if (old.Flags != next.Flags) ids.Add(Flags);
            if (old.Server != next.Server) ids.Add(Server);
            if (old.Bypass != next.Bypass) ids.Add(Bypass);
            if (old.Pac != next.Pac) ids.Add(Url);
            return ids.ToArray();
        }

        private static ProxySettings Options(ProxySettings write, ProxySettings old = null)
        {
            CheckPolicy();
            if (!ValidLayout()) throw new InvalidOperationException("Неизвестный формат WinINet.");
            int[] ids = write == null ? new[] { FlagsUI, Server, Bypass, Url } : Changed(old, write);
            var items = Array.ConvertAll(ids, id => new Option { Id = id });
            var pin = GCHandle.Alloc(items, GCHandleType.Pinned);
            try
            {
                int size = Marshal.SizeOf(typeof(OptionList));
                var list = new OptionList { Size = size, Count = items.Length, Options = pin.AddrOfPinnedObject() };
                if (write != null)
                {
                    for (int i = 0; i < items.Length; ++i)
                    {
                        if (ids[i] == Flags) items[i].Data.Number = write.Flags;
                        else items[i].Data.Text = Marshal.StringToHGlobalUni(
                            ids[i] == Server ? write.Server : ids[i] == Bypass ? write.Bypass : write.Pac);
                    }
                    if (!InternetSetOptionW(IntPtr.Zero, PerConnection, ref list, size))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    return write;
                }
                if (!InternetQueryOptionW(IntPtr.Zero, PerConnection, ref list, ref size))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                return new ProxySettings(items[0].Data.Number, Marshal.PtrToStringUni(items[1].Data.Text),
                    Marshal.PtrToStringUni(items[2].Data.Text), Marshal.PtrToStringUni(items[3].Data.Text));
            }
            finally
            {
                for (int i = 0; i < items.Length; ++i)
                    if (ids[i] != Flags && ids[i] != FlagsUI && items[i].Data.Text != IntPtr.Zero)
                    {
                        if (write == null) GlobalFree(items[i].Data.Text);
                        else Marshal.FreeHGlobal(items[i].Data.Text);
                    }
                pin.Free();
            }
        }
    }
}

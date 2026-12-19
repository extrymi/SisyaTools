using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.NetworkInformation;

namespace SisyaTools
{
    internal sealed class NetworkAdapter
    {
        internal const uint Up = 1, Down = 2;
        private const uint Connected = 1, Disconnected = 2;
        internal Guid Id;
        internal string Device, Name, Description;
        internal NetworkInterfaceType Type;
        internal bool Physical, SharedDescription;
        internal uint Admin, Media;
        internal ulong LinkSpeed;
        internal uint Index;
        internal bool Online { get { return Admin == Up && Media == Connected; } }

        internal bool Wireless { get { return Type == NetworkInterfaceType.Wireless80211; } }
        private bool Ethernet
        {
            get
            {
                return Type == NetworkInterfaceType.Ethernet || Type == NetworkInterfaceType.GigabitEthernet ||
                    Type == NetworkInterfaceType.FastEthernetFx || Type == NetworkInterfaceType.FastEthernetT;
            }
        }

        internal string Kind { get { return !Physical ? "Другой" : Wireless ? "Wi-Fi" : Ethernet ? "Кабель" : "Другой"; } }
        internal string State
        {
            get
            {
                if (Admin == Down) return "отключён";
                if (Admin == Up && Media == Connected) return "подключён";
                if (Admin == Up && Media == Disconnected)
                    return Physical && Ethernet ? "нет кабеля" : "нет подключения";
                return "не удалось прочитать";
            }
        }

        internal static string Clean(string value)
        {
            var chars = (value ?? "").ToCharArray();
            for (int i = 0; i < chars.Length; ++i)
                if (Char.IsControl(chars[i]) || Char.GetUnicodeCategory(chars[i]) == UnicodeCategory.Format ||
                    chars[i] == '\u2028' || chars[i] == '\u2029') chars[i] = ' ';
            return new string(chars);
        }

        internal string Label
        {
            get { return Kind + " / " + State + "   " + UiText.Visible(String.IsNullOrWhiteSpace(Name) ? Id.ToString() : Name); }
        }

        internal static void MarkSharedDescriptions(IEnumerable<NetworkAdapter> adapters)
        {
            foreach (var group in adapters.GroupBy(a => a.Description, StringComparer.OrdinalIgnoreCase))
            {
                bool shared = group.Count() > 1;
                foreach (var adapter in group) adapter.SharedDescription = shared;
            }
        }

        internal static NetworkAdapter[] Choices(IEnumerable<NetworkAdapter> source, bool showAll)
        {
            return source.GroupBy(a => a.Id).Where(g => g.Key != Guid.Empty && g.Count() == 1)
                .Select(g => g.Single()).Where(a => showAll || a.Physical && (a.Ethernet || a.Wireless))
                .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(a => a.Id).ToArray();
        }

        internal static NetworkAdapter[] Preferred(IEnumerable<NetworkAdapter> source)
        {
            var physical = Choices(source, false);
            var online = physical.Where(a => a.Online).ToArray();
            var wired = online.Where(a => a.Ethernet).ToArray();
            return wired.Length > 0 ? wired : online.Length > 0 ? online : physical;
        }

        // A display name or an interface index can be reassigned to another device.
        internal NetworkAdapter Find(IEnumerable<NetworkAdapter> source)
        {
            var match = source.Where(a => a.Id == Id && Id != Guid.Empty).Take(2).ToArray();
            return match.Length == 1 && String.Equals(match[0].Device, Device, StringComparison.OrdinalIgnoreCase)
                ? match[0] : null;
        }
    }
}

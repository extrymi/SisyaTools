using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace SisyaTools
{
    internal sealed class DnsPreset
    {
        internal readonly string Name;
        internal readonly string[] Servers;

        private DnsPreset(string name, string first, string second)
        {
            Name = name;
            Servers = new[] { first, second };
        }

        internal static readonly DnsPreset[] All = {
            new DnsPreset("Google", "8.8.8.8", "8.8.4.4"),
            new DnsPreset("Яндекс", "77.88.8.8", "77.88.8.1"),
            new DnsPreset("Cloudflare", "1.1.1.1", "1.0.0.1"),
            new DnsPreset("Quad9", "9.9.9.9", "149.112.112.112")
        };

        internal static DnsPreset Match(string[] servers)
        {
            return servers == null ? null : All.FirstOrDefault(p => p.Servers.SequenceEqual(servers));
        }
    }

    internal sealed class NetworkSettings
    {
        internal const string Unknown = "Не удалось определить";
        internal bool? Dhcp, AutoDns, IPv6;
        internal string[] Addresses, Masks, Gateways, Dns, Dns6, Addresses6;
        internal string LeaseStart, LeaseEnd;
        internal uint? Signal;
        internal string Mac, Wireless, DhcpServer;
        internal readonly List<string> Errors = new List<string>();

        private static bool IPv4(string text)
        {
            IPAddress address;
            return IPAddress.TryParse(text, out address) && address.AddressFamily == AddressFamily.InterNetwork;
        }

        internal static string[] V4(string[] items)
        {
            return (items ?? new string[0]).Where(IPv4).ToArray();
        }

        internal void ReadAddresses(string[] addresses, string[] masks)
        {
            Addresses = V4(addresses);
            Masks = new string[Addresses.Length];
            int next = 0;
            for (int i = 0; addresses != null && i < addresses.Length; i++)
                if (IPv4(addresses[i])) Masks[next++] = masks != null && i < masks.Length ? masks[i] : null;
        }

        internal void SetDnsMode(string manual)
        {
            var servers = manual.Split(new[] { ',', ' ', '\t', ';' }, StringSplitOptions.RemoveEmptyEntries);
            AutoDns = servers.Length == 0 ? true : (Dns != null && servers.SequenceEqual(Dns) ? (bool?)false : null);
        }

        internal string IpMode { get { return !Dhcp.HasValue ? Unknown : Dhcp.Value ? "DHCP (автоматически)" : "Статический IP"; } }
        internal bool SameIp(NetworkSettings other)
        {
            return Dhcp == other.Dhcp && Same(Addresses, other.Addresses) && Same(Masks, other.Masks) && Same(Gateways, other.Gateways);
        }

        private static bool Same(string[] a, string[] b)
        {
            return a == null ? b == null : b != null && a.SequenceEqual(b);
        }

        internal bool SameDns(NetworkSettings other)
        {
            return AutoDns == other.AutoDns && Same(Dns, other.Dns);
        }
        internal string DnsMode
        {
            get
            {
                if (!AutoDns.HasValue) return Unknown;
                var match = DnsPreset.Match(Dns);
                return (AutoDns.Value ? "Автоматически" : "Вручную") + (match == null ? "" : " (" + match.Name + ")");
            }
        }

        internal static string Speed(ulong bits)
        {
            if (bits == 0 || bits == UInt64.MaxValue) return null;
            bool giga = bits >= 1000000000;
            return (bits / (giga ? 1000000000m : 1000000m)).ToString("0.###", CultureInfo.GetCultureInfo("ru-RU")) +
                (giga ? " Гбит/с" : " Мбит/с");
        }

        internal static string DisplayAddresses(string[] values)
        {
            return values == null ? Unknown : values.Length == 0 ? "Нет" : UiText.Visible(String.Join(", ", values));
        }

        private static string Field(string label, string value)
        {
            return label.PadRight(18) + (String.IsNullOrWhiteSpace(value) ? Unknown : UiText.Visible(value));
        }

        internal IEnumerable<string> Lines(NetworkAdapter adapter)
        {
            yield return adapter.Label;
            if (!String.IsNullOrEmpty(adapter.Description)) yield return UiText.Visible(adapter.Description);
            if (adapter.Online) yield return Field("Скорость", Speed(adapter.LinkSpeed));
            if (adapter.Wireless && adapter.Online) yield return Field("Сеть Wi-Fi", Wireless);
            yield return Field("MAC-адрес", Mac);
            yield return Field("Тип настройки", IpMode);
            if (Addresses == null || Addresses.Length == 0) yield return Field("IPv4", Addresses == null ? null : "Нет адреса");
            else for (int i = 0; i < Addresses.Length; i++)
            {
                yield return Field("IPv4", Addresses[i]);
                yield return Field("Маска", Masks[i]);
            }
            yield return Field("Шлюз", DisplayAddresses(Gateways));
            yield return Field("Тип DNS", DnsMode);
            if (Dns == null || Dns.Length == 0) yield return Field("DNS IPv4", Dns == null ? null : "Нет адресов");
            else for (int i = 0; i < Dns.Length; ++i)
                yield return Field(i == 0 ? "Основной DNS" : i == 1 ? "Дополнительный" : "DNS " + (i + 1), Dns[i]);
            yield return Field("IPv6", !IPv6.HasValue ? null : IPv6.Value ? "Включён" : "Отключён");
            foreach (string error in Errors) yield return error;
        }
    }
}

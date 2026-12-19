using System;
using System.Globalization;

namespace SisyaTools
{
    internal static class IPv4
    {
        private static bool Decimal(string text, out byte number)
        {
            number = 0;
            if (text.Length == 0 || text.Length > 3 || text.Length > 1 && text[0] == '0') return false;
            foreach (char c in text) if (c < '0' || c > '9') return false;
            return Byte.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number);
        }

        internal static bool Parse(string text, out uint value)
        {
            value = 0;
            string[] parts = (text ?? "").Split('.');
            if (parts.Length != 4) return false;
            foreach (string part in parts)
            {
                byte n;
                if (!Decimal(part, out n)) return false;
                value = (value << 8) | n;
            }
            return true;
        }

        private static bool Unicast(uint address)
        {
            uint first = address >> 24;
            return first != 0 && first < 224;
        }

        private static bool Host(uint address, uint mask)
        {
            return Unicast(address) && (address >> 24) != 127 && (address & ~mask) != 0 && (address & ~mask) != ~mask;
        }

        internal static string Validate(IPDraft draft, out int field)
        {
            uint mask, ip, gateway;
            field = 2;
            if (draft.Mask != null && draft.Mask.StartsWith("/", StringComparison.Ordinal))
            {
                byte prefix;
                if (!Decimal(draft.Mask.Substring(1), out prefix) || prefix < 1 || prefix > 30)
                    return "Для обычной подсети нужен префикс от /1 до /30. Для особых маршрутов используйте F6.";
                mask = UInt32.MaxValue << (32 - prefix);
            }
            else if (!Parse(draft.Mask, out mask) || mask == 0 || ~mask < 3 || ((~mask + 1) & ~mask) != 0)
                return "Нужна непрерывная маска с местом для адресов узлов, например 255.255.255.0 или /24.";
            field = 1;
            if (!Parse(draft.Address, out ip) || !Host(ip, mask))
                return "Нужен IPv4 узла. Проверьте октеты, адрес сети и широковещательный адрес.";
            field = 3;
            if (draft.Gateway != "" && (!Parse(draft.Gateway, out gateway) || !Host(gateway, mask) ||
                gateway == ip || (ip & mask) != (gateway & mask)))
                return "Шлюз должен быть другим узлом той же подсети. Для особого маршрута используйте F6.";
            field = 0;
            draft.Mask = String.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}.{3}",
                mask >> 24, mask >> 16 & 255, mask >> 8 & 255, mask & 255);
            return null;
        }

        internal static string DnsError(string[] servers)
        {
            if (servers == null || servers.Length < 1 || servers.Length > 2) return "Укажите один или два адреса.";
            foreach (string ip in servers)
            {
                uint number;
                if (!Parse(ip, out number) || !Unicast(number))
                    return "Нужен IPv4 сервера из четырёх десятичных чисел от 0 до 255 без ведущих нулей.";
            }
            return servers.Length == 2 && servers[0] == servers[1] ? "Адреса DNS совпадают." : null;
        }
    }

    internal sealed class IPDraft
    {
        internal string Address, Mask, Gateway;
        internal IPDraft(NetworkSettings data)
        {
            Address = First(data.Addresses);
            Mask = First(data.Masks);
            Gateway = First(data.Gateways);
        }

        private static string First(string[] data) { return data != null && data.Length != 0 ? data[0] ?? "" : ""; }
        internal string Validate() { int field; return IPv4.Validate(this, out field); }

        internal bool Matches(NetworkSettings data)
        {
            return data.Dhcp == false && data.Addresses != null && data.Addresses.Length == 1 && data.Addresses[0] == Address &&
                data.Masks != null && data.Masks.Length == 1 && data.Masks[0] == Mask && data.Gateways != null &&
                (Gateway == "" ? data.Gateways.Length == 0 : data.Gateways.Length == 1 && data.Gateways[0] == Gateway);
        }
    }
}

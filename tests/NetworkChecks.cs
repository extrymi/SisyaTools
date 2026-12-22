using System;
using System.Linq;
using System.Net.NetworkInformation;

namespace SisyaTools
{
    internal static partial class Tests
    {
        internal static NetworkAdapter Cable(string name)
        {
            return new NetworkAdapter {
                Id = Guid.NewGuid(), Device = "PCI\\" + name, Name = name, Physical = true,
                Type = NetworkInterfaceType.Ethernet, Admin = 1, Media = 1
            };
        }

        private static void NetworkChecks()
        {
            UiChecks();
            Check(Program.DisplayVersion == "1.4.2" && Program.FormatVersion(new Version(1, 2, 1, 3)) == "1.2.1.3",
                "display version suppresses only zero revision");
            var cable = Cable("Wi-Fi");
            var other = Cable("Карта");
            var wifi = Cable("Ethernet");
            wifi.Type = NetworkInterfaceType.Wireless80211;
            var vpn = Cable("VPN");
            vpn.Physical = false;
            var unknown = Cable("Без типа");
            unknown.Type = NetworkInterfaceType.Unknown;
            var all = new[] { vpn, unknown, wifi, cable, other };
            Check(NetworkAdapter.Choices(all, false).Length == 3 && NetworkAdapter.Choices(all, true).Length == 5,
                "virtual and unknown devices require explicit display");
            Check(NetworkAdapter.Preferred(all).Length == 2, "two connected Ethernet devices require a choice");
            other.Admin = 2;
            Check(NetworkAdapter.Preferred(all).Single() == cable && other.State == "отключён",
                "Ethernet wins over Wi-Fi regardless of name or stale media on disabled device");
            cable.Media = 2;
            Check(NetworkAdapter.Preferred(all).Single() == wifi && cable.State == "нет кабеля",
                "connected wireless wins over unplugged cable");
            wifi.Media = 2;
            Check(wifi.State == "нет подключения" && NetworkAdapter.Preferred(all).Length == 3,
                "offline physical devices remain selectable");
            Check(!NetworkAdapter.Preferred(new[] { vpn, unknown }).Any(), "no automatic VPN or unknown device");
            var renamed = Cable("Новое имя");
            renamed.Id = cable.Id;
            renamed.Device = cable.Device.ToLowerInvariant();
            Check(cable.Find(new[] { other, renamed }) == renamed, "F5 follows identity, not display name");
            Check(cable.Find(new[] { other, Cable(cable.Name) }) == null, "same name cannot replace missing device");
            renamed.Device = other.Device;
            Check(cable.Find(new[] { renamed }) == null, "reused GUID with different PnP device rejected");
            Check(cable.Find(new[] { cable, renamed }) == null, "ambiguous GUID rejected");
            Check(!NetworkAdapter.Choices(new[] { cable, renamed }, true).Any(), "ambiguous GUID cannot be picked by hand");
            cable.Admin = 0;
            Check(cable.State == "не удалось прочитать", "unknown admin state is not a missing cable");
            cable.Id = Guid.Empty;
            Check(!NetworkAdapter.Choices(new[] { cable }, true).Any(), "no selection without identity");
            Check(NetworkAdapter.Clean("имя\r\n\t\u001b\u202eX") == "имя     X", "unsafe console characters stripped");
            NetworkDetailsChecks();
            int flushes = 0;
            Check(NetworkCommands.Flush(() => ++flushes).Contains("очищен") && flushes == 1, "one DNS cache flush");
            Check(NetworkCommands.Flush(() => { ++flushes; throw new TimeoutException(); }).Contains("7") &&
                flushes == 2, "flush failure suggests a separate retry");
            Check(NetworkCommands.Flush(() => ++flushes).Contains("очищен") && flushes == 3, "flush can be retried alone");
            DnsChecks();
            IpChecks();
            AdapterChecks();
            HostsChecks();
            ProxyChecks();
            DiagnosticChecks();
        }

        private static void NetworkDetailsChecks()
        {
            var data = new NetworkSettings { Dhcp = true, Dns = new[] { "8.8.8.8", "8.8.4.4" } };
            data.ReadAddresses(new[] { "192.0.2.1", "fe80::1", "192.0.2.2" }, new[] { "255.255.255.0", "64" });
            Check(data.Addresses.Length == 2 && data.Masks[0] == "255.255.255.0" && data.Masks[1] == null,
                "preserve multiple IPv4 addresses with matching mask positions");
            Check(data.DnsMode.Contains("Не удалось"), "no DNS mode inferred from address");
            data.SetDnsMode("8.8.8.8,8.8.4.4");
            Check(data.DnsMode == "Вручную (Google)" && data.IpMode.StartsWith("DHCP"), "manual DNS independent of DHCP");
            data.Dhcp = false;
            data.SetDnsMode("");
            Check(data.IpMode == "Статический IP" && data.DnsMode == "Автоматически (Google)", "automatic source can match preset");
            data.SetDnsMode("1.1.1.1");
            Check(!data.AutoDns.HasValue, "conflicting DNS sources not guessed");
            Check(DnsPreset.Match(new[] { "8.8.8.8" }) == null && DnsPreset.Match(data.Dns.Reverse().ToArray()) == null,
                "preset requires an exact ordered pair");
            Check(NetworkSettings.Speed(1000000000) == "1 Гбит/с" && NetworkSettings.Speed(UInt64.MaxValue) == null,
                "link speed in bits per second and unknown sentinel");
            Check(WirelessInfo.LayoutValid(), "native Wi-Fi SSID and signal offsets");
            NetworkReader.ReadPart(data, "Wi-Fi", () => { throw new UnauthorizedAccessException(); });
            Check(data.Errors.Count == 1 && data.Dhcp == false, "local query failure preserves other details");
            var wrapped = UiText.Wrap(new string('я', 144), 39).ToList();
            Check(wrapped.Count == 4 && String.Concat(wrapped) == new string('я', 144), "narrow network screen preserves values");
            Check(WirelessInfo.Name(new byte[] { 0xD0, 0xAF, 0x00 }) == "Я " &&
                WirelessInfo.Name(new byte[] { 255 }) == "FF", "SSID UTF-8 and raw octets");
        }
    }
}

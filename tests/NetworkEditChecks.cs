using System;
using System.Collections.Generic;
using System.Linq;

namespace SisyaTools
{
    internal static partial class Tests
    {
        internal sealed class EditReader : NetworkReader
        {
            internal NetworkAdapter Current = Cable("Основная");
            internal NetworkSettings Data = Config(true, "192.0.2.1");
            internal override List<NetworkAdapter> Adapters() { return new List<NetworkAdapter> { Current }; }
            internal override NetworkSettings Settings(NetworkAdapter adapter) { return Data; }
            internal bool RouteConflict;
            internal int Waits;
            internal override void Wait() { ++Waits; }
            internal override bool RoutesMatch(NetworkAdapter adapter, NetworkSettings settings) { return !RouteConflict; }
        }

        private static NetworkSettings Config(bool automatic, params string[] servers)
        {
            return new NetworkSettings { Dhcp = true, IPv6 = true, AutoDns = automatic, Dns = servers,
                Addresses = new[] { "192.0.2.11" }, Masks = new[] { "255.255.255.0" }, Gateways = new[] { "192.0.2.254" } };
        }

        internal sealed class EditCommands : NetworkCommands
        {
            internal readonly EditReader Reader = new EditReader();
            internal readonly List<string> Calls = new List<string>();
            internal string Fail;
            internal EditCommands() { Reader.Current.Index = 9; }
            private void Call(string step)
            {
                Calls.Add(step);
                if (Fail == step) throw new InvalidOperationException(step);
            }
            internal override void ClearCache() { Call("flush"); }
            internal override void ResetWinsock() { Call("winsock"); }
            internal override string ResetWindowsNetwork() { Call("windows"); return "Модель сброса"; }
            internal override void ResetTcpIp(Action<string> output)
            {
                if (Fail == "start") { Call("start"); return; }
                output("step 1\r\nstep\u001b2\n");
                Call("tcp");
            }
            internal override void Reboot() { Call("reboot"); }
            internal override void BindIPv6(NetworkAdapter target, bool enable)
            {
                Call(enable ? "v6on" : "v6off");
                Reader.Data.IPv6 = enable;
            }
            internal override void Power(NetworkAdapter target, bool enable)
            {
                Call(enable ? "up" : "down");
                if (Fail != "stuck") Reader.Current.Admin = enable ? NetworkAdapter.Up : NetworkAdapter.Down;
            }
            internal override bool RequestLeaseChange(NetworkAdapter target, bool renew)
            {
                if (target.Index != 9 || target.Id != Reader.Current.Id) throw new Exception("wrong lease target");
                Call(renew ? "renew" : "release");
                Reader.Data = Config(true);
                if (!renew || Fail == "waiting") Reader.Data.Addresses = new string[0];
                if (Fail == "replaced") Reader.Current = Cable("Основная");
                if (Fail == "static") Reader.Data.Dhcp = false;
                return Fail == (renew ? "renew-boot" : "release-boot");
            }
            internal override void EnableDhcp(uint index)
            {
                Call("dhcp");
                Reader.Data = Config(Reader.Data.AutoDns.Value, Reader.Data.Dns);
                Reader.Data.Addresses = new[] { "169.254.1.1" };
            }
            internal override void WriteIp(uint index, IPDraft draft)
            {
                Call("ip");
                var previous = Reader.Data;
                var data = Config(previous.AutoDns.Value, previous.Dns);
                data.Dhcp = false;
                data.Addresses = new[] { draft.Address };
                data.Masks = new[] { draft.Mask };
                data.Gateways = draft.Gateway == "" ? new string[0] : new[] { draft.Gateway };
                Reader.Data = data;
            }
            internal override void WriteDns(uint index, string ip, bool append)
            {
                if (index != 9) throw new Exception("wrong index");
                Call(append ? "add" : "set");
                if (Fail == "ignored") return;
                var previous = Reader.Data;
                Reader.Data = ip == null ? Config(true, Reader.Data.Dns) :
                    append ? Config(false, Reader.Data.Dns[0], ip) : Config(false, ip);
                Reader.Data.Dhcp = Fail == "external" ? !previous.Dhcp : previous.Dhcp;
                Reader.Data.Addresses = previous.Addresses;
                Reader.Data.Masks = previous.Masks;
                Reader.Data.Gateways = previous.Gateways;
                Reader.Data.IPv6 = previous.IPv6;
            }
            internal NetworkEdit Edit()
            {
                return new NetworkEdit(Reader, this, Reader.Current, Reader.Data);
            }
        }

        private static void AdapterChecks()
        {
            LeaseChecks();
            StackChecks();
            var f = new EditCommands();
            Check(f.Edit().Restart().Contains("перезапущен") && f.Calls.SequenceEqual(new[] { "down", "up" }),
                "restart verifies both transitions");
            f = new EditCommands { Fail = "up" };
            Check(f.Edit().Restart().Contains("Частично") && f.Reader.Current.Admin == NetworkAdapter.Down &&
                f.Calls.SequenceEqual(new[] { "down", "up" }), "restart failure preserves recovery path");
            f.Edit().Restart();
            Check(f.Calls.Count == 2, "cannot restart an already disabled device");
            f = new EditCommands { Fail = "stuck" };
            Check(f.Edit().Restart().Contains("не подтверждено") && f.Calls.SequenceEqual(new[] { "down" }),
                "no blind enable after uncertain disable");
            f = new EditCommands();
            f.Reader.Current.Media = 2;
            f.Edit().Power(false);
            f.Edit().Power(true);
            Check(f.Calls.SequenceEqual(new[] { "down", "up" }) && f.Reader.Current.Admin == 1, "power without cable");
            f.Fail = "stuck";
            Check(f.Edit().Power(false).Contains("не подтверждено") && f.Reader.Waits > 0, "power request times out");
            var old = f.Edit();
            f.Reader.Current = Cable("Основная");
            old.Power(false);
            Check(f.Calls.Count == 3, "new device protected from old power confirmation");
            f = new EditCommands();
            f.Reader.Current.Description = "PCI adapter";
            f.Edit().ToggleIPv6();
            f.Edit().ToggleIPv6();
            Check(f.Calls.SequenceEqual(new[] { "v6off", "v6on" }) && f.Reader.Data.Dhcp == true, "toggle only IPv6 binding");
            old = f.Edit();
            f.Reader.Data = Config(true, "192.0.2.1");
            f.Reader.Data.IPv6 = false;
            old.ToggleIPv6();
            Check(f.Calls.Count == 2, "stale binding confirmation rejected");
            f.Reader.Data.IPv6 = null;
            f.Edit().ToggleIPv6();
            Check(f.Calls.Count == 2, "unknown binding protected");
            f = new EditCommands();
            f.Reader.Current.Description = "PCI adapter";
            old = f.Edit();
            var duplicate = Cable("Соседняя");
            duplicate.Description = "PCI ADAPTER";
            NetworkAdapter.MarkSharedDescriptions(new[] { f.Reader.Current, duplicate });
            old.ToggleIPv6();
            Check(f.Calls.Count == 0 && duplicate.SharedDescription, "duplicate adapter descriptions block IPv6 even with one binding");
            Check(NetworkReader.UniqueBinding(new bool?[] { true }) == true &&
                NetworkReader.UniqueBinding(new bool?[] { false }) == false &&
                NetworkReader.UniqueBinding(new bool?[] { true, false }) == null &&
                NetworkReader.UniqueBinding(new bool?[] { false, false }) == null &&
                NetworkReader.UniqueBinding(new bool?[] { true, null }) == null &&
                NetworkReader.UniqueBinding(new bool?[0]) == null, "binding state requires exactly one row regardless of Enabled");
        }

        private static void StackChecks()
        {
            Check(Menu.ResetPage(19045) == "ms-settings:network-status" &&
                Menu.ResetPage(22000) == "ms-settings:network-advancedsettings", "Windows network settings by build");
            const string question = "Вы действительно хотите сбросить параметры сети?";
            string[] buttons = { "Да", "Нет" };
            Check(WindowsNetworkReset.MatchesDialog("Сброс сети", new[] { "Сброс сети", question }, buttons) &&
                !WindowsNetworkReset.MatchesDialog("Сброс сети", new[] { "Чужой заголовок", question }, buttons) &&
                !WindowsNetworkReset.MatchesDialog("Сброс сети", new[] { "Сброс сети", question, "ещё" }, buttons),
                "Windows 10 popup has a separate title and exact question");
            Check(WindowsNetworkReset.MatchesQuestion("Сброс сети", question, "Да", "Нет") &&
                WindowsNetworkReset.MatchesQuestion("Network reset", "Are you sure you want to reset your network settings?",
                    "Yes", "No"), "unique full reset question");
            Check(!WindowsNetworkReset.MatchesQuestion("Сброс", question, "Да", "Нет") &&
                !WindowsNetworkReset.MatchesQuestion("Сброс сети", question, "Нет", "Да") &&
                !WindowsNetworkReset.MatchesQuestion("Сброс сети", question + "!", "Да", "Нет"),
                "wrong question, title or button order never confirmed");
            var f = new EditCommands();
            var reset = new StackReset();
            Check(!reset.RebootNeeded && f.Calls.Count == 0, "no automatic Winsock reset");
            Check(reset.Apply(StackChoice.Winsock, f).Contains("кодом 0") && reset.RebootNeeded &&
                f.Calls.SequenceEqual(new[] { "winsock" }), "Winsock requests separate reboot");
            reset = new StackReset();
            f = new EditCommands { Fail = "winsock" };
            Check(reset.Apply(StackChoice.Winsock, f).Contains("не подтверждён") && !reset.RebootNeeded &&
                f.Calls.Count == 1, "failed Winsock no reboot or repeat");
            foreach (string fail in new[] { null, "tcp" })
            {
                reset = new StackReset();
                f = new EditCommands { Fail = fail };
                string result = reset.Apply(StackChoice.TcpIp, f);
                Check(reset.OfferReboot && reset.RebootNeeded == (fail == null) &&
                    result.Contains(fail == null ? "кодом 0" : "не подтверждён") &&
                    reset.Details.SequenceEqual(new[] { "step 1", "step[U+001B]2" }) && f.Calls.SequenceEqual(new[] { "tcp" }),
                    "TCP/IP details preserved without retries " + (fail ?? "success"));
            }
            reset = new StackReset();
            reset.Apply(StackChoice.TcpIp, new EditCommands { Fail = "start" });
            Check(!reset.OfferReboot, "no reboot for TCP/IP process launch failure");
            foreach (string fail in new[] { "winsock", "tcp", null })
            {
                f = new EditCommands { Fail = fail };
                reset = new StackReset();
                string[] lines = reset.Apply(StackChoice.Both, f).Split('\n');
                Check(f.Calls.SequenceEqual(new[] { "winsock", "tcp" }) && reset.OfferReboot && lines.Length == 2 &&
                    lines[0].StartsWith("Winsock") && lines[0].Contains("не подтверждён") == (fail == "winsock") &&
                    lines[1].StartsWith("TCP/IP") && lines[1].Contains("не подтверждён") == (fail == "tcp"),
                    "separate stack results and no automatic reboot " + (fail ?? "success"));
            }
        }

        private static void LeaseChecks()
        {
            var f = new EditCommands();
            var edit = f.Edit();
            Check(edit.LeaseRestriction() == null && f.Calls.Count == 0, "lease preview is read only");
            f.Reader.Data = Config(true);
            f.Reader.Data.Dhcp = false;
            edit.RefreshLease();
            f.Edit().RefreshLease();
            Check(f.Calls.Count == 0, "stale and static lease never released");
            foreach (string fail in new[] { "release", "replaced", "static", "release-boot", "renew", "renew-boot", "waiting", null })
            {
                f = new EditCommands { Fail = fail };
                string result = f.Edit().RefreshLease();
                bool both = fail == null || fail == "waiting" || fail == "renew" || fail == "renew-boot";
                string expected = fail == null ? "Получен IPv4" : fail == "release" ? "не подтверждено" :
                    fail == "waiting" ? "Ожидается" : fail.EndsWith("-boot") ? "перезагрузки" : "Частично";
                Check(result.Contains(expected) && f.Calls.SequenceEqual(both ? new[] { "release", "renew" } :
                    new[] { "release" }) && f.Reader.Waits == (fail == "waiting" ? 8 : 0), "DHCP lease " + (fail ?? "success"));
            }
        }

        private static void IpChecks()
        {
            var f = new EditCommands();
            var ip = new IPDraft(f.Reader.Data) { Mask = "/24", Gateway = "" };
            Check(ip.Validate() == null && ip.Mask == "255.255.255.0" && f.Calls.Count == 0, "prefix and empty gateway preview");
            foreach (string mask in new[] { "/0", "/01", "/33", "255.0.255.0", "255.255.255.254", "255.255.255.255" })
            {
                ip.Mask = mask;
                Check(ip.Validate() != null, "reject unsupported subnet " + mask);
            }
            ip.Mask = "255.255.255.0";
            foreach (string address in new[] { "192.0.2.0", "192.0.2.255", "127.0.0.1", "224.1.1.1" })
            {
                ip.Address = address;
                Check(ip.Validate() != null, "reject host " + address);
            }
            ip.Address = "192.0.2.101";
            foreach (string gateway in new[] { ip.Address, "192.0.3.1", "192.0.2.0", "192.0.2.255" })
            {
                ip.Gateway = gateway;
                f.Edit().ApplyIp(ip);
            }
            Check(!f.Calls.Any(), "no write with invalid gateway");
            ip.Gateway = "";
            f.Reader.RouteConflict = true;
            f.Edit().ApplyIp(ip);
            Check(!f.Calls.Any(), "unrelated default route protected");
            f.Reader.RouteConflict = false;
            f.Edit().ApplyIp(ip);
            f.Edit().ApplyIp(ip);
            Check(f.Calls.SequenceEqual(new[] { "ip" }) && !f.Reader.Data.Gateways.Any(), "static IPv4 clears gateway only once");
            f.Reader.Data.Addresses = new[] { "10.1.1.1", "10.1.1.2" };
            f.Edit().ApplyIp(ip);
            Check(f.Calls.Count == 1, "multiple addresses never overwritten");
            f = new EditCommands();
            f.Reader.Data.Dhcp = false;
            f.Reader.Data.AutoDns = false;
            Check(f.Edit().ApplyDhcp().Contains("ожидается") && f.Reader.Waits > 0 &&
                f.Calls.SequenceEqual(new[] { "dhcp" }) && f.Reader.Data.AutoDns == false, "DHCP waiting, manual DNS unchanged");
            f.Edit().ApplyDhcp();
            Check(f.Calls.Count == 1, "DHCP already active never releases lease");
            f = new EditCommands { Fail = "external" };
            f.Reader.Data.Dhcp = f.Reader.Data.AutoDns = false;
            Check(f.Edit().ApplyBoth().Contains("Частично") && f.Calls.SequenceEqual(new[] { "set", "flush" }),
                "external IP change during DNS prevents a DHCP write");
            foreach (string fail in new[] { "set", "dhcp", null })
            {
                f = new EditCommands { Fail = fail };
                f.Reader.Data.Dhcp = f.Reader.Data.AutoDns = false;
                string result = f.Edit().ApplyBoth();
                Check(f.Calls.SequenceEqual(fail == "set" ? new[] { "set" } : new[] { "set", "flush", "dhcp" }) &&
                    (fail != "dhcp" || result.Contains("DNS изменён") && result.Contains("DHCP не подтверждён")),
                    "joint DNS and IP order and partial result " + (fail ?? "success"));
            }
        }

        private static void DnsChecks()
        {
            foreach (var preset in DnsPreset.All)
            {
                var fake = new EditCommands();
                var edit = fake.Edit();
                Check(edit.DnsPreview(preset.Servers).Any() && fake.Calls.Count == 0, "DNS preview is read only " + preset.Name);
                edit.ApplyDns(preset.Servers);
                Check(fake.Calls.SequenceEqual(new[] { "set", "add", "flush" }) && fake.Reader.Data.IPv6 == true &&
                    fake.Reader.Data.DnsMode.Contains(preset.Name), "DNS preset and single flush " + preset.Name);
                fake.Edit().ApplyDns(preset.Servers);
                Check(fake.Calls.Count == 3, "DNS unchanged no repeat " + preset.Name);
            }
            var pair = DnsPreset.All[0].Servers;
            var f = new EditCommands { Fail = "add" };
            Check(f.Edit().ApplyDns(pair).Contains("Частично") && f.Calls.SequenceEqual(new[] { "set", "add", "flush" }),
                "second DNS failure still clears cache once");
            f = new EditCommands { Fail = "set" };
            f.Edit().ApplyDns(pair);
            Check(f.Calls.SequenceEqual(new[] { "set" }), "failed DNS unchanged does not clear cache");
            f = new EditCommands { Fail = "ignored" };
            Check(f.Edit().ApplyDns(pair).Contains("не подтверждён") && f.Calls.SequenceEqual(new[] { "set" }),
                "zero exit with unchanged DNS does not clear cache");
            f = new EditCommands { Fail = "flush" };
            Check(f.Edit().ApplyDns(pair).Contains("клавишей 7") && f.Reader.Data.Dns.SequenceEqual(pair), "DNS saved before flush failure");
            f = new EditCommands();
            var old = f.Edit();
            f.Reader.Current = Cable("Основная");
            old.ApplyDns(pair);
            Check(f.Calls.Count == 0, "replacement before confirmation prevents DNS write");
            old = f.Edit();
            f.Reader.Data = Config(false, "192.0.2.10");
            old.ApplyDns(pair);
            Check(f.Calls.Count == 0, "concurrent DNS change stops write");
            f = new EditCommands();
            foreach (string value in new[] { "", "127.1", "08.8.8.8", "1.2.3.256", "0.0.0.0", "224.1.1.1",
                "8.8.8.8 ", "+8.8.8.8", "1.2.3.4&", "1.２.3.4", "1.2.3.0/24", "2001:db8::1" })
                f.Edit().ApplyDns(new[] { value });
            f.Edit().ApplyDns(new[] { "8.8.8.8", "8.8.8.8" });
            f.Edit().ApplyDns(new[] { "1.1.1.1", "8.8.8.8", "9.9.9.9" });
            Check(f.Calls.Count == 0, "invalid, duplicate or extra DNS input never reaches Windows");
            f.Edit().ApplyDns(new[] { "192.0.2.1" });
            Check(f.Calls.SequenceEqual(new[] { "set", "flush" }) && f.Reader.Data.AutoDns == false,
                "automatic to manual with identical IPv4 still flushes");
            f.Calls.Clear();
            f.Edit().ApplyDns(new[] { "127.0.0.1", "10.0.0.1" });
            Check(f.Calls.SequenceEqual(new[] { "set", "add", "flush" }), "explicit local DNS addresses supported");
            f.Calls.Clear();
            f.Edit().ApplyDns(new string[0]);
            f.Edit().ApplyDns(new string[0]);
            Check(f.Reader.Data.AutoDns == true && f.Calls.SequenceEqual(new[] { "set", "flush" }),
                "return to automatic DNS with same addresses clears cache exactly once");
        }
    }
}

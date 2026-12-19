using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using Microsoft.Win32;

namespace SisyaTools
{
    internal class NetworkReader
    {
        private const string Standard = @"root\StandardCimv2";

        internal static void Query(string scope, string query, Action<ManagementBaseObject> read)
        {
            var options = new EnumerationOptions {
                Rewindable = false, ReturnImmediately = true, Timeout = TimeSpan.FromSeconds(4)
            };
            using (var search = new ManagementObjectSearcher(scope, query, options))
            using (var rows = search.Get())
                foreach (ManagementBaseObject row in rows)
                    using (row) read(row);
        }

        internal static uint AdminState(ManagementBaseObject row)
        {
            return Convert.ToUInt32(row["InterfaceAdminStatus"]);
        }

        internal virtual List<NetworkAdapter> Adapters()
        {
            var list = new List<NetworkAdapter>();
            const string query = "SELECT Name, InterfaceDescription, InterfaceGuid, PnPDeviceID, InterfaceType, " +
                "HardwareInterface, Virtual, Hidden, InterfaceAdminStatus, MediaConnectState, " +
                "InterfaceIndex, ReceiveLinkSpeed FROM MSFT_NetAdapter";
            Query(Standard, query, row => {
                Guid id;
                Guid.TryParse(row["InterfaceGuid"] as string, out id);
                list.Add(new NetworkAdapter {
                    Id = id, Device = row["PnPDeviceID"] as string, Name = row["Name"] as string,
                    Description = row["InterfaceDescription"] as string,
                    LinkSpeed = Convert.ToUInt64(row["ReceiveLinkSpeed"]), Index = Convert.ToUInt32(row["InterfaceIndex"]),
                    Physical = true.Equals(row["HardwareInterface"]) && false.Equals(row["Virtual"]) &&
                        false.Equals(row["Hidden"]),
                    Type = (NetworkInterfaceType)Convert.ToInt32(row["InterfaceType"]),
                    Admin = AdminState(row),
                    Media = Convert.ToUInt32(row["MediaConnectState"])
                });
            });
            NetworkAdapter.MarkSharedDescriptions(list);
            return list;
        }

        internal static void ReadPart(NetworkSettings data, string label, Action read)
        {
            try { read(); }
            catch (Exception ex)
            {
                var native = ex as Win32Exception;
                data.Errors.Add(label + " - ошибка чтения, код " +
                    (native == null ? "0x" + ex.HResult.ToString("X8") : native.NativeErrorCode.ToString()));
            }
        }

        private static void ReadIP(NetworkAdapter adapter, NetworkSettings data)
        {
            Query(@"root\cimv2", "SELECT SettingID, DHCPEnabled, DHCPServer, IPAddress, IPSubnet, DefaultIPGateway, " +
                "DHCPLeaseObtained, DHCPLeaseExpires, DNSServerSearchOrder, MACAddress FROM Win32_NetworkAdapterConfiguration WHERE SettingID='" +
                adapter.Id.ToString("B") + "'", row => {
                    data.Dhcp = row["DHCPEnabled"] as bool?;
                    data.DhcpServer = row["DHCPServer"] as string;
                    data.LeaseStart = row["DHCPLeaseObtained"] as string;
                    data.LeaseEnd = row["DHCPLeaseExpires"] as string;
                    data.Mac = (row["MACAddress"] as string ?? "").Replace(':', '-');
                    data.ReadAddresses(row["IPAddress"] as string[], row["IPSubnet"] as string[]);
                    data.Addresses6 = IPv6Values(row["IPAddress"] as string[]);
                    data.Gateways = NetworkSettings.V4(row["DefaultIPGateway"] as string[]);
                    data.Dns = NetworkSettings.V4(row["DNSServerSearchOrder"] as string[]);
                    data.Dns6 = IPv6Values(row["DNSServerSearchOrder"] as string[]);
                });
        }

        private static string[] IPv6Values(string[] values)
        {
            return (values ?? new string[0]).Where(s => s != null && s.Contains(":")).ToArray();
        }

        private static void ReadDns(NetworkAdapter adapter, NetworkSettings data)
        {
            const string root = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\";
            using (var key = Registry.LocalMachine.OpenSubKey(root + adapter.Id.ToString("B")))
            {
                if (key == null) return;
                string manual = key.GetValue("NameServer", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                if (manual != null) data.SetDnsMode(manual);
            }
        }

        internal static bool? UniqueBinding(IList<bool?> states)
        {
            return states.Count == 1 ? states[0] : null;
        }

        private static void ReadBinding(NetworkAdapter adapter, NetworkSettings data)
        {
            if (String.IsNullOrWhiteSpace(adapter.Description) || adapter.SharedDescription) return;
            var states = new List<bool?>();
            Query(Standard, "SELECT InterfaceDescription, Enabled FROM MSFT_NetAdapterBindingSettingData " +
                "WHERE ComponentID='ms_tcpip6'", row => {
                    if (String.Equals(row["InterfaceDescription"] as string, adapter.Description, StringComparison.OrdinalIgnoreCase))
                        states.Add(row["Enabled"] as bool?);
                });
            data.IPv6 = UniqueBinding(states);
        }

        internal virtual NetworkSettings Settings(NetworkAdapter adapter)
        {
            var data = new NetworkSettings();
            ReadPart(data, "IPv4", () => ReadIP(adapter, data));
            ReadPart(data, "Режим DNS", () => ReadDns(adapter, data));
            ReadPart(data, "IPv6", () => ReadBinding(adapter, data));
            if (adapter.Wireless && adapter.Online)
                ReadPart(data, "Wi-Fi", () => data.Wireless = WirelessInfo.Read(adapter.Id, out data.Signal));
            return data;
        }

        internal virtual bool RoutesMatch(NetworkAdapter adapter, NetworkSettings settings)
        {
            const int netMgmt = 3, dhcp = 19;
            int count = 0;
            bool known = true;
            Query(Standard, "SELECT NextHop, Protocol FROM MSFT_NetRoute WHERE DestinationPrefix='0.0.0.0/0' " +
                "AND InterfaceIndex=" + adapter.Index, row => {
                    if (count >= settings.Gateways.Length || settings.Gateways[count] != (row["NextHop"] as string) ||
                        Convert.ToInt32(row["Protocol"]) != (settings.Dhcp == true ? dhcp : netMgmt)) known = false;
                    ++count;
                });
            return known && count == settings.Gateways.Length;
        }

        internal virtual void Wait() { System.Threading.Thread.Sleep(500); }

        internal virtual string ProxySummary()
        {
            try
            {
                string sid = ProxyUser.Owner();
                return sid == null ? NetworkSettings.Unknown : ProxyBridge.Exchange(sid).Summary;
            }
            catch (Exception ex) { return NetworkSettings.Unknown + " (0x" + ex.HResult.ToString("X8") + ")"; }
        }

        internal virtual void Connections()
        {
            string path = System.IO.Path.Combine(Environment.SystemDirectory, "control.exe");
            using (Process.Start(new ProcessStartInfo(path, "ncpa.cpl") {
                UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory })) { }
        }
    }
}

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace SisyaTools
{
    internal class NetworkCommands
    {
        internal static string Flush(Action flush)
        {
            try { flush(); ErrorLog.Note("Кеш DNS очищен"); return "Кеш DNS Windows очищен."; }
            catch (Exception ex)
            {
                ErrorLog.NetworkIssue("Очистка кеша DNS", ex);
                return "Кеш DNS очистить не удалось. " + Failure(ex) + " Повторите очистку клавишей 7.";
            }
        }

        internal static string ChangeFailure(string step, Exception error)
        {
            ErrorLog.NetworkIssue(step, error);
            return Failure(error);
        }

        internal static string Failure(Exception error)
        {
            var native = error as Win32Exception;
            string code = native == null ? "0x" + error.HResult.ToString("X8") : native.NativeErrorCode.ToString();
            return NetworkAdapter.Clean(error.Message) + " (код " + code + ").";
        }

        internal virtual void ClearCache() { Execute("ipconfig.exe", "/flushdns"); }

        internal virtual void ResetWinsock() { Execute("netsh.exe", "winsock reset"); }

        internal virtual void ResetTcpIp(Action<string> output)
        {
            Execute("netsh.exe", "int ip reset", output);
        }

        internal virtual void Reboot() { Execute("shutdown.exe", "/r /t 0"); }

        internal virtual string ResetWindowsNetwork()
        {
            string page = Menu.ResetPage(Environment.OSVersion.Version.Build);
            using (Process.Start(new ProcessStartInfo(page) { UseShellExecute = true })) { }
            return new WindowsNetworkReset().Execute();
        }

        internal virtual void WriteDns(uint index, string ip, bool append)
        {
            string action = append ? "add" : "set";
            string args = ip == null ? "source=dhcp" :
                (append ? "address=" + ip + " index=2" : "source=static address=" + ip) + " validate=no";
            Execute("netsh.exe", "interface ipv4 " + action + " dnsservers name=" + index + " " + args);
        }

        private static uint Invoke(string query, Func<ManagementObject, bool> matches, string method,
            string scope = @"root\StandardCimv2", Func<ManagementObject, bool> expectedState = null)
        {
            var timeout = TimeSpan.FromSeconds(15);
            var options = new System.Management.EnumerationOptions { Timeout = timeout, Rewindable = false };
            using (var search = new ManagementObjectSearcher(scope, query, options))
            using (var rows = search.Get())
            {
                ManagementPath path = null;
                foreach (ManagementObject row in rows)
                using (row)
                {
                    if (!matches(row)) continue;
                    if (path != null) throw new InvalidOperationException("Неоднозначная цель. Обновите по F5.");
                    path = new ManagementPath(row.Path.Path);
                }
                if (path == null) throw new InvalidOperationException("Цель больше не найдена. Обновите по F5.");
                using (var target = new ManagementObject(path))
                {
                    target.Get();
                    if (!matches(target) || expectedState != null && !expectedState(target))
                        throw new InvalidOperationException("Параметры изменились. Обновите по F5.");
                    using (var result = target.InvokeMethod(method, null, new InvokeMethodOptions { Timeout = timeout }))
                    {
                        if (result == null || result["ReturnValue"] == null)
                            throw new InvalidOperationException("Windows не вернула результат " + method);
                        uint code = Convert.ToUInt32(result["ReturnValue"]);
                        if (code == 0 || (code == 1 && scope == @"root\cimv2")) return code;
                        throw new Win32Exception(unchecked((int)code), "Ошибка Windows при " + method);
                    }
                }
            }
        }

        internal virtual void Power(NetworkAdapter target, bool enable)
        {
            Invoke("SELECT * FROM MSFT_NetAdapter WHERE InterfaceGuid='" + target.Id.ToString("B") + "'",
                row => String.Equals(row["PnPDeviceID"] as string, target.Device, StringComparison.OrdinalIgnoreCase) &&
                    NetworkReader.AdminState(row) == target.Admin, enable ? "Enable" : "Disable");
        }

        internal virtual void BindIPv6(NetworkAdapter target, bool enable)
        {
            // Count all matching bindings before checking the state of the sole target.
            Invoke("SELECT * FROM MSFT_NetAdapterBindingSettingData WHERE ComponentID='ms_tcpip6'",
                row => String.Equals(row["InterfaceDescription"] as string, target.Description, StringComparison.OrdinalIgnoreCase) &&
                    String.Equals(row["ComponentID"] as string, "ms_tcpip6", StringComparison.OrdinalIgnoreCase),
                enable ? "Enable" : "Disable", expectedState: row => (row["Enabled"] as bool?) == !enable);
        }

        // Both Win32_NetworkAdapterConfiguration methods return 1 for success pending a reboot.
        internal virtual bool RequestLeaseChange(NetworkAdapter target, bool renew)
        {
            string id = target.Id.ToString("B");
            return Invoke("SELECT * FROM Win32_NetworkAdapterConfiguration WHERE SettingID='" + id + "'",
                row => String.Equals(row["SettingID"] as string, id, StringComparison.OrdinalIgnoreCase) &&
                    Convert.ToUInt32(row["InterfaceIndex"]) == target.Index && true.Equals(row["DHCPEnabled"]),
                renew ? "RenewDHCPLease" : "ReleaseDHCPLease", @"root\cimv2") == 1;
        }

        internal virtual void EnableDhcp(uint index)
        {
            Execute("netsh.exe", "interface ipv4 set address name=" + index + " source=dhcp");
        }

        internal virtual void WriteIp(uint index, IPDraft draft)
        {
            Execute("netsh.exe", "interface ipv4 set address name=" + index + " source=static address=" + draft.Address +
                " mask=" + draft.Mask + " gateway=" + (draft.Gateway == "" ? "none" : draft.Gateway));
        }

        [DllImport("kernel32.dll")]
        private static extern uint GetOEMCP();

        protected static void Execute(string file, string arguments, Action<string> output = null)
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, file), arguments) {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory
            };
            if (output != null)
            {
                start.RedirectStandardOutput = start.RedirectStandardError = true;
                start.StandardOutputEncoding = start.StandardErrorEncoding = Encoding.GetEncoding((int)GetOEMCP());
            }
            using (var process = Process.Start(start))
            {
                if (process == null) throw new InvalidOperationException("Не удалось запустить " + file);
                var stdout = output == null ? null : process.StandardOutput.ReadToEndAsync();
                var stderr = output == null ? null : process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(30000))
                {
                    if (!process.HasExited) process.Kill();
                    throw new TimeoutException("Время ожидания " + file + " истекло. Проверьте результат в Windows.");
                }
                if (output != null)
                {
                    if (!Task.WaitAll(new Task[] { stdout, stderr }, 2000))
                        throw new TimeoutException("Не удалось дочитать ответ " + file);
                    output(stdout.Result + "\n" + stderr.Result);
                }
                if (process.ExitCode != 0) throw new Win32Exception(process.ExitCode, file + " завершился с ошибкой");
            }
        }
    }
}

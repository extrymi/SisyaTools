using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace SisyaTools
{
    internal static class NetworkProbes
    {
        [DllImport("iphlpapi.dll", ExactSpelling = true)]
        private static extern uint GetBestInterfaceEx(byte[] address, out uint index);

        private static uint Route(IPAddress ip)
        {
            if (ip == null) return 0;
            var socketAddress = new IPEndPoint(ip, 0).Serialize();
            var bytes = new byte[socketAddress.Size];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = socketAddress[i];
            uint index;
            return GetBestInterfaceEx(bytes, out index) == 0 ? index : 0;
        }

        internal static ProbeResult Execute(ProbeKind kind, string target)
        {
            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                switch (kind)
                {
                    case ProbeKind.External:
                    case ProbeKind.ExternalGeo:
                        return External(kind == ProbeKind.ExternalGeo);
                    case ProbeKind.Dns:
                        var addresses = Dns.GetHostAddresses(target);
                        return addresses.Length == 0 ? new ProbeResult(ProbeStatus.Error, "Нет записей.") :
                            new ProbeResult(ProbeStatus.Ok, String.Join(", ", addresses.Select(a => a.ToString())));
                    case ProbeKind.Ping:
                        return Echo(IPAddress.Parse(target), 1);
                    case ProbeKind.Series:
                        IPAddress address;
                        if (!IPAddress.TryParse(target, out address))
                        {
                            Uri site = new Uri("https://" + target + "/robots.txt");
                            if (Proxy(site) != null)
                                return new ProbeResult(ProbeStatus.NotApplicable, "Выбран прокси. Прямой ICMP не отправлялся.");
                            address = Dns.GetHostAddresses(target).First();
                        }
                        return Echo(address, 4);
                    case ProbeKind.Resolver:
                        var server = IPAddress.Parse(target);
                        return ResolverProbe.Query(server, Route(server));
                    case ProbeKind.Portal:
                        return Web(new Uri("http://www.msftconnecttest.com/connecttest.txt"), true, false);
                    case ProbeKind.Services:
                        return Services(target);
                    case ProbeKind.DhcpHistory:
                        return DhcpHistory.Read(target);
                    case ProbeKind.Duplicate:
                        return AddressState(UInt32.Parse(target));
                    case ProbeKind.TimedWeb:
                    case ProbeKind.Web:
                        Uri uri;
                        if (!SiteAddress.Parse(target, out uri))
                            return new ProbeResult(ProbeStatus.Skipped, "Недопустимая ссылка.");
                        return Web(uri, false, kind == ProbeKind.TimedWeb);
                    default: return new ProbeResult(ProbeStatus.Skipped, "Неизвестный вид проверки.");
                }
            }
            catch (Exception ex) { return Error(ex); }
        }

        private static ProbeResult Error(Exception ex)
        {
            var socket = ex as SocketException;
            var web = ex as WebException;
            string reason = socket != null ? "DNS/сокет " + socket.SocketErrorCode :
                web != null ? web.Status.ToString() : ex.GetType().Name;
            return new ProbeResult(ProbeStatus.Error, reason + " (0x" + ex.HResult.ToString("X8") + ")");
        }

        private static ProbeResult Echo(IPAddress ip, int count)
        {
            int replies = 0;
            long total = 0;
            using (var ping = new Ping())
                for (int i = 0; i < count; i++)
                {
                    var reply = ping.Send(ip, 850);
                    if (reply.Status != IPStatus.Success) continue;
                    ++replies;
                    total += reply.RoundtripTime;
                }
            return new ProbeResult(replies == count ? ProbeStatus.Ok : ProbeStatus.Warning,
                ip + " / ответов " + replies + "/" + count + ", потери " + (count - replies) * 100 / count + "%" +
                (replies == 0 ? "" : ", среднее " + total / replies + " мс"), 0, Route(ip));
        }

        private static Uri Proxy(Uri uri)
        {
            var proxy = WebRequest.GetSystemWebProxy();
            Uri next = proxy.GetProxy(uri);
            return next == null || next == uri ? null : next;
        }

        private static HttpWebRequest Request(Uri uri, string method, Uri next)
        {
            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.Proxy = next == null ? null : new WebProxy(next);
            request.Method = method;
            request.AllowAutoRedirect = false;
            request.UseDefaultCredentials = false;
            request.KeepAlive = false;
            request.Timeout = 4000;
            request.ReadWriteTimeout = 3000;
            request.MaximumResponseHeadersLength = 32;
            request.UserAgent = "SisyaTools (manual connectivity check)";
            return request;
        }

        internal static ProbeResult HttpResult(int code, string path, uint route)
        {
            string info = "HTTP " + code + " / " + path;
            if (code == 407) info += " / нужна авторизация на прокси";
            else if (code >= 300 && code < 400) info += " / переадресация, переход не выполнен";
            else if (code == 403) info += " / отказ в доступе";
            else if (code == 405) info += " / метод HEAD не разрешён";
            return new ProbeResult(code >= 200 && code < 300 ? ProbeStatus.Ok : ProbeStatus.Warning, info, code, route);
        }

        internal const int DhcpStopped = 1;

        private static ProbeResult Services(string targets)
        {
            var names = new List<string> { "Dnscache" };
            if (targets.Contains("D")) names.Add("Dhcp");
            if (targets.Contains("W")) names.Add("WlanSvc");
            var states = new List<string>();
            bool running = true;
            bool stopped = false;
            NetworkReader.Query(@"root\cimv2", "SELECT Name,State FROM Win32_Service WHERE " +
                String.Join(" OR ", names.Select(n => "Name='" + n + "'")), row => {
                    states.Add(row["Name"] + " - " + row["State"]);
                    running &= (string)row["State"] == "Running";
                    stopped |= (string)row["Name"] == "Dhcp" && (string)row["State"] == "Stopped";
                });
            if (states.Count != names.Count) { running = false; states.Add("Не все службы найдены."); }
            return new ProbeResult(running ? ProbeStatus.Ok : ProbeStatus.Warning, String.Join(", ", states),
                stopped ? DhcpStopped : 0);
        }

        private static ProbeResult AddressState(uint index)
        {
            var duplicates = new List<string>();
            int seen = 0;
            NetworkReader.Query(@"root\StandardCimv2", "SELECT IPAddress,AddressState FROM MSFT_NetIPAddress WHERE InterfaceIndex=" +
                index, row => {
                    ++seen;
                    if (Convert.ToUInt16(row["AddressState"]) == 2) duplicates.Add((string)row["IPAddress"]);
                });
            if (seen == 0) return new ProbeResult(ProbeStatus.NotApplicable, "Нет адресов.");
            return duplicates.Count == 0 ? new ProbeResult(ProbeStatus.Ok, "Windows не сообщает о дубликате.") :
                new ProbeResult(ProbeStatus.Error, "Windows сообщает о дубликате IP - " + String.Join(", ", duplicates));
        }

        internal static ProbeResult Portal(int code, string content, string path, uint route)
        {
            if (code == 200 && content == "Microsoft Connect Test") return HttpResult(code, path, route);
            if (code < 200 || code >= 400) return HttpResult(code, path, route);
            return new ProbeResult(ProbeStatus.Warning, "HTTP " + code + " / " + path +
                " / неожиданный ответ, возможна страница входа.", code, route);
        }

        private static string SmallBody(HttpWebResponse response, int limit)
        {
            if (response.ContentLength > limit) return null;
            using (var stream = response.GetResponseStream())
            {
                var bytes = new byte[limit + 1];
                int count = 0, read;
                while (count <= limit && (read = stream.Read(bytes, count, bytes.Length - count)) != 0) count += read;
                return count > limit ? null : new UTF8Encoding(false, true).GetString(bytes, 0, count);
            }
        }

        private static ProbeResult External(bool geo)
        {
            var uri = new Uri(geo ? "https://ifconfig.co/json" : "https://api64.ipify.org/");
            var request = Request(uri, "GET", Proxy(uri));
            request.Accept = geo ? "application/json" : "text/plain";
            try
            {
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    if (response.StatusCode != HttpStatusCode.OK)
                        return new ProbeResult(ProbeStatus.Error, uri.Host + " / HTTP " + (int)response.StatusCode);
                    string answer = ExternalAddress.Parse(SmallBody(response, ExternalAddress.Limit), geo);
                    return answer == null ? new ProbeResult(ProbeStatus.Error, uri.Host + " / неверный ответ") :
                        new ProbeResult(ProbeStatus.Ok, answer);
                }
            }
            catch (WebException ex)
            {
                using (var response = ex.Response as HttpWebResponse)
                    return new ProbeResult(ProbeStatus.Error, uri.Host + " / " +
                        (response == null ? Error(ex).Info : "HTTP " + (int)response.StatusCode));
            }
        }

        private static ProbeResult Web(Uri uri, bool portal, bool timed)
        {
            Uri next;
            try { next = Proxy(uri); }
            catch (Exception ex) { return new ProbeResult(ProbeStatus.Error, "Выбор прокси/PAC / " + Error(ex).Info); }
            if (timed && next == null) return TimedDirect(uri);
            string path = next == null ? "напрямую" : "прокси " + next.Host + ":" + next.Port;
            if (timed) path += " / отдельные замеры TCP/TLS через прокси недоступны";
            var request = Request(uri, portal ? "GET" : "HEAD", next);
            IPAddress remote = null;
            request.ServicePoint.BindIPEndPointDelegate = (service, endpoint, retry) => { remote = endpoint.Address; return null; };
            HttpWebResponse response;
            var watch = Stopwatch.StartNew();
            try { response = (HttpWebResponse)request.GetResponse(); }
            catch (WebException ex)
            {
                response = ex.Response as HttpWebResponse;
                if (response == null)
                    return new ProbeResult(ProbeStatus.Error, path + " / " + Error(ex).Info, 0, Route(remote));
            }
            using (response)
            {
                path += " / запрос " + watch.ElapsedMilliseconds + " мс" + (remote == null ? "" : " / " + remote);
                int code = (int)response.StatusCode;
                return portal ? Portal(code, code == 200 ? SmallBody(response, 64) : null, path, Route(remote)) :
                    HttpResult(code, path, Route(remote));
            }
        }

        private static TcpClient Connect(IPAddress[] addresses, int port)
        {
            foreach (var address in addresses)
            {
                TcpClient client = null;
                try
                {
                    client = new TcpClient(address.AddressFamily);
                    client.Connect(address, port);
                    return client;
                }
                catch (SocketException)
                {
                    if (client != null) client.Close();
                    if (address == addresses.Last()) throw;
                }
                catch { if (client != null) client.Close(); throw; }
            }
            throw new SocketException((int)SocketError.HostNotFound);
        }

        private static ProbeResult TimedDirect(Uri uri)
        {
            string stage = "DNS", facts = "напрямую";
            uint route = 0;
            var watch = Stopwatch.StartNew();
            try
            {
                var addresses = Dns.GetHostAddresses(uri.IdnHost);
                facts += " / DNS " + watch.ElapsedMilliseconds + " мс";
                stage = "TCP";
                watch.Restart();
                using (var client = Connect(addresses, uri.Port))
                {
                    var ip = ((IPEndPoint)client.Client.RemoteEndPoint).Address;
                    facts += " / TCP " + watch.ElapsedMilliseconds + " мс / " + ip;
                    route = Route(ip);
                    using (var stream = client.GetStream())
                    {
                        stage = "HTTP";
                        if (uri.Scheme == "http") return Head(stream, uri, facts, route);
                        stage = "TLS";
                        using (var tls = new SslStream(stream, false, (sender, cert, chain, errors) => {
                            if (errors != SslPolicyErrors.None) facts += " / " + errors;
                            if (chain != null && chain.ChainStatus.Any(s => (s.Status & X509ChainStatusFlags.NotTimeValid) != 0))
                                facts += " / проверьте часы ПК и срок сертификата";
                            return errors == SslPolicyErrors.None;
                        }))
                        {
                            watch.Restart();
                            tls.AuthenticateAsClient(uri.IdnHost, null, SslProtocols.Tls12, true);
                            facts += " / TLS " + watch.ElapsedMilliseconds + " мс";
                            stage = "HTTP";
                            return Head(tls, uri, facts, route);
                        }
                    }
                }
            }
            catch (Exception ex) { return new ProbeResult(ProbeStatus.Error, facts + " / " + stage + " - " + Error(ex).Info, 0, route); }
        }

        private static ProbeResult Head(Stream stream, Uri uri, string facts, uint route)
        {
            string host = uri.HostNameType == UriHostNameType.IPv6 ? "[" + uri.IdnHost + "]" : uri.IdnHost;
            if (!uri.IsDefaultPort) host += ":" + uri.Port;
            var request = Encoding.ASCII.GetBytes("HEAD " + uri.GetComponents(UriComponents.PathAndQuery, UriFormat.UriEscaped) +
                " HTTP/1.1\r\nHost: " + host + "\r\nUser-Agent: SisyaTools (manual connectivity check)\r\nConnection: close\r\n\r\n");
            var watch = Stopwatch.StartNew();
            stream.Write(request, 0, request.Length);
            var status = new byte[13];
            int count = 0, read;
            while (count < status.Length && (read = stream.Read(status, count, status.Length - count)) > 0) count += read;
            int code;
            string line = Encoding.ASCII.GetString(status);
            if (count < status.Length || !line.StartsWith("HTTP/1.", StringComparison.Ordinal) || line[8] != ' ' ||
                !Int32.TryParse(line.Substring(9, 3), out code) || code < 100 || code > 599)
                throw new InvalidDataException("Нет корректного статуса HTTP.");
            return HttpResult(code, facts + " / HTTP " + watch.ElapsedMilliseconds + " мс", route);
        }
    }
}

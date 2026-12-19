using System;
using System.Collections.Generic;
using System.Linq;

namespace SisyaTools
{
    internal enum ProbeStatus { Ok, Warning, Error, Skipped, NotApplicable }
    internal enum ProbeKind { Web, Dns, Ping, TimedWeb, Series, Resolver, Services, Duplicate, Portal, External, ExternalGeo, DhcpHistory }

    internal sealed class ProbeResult
    {
        internal readonly ProbeStatus Status;
        internal readonly string Info;
        internal readonly int Code;
        internal readonly uint Interface;

        internal ProbeResult(ProbeStatus status, string info, int code = 0, uint index = 0)
        {
            Status = status;
            Info = NetworkAdapter.Clean(info);
            Code = code;
            Interface = index;
        }
    }

    internal sealed class Probe
    {
        internal readonly ProbeKind Kind;
        internal readonly string Target, Label;
        internal ProbeResult Answer;
        internal long Elapsed;

        internal Probe(ProbeKind kind, string target, string label)
        {
            Kind = kind;
            Target = target;
            Label = label;
        }
    }

    internal sealed class NetworkReport
    {
        private static readonly string[] Status = { "ОК", "Предупреждение", "Ошибка", "Не проверено", "Неприменимо" };
        private static readonly string[] Domestic = { "yandex.ru", "vk.com" };
        private static readonly string[] Foreign = { "www.google.com", "www.microsoft.com", "www.cloudflare.com" };
        private readonly NetworkAdapter adapter;
        private readonly NetworkSettings data;
        private readonly string proxy;
        private readonly List<Probe> probes = new List<Probe>();
        private readonly List<string> local = new List<string>();
        private bool expanded;
        private Probe site, siteDns;
        private Probe services, history;
        private readonly List<HostEntry> matches = new List<HostEntry>();
        internal int HostLine { get { return matches.Count == 0 ? 0 : matches[0].Number; } }

        internal NetworkReport(NetworkAdapter adapter, NetworkSettings data, string proxy)
        {
            this.adapter = adapter;
            this.data = data;
            this.proxy = proxy;
        }

        internal List<Probe> Quick() { return Plan(false); }
        internal List<Probe> Extended() { return Plan(true); }

        internal List<Probe> Site(Uri target)
        {
            Quick();
            siteDns = new Probe(ProbeKind.Dns, target.IdnHost, "DNS Windows / " + target.IdnHost);
            site = new Probe(ProbeKind.TimedWeb, target.AbsoluteUri, "Сайт / " + target.Authority);
            probes.InsertRange(0, new[] { siteDns, site });
            return probes;
        }

        private List<Probe> Plan(bool full)
        {
            probes.Clear();
            local.Clear();
            matches.Clear();
            site = siteDns = null;
            services = history = null;
            expanded = full;
            if (full || MissingDhcp)
            {
                services = new Probe(ProbeKind.Services, (data != null && data.Dhcp == true ? "D" : "") +
                    (adapter != null && adapter.Wireless ? "W" : ""), "Службы Windows");
                probes.Add(services);
            }
            if (full && adapter != null && adapter.Id != Guid.Empty)
            {
                history = new Probe(ProbeKind.DhcpHistory, adapter.Id.ToString("D"),
                    "Журналы DHCP за " + DhcpHistory.Minutes + " мин");
                probes.Add(history);
            }
            if (adapter != null && adapter.Online && data != null && data.Gateways != null)
                foreach (string gateway in data.Gateways)
                    probes.Add(new Probe(full ? ProbeKind.Series : ProbeKind.Ping, gateway, "Шлюз " + gateway));
            var main = new[] { Domestic[0], Foreign[0] };
            foreach (string host in main) probes.Add(new Probe(ProbeKind.Dns, host, "DNS Windows / " + host));
            foreach (string host in Domestic.Concat(Foreign))
            {
                var kind = full && main.Contains(host) ? ProbeKind.TimedWeb : ProbeKind.Web;
                probes.Add(new Probe(kind, "https://" + host + "/robots.txt", host));
            }
            if (!full) return probes;
            foreach (string host in main) probes.Add(new Probe(ProbeKind.Series, host, "ICMP / " + host));
            if (data != null && adapter != null)
            {
                foreach (string server in (data.Dns ?? new string[0]).Concat(data.Dns6 ?? new string[0]).Distinct())
                    probes.Add(new Probe(ProbeKind.Resolver, server, "DNS " + server + " / " + ResolverProbe.Name));
                if (adapter.Index != 0) probes.Add(new Probe(ProbeKind.Duplicate, adapter.Index.ToString(), "Конфликт IP"));
            }
            probes.Add(new Probe(ProbeKind.Portal, "", "Проверка страницы входа Microsoft"));
            return probes;
        }

        internal void Hosts(List<HostEntry> entries)
        {
            if (entries == null) { local.Add("Не проверено / hosts недоступен."); return; }
            local.Add("hosts / активных записей " + entries.Count(r => r.Valid && !r.Disabled) +
                ", строк с замечаниями " + entries.Count(r => !r.Disabled && r.Issue != ""));
            foreach (var row in entries.Where(r => !r.Disabled && r.Valid))
                foreach (string name in row.Names.Select(HostEntry.Normalize))
                {
                    if (siteDns != null && name == HostEntry.Normalize(siteDns.Target) && !matches.Contains(row))
                        matches.Add(row);
                    if (Domestic.Contains(name) || Foreign.Contains(name) || name == "www.msftconnecttest.com")
                        local.Add("hosts / строка " + row.Number + " / " + name + " -> " + row.Ip);
                }
            if (site != null && matches.Count == 0) local.Add("Активных записей hosts для сайта нет.");
        }

        internal void Connections(IEnumerable<NetworkAdapter> adapters)
        {
            foreach (var a in adapters.Where(a => a.Online && (adapter == null || adapter.Id != a.Id)))
                local.Add("Другое подключение " + a.Index + " / " + a.Label);
        }

        private static bool IsWeb(Probe p) { return p.Kind == ProbeKind.Web || p.Kind == ProbeKind.TimedWeb; }

        private bool Different(Probe p)
        {
            return adapter != null && adapter.Index != 0 && p.Answer != null &&
                p.Answer.Interface != 0 && p.Answer.Interface != adapter.Index;
        }

        private string Group(string title, string[] group)
        {
            var results = probes.Where(p => IsWeb(p) && group.Contains(p.Label) && p.Answer != null).ToList();
            int tried = results.Count(p => p.Answer.Status != ProbeStatus.Skipped);
            return title + " - ответ HTTPS " + results.Count(p => Responded(p.Answer)) + " из " + tried +
                ", пропущено " + (group.Length - tried);
        }

        private static bool Responded(ProbeResult result) { return result.Code > 0 && result.Code != 407; }

        private bool MissingDhcp
        {
            get
            {
                return adapter != null && adapter.Online && data != null && data.Addresses != null &&
                    data.Dhcp == true && !NetworkEdit.HasAddress(data);
            }
        }

        private bool ClientStopped
        {
            get { return services != null && services.Answer != null && services.Answer.Code == NetworkProbes.DhcpStopped; }
        }

        private IEnumerable<string> DhcpSummary()
        {
            string auto = data.Addresses.FirstOrDefault(ip => ip.StartsWith("169.254.", StringComparison.Ordinal));
            yield return auto == null ? "DHCP включён, рабочего IPv4 пока нет." :
                "Только локальный IPv4 " + auto + " (APIPA). Адрес от DHCP не получен.";
            if (ClientStopped)
            {
                yield return "Служба DHCP-клиент остановлена. Проверьте её на этом ПК.";
                yield break;
            }
            if (services != null && services.Answer != null && services.Answer.Status == ProbeStatus.Ok)
                yield return "Служба DHCP-клиент запущена.";
            if (!expanded)
            {
                yield return "Расширенная диагностика проверит журнал DHCP Windows.";
                yield break;
            }
            var last = DhcpHistory.Latest(history);
            if (last != DhcpHistory.Finding.None)
                yield return "Журнал Windows / " + DhcpHistory.Explain(last) + " См. F3.";
            else if (history == null || history.Answer == null || history.Answer.Status != ProbeStatus.Ok)
                yield return "Историю DHCP проверить не удалось. См. F3.";
            else yield return "Свежих записей о причине сбоя нет. См. F3.";
            switch (last)
            {
                case DhcpHistory.Finding.Denied:
                    yield return "Проверьте аренду этого MAC и соответствие адреса подсети.";
                    break;
                case DhcpHistory.Finding.Conflict:
                    yield return "Проверьте, не назначен ли вручную адрес из пула DHCP.";
                    break;
                case DhcpHistory.Finding.AutoFailed:
                    yield return "Проверьте код ошибки Windows по F3.";
                    break;
                default:
                    yield return "Проверьте на DHCP-сервере запросы от MAC этой карты и свободные адреса.";
                    yield return "Если запросов нет, проверьте порт, VLAN и путь до сервера.";
                    break;
            }
        }

        internal IEnumerable<string> Summary()
        {
            if (site != null)
            {
                yield return site.Label + " / " + SiteAddress.Explain(site.Answer);
                if (matches.Count > 0) yield return "Проверьте hosts, строка " + HostLine + ".";
            }
            if (adapter == null) yield return "Нет выбранного адаптера. Проверьте F4.";
            else if (!adapter.Online) yield return adapter.Label + ". Проверьте подключение и состояние по F6.";
            else if (data == null || data.Addresses == null) yield return "Параметры IPv4 недоступны.";
            else if (MissingDhcp)
            {
                foreach (string line in DhcpSummary()) yield return line;
            }
            else if (!NetworkEdit.HasAddress(data)) yield return "Нет рабочего IPv4.";
            else if (data.Gateways != null && data.Gateways.Length == 0) yield return "Для выбранной карты нет шлюза IPv4.";
            if (adapter != null && adapter.Online && data != null && data.Dhcp == false &&
                DhcpHistory.Latest(history) != DhcpHistory.Finding.None)
                yield return "Сейчас IPv4 задан вручную. Ранее были ошибки DHCP на этой карте. История по F3.";
            var web = probes.Where(p => p != site && IsWeb(p) && p.Answer != null).Select(p => p.Answer).ToList();
            if (web.Count == 0) yield break;
            int replies = web.Count(Responded);
            if (site != null && replies > 0 && site.Answer != null && site.Answer.Status != ProbeStatus.Skipped &&
                (!Responded(site.Answer) || site.Answer.Code >= 400))
                yield return "Другие сайты отвечают. Проверьте доступ именно к выбранному сайту.";
            if (web.All(r => r.Status == ProbeStatus.Skipped)) yield return "Контрольные сайты не проверены.";
            else if (replies == 0) yield return "От проверенных контрольных сайтов нет ответов по HTTPS.";
            else if (web.Any(r => r.Status == ProbeStatus.Skipped) && web.All(r => r.Status == ProbeStatus.Ok || r.Status == ProbeStatus.Skipped))
                yield return "Проверенные сайты отвечают по HTTPS. Часть проверок пропущена.";
            else if (web.Any(r => r.Status != ProbeStatus.Ok)) yield return "HTTPS работает, часть проверок требует внимания. См. F3.";
            else yield return "Контрольные сайты отвечают по HTTPS.";
            yield return Group("Россия", Domestic);
            yield return Group("Зарубежные", Foreign);
            if (web.Any(r => r.Code == 407)) yield return "Прокси требует авторизации. Проверьте параметры LAN.";
            if (probes.Any(Different)) yield return "Есть маршрут через другой интерфейс. Возможен VPN. См. F3.";
            if (!MissingDhcp && probes.Any(p => p.Kind == ProbeKind.Dns && p.Answer != null && p.Answer.Status == ProbeStatus.Error))
                yield return "Есть ошибки разрешения имён Windows. Проверьте DNS и прокси.";
            if (replies > 0 && probes.Any(p => p.Kind == ProbeKind.Ping && p.Answer != null &&
                (p.Answer.Status == ProbeStatus.Error || p.Answer.Status == ProbeStatus.Warning)))
                yield return "Нет части ответов ICMP. При работающем HTTPS это не доказывает обрыв.";
            if (expanded) foreach (string line in ExtendedSummary()) yield return line;
        }

        private IEnumerable<string> ExtendedSummary()
        {
            var issues = probes.Where(p => p.Answer != null &&
                (p.Answer.Status == ProbeStatus.Error || p.Answer.Status == ProbeStatus.Warning)).ToList();
            if (issues.Any(p => p.Kind == ProbeKind.Duplicate && p.Answer.Info.Contains("дубликате IP")))
                yield return "Windows сообщает о конфликте IP. Проверьте адрес.";
            if ((!MissingDhcp || probes.Any(p => IsWeb(p) && p.Answer != null && Responded(p.Answer))) &&
                issues.Any(p => p.Kind == ProbeKind.Resolver)) yield return "Часть серверов DNS не вернула запись A. См. F3.";
            if (issues.Any(p => p.Kind == ProbeKind.Services) && !(MissingDhcp && ClientStopped))
                yield return "Проверьте состояние сетевых служб. См. F3.";
            if (issues.Any(p => p.Kind == ProbeKind.Portal && p.Answer.Info.Contains("страница входа")))
                yield return "Возможна авторизация в сети. Проверьте в браузере.";
            if (!MissingDhcp && issues.Any(p => p.Kind == ProbeKind.Series))
                yield return data != null && data.Signal < 40 && issues.Any(p => p.Kind == ProbeKind.Series &&
                    data.Gateways != null && data.Gateways.Contains(p.Target)) ?
                    "Слабый Wi-Fi и потери ICMP до шлюза. Проверьте связь рядом с точкой." :
                    "Есть потери или ошибки ICMP. Это не доказывает обрыв связи.";
            if (issues.Any(p => IsWeb(p) && p.Answer.Info.Contains("TLS -")))
                yield return "Ошибка TLS. Проверьте часы ПК и доверие сертификату.";
            if (local.Count(s => s.StartsWith("hosts / строка", StringComparison.Ordinal)) > 0)
                yield return "Есть записи hosts для контрольных сайтов. См. F3.";
        }

        private static string Lease(string value)
        {
            if (String.IsNullOrEmpty(value)) return NetworkSettings.Unknown;
            try { return System.Management.ManagementDateTimeConverter.ToDateTime(value).ToString("g"); }
            catch (ArgumentException) { return NetworkSettings.Unknown; }
        }

        internal IEnumerable<string> Details()
        {
            if (adapter != null && data != null)
                foreach (string line in data.Lines(adapter)) yield return line;
            yield return "Прокси сеанса - " + (proxy ?? NetworkSettings.Unknown);
            if (expanded && data != null)
            {
                var system = probes.Find(p => p.Kind == ProbeKind.Dns && p.Target == ResolverProbe.Name);
                if (system != null && system.Answer != null && system.Answer.Status == ProbeStatus.Ok)
                    foreach (var dns in probes.Where(p => p.Kind == ProbeKind.Resolver && p.Answer != null && p.Answer.Status == ProbeStatus.Ok))
                        if (!dns.Answer.Info.Split(',').Select(s => s.Trim()).Intersect(
                            system.Answer.Info.Split(',').Select(s => s.Trim())).Any())
                            yield return dns.Label + " / адреса отличаются от ответа Windows. Для CDN это возможно.";
                if (data.Dhcp == true)
                {
                    if (adapter == null || !adapter.Online || !NetworkEdit.HasAddress(data) ||
                        String.IsNullOrEmpty(data.DhcpServer) || data.DhcpServer == "255.255.255.255" || data.DhcpServer == "0.0.0.0")
                        yield return "Текущая аренда DHCP не подтверждена.";
                    else yield return "DHCP " + data.DhcpServer +
                        " / аренда с " + Lease(data.LeaseStart) + " по " + Lease(data.LeaseEnd);
                }
                if (history != null && history.Answer != null)
                {
                    yield return history.Label + " / " + Status[(int)history.Answer.Status];
                    foreach (string item in history.Answer.Info.Split(new[] { " | " }, StringSplitOptions.None))
                        yield return "  " + item;
                    if (MissingDhcp && DhcpHistory.Latest(history) == DhcpHistory.Finding.TimedOut)
                        yield return "Тайм-аут не показывает, дошёл ли запрос до сервера и отправил ли он ответ.";
                }
                if (data.Addresses6 != null && data.Addresses6.Length > 0)
                    yield return "IPv6 / " + String.Join(", ", data.Addresses6);
                if (!probes.Any(p => p.Kind == ProbeKind.Resolver)) yield return "Не проверено / нет списка DNS выбранной карты.";
            }
            foreach (string item in local) yield return item;
            foreach (var row in matches)
            {
                string comparison = "ответ DNS недоступен";
                if (siteDns.Answer != null && siteDns.Answer.Status == ProbeStatus.Ok)
                    comparison = siteDns.Answer.Info.Split(',').Select(s => s.Trim()).Contains(
                        System.Net.IPAddress.Parse(row.Ip).ToString()) ? "совпадает с ответом Windows" : "отличается от ответа Windows";
                yield return "hosts / строка " + row.Number + " / " + row.Ip + " / " + comparison;
            }
            yield return "Маршрут Windows рассчитан для адреса назначения на момент проверки.";
            foreach (var p in probes.Where(p => p.Answer != null && p != history))
            {
                var r = p.Answer;
                string path = r.Interface == 0 ? "интерфейс не определён" :
                    (Different(p) ? "другой интерфейс " : "интерфейс ") + r.Interface;
                yield return p.Label + " / " + Status[(int)r.Status] + " / " + p.Elapsed + " мс / " + path;
                yield return "  " + r.Info;
            }
        }
    }
}

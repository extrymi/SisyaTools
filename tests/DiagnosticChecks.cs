using System;
using System.Collections.Generic;
using System.Linq;

namespace SisyaTools
{
    internal static partial class Tests
    {
        private sealed class ModelProbe : IProbeWorker
        {
            public bool Done { get; set; }
            internal bool Closed;
            public ProbeResult Result() { return new ProbeResult(ProbeStatus.Ok, "HTTP 200", 200, 8); }
            public void Dispose() { Closed = true; }
        }

        private static void DiagnosticChecks()
        {
            foreach (var prefix in new[] { new byte[0], new byte[] { 0xef, 0xbb, 0xbf }, new byte[] { 0xff, 0xfe } })
            using (var stream = new System.IO.MemoryStream())
            {
                var input = new System.IO.BinaryWriter(stream);
                input.Write(prefix);
                input.Write((byte)ProbeKind.Dns);
                input.Write("localhost");
                stream.Position = 0;
                var reader = new System.IO.BinaryReader(stream);
                Check(ProbeWorker.ReadKind(reader) == ProbeKind.Dns && reader.ReadString() == "localhost",
                    "diagnostic pipe framing with optional console BOM");
            }
            var cable = Cable("Адаптер");
            cable.Index = 7;
            var data = Config(true, "192.0.2.1");
            data.Addresses = new[] { "169.254.2.1" };
            var report = new NetworkReport(cable, data, "Автоопределение");
            Check(report.Summary().Any(s => s.Contains("DHCP")), "APIPA with DHCP diagnosed locally");
            var jobs = report.Quick();
            Check(jobs.Count(p => p.Kind == ProbeKind.Web) == 5 && jobs.Any(p => p.Kind == ProbeKind.Ping),
                "quick plan covers both groups and gateway");
            int now = 0;
            var workers = new List<ModelProbe>();
            var runner = new ProbeRunner {
                Start = p => { var worker = new ModelProbe { Done = p.Kind != ProbeKind.Ping }; workers.Add(worker); return worker; },
                Millis = () => now, Wait = () => now += 1000
            };
            runner.Run(jobs, 15000, progress => false);
            Check(workers.All(w => w.Closed) && jobs.All(p => p.Answer != null), "bounded probes and complete cleanup");
            Check(report.Summary().Any(s => s.Contains("HTTPS")) && report.Details().Any(s => s.Contains("другой")),
                "HTTPS works despite ICMP timeout and another interface");
            jobs.First(p => p.Kind == ProbeKind.Ping).Answer = new ProbeResult(ProbeStatus.Skipped, "Отмена");
            Check(!report.Summary().Any(s => s.Contains("ICMP")), "skipped gateway is not packet loss");
            var web = jobs.First(p => p.Kind == ProbeKind.Web);
            web.Answer = new ProbeResult(ProbeStatus.Error, "TLS");
            Check(report.Summary().Any(s => s.Contains("часть")), "one failed control is not a total outage");
            foreach (var job in jobs.Where(p => p.Kind == ProbeKind.Web))
                job.Answer = NetworkProbes.HttpResult(407, "прокси", 7);
            Check(report.Summary().Any(s => s.Contains("авторизации")) &&
                !report.Summary().Any(s => s.Contains("HTTPS работает")), "proxy authentication is not HTTPS success");
            Check(NetworkProbes.HttpResult(403, "", 0).Info.Contains("отказ") &&
                NetworkProbes.HttpResult(302, "", 0).Status == ProbeStatus.Warning, "HTTP refusal and redirect are responses");
            workers.Clear();
            var cancel = new NetworkReport(null, null, null).Quick();
            int ticks = 0;
            runner.Start = p => { var worker = new ModelProbe(); workers.Add(worker); return worker; };
            runner.Run(cancel, 3000, progress => ++ticks > 1);
            Check(workers.Count <= 3 && workers.All(w => w.Closed) && cancel.Any(p => p.Answer.Status == ProbeStatus.Skipped),
                "cancel releases workers and marks untested controls");
            var offline = new NetworkReport(null, null, null);
            var limited = offline.Quick();
            workers.Clear();
            runner.Run(limited, 0, progress => false);
            Check(!workers.Any() && limited.All(p => p.Answer.Status == ProbeStatus.Skipped),
                "local preparation used budget, no external probe started");
            runner.Run(limited, 2000, progress => false);
            Check(limited.All(p => p.Answer.Info.Contains("общий")) && workers.All(w => w.Closed),
                "global limit stops hanging requests and skips remaining jobs");
            Check(offline.Summary().Any(s => s.Contains("F4")) && !limited.Any(p => p.Kind == ProbeKind.Ping),
                "no gateway probe without selected adapter");
            data.Dns = new[] { "192.0.2.1", "192.0.2.2" };
            data.Dns6 = new[] { "2001:db8::1" };
            var extended = report.Extended();
            Check(extended.Count(p => p.Kind == ProbeKind.Resolver) == 3 &&
                extended.Count(p => p.Kind == ProbeKind.Series) == 3 &&
                extended.Any(p => p.Kind == ProbeKind.Portal) && extended.Any(p => p.Kind == ProbeKind.Services),
                "extended plan checks each configured server, gateway, two external targets, portal and services");
            Check(ResolverProbe.LayoutValid() && ResolverProbe.Failure(9005).Contains("отказ") &&
                ResolverProbe.Failure(9501).Contains("запис") && ResolverProbe.Failure(1460).Contains("время"),
                "resolver layout and distinct DNS errors");
            Check(NetworkProbes.Portal(200, "Microsoft Connect Test", "", 0).Status == ProbeStatus.Ok &&
                NetworkProbes.Portal(200, "<html>", "", 0).Status == ProbeStatus.Warning &&
                NetworkProbes.Portal(302, "", "", 0).Status == ProbeStatus.Warning, "portal content and redirect");
            Check(NetworkProbes.Portal(204, null, "", 0).Status == ProbeStatus.Warning &&
                NetworkProbes.Portal(206, "Microsoft Connect Test", "", 0).Status == ProbeStatus.Warning &&
                NetworkProbes.Portal(407, null, "", 0).Info.Contains("авторизация"),
                "portal needs an exact 200 response and preserves proxy errors");
            foreach (var job in extended)
                job.Answer = job.Kind == ProbeKind.Resolver && job.Target == "192.0.2.1" ?
                    new ProbeResult(ProbeStatus.Error, "отказ") : new ProbeResult(ProbeStatus.Ok, "ответ", 200);
            Check(report.Summary().Any(s => s.Contains("серверов DNS")) &&
                report.Summary().Any(s => s.Contains("отвечают")), "resolver failure independent of web success");
            DhcpChecks();
            SiteChecks();
            ExternalChecks();
        }

        private static void DhcpChecks()
        {
            var cable = Cable("LAN");
            var data = Config(true);
            data.Addresses = new[] { "169.254.97.214" };
            data.Gateways = new string[0];
            var report = new NetworkReport(cable, data, null);
            var jobs = report.Quick();
            foreach (var p in jobs.Where(p => p.Kind == ProbeKind.Dns || p.Kind == ProbeKind.Web))
                p.Answer = new ProbeResult(ProbeStatus.Error, "timeout");
            Check(report.Summary().Any(s => s.Contains("169.254.97.214") && s.Contains("DHCP")) &&
                !report.Summary().Any(s => s.Contains("Проверьте DNS и прокси")),
                "APIPA is actionable before secondary DNS failures");
            data.DhcpServer = "255.255.255.255";
            var extended = report.Extended();
            Check(!report.Details().Any(s => s.Contains("255.255.255.255") || s.Contains("аренда с")),
                "APIPA never presents a broadcast placeholder or historical lease as current");
            var service = extended.Single(p => p.Kind == ProbeKind.Services);
            var history = extended.Single(p => p.Kind == ProbeKind.DhcpHistory);
            Check(history.Target == cable.Id.ToString("D") && service.Target.Contains("D") &&
                extended.IndexOf(history) < extended.FindIndex(p => p.Kind == ProbeKind.Web),
                "collect local DHCP evidence before web probes");
            var now = new DateTime(2026, 12, 17, 7, 0, 0, DateTimeKind.Utc);
            const string mac = "52-54-00-13-00-02";
            const string xml = "<Event><EventData><Data Name='HWLength'>6</Data><Data Name='HWAddress'>525400130002</Data>" +
                "<Data Name='StatusCode'>121</Data><Data Name='Other'>unused</Data></EventData></Event>";
            DhcpEventChecks(cable.Id, mac, now, xml);
            var log = new DhcpHistory(cable.Id, mac, now);
            log.Observe(1001, now.AddMinutes(-31), xml);
            log.Observe(1001, now.AddSeconds(1), xml);
            log.Observe(1002, now, xml.Replace("130002", "130001"));
            log.Observe(1007, now, xml);
            log.Observe(60022, now, "<Event><Data Name='InterfaceGuid'>" + Guid.NewGuid() + "</Data></Event>");
            Check(log.Result().Code == 0, "DHCP ignores other cards, future, stale and unrelated events");
            log.Observe(1001, now.AddMinutes(-1), xml);
            history.Answer = log.Result();
            Check(report.Summary().Any(s => s.Contains("Истекло")) &&
                report.Details().Any(s => s.Contains("1001") && s.Contains("121")) &&
                !report.Details().Any(s => s.Contains("unused") || s.Contains("NAK")),
                "real Admin record gives timeout without exposing event content or inventing a refusal");
            service.Answer = new ProbeResult(ProbeStatus.Warning, "Dhcp", NetworkProbes.DhcpStopped);
            Check(report.Summary().Any(s => s.Contains("остановлена")) &&
                !report.Summary().Any(s => s.Contains("VLAN") || s.Contains("Истекло")),
                "local service stopped takes priority over old timeouts");
            service.Answer = new ProbeResult(ProbeStatus.Skipped, "cancel");
            log.Observe(1002, now, xml);
            history.Answer = log.Result();
            Check(report.Summary().Any(s => s.Contains("NAK")) &&
                !report.Summary().Any(s => s.Contains("остановлена") || s.Contains("запущена")),
                "server refusal distinguished from timeout and skipped service check");
            data.Addresses = new string[0];
            var conflict = new DhcpHistory(cable.Id, mac, now);
            conflict.Observe(1005, now, xml);
            history.Answer = conflict.Result();
            Check(report.Summary().Any(s => s.Contains("занятый")) && !report.Summary().Any(s => s.Contains("APIPA")),
                "conflict in log with no address does not imply APIPA");
            var byId = new DhcpHistory(cable.Id, null, now);
            byId.Observe(1001, now, xml);
            Check(byId.Result().Code == 0, "missing or ambiguous MAC rejects Admin matches");
            byId.Observe(60022, now, "<Event><Data Name='InterfaceGuid'>{" + cable.Id + "}</Data></Event>");
            history.Answer = byId.Result();
            Check(report.Summary().Any(s => s.Contains("DISCOVER")), "Operational discovery timeout matched by GUID");
            var delayed = new DhcpHistory(cable.Id, null, now);
            delayed.Observe(60023, now, "<Event><Data Name='InterfaceGuid'>" + cable.Id + "</Data></Event>");
            history.Answer = delayed.Result();
            Check(report.Summary().Any(s => s.Contains("REQUEST") && s.Contains("первый")) &&
                !report.Summary().Any(s => s.Contains("DISCOVER")), "delayed first ACK is not a discovery failure");
            history.Answer = new ProbeResult(ProbeStatus.Skipped, "cancel");
            Check(report.Summary().Any(s => s.Contains("проверить не удалось")) &&
                !report.Summary().Any(s => s.Contains("NAK") || s.Contains("Истекло")), "unavailable logs make no diagnosis");
            history.Answer = byId.Result();
            data.Dhcp = false;
            data.Addresses = new[] { "192.0.2.8" };
            Check(report.Summary().Any(s => s.Contains("вручную") && s.Contains("Ранее")) &&
                !report.Summary().Any(s => s.Contains("DISCOVER")), "static address separates history from current status");
            data.Dhcp = true;
            Check(!report.Summary().Any(s => s.Contains("DISCOVER") || s.Contains("APIPA")),
                "working IPv4 after recovery does not report previous DHCP failure as current");
            data.Addresses = new[] { "169.254.1.1", "192.0.2.8" };
            data.Masks = new[] { "255.255.0.0", "255.255.255.0" };
            Check(!report.Summary().Any(s => s.Contains("APIPA")) &&
                !report.Details().Any(s => s.Contains("DHCP 255.255.255.255")),
                "multiple addresses on one NIC and an invalid DHCP server do not imply APIPA failure or a lease");
            data.Addresses = new[] { "0.0.0.0" };
            Check(!report.Quick().Any(p => p.Kind == ProbeKind.DhcpHistory) &&
                !report.Summary().Any(s => s.Contains("DISCOVER") || s.Contains("APIPA")),
                "fresh quick run clears cached history and treats zero address separately");
            cable.Media = 2;
            Check(!report.Summary().Any(s => s.Contains("DHCP")), "unplugged cable overrides DHCP hints");
            cable.Media = 1;
            data.Addresses = null;
            Check(!report.Summary().Any(s => s.Contains("DHCP")), "unknown addresses do not imply a failed lease");
        }

        private static void DhcpEventChecks(Guid id, string mac, DateTime now, string xml)
        {
            string guid = "<Event><EventData><Data Name='InterfaceGuid'>" + id + "</Data></EventData></Event>";
            var cases = new Dictionary<int, DhcpHistory.Finding> {
                { 1000, DhcpHistory.Finding.Lost }, { 1001, DhcpHistory.Finding.Failed },
                { 1003, DhcpHistory.Finding.Renewal }, { 1006, DhcpHistory.Finding.AutoFailed },
                { 60014, DhcpHistory.Finding.Fallback }, { 60024, DhcpHistory.Finding.RequestTimeout }
            };
            foreach (var item in cases)
            {
                var log = new DhcpHistory(id, mac, now);
                log.Observe(item.Key, now, item.Key >= 60000 ? guid : xml.Replace(">121<", ">5<"));
                var result = log.Result();
                Check(result.Status == ProbeStatus.Warning && result.Code == (int)item.Value &&
                    result.Info.Contains(item.Key.ToString()) && DhcpHistory.Explain(item.Value).Length > 0,
                    "DHCP event mapping " + item.Key);
            }
            var records = new DhcpHistory(id, mac, now);
            records.Observe(60022, now, xml);
            records.Observe(1001, now, "<Event><Data Name='HWAddress'>5254001300</Data></Event>");
            Check(records.Result().Code == 0, "DHCP ignores incomplete MAC and missing Operational GUID");
            records.Observe(1002, now.AddMinutes(-DhcpHistory.Minutes), xml);
            Check(records.Result().Code == (int)DhcpHistory.Finding.Denied, "DHCP lower time bound included");
            records.Observe(60024, now, guid);
            records.Observe(1001, now.AddMinutes(-1), xml.Replace(">121<", ">1460<"));
            records.Observe(1003, now.AddMinutes(-5), xml);
            var recent = records.Result();
            Check(recent.Code == (int)DhcpHistory.Finding.RequestTimeout && recent.Info.Contains("1460") &&
                recent.Info.Contains("Истекло") && recent.Info.Contains("1003") && !recent.Info.Contains("NAK"),
                "DHCP uses three newest events across channels regardless of read order");
        }

        private static void ExternalChecks()
        {
            foreach (string invalid in new[] { "", "127.1", "10.1.2.3", "100.72.0.1", "172.20.1.1", "192.168.3.1",
                "169.254.1.2", "192.0.2.22", "203.0.113.1", "224.1.2.3", "255.255.255.255", "::1", "fc00::a",
                "fe80::a", "::ffff:192.168.1.1", "2001:db8::1", "<html>8.8.8.8</html>", "8.8.8.8\n1.1.1.1" })
                Check(ExternalAddress.Parse(invalid, false) == null, "reject non-public IP or invalid text");
            Check(ExternalAddress.Parse("2606:4700:4700::1111\n", false) != null &&
                ExternalAddress.Parse("1.1.1.1", false) == "1.1.1.1", "single public IPv4 or IPv6");
            Check(ExternalAddress.Parse("{\"ip\":\"8.8.8.8\",\"country\":\"Russia\",\"city\":\"Samara\"}", true)
                == "8.8.8.8 / Примерно - Russia, Samara", "location from same response");
            Check(ExternalAddress.Parse("{\"ip\":\"8.8.8.8\"}", true) == "8.8.8.8" &&
                ExternalAddress.Parse("{\"ip\":\"8.8.8.8\",\"city\":\"x\\nabc\"}", true) == "8.8.8.8",
                "no extra location request and no control characters");
            Check(ExternalAddress.Parse("<html>", true) == null &&
                ExternalAddress.Parse("{\"ip\":\"8.8.8.8\",\"ip\":\"1.1.1.1\"}", true) == null &&
                ExternalAddress.Parse(new string(' ', 8200) + "8.8.8.8", false) == null, "reject HTML, duplicates and overlong body");
            var service = new ExternalAddress();
            int calls = 0;
            Func<bool, ProbeResult> request = geo => {
                ++calls;
                return geo ? new ProbeResult(ProbeStatus.Error, "HTTP 503") : new ProbeResult(ProbeStatus.Ok, "1.1.1.1");
            };
            Check(service.Read(request, 0).Info == "1.1.1.1" && calls == 2, "external IP fallback only after failure");
            service.Read(request, 5000);
            Check(calls == 3, "rapid repeat respects rate limit");
            var ok = service.Read(geo => { ++calls; return new ProbeResult(ProbeStatus.Ok, geo ? "geo" : "ip"); }, 61000);
            Check(ok.Info == "geo" && calls == 4, "successful primary stops fallback");
            service.Read(geo => { ++calls; return new ProbeResult(ProbeStatus.Skipped, "cancel"); }, 122000);
            Check(calls == 5, "cancel stops both external sources");
        }

        private static void SiteChecks()
        {
            Uri uri;
            foreach (string value in new[] { "ftp://example.org/", "file:///C:/test", @"C:\a", @"\\pc\docs",
                "https://login:pw@example.org/", "http://@example.org/", "https://a\\@b/", "//example.org",
                "http://example.org:0/", "http://example.org/\r\nbad", "mailto:a@b", "http://127.1/", "http://0x7f000001/",
                "https://bad_name.example", "https://a b", "https://host:99999/", "/etc/hosts", new string('a', 2050) })
                Check(!SiteAddress.Parse(value, out uri), "invalid site target rejected");
            string longest = "https://example.org/".PadRight(SiteAddress.Limit, 'a');
            Check(SiteAddress.Parse(longest, out uri) && !SiteAddress.Parse(longest + "a", out uri),
                "site length uses the same limit as console input");
            Check(SiteAddress.Parse("пример.рф", out uri) && uri.IdnHost == "xn--e1afmkfd.xn--p1ai" &&
                uri.Scheme == "https", "international site without scheme");
            Check(SiteAddress.Parse("http://[::1]:8080/page", out uri) && uri.Port == 8080, "IPv6 URL with port");
            Check(SiteAddress.Parse("https://intranet/path?q=hidden#fragment", out uri) &&
                uri.Query == "?q=hidden" && uri.Fragment == "", "site URL preserves query but drops fragment");
            var report = new NetworkReport(null, null, null);
            var jobs = report.Site(uri);
            Check(jobs.Count(p => p.Target.Contains("hidden")) == 1 && !jobs.Any(p => p.Kind == ProbeKind.Resolver) &&
                jobs.All(p => !p.Label.Contains("hidden")), "internal target never passed to control resolvers or labels");
            report.Hosts(new List<HostEntry> { HostEntry.Parse("# 127.0.0.1 intranet", 2),
                HostEntry.Parse("192.0.2.3 other INTRANET.", 5) });
            foreach (var job in jobs) job.Answer = NetworkProbes.HttpResult(200, "", 0);
            jobs[0].Answer = new ProbeResult(ProbeStatus.Ok, "192.0.2.3");
            jobs[1].Answer = NetworkProbes.HttpResult(403, "", 0);
            Check(report.HostLine == 5 && report.Details().Any(s => s.Contains("совпадает")) &&
                !report.Details().Any(s => s.Contains("hidden")), "active hosts line matched to system result without parameters");
            Check(report.Summary().Any(s => s.Contains("403")) && report.Summary().Any(s => s.Contains("отвечают")),
                "site refused independently of controls");
            Check(report.Summary().Any(s => s.Contains("Другие сайты")), "site failure compared with independent replies");
            jobs[1].Answer = NetworkProbes.HttpResult(407, "", 0);
            Check(report.Summary().Any(s => s.Contains("авторизац")), "site proxy authentication required");
            jobs[1].Answer = new ProbeResult(ProbeStatus.Skipped, "Отменено.");
            Check(report.Summary().Any(s => s.Contains("не проверен")), "site cancellation is not a failure");
            jobs[1].Answer = NetworkProbes.HttpResult(200, "", 0);
            foreach (var job in jobs.Where(p => p.Kind == ProbeKind.Web))
                job.Answer = new ProbeResult(ProbeStatus.Error, "timeout");
            Check(report.Summary().Any(s => s.Contains("HTTP 200")) &&
                report.Summary().Any(s => s.Contains("контрольных сайтов")) &&
                !report.Summary().Any(s => s.Contains("внешнее соединение установить не удалось")),
                "site response not contradicted by unavailable controls");
            foreach (var job in jobs.Where(p => p.Kind == ProbeKind.Web))
                job.Answer = new ProbeResult(ProbeStatus.Skipped, "cancel");
            Check(report.Summary().Any(s => s.Contains("Контрольные сайты не проверены")),
                "skipped controls are distinct from a skipped site");
        }
    }
}

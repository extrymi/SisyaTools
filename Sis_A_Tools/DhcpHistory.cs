using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Linq;
using System.Net.NetworkInformation;
using System.Xml;

namespace SisyaTools
{
    // These are client observations, not a capture of packets on the wire.
    internal sealed class DhcpHistory
    {
        private const string Provider = "Microsoft-Windows-Dhcp-Client";
        private const int Limit = 64;
        private const int Timeout = 121, WaitTimeout = 1460;
        internal const int Minutes = 30;
        private readonly Guid adapter;
        private readonly string mac;
        private readonly DateTime now;
        private readonly List<string> notes = new List<string>();
        private readonly List<Entry> events = new List<Entry>();
        private bool channelRead;

        internal enum Finding
        {
            None, Lost, Failed, TimedOut, Denied, Renewal, Conflict, AutoFailed,
            DiscoveryTimeout, RequestTimeout, SlowAck, Fallback
        }

        private sealed class Entry
        {
            internal DateTime Time;
            internal int Id;
            internal Finding Kind;
            internal string Status;
        }

        internal DhcpHistory(Guid adapter, string mac, DateTime now)
        {
            this.adapter = adapter;
            this.mac = Normalize(mac);
            this.now = now;
        }

        private static string Normalize(string value)
        {
            string hex = (value ?? "").Replace("-", "").Replace(":", "").ToUpperInvariant();
            return hex.Length == 12 && hex.All(Uri.IsHexDigit) && hex != "000000000000" ? hex : "";
        }

        internal static Finding Latest(Probe probe)
        {
            if (probe == null || probe.Answer == null || probe.Answer.Status != ProbeStatus.Warning ||
                !Enum.IsDefined(typeof(Finding), probe.Answer.Code)) return Finding.None;
            return (Finding)probe.Answer.Code;
        }

        internal static string Explain(Finding kind)
        {
            switch (kind)
            {
                case Finding.Lost: return "Потеря аренды DHCP.";
                case Finding.Failed: return "Windows не получила адрес по DHCP.";
                case Finding.TimedOut: return "Истекло время получения адреса по DHCP.";
                case Finding.Denied: return "DHCP-сервер отклонил запрос адреса (NAK).";
                case Finding.Renewal: return "Не удалось продлить аренду DHCP.";
                case Finding.Conflict: return "Windows обнаружила занятый IPv4.";
                case Finding.AutoFailed: return "Windows не смогла настроить IPv4 автоматически.";
                case Finding.DiscoveryTimeout: return "Клиент не дождался ответа на поиск DHCP-сервера (DISCOVER).";
                case Finding.RequestTimeout: return "Клиент не дождался ответа на запрос прежнего адреса.";
                case Finding.SlowAck: return "Нет подтверждения на первый запрос DHCP (REQUEST).";
                case Finding.Fallback: return "Нет ответа DHCP при переходе на резервную конфигурацию.";
                default: return "";
            }
        }

        // Match named fields, never localized messages, display names or recycled interface indices.
        internal void Observe(int id, DateTime time, string xml)
        {
            if (time > now || time < now.AddMinutes(-Minutes)) return;
            var doc = new XmlDocument { XmlResolver = null };
            doc.LoadXml(xml);
            var fields = new Dictionary<string, string>();
            foreach (XmlElement field in doc.GetElementsByTagName("Data"))
                fields[field.GetAttribute("Name")] = field.InnerText;
            string value;
            if (fields.TryGetValue("InterfaceGuid", out value))
            {
                Guid guid;
                if (adapter == Guid.Empty || !Guid.TryParse(value, out guid) || guid != adapter) return;
            }
            else if (id >= 60000 || mac == "" || !fields.TryGetValue("HWAddress", out value) || Normalize(value) != mac)
                return;

            uint code = 0;
            bool hasCode = fields.TryGetValue("StatusCode", out value) && UInt32.TryParse(value, out code);
            var entry = new Entry { Time = time, Id = id };
            if (hasCode) entry.Status = " / код " + code;
            switch (id)
            {
                case 1000: entry.Kind = Finding.Lost; break;
                case 1001: entry.Kind = hasCode && (code == Timeout || code == WaitTimeout) ?
                    Finding.TimedOut : Finding.Failed; break;
                case 1002: entry.Kind = Finding.Denied; break;
                case 1003: entry.Kind = Finding.Renewal; break;
                case 1005: entry.Kind = Finding.Conflict; break;
                case 1006: entry.Kind = Finding.AutoFailed; break;
                case 60014: entry.Kind = Finding.Fallback; break;
                case 60022: entry.Kind = Finding.DiscoveryTimeout; break;
                case 60023: entry.Kind = Finding.SlowAck; break;
                case 60024: entry.Kind = Finding.RequestTimeout; break;
                default: return;
            }
            events.Add(entry);
        }

        private void ReadChannel(string channel)
        {
            string path = Provider + "/" + channel;
            try
            {
                using (var config = new EventLogConfiguration(path))
                    if (!config.IsEnabled) { notes.Add(channel + " выключен."); return; }
                string filter = channel == "Admin" ? "(EventID >= 1000 and EventID <= 1006)" :
                    "(EventID=60014 or EventID=60022 or EventID=60023 or EventID=60024)";
                string query = "*[System[Provider[@Name='" + Provider + "'] and " + filter +
                    " and TimeCreated[timediff(@SystemTime) <= " + (Minutes * 60000) + "]]]";
                using (var reader = new EventLogReader(new EventLogQuery(path, PathType.LogName, query)
                    { ReverseDirection = true }))
                {
                    for (int i = 0; i < Limit; ++i)
                    using (var ev = reader.ReadEvent())
                    {
                        if (ev == null) { channelRead = true; return; }
                        var time = ev.TimeCreated;
                        if (time.HasValue) Observe(ev.Id, time.Value.ToUniversalTime(), ev.ToXml());
                    }
                    channelRead = true;
                    notes.Add(channel + " / проверены последние " + Limit + " записей.");
                }
            }
            catch (Exception ex) { notes.Add(channel + " недоступен (0x" + ex.HResult.ToString("X8") + ")."); }
        }

        internal ProbeResult Result()
        {
            var recent = events.OrderByDescending(e => e.Time).Take(3).ToArray();
            var lines = recent.Select(e => e.Time.ToLocalTime().ToString("HH:mm:ss") + " / " + e.Id +
                e.Status + " / " + Explain(e.Kind)).ToList();
            if (recent.Length == 0 && channelRead) lines.Add("В прочитанных записях нет ошибок DHCP для этой карты.");
            lines.AddRange(notes);
            var status = recent.Length > 0 ? ProbeStatus.Warning : channelRead ? ProbeStatus.Ok : ProbeStatus.Skipped;
            return new ProbeResult(status, String.Join(" | ", lines), recent.Length == 0 ? 0 : (int)recent[0].Kind);
        }

        internal static ProbeResult Read(string target)
        {
            Guid id = Guid.Parse(target);
            string mac = "";
            try
            {
                var cards = NetworkInterface.GetAllNetworkInterfaces();
                var selected = cards.SingleOrDefault(a => String.Equals(a.Id, id.ToString("B"), StringComparison.OrdinalIgnoreCase));
                if (selected != null)
                {
                    string address = selected.GetPhysicalAddress().ToString();
                    if (cards.Count(a => a.GetPhysicalAddress().ToString() == address) == 1) mac = address;
                }
            }
            catch (NetworkInformationException ex)
            {
                return new ProbeResult(ProbeStatus.Skipped, "Ошибка чтения сетевых карт, код " + ex.ErrorCode);
            }
            var history = new DhcpHistory(id, mac, DateTime.UtcNow);
            if (history.mac == "") history.notes.Add("Admin пропущен / нет однозначного MAC-адреса.");
            else history.ReadChannel("Admin");
            history.ReadChannel("Operational");
            return history.Result();
        }
    }
}

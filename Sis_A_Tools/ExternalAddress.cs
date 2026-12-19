using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;

namespace SisyaTools
{
    internal sealed class ExternalAddress
    {
        internal const int Limit = 8192;
        private long nextLookup;

        [DataContract]
        private sealed class Location
        {
            [DataMember(Name = "ip", IsRequired = true)] public string Ip { get; set; }
            [DataMember(Name = "country")] public string Country { get; set; }
            [DataMember(Name = "city")] public string City { get; set; }
        }

        private static bool Public(IPAddress ip)
        {
            var b = ip.GetAddressBytes();
            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if ((b[0] & 0xe0) != 0x20 || ip.IsIPv4MappedToIPv6) return false;
                if (b[0] == 0x20 && b[1] == 1 && (b[2] < 2 || b[2] == 13 && b[3] == 184)) return false;
                return !(b[0] == 32 && b[1] == 2 || b[0] == 63 && b[1] == 255 && b[2] < 16);
            }
            if (b[0] == 0 || b[0] == 10 || b[0] == 127 || b[0] >= 224) return false;
            if (b[0] == 100 && b[1] >= 64 && b[1] < 128 || b[0] == 169 && b[1] == 254 ||
                b[0] == 172 && b[1] >= 16 && b[1] < 32) return false;
            if (b[0] == 192 && (b[1] == 168 || b[1] == 0 && (b[2] == 0 || b[2] == 2) ||
                b[1] == 88 && b[2] == 99)) return false;
            if (b[0] == 198 && (b[1] == 18 || b[1] == 19 || b[1] == 51 && b[2] == 100)) return false;
            return !(b[0] == 203 && b[1] == 0 && b[2] == 113);
        }

        private static bool Place(string value)
        {
            return !String.IsNullOrWhiteSpace(value) && value.Length <= 80 && value.Any(Char.IsLetter) &&
                value.All(c => Char.IsLetter(c) || " -'’.".Contains(c)) &&
                !String.Equals(value, "unknown", StringComparison.OrdinalIgnoreCase);
        }

        internal static string Parse(string body, bool withLocation)
        {
            if (String.IsNullOrWhiteSpace(body) || Encoding.UTF8.GetByteCount(body) > Limit) return null;
            var entry = new Location { Ip = body.Trim() };
            if (withLocation)
            {
                try
                {
                    var quotas = new XmlDictionaryReaderQuotas { MaxDepth = 8, MaxStringContentLength = Limit };
                    using (var input = JsonReaderWriterFactory.CreateJsonReader(Encoding.UTF8.GetBytes(body), quotas))
                    {
                        entry = (Location)new DataContractJsonSerializer(typeof(Location)).ReadObject(input);
                        if (entry == null || !input.EOF && input.Read()) return null;
                    }
                }
                catch (SerializationException) { return null; }
                catch (XmlException) { return null; }
            }
            IPAddress ip;
            uint v4;
            if (String.IsNullOrEmpty(entry.Ip) || entry.Ip.IndexOfAny(new[] { '%', '[', ']' }) >= 0 ||
                !IPAddress.TryParse(entry.Ip, out ip) || !Public(ip) ||
                ip.AddressFamily == AddressFamily.InterNetwork && !IPv4.Parse(entry.Ip, out v4)) return null;
            string city = Place(entry.City) ? ", " + entry.City : "";
            return ip + (Place(entry.Country) ? " / Примерно - " + entry.Country + city : "");
        }

        internal ProbeResult Read(Func<bool, ProbeResult> request, long millis)
        {
            if (millis >= nextLookup)
            {
                nextLookup = millis + 60000;
                var result = request(true);
                if (result.Status == ProbeStatus.Ok || result.Status == ProbeStatus.Skipped) return result;
                var backup = request(false);
                if (backup.Status == ProbeStatus.Error || backup.Status == ProbeStatus.Warning)
                    return new ProbeResult(ProbeStatus.Error, result.Info + " / " + backup.Info);
                return backup;
            }
            return request(false);
        }
    }
}

using System;
using System.Linq;

namespace SisyaTools
{
    internal static class SiteAddress
    {
        internal const int Limit = 2048;

        internal static bool Parse(string text, out Uri site)
        {
            site = null;
            if (String.IsNullOrWhiteSpace(text) || text.Length > Limit || text.Contains("\\") ||
                text.Any(Char.IsWhiteSpace) || NetworkAdapter.Clean(text) != text) return false;
            if (!text.Contains("://")) text = "https://" + text;
            Uri parsed;
            if (!Uri.TryCreate(text, UriKind.Absolute, out parsed) || parsed.UserInfo.Length != 0 ||
                (parsed.Scheme != "https" && parsed.Scheme != "http") || parsed.Port < 1) return false;
            string authority = text.Substring(text.IndexOf("://", StringComparison.Ordinal) + 3).Split('/', '?', '#')[0];
            if (authority.Length == 0 || authority.Contains("@") || authority.Contains("%") ||
                authority.EndsWith(":", StringComparison.Ordinal)) return false;
            string host = authority.Split(':')[0];
            uint address;
            if (parsed.HostNameType == UriHostNameType.IPv4 && !IPv4.Parse(host, out address)) return false;
            try
            {
                if (parsed.HostNameType == UriHostNameType.Dns)
                {
                    if (HostEntry.Normalize(host) == null) return false;
                }
                else if (parsed.HostNameType != UriHostNameType.IPv4 && parsed.HostNameType != UriHostNameType.IPv6)
                    return false;
                var canonical = new UriBuilder(parsed) { Host = parsed.IdnHost, Fragment = "" }.Uri;
                if (canonical.AbsoluteUri.Length > Limit || canonical.UserInfo.Length != 0) return false;
                site = canonical;
                return true;
            }
            catch (UriFormatException) { return false; }
        }

        internal static string Explain(ProbeResult result)
        {
            if (result == null || result.Status == ProbeStatus.Skipped) return "Сайт не проверен.";
            switch (result.Code)
            {
                case 401: return "HTTP 401. Сайт требует входа.";
                case 403: return "HTTP 403. Сайт или прокси отказал в доступе. Проверьте в браузере.";
                case 405: return "HTTP 405. Сайт не поддерживает проверку HEAD. Откройте в браузере.";
                case 407: return "HTTP 407. Прокси требует авторизации.";
            }
            if (result.Code >= 500) return "HTTP " + result.Code + ". Ошибка сервера или прокси.";
            if (result.Code >= 400) return "HTTP " + result.Code + ". Проверьте ссылку и доступ в браузере.";
            if (result.Code >= 300) return "HTTP " + result.Code + ". Сайт перенаправляет. Переход не выполнен.";
            if (result.Code >= 200) return "Сайт ответил. HTTP " + result.Code + ".";
            if (result.Info.Contains("TLS -") || result.Info.Contains("TrustFailure"))
                return "Ошибка TLS. Проверьте сертификат и часы компьютера.";
            if (result.Info.Contains("прокси")) return "Запрос через прокси не прошёл. Проверьте его параметры.";
            if (result.Info.Contains("DNS -")) return "Windows не удалось получить адрес сайта.";
            if (result.Info.Contains("TCP -")) return "Не удалось подключиться к сайту по TCP.";
            return "Ответ сайта не получен. Причина не установлена. См. F3.";
        }
    }
}

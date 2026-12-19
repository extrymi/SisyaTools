using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SisyaTools
{
    internal sealed class ProxySettings
    {
        internal const int Manual = 2, Script = 4, Detect = 8;
        internal readonly int Flags;
        internal readonly string Server, Bypass, Pac;

        internal ProxySettings(int flags, string server, string bypass, string pac)
        {
            Flags = flags;
            Server = server ?? "";
            Bypass = bypass ?? "";
            Pac = pac ?? "";
            if (Server.Contains("@") || Pac.Contains("@") || Bypass.Contains("@") ||
                new[] { Server, Pac, Bypass }.Any(s => s.Length > 2048 || NetworkAdapter.Clean(s) != s))
                throw new InvalidOperationException("Сложные параметры LAN. Проверьте их в свойствах браузера.");
        }

        internal bool Same(ProxySettings other)
        {
            return Flags == other.Flags && Server == other.Server && Bypass == other.Bypass && Pac == other.Pac;
        }

        internal string Summary
        {
            get
            {
                var parts = new List<string>();
                if ((Flags & Detect) != 0) parts.Add("Автоопределение");
                if ((Flags & Script) != 0) parts.Add("PAC");
                if ((Flags & Manual) != 0) parts.Add("Вручную");
                return parts.Count == 0 ? "Отключён" : String.Join(", ", parts);
            }
        }

        internal string[] Values()
        {
            int colon = Server.LastIndexOf(':');
            var items = Bypass.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            var rest = items.Where(s => !s.Trim().Equals("<local>", StringComparison.OrdinalIgnoreCase)).ToArray();
            return new[] { (Flags & Detect) != 0 ? "1" : "0", (Flags & Script) != 0 ? "1" : "0", Pac,
                (Flags & Manual) != 0 ? "1" : "0", colon < 0 ? Server : Server.Substring(0, colon),
                colon < 0 ? "" : Server.Substring(colon + 1), items.Length == rest.Length ? "0" : "1", String.Join(";", rest) };
        }
    }

    internal sealed class ProxyDraft
    {
        internal static readonly string[] Labels = { "Автоопределение", "Использовать PAC", "Адрес сценария",
            "Ручной прокси", "Адрес", "Порт", "Обход локальных адресов", "Исключения" };
        internal readonly string[] Fields = new string[Labels.Length];

        internal ProxySettings Merge(ProxySettings old)
        {
            var values = old.Values();
            for (int i = 0; i < Fields.Length; ++i) values[i] = Fields[i] ?? values[i];
            int flags = old.Flags & ~(ProxySettings.Manual | ProxySettings.Detect | ProxySettings.Script);
            if (values[0] == "1") flags |= ProxySettings.Detect;
            if (values[1] == "1") flags |= ProxySettings.Script;
            if (values[3] == "1") flags |= ProxySettings.Manual;
            string server = old.Server, bypass = old.Bypass;
            if (Fields[4] != null || Fields[5] != null || Fields[3] == "1")
            {
                ushort port;
                if (old.Server.Contains("=") || old.Server.Contains(";"))
                    throw new InvalidOperationException("Разные серверы по протоколам. Откройте свойства браузера.");
                if (Uri.CheckHostName(values[4]) == UriHostNameType.Unknown || values[4].Contains(":") ||
                    !UInt16.TryParse(values[5], NumberStyles.None, CultureInfo.InvariantCulture, out port) || port == 0)
                    throw new InvalidOperationException("Укажите имя или IPv4 прокси и порт от 1 до 65535.");
                server = values[4] + ":" + port;
            }
            if (Fields[6] != null || Fields[7] != null)
            {
                if (values[7].IndexOf("<local>", StringComparison.OrdinalIgnoreCase) >= 0)
                    throw new InvalidOperationException("Для локальных адресов используйте отдельную галочку.");
                bypass = values[7].Trim(';');
                if (values[6] == "1") bypass += (bypass.Length == 0 ? "" : ";") + "<local>";
            }
            Uri uri;
            if ((Fields[2] != null || Fields[1] == "1") && (values[1] == "1" || values[2].Length > 0) &&
                (!Uri.TryCreate(values[2], UriKind.Absolute, out uri) || uri.Scheme != "https" && uri.Scheme != "http" ||
                uri.UserInfo.Length != 0)) throw new InvalidOperationException("Для PAC нужен URL HTTP или HTTPS без логина и пароля.");
            return new ProxySettings(flags, server, bypass, values[2]);
        }
    }
}

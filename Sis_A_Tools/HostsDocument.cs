using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace SisyaTools
{
    internal sealed class HostEntry
    {
        internal int Number;
        internal bool Disabled, Valid, ValidIp;
        internal string Ip, Comment, Issue = "";
        internal string[] Names;

        internal static string Normalize(string name)
        {
            if (name.EndsWith(".", StringComparison.Ordinal)) name = name.Substring(0, name.Length - 1);
            try
            {
                var idn = new IdnMapping { UseStd3AsciiRules = true };
                string ascii = idn.GetAscii(name);
                return ascii.Length <= 253 && !ascii.EndsWith(".", StringComparison.Ordinal) ? ascii.ToLowerInvariant() : null;
            }
            catch (ArgumentException) { return null; }
        }

        internal static HostEntry Parse(string text, int number)
        {
            string value = text.TrimStart();
            bool disabled = value.StartsWith("#", StringComparison.Ordinal);
            if (disabled) value = value.Substring(1).TrimStart();
            int hash = value.IndexOf('#');
            string[] fields = (hash < 0 ? value : value.Substring(0, hash))
                .Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length == 0) return null;
            IPAddress ip;
            uint v4;
            bool validIp = IPAddress.TryParse(fields[0], out ip) && (IPv4.Parse(fields[0], out v4) ||
                fields[0].Contains(":") && fields[0].IndexOfAny(new[] { '[', ']', '%' }) < 0);
            if (disabled && (!validIp || fields.Length < 2)) return null;
            var row = new HostEntry { Number = number, Disabled = disabled, Ip = fields[0], ValidIp = validIp,
                Names = fields.Skip(1).ToArray(), Comment = hash < 0 ? "" : value.Substring(hash + 1).Trim() };
            if (!validIp) row.Issue = "неверный IP";
            else if (row.Names.Length == 0) row.Issue = "нет имени";
            else if (row.Names.Any(n => Normalize(n) == null)) row.Issue = "неверное имя";
            else row.Valid = true;
            return row;
        }

        internal void Mark(string reason)
        {
            if (!Issue.Contains(reason)) Issue = Issue.Length == 0 ? reason : Issue + ", " + reason;
        }
    }

    internal sealed class HostLine
    {
        private string value;
        private int marker = -1;
        internal string End;
        internal string Text
        {
            get { return value; }
            set { this.value = value; marker = -1; }
        }
        internal HostLine(string text, string end) { Text = text; End = end; }

        internal void Toggle()
        {
            int at = value.Length - value.TrimStart().Length;
            if (at == value.Length) return;
            if (value[at] == '#')
            {
                // Spaces after the marker are part of the original line too.
                value = value.Remove(at, 1);
                marker = at;
            }
            else Text = value.Insert(marker < 0 ? at : marker, "#");
        }
    }

    internal sealed class HostsDocument
    {
        internal readonly List<HostLine> Lines = new List<HostLine>();
        private readonly Encoding encoding;
        private readonly byte[] preamble;
        internal string Newline = "\r\n";

        internal HostsDocument(byte[] bytes)
        {
            var formats = new Encoding[] { new UTF32Encoding(false, true, true), new UTF32Encoding(true, true, true),
                new UnicodeEncoding(false, true, true), new UnicodeEncoding(true, true, true), new UTF8Encoding(true, true) };
            encoding = formats.FirstOrDefault(e => bytes.Take(e.GetPreamble().Length).SequenceEqual(e.GetPreamble())) ??
                new UTF8Encoding(false, true);
            preamble = encoding.GetPreamble();
            string text;
            try { text = encoding.GetString(bytes, preamble.Length, bytes.Length - preamble.Length); }
            catch (DecoderFallbackException)
            {
                if (preamble.Length != 0) throw;
                encoding = Encoding.GetEncoding(Encoding.Default.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                text = encoding.GetString(bytes);
            }
            if (text.IndexOf('\0') >= 0) throw new InvalidDataException("В hosts обнаружены двоичные данные.");
            SetText(text);
            if (!bytes.SequenceEqual(Bytes())) throw new InvalidDataException("Кодировка hosts не определена без потерь.");
        }

        internal void SetText(string text)
        {
            Lines.Clear();
            int start = 0;
            for (int i = 0; i < text.Length; ++i)
            {
                if (text[i] != '\r' && text[i] != '\n') continue;
                string end = text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? "\r\n" : text[i].ToString();
                if (start == 0) Newline = end;
                Lines.Add(new HostLine(text.Substring(start, i - start), end));
                i += end.Length - 1;
                start = i + 1;
            }
            Lines.Add(new HostLine(text.Substring(start), ""));
        }

        internal string Text { get { return String.Concat(Lines.Select(l => l.Text + l.End)); } }

        // Windows 10 default rules are comments only. Keep the original file encoding.
        internal void Reset()
        {
            SetText(String.Join("\r\n", new[] {
                "# HOSTS - Windows TCP/IP", "#",
                "# Put the IP address first, followed by whitespace and the host names.",
                "# Use one line per address. A # starts a comment.", "#",
                "# Example:", "#     192.0.2.1    example.test", "#",
                "# Windows resolves localhost without an active entry here.",
                "#     127.0.0.1    localhost", "#     ::1          localhost", ""
            }));
        }

        internal void Toggle(int index)
        {
            Lines[index].Toggle();
        }

        internal void Add(string record)
        {
            if (Lines.Last().Text.Length != 0)
            {
                Lines.Last().End = Newline;
                Lines.Add(new HostLine(record, ""));
            }
            else
            {
                Lines.Last().Text = record;
                Lines.Last().End = Newline;
                Lines.Add(new HostLine("", ""));
            }
        }

        internal void Remove(int index)
        {
            Lines.RemoveAt(index);
            if (Lines.Count == 0 || Lines.Last().End.Length != 0) Lines.Add(new HostLine("", ""));
        }

        internal IEnumerable<string> Changes(string original)
        {
            var old = new HostsDocument(Encoding.UTF8.GetBytes(original)).Lines;
            int first = 0, last = old.Count, end = Lines.Count;
            while (first < last && first < end && Same(old[first], Lines[first])) ++first;
            while (last > first && end > first && Same(old[last - 1], Lines[end - 1])) { --last; --end; }
            if (first > 0) yield return "  " + Show(first - 1, old[first - 1]);
            for (int i = first; i < last; ++i) yield return "- " + Show(i, old[i]);
            for (int i = first; i < end; ++i) yield return "+ " + Show(i, Lines[i]);
            if (end < Lines.Count) yield return "  " + Show(end, Lines[end]);
        }

        private static bool Same(HostLine a, HostLine b) { return a.Text == b.Text && a.End == b.End; }

        private static string Show(int index, HostLine line)
        {
            string ending = line.End == "" ? "конец" : line.End == "\r\n" ? "CRLF" : line.End == "\n" ? "LF" : "CR";
            return (index + 1) + "  " + UiText.Visible(line.Text.Replace("\t", "[Tab]")) + " [" + ending + "]";
        }

        internal byte[] Bytes()
        {
            string text = Text;
            var body = encoding.GetBytes(text);
            if (encoding.GetString(body) != text || text.IndexOf('\0') >= 0)
                throw new InvalidDataException("Нельзя сохранить текст в исходной кодировке без потерь.");
            return preamble.Concat(body).ToArray();
        }

        internal List<HostEntry> Analyze()
        {
            var entries = Lines.Select((line, i) => HostEntry.Parse(line.Text, i + 1)).Where(r => r != null).ToList();
            var active = entries.Where(r => r.Valid && !r.Disabled)
                .SelectMany(r => r.Names.Select(n => new { Name = HostEntry.Normalize(n), Row = r }));
            foreach (var group in active.GroupBy(x => x.Name))
            {
                var addresses = group.GroupBy(x => IPAddress.Parse(x.Row.Ip)).ToList();
                foreach (var address in addresses)
                {
                    bool repeated = address.Count() > 1;
                    foreach (var item in address)
                    {
                        if (repeated) item.Row.Mark("повтор");
                        if (addresses.Count > 1) item.Row.Mark("разные IP");
                    }
                }
            }
            return entries;
        }
    }
}

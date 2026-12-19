using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SisyaTools
{
    internal enum Ink { Normal, Label, Accent, Selected, Warning, Error, Success }

    internal static class UiText
    {
        // Only the displayed copy is escaped. Never feed a formatted row back to Windows.
        internal static string Visible(string text)
        {
            if (String.IsNullOrEmpty(text)) return "";
            var output = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; ++i)
            {
                char c = text[i];
                if (Char.IsSurrogatePair(text, i))
                {
                    output.Append(c).Append(text[++i]);
                    continue;
                }
                var category = Char.GetUnicodeCategory(c);
                if (Char.IsControl(c) || Char.IsSurrogate(c) || category == UnicodeCategory.Format ||
                    category == UnicodeCategory.LineSeparator || category == UnicodeCategory.ParagraphSeparator)
                    output.Append("[U+").Append(((int)c).ToString("X4")).Append(']');
                else output.Append(c);
            }
            return output.ToString();
        }

        private static int Count(string text, int start, int width)
        {
            int end = Math.Min(text.Length, start + width);
            if (end == text.Length) return end - start;
            while (end > start && (Char.IsSurrogatePair(text, end - 1) ||
                Char.GetUnicodeCategory(text, end) == UnicodeCategory.NonSpacingMark)) --end;
            return end - start;
        }

        internal static string Fit(string text, int width)
        {
            if (width <= 0) return "";
            if (text.Length <= width) return text;
            if (width <= 3) return new string('.', width);
            return text.Substring(0, Count(text, 0, width - 3)) + "...";
        }

        internal static IEnumerable<string> Wrap(string text, int width, bool words = false)
        {
            if (width < 2) throw new ArgumentOutOfRangeException("width");
            if (text.Length == 0) yield return "";
            for (int i = 0; i < text.Length;)
            {
                int count = Count(text, i, width);
                // Even a cluster longer than a whole row must make progress.
                if (count == 0) count = Char.IsSurrogatePair(text, i) ? 2 : 1;
                if (words && i + count < text.Length && text[i + count] != ' ')
                {
                    int space = text.LastIndexOf(' ', i + count - 1, count);
                    if (space > i) count = space + 1 - i;
                }
                yield return text.Substring(i, count);
                i += count;
            }
        }

        internal static string CheckBox(bool value) { return value ? "[X] " : "[ ] "; }
    }

    internal sealed class UiLine
    {
        internal readonly List<KeyValuePair<Ink, string>> Parts = new List<KeyValuePair<Ink, string>>();
        internal int Length { get; private set; }

        internal UiLine(string text = "", Ink ink = Ink.Normal) { Add(text, ink); }

        internal UiLine Add(string text, Ink ink = Ink.Normal)
        {
            if (!String.IsNullOrEmpty(text))
            {
                Parts.Add(new KeyValuePair<Ink, string>(ink, text));
                Length += text.Length;
            }
            return this;
        }

        internal UiLine Column(int position, UiLine next)
        {
            if (position > Length) Add(new string(' ', position - Length));
            foreach (var part in next.Parts) Add(part.Value, part.Key);
            return this;
        }

        internal static UiLine Hint(string key, string label)
        {
            return new UiLine("[" + key + "]", Ink.Accent).Add(" " + label);
        }

        internal static UiLine Choice(string key, string label, bool selected, int width)
        {
            string prefix = (selected ? "> " : "  ") + "[" + key + "] ";
            string text = UiText.Fit(label, width - prefix.Length);
            if (selected) return new UiLine((prefix + text).PadRight(width), Ink.Selected);
            return new UiLine(prefix, Ink.Accent).Add(text);
        }

        internal static IEnumerable<UiLine> Field(string label, string value, int indent, int width)
        {
            string name = UiText.Fit(label, indent - 2).PadRight(indent);
            foreach (string part in UiText.Wrap(UiText.Visible(value), width - indent))
            {
                yield return new UiLine(name, Ink.Label).Add(part);
                name = new string(' ', indent);
            }
        }

        public override string ToString()
        {
            var text = new StringBuilder(Length);
            foreach (var part in Parts) text.Append(part.Value);
            return text.ToString();
        }
    }

    // Height and width come from the caller so the exact layout is testable without a console.
    internal sealed class UiPage
    {
        internal readonly int Width, Height, Margin;
        internal readonly List<UiLine> Rows = new List<UiLine>();
        internal int CursorRow = -1;
        internal int CursorColumn;
        internal bool TooSmall { get; private set; }

        internal UiPage(int columns, int height)
        {
            Margin = columns >= 70 ? 2 : columns >= 32 ? 1 : 0;
            Width = Math.Max(0, columns - Math.Max(1, Margin * 2));
            Height = Math.Max(0, height);
        }

        internal void Header(string title, bool version = false)
        {
            string path = "SisyaTools" + (version ? " " + Program.DisplayVersion : "") + "  /  " + title;
            if (path.Length > Width) path = title.Substring(title.LastIndexOf('/') + 1).Trim();
            Rows.Add(new UiLine(UiText.Fit(path, Width), Ink.Accent));
            Rows.Add(Rule());
        }

        internal UiLine Rule() { return new UiLine(new string('-', Width), Ink.Label); }

        internal UiPage Finish(List<UiLine> footer)
        {
            if (Rows.Count + 1 + footer.Count > Height || Rows.Exists(row => row.Length > Width) ||
                footer.Exists(row => row.Length > Width)) return ResizeNotice();
            PadTo(Height - footer.Count);
            Rows.AddRange(footer);
            return this;
        }

        // A shortcut and its label move together. Reserve the entire footer before paging data.
        internal List<UiLine> Footer(IEnumerable<UiLine> hints, string escape = "Назад")
        {
            var result = new List<UiLine> { Rule() };
            var row = new UiLine();
            int gap = Width >= 70 ? 4 : 2;
            var back = UiLine.Hint("Esc", escape);
            var items = new List<UiLine>(hints);
            for (int i = 0; i < items.Count; ++i)
            {
                var hint = items[i];
                int needed = hint.Length;
                if (i == items.Count - 1 && needed + gap + back.Length <= Width)
                    needed += gap + back.Length;
                if (row.Length > 0 && row.Length + gap + needed > Width)
                {
                    result.Add(row);
                    row = new UiLine();
                }
                row.Column(row.Length == 0 ? 0 : row.Length + gap, hint);
            }
            if (row.Length > 0 && row.Length + gap + back.Length > Width)
            {
                result.Add(row);
                row = new UiLine();
            }
            result.Add(row.Column(Width - back.Length, back));
            return result;
        }

        internal void PadTo(int position)
        {
            while (Rows.Count < position) Rows.Add(new UiLine());
        }

        internal UiPage ResizeNotice(string escape = "Назад")
        {
            Rows.Clear();
            CursorRow = -1;
            TooSmall = true;
            if (Height > 0) Rows.Add(new UiLine(UiText.Fit("Увеличьте окно", Width), Ink.Warning));
            if (Height > 1) Rows.Add(new UiLine(UiText.Fit(escape == null ? "Подождите..." : "[Esc] " + escape, Width), Ink.Accent));
            return this;
        }
    }
}

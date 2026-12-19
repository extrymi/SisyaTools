using System;
using System.Collections.Generic;
using System.Text;

namespace SisyaTools
{
    internal sealed class UiField
    {
        private readonly string title, label;
        private readonly int limit;
        private readonly StringBuilder buffer;
        private int position;
        private bool path;

        internal static UiField FilePath()
        {
            // 32000 path characters plus the two optional outer quotes.
            return new UiField("Файлы и папки",
                "Вставьте один полный путь. Пустая строка возвращает в меню.", "", 32002) { path = true };
        }

        internal bool Invalid { get; private set; }
        internal string Value { get { return buffer.ToString(); } }

        internal UiField(string title, string label, string initial, int limit)
        {
            this.title = title;
            this.label = label;
            this.limit = limit;
            buffer = new StringBuilder(initial);
            position = buffer.Length;
        }

        internal static string Window(string text, int position, int width, out int cursor)
        {
            string left = UiText.Visible(text.Substring(0, position));
            int start = Math.Max(0, left.Length - width + 1);
            if (start > 0 && Char.IsLowSurrogate(left[start])) ++start;
            cursor = left.Length - start;
            string right = UiText.Visible(text.Substring(position));
            int length = Math.Min(width - cursor, right.Length);
            if (length > 0 && Char.IsSurrogatePair(right, length - 1)) --length;
            return left.Substring(start) + right.Substring(0, length);
        }

        internal UiPage Layout(int width, int height)
        {
            var page = new UiPage(width, height);
            if (page.Width < 30) return page.ResizeNotice();
            page.Header(title);
            page.Rows.Add(new UiLine());
            foreach (string part in UiText.Wrap(UiText.Visible(label), page.Width, true))
                page.Rows.Add(new UiLine(part));
            page.Rows.Add(new UiLine());
            int first = Math.Max(0, position - page.Width);
            int length = Math.Min(buffer.Length - first, page.Width * 2);
            string partText = Window(buffer.ToString(first, length), position - first, page.Width - 4, out page.CursorColumn);
            page.CursorColumn += 2;
            page.CursorRow = page.Rows.Count;
            page.Rows.Add(new UiLine("[ ", Ink.Accent).Add(partText.PadRight(page.Width - 4)).Add(" ]", Ink.Accent));
            var hints = new List<UiLine>();
            if (!Invalid) hints.Add(UiLine.Hint("Enter", path ? "Проверить" : "Принять"));
            else
            {
                page.Rows.Add(new UiLine());
                page.Rows.Add(new UiLine(path ? "[!] Путь отклонён. Введите заново." : "[!] Слишком длинное значение.", Ink.Warning));
            }
            if (!path) hints.Add(UiLine.Hint("Ctrl+U", "Очистить"));
            return page.Finish(page.Footer(hints, "Отменить"));
        }

        private int Unit(int start)
        {
            return start + 1 < buffer.Length && Char.IsSurrogatePair(buffer[start], buffer[start + 1]) ? 2 : 1;
        }

        internal void Edit(ConsoleKey key, char c)
        {
            if (path && c != '\0' && key != ConsoleKey.Backspace && Char.IsControl(c))
            {
                Invalid = true;
                return;
            }
            if (c == '\u0015') { buffer.Clear(); position = 0; Invalid = false; return; }
            // Consume the remainder of an oversized paste here until explicit clearing or cancellation.
            if (Invalid) return;
            if (key == ConsoleKey.Home) position = 0;
            else if (key == ConsoleKey.End) position = buffer.Length;
            else if (key == ConsoleKey.LeftArrow || key == ConsoleKey.Backspace)
            {
                if (position == 0) return;
                int length = position > 1 ? Unit(position - 2) : 1;
                position -= length;
                if (key == ConsoleKey.Backspace) buffer.Remove(position, length);
            }
            else if (key == ConsoleKey.RightArrow)
            {
                if (position < buffer.Length) position += Unit(position);
            }
            else if (key == ConsoleKey.Delete)
            {
                if (position < buffer.Length) buffer.Remove(position, Unit(position));
            }
            else if (!Char.IsControl(c))
            {
                if (buffer.Length >= limit) { Invalid = true; return; }
                buffer.Insert(position++, c);
            }
        }

        internal string Read()
        {
            for (;;)
            {
                int width = Console.WindowWidth, height = Console.WindowHeight;
                var key = UiConsole.ReadInput(Layout);
                // Batch paste events, but never return a prefix of a rejected path.
                int remaining = 128;
                do
                {
                    if (key.Key == ConsoleKey.Escape) return null;
                    if (key.Key == ConsoleKey.Enter || (path && (key.KeyChar == '\r' || key.KeyChar == '\n')))
                    {
                        if (path && Invalid)
                            throw new InvalidOperationException("Путь слишком длинный или содержит управляющие символы. Введите заново.");
                        if (!Invalid && !Layout(Console.WindowWidth, Console.WindowHeight).TooSmall) return Value;
                        break;
                    }
                    for (int i = 0; i < key.Repeat; ++i) Edit(key.Key, key.KeyChar);
                } while (path && --remaining > 0 && width == Console.WindowWidth && height == Console.WindowHeight &&
                    UiConsole.TryKey(true, out key));
            }
        }
    }
}

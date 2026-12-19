using System;
using System.Collections.Generic;

namespace SisyaTools
{
    internal sealed class UiReport
    {
        private readonly string title;
        private readonly List<string> lines = new List<string>();
        private readonly List<UiLine> hints;
        private readonly string prompt;
        private readonly ConsoleKey confirmKey;
        private readonly string enterLabel, escapeLabel;
        private readonly List<Ink> inks = new List<Ink>();
        private readonly List<int> starts = new List<int>();
        private readonly List<string> rows = new List<string>();
        private int offset, size, previousWidth;
        internal int InitialLine;
        private int Total { get { return rows.Count; } }
        private bool readable;

        internal UiReport(string title, IEnumerable<string> lines, params UiLine[] hints)
        {
            this.title = title;
            this.hints = new List<UiLine>(hints);
            foreach (string line in lines)
                foreach (string part in (line ?? "").Replace("\r\n", "\n").Split('\n'))
                    this.lines.Add(UiText.Visible(part));
        }

        internal UiReport(string title, IEnumerable<string> lines, string question, bool save,
            string enterLabel = "Применить", string escapeLabel = "К редактированию")
            : this(title, lines)
        {
            prompt = UiText.Visible(question);
            this.enterLabel = enterLabel;
            this.escapeLabel = escapeLabel;
            confirmKey = save ? ConsoleKey.Enter : ConsoleKey.F9;
        }

        private UiReport(string title, IEnumerable<string> lines, string question)
            : this(title, lines, question, false)
        {
            confirmKey = ConsoleKey.F10;
        }

        internal static UiReport Restart(string title, params string[] lines)
        {
            return new UiReport(title, lines, "Сохраните открытые документы. Перезагрузить ПК сейчас?");
        }

        internal void Hint(string key, string label) { hints.Add(UiLine.Hint(key, label)); }

        internal static void Show(string title, params string[] lines)
        {
            new UiReport(title, lines, UiLine.Hint("Enter", "Вернуться")).Read();
        }

        internal bool Last { get { return offset + size >= Total; } }

        private void Reflow(int width)
        {
            if (previousWidth == width) return;
            int anchor = offset < starts.Count ? starts[offset] : 0;
            if (previousWidth == 0 && InitialLine > 0)
                for (int i = 0; i < Math.Min(InitialLine, lines.Count); ++i) anchor += lines[i].Length + 1;
            previousWidth = width;
            rows.Clear();
            starts.Clear();
            inks.Clear();
            int position = 0;
            foreach (string line in lines)
            {
                Ink ink = line.StartsWith("Пропуск") || line.StartsWith("[!]") ? Ink.Warning :
                    line.StartsWith("[Ошибка]") ? Ink.Error : line.StartsWith("[OK]") ? Ink.Success : Ink.Normal;
                foreach (string part in UiText.Wrap(line, width, true))
                {
                    starts.Add(position);
                    rows.Add(part);
                    inks.Add(ink);
                    position += part.Length;
                }
                ++position;
            }
            // Keep the first visible character in reports. Never skip unread targets in a confirmation.
            int index = starts.BinarySearch(anchor);
            offset = prompt != null ? 0 : index >= 0 ? index : Math.Max(0, ~index - 1);
        }

        internal UiPage Layout(int width, int height)
        {
            readable = false;
            var page = new UiPage(width, height);
            if (page.Width < 32) return page.ResizeNotice();
            page.Header(title);
            if (height >= 18) page.Rows.Add(new UiLine());
            bool atEnd = prompt == null && offset > 0 && Last;
            Reflow(page.Width);
            var footer = page.Footer(hints);
            if (prompt != null)
            {
                var confirm = new List<UiLine>(hints) {
                    confirmKey == ConsoleKey.Enter ? UiLine.Hint("Enter", enterLabel) :
                    confirmKey == ConsoleKey.F10 ? UiLine.Hint("F10", "Перезагрузить") : UiLine.Hint("F9", "Подтвердить")
                };
                var final = page.Footer(confirm, confirmKey == ConsoleKey.Enter ? escapeLabel :
                    confirmKey == ConsoleKey.F10 ? "Позже" : "Отменить");
                var more = page.Footer(new List<UiLine>(hints) { UiLine.Hint("Enter", "Дальше") }, "Отменить");
                var warning = new List<UiLine>();
                foreach (var part in UiText.Wrap(prompt, page.Width, true)) warning.Add(new UiLine(part, Ink.Warning));
                size = height - page.Rows.Count - Math.Max(final.Count, more.Count) - warning.Count - 2;
                if (size < 1) return page.ResizeNotice();
                footer = Last ? final : more;
                footer.Insert(0, new UiLine());
                footer.InsertRange(0, warning);
            }
            else
            {
                size = height - page.Rows.Count - footer.Count - 1;
                if (Total > size)
                {
                    var all = new List<UiLine>(hints) { UiLine.Hint("PgUp/PgDn", "Листать") };
                    footer = page.Footer(all);
                    size = height - page.Rows.Count - footer.Count - 1;
                }
                if (size < 1) return page.ResizeNotice();
                offset = Math.Max(0, atEnd ? Total - size : Math.Min(offset, Total - size));
            }
            if (Total > size)
            {
                string number = (offset + 1) + "-" + Math.Min(Total, offset + size) + "/" + Total;
                if (page.Rows[0].Length + 2 + number.Length <= page.Width)
                    page.Rows[0].Column(page.Width - number.Length, new UiLine(number, Ink.Label));
            }
            for (int i = offset; i < Math.Min(Total, offset + size); ++i) page.Rows.Add(new UiLine(rows[i], inks[i]));
            page.Finish(footer);
            readable = !page.TooSmall;
            return page;
        }

        internal bool Scroll(ConsoleKey key)
        {
            if (key == ConsoleKey.PageUp) offset = Math.Max(0, offset - size);
            else if ((prompt == null && key == ConsoleKey.PageDown) || (prompt != null && !Last && key == ConsoleKey.Enter))
            {
                if (!Last) offset += size;
            }
            else if (key == ConsoleKey.Home) offset = 0;
            else if (key == ConsoleKey.End && prompt == null) offset = Math.Max(0, Total - size);
            else if (key == ConsoleKey.UpArrow && prompt == null) offset = Math.Max(0, offset - 1);
            else if (key == ConsoleKey.DownArrow && prompt == null) offset = Math.Min(Math.Max(0, Total - size), offset + 1);
            else return false;
            return true;
        }

        internal ConsoleKey Read()
        {
            for (;;)
            {
                var key = UiConsole.Read(Layout);
                if (!Scroll(key)) return key;
            }
        }

        internal bool Confirm() { return Accept(Read()); }

        internal bool Accept(ConsoleKey key)
        {
            return readable && prompt != null && Last && key == confirmKey;
        }
    }
}

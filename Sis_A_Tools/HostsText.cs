using System;

namespace SisyaTools
{
    internal sealed class HostsText
    {
        private readonly HostsDocument draft;
        internal int Row { get; private set; }
        internal int Column { get; private set; }

        internal HostsText(HostsDocument draft, int line)
        {
            this.draft = draft;
            Row = Math.Max(0, Math.Min(draft.Lines.Count - 1, line - 1));
        }

        private int pageSize;

        private static bool InsidePair(string text, int column)
        {
            return column > 0 && column < text.Length && Char.IsSurrogatePair(text, column - 1);
        }

        private static string Display(string text)
        {
            return UiText.Visible(text.Replace("\t", "[Tab]"));
        }

        internal UiPage Layout(int width, int height)
        {
            var page = new UiPage(width, height);
            if (page.Width < 30) return page.ResizeNotice();
            page.Header("hosts / Текст");
            var lines = draft.Lines;
            page.Rows.Add(new UiLine("Строка " + (Row + 1) + "   Столбец " + (Column + 1), Ink.Label));
            page.Rows.Add(new UiLine());
            var footer = page.Footer(new[] { UiLine.Hint("F4", "К списку"), UiLine.Hint("F10", "Сохранить") }, "К списку");
            pageSize = height - page.Rows.Count - footer.Count - 1;
            if (pageSize < 1) return page.ResizeNotice();

            int first = Math.Max(0, Math.Min(lines.Count - pageSize, Row - pageSize / 2));
            int digits = lines.Count.ToString().Length;
            int space = page.Width - digits - 4;
            string active = lines[Row].Text;
            // Keep the character under the caret outside the trailing omission marker.
            int limit = Column == active.Length ? space : space - 10;
            int left = Math.Max(0, Column - limit + 1);
            if (InsidePair(active, left)) --left;
            int caret = Display(active.Substring(left, Column - left)).Length;
            while (caret >= limit)
            {
                int unit = InsidePair(active, left + 1) ? 2 : 1;
                caret -= Display(active.Substring(left, unit)).Length;
                left += unit;
            }
            for (int i = first; i < Math.Min(lines.Count, first + pageSize); ++i)
            {
                string text = lines[i].Text;
                int start = Math.Min(text.Length, left);
                if (InsidePair(text, start)) --start;
                int length = Math.Min(space + 1, text.Length - start);
                if (InsidePair(text, start + length)) ++length;
                string prefix = (i == Row ? "> " : "  ") + (i + 1).ToString().PadLeft(digits) + (start == 0 ? "  " : " <");
                string value = Display(text.Substring(start, length));
                if (i == Row)
                {
                    page.CursorRow = page.Rows.Count;
                    page.CursorColumn = prefix.Length + caret;
                }
                page.Rows.Add(new UiLine(prefix, i == Row ? Ink.Accent : Ink.Label)
                    .Add(UiText.Fit(value, space)));
            }
            return page.Finish(footer);
        }

        internal void Input(UiKey key)
        {
            for (int i = 0; i < key.Repeat; ++i) Key(key.Key, key.KeyChar, Math.Max(1, pageSize));
        }

        private void Join()
        {
            var lines = draft.Lines;
            if (Row + 1 >= lines.Count) return;
            lines[Row].Text += lines[Row + 1].Text;
            lines[Row].End = lines[Row + 1].End;
            lines.RemoveAt(Row + 1);
        }

        internal void Key(ConsoleKey key, char value, int page)
        {
            var lines = draft.Lines;
            HostLine line = lines[Row];
            switch (key)
            {
                case ConsoleKey.Home: Column = 0; break;
                case ConsoleKey.End: Column = line.Text.Length; break;
                case ConsoleKey.LeftArrow:
                    if (Column > 0) Column -= InsidePair(line.Text, Column - 1) ? 2 : 1;
                    else if (Row > 0) Column = lines[--Row].Text.Length;
                    break;
                case ConsoleKey.RightArrow:
                    if (Column < line.Text.Length) Column += InsidePair(line.Text, Column + 1) ? 2 : 1;
                    else if (Row + 1 < lines.Count) { ++Row; Column = 0; }
                    break;
                case ConsoleKey.UpArrow: case ConsoleKey.PageUp:
                    Row = Math.Max(0, Row - (key == ConsoleKey.UpArrow ? 1 : page)); break;
                case ConsoleKey.DownArrow: case ConsoleKey.PageDown:
                    Row = Math.Min(lines.Count - 1, Row + (key == ConsoleKey.DownArrow ? 1 : page)); break;
                case ConsoleKey.Backspace:
                    if (Column > 0)
                    {
                        int length = InsidePair(line.Text, Column - 1) ? 2 : 1;
                        Column -= length;
                        line.Text = line.Text.Remove(Column, length);
                    }
                    else if (Row > 0) { Column = lines[--Row].Text.Length; Join(); }
                    break;
                case ConsoleKey.Delete:
                    if (Column < line.Text.Length) line.Text = line.Text.Remove(Column, InsidePair(line.Text, Column + 1) ? 2 : 1);
                    else Join();
                    break;
                case ConsoleKey.Enter:
                    lines.Insert(Row + 1, new HostLine(line.Text.Substring(Column), line.End));
                    line.Text = line.Text.Substring(0, Column);
                    line.End = draft.Newline;
                    ++Row;
                    Column = 0;
                    break;
                default:
                    if (value == '\t' || !Char.IsControl(value)) line.Text = line.Text.Insert(Column++, value.ToString());
                    break;
            }
            Column = Math.Min(Column, lines[Row].Text.Length);
            if (InsidePair(lines[Row].Text, Column)) --Column;
        }
    }

    internal sealed partial class Menu
    {
        private static int FreeText(HostsFile file, NetworkCommands commands, int line)
        {
            var editor = new HostsText(file.Draft, line);
            for (;;)
            {
                var key = UiConsole.ReadInput(editor.Layout);
                int remaining = 128;
                do
                {
                    if (key.Key == ConsoleKey.Escape || key.Key == ConsoleKey.F4) return editor.Row + 1;
                    if (key.Key == ConsoleKey.F10)
                    {
                        if (!editor.Layout(Console.WindowWidth, Console.WindowHeight).TooSmall) SaveHosts(file, commands);
                        break;
                    }
                    editor.Input(key);
                } while (--remaining > 0 && UiConsole.TryKey(true, out key));
            }
        }
    }
}

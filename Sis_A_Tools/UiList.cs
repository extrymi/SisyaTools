using System;
using System.Collections.Generic;

namespace SisyaTools
{
    internal sealed class UiList
    {
        private readonly string title;
        private readonly int count, index;
        private readonly Func<int, int, string> label;
        internal Func<int, string> Heading;
        internal readonly List<UiLine> Hints = new List<UiLine>();
        internal readonly List<string> Context = new List<string>();
        internal readonly List<string> Notes = new List<string>();
        internal string Empty = "Нет записей.";
        internal int PageSize { get; private set; }

        internal UiList(string title, int count, int index, Func<int, string> label)
            : this(title, count, index, (i, width) => label(i)) { }

        internal UiList(string title, int count, int index, Func<int, int, string> label)
        {
            this.title = title;
            this.count = count;
            this.index = index;
            this.label = label;
        }

        internal UiPage Layout(int width, int height)
        {
            var page = new UiPage(width, height);
            if (page.Width < 30) return page.ResizeNotice();
            page.Header(title);
            if (height >= 20) page.Rows.Add(new UiLine());
            foreach (string text in Context)
                page.Rows.Add(new UiLine(UiText.Fit(UiText.Visible(text), page.Width), Ink.Accent));
            string heading = Heading == null ? "" : Heading(page.Width - 2);
            if (heading.Length > 0) page.Rows.Add(new UiLine("  " + heading, Ink.Label));
            else if (Context.Count > 0) page.Rows.Add(new UiLine());
            var footer = page.Footer(Hints);
            var notes = new List<UiLine>();
            if (Notes.Count != 0) notes.Add(new UiLine());
            foreach (string text in Notes)
            {
                string value = UiText.Visible(text);
                bool warn = value.StartsWith("[!]");
                if (warn || value.StartsWith("[OK]"))
                {
                    foreach (string part in UiText.Wrap(value, page.Width, true))
                        notes.Add(new UiLine(part, warn ? Ink.Warning : Ink.Success));
                }
                else notes.Add(new UiLine(UiText.Fit(value, page.Width), Ink.Label));
            }
            PageSize = height - page.Rows.Count - footer.Count - notes.Count - 1;
            if (count > PageSize)
            {
                var all = new List<UiLine>(Hints) { UiLine.Hint("PgUp/PgDn", "Листать") };
                footer = page.Footer(all);
                PageSize = height - page.Rows.Count - footer.Count - notes.Count - 1;
            }
            if (PageSize < 1) return page.ResizeNotice();
            if (count == 0) page.Rows.Add(new UiLine(UiText.Fit(Empty, page.Width), Ink.Label));
            else
            {
                string position = (index + 1) + "/" + count;
                if (page.Rows[0].Length + position.Length + 2 <= page.Width)
                    page.Rows[0].Column(page.Width - position.Length, new UiLine(position, Ink.Label));
                int start = index / PageSize * PageSize;
                for (int i = start; i < Math.Min(count, start + PageSize); ++i)
                {
                    string value = UiText.Fit(UiText.Visible(label(i, page.Width - 2)), page.Width - 2);
                    page.Rows.Add(i == index ? new UiLine(("> " + value).PadRight(page.Width), Ink.Selected)
                        : new UiLine("  " + value));
                }
            }
            page.PadTo(height - footer.Count - notes.Count - 1);
            page.Rows.AddRange(notes);
            return page.Finish(footer);
        }

        internal ConsoleKey Read() { return UiConsole.Read(Layout); }
    }
}

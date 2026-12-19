using System;
using System.Collections.Generic;

namespace SisyaTools
{
    // One column of numbered commands. Reflow uses only the supplied display values.
    internal sealed class UiForm
    {
        private readonly string title;
        private readonly UiMenu actions = new UiMenu();
        internal readonly List<string> Context = new List<string>();
        internal readonly List<string> Notes = new List<string>();
        internal readonly List<UiLine> Hints = new List<UiLine>();
        internal readonly List<string> Details = new List<string>();

        internal UiForm(string title, string enter)
        {
            this.title = title;
            Hints.Add(UiLine.Hint("Enter", enter));
        }

        internal void Add(int number, string text)
        {
            actions.Add(number, UiText.Visible(text));
        }

        internal void Select(int number) { actions.Select(number); }
        internal int Current { get { return actions.Current; } }

        internal UiPage Layout(int width, int height)
        {
            var page = new UiPage(width, height);
            if (page.Width < 30) return page.ResizeNotice();
            page.Header(title);
            if (height >= 20) page.Rows.Add(new UiLine());
            foreach (string value in Context)
                page.Rows.Add(new UiLine(UiText.Fit(UiText.Visible(value), page.Width), Ink.Accent));
            if (Context.Count > 0) page.Rows.Add(new UiLine());
            page.Rows.AddRange(actions.Rows(page.Width, actions.Count, "", ""));
            if (Notes.Count > 0) page.Rows.Add(new UiLine());
            foreach (string note in Notes)
            {
                bool warning = note.StartsWith("[!]");
                foreach (string line in UiText.Wrap(UiText.Visible(note), page.Width, true))
                    page.Rows.Add(new UiLine(line, warning ? Ink.Warning : Ink.Label));
            }
            var hints = new List<UiLine>(Hints);
            if (Details.Count > 0) hints.Add(UiLine.Hint("F3", "Сведения"));
            return page.Finish(page.Footer(hints));
        }

        internal int Input(ConsoleKey key)
        {
            int number = actions.Input(key);
            if (number >= 0) Select(number);
            return number;
        }

        internal int Read(ref int focus, out ConsoleKey key)
        {
            Select(focus);
            for (;;)
            {
                key = UiConsole.Read(Layout);
                int number = Input(key);
                focus = Current;
                if (number >= 0 || key == ConsoleKey.Escape) return number;
                if (key == ConsoleKey.F3 && Details.Count > 0)
                    UiReport.Show(title, Details.ToArray());
                else if (key >= ConsoleKey.F1 && key <= ConsoleKey.F12) return -1;
            }
        }
    }
}

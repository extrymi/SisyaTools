using System;
using System.Collections.Generic;

namespace SisyaTools
{
    internal sealed class MainView
    {
        internal const int Users = 1, Files = 2, OldProfiles = 3, Workgroup = 4, Network = 5, Retry = 6;

        private readonly UiMenu actions = new UiMenu();
        private readonly int split;
        private readonly List<string> errors;

        internal MainView(int count, int focus, List<string> errors)
        {
            this.errors = errors;
            actions.Add(Users, "Пользователи");
            actions.Add(Files, "Файлы и папки");
            actions.Add(OldProfiles, "Старые профили");
            split = actions.Count;
            actions.Add(Workgroup, "Выйти из домена в WORKGROUP");
            actions.Add(Network, "Сеть");
            if (count > 0) actions.Add(Retry, "Повторить очистку (" + count + ")");
            actions.Select(focus);
        }

        internal UiPage Layout(int width, int height)
        {
            var page = new UiPage(width, height);
            if (page.Width < 33) return page.ResizeNotice();
            page.Header("Главное меню", true);
            page.Rows.Add(new UiLine());
            page.Rows.AddRange(actions.Groups(page.Width, split, "Пользователи и файлы", "Система и сеть"));
            if (errors.Count != 0)
            {
                page.Rows.Add(new UiLine());
                page.Rows.Add(new UiLine("[!] Ошибка чтения очереди", Ink.Warning));
                page.Rows.Add(new UiLine(UiText.Fit(UiText.Visible(errors[0]), page.Width), Ink.Error));
            }
            var hints = new List<UiLine> { UiLine.Hint("Enter", "Открыть"), UiLine.Hint("F2", "Сменить администратора") };
            if (errors.Count > 0) hints.Add(UiLine.Hint("F3", "Ошибки очереди"));
            return page.Finish(page.Footer(hints, "Выход"));
        }

        internal int Input(ConsoleKey key) { return actions.Input(key); }
    }
}

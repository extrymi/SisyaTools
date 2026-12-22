using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace SisyaTools
{
    internal static partial class Tests
    {
        private static void UiChecks()
        {
            UiTemplateChecks();
            UiReviewChecks();
            UiResizeChecks();
            UiListChecks();
            UiMessageChecks();
            UiFieldChecks();
            UiUserChecks();
            UiDetailsChecks();
            UiGroupChecks();
            UiCardChecks();
            UiPasswordChecks();
            UiSaveFailureChecks();
            UiSessionChecks();
            UiBatchChecks();
            UiWarningWrapChecks();
            UiFileChecks();
            UiRetryChecks();
            UiOldChecks();
            UiWorkgroupChecks();
            UiAdapterChecks();
            UiIpChecks();
            UiDnsChecks();
            UiAdapterActionChecks();
            UiProxyListChecks();
            UiProxyFormChecks();
            UiResetChecks();
            UiStackChecks();
            UiAdvancedChecks();
            UiExternalChecks();
            UiDiagnosticFormChecks();
            UiDiagnosticResultChecks();
            UiLocalHostsChecks();
            UiHostFormChecks();
            UiHostsDiffChecks();
            UiHostsListChecks();
            UiHostsTextChecks();
            MenuNavigationChecks();
            MainViewChecks();
            var held = new System.Collections.Generic.HashSet<ConsoleKey>();
            foreach (var key in new[] { ConsoleKey.Enter, ConsoleKey.F9, ConsoleKey.F10, ConsoleKey.D6, ConsoleKey.Spacebar })
                Check(UiConsole.Press(held, key, true) && !UiConsole.Press(held, key, true) &&
                    !UiConsole.Press(held, key, false) && UiConsole.Press(held, key, true),
                    "held action needs a release " + key);
            Check(UiConsole.Press(held, ConsoleKey.UpArrow, true) && UiConsole.Press(held, ConsoleKey.UpArrow, true),
                "held arrow repeats");
            Check(!UiConsole.Press(held, ConsoleKey.Enter, true, true) &&
                !UiConsole.Press(held, ConsoleKey.D6, true, true) && UiConsole.Press(held, ConsoleKey.A, true, true) &&
                UiConsole.Press(held, ConsoleKey.A, true, true), "held transition suppressed, typing repeats");
            NetworkViewChecks();
            Check(UiConsole.LayoutValid(), "native console cells and rectangle");
            foreach (ConsoleColor bg in Enum.GetValues(typeof(ConsoleColor)))
                foreach (Ink ink in Enum.GetValues(typeof(Ink)))
                {
                    int color = UiConsole.Color(ink, bg);
                    if ((color >> 4) == (color & 15)) throw new Exception("invisible console text");
                }
            Check(UiConsole.Color(Ink.Accent, ConsoleColor.White) != UiConsole.Color(Ink.Accent, ConsoleColor.Black),
                "light and dark console colors");
            string original = "Ёж\t\u001b[0m\r\n\u202E";
            Check(UiText.Visible(original) == "Ёж[U+0009][U+001B][0m[U+000D][U+000A][U+202E]" &&
                original[2] == '\t', "visible controls only in the display copy");
            string mixed = "абв\U0002000Bе\u0308ж";
            foreach (int width in new[] { 2, 4, 6, 8 })
            {
                var parts = UiText.Wrap(mixed, width).ToArray();
                Check(String.Concat(parts) == mixed && parts.All(s => s.Length <= width &&
                    !Char.IsLowSurrogate(s[0]) && !Char.IsHighSurrogate(s[s.Length - 1]) && s[0] != '\u0308'),
                    "safe row boundary " + width);
            }
            Check(UiText.Fit(mixed, 7) == "абв..." && UiText.Fit(mixed, 2) == "..", "safe ASCII omission");
            Check(UiText.CheckBox(true) == "[X] " && UiText.CheckBox(false) == "[ ] ", "separate check marks");
            var fields = UiLine.Field("Поле", "0123456789", 8, 14).Select(l => l.ToString()).ToArray();
            Check(fields.SequenceEqual(new[] { "Поле    012345", "        6789" }), "field continuations align");
            foreach (int width in new[] { 40, 80, 120 })
            {
                var page = new UiPage(width, 25);
                page.Header("Сеть  /  Настройки подключения  /  Сводка");
                var footer = page.Footer(new[] { UiLine.Hint("F4", "Выбор адаптера"), UiLine.Hint("F5", "Обновить") });
                Check(page.Rows[0].ToString().EndsWith("Сводка") && footer.All(l => l.Length <= page.Width) &&
                    footer.Any(l => l.ToString().Contains("[F4] Выбор адаптера")) &&
                    footer.Last().ToString().EndsWith("[Esc] Назад") && footer.Last().Length + page.Margin < width,
                    "title and unbroken shortcuts " + width);
            }
            var tiny = new UiPage(1, 1).ResizeNotice();
            Check(tiny.TooSmall && tiny.Rows.Count == 1 && tiny.Rows[0].Length == 0, "avoid last cell");
        }

        private static void UiTemplateChecks()
        {
            // build.cmd and the portable suite run in the source root. Inspect literals, never user data.
            var tokens = new Regex(@"//[^\r\n]*|/\*[\s\S]*?\*/|@""(?:""""|[^""])*""|""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'");
            var decorative = new Regex(@"[\u00AB\u00B7\u00BB\u2010-\u2015\u201C-\u2027\u2116\u2190-\u2BFF\uD800-\uDBFF]");
            var escapes = new Regex(@"\\(?:u[0-9A-Fa-f]{4}|U[0-9A-Fa-f]{8}|x[0-9A-Fa-f]{1,4})");
            string[] files = Directory.GetFiles("Sis_A_Tools", "*.cs");
            foreach (string file in files)
            {
                string source = File.ReadAllText(file, new UTF8Encoding(false, true));
                foreach (Match token in tokens.Matches(source))
                {
                    if (token.Value[0] == '/') continue;
                    string value = token.Value;
                    if (value[0] != '@') value = escapes.Replace(value, match => {
                        int code = Convert.ToInt32(match.Value.Substring(2), 16);
                        return code <= 65535 ? ((char)code).ToString() : Char.ConvertFromUtf32(code);
                    });
                    if (decorative.IsMatch(value)) throw new Exception("Decorative character in " + file + " " + token.Value);
                }
            }
            Check(files.Any(f => Path.GetFileName(f) == "UiPage.cs") && decorative.IsMatch("\u2500") &&
                decorative.IsMatch("\u2192") && decorative.IsMatch("\U0001F600"), "ASCII decoration in product templates");
            const string data = "Ёж / Łódź 東京 • тест → конец";
            var report = new UiReport("Сведения", new[] { data });
            Check(PageText(report.Layout(80, 25)).Contains(data), "multilingual user data is not template decoration");
        }

        private static void UiReviewChecks()
        {
            var report = new UiReport("Проверка", new[] { "Первый", new string('я', 501), "Последний" },
                "Удалить без корзины?", false);
            Check(!report.Accept(ConsoleKey.F9) && report.Layout(22, 4).TooSmall && !report.Accept(ConsoleKey.F9),
                "hidden confirmation blocked");
            string first = PageText(report.Layout(40, 15));
            Check(first.Contains("Первый") && first.Contains("[Enter] Дальше") && !first.Contains("F9") &&
                !report.Accept(ConsoleKey.F9) && !report.Scroll(ConsoleKey.End), "no skipping targets");
            report.Scroll(ConsoleKey.Enter);
            Check(PageText(report.Layout(80, 15)).Contains("Первый"), "review restarts after reflow");
            for (int i = 0; i < 10 && !report.Last; ++i)
            {
                report.Scroll(ConsoleKey.Enter);
                report.Layout(80, 15);
            }
            string last = PageText(report.Layout(80, 15));
            Check(last.Contains("Последний") && last.Contains("[F9] Подтвердить") && last.Contains("Удалить без корзины?") &&
                !report.Accept(ConsoleKey.Enter) && !report.Accept(ConsoleKey.Escape) && report.Accept(ConsoleKey.F9),
                "only F9 after last page");
            Check(report.Layout(80, 6).TooSmall && !report.Accept(ConsoleKey.F9), "shrink before F9");
            var save = new UiReport("Сводка", new[] { "до -> после" }, "Сохранить?", true);
            Check(PageText(save.Layout(40, 25)).Contains("[Enter] Применить") && save.Accept(ConsoleKey.Enter) &&
                !save.Accept(ConsoleKey.F9) && !save.Accept(ConsoleKey.Escape), "save confirmation");
            var details = new UiReport("Сведения", Enumerable.Range(1, 200).Select(i => "Строка " + i));
            Check(PageText(details.Layout(40, 25)).Contains("[PgUp/PgDn]") && details.Scroll(ConsoleKey.End) &&
                PageText(details.Layout(40, 25)).Contains("Строка 200") && details.Scroll(ConsoleKey.Home) &&
                PageText(details.Layout(40, 25)).Contains("Строка 1\n"), "report first and last pages");
        }

        private static void UiResizeChecks()
        {
            var main = new MainView(3, 6, new System.Collections.Generic.List<string> { "Нет доступа" });
            var settings = new NetworkSettings { IPv6 = true, Dns = new[] { "192.0.2.1", "192.0.2.2" } };
            var network = new NetworkView(Cable("Ёж"), settings, null, "Отключён", 3);
            var review = new UiReport("Подтверждение", new[] { "Начало", new string('ё', 900), "Конец" },
                "Без корзины. Операцию нельзя отменить. Продолжить?", false);
            for (int width = 120; width >= 40; --width)
            {
                var home = main.Layout(width, 25);
                var view = network.Layout(width, 25);
                var warning = review.Layout(width, 25);
                foreach (var page in new[] { home, view, warning })
                    if (page.TooSmall || page.Rows.Count != 25 || page.Rows.Any(r => r.Length > page.Width))
                        throw new Exception("Invalid page at width " + width + " " + page.Rows[0]);
                string text = PageText(warning).Replace("\n", "");
                if (!PageText(home).Contains("> [6] Повторить очистку") ||
                    !PageText(view).Contains("> [3] Получать IP и DNS автоматически") ||
                    !text.Contains("Без корзины. Операцию нельзя отменить. Продолжить?") ||
                    !text.Contains("Начало") || !text.Contains("[Esc] Отменить") ||
                    review.Accept(ConsoleKey.F9) != text.Contains("Конец") || review.Accept(ConsoleKey.Enter))
                    throw new Exception("Selection or confirmation at width " + width);
            }
            Check(!review.Last && main.Input(ConsoleKey.Enter) == 6 && network.Input(ConsoleKey.Enter) == 3,
                "resizing from 120 to 40 preserves focus and blocks F9 when the target no longer fits");
        }

        private static void UiListChecks()
        {
            var empty = new UiList("Список", 0, 0, i => { throw new Exception("no item"); });
            Check(PageText(empty.Layout(40, 25)).Contains("Нет записей."), "empty list");
            var list = new UiList("Список", 100, 99, i => "Поле " + (i + 1) + "\t" + new string('ё', 121));
            list.Context.Add("Отмечено 0");
            list.Notes.Add("[!] Удаление недоступно. Запись защищена.");
            list.Hints.Add(UiLine.Hint("Enter", "Выбрать"));
            foreach (int width in new[] { 40, 80, 120 })
            {
                var page = list.Layout(width, 25);
                string text = PageText(page);
                Check(!page.TooSmall && page.Rows.Count == 25 && text.Contains("> Поле 100[U+0009]") &&
                    text.Contains("[PgUp/PgDn]") && text.EndsWith("[Esc] Назад") && text.Contains("Отмечено 0") &&
                    page.Rows.All(row => row.Length + page.Margin < width), "list last page " + width);
            }
            Check(list.Layout(40, 6).TooSmall, "no room for list and warning");
        }

        private static void UiMessageChecks()
        {
            foreach (int width in new[] { 40, 80, 120 })
            {
                string wait = PageText(UiConsole.Progress(width, 25, "Сеть", "Чтение...", false));
                string cancel = PageText(UiConsole.Progress(width, 25, "Сеть", "Проверка...", true));
                Check(wait.Contains("Подождите...") && !wait.Contains("Esc") && cancel.EndsWith("[Esc] Остановить"),
                    "only cancellable tasks offer Esc " + width);
                var longWait = UiConsole.Progress(width, 25, "Удаление", new string('я', 32000), false);
                Check(!longWait.TooSmall && PageText(longWait).Contains("Подождите...") &&
                    !PageText(longWait).Contains("Esc"), "long progress preserves actual actions " + width);
            }
            Check(!PageText(UiConsole.Progress(20, 6, "Запись", "Проверка", false)).Contains("Esc"),
                "small progress offers no false cancellation");
            var report = new UiReport("Результат", new[] { "[Ошибка] Причина", "[!] Проверьте", "[OK] Завершено" });
            var page = report.Layout(80, 25);
            Check(page.Rows[3].Parts[0].Key == Ink.Error && page.Rows[4].Parts[0].Key == Ink.Warning &&
                page.Rows[5].Parts[0].Key == Ink.Success, "outcome in words and color");
        }

        private static void UiFieldChecks()
        {
            var field = new UiField("Имя", "Введите имя", "АБВГ", 6);
            field.Edit(ConsoleKey.Home, '\0');
            field.Edit(ConsoleKey.RightArrow, '\0');
            field.Edit(ConsoleKey.Delete, '\0');
            field.Edit(ConsoleKey.X, 'Ж');
            field.Edit(ConsoleKey.End, '\0');
            field.Edit(ConsoleKey.Backspace, '\b');
            field.Edit(ConsoleKey.Spacebar, ' ');
            field.Edit(ConsoleKey.D6, '6');
            Check(field.Value == "АЖВ 6", "field keyboard and literal digits");
            field.Edit(ConsoleKey.X, 'я');
            field.Edit(ConsoleKey.X, 'я');
            Check(field.Invalid && !PageText(field.Layout(40, 25)).Contains("[Enter]"), "no acceptance of truncated paste");
            field.Edit(ConsoleKey.U, '\u0015');
            Check(!field.Invalid && field.Value == "", "explicit clearing");
            field = new UiField("Имя", "Логин", new string('ё', 120) + "\U0002000B", 512);
            int cursor = field.Layout(80, 25).CursorColumn;
            Check(field.Layout(40, 25).CursorColumn < cursor && field.Layout(80, 25).CursorColumn == cursor &&
                field.Value.Length == 122 && field.Layout(19, 3).CursorRow == -1, "resize retains field and cursor");
            field.Edit(ConsoleKey.Backspace, '\b');
            Check(field.Value.Length == 120, "backspace removes a whole UTF16 pair");
        }

        private static void UiUserChecks()
        {
            var f = new Fake();
            f.State.Sessions[2] = f.Student.Sid;
            f.State.Users.Add(f.Second);
            f.Student.FullName = "Иван Петров";
            f.Second.FullName = "Елена Сова";
            f.State.Profiles.Add(new Profile { Sid = f.Second.Sid, Path = @"D:\Users\Другая" });
            foreach (int width in new[] { 40, 80, 120 })
            {
                var page = Menu.UserList(f.State.Users, f.State, f.Marked, 3, null, null).Layout(width, 25);
                string text = PageText(page);
                Check(!page.TooSmall && text.Contains("> [ ] " + f.Second.Name) && text.Contains("  [X] " + f.Student.Name)
                    && text.Contains("[Пробел] Отметить на удаление") && text.Contains("[F8] Предпросмотр удаления") &&
                    text.Contains("[Ins] Создать") && !text.Contains("[F6]") && text.EndsWith("[Esc] Назад"),
                    "marks distinct from focus " + width);
                text = PageText(Menu.UserList(f.State.Users, f.State, f.Marked, 1, null, null).Layout(width, 25));
                Check(text.Contains("[F6] Завершить сеансы") && text.Contains("[Пробел] Снять отметку") &&
                    text.Contains("Отмечено на удаление 1"), "session commands " + width);
                Check(text.Contains("Полное имя   Иван Петров") && text.Contains("Профиль      " + PathA) &&
                    !text.Contains("[F9]"), "selected details in user list " + width);
                if (width >= 80)
                    Check(page.Rows.Any(r => r.ToString().Contains("Иван Петров") && r.ToString().Contains(PathA)) &&
                        page.Rows.Any(r => r.ToString().Contains("Елена Сова") && r.ToString().Contains(@"D:\Users\Другая")),
                        "every row shows the SID-bound profile " + width);
                text = PageText(Menu.UserList(f.State.Users, f.State, f.Marked, 0, null, null).Layout(width, 25));
                Check(!text.Contains("[F6]") && !text.Contains("[Пробел]") && text.Contains("Удаление недоступно"),
                    "operator protection " + width);
            }
            Check(f.Calls.Count == 0 && f.Marked.SetEquals(new[] { f.Student.Sid }), "layout has no side effects");
            f.Marked.Clear();
            f.Student.FullName = "Ёж\n" + new string('я', 220);
            var builtIn = new Account { Name = "Администратор", Sid = Prefix + "500", LocalOnly = true,
                Flags = Account.DisabledFlag, Admin = true };
            f.State.Users.Add(builtIn);
            var disabled = Menu.UserList(f.State.Users, f.State, f.Marked, 4, null, null).Layout(80, 25);
            Check(disabled.Rows.Any(r => r.ToString().Contains("> [ ] Администратор") &&
                r.ToString().TrimEnd().EndsWith("Отключён")) && PageText(disabled).Contains("Отключён, Встроенный"),
                "complete short status in table and all details below");
            f.P.Conflict = true;
            Check(PageText(Menu.UserList(f.State.Users, f.State, f.Marked, 1, null, null).Layout(80, 25))
                .Contains("Профиль      Конфликт (F3)"), "ambiguous profile path is not guessed");
            f.P.Conflict = false;
            f.P.Path += new string('ю', 260);
            var view = Menu.UserList(f.State.Users, f.State, f.Marked, 1, null, null);
            foreach (int width in new[] { 80, 40, 120 })
            {
                var resized = view.Layout(width, 25);
                string text = PageText(resized);
                Check(!resized.TooSmall && text.Contains("Ёж[U+000A]") && text.Contains("...") &&
                    !text.Contains("[F8]") && text.Contains("[F3]") && resized.Rows.All(r => r.Length <= resized.Width),
                    "long details stay on one row, F3 remains available " + width);
            }
        }

        private static void UiDetailsChecks()
        {
            var f = new Fake();
            f.State.Sessions[3] = f.Student.Sid;
            f.State.States[3] = 4;
            f.P.Loaded = true;
            f.P.Path += new string('ё', 700) + "Конец";
            f.Student.FullName = "Ёж\n[OK]";
            var lines = Menu.AccountInfo(f.Student, f.State, f.Marked, "Срок неизвестен", new[] { "Users", "Admins" });
            Check(lines.Any(l => l.Contains("Ёж[U+000A][OK]")) && f.Student.FullName == "Ёж\n[OK]",
                "account name cannot introduce a report row");
            Check(lines.Any(l => l.Contains("Admins, Users")) && lines.Any(l => l.Contains("3 отключён")) &&
                lines.Any(l => l.Contains(f.Student.Sid)) && !lines.Any(l => l.Contains(f.Admin.Sid)), "F3 scoped details");
            var report = new UiReport("Сведения", lines);
            Check(PageText(report.Layout(40, 25)).Contains("[PgUp/PgDn]") && report.Scroll(ConsoleKey.End) &&
                PageText(report.Layout(40, 25)).Contains("(загружен)") && f.Calls.Count == 0,
                "full long profile and no calls on scroll");
            lines = Menu.AccountInfo(f.Owner, f.State, f.Marked, "", new string[0]);
            Check(lines.Any(l => l.Contains("Удаление недоступно")) && lines.Any(l => l.Contains("Не создан")),
                "F3 explains protected account without profile");
        }

        private static void UiGroupChecks()
        {
            var f = new Fake();
            using (var d = new AccountDraft(f.State, null, TestGroups, new string[0]))
            {
                var names = TestGroups.Names.OrderBy(n => n).ToList();
                var view = Menu.GroupView(d, names, names.IndexOf("Admins"));
                foreach (int width in new[] { 40, 80, 120 })
                {
                    string text = PageText(view.Layout(width, 25));
                    Check(text.Contains("> [ ] Admins") && text.Contains("  [X] Users") &&
                        text.Contains("[Ins] Добавить по имени") && text.Contains("[Enter/Пробел] Изменить"),
                        "group selection and marks " + width);
                }
                Check(d.Groups.SetEquals(new[] { "Users" }) && f.Calls.Count == 0, "group list keeps draft");
            }
        }

        private static void UiCardChecks()
        {
            var host = new EditorHost();
            var state = host.Read();
            using (var d = host.OpenDraft(state, state.Users.Single(a => a.BuiltinAdmin)))
            {
                string text = PageText(Menu.CardView(d, "Дата неизвестна", Menu.Fields(d), 0).Layout(40, 25));
                Check(text.Contains("Профиль    Не создан") && text.Contains("Полное имя Нет"),
                    "builtin card shows missing profile and full name once");
            }
            using (var d = host.Open())
            {
                var fields = Menu.Fields(d);
                foreach (int width in new[] { 40, 80, 120 })
                {
                    var view = Menu.CardView(d, "Вход неизвестен", fields, 0);
                    string screen = PageText(view.Layout(width, 25));
                    Check(screen.Contains("> Логин") && screen.Contains("[F3] Подробности") &&
                        screen.Contains("[F10] Проверить изменения") && screen.Contains(d.Name), "card " + width);
                }
                fields[2].Edit();
                Check(d.Groups.Contains("Admins") && host.Calls.Count == 0 && !host.Groups.Contains("Admins"),
                    "only draft changes until confirmed");
                d.FullName = new string('ё', 257);
                try { d.Validate(d.Opened); throw new Exception("long full name"); }
                catch (AccountFieldError e) { Check(fields[1].Id == e.Field, "focus on invalid full name"); }
                d.Original.FullName = "Ёж\r\n[!]";
                d.FullName = "Ёж";
                Check(d.Changes().Any(l => l.Contains("Ёж[U+000D][U+000A][!] -> Ёж")) &&
                    d.Original.FullName == "Ёж\r\n[!]", "account preview escapes original full name");
            }
            host.Login = null;
            using (var d = host.Open())
            {
                var fields = Menu.Fields(d);
                var page = Menu.CardView(d, "", fields, 5).Layout(80, 25);
                Check(PageText(page).Contains("нужно указать") && PageText(page).Contains("Полное имя         Нет") &&
                    d.Name == "" && d.FullName == "", "new card placeholders stay out of draft");
                Check(PageText(page).Contains("> Новый пароль") && !PageText(page).Contains("[F3]") &&
                    PageText(page).Contains("[X] Бессрочный пароль"), "new card defaults");
            }
        }

        private static void UiPasswordChecks()
        {
            Check(CardInput.KeyboardLabel(1049, false) == "RU   Caps Lock выкл" &&
                CardInput.KeyboardLabel(1033, true) == "EN   CAPS LOCK ВКЛ",
                "password language and Caps Lock follow current Windows readings");
            Check(CardInput.KeyboardLabel(0, false).StartsWith("Язык см. в Windows") &&
                CardInput.KeyboardLabel(0, true).EndsWith("CAPS LOCK ВКЛ") &&
                CardInput.KeyboardLabel(0xffff, false).StartsWith("Язык см. в Windows"),
                "unavailable input language does not claim a layout");
            foreach (int width in new[] { 40, 80, 120 })
            {
                string first = PageText(CardInput.SecretPage(width, 25, false, "RU   CAPS LOCK ВКЛ", true, false));
                string second = PageText(CardInput.SecretPage(width, 25, true, "EN", false, false));
                string bad = PageText(CardInput.SecretPage(width, 25, true, "RU", false, true));
                Check(first.Contains("[ *** ]  Ввод скрыт") && first.Contains("RU   CAPS LOCK ВКЛ") &&
                    second.Contains("Повторите пароль") && second.Contains("Пусто") && !second.Contains("***") &&
                    bad.Contains("Ошибка ввода") && !bad.Contains("[Enter]") && bad.Contains("[Ctrl+U] Очистить"),
                    "secret status without length " + width);
            }
            using (var d = new EditorHost().Open())
            {
                var value = new System.Security.SecureString();
                foreach (char c in "Вымышленный42") value.AppendChar(c);
                d.SetPassword(value);
                var fields = Menu.Fields(d);
                string text = PageText(Menu.CardView(d, "", fields, 5).Layout(80, 25));
                Check(text.Contains("задан новый") && !text.Contains("Вымышленный42") &&
                    !String.Join(" ", d.Changes()).Contains("Вымышленный42"), "secret never passed to preview");
            }
        }

        private static void UiSaveFailureChecks()
        {
            var admin = new EditorHost { Backup = false };
            admin.Groups.Add("Admins");
            using (var d = admin.Open())
            {
                d.NoChange = true;
                d.SetPassword(new System.Security.SecureString());
                Plan previous;
                Reject<AccountFieldError>(() => AccountWriter.Prepare(admin, d, out previous),
                    "last administrator permission denied before preview");
                admin.Backup = true;
                var prepared = AccountWriter.Prepare(admin, d, out previous);
                admin.Backup = false;
                Reject<AccountFieldError>(prepared.Save, "administrator lost after preview before password reset");
                Check(admin.Calls.Count == 0 && d.Changes().Any(l => l.Contains("Пароль изменится до изменения прав")),
                    "no partial password reset when administrator backup is missing");
                d.NoChange = false;
                new AccountWriter(admin, d).Save();
                Check(admin.Calls.SequenceEqual(new[] { "reset" }), "ordinary administrator reset still available");
            }
            var host = new EditorHost();
            using (var d = host.Open())
            {
                var writer = new AccountWriter(host, d) { Stage = "Права" };
                writer.Completed.Add("Имя");
                var marked = new System.Collections.Generic.HashSet<string> { writer.Sid, "Other" };
                var t = new Target { Sid = writer.Sid };
                var result = new Menu(false, host).SaveFailure(writer, t, marked);
                Check(result.Any(x => x.Contains("Выполнено - Имя")) && result.Any(x => x.Contains("Права")) &&
                    result.Any(x => x.Contains("Users")) && marked.SetEquals(new[] { "Other" }) && host.Calls.Count == 0,
                    "show completed operations and remove only the target mark without replay");
                writer.Stage = "Право менять пароль";
                writer.Completed.Add("Сброс пароля");
                result = new Menu(false, host).SaveFailure(writer, t, marked);
                var denied = new System.Runtime.InteropServices.COMException("denied", unchecked((int)0x8007052A));
                Check(result[0].Contains("Пароль уже изменён") && result.Any(x => x.Contains("может сам менять")) &&
                    Menu.FailureMessage(writer.Stage, denied).Contains("1322") &&
                    Menu.FailureMessage("Другой этап", denied) == "denied" && host.Calls.Count == 0,
                    "Windows 1322 after password reset reports actual permission without replay");
            }
        }

        private static void UiSessionChecks()
        {
            var f = new Fake();
            Reject<InvalidOperationException>(() => Menu.SessionReview(f.Owner, f.State), "protected session has no confirmation");
            Reject<InvalidOperationException>(() => Menu.SessionReview(f.Student, f.State), "no open sessions");
            f.State.Sessions[2] = f.Student.Sid;
            f.State.States[2] = 4;
            var review = Menu.SessionReview(f.Student, f.State);
            string text = PageText(review.Layout(80, 25));
            Check(text.Contains("2 отключён") && text.Contains(f.Student.Sid) && text.Contains("Несохранённые данные") &&
                !review.Accept(ConsoleKey.Enter) && !review.Accept(ConsoleKey.Escape) && review.Accept(ConsoleKey.F9) &&
                f.Calls.Count == 0, "F6 review with identity, no logoff before confirmation");
        }

        private static void UiBatchChecks()
        {
            var f = new Fake();
            var plans = new System.Collections.Generic.List<Plan> {
                new Plan { Target = new Target { Name = f.Student.Name, Sid = f.Student.Sid, Path = f.P.Path },
                    HasAccount = true, Sessions = new[] { 2 }, PathPresent = true }
            };
            var rows = Menu.BatchPreview(plans, new System.Collections.Generic.List<string> { "Другой пользователь" });
            Check(rows[0].StartsWith("Пропуск") && rows.Contains(f.P.Path) && rows.Contains("Выход из сеансов 2") &&
                rows.Any(l => l.Contains(f.Student.Sid)) && !rows.Any(l => l.Contains(f.Owner.Sid)) && f.Calls.Count == 0,
                "only marked user and skips in preview");
            string partial = Menu.BatchSummary(1, 2, 3);
            Check(partial.StartsWith("[!] Готово 1 из 2. Не завершено 1") && partial.Contains("до запуска 3") &&
                Menu.BatchSummary(2, 2, 0).StartsWith("[OK]") && Menu.BatchSummary(2, 2, 1).StartsWith("[!]"),
                "partial and skipped targets distinct from success");
        }

        private static void UiWarningWrapChecks()
        {
            const string text = "Пользователи выйдут из Windows. Несохранённые данные могут быть потеряны. Удалить учётки?";
            string longMessage = String.Join(" ", Enumerable.Repeat(text + " Ё\U0002000B\u0308", 5));
            for (int width = 3; width <= 120; ++width)
            {
                var parts = UiText.Wrap(longMessage, width, true).ToArray();
                if (String.Concat(parts) != longMessage || parts.Any(line => line.Length > width ||
                    Char.IsHighSurrogate(line.Last()) || Char.IsLowSurrogate(line.First()) || line[0] == '\u0308'))
                    throw new Exception("long warning wrap " + width);
            }
            Check(true, "long warnings and non-BMP clusters at 3-120 columns");
            var report = new UiReport("Подтверждение", new[] { "Ученик" }, text, false);
            Check(PageText(report.Layout(80, 25)).Contains("Удалить учётки?"), "keep warning words together at 80 columns");
        }

        private static void UiFileChecks()
        {
            var field = UiField.FilePath();
            string path = @"D:\Временные файлы\" + new string('ё', 300) + @"\конец.txt";
            foreach (char c in path) field.Edit(ConsoleKey.X, c);
            Check(field.Value == path && PageText(field.Layout(40, 25)).Contains("конец.txt") && !field.Invalid,
                "complete long Cyrillic path after reflow");
            field.Edit(ConsoleKey.Tab, '\t');
            field.Edit(ConsoleKey.Backspace, '\b');
            Check(field.Invalid && !PageText(field.Layout(80, 25)).Contains("[Enter]"), "control marks the whole path invalid");
            field = UiField.FilePath();
            for (int i = 0; i < 32002; ++i) field.Edit(ConsoleKey.X, 'x');
            Check(!field.Invalid && field.Value.Length == 32002, "path with outer quotes limit");
            field.Edit(ConsoleKey.X, 'x');
            field.Edit(ConsoleKey.D6, '6');
            Check(field.Invalid && field.Value.Length == 32002, "no truncated path after paste");
        }

        private static void UiRetryChecks()
        {
            var remaining = new Target { Name = "Тест", Sid = Prefix + "1234", AccountGone = true, Saved = true,
                Path = PathA, Stamp = FolderId, Stage = "Очистка оставшихся файлов" };
            var denied = new System.IO.IOException("Обход", new System.ComponentModel.Win32Exception(5, "Доступ"));
            var advice = Menu.CleanupAdvice(remaining, denied).ToList();
            Check(Menu.BatchFailure(remaining, denied).Contains("[Windows 5]") &&
                advice.Any(l => l.Contains("отказала в доступе")) && advice.Any(l => l.Contains("Состав файлов")),
                "nested access denial with incomplete inventory and deleted account");
            remaining.Inventory = "verified";
            Check(Menu.CleanupAdvice(remaining, denied).Count() == 1 &&
                Menu.CleanupAdvice(remaining, new FileTree.BusyItems("busy", denied)).Count() == 2 &&
                !Menu.CleanupAdvice(remaining, new System.IO.IOException("other")).Any(),
                "distinguish unavailable inventory, access denied and mixed busy files");
            var jobs = new System.Collections.Generic.List<Target> {
                new Target { Invalid = true, Reason = "Ошибка", Key = "test-1" },
                new Target { Name = "Учётка", Sid = Prefix + "1003", Path = @"C:\Users\Ученик" + new string('ё', 150),
                    Stage = "Профиль", Reason = "Занят" } };
            foreach (int width in new[] { 40, 80, 120 })
            {
                string broken = PageText(Menu.RetryView(jobs, 0).Layout(width, 25));
                string valid = PageText(Menu.RetryView(jobs, 1).Layout(width, 25));
                Check(broken.Contains("test-1") && !broken.Contains("[Enter]") && broken.Contains("[Del] Забыть задание") &&
                    valid.Contains("[Enter] Проверить") && valid.Contains("[F3] Сведения"), "retry commands " + width);
            }
            var info = Menu.RetryInfo(jobs[1]);
            Check(info.Any(l => l.Contains(jobs[1].Path)) && info.Any(l => l.Contains(jobs[1].Sid)) &&
                info.Any(l => l.Contains("Занят")), "full target before removing a job");
        }

        private static void UiOldChecks()
        {
            var f = new Fake();
            var items = new System.Collections.Generic.List<Profile> {
                new Profile { Path = f.P.Path, Sid = Prefix + "1234" }, new Profile { Path = "", Sid = Prefix + "1235" } };
            foreach (int width in new[] { 40, 80, 120 })
            {
                string shared = PageText(Menu.OldView(items, 0, f.State).Layout(width, 25));
                string missing = PageText(Menu.OldView(items, 1, f.State).Layout(width, 25));
                Check(!shared.Contains("[Enter]") && !missing.Contains("[Enter]") &&
                    shared.Contains("Удаление недоступно") && shared.Contains(items[0].Sid) &&
                    missing.Contains("Путь неизвестен") && missing.Contains(items[1].Sid) && missing.Contains("[F3] Путь и SID"),
                    "shared profile and missing path " + width);
            }
            items[0].Path = @"C:\Users\Остаток";
            f.State.Hives.Add(items[0].Sid);
            string busy = PageText(Menu.OldView(items, 0, f.State).Layout(80, 25));
            Check(busy.Contains("Windows использует профиль") && busy.Contains("[F5]") && !busy.Contains("[Enter]"),
                "no session but hive loaded blocks old profile preview");
            f.State.Hives.Clear();
            f.State.Profiles.Add(new Profile { Sid = Prefix + "1236", Path = items[0].Path, Loaded = true });
            Check(!PageText(Menu.OldView(items, 0, f.State).Layout(40, 25)).Contains("[Enter]"),
                "other registration on same path is loaded");
            f.State.Profiles.Last().Loaded = false;
            Check(PageText(Menu.OldView(items, 0, f.State).Layout(80, 25)).Contains("[Enter] Предпросмотр удаления")
                && f.Calls.Count == 0, "old profile preview after refresh has no side effects");
        }

        private static void UiWorkgroupChecks()
        {
            var f = new Fake();
            var domain = Menu.DomainReview("ПК-01", "TEST", f.Admin);
            var reboot = UiReport.Restart("WORKGROUP", "Изменения приняты.");
            foreach (int width in new[] { 40, 80, 120 })
            {
                string screen = PageText(domain.Layout(width, 25));
                Check(screen.Contains("TEST -> WORKGROUP") && screen.Contains(@".\Tech") && screen.Contains("[F9]") &&
                    !domain.Accept(ConsoleKey.Enter) && !domain.Accept(ConsoleKey.F10) && domain.Accept(ConsoleKey.F9),
                    "domain preview " + width);
                Check(PageText(reboot.Layout(width, 25)).Contains("[F10] Перезагрузить") &&
                    !reboot.Accept(ConsoleKey.Enter) && !reboot.Accept(ConsoleKey.F9) && !reboot.Accept(ConsoleKey.Escape) &&
                    reboot.Accept(ConsoleKey.F10), "separate reboot " + width);
            }
            Check(reboot.Layout(20, 6).TooSmall && !reboot.Accept(ConsoleKey.F10), "no blind reboot");
        }

        private static void UiAdapterChecks()
        {
            var adapter = Cable("Сеть\tЁж");
            adapter.Description = "Контроллер";
            var view = Menu.AdapterList(new[] { adapter }, 0, true);
            string text = PageText(view.Layout(40, 25));
            Check(text.Contains("Сеть[U+0009]Ёж") && text.Contains("Контроллер") && text.Contains("[F2]") &&
                text.Contains("[F3] Только физические") && adapter.Name.Contains("\t"), "adapter selection and details");
            adapter.Description = "Контроллер\n[OK]";
            Check(new NetworkSettings().Lines(adapter).Contains("Контроллер[U+000A][OK]") &&
                adapter.Description == "Контроллер\n[OK]", "network description cannot introduce a report row");
            text = PageText(Menu.AdapterList(new NetworkAdapter[0], 0, false).Layout(80, 25));
            Check(!text.Contains("[Enter]") && !text.Contains("[F2]") && text.Contains("[F3] Показать все") &&
                text.Contains("Нет подходящих"), "empty physical adapter selection");
        }

        private static void UiIpChecks()
        {
            var draft = new IPDraft(new NetworkSettings()) { Address = "192.0.2.0", Mask = "/31", Gateway = "203.0.113.1" };
            int field;
            Check(IPv4.Validate(draft, out field) != null && field == 2, "mask error focus");
            draft.Mask = "/24";
            Check(IPv4.Validate(draft, out field) != null && field == 1, "ip error focus");
            draft.Address = "192.0.2.123";
            Check(IPv4.Validate(draft, out field) != null && field == 3 && draft.Mask == "/24", "gateway preserves mask");
            var form = Menu.IpForm("Адаптер А", draft, false);
            form.Select(field);
            foreach (int width in new[] { 40, 80, 120 })
            {
                string text = PageText(form.Layout(width, 25));
                Check(text.Contains("Адаптер А") && text.Contains("> [3] Шлюз") && text.Contains("[ 192.0.2.123") &&
                    text.Contains("[F10] Проверить") && text.Contains("не применены"), "ip draft " + width);
            }
            form.Input(ConsoleKey.UpArrow);
            Check(form.Input(ConsoleKey.Enter) == 2 && form.Input(ConsoleKey.NumPad0) == 0 && form.Current == 0 &&
                form.Input(ConsoleKey.D4) == -1, "form arrows and digits");
            Check(PageText(Menu.IpForm("А", draft, true).Layout(40, 25)).Contains("Режим DHCP"), "ip automatic draft");
        }

        private static void UiDnsChecks()
        {
            var data = new NetworkSettings { Dns = new[] { "192.0.2.53" }, AutoDns = false };
            var form = Menu.DnsForm("Адаптер А", data, null);
            string text = PageText(form.Layout(80, 25));
            Check(text.Contains("192.0.2.53") && text.Contains("Google") && !text.Contains("F10") &&
                form.Input(ConsoleKey.NumPad5) == 5 && form.Input(ConsoleKey.D6) == -1, "dns needs selection");
            form = Menu.DnsForm("Адаптер А", data, DnsPreset.All[0].Servers);
            foreach (int width in new[] { 40, 80, 120 })
            {
                text = PageText(form.Layout(width, 25));
                Check(text.Contains("[F10]") && text.Contains("Выбрано - 8.8.8.8, 8.8.4.4") &&
                    form.Details.Any(t => t.Contains("149.112.112.112")) && data.Dns[0] == "192.0.2.53", "dns draft " + width);
            }
            form = Menu.DnsForm("А", data, new[] { new string('ё', 512) });
            Check(!form.Layout(40, 25).TooSmall && form.Details.Last().EndsWith(new string('ё', 512)),
                "long dns draft accessible");
        }

        private static void UiAdapterActionChecks()
        {
            var ops = new EditCommands();
            var reader = ops.Reader;
            var edit = new NetworkEdit(reader, ops, reader.Current, reader.Data);
            var view = new UiReport("IP и DNS / Было -> станет", edit.DhcpPreview(true),
                "Включить автоматический IP и DNS?", false);
            string text = PageText(view.Layout(80, 25));
            Check(text.Contains(reader.Current.Name) && text.Contains("кеш всего ПК") &&
                text.Contains("IPv6 сохранится") && text.Contains("[F9]") && !view.Accept(ConsoleKey.Enter) &&
                !view.Accept(ConsoleKey.Escape) && ops.Calls.Count == 0, "combined DHCP scope and cancellation");
            Check(!PageText(new UiReport("IPv4", edit.DhcpPreview()).Layout(80, 25)).Contains("кеш всего ПК"),
                "ip-only preview preserves dns");
            reader.Data.Gateways = new string[0];
            Check(edit.DhcpPreview().Contains("Шлюз - Нет") && NetworkSettings.DisplayAddresses(null) == NetworkSettings.Unknown,
                "missing gateway differs from unknown list");
        }

        private static void UiProxyListChecks()
        {
            var users = new System.Collections.Generic.List<ProxyUser> {
                new ProxyUser { Name = "Ёж", Sid = "SID-A", SessionOwner = true },
                new ProxyUser { Name = "Б", Sid = "SID-B", Skip = "Нет профиля" }
            };
            var selected = new System.Collections.Generic.HashSet<string> { "SID-A", "SID-B" };
            string text = PageText(Menu.ProxyList(users, selected, 1).Layout(40, 25));
            Check(text.Contains("Отмечено  1") && text.Contains("  [X] Ёж") && text.Contains("> [-] Б") &&
                !text.Contains("[Пробел]") && text.Contains("Нет профиля"), "proxy skipped user cannot be marked");
            selected.Clear();
            text = PageText(Menu.ProxyList(users, selected, 0).Layout(80, 25));
            Check(text.Contains("> [ ] Ёж") && text.Contains("[Пробел]") && !text.Contains("[Enter]") &&
                text.Contains("Владелец сеанса"), "proxy empty selection");
        }

        private static void UiProxyFormChecks()
        {
            var users = new System.Collections.Generic.List<ProxyUser> {
                new ProxyUser { Name = "Ёж", Sid = "SID-A", Before = new ProxySettings(3, "one.test:80", "", "") },
                new ProxyUser { Name = "Б", Sid = "SID-B", Before = new ProxySettings(1, "two.test:81", "", "") }
            };
            var edit = new ProxyDraft();
            edit.Fields[3] = "0";
            edit.Fields[7] = new string('я', 128) + "конец";
            var form = Menu.ProxyForm(users, ProxyBatch.Common(users), edit);
            form.Select(4);
            foreach (int width in new[] { 40, 80, 120 })
            {
                string text = PageText(form.Layout(width, 25));
                Check(text.Contains("Пользователи (2)") && text.Contains("> [4] Ручной") && text.Contains("Разные") &&
                    text.Contains("[F10]") && text.Contains("[F3]") && text.Contains("не применены") &&
                    form.Details.Last().EndsWith("конец"), "mixed proxy form " + width);
            }
            Check(Menu.ProxyPreview(users[0], edit.Merge(users[0].Before)).Any(t => t.Contains("[X] -> [ ]")) &&
                users[0].Before.Flags == 3 && users[1].Before.Flags == 1, "proxy preview before write");
        }

        private static void UiResetChecks()
        {
            var form = Menu.ResetForm();
            string text = PageText(form.Layout(40, 25));
            Check(text.Contains("Полный сброс сети Windows") && text.Replace("\n", "").Contains("[!] Полный сброс затронет весь компьютер. Связь прервётся.") &&
                text.Contains("[2]") && text.Contains("[Esc]"), "full reset scope");
            form.Input(ConsoleKey.DownArrow);
            Check(form.Input(ConsoleKey.Enter) == 2 && form.Input(ConsoleKey.NumPad1) == 1, "reset navigation");
        }

        private static void UiStackChecks()
        {
            var reset = new StackReset();
            var report = Menu.StackReport(reset, StackChoice.Winsock, "Не запущено");
            Check(!PageText(report.Layout(80, 25)).Contains("[F10]") && !report.Accept(ConsoleKey.F10),
                "no reboot on refused start");
            reset.Details.Add("отказ");
            report = Menu.StackReport(reset, StackChoice.Both, new string('я', 1100));
            string text = PageText(report.Layout(40, 25));
            Check(text.Contains("[F3]") && !text.Contains("[F10]") && !report.Accept(ConsoleKey.F10),
                "stack result initially unread");
            while (!report.Last)
            {
                if (!report.Scroll(ConsoleKey.Enter) || report.Layout(40, 25).TooSmall) throw new Exception("stack page");
            }
            Check(report.Accept(ConsoleKey.F10) && !report.Accept(ConsoleKey.Enter) && !report.Accept(ConsoleKey.F9),
                "only F10 after complete stack report");
        }

        private static void UiAdvancedChecks()
        {
            var adapter = Cable("Карта");
            var form = Menu.AdvancedForm(adapter);
            string text = PageText(form.Layout(40, 25));
            Check(text.Contains("только выбранный адаптер") && text.Contains("весь компьютер") &&
                form.Input(ConsoleKey.NumPad2) == 2 && form.Input(ConsoleKey.D6) == 6, "network reset scope");
            adapter.Admin = NetworkAdapter.Down;
            foreach (var target in new[] { adapter, null })
            {
                form = Menu.AdvancedForm(target);
                text = PageText(form.Layout(40, 25));
                Check(!text.Contains("[1]") && !text.Contains("[2]") && text.Contains("[3]") && text.Contains("[!]") &&
                    form.Input(ConsoleKey.D1) == -1 && form.Input(ConsoleKey.NumPad2) == -1, "reset disabled or missing target");
            }
        }

        private static void UiExternalChecks()
        {
            int calls = 0;
            var service = new ExternalAddress();
            var view = Menu.ExternalResult(service.Read(geo => {
                ++calls;
                return new ProbeResult(ProbeStatus.Ok, "8.8.8.8 / Примерно - Москва");
            }, 1));
            foreach (int width in new[] { 40, 80, 120 })
            {
                string text = PageText(view.Layout(width, 25));
                Check(text.Contains("8.8.8.8\nПримерно - Москва") && text.Contains("[F5]") && calls == 1,
                    "external summary reflow " + width);
            }
            view = Menu.ExternalResult(new ProbeResult(ProbeStatus.Skipped, "Отменено."));
            Check(PageText(view.Layout(40, 25)).Contains("Отменено.") && calls == 1, "external cancellation");
        }

        private static void UiDiagnosticFormChecks()
        {
            var form = Menu.DiagnosticForm(Cable("Ёж"), "Проверка от администратора запуска. Доступ владельца сеанса может отличаться.");
            string text = PageText(form.Layout(40, 25));
            Check(text.Contains("Ёж") && text.Contains("без сети") && text.Contains("Cloudflare") &&
                form.Input(ConsoleKey.NumPad4) == 4 && form.Input(ConsoleKey.Enter) == 4, "diagnostic modes and scope");
            var review = Menu.SiteReview(new Uri("https://example.test/" + new string('a', 1000)));
            text = PageText(review.Layout(40, 25));
            Check(text.Contains("[Enter] Дальше") && !review.Accept(ConsoleKey.Enter), "long url must be read");
            review = Menu.SiteReview(new Uri("https://example.test/path"));
            text = PageText(review.Layout(80, 25));
            Check(text.Contains("HEAD") && text.Contains("[Enter] Проверить") && !review.Accept(ConsoleKey.Escape) &&
                review.Accept(ConsoleKey.Enter), "site action shows target before any request");
            Check(text.Contains("[Esc] Отменить") && !text.Contains("К редактированию"), "site cancel returns to menu");
        }

        private static void UiDiagnosticResultChecks()
        {
            var report = new NetworkReport(null, null, null);
            var jobs = report.Quick();
            new ProbeRunner().Run(jobs, 5000, label => true);
            var view = Menu.DiagnosticResult(null, "Сеанс", "Отказ в доступе", report.Summary(), jobs);
            string text = PageText(view.Layout(40, 25));
            Check(text.Contains("Остановлено") && text.Contains("Отказ в доступе") && text.Contains("[F3]") &&
                text.Contains("[F5]") && text.Contains("[F7]") && !text.Contains("[2]"), "cancelled diagnostic context");
            int reads = 0;
            view = Menu.DiagnosticResult(Cable("Карта"), "Сеанс", null,
                Enumerable.Range(1, 150).Select(i => "Проверка " + ++reads), jobs);
            view.Layout(80, 25);
            view.Scroll(ConsoleKey.End);
            text = PageText(view.Layout(40, 25));
            Check(reads == 150, "report reflow no new probes");
            Check(text.Contains("[2] DNS") && text.Contains("Проверка 150"), "last result stays visible after reflow");
            foreach (string stage in new[] { "TLS", "TCP", "DNS" })
                Check(!SiteAddress.Explain(new ProbeResult(ProbeStatus.Error, stage + " - ошибка")).Contains("не установлена"),
                    "probe stage preserved " + stage);
        }

        private static void UiLocalHostsChecks()
        {
            var doc = new HostsDocument(System.Text.Encoding.UTF8.GetBytes("# test\r\n192.0.2.2 host.test\nbad entry"));
            var entries = doc.Analyze();
            var view = Menu.HostsAnalysis(entries, 1, "Активных  1   Замечаний  1");
            string text = PageText(view.Layout(40, 25));
            Check(text.Contains("без сети") && text.Contains("2  + 192.0.2.2") && text.Contains("> 3  + [!]") &&
                text.Contains("[Enter] В редактор") && text.Contains("[F3]"), "local hosts inspection preserves source line");
            Check(text.Contains("Запись может"), "hosts warning for actual entries");
            entries.Clear();
            text = PageText(Menu.HostsAnalysis(entries, 0, "Активных  0").Layout(40, 25));
            Check(!text.Contains("[!]"), "no hosts warning for empty list");
            Check(!text.Contains("[F3]") && text.Contains("[Enter]") && text.Contains("Нет записей"), "empty hosts inspection");
        }

        private static void UiHostFormChecks()
        {
            var row = HostEntry.Parse("# 192.0.2.3 site.test # Ёж", 42);
            var form = Menu.HostForm(row, row.Ip, "site.test", new string('ё', 121) + "конец");
            form.Select(0);
            string text = PageText(form.Layout(40, 25));
            Check(text.Contains("Строка 42") && text.Contains("выключена") && text.Contains("> [0] В черновик") &&
                form.Details.Last().EndsWith("конец") && form.Input(ConsoleKey.Enter) == 0, "hosts edit default to draft");
            form.Input(ConsoleKey.UpArrow);
            Check(form.Input(ConsoleKey.Enter) == 3 && form.Input(ConsoleKey.NumPad2) == 2 && row.Comment == "Ёж",
                "hosts edit fields do not change source");
        }

        private static void UiHostsDiffChecks()
        {
            var doc = new HostsDocument(System.Text.Encoding.UTF8.GetBytes("127.0.0.1\thost.test\r\n"));
            string original = doc.Text;
            doc.Toggle(0);
            string diff = String.Join("\n", doc.Changes(original));
            Check(diff.Contains("- 1  127.0.0.1[Tab]host.test [CRLF]") && diff.Contains("+ 1  #") &&
                doc.Text.Contains("\t"), "hosts diff tab and line ending are display-only");
            doc.Reset();
            var view = new UiReport("hosts / Восстановление", doc.Changes(original), "Восстановить?", false);
            Check(!view.Layout(40, 15).TooSmall && !view.Last && !view.Accept(ConsoleKey.F9) &&
                !view.Accept(ConsoleKey.Escape), "hosts reset requires full review");
        }

        private static void UiHostsListChecks()
        {
            var doc = new HostsDocument(System.Text.Encoding.UTF8.GetBytes(String.Join("\n",
                Enumerable.Range(1, 150).Select(i => "192.0.2.3 host" + i + ".test"))));
            var entries = doc.Analyze();
            var view = Menu.HostsList(entries, 89, true);
            foreach (int width in new[] { 40, 80, 120 })
            {
                string text = PageText(view.Layout(width, 25));
                Check(text.Contains("Черновик изменён") && text.Contains("> 90  +") && text.Contains("[F10]") &&
                    text.Contains("[Пробел]") && text.Contains("[PgUp/PgDn]"), "hosts list " + width);
            }
            var report = Menu.HostsView(doc, 90);
            Check(PageText(report.Layout(80, 25)).Contains("90  192.0.2.3 host90.test") &&
                PageText(report.Layout(40, 25)).Contains("90  192.0.2.3 host90.test"), "hosts preview starts at chosen row");
            entries.Clear();
            string empty = PageText(Menu.HostsList(entries, 0, false).Layout(40, 25));
            Check(!empty.Contains("[Пробел]") && !empty.Contains("[Enter]") && empty.Contains("[Ins]") &&
                empty.Contains("[F8]"), "empty hosts commands");
        }

        private static void UiHostsTextChecks()
        {
            var doc = new HostsDocument(System.Text.Encoding.UTF8.GetBytes("a\tЁж\u001b\n" + new string('я', 180) + "\U0002000B"));
            var editor = new HostsText(doc, 1);
            editor.Key(ConsoleKey.End, '\0', 5);
            var view = editor.Layout(40, 25);
            Check(PageText(view).Contains("a[Tab]Ёж[U+001B]") && view.CursorColumn == 5 + "a[Tab]Ёж[U+001B]".Length &&
                doc.Lines[0].Text.Contains("\t"), "hosts caret covers displayed controls only");
            editor.Key(ConsoleKey.DownArrow, '\0', 5);
            editor.Key(ConsoleKey.End, '\0', 5);
            foreach (int width in new[] { 40, 80, 120 })
            {
                view = editor.Layout(width, 25);
                Check(!view.TooSmall && view.CursorColumn < view.Width && view.CursorRow >= 0 &&
                    PageText(view).Contains("\U0002000B") && editor.Column == 182, "hosts caret reflow " + width);
            }
            editor.Key(ConsoleKey.LeftArrow, '\0', 5);
            Check(editor.Column == 180 && editor.Layout(21, 15).TooSmall, "hosts whole pair navigation");
            view = editor.Layout(40, 25);
            Check(view.Rows[view.CursorRow].ToString().Substring(view.CursorColumn).StartsWith("\U0002000B"),
                "hosts caret points to real text on long line");
            editor.Key(ConsoleKey.Delete, '\0', 5);
            editor.Input(new UiKey { Key = ConsoleKey.A, KeyChar = 'ё', Repeat = 3 });
            Check(doc.Lines[1].Text.EndsWith("яяёёё") && editor.Column == 183, "hosts delete and character repeat");
        }

        private static void MainViewChecks()
        {
            var errors = new System.Collections.Generic.List<string>();
            foreach (int pending in new[] { 0, 1, 2 })
            {
                var menu = new MainView(pending, 1, errors);
                int last = pending == 0 ? 5 : 6;
                string[] expected = {
                    "[1] Пользователи", "[2] Файлы и папки", "[3] Старые профили",
                    "[4] Выйти из домена в WORKGROUP", "[5] Сеть", "[6] Повторить очистку (" + pending + ")"
                };
                foreach (int width in new[] { 40, 80, 120 })
                {
                    var page = menu.Layout(width, 25);
                    string screen = PageText(page);
                    var items = page.Rows.Select(r => r.ToString()).Where(r => r.StartsWith("> [") || r.StartsWith("  ["))
                        .Select(r => r.Substring(2).TrimEnd());
                    Check(items.SequenceEqual(expected.Take(last)) &&
                        screen.Contains("SisyaTools " + Program.DisplayVersion) &&
                        screen.Contains("[F2] Сменить администратора") && screen.EndsWith("[Esc] Выход"),
                        "main menu " + width + " pending " + pending);
                }
                for (int digit = 1; digit <= last; digit++)
                {
                    Check(menu.Input(ConsoleKey.Enter) == digit &&
                        menu.Input(ConsoleKey.D0 + digit) == digit && menu.Input(ConsoleKey.NumPad0 + digit) == digit &&
                        PageText(menu.Layout(80, 25)).Contains("> " + expected[digit - 1]),
                        "main menu arrows and shortcuts " + digit + " pending " + pending);
                    menu.Input(ConsoleKey.DownArrow);
                }
                Check(menu.Input(ConsoleKey.Enter) == last && menu.Input(ConsoleKey.D0) == -1 &&
                    menu.Input(ConsoleKey.D6) == (pending == 0 ? -1 : 6) &&
                    menu.Input(ConsoleKey.NumPad6) == (pending == 0 ? -1 : 6),
                    "conditional cleanup entry and instant commands");
                menu.Input(ConsoleKey.UpArrow);
                Check(menu.Input(ConsoleKey.Enter) == last - 1, "main menu up from last " + last);
            }
            Check(new MainView(1, 6, errors).Input(ConsoleKey.Enter) == 6 &&
                new MainView(0, 6, errors).Input(ConsoleKey.Enter) == 1 &&
                new MainView(0, 5, errors).Input(ConsoleKey.Enter) == 5 &&
                new MainView(1, 5, errors).Input(ConsoleKey.Enter) == 5,
                "focus after cleanup queue changes");
        }

        private static void MenuNavigationChecks()
        {
            var menu = new UiMenu();
            foreach (int d in new[] { 1, 2, 4, 5, 6 }) menu.Add(d, "Действие");
            var rows = menu.Rows(76, 3, "Первая", "Вторая");
            Check(rows.Count == 4 && rows[1].ToString().StartsWith("> [1]") &&
                menu.Input(ConsoleKey.DownArrow) == -1 && menu.Input(ConsoleKey.Enter) == 2,
                "vertical movement and activation");
            menu.Input(ConsoleKey.DownArrow);
            menu.Input(ConsoleKey.RightArrow);
            Check(menu.Current == 6 && menu.Input(ConsoleKey.D3) == -1 && menu.Input(ConsoleKey.NumPad3) == -1,
                "uneven columns skip hidden commands");
            menu.Input(ConsoleKey.LeftArrow);
            Check(menu.Current == 2 && menu.Input(ConsoleKey.NumPad4) == 4 && menu.Input(ConsoleKey.D4) == 4,
                "left arrow and both digit rows");
            menu.Select(4);
            rows = menu.Rows(24, 3, "Первая", "Вторая");
            Check(rows.Count == 5 && rows[2].ToString().Contains("> [4]") && menu.Input(ConsoleKey.DownArrow) == -1 &&
                menu.Current == 5, "one column preserves selection and numbers");
            menu.Input(ConsoleKey.End);
            Check(menu.Current == 6 && menu.Input(ConsoleKey.Home) == -1 && menu.Current == 1, "menu edges");
        }

        private static string PageText(UiPage page)
        {
            return String.Join("\n", page.Rows.Select(row => row.ToString()));
        }

        private static void NetworkViewChecks()
        {
            var card = Cable("Ethernet");
            card.Description = "Контроллер тестового подключения";
            card.LinkSpeed = 1000000000;
            var data = new NetworkSettings { Dhcp = true, AutoDns = true, IPv6 = true,
                Addresses = new[] { "192.0.2.125" }, Masks = new[] { "255.255.255.0" },
                Gateways = new[] { "192.0.2.1" }, Dns = new[] { "192.0.2.53" }, Mac = "02-00-00-00-00-01" };
            foreach (int width in new[] { 40, 80, 120 })
            {
                var view = new NetworkView(card, data, null, "Отключён", 1);
                var page = view.Layout(width, 25);
                string text = PageText(page);
                Check(!page.TooSmall && page.Rows.Count == 25 && page.Rows.All(l => l.Length + page.Margin < width) &&
                    text.Contains("> [1] Настроить IPv4") && text.Contains("[3] Получать IP и DNS автоматически") &&
                    text.Contains("[F4]") && text.Contains("[F7]") && text.EndsWith("[Esc] Назад") &&
                    text.Contains("Инструменты") == (width >= 80), "network viewport " + width);
                view.Input(ConsoleKey.DownArrow);
                view.Input(ConsoleKey.RightArrow);
                Check(view.Input(ConsoleKey.Enter) == (width == 40 ? 2 : 7) && view.Input(ConsoleKey.NumPad0) == 0,
                    "network shortcuts and columns " + width);
                Check(view.Layout(20, 7).TooSmall && PageText(view.Layout(width, 25)).Contains("> [" + view.Current + "]"),
                    "resize keeps active action " + width);
            }
            card.Name = "Сеть\t" + new string('ё', 145) + "КОНЕЦ";
            card.Type = System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211;
            data.Wireless = "Тест / сигнал 0%";
            data.ReadAddresses(new[] { "192.0.2.125", "192.0.2.126" }, new[] { "255.255.255.0", "255.255.255.0" });
            data.Dns = new[] { "192.0.2.53", "192.0.2.54", "192.0.2.55" };
            data.Gateways = new[] { "192.0.2.1", "192.0.2.2" };
            data.Errors.Add("Ошибка чтения 0x1234");
            foreach (int width in new[] { 40, 80, 120 })
            {
                var view = new NetworkView(card, data, null, "Автоопределение", 2);
                var page = view.Layout(width, 25);
                int start = page.Rows.FindIndex(l => l.ToString().Contains("> [2]"));
                string panel = String.Join("\n", page.Rows.Skip(start));
                string all = "";
                for (int i = 0; i < 40; ++i)
                {
                    if (page.Rows.Count != 25 || page.Rows.Any(l => l.Length + page.Margin >= width) ||
                        String.Join("\n", page.Rows.Skip(start)) != panel) throw new Exception("network panel moved");
                    all += PageText(page);
                    view.Input(ConsoleKey.PageDown);
                    var next = view.Layout(width, 25);
                    if (PageText(next) == PageText(page)) break;
                    page = next;
                }
                Check(start > 0 && all.Contains("КОНЕЦ") && all.Contains("192.0.2.126") && all.Contains("192.0.2.55") &&
                    all.Contains("192.0.2.2") && all.Contains("сигнал 0%") && all.Contains("0x1234") &&
                    all.Contains("[PgUp/PgDn]") && !all.Contains("\t") && card.Name[4] == '\t', "long network data " + width);
                view.Input(ConsoleKey.PageUp);
                Check(PageText(view.Layout(width, 25)) != PageText(page) && view.Current == 2, "previous data page " + width);
            }
            var none = new NetworkView(null, null, "Адаптеры не найдены.", "Отключён", 1);
            string empty = PageText(none.Layout(80, 25));
            Check(!empty.Contains("[1]") && empty.Contains("[6]") && none.Input(ConsoleKey.D1) == -1 &&
                none.Input(ConsoleKey.D7) == 7 && none.Input(ConsoleKey.D9) == 9, "no adapter keeps only general tools");
            card.Admin = NetworkAdapter.Down;
            data.IPv6 = null;
            var down = new NetworkView(card, data, null, "Отключён", 5);
            Check(PageText(down.Layout(80, 25)).Contains("[4] Включить адаптер") &&
                down.Input(ConsoleKey.NumPad5) == -1 && down.Current == 1, "unknown binding unavailable");
        }
    }
}

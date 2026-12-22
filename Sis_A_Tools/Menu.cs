using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;

namespace SisyaTools
{
    internal sealed partial class Menu
    {
        private readonly bool canRestart;
        private readonly WindowsHost host;
        private readonly Cleanup cleanup;
        private readonly NetworkReader networkReader;
        private readonly NetworkCommands networkCommands;
        private bool restart;
        private readonly HashSet<string> reportedQueueProblems = new HashSet<string>();

        internal Menu(bool canRestart, WindowsHost computer = null, NetworkReader network = null, NetworkCommands commands = null)
        {
            if ((network == null) != (commands == null)) throw new ArgumentException("Нужны обе части модели сети.");
            networkReader = network;
            networkCommands = commands;
            host = computer ?? new WindowsHost();
            this.canRestart = canRestart;
            cleanup = new Cleanup(host);
        }

        private static void Failure(string stage, Target target, Exception error, params string[] notes)
        {
            string message = FailureMessage(stage, error);
            var lines = new List<string> { "[Ошибка] " + message };
            if (target != null)
            {
                if (!String.IsNullOrEmpty(target.Name)) lines.Add(target.Name);
                if (!String.IsNullOrEmpty(target.Path)) lines.Add(target.Path);
                if (!String.IsNullOrEmpty(target.Sid)) lines.Add(target.Sid);
            }
            lines.AddRange(notes);
            lines.Add(ErrorLog.Write(stage, target, error));
            UiReport.Show(stage, lines.ToArray());
        }

        internal static string FailureMessage(string stage, Exception error)
        {
            if (stage == "Право менять пароль" && error.HResult == unchecked((int)0x8007052A))
                return "Windows отклонила изменение прав, чтобы сохранить доступ администратора (1322). " +
                    "Проверьте, есть ли другой доступный локальный администратор.";
            return ErrorLog.Describe(error);
        }

        private static Target Detail(Account a, Snapshot state)
        {
            var profile = state.Profiles.FirstOrDefault(p => p.Sid == a.Sid && p.Path.Length > 0);
            return new Target { Sid = a.Sid, Name = a.Name, Path = profile == null ? "" : profile.Path };
        }

        private static string ProfileValue(Account a, Snapshot state)
        {
            var profiles = state.Profiles.Where(p => p.Sid == a.Sid).Take(2).ToArray();
            if (profiles.Length == 0) return "Не создан";
            if (profiles.Length > 1 || profiles[0].Conflict) return "Конфликт (F3)";
            return profiles[0].Path.Length == 0 ? "Путь неизвестен" : profiles[0].Path;
        }

        private static bool Confirm(string message, params string[] context)
        {
            return Review("Подтверждение", context, message, false);
        }

        private static int Move(int index, int total, ConsoleKey key, int page)
        {
            switch (key)
            {
                case ConsoleKey.UpArrow: return Math.Max(0, index - 1);
                case ConsoleKey.DownArrow: return Math.Min(total - 1, index + 1);
                case ConsoleKey.PageUp: return Math.Max(0, index - page);
                case ConsoleKey.PageDown: return Math.Min(total - 1, index + page);
                case ConsoleKey.Home: return 0;
                case ConsoleKey.End: return total - 1;
                default: return index;
            }
        }

        private void Switch()
        {
            const string title = "Смена администратора";
            if (!canRestart)
            {
                new UiReport(title, new[] {
                    "Программа уже запущена с повышенными правами.",
                    "Закройте её и откройте обычным двойным щелчком из сеанса обычного пользователя."
                }).Read();
                return;
            }
            restart = Review(title, new[] {
                "[!] Выбор будет сброшен. Используйте данные другого администратора.",
                "В запросе Windows выберите Больше вариантов и другую учётную запись.",
                "Если доступно только Да или Нет, войдите в Windows под техническим администратором."
            }, "Открыть новый запрос Windows?", false);
        }

        private void QueueProblem(Exception ex, List<string> errors)
        {
            string reason = ErrorLog.Describe(ex);
            errors.Add(reason);
            if (reportedQueueProblems.Add(reason)) errors.Add(ErrorLog.Write("Чтение очереди", null, ex));
        }

        private static void FinishLog()
        {
            string warning = ErrorLog.Finish();
            if (warning != null) UiReport.Show("Журнал", "[!] " + warning);
        }

        internal int Run()
        {
            int focus = MainView.Users;
            while (!restart)
            {
                try
                {
                    ErrorLog.Begin();
                    var errors = new List<string>();
                    var pending = new List<Target>();
                    try { pending = Pending.Read(message => QueueProblem(new InvalidDataException(message), errors)); }
                    catch (Exception ex) { QueueProblem(ex, errors); }
                    var home = new MainView(pending.Count, focus, errors);
                    for (;;)
                    {
                        var key = UiConsole.Read(home.Layout);
                        if (key == ConsoleKey.Escape) return 0;
                        if (key == ConsoleKey.F2) { Switch(); break; }
                        if (key == ConsoleKey.F3 && errors.Count > 0) { ReadReport("Ошибки очереди", errors); continue; }
                        int choice = home.Input(key);
                        if (choice < 0) continue;
                        focus = choice;
                        ErrorLog.Note("Меню | " + choice + " | заданий на этом ПК=" + pending.Count);
                        switch (choice)
                        {
                            case MainView.Users: Users(); break;
                            case MainView.Files: File(); break;
                            case MainView.OldProfiles: Old(); break;
                            case MainView.Workgroup: Workgroup(); break;
                            case MainView.Network: Network(networkReader ?? new NetworkReader(), networkCommands ?? new NetworkCommands()); break;
                            case MainView.Retry: Retry(pending); break;
                        }
                        break;
                    }
                }
                catch (Exception ex) { Failure("Открытие раздела", null, ex); }
                finally { FinishLog(); }
            }
            return Program.SwitchAdmin;
        }

        internal static List<Account> Selected(List<Account> users, ISet<string> marked)
        {
            return users.Where(a => marked.Contains(a.Sid)).ToList();
        }

        internal static int RefreshSelection(List<Account> users, Snapshot state, HashSet<string> marked,
                                              string selected, int previous)
        {
            // Removing one mark must not turn it into the backup administrator
            // for a different mark during the very same refresh.
            var before = new HashSet<string>(marked, marked.Comparer);
            marked.RemoveWhere(sid => !users.Any(a => a.Sid == sid && state.Blocked(a, before) == null));
            int found = users.FindIndex(a => a.Sid == selected);
            return found >= 0 ? found : Math.Max(0, Math.Min(previous, users.Count - 1));
        }

        private static string SessionList(Snapshot state, string sid)
        {
            var ids = state.LoggedIn(sid);
            return ids.Length == 0 ? "Нет" : String.Join(", ", ids.Select(id => {
                int mode;
                return id + (!state.States.TryGetValue(id, out mode) ? "" :
                    mode == 0 ? " активен" : mode == 4 ? " отключён" : " состояние " + mode);
            }));
        }

        private void Details(Account a, Snapshot state, ISet<string> marked)
        {
            UiConsole.Wait("Пользователи  /  Сведения", "Чтение сведений...");
            var lines = AccountInfo(a, state, marked, host.AccountDates(a), host.GroupsOf(a));
            UiReport.Show("Пользователи  /  Сведения", lines.ToArray());
        }

        internal static List<string> AccountInfo(Account a, Snapshot state, ISet<string> marked,
            string dates, IEnumerable<string> groups)
        {
            string names = UiText.Visible(String.Join(", ", groups.OrderBy(g => g)));
            var lines = new List<string> {
                "Логин        " + UiText.Visible(a.Name),
                "Полное имя   " + (String.IsNullOrEmpty(a.FullName) ? "Нет" : UiText.Visible(a.FullName)),
                "SID          " + a.Sid,
                "Состояние    " + (a.Disabled ? "Отключена" : "Включена") +
                    (a.Locked ? ", заблокирована" : "") + (a.Sid == state.Operator ? ", ваш сеанс" : "") +
                    (a.Sid == state.RunAs ? ", запуск" : ""),
                "Пароль       " + (a.Permanent ? "бессрочный, " : "") +
                    (a.NoChange ? "смена запрещена" : "смена разрешена") +
                    (a.Expired ? ", требуется при входе" : ""),
                dates, "",
                "Группы       " + (names.Length == 0 ? "Нет" : names),
                "Сеансы       " + SessionList(state, a.Sid),
                "Реестр       " + (state.Hives.Contains(a.Sid) ? "Загружен" : "Выгружен")
            };
            var profiles = state.Profiles.Where(p => p.Sid == a.Sid).ToList();
            if (profiles.Count == 0) lines.Add("Профиль      Не создан");
            foreach (var p in profiles)
                lines.Add("Профиль      " + (p.Path == "" ? "Путь неизвестен" : UiText.Visible(p.Path)) +
                    (p.Loaded ? "  (загружен)" : "") + (p.HasBackup ? "  (.bak)" : "") +
                    (p.Conflict ? "  (конфликт)" : ""));
            string reason = state.Blocked(a, marked);
            if (reason != null) lines.Add("[!] Удаление недоступно. " + reason);
            return lines;
        }

        private static string SessionBlock(Account a, Snapshot state)
        {
            if (String.IsNullOrEmpty(state.Operator) || String.IsNullOrEmpty(state.RunAs) ||
                a.Sid == state.Operator || a.Sid == state.RunAs || a.BuiltIn || a.Service || !a.Visible)
                return "Эта учётная запись защищена от выхода.";
            return state.LoggedIn(a.Sid).Length == 0 ? "У пользователя нет открытых сеансов." : null;
        }

        internal static UiReport SessionReview(Account account, Snapshot state)
        {
            string reason = SessionBlock(account, state);
            if (reason != null) throw new InvalidOperationException(reason);
            return new UiReport("Пользователи  /  Завершение сеансов", new[] {
                "Логин     " + account.Name, "SID       " + account.Sid,
                "Сеансы    " + SessionList(state, account.Sid)
            }, "Завершить указанные сеансы? Несохранённые данные могут быть потеряны.", false);
        }

        private static IEnumerable<string> UserStatus(Account a, Snapshot state)
        {
            if (a.Disabled) yield return "Отключён";
            if (a.Locked) yield return "Заблокирован";
            if (a.Sid == state.Operator) yield return "Ваш сеанс";
            else if (state.Sessions.ContainsValue(a.Sid)) yield return "В системе";
            if (a.BuiltinAdmin) yield return "Встроенный";
            if (a.Sid == state.RunAs) yield return "Админ запуска";
            else if (a.Admin) yield return "Администратор";
        }

        private static string UserColumns(int width, int loginWidth, string login, string name, string path, string status)
        {
            // Four cells for the mark, three gaps and room for one complete status.
            int space = width - loginWidth - 4 - 6 - 13;
            int full = Math.Max(10, Math.Min(32, space * 2 / 5));
            int profile = Math.Min(44, space - full);
            return UiText.Fit(login, loginWidth).PadRight(loginWidth) + "  " +
                UiText.Fit(name, full).PadRight(full) + "  " +
                UiText.Fit(path, profile).PadRight(profile) + "  " + status;
        }

        internal static UiList UserList(List<Account> users, Snapshot state, ISet<string> marked, int pos,
            string summary, string warning)
        {
            int nameWidth = users.Count == 0 ? 0 : Math.Max(5, Math.Min(20, users.Max(a => a.Name.Length)));
            const int columnsAt = 66;
            var list = new UiList("Пользователи", users.Count, pos, (i, width) => {
                Account a = users[i];
                string mark = UiText.CheckBox(marked.Contains(a.Sid));
                string status = UserStatus(a, state).FirstOrDefault() ?? "";
                if (width < columnsAt) return mark + a.Name.PadRight(nameWidth) + "  " + status;
                return mark + UserColumns(width, nameWidth, UiText.Visible(a.Name),
                    String.IsNullOrEmpty(a.FullName) ? "-" : UiText.Visible(a.FullName),
                    UiText.Visible(ProfileValue(a, state)), status);
            });
            list.Empty = "Нет локальных пользователей.";
            list.Context.Add("Отмечено на удаление " + marked.Count);
            if (users.Count != 0)
            {
                var current = users[pos];
                string reason = state.Blocked(current, marked);
                list.Heading = width => width < columnsAt ? "" :
                    "    " + UserColumns(width, nameWidth, "Логин", "Полное имя", "Папка профиля", "Состояние");
                string status = String.Join(", ", UserStatus(current, state));
                list.Notes.Add("Логин        " + current.Name + (status.Length == 0 ? "" : "  /  " + status));
                list.Notes.Add("Полное имя   " + (String.IsNullOrEmpty(current.FullName) ? "Не указано" : current.FullName));
                list.Notes.Add("Профиль      " + ProfileValue(current, state));
                if (reason != null && warning == null) list.Notes.Add("[!] Удаление недоступно. " + reason);
                if (!current.Service) list.Hints.Add(UiLine.Hint("Enter", "Карточка (F4)"));
                if (marked.Contains(current.Sid)) list.Hints.Add(UiLine.Hint("Пробел", "Снять отметку"));
                else if (reason == null) list.Hints.Add(UiLine.Hint("Пробел", "Отметить на удаление"));
                if (marked.Count > 0) list.Hints.Add(UiLine.Hint("F8", "Предпросмотр удаления"));
                list.Hints.Add(UiLine.Hint("F3", "Сведения"));
                if (SessionBlock(current, state) == null) list.Hints.Add(UiLine.Hint("F6", "Завершить сеансы"));
            }
            list.Hints.Add(UiLine.Hint("Ins", "Создать"));
            list.Hints.Add(UiLine.Hint("F5", "Обновить"));
            list.Hints.Add(UiLine.Hint("F2", "Сменить администратора"));
            if (summary != null) list.Notes.Add("[OK] " + summary);
            if (warning != null) list.Notes.Add("[!] " + warning);
            return list;
        }

        internal void Users()
        {
            var marked = new HashSet<string>();
            int pos = 0;
            string selected = null, warning = null, summary = null;
            Snapshot verified = null;
            while (!restart)
            {
                // Consume only the immediately preceding successful save's
                // control read. F5 and all further commands read Windows anew.
                Snapshot state = verified;
                verified = null;
                try
                {
                    if (state == null)
                    {
                        UiConsole.Wait("Пользователи", "Чтение локальных учётных записей...");
                        using (ErrorLog.Measure("Обновление списка")) state = host.Read();
                    }
                }
                catch (Exception ex)
                {
                    var errors = new[] { "[Ошибка] Актуальные данные недоступны.", summary,
                        ErrorLog.Describe(ex), ErrorLog.Write("Обновление пользователей", null, ex) };
                    if (new UiReport("Пользователи", errors, UiLine.Hint("F5", "Обновить")).Read() == ConsoleKey.F5) continue;
                    return;
                }
                var users = state.Users.Where(a => a.Visible).ToList();
                int previouslyMarked = marked.Count;
                pos = RefreshSelection(users, state, marked, selected, pos);
                if (marked.Count < previouslyMarked)
                    warning = "После обновления снято отметок: " + (previouslyMarked - marked.Count) +
                        ". Проверьте выбор перед удалением.";
                if (selected != null && !users.Any(a => a.Sid == selected))
                    warning = "Прежняя учётка недоступна. " + warning;
                for (;;)
                {
                    Account current = users.Count == 0 ? null : users[pos];
                    selected = current == null ? null : current.Sid;
                    var list = UserList(users, state, marked, pos, summary, warning);
                    summary = warning = null;
                    var key = list.Read();
                    if (key == ConsoleKey.Escape) return;
                    if (key == ConsoleKey.F2) { Switch(); break; }
                    if (key == ConsoleKey.F5) break;
                    if (key == ConsoleKey.Insert)
                    {
                        try { selected = EditAccount(host.Read(), null, marked, ref summary, out verified) ?? selected; }
                        catch (Exception e) { Failure("Новая учётка", null, e); }
                        break;
                    }
                    if (current == null) continue;
                    if (key == ConsoleKey.Spacebar)
                    {
                        if (marked.Remove(current.Sid)) continue;
                        string reason = state.Blocked(current, marked);
                        if (reason != null)
                        {
                            warning = "Пропущено. " + reason;
                            if (ErrorLog.FirstRefusal(current.Sid, reason))
                            {
                                var target = Detail(current, state);
                                ErrorLog.State("Отказ при выборе", target, state);
                                warning += "  " + ErrorLog.Write("Выбор пользователя", target, new InvalidOperationException(reason));
                            }
                        }
                        else marked.Add(current.Sid);
                        continue;
                    }
                    if (key == ConsoleKey.F8)
                    {
                        if (marked.Count == 0)
                        {
                            string reason = state.Blocked(current, marked);
                            warning = "Отметьте пользователей пробелом для предпросмотра удаления." +
                                (reason == null ? "" : " Эта запись защищена. " + reason);
                            continue;
                        }
                        if (DeleteMarked(users, marked))
                        {
                            marked.Clear();
                            ErrorLog.Begin();
                        }
                        break;
                    }
                    if (key == ConsoleKey.F3 || key == ConsoleKey.Enter || key == ConsoleKey.F4 || key == ConsoleKey.F6)
                    {
                        try
                        {
                            UiConsole.Wait("Пользователи", "Проверка учётки " + current.Name + "...");
                            var latest = host.Read();
                            var live = latest.Users.SingleOrDefault(a => a.Sid == current.Sid && a.Visible && a.Name == current.Name);
                            if (live == null) throw new InvalidOperationException("Учётка изменилась. Выберите заново.");
                            if (key == ConsoleKey.F3) Details(live, latest, marked);
                            else if (key == ConsoleKey.F4 || key == ConsoleKey.Enter)
                                selected = EditAccount(latest, live, marked, ref summary, out verified) ?? selected;
                            else if (SessionReview(live, latest).Confirm())
                            {
                                ErrorLog.State("До выхода по F6", Detail(live, latest), latest);
                                UiConsole.Wait("Завершение сеансов", live.Name + "  /  " + SessionList(latest, live.Sid));
                                cleanup.EndSessions(latest, live);
                                summary = "Выход подтверждён. Профиль выгружен.";
                            }
                        }
                        catch (Exception e) { Failure("Пользователи", Detail(current, state), e); }
                        break;
                    }
                    pos = Move(pos, users.Count, key, list.PageSize);
                }
            }
        }

        private bool DeleteMarked(List<Account> users, HashSet<string> marked)
        {
            ErrorLog.Note("F8 | отмечено пользователей=" + marked.Count);
            UiConsole.Wait("Пользователи", "Проверка отмеченных учёток...");
            Snapshot latest;
            try { latest = host.Read(); }
            catch (Exception ex)
            {
                Failure("Проверка отмеченных пользователей", null, ex,
                    "Удаление не начато. Проверьте отметки после обновления списка.");
                return false;
            }
            var plans = new List<Plan>();
            var skipped = new List<string>();
            foreach (Account a in Selected(users, marked))
            {
                try
                {
                    var live = latest.Users.SingleOrDefault(u => u.Sid == a.Sid && u.Name == a.Name);
                    if (live == null) throw new InvalidOperationException("Учётка изменилась. Откройте список заново.");
                    plans.Add(cleanup.Select(live, latest, marked));
                }
                catch (Exception ex)
                {
                    ErrorLog.State("До запуска", Detail(a, latest), latest);
                    string log = ErrorLog.Write("Проверка выбора", Detail(a, latest), ex);
                    skipped.Add(a.Name + " - " + ErrorLog.Describe(ex) + "  " + log);
                }
            }
            if (plans.Count == 0)
            {
                UiReport.Show("Нет доступных целей", skipped.Select(item => "[!] " + item).ToArray());
                return false;
            }
            return RunPlans(plans, skipped);
        }

        private static string OldProfileBlock(Profile selected, Snapshot state)
        {
            // A single row may cover several registrations pointing at the same directory.
            if (selected.Path.Length == 0) return "Путь профиля неизвестен.";
            var live = state.Users.FirstOrDefault(u => state.Profiles.Any(x =>
                x.Sid == u.Sid && Paths.Same(x.Path, selected.Path)));
            if (live != null) return "У папки есть владелец " + live.Name + ".";
            bool busy = state.Profiles.Concat(new[] { selected }).Any(p =>
                (p.Sid == selected.Sid || (selected.Path.Length > 0 && Paths.Same(p.Path, selected.Path))) &&
                (p.Loaded || state.Hives.Contains(p.Sid) || state.Sessions.ContainsValue(p.Sid) ||
                    p.Sid == state.Operator || p.Sid == state.RunAs));
            return busy ? "Windows использует профиль. Дождитесь выгрузки и нажмите F5." : null;
        }

        internal static UiList OldView(List<Profile> items, int pos, Snapshot state)
        {
            var view = new UiList("Старые профили", items.Count, pos,
                i => items[i].Path == "" ? "Путь неизвестен - " + items[i].Sid : items[i].Path);
            view.Context.Add("Профили без локальной учётки");
            var p = items[pos];
            view.Notes.Add(p.Sid);
            string reason = OldProfileBlock(p, state);
            if (reason != null) view.Notes.Add("[!] Удаление недоступно. " + reason);
            else view.Hints.Add(UiLine.Hint("Enter", "Предпросмотр удаления"));
            view.Hints.Add(UiLine.Hint("F5", "Обновить"));
            view.Hints.Add(UiLine.Hint("F3", "Путь и SID"));
            return view;
        }

        private void Old()
        {
            UiConsole.Wait("Старые профили", "Поиск на этом ПК...");
            Snapshot state = host.Read();
            var items = OldProfiles.Candidates(state);
            ErrorLog.Note("Папок со старыми регистрациями=" + items.Count);
            if (items.Count == 0)
            {
                UiReport.Show("Старые профили", "Нет регистраций удалённых локальных пользователей.",
                    "Папку без регистрации можно проверить по пути в разделе 2.");
                return;
            }
            int pos = 0;
            for (;;)
            {
                var p = items[pos];
                var view = OldView(items, pos, state);
                var key = view.Read();
                if (key == ConsoleKey.F3)
                {
                    UiReport.Show("Старые профили  /  Сведения", p.Path == "" ? "Путь неизвестен" : p.Path, p.Sid);
                    continue;
                }
                if (key == ConsoleKey.Escape) return;
                if (key == ConsoleKey.F5)
                {
                    UiConsole.Wait("Старые профили", "Обновление списка...");
                    state = host.Read();
                    items = OldProfiles.Candidates(state);
                    if (items.Count == 0)
                    {
                        UiReport.Show("Старые профили", "Старых профилей больше нет.");
                        return;
                    }
                    pos = Math.Max(0, items.FindIndex(x => x.Sid == p.Sid && Paths.Same(x.Path, p.Path)));
                    continue;
                }
                if (key == ConsoleKey.Enter)
                {
                    if (OldProfileBlock(p, state) != null) continue;
                    Plan plan;
                    try
                    {
                        UiConsole.Wait("Старые профили", "Проверка пути и SID...");
                        var fresh = host.Read();
                        plan = cleanup.SelectOld(p.Sid, fresh);
                        if (!Paths.Same(plan.Target.Path, p.Path))
                            throw new InvalidOperationException("Путь изменился. Откройте список заново.");
                    }
                    catch (Exception ex)
                    {
                        Failure("Проверка старого профиля", new Target { Path = p.Path, Sid = p.Sid, Orphan = true }, ex);
                        continue;
                    }
                    if (RunPlans(new List<Plan> { plan }, new List<string>())) return;
                    continue;
                }
                pos = Move(pos, items.Count, key, view.PageSize);
            }
        }

        // Show every line before accepting F9, including long paths in small windows.
        private static bool Review(string title, IEnumerable<string> lines, string prompt, bool logoff, bool save = false)
        {
            if (logoff) prompt = "Пользователи выйдут из Windows. Несохранённые данные могут быть потеряны. " + prompt;
            return new UiReport(title, lines, prompt, save).Confirm();
        }

        internal static int ProcessBatch(IEnumerable<Plan> plans, Action<Plan> run, Action<Plan, Exception> failed)
        {
            int success = 0;
            foreach (Plan p in plans)
            {
                try { run(p); ++success; }
                catch (Exception ex) { failed(p, ex); }
            }
            return success;
        }

        internal static List<string> BatchPreview(List<Plan> plans, List<string> skipped)
        {
            var lines = skipped.Select(e => "Пропуск - " + e).ToList();
            foreach (Plan p in plans)
            {
                Target t = p.Target;
                if (lines.Count > 0) lines.Add("");
                lines.Add(t.Name + (p.Admin ? " [администратор]" : "") + "  /  " + t.Sid);
                lines.Add(t.Path.Length == 0 ? "Без папки профиля" : t.Path);
                if (!p.HasAccount) lines.Add("Учётка отсутствует. Только остатки профиля.");
                lines.AddRange(p.BackupWarnings());
                if (p.Registrations.Any(sid => sid != t.Sid))
                {
                    lines.Add("С той же папкой будут удалены старые регистрации без учёток:");
                    lines.AddRange(p.Registrations.Where(sid => sid != t.Sid));
                }
                if (t.Path.Length != 0 && !p.PathPresent) lines.Add("Папка на диске отсутствует.");
                if (p.Sessions.Length > 0) lines.Add("Выход из сеансов " + String.Join(", ", p.Sessions));
                else if (p.Loaded) lines.Add("Профиль занят. Дождёмся выгрузки.");
            }
            return lines;
        }

        internal static string BatchSummary(int success, int total, int skipped)
        {
            return (success == total && skipped == 0 ? "[OK] " : "[!] ") +
                String.Format("Готово {0} из {1}. Не завершено {2}. Пропущено до запуска {3}.",
                    success, total, total - success, skipped);
        }

        private bool RunPlans(List<Plan> plans, List<string> skipped)
        {
            var lines = BatchPreview(plans, skipped);
            string prompt = plans.Any(p => p.HasAccount)
                ? "Удалить учётки и профили без корзины? Выбрано " + plans.Count
                : "Удалить остатки профиля без корзины?";
            if (!Review("Перед удалением", lines, prompt, plans.Any(p => p.Sessions.Length > 0))) return false;
            ErrorLog.Note("F9 | целей=" + plans.Count + " пропусков=" + skipped.Count);
            var batch = new HashSet<string>(plans.Select(p => p.Target.Sid));
            var failures = new List<string>();
            var results = new List<string>();
            int index = 0;
            int success = ProcessBatch(plans, p => {
                string operation = (++index) + "/" + plans.Count + "  " + p.Target.Name;
                results.Add("");
                results.Add(operation + "  /  " + p.Target.Sid);
                cleanup.RemoveUser(p, batch, step => {
                    ErrorLog.Note(step);
                    results.Add("  " + step);
                    UiConsole.Wait("Удаление", operation + "  /  " + step);
                });
                ErrorLog.Note("Успех | SID " + p.Target.Sid);
                results.Add(p.Target.Orphan ? "[OK] Проверено. Старый профиль удалён." :
                    "[OK] Проверено. Учётка и профиль отсутствуют.");
            }, (p, error) => {
                failures.Add("[Ошибка] " + BatchFailure(p.Target, error));
                results.AddRange(Incomplete(p.Target, error));
            });
            var report = new List<string> { BatchSummary(success, plans.Count, skipped.Count) };
            report.AddRange(failures);
            report.AddRange(skipped.Select(entry => "Пропуск - " + entry));
            report.AddRange(results);
            ErrorLog.Note("Итог пакета | готово=" + success + " ошибок=" + failures.Count + " пропущено=" + skipped.Count);
            string warning = ErrorLog.Finish();
            if (warning != null) report.Insert(1, "[!] " + warning);
            UiReport.Show("Очистка  /  Результаты", report.ToArray());
            return true;
        }

        private static Win32Exception NativeCause(Exception error)
        {
            for (Exception cause = error; cause != null; cause = cause.InnerException)
                if (cause is Win32Exception) return (Win32Exception)cause;
            return null;
        }

        internal static string BatchFailure(Target t, Exception error)
        {
            string stage = t.Stage.Length == 0 ? "Проверка" : t.Stage;
            string reason = error.Message.Split('\r', '\n')[0];
            if (reason.Length > 90) reason = UiText.Fit(reason, 90);
            var native = NativeCause(error);
            if (native != null) stage += " [Windows " + native.NativeErrorCode + "]";
            return t.Name + (t.AccountGone && !t.Orphan ? " (учётки уже нет)" : "") + " - " + stage + ". " + reason;
        }

        internal static IEnumerable<string> CleanupAdvice(Target t, Exception ex)
        {
            var native = NativeCause(ex);
            int code = native == null ? 0 : native.NativeErrorCode;
            if (code == 5 || ex is UnauthorizedAccessException)
                yield return "[!] Windows отказала в доступе. Проверьте права на оставшиеся файлы и папки.";
            if (code == 32 || code == 33 || code == 145 || code == 170 || ex is FileTree.BusyItems)
                yield return "Закройте программы, занявшие файлы. Если не помогло, перезагрузите ПК и повторите.";
            if (t.Saved && t.Stamp.Length > 0 && t.Inventory.Length == 0 && (t.AccountGone || t.Orphan || t.IsFileJob))
                yield return "[!] Состав файлов не подтверждён. Если данные остались, повтор заблокирован. " +
                    "Проверьте их и заново выберите путь в разделе 2 или старый профиль в разделе 3.";
        }

        private List<string> Incomplete(Target t, Exception ex)
        {
            var lines = new List<string> { "[Ошибка] Не завершено. " + ErrorLog.Describe(ex) };
            if (t.AccountGone && !t.Orphan) lines.Insert(0, "[!] Учётная запись уже удалена. Очистка не завершена.");
            cleanup.Diagnose(t);
            string log = ErrorLog.Write(t.Stage, t, ex);
            if (t.Path.Length > 0) lines.Add(t.Path);
            if (t.Stage.Length != 0) lines.Add("Этап - " + t.Stage);
            lines.Add(t.Saved ? "Задание сохранено на этом ПК. Откройте раздел Повторить очистку." :
                "Новое задание повтора не сохранено.");
            lines.AddRange(CleanupAdvice(t, ex));
            lines.Add(log);
            return lines;
        }

        internal static string ReadPath()
        {
            return UiField.FilePath().Read() ?? "";
        }

        private void File()
        {
            var request = new Target();
            try
            {
                string input = ReadPath();
                if (String.IsNullOrEmpty(input)) return;
                UiConsole.Wait("Файлы и папки", "Проверка пути...");
                request.Path = Paths.Parse(input);
                var old = cleanup.ProfileAt(request.Path);
                if (old != null) RunPlans(new List<Plan> { old }, new List<string>());
                else RunFile(cleanup.SelectFile(request.Path), false);
            }
            catch (Exception ex)
            {
                Failure("Проверка пути", request, ex);
            }
        }

        private void RunFile(Target t, bool retry)
        {
            if (retry && !cleanup.PreviewFile(t))
            {
                if (Confirm("Убрать запись из очереди?", "Объект уже отсутствует.", t.Path)) Pending.Forget(t.Key);
                return;
            }
            string prompt = t.Stamp.StartsWith("D-") ? "Удалить папку со всем содержимым без корзины?" :
                "Удалить файл без корзины?";
            if (!Review(retry ? "Повторная проверка" : "Проверка удаления", new[] { t.Path }, prompt, false)) return;
            try
            {
                ErrorLog.Note("F9 | удаление по пути | " + t.Path + " повтор=" + t.Retry);
                UiConsole.Wait("Удаление", t.Path);
                cleanup.RemoveFile(t);
            }
            catch (Exception ex) { UiReport.Show("Очистка", Incomplete(t, ex).ToArray()); return; }
            UiReport.Show("Файлы и папки", "[OK] Проверено. Объект отсутствует.", t.Path);
        }

        internal static string[] RetryInfo(Target t)
        {
            var lines = new List<string>();
            if (t.Invalid) lines.Add("[!] Повреждённая запись. Доступно только удаление задания.");
            else
            {
                if (t.Name.Length != 0) lines.Add("Пользователь  " + t.Name);
                if (t.Path.Length != 0) lines.Add("Путь          " + t.Path);
                if (!t.IsFileJob) lines.Add("SID           " + t.Sid);
            }
            if (t.Stage != "") lines.Add("Этап          " + t.Stage);
            if (t.Reason != "") lines.Add("Причина       " + t.Reason);
            if (t.Invalid) lines.Add("Задание       " + t.Key);
            return lines.ToArray();
        }

        internal static UiList RetryView(List<Target> jobs, int pos)
        {
            var view = new UiList("Повторить очистку", jobs.Count, pos, i => jobs[i].Label);
            var target = jobs[pos];
            view.Context.Add("Задания на этом ПК  " + jobs.Count);
            view.Notes.AddRange(RetryInfo(target));
            if (!target.Invalid) view.Hints.Add(UiLine.Hint("Enter", "Проверить"));
            view.Hints.Add(UiLine.Hint("F3", "Сведения"));
            view.Hints.Add(UiLine.Hint("Del", "Забыть задание"));
            return view;
        }

        private void Retry(List<Target> list)
        {
            int pos = 0;
            for (;;)
            {
                Target t = list[pos];
                var view = RetryView(list, pos);
                var key = view.Read();
                if (key == ConsoleKey.F3) { UiReport.Show("Повторить очистку  /  Сведения", RetryInfo(t)); continue; }
                if (key == ConsoleKey.Escape) return;
                if (key == ConsoleKey.Delete)
                {
                    if (Confirm("Убрать запись из списка? Данные на диске сохранятся.", RetryInfo(t))) Pending.Forget(t.Key);
                    return;
                }
                if (key == ConsoleKey.Enter)
                {
                    ErrorLog.Note("Повтор | предыдущий этап=" + t.Stage + " причина=" + t.Reason);
                    if (t.Invalid) { UiReport.Show("Повторить очистку", RetryInfo(t)); return; }
                    UiConsole.Wait("Повторить очистку", "Проверка задания...");
                    try
                    {
                        if (t.IsFileJob) RunFile(t, true);
                        else RunPlans(new List<Plan> { cleanup.PreviewUser(t) }, new List<string>());
                    }
                    catch (Exception ex) { Failure("Проверка повтора", t, ex); }
                    return;
                }
                pos = Move(pos, list.Count, key, view.PageSize);
            }
        }
    }
}

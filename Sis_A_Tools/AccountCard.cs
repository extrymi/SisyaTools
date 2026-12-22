using System;
using System.Collections.Generic;
using System.Linq;
using System.Security;

namespace SisyaTools
{
    internal partial class WindowsHost
    {
        internal virtual AccountDraft OpenDraft(Snapshot state, Account account) { return AccountDraft.Open(state, account); }
        internal virtual string AccountDates(Account account) { return Accounts.Dates(account); }
    }

    internal sealed partial class Menu
    {
        internal sealed class Field
        {
            internal readonly string Text;
            internal readonly Action Edit;
            internal readonly AccountField Id;
            internal Field(string text, Action edit, AccountField id = AccountField.Other)
            {
                Text = text;
                Edit = edit;
                Id = id;
            }
        }

        private static void ToggleGroup(AccountDraft draft, string group)
        {
            if (!draft.Groups.Remove(group)) draft.Groups.Add(group);
        }

        internal static UiList GroupView(AccountDraft draft, List<string> names, int pos)
        {
            var list = new UiList("Карточка  /  Локальные группы", names.Count, pos,
                i => UiText.CheckBox(draft.Groups.Contains(names[i])) + names[i]);
            list.Context.Add((draft.Name == "" ? "Новая учётка" : draft.Name) + "  /  Выбрано " + draft.Groups.Count);
            list.Hints.Add(UiLine.Hint("Enter/Пробел", "Изменить"));
            list.Hints.Add(UiLine.Hint("Ins", "Добавить по имени"));
            list.Hints.Add(UiLine.Hint("F3", "Название"));
            return list;
        }

        private static void OtherGroups(AccountDraft draft)
        {
            var names = draft.Catalog.Names.OrderBy(g => g, StringComparer.CurrentCultureIgnoreCase).ToList();
            int pos = 0;
            for (;;)
            {
                var list = GroupView(draft, names, pos);
                var key = list.Read();
                if (key == ConsoleKey.F3) { UiReport.Show("Локальная группа", names[pos]); continue; }
                if (key == ConsoleKey.Escape) return;
                if (key == ConsoleKey.Spacebar || key == ConsoleKey.Enter) ToggleGroup(draft, names[pos]);
                else if (key == ConsoleKey.Insert)
                {
                    string input = CardInput.Text("Название группы на этом компьютере", "",
                        title: "Карточка  /  Добавить в группу").Trim();
                    if (input.Length == 0) continue;
                    try
                    {
                        string exact = draft.Catalog.Find(input);
                        draft.Groups.Add(exact);
                        pos = names.IndexOf(exact);
                    }
                    catch (InvalidOperationException ex) { UiReport.Show("Локальные группы", "[!] " + ex.Message); }
                }
                else pos = Move(pos, names.Count, key, list.PageSize);
            }
        }

        internal static List<Field> Fields(AccountDraft d)
        {
            var rows = new List<Field>();
            if (!d.Builtin)
            {
                rows.Add(new Field("Логин              " + (d.Name.Length == 0 ? "нужно указать" : d.Name) +
                    (d.Protected ? "   (защищён)" : ""), () => {
                    if (d.Protected) throw new InvalidOperationException("Владелец сеанса и администратор запуска защищены.");
                    d.Name = CardInput.Text("При переименовании папка профиля сохранит прежний путь.", d.Name,
                        title: "Карточка  /  Логин");
                }, AccountField.Login));
                rows.Add(new Field("Полное имя         " + (String.IsNullOrEmpty(d.FullName) ? "Нет" : d.FullName), () => {
                    d.FullName = CardInput.Text("Можно оставить пустым", d.FullName, title: "Карточка  /  Полное имя");
                }, AccountField.FullName));
                rows.Add(new Field(UiText.CheckBox(d.Groups.Contains(d.Catalog.Admins)) + "Администраторы",
                    () => ToggleGroup(d, d.Catalog.Admins)));
                rows.Add(new Field(UiText.CheckBox(d.Groups.Contains(d.Catalog.Users)) + "Пользователи",
                    () => ToggleGroup(d, d.Catalog.Users)));
                rows.Add(new Field("Все группы (" + d.Groups.Count + ") / по имени", () => OtherGroups(d), AccountField.Groups));
            }
            string password = d.Password == null ? (d.Creating ? "нужно выбрать" : "без изменений") :
                d.Password.Length == 0 ? "будет пустым" : "задан новый";
            rows.Add(new Field("Новый пароль       " + password, () => CardInput.Password(d), AccountField.Password));
            rows.Add(new Field(UiText.CheckBox(d.Password != null && d.Password.Length == 0) +
                (d.Creating ? "Создать с пустым паролем" : "Удалить пароль"),
                () => d.SetPassword(d.Password != null && d.Password.Length == 0 ? null : new SecureString())));
            if (!d.Builtin)
            {
                rows.Add(new Field(UiText.CheckBox(d.NoChange) + "Запретить смену пароля",
                    () => d.NoChange = !d.NoChange, AccountField.NoChange));
                rows.Add(new Field(UiText.CheckBox(d.Permanent) + "Бессрочный пароль", () => d.Permanent = !d.Permanent));
                rows.Add(new Field(UiText.CheckBox(d.MustChange) + "Сменить при следующем входе", () => d.MustChange = !d.MustChange, AccountField.MustChange));
                if (!d.Creating && d.Original.Locked)
                    rows.Add(new Field(UiText.CheckBox(d.Unlock) + "Разблокировать учётную запись", () => d.Unlock = !d.Unlock));
            }
            if (!d.Protected && (!d.Builtin || !d.Original.Disabled))
                rows.Add(new Field(UiText.CheckBox(d.Disabled) + "Отключить учётную запись", () => d.Disabled = !d.Disabled));
            return rows;
        }

        internal static UiList CardView(AccountDraft d, string dates, List<Field> rows, int pos)
        {
            var list = new UiList(d.Creating ? "Пользователи  /  Новая локальная учётка" :
                "Пользователи  /  Карточка", rows.Count, pos, i => rows[i].Text);
            if (!d.Creating)
            {
                var a = d.Original;
                list.Context.Add(a.Name + "  /  " + (a.Disabled ? "Отключена" : "Включена") +
                    (a.Locked ? ", заблокирована" : "") + (a.BuiltinAdmin ? ", встроенная" : "") +
                    (a.Sid == d.Opened.Operator ? ", ваш сеанс" : "") +
                    (a.Sid == d.Opened.RunAs ? ", запуск" : ""));
                list.Context.Add("Сеансы     " + SessionList(d.Opened, a.Sid));
                list.Context.Add("Профиль    " + ProfileValue(a, d.Opened));
                list.Context.Add(dates);
                list.Context.Add("Группы     " + (d.Groups.Count == 0 ? "Нет" : String.Join(", ", d.Groups.OrderBy(g => g))));
                if (d.Builtin)
                {
                    list.Context.Add("Полное имя " + (String.IsNullOrEmpty(a.FullName) ? "Нет" : a.FullName));
                    list.Context.Add("Смена пароля " + (a.NoChange ? "запрещена" : "разрешена") +
                        (a.Expired ? ", требуется при входе" : ""));
                }
            }
            if (rows[pos].Id == AccountField.Login && d.Protected)
                list.Notes.Add("[!] Логин защищён от изменения.");
            else list.Hints.Add(UiLine.Hint("Enter/Пробел", "Изменить"));
            if (!d.Creating) list.Hints.Add(UiLine.Hint("F3", "Подробности"));
            list.Hints.Add(UiLine.Hint("F10", "Проверить изменения"));
            return list;
        }

        private bool PrepareCreation(AccountDraft draft, Plan plan)
        {
            var profiles = new CreationProfile(host);
            Target target = plan.Target;
            var lines = new List<string> { "Создание учётки " + draft.Name, target.Path };
            lines.AddRange(plan.Registrations.Select(sid => "Старая регистрация " + sid));
            lines.AddRange(plan.BackupWarnings());
            if (plan.Registrations.Length == 0) lines.Add("Прежний владелец " + target.Sid);
            if (!Review("Остатки прежнего пользователя", lines, target.Stamp.Length == 0 ?
                "Убрать старую регистрацию отсутствующей папки?" :
                "Удалить прежний профиль со всеми файлами без корзины?", false)) return false;
            UiConsole.Wait("Очистка прежнего профиля", target.Path);
            try
            {
                using (ErrorLog.Measure("Очистка перед созданием"))
                    profiles.Clear(draft.Name, plan, step => {
                        ErrorLog.Step(step); ErrorLog.Note(step);
                        UiConsole.Wait("Очистка прежнего профиля", step);
                    });
                return true;
            }
            catch (Exception e)
            {
                var failure = Incomplete(target, e);
                failure.Insert(0, "[!] Создание приостановлено. Поля карточки сохранены.");
                UiReport.Show("Очистка прежнего профиля", failure.ToArray());
                return false;
            }
        }

        internal List<string> SaveFailure(AccountWriter writer, Target t, ISet<string> marked)
        {
            var result = new List<string>();
            if (writer.Completed.Contains("Сброс пароля"))
                result.Add("[!] Пароль уже изменён. Программа не будет менять его повторно.");
            result.Add("[!] Сохранение прервано на этапе " + writer.Stage + ".");
            var completed = writer.Completed.Where(step => step != "Сброс пароля").ToArray();
            if (completed.Length > 0) result.Add("Выполнено - " + String.Join(", ", completed));
            if (writer.Sid != null && marked.Remove(writer.Sid)) result.Add("Отметка удаления снята.");
            try
            {
                var latest = host.Read();
                ErrorLog.State("После ошибки сохранения", t, latest);
                var live = latest.Users.FirstOrDefault(a => a.Sid == t.Sid);
                if (live != null)
                {
                    result.Add(live.Name + (live.Disabled ? " - отключена" : " - включена"));
                    if (writer.Stage == "Право менять пароль")
                        result.Add(live.NoChange ? "Пользователь не может сам менять пароль." :
                            "Пользователь может сам менять пароль.");
                    string groups = String.Join(", ", host.GroupsOf(live));
                    result.Add("Группы - " + groups);
                    ErrorLog.Note("Группы после сбоя | " + groups);
                }
                else result.Add("Учётка с этим SID при проверке не найдена.");
            }
            catch (Exception read)
            {
                result.Add("[!] Не удалось проверить все изменения. Обновите список через F5.");
                ErrorLog.Note("Контрольное чтение | " + ErrorLog.Describe(read));
            }
            return result;
        }

        private string EditAccount(Snapshot state, Account account, HashSet<string> marked, ref string summary,
            out Snapshot verified)
        {
            verified = null;
            if (account != null && account.Service)
            {
                UiReport.Show("Пользователи", "[!] Учётка службы защищена. Доступны только сведения.");
                Details(account, state, marked);
                return account.Sid;
            }
            using (var d = host.OpenDraft(state, account))
            {
                int pos = 0;
                string dates = account == null ? "" : host.AccountDates(account);
                bool touched = false;
                for (;;)
                {
                    var rows = Fields(d);
                    var list = CardView(d, dates, rows, pos);
                    var key = list.Read();
                    if (key == ConsoleKey.Escape)
                    {
                        if (!touched || d.Changes().Count == 0 || Confirm("Отменить несохранённые изменения?", "Карточка пользователя", d.Name))
                            return account == null ? null : account.Sid;
                        continue;
                    }
                    if (key == ConsoleKey.F3 && !d.Creating)
                    {
                        try
                        {
                            var latest = host.Read();
                            var live = latest.Users.SingleOrDefault(a => a.Sid == account.Sid && a.Visible);
                            if (live == null) throw new InvalidOperationException("Учётка больше недоступна. Обновите список.");
                            Details(live, latest, marked);
                        }
                        catch (Exception e)
                        {
                            Failure("Сведения о пользователе", Detail(account, state), e, "Черновик сохранён в карточке.");
                        }
                        continue;
                    }
                    if (key == ConsoleKey.Enter || key == ConsoleKey.Spacebar)
                    {
                        try { rows[pos].Edit(); touched = true; }
                        catch (InvalidOperationException e) { UiReport.Show("Карточка", "[!] " + e.Message); }
                        continue;
                    }
                    if (key != ConsoleKey.F10) { pos = Move(pos, rows.Count, key, list.PageSize); continue; }
                    AccountWriter writer;
                    try
                    {
                        var changes = d.Changes();
                        if (changes.Count == 0) { UiReport.Show("Карточка", "Нет изменений."); continue; }
                        Plan previous;
                        UiConsole.Wait("Карточка", "Проверка изменений...");
                        using (ErrorLog.Measure("F10 - подготовка сводки"))
                            writer = AccountWriter.Prepare(host, d, out previous);
                        if (previous != null && !PrepareCreation(d, previous)) continue;
                        if (!d.Creating)
                        {
                            changes.Insert(0, account.Name + "   " + account.Sid);
                            if (state.LoggedIn(account.Sid).Length != 0 && !d.Groups.SetEquals(d.InitialGroups))
                                changes.Add("Пользователь в системе. Чтобы обновить права, ему нужно выйти и войти заново.");
                        }
                        if (!Review("Карточка  /  Было -> станет", changes, "Сохранить изменения для " + d.Name + "?", false, true)) continue;
                    }
                    catch (Exception e)
                    {
                        var fieldError = e as AccountFieldError;
                        if (fieldError != null)
                        {
                            int index = rows.FindIndex(row => row.Id == fieldError.Field);
                            if (index >= 0) pos = index;
                            UiReport.Show("Карточка  /  Проверьте поле", "[!] " + fieldError.Message,
                                "Изменения не применены. Вернитесь к редактированию.");
                        }
                        else Failure("Проверка карточки", account == null ? new Target { Name = d.Name } : Detail(account, state), e);
                        continue;
                    }
                    UiConsole.Wait("Карточка  /  Сохранение", d.Name);
                    try
                    {
                        writer.Progress = step => UiConsole.Wait("Карточка  /  Сохранение", step);
                        using (ErrorLog.Measure(d.Creating ? "Enter - создание" : "Enter - сохранение"))
                            writer.Save();
                        verified = writer.Verified;
                        summary = (d.Creating ? "Создана учётка " : "Изменения сохранены - ") + d.Name;
                        if (marked.Remove(writer.Sid)) summary += ". Отметка удаления снята.";
                    }
                    catch (Exception e)
                    {
                        var t = new Target { Name = d.Name, Sid = writer.Sid ?? "", Stage = writer.Stage };
                        if (d.Creating && !writer.CreationAttempted)
                        {
                            Failure(writer.Stage, t, e, "Создание не запускалось. Поля сохранены в карточке. Проверьте их перед повтором.");
                            continue;
                        }
                        var result = SaveFailure(writer, t, marked);
                        Failure(writer.Stage, t, e, result.ToArray());
                    }
                    return writer.Sid;
                }
            }
        }
    }
}

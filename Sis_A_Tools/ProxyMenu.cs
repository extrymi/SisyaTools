using System;
using System.Collections.Generic;
using System.Linq;

namespace SisyaTools
{
    internal sealed partial class Menu
    {
        private static bool ProxyFlag(int i) { return i == 0 || i == 1 || i == 3 || i == 6; }

        private static string ProxyValue(int i, string value)
        {
            if (ProxyFlag(i)) return value == "1" ? "[X]" : "[ ]";
            return String.IsNullOrEmpty(value) ? "Нет" : UiText.Visible(value);
        }

        internal static IEnumerable<string> ProxyPreview(ProxyUser user, ProxySettings next)
        {
            yield return "Пользователь - " + UiText.Visible(user.Name) + "   " + user.Sid;
            yield return "Профиль - " + UiText.Visible(user.Path);
            var old = user.Before.Values();
            var values = next.Values();
            for (int i = 0; i < old.Length; ++i)
                if (old[i] != values[i])
                    yield return ProxyDraft.Labels[i] + "  " + ProxyValue(i, old[i]) + " -> " + ProxyValue(i, values[i]);
            yield return "После записи - " + next.Summary;
            yield return "Только LAN. Доступ к сайтам может прерваться. Возможно, потребуется заново открыть браузер.";
        }

        internal static UiList ProxyList(List<ProxyUser> users, HashSet<string> chosen, int index)
        {
            var view = new UiList("Прокси LAN / Пользователи", users.Count, index, i => {
                var u = users[i];
                string mark = u.Skip != null ? "[-] " : UiText.CheckBox(chosen.Contains(u.Sid));
                return mark + u.Name + " / " + (u.Skip ?? (u.SessionOwner ? "Владелец сеанса" : "Администратор запуска"));
            });
            int count = users.Count(u => u.Skip == null && chosen.Contains(u.Sid));
            view.Context.Add("Отмечено  " + count);
            if (count > 0) view.Hints.Add(UiLine.Hint("Enter", "Выбрать"));
            if (users.Count != 0)
            {
                var user = users[index];
                if (user.Skip == null) view.Hints.Add(UiLine.Hint("Пробел", "Отметить"));
                view.Notes.Add(user.Skip ?? user.Sid);
                view.Hints.Add(UiLine.Hint("F3", "Сведения"));
            }
            if (users.Any(u => u.Skip == null)) view.Hints.Add(UiLine.Hint("1", "Все доступные"));
            if (count > 0) view.Hints.Add(UiLine.Hint("0", "Снять все"));
            return view;
        }

        private static List<ProxyUser> PickProxyUsers(List<ProxyUser> current)
        {
            UiConsole.Wait("Прокси LAN", "Чтение профилей...");
            var users = ProxyUser.ListUsers();
            var chosen = new HashSet<string>(current.Select(u => u.Sid));
            var available = users.Where(u => u.Skip == null).ToList();
            int index = 0;
            for (;;)
            {
                var view = ProxyList(users, chosen, index);
                var key = view.Read();
                if (key == ConsoleKey.Escape) return null;
                if (users.Count == 0) continue;
                var user = users[index];
                if (key == ConsoleKey.Enter)
                {
                    var selected = available.Where(u => chosen.Contains(u.Sid)).ToList();
                    if (selected.Count > 0) return selected;
                    UiReport.Show("Прокси LAN", "[!] Отметьте хотя бы одну доступную учётку.");
                }
                else if (key == ConsoleKey.F3)
                    UiReport.Show("Прокси LAN / Сведения", UiText.Visible(user.Name), user.Sid,
                        UiText.Visible(user.Skip ?? user.Path));
                else if (UiMenu.Digit(key) == 1) chosen.UnionWith(available.Select(u => u.Sid));
                else if (UiMenu.Digit(key) == 0) chosen.Clear();
                else if (key == ConsoleKey.Spacebar && user.Skip == null)
                {
                    if (!chosen.Add(user.Sid)) chosen.Remove(user.Sid);
                }
                else index = Move(index, users.Count, key, view.PageSize);
            }
        }

        private static IEnumerable<string> ProxyChanges(IEnumerable<ProxyBatch> items)
        {
            foreach (var item in items)
            {
                if (item.Skip != null) yield return "Пропуск - " + item.Label + " - " + item.Skip;
                else if (!item.Changed) yield return item.Label + " - без изменений.";
                else foreach (string line in ProxyPreview(item.User, item.Next)) yield return line;
            }
        }

        internal static UiForm ProxyForm(List<ProxyUser> users, string[] initial, ProxyDraft edit)
        {
            var form = new UiForm("Сеть / Прокси LAN", "Изменить");
            form.Context.Add("Пользователи (" + users.Count + ")  " + String.Join(", ", users.Select(u => u.Name)));
            foreach (var u in users) form.Details.Add(UiText.Visible(u.Name) + "  " + u.Sid);
            for (int i = 0; i < initial.Length; ++i)
            {
                string value = edit.Fields[i] ?? initial[i];
                string text = value == null ? "Разные" : ProxyValue(i, value);
                string label = ProxyDraft.Labels[i];
                form.Add(i + 1, (i == 6 ? "Обход локальных" : label).PadRight(19) + text);
                form.Details.Add(label + "  " + text);
            }
            if (edit.Fields.Any(v => v != null)) form.Notes.Add("Изменения ещё не применены.");
            form.Hints.Add(UiLine.Hint("F2", "Пользователи"));
            form.Hints.Add(UiLine.Hint("F10", "Проверить изменения"));
            return form;
        }

        private static void ProxyEditor()
        {
            var users = new List<ProxyUser>();
            UiConsole.Wait("Сеть / Прокси LAN", "Чтение параметров владельца сеанса...");
            try { users.Add(ProxyUser.Read(true)); }
            catch (Exception ex) { UiReport.Show("Прокси LAN", NetworkCommands.Failure(ex)); }
            var edit = new ProxyDraft();
            int focus = 1;
            for (;;)
            {
                var initial = users.Count == 0 ? new string[0] : ProxyBatch.Common(users);
                var key = ConsoleKey.F2;
                int digit = users.Count == 0 ? -1 : ProxyForm(users, initial, edit).Read(ref focus, out key);
                if (key == ConsoleKey.Escape) return;
                if (key == ConsoleKey.F2)
                {
                    List<ProxyUser> selected;
                    try { selected = PickProxyUsers(users); }
                    catch (Exception ex)
                    {
                        UiReport.Show("Прокси LAN", NetworkCommands.Failure(ex));
                        if (users.Count == 0) return;
                        continue;
                    }
                    if (selected == null) { if (users.Count == 0) return; continue; }
                    if (edit.Fields.Any(v => v != null) && !Review("Прокси LAN", users.Select(u => UiText.Visible(u.Name) + "  " + u.Sid),
                        "Отменить черновик и изменить выбор?", false)) continue;
                    users = selected;
                    edit = new ProxyDraft();
                    continue;
                }
                int field = digit - 1;
                if (field >= 0 && field < initial.Length)
                {
                    string value = edit.Fields[field] ?? initial[field];
                    if (ProxyFlag(field))
                    {
                        string next = value == "1" ? "0" : value == "0" && initial[field] == null ? null : "1";
                        edit.Fields[field] = next == initial[field] ? null : next;
                    }
                    else
                    {
                        string input = CardInput.Text(ProxyDraft.Labels[field], value, 2048, "Прокси LAN");
                        if (input != value) edit.Fields[field] = input == initial[field] ? null : input;
                    }
                }
                if (key != ConsoleKey.F10) continue;
                var items = ProxyBatch.Prepare(users, edit);
                if (!items.Any(item => item.Changed))
                {
                    UiReport.Show("Прокси LAN / Проверка", ProxyChanges(items).ToArray());
                    continue;
                }
                if (!Review("Прокси LAN / Было -> станет", ProxyChanges(items), "Применить показанные параметры LAN?", false, true)) continue;
                var results = new List<string>();
                foreach (var item in items)
                {
                    UiConsole.Wait("Прокси LAN", "Проверка и запись  " + (results.Count + 1) + "/" + items.Count);
                    results.Add(ErrorLog.NetworkChange("Прокси LAN", () => item.Run((u, next) => u.Apply(next))));
                }
                UiReport.Show("Прокси LAN / Результаты", results.ToArray());
                return;
            }
        }
    }
}

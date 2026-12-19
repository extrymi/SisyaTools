using System;
using System.Collections.Generic;
using System.Linq;

namespace SisyaTools
{
    internal sealed partial class Menu
    {
        private static string HostLabel(HostEntry entry)
        {
            return entry.Number + (entry.Disabled ? "  # " : "  + ") +
                (entry.Issue == "" ? "" : "[!] " + entry.Issue + "  ") + entry.Ip + "  " + String.Join(" ", entry.Names);
        }

        internal static UiForm HostForm(HostEntry entry, string ip, string names, string comment)
        {
            var form = new UiForm("hosts / " + (entry == null ? "Новая запись" : "Строка " + entry.Number), "Выбрать");
            form.Context.Add(entry != null && entry.Disabled ? "Запись выключена" : "Активная запись");
            string[] labels = { "IP", "Имена", "Комментарий" };
            string[] values = { ip, names, comment };
            for (int i = 0; i < values.Length; ++i)
            {
                string text = labels[i].PadRight(14) + (String.IsNullOrEmpty(values[i]) ? "Нет" : UiText.Visible(values[i]));
                form.Add(i + 1, text);
                form.Details.Add(text);
            }
            form.Add(0, "В черновик");
            form.Notes.Add("Файл изменится только после сохранения по F10 и Enter.");
            return form;
        }

        private static string EditHost(HostEntry entry)
        {
            string ip = entry == null ? "" : entry.Ip;
            string names = entry == null ? "" : String.Join(" ", entry.Names);
            string comment = entry == null ? "" : entry.Comment;
            int focus = 0;
            for (;;)
            {
                ConsoleKey key;
                int digit = HostForm(entry, ip, names, comment).Read(ref focus, out key);
                if (key == ConsoleKey.Escape) return null;
                if (digit < 0) continue;
                if (digit != 0)
                {
                    if (digit == 1) ip = CardInput.Text("IPv4 или IPv6", ip, title: "hosts / Адрес");
                    if (digit == 2) names = CardInput.Text("Имена через пробел", names, title: "hosts / Имена");
                    if (digit == 3) comment = CardInput.Text("Комментарий", comment, title: "hosts / Комментарий");
                    focus = 0;
                    continue;
                }
                if (entry != null && ip == entry.Ip && names == String.Join(" ", entry.Names) && comment == entry.Comment)
                    return null;
                string text = ip + "\t" + names + (comment == "" ? "" : "  # " + comment);
                var parsed = HostEntry.Parse(text, 1);
                if (parsed == null || !parsed.Valid || parsed.Ip != ip || names.Contains("#") || names.Trim().Length == 0)
                {
                    focus = parsed == null || parsed.Ip != ip || !parsed.ValidIp ? 1 : 2;
                    UiReport.Show("hosts / Запись", "[!] Проверьте IP и имена.",
                        "Неизвестную конструкцию можно сохранить в текстовом режиме.");
                    continue;
                }
                return entry != null && entry.Disabled ? "# " + text : text;
            }
        }

        private static void RestoreHosts(HostsFile file, NetworkCommands commands)
        {
            string previous = file.Draft.Text;
            file.Draft.Reset();
            bool saved = false;
            try
            {
                if (!file.Changed && previous == file.OriginalText)
                {
                    UiReport.Show("hosts", "Стандартные параметры уже установлены.");
                    return;
                }
                var warning = new[] { "Весь компьютер. Все записи и текущий черновик заменятся стандартным набором.",
                    "Активных правил не останется. Перед записью создаётся копия, после неё очищается кеш DNS." };
                if (!Review("hosts / Восстановление", warning.Concat(file.Draft.Changes(file.OriginalText)),
                    "Восстановить стандартный hosts?", false)) return;
                saved = CommitHosts(file, commands);
            }
            finally { if (!saved) file.Draft.SetText(previous); }
        }

        private static bool SaveHosts(HostsFile file, NetworkCommands commands)
        {
            if (!file.Changed) { UiReport.Show("hosts", "Изменений нет."); return true; }
            if (!Review("hosts / Было -> станет", new[] { "Весь компьютер", "" }.Concat(file.Draft.Changes(file.OriginalText)),
                "Сохранить с резервной копией и очистить кеш DNS?", false, true)) return false;
            return CommitHosts(file, commands);
        }

        private static bool CommitHosts(HostsFile file, NetworkCommands commands)
        {
            bool saved = false;
            UiConsole.Wait("hosts / Весь компьютер", "Проверка копии и сохранение...");
            string result = ErrorLog.NetworkChange("Сохранение hosts", () => {
                try
                {
                    string message = file.Save(commands.ClearCache);
                    saved = true;
                    return message;
                }
                catch (Exception ex)
                {
                    return "Сохранение не подтверждено. " + NetworkCommands.ChangeFailure(
                        file.Backup == null ? "Проверка оригинала и копии" : "Запись и сверка", ex);
                }
            });
            var lines = new List<string> { saved ? result : "[Ошибка] " + result };
            if (!saved)
            {
                lines.Add(file.OriginalState());
                if (file.Backup != null) lines.Add("Копия - " + file.Backup);
                if (file.Temporary != null) lines.Add("Проверьте временный файл - " + file.Temporary);
            }
            UiReport.Show("hosts / Весь компьютер", lines.ToArray());
            return saved;
        }

        private static bool LeaveHosts(HostsFile file, NetworkCommands commands)
        {
            if (!file.Changed) return true;
            var key = new UiReport("hosts / Черновик", new[] {
                "[!] Есть несохранённые изменения.", "Esc вернёт к правке без записи."
            }, UiLine.Hint("F10", "Проверить и сохранить"), UiLine.Hint("Del", "Сбросить правки")).Read();
            return key == ConsoleKey.Delete || key == ConsoleKey.F10 && SaveHosts(file, commands);
        }

        internal static UiReport HostsView(HostsDocument draft, int line)
        {
            return new UiReport("hosts / Просмотр черновика", draft.Lines.Select((row, i) =>
                (i + 1) + "  " + UiText.Visible(row.Text.Replace("\t", "[Tab]")))) { InitialLine = line - 1 };
        }

        internal static UiList HostsList(List<HostEntry> entries, int index, bool changed)
        {
            var view = new UiList("Сеть / hosts", entries.Count, index, i => HostLabel(entries[i]));
            view.Context.Add("Весь компьютер / " + (changed ? "Черновик изменён" : "Без изменений"));
            if (entries.Count > 0)
            {
                var entry = entries[index];
                view.Hints.Add(UiLine.Hint("Enter", "Изменить"));
                if (entry.Valid) view.Hints.Add(UiLine.Hint("Пробел", entry.Disabled ? "Включить" : "Выключить"));
                view.Hints.Add(UiLine.Hint("Del", "Убрать"));
                if (entry.Issue != "") view.Notes.Add("[!] " + entry.Issue);
                view.Notes.Add("Строка " + entry.Number + (entry.Disabled ? " / Выключена" : " / Не закомментирована"));
            }
            view.Hints.Add(UiLine.Hint("Ins", "Добавить"));
            view.Hints.Add(UiLine.Hint("F3", "Просмотр"));
            view.Hints.Add(UiLine.Hint("F4", "Текст"));
            view.Hints.Add(UiLine.Hint("F5", "Перечитать"));
            view.Hints.Add(UiLine.Hint("F8", "Восстановить"));
            if (changed) view.Hints.Add(UiLine.Hint("F10", "Сохранить"));
            return view;
        }

        private static void HostsEditor(NetworkCommands commands, int line)
        {
            UiConsole.Wait("Сеть / hosts", "Чтение файла...");
            HostsFile file;
            try { file = HostsFile.OpenSystem(); }
            catch (Exception ex) { UiReport.Show("Чтение hosts", NetworkCommands.Failure(ex)); return; }
            List<HostEntry> entries = file.Draft.Analyze();
            int index = Math.Max(0, entries.FindIndex(row => row.Number >= line));
            bool changed = false;
            for (;;)
            {
                var entry = entries.Count == 0 ? null : entries[index];
                var view = HostsList(entries, index, changed);
                var key = view.Read();
                if (key == ConsoleKey.Escape || key == ConsoleKey.F5)
                {
                    if (!LeaveHosts(file, commands)) continue;
                    if (key == ConsoleKey.Escape) return;
                    try { file = HostsFile.OpenSystem(); }
                    catch (Exception ex) { UiReport.Show("Чтение hosts", NetworkCommands.Failure(ex)); changed = file.Changed; continue; }
                }
                else if (key == ConsoleKey.F8) RestoreHosts(file, commands);
                else if (key == ConsoleKey.F3)
                {
                    var report = HostsView(file.Draft, entry == null ? 1 : entry.Number);
                    while (report.Read() != ConsoleKey.Escape) { }
                    continue;
                }
                else if (key == ConsoleKey.F4)
                {
                    line = FreeText(file, commands, entry == null ? line : entry.Number);
                    changed = file.Changed;
                    entries = file.Draft.Analyze();
                    index = entries.FindIndex(row => row.Number >= line);
                    if (index < 0) index = Math.Max(0, entries.Count - 1);
                    continue;
                }
                else if (key == ConsoleKey.F10) { SaveHosts(file, commands); changed = file.Changed; continue; }
                else if (key == ConsoleKey.Insert || key == ConsoleKey.Enter && entry != null)
                {
                    string record = EditHost(key == ConsoleKey.Insert ? null : entry);
                    if (record == null) continue;
                    if (key == ConsoleKey.Insert) { file.Draft.Add(record); index = entries.Count; }
                    else file.Draft.Lines[entry.Number - 1].Text = record;
                }
                else if (entry != null && key == ConsoleKey.Delete) file.Draft.Remove(entry.Number - 1);
                else if (entry != null && key == ConsoleKey.Spacebar && entry.Valid) file.Draft.Toggle(entry.Number - 1);
                else
                {
                    if (entry != null) index = Move(index, entries.Count, key, view.PageSize);
                    continue;
                }
                changed = file.Changed;
                entries = file.Draft.Analyze();
                index = Math.Max(0, Math.Min(index, entries.Count - 1));
            }
        }
    }
}

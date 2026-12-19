using System;
using System.Collections.Generic;

namespace SisyaTools
{
    internal enum StackChoice { Winsock, TcpIp, Both }

    internal sealed class StackReset
    {
        internal bool RebootNeeded { get; private set; }
        internal readonly List<string> Details = new List<string>();
        // Even a failing netsh can request a reboot after some changes. Keep the decision with the operator.
        internal bool OfferReboot { get { return RebootNeeded || Details.Count != 0; } }

        internal string Apply(StackChoice choice, NetworkCommands commands)
        {
            var results = new List<string>();
            if (choice == StackChoice.Winsock || choice == StackChoice.Both)
                results.Add(Run("Winsock", commands.ResetWinsock));
            if (choice == StackChoice.TcpIp || choice == StackChoice.Both)
                results.Add(TcpIp(commands));
            return String.Join("\n", results);
        }

        private string TcpIp(NetworkCommands commands)
        {
            return Run("TCP/IP", () => commands.ResetTcpIp(text => {
                foreach (string line in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    Details.Add(UiText.Visible(line));
            }));
        }

        private string Run(string name, Action command)
        {
            try
            {
                command();
                RebootNeeded = true;
                ErrorLog.Note(name + " | netsh завершился с кодом 0");
                return name + " - netsh завершился с кодом 0.";
            }
            catch (Exception ex)
            {
                ErrorLog.NetworkIssue(name + " | сброс не подтверждён", ex);
                return name + " - сброс не подтверждён. " + NetworkCommands.Failure(ex) +
                    " Возможны частичные изменения. Проверьте состояние Windows.";
            }
        }
    }

    internal sealed partial class Menu
    {
        internal static string ResetPage(int build)
        {
            return build >= 22000 ? "ms-settings:network-advancedsettings" : "ms-settings:network-status";
        }

        private static void WindowsReset(NetworkCommands commands)
        {
            int build = Environment.OSVersion.Version.Build;
            string path = "Сеть и Интернет -> " + (build >= 22000 ? "Дополнительные сетевые параметры" : "Состояние") +
                " -> Сброс сети -> Сбросить сейчас.";
            var details = new[] {
                "Весь компьютер. После F9 утилита сама подтвердит полный сброс в Windows.",
                "Связь прервётся, адаптеры будут переустановлены. Отменить сброс нельзя.",
                "Статические IP, шлюзы и DNS могут быть потеряны. Сохраните параметры и документы.",
                "Может потребоваться заново установить VPN и создать виртуальные коммутаторы.",
                "Категория сети может измениться. Перезагрузкой управляет Windows.",
                "Не переключайте окна, пока утилита работает с параметрами Windows."
            };
            if (!Review("Полный сброс сети Windows", details, "Запустить полный сброс с перезагрузкой?", false)) return;
            UiConsole.Wait("Сброс сети / Весь компьютер", "Запуск сброса через Windows...");
            string result = ErrorLog.NetworkChange("Полный сброс", () => {
                try { return commands.ResetWindowsNetwork(); }
                catch (Exception ex) { return "Не удалось запустить сброс. " + NetworkCommands.ChangeFailure("Запуск", ex); }
            });
            UiReport.Show("Сброс сети / Весь компьютер", result, "",
                "Только если сброс не был запущен, ручной путь - " + path);
        }

        internal static UiForm ResetForm()
        {
            var form = new UiForm("Сеть / Сброс сети", "Открыть");
            form.Add(1, "Полный сброс сети Windows");
            form.Add(2, "Продвинутые параметры");
            form.Notes.Add("[!] Полный сброс затронет весь компьютер. Связь прервётся.");
            return form;
        }

        private static void ResetMenu(NetworkReader reader, NetworkCommands commands, NetworkAdapter selected)
        {
            var form = ResetForm();
            int focus = 1;
            for (;;)
            {
                ConsoleKey key;
                int digit = form.Read(ref focus, out key);
                if (key == ConsoleKey.Escape) return;
                if (digit == 1) WindowsReset(commands);
                if (digit == 2) AdvancedNetwork(reader, commands, selected);
            }
        }

        private static void ResetStack(NetworkCommands commands, StackChoice choice)
        {
            string name = choice == StackChoice.Both ? "Winsock и TCP/IP" :
                choice == StackChoice.TcpIp ? "TCP/IP" : "Winsock";
            var details = new List<string> { "Весь компьютер. Возможна потеря связи. Сохраните работу." };
            if (choice != StackChoice.TcpIp)
                details.Add("Будет сброшен каталог Winsock. Сторонние поставщики LSP будут удалены.");
            if (choice != StackChoice.Winsock)
                details.Add("Могут быть потеряны статические адреса, шлюзы и DNS всех адаптеров.");
            if (choice == StackChoice.Both)
                details.Add("Обе команды будут выполнены по очереди, даже если первая вернёт ошибку.");
            details.Add("Сохраните нужные сетевые параметры до сброса.");
            details.Add("Может потребоваться перенастройка сетевых программ. Нужна перезагрузка.");
            if (!Review("Сброс " + name, details, "Сбросить " + name + "?", false)) return;
            var reset = new StackReset();
            UiConsole.Wait("Сброс / Весь компьютер", "Выполняется сброс " + name + "...");
            string result = ErrorLog.NetworkChange("Сброс " + name, () => reset.Apply(choice, commands));
            var report = StackReport(reset, choice, result);
            for (;;)
            {
                var key = report.Read();
                if (key == ConsoleKey.Escape) return;
                if (key == ConsoleKey.F3 && reset.Details.Count > 0) ReadReport("TCP/IP / netsh", reset.Details);
                if (report.Accept(key)) break;
            }
            try { commands.Reboot(); }
            catch (Exception ex) { Failure("Перезагрузка после сброса сети", null, ex); }
        }

        internal static UiReport StackReport(StackReset reset, StackChoice choice, string result)
        {
            var lines = new List<string> { result };
            if (choice != StackChoice.Winsock)
            {
                lines.Add("[!] Возможен частичный отказ. Проверьте адреса и шлюзы после перезагрузки.");
                lines.Add("В разделе Сеть проверьте режим IP. Для DHCP выберите 1, для статики введите её заново.");
            }
            const string title = "Результат сброса / Весь компьютер";
            if (!reset.OfferReboot) return new UiReport(title, lines);
            lines.Add(reset.RebootNeeded ? "[!] Для завершения нужна перезагрузка." :
                "[!] Если Windows запросила перезагрузку, перезагрузите ПК.");
            var report = UiReport.Restart(title, lines.ToArray());
            if (reset.Details.Count > 0) report.Hint("F3", "Сообщения Windows");
            return report;
        }

        internal static UiForm AdvancedForm(NetworkAdapter current)
        {
            var form = new UiForm("Сброс сети / Продвинутые параметры", "Выбрать");
            if (current != null)
            {
                form.Context.Add(current.Label);
                form.Details.Add(current.Label);
            }
            if (current != null && current.Admin == NetworkAdapter.Up)
            {
                form.Add(1, "Перезапустить адаптер");
                form.Add(2, "Освободить и обновить адрес DHCP");
                form.Notes.Add("1 и 2 - только выбранный адаптер.");
            }
            else form.Notes.Add("[!] Для 1 и 2 выберите включённый адаптер по F4 в разделе Сеть.");
            form.Add(3, "Очистить кеш DNS");
            form.Add(4, "Сбросить Winsock");
            form.Add(5, "Сбросить TCP/IP");
            form.Add(6, "Сбросить Winsock и TCP/IP");
            form.Notes.Add("3-6 - весь компьютер. Команда 3 очищает кеш сразу.");
            return form;
        }

        private static void AdvancedNetwork(NetworkReader reader, NetworkCommands commands, NetworkAdapter selected)
        {
            int focus = 1;
            for (;;)
            {
                NetworkAdapter current = null;
                try { if (selected != null) current = selected.Find(reader.Adapters()); }
                catch (Exception ex) { UiReport.Show("Сброс сети", NetworkCommands.Failure(ex)); }
                if ((current == null || current.Admin != NetworkAdapter.Up) && focus < 3) focus = 4;
                ConsoleKey key;
                int digit = AdvancedForm(current).Read(ref focus, out key);
                if (key == ConsoleKey.Escape) return;
                if (digit >= 4 && digit <= 6)
                {
                    ResetStack(commands, digit == 4 ? StackChoice.Winsock : digit == 5 ? StackChoice.TcpIp : StackChoice.Both);
                    continue;
                }
                if (digit == 3)
                    NetworkResult("Кеш DNS", "Весь компьютер", () => NetworkCommands.Flush(commands.ClearCache));
                if (digit != 1 && digit != 2) continue;
                if (current == null || current.Admin != NetworkAdapter.Up) continue;
                var data = reader.Settings(current);
                var edit = new NetworkEdit(reader, commands, current, data);
                if (digit == 1)
                {
                    if (!Review("Перезапуск адаптера", new[] { current.Label, "Связь прервётся до повторного включения." },
                        "Отключить и снова включить этот адаптер?", false)) continue;
                    NetworkResult("Перезапуск адаптера", current.Label, edit.Restart);
                }
                else
                {
                    string restriction = edit.LeaseRestriction();
                    if (restriction != null) { UiReport.Show("Аренда DHCP", restriction, current.Label); continue; }
                    if (!Review("Аренда DHCP", new[] { current.Label, "Сейчас IPv4 - " + NetworkSettings.DisplayAddresses(data.Addresses),
                        "Связь прервётся. Если сервер DHCP недоступен, адаптер может остаться без адреса." },
                        "Освободить адрес и запросить новый?", false)) continue;
                    NetworkResult("Аренда DHCP", current.Label, edit.RefreshLease);
                }
            }
        }
    }
}

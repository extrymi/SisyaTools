using System;
using System.Collections.Generic;

namespace SisyaTools
{
    internal sealed partial class Menu
    {
        internal static UiList AdapterList(NetworkAdapter[] choices, int index, bool showAll)
        {
            var view = new UiList("Сеть / Выбор адаптера", choices.Length, index, i => choices[i].Label);
            view.Empty = "Нет подходящих адаптеров.";
            view.Context.Add(showAll ? "Все адаптеры" : "Физические адаптеры");
            if (choices.Length != 0)
            {
                view.Hints.Add(UiLine.Hint("Enter", "Выбрать"));
                view.Hints.Add(UiLine.Hint("F2", "Сведения"));
                view.Notes.Add(choices[index].Description);
            }
            view.Hints.Add(UiLine.Hint("F3", showAll ? "Только физические" : "Показать все"));
            return view;
        }

        private static NetworkAdapter ChooseAdapter(List<NetworkAdapter> adapters, NetworkAdapter current)
        {
            bool showAll = current != null && Array.IndexOf(NetworkAdapter.Choices(adapters, false), current) < 0;
            var choices = NetworkAdapter.Choices(adapters, showAll);
            int index = Math.Max(0, Array.IndexOf(choices, current));
            for (;;)
            {
                var view = AdapterList(choices, index, showAll);
                ConsoleKey key = view.Read();
                if (key == ConsoleKey.Escape) return current;
                if (key == ConsoleKey.F3)
                {
                    var focused = choices.Length == 0 ? current : choices[index];
                    showAll = !showAll;
                    choices = NetworkAdapter.Choices(adapters, showAll);
                    index = Math.Max(0, Array.IndexOf(choices, focused));
                }
                else if (choices.Length != 0)
                {
                    if (key == ConsoleKey.Enter) return choices[index];
                    if (key == ConsoleKey.F2)
                        UiReport.Show("Сеть / Адаптер", choices[index].Label, UiText.Visible(choices[index].Description),
                            "GUID  " + choices[index].Id);
                    index = Move(index, choices.Length, key, view.PageSize);
                }
            }
        }

        private static void NetworkResult(string name, string scope, Func<string> apply)
        {
            UiConsole.Wait("Сеть / " + name, "Выполняется операция...");
            UiReport.Show("Сеть / " + name, ErrorLog.NetworkChange(name, apply), "", scope);
        }

        internal static UiForm IpForm(string adapter, IPDraft draft, bool dhcp)
        {
            var form = new UiForm("Сеть / Настроить IPv4", "Изменить");
            form.Context.Add(adapter);
            form.Context.Add(dhcp ? "Режим DHCP" : "Режим вручную");
            form.Add(0, dhcp ? "Перейти на ручной ввод" : "Перейти на DHCP");
            string[] labels = { "IPv4", "Маска", "Шлюз" };
            string[] values = { draft.Address, draft.Mask, draft.Gateway };
            form.Details.Add(adapter);
            for (int i = 0; i < values.Length; ++i)
            {
                string value = String.IsNullOrEmpty(values[i]) ? "Нет" : UiText.Visible(values[i]);
                form.Add(i + 1, labels[i].PadRight(10) + "[ " + UiText.Fit(value, 16).PadRight(16) + " ]");
                form.Details.Add(labels[i] + "  " + value);
            }
            if (dhcp) form.Notes.Add("Ввод значения включит ручной режим.");
            form.Notes.Add("Изменения ещё не применены.");
            form.Hints.Add(UiLine.Hint("F10", "Проверить изменения"));
            return form;
        }

        private static bool IpEditor(NetworkEdit edit, NetworkSettings data)
        {
            string restriction = edit.IpRestriction();
            if (restriction != null) { UiReport.Show("Сеть / IPv4", restriction, edit.AdapterLabel); return false; }
            var draft = new IPDraft(data);
            bool dhcp = data.Dhcp == true;
            int focus = 1;
            for (;;)
            {
                ConsoleKey key;
                int digit = IpForm(edit.AdapterLabel, draft, dhcp).Read(ref focus, out key);
                if (key == ConsoleKey.Escape) return false;
                if (digit == 0) dhcp = !dhcp;
                if (digit >= 1 && digit <= 3)
                {
                    string label = digit == 1 ? "IPv4" : digit == 2 ? "Маска или /префикс" : "Шлюз (пусто - убрать)";
                    string value = CardInput.EditText(label, digit == 1 ? draft.Address :
                        digit == 2 ? draft.Mask : draft.Gateway, title: "Сеть / IPv4");
                    if (value == null) continue;
                    if (digit == 1) draft.Address = value;
                    else if (digit == 2) draft.Mask = value;
                    else draft.Gateway = value;
                    dhcp = false;
                }
                if (key != ConsoleKey.F10) continue;
                if (!dhcp)
                {
                    int field;
                    string error = IPv4.Validate(draft, out field);
                    if (error != null) { focus = field; UiReport.Show("Сеть / IPv4", "[!] " + error); continue; }
                }
                if (!Review("IPv4 / Было -> станет", dhcp ? edit.DhcpPreview() : edit.IpPreview(draft),
                    "Применить IPv4?", false, true)) continue;
                NetworkResult("IPv4", edit.AdapterLabel, () => dhcp ? edit.ApplyDhcp() : edit.ApplyIp(draft));
                return true;
            }
        }

        internal static UiForm DnsForm(string adapter, NetworkSettings data, string[] servers)
        {
            var form = new UiForm("Сеть / Настроить DNS IPv4", "Выбрать");
            form.Context.Add(adapter);
            form.Context.Add("Сейчас - " + data.DnsMode + " / адреса  " + NetworkSettings.DisplayAddresses(data.Dns));
            form.Details.AddRange(form.Context);
            form.Add(0, "Автоматически");
            for (int i = 0; i < DnsPreset.All.Length; ++i)
            {
                var preset = DnsPreset.All[i];
                string text = preset.Name.PadRight(12) + String.Join("  ", preset.Servers);
                form.Add(i + 1, text);
                form.Details.Add(text);
            }
            form.Add(5, "Вручную");
            if (servers != null)
            {
                string draft = "Выбрано - " + (servers.Length == 0 ? "Автоматически" : String.Join(", ", servers));
                form.Notes.Add(UiText.Fit(UiText.Visible(draft), 64));
                form.Details.Add(draft);
                form.Notes.Add("Изменения ещё не применены.");
                form.Hints.Add(UiLine.Hint("F10", "Проверить изменения"));
            }
            return form;
        }

        private static bool DnsEditor(NetworkEdit edit, NetworkSettings data)
        {
            string[] servers = null;
            string first = data.Dns != null && data.Dns.Length > 0 ? data.Dns[0] : "";
            string second = data.Dns != null && data.Dns.Length > 1 ? data.Dns[1] : "";
            int focus = 0;
            for (;;)
            {
                ConsoleKey key;
                int digit = DnsForm(edit.AdapterLabel, data, servers).Read(ref focus, out key);
                if (key == ConsoleKey.Escape) return false;
                if (digit == 0) servers = new string[0];
                if (digit >= 1 && digit <= DnsPreset.All.Length) servers = DnsPreset.All[digit - 1].Servers;
                if (digit == 5)
                {
                    string primary = CardInput.EditText("Основной DNS", first, title: "Сеть / DNS вручную");
                    if (primary == null) continue;
                    string secondary = CardInput.EditText("Дополнительный DNS (можно оставить пустым)", second,
                        title: "Сеть / DNS вручную");
                    if (secondary == null) continue;
                    first = primary;
                    second = secondary;
                    servers = second == "" ? new[] { first } : new[] { first, second };
                }
                if (key != ConsoleKey.F10 || servers == null) continue;
                string error = servers.Length == 0 ? null : IPv4.DnsError(servers);
                if (error != null) { focus = 5; UiReport.Show("Сеть / DNS", "[!] " + error); continue; }
                if (!Review("DNS / Было -> станет", edit.DnsPreview(servers),
                    "Изменить DNS на этом адаптере?", false, true)) continue;
                NetworkResult("DNS", edit.AdapterLabel, () => edit.ApplyDns(servers));
                return true;
            }
        }

        private static void Network(NetworkReader reader, NetworkCommands commands)
        {
            NetworkAdapter previous = null;
            int focus = 1;
            for (;;)
            {
                UiConsole.Wait("Сеть", "Чтение параметров Windows...");
                var adapters = new List<NetworkAdapter>();
                string error = null;
                try { adapters = reader.Adapters(); }
                catch (Exception ex) { error = "Не удалось прочитать список адаптеров. Код 0x" + ex.HResult.ToString("X8"); }

                NetworkAdapter selected = null;
                if (previous != null) selected = previous.Find(adapters);
                else
                {
                    var preferred = NetworkAdapter.Preferred(adapters);
                    if (preferred.Length == 1) selected = preferred[0].Find(adapters);
                    if (preferred.Length > 1) selected = ChooseAdapter(adapters, null);
                }
                string proxy = reader.ProxySummary();
                NetworkSettings details = null;
                NetworkView view = null;
                for (;;)
                {
                    if (view == null)
                    {
                        string notice = error;
                        if (selected != null)
                        {
                            previous = selected;
                            if (details == null) details = reader.Settings(selected);
                        }
                        else if (notice == null)
                            notice = previous != null ? "Выбранный адаптер недоступен. Выберите заново по F4." :
                                adapters.Count == 0 ? "Адаптеры не найдены." : "Другие подключения доступны по F4 и F3.";
                        view = new NetworkView(selected, details, notice, proxy, focus);
                    }
                    ConsoleKey key = UiConsole.Read(view.Layout);
                    int digit = view.Input(key);
                    focus = view.Current;
                    if (key == ConsoleKey.Escape) return;
                    if (key == ConsoleKey.F5) break;
                    if (key == ConsoleKey.F4)
                    {
                        var choice = ChooseAdapter(adapters, selected);
                        if (choice != selected) { details = null; view = null; selected = choice; focus = 1; }
                    }
                    else if (key == ConsoleKey.F6)
                    {
                        try { reader.Connections(); }
                        catch (Exception ex) { Failure("Открытие сетевых подключений", null, ex); }
                    }
                    else if (key == ConsoleKey.F7) HostsEditor(commands, 1);
                    else if (digit == 1 && selected != null)
                    {
                        if (IpEditor(new NetworkEdit(reader, commands, selected, details), details)) break;
                    }
                    else if (digit == 2 && selected != null)
                    {
                        if (DnsEditor(new NetworkEdit(reader, commands, selected, details), details)) break;
                    }
                    else if (digit == 3 && selected != null)
                    {
                        var edit = new NetworkEdit(reader, commands, selected, details);
                        string errorText = edit.IpRestriction();
                        if (errorText != null) { UiReport.Show("Сеть / DHCP", errorText, selected.Label); continue; }
                        if (!Review("IP и DNS / Было -> станет", edit.DhcpPreview(true), "Включить автоматический IP и DNS?", false)) continue;
                        NetworkResult("DHCP и DNS", selected.Label, edit.ApplyBoth);
                        break;
                    }
                    else if (digit == 4 && selected != null &&
                        (selected.Admin == NetworkAdapter.Up || selected.Admin == NetworkAdapter.Down))
                    {
                        bool enable = selected.Admin == NetworkAdapter.Down;
                        if (!Review("Состояние адаптера", new[] { selected.Label, "Возможна потеря связи." },
                            enable ? "Включить адаптер?" : "Отключить адаптер?", false)) continue;
                        var edit = new NetworkEdit(reader, commands, selected, details);
                        NetworkResult("Адаптер", "До изменения - " + selected.Label, () => edit.Power(enable));
                        break;
                    }
                    else if (digit == 5 && details != null && details.IPv6.HasValue)
                    {
                        if (!Review("Привязка IPv6", new[] { selected.Label,
                            "Изменение может прервать связь и повлиять на компоненты Windows.",
                            "Остальные адаптеры и глобальные настройки IPv6 не меняются." },
                            details.IPv6.Value ? "Отключить IPv6?" : "Включить IPv6?", false)) continue;
                        var edit = new NetworkEdit(reader, commands, selected, details);
                        NetworkResult("IPv6", selected.Label, edit.ToggleIPv6);
                        break;
                    }
                    else if (digit == 6)
                    {
                        ProxyEditor();
                        proxy = reader.ProxySummary();
                        view = null;
                    }
                    else if (digit == 7)
                    {
                        NetworkResult("Кеш DNS", "Весь компьютер", () => NetworkCommands.Flush(commands.ClearCache));
                    }
                    else if (digit == 8) { Diagnostics(reader, selected, commands); break; }
                    else if (digit == 9) { ResetMenu(reader, commands, selected); break; }
                    else if (digit == 0) ShowExternal();
                }
            }
        }
    }
}

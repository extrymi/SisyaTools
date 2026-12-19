using System;
using System.Collections.Generic;
using System.Linq;

namespace SisyaTools
{
    internal sealed class NetworkEdit
    {
        private readonly NetworkReader reader;
        private readonly NetworkCommands commands;
        private readonly NetworkAdapter target;
        private readonly NetworkSettings before;

        internal NetworkEdit(NetworkReader reader, NetworkCommands commands, NetworkAdapter target, NetworkSettings before)
        {
            this.reader = reader;
            this.commands = commands;
            this.target = target;
            this.before = before;
        }

        internal string AdapterLabel { get { return target.Label; } }

        private NetworkSettings Current()
        {
            var actual = target.Find(reader.Adapters());
            if (actual == null || actual.Index == 0 || target.Index != actual.Index || target.Admin != actual.Admin)
                throw new InvalidOperationException("Адаптер изменился или недоступен. Обновите по F5.");
            return reader.Settings(actual);
        }

        private NetworkSettings Verify()
        {
            var now = Current();
            if (!now.SameIp(before) || !now.SameDns(before) || now.IPv6 != before.IPv6)
                throw new InvalidOperationException("Параметры изменились. Обновите по F5.");
            return now;
        }

        private void SetPower(bool enable)
        {
            var now = target.Find(reader.Adapters());
            if (now == null || now.Admin != (enable ? NetworkAdapter.Down : NetworkAdapter.Up))
                throw new InvalidOperationException("Состояние адаптера изменилось. Обновите по F5.");
            commands.Power(now, enable);
            for (int i = 0; i < 12; i++)
            {
                now = target.Find(reader.Adapters());
                if (now != null && now.Admin == (enable ? NetworkAdapter.Up : NetworkAdapter.Down)) return;
                reader.Wait();
            }
            throw new TimeoutException("Изменение не подтверждено.");
        }

        internal string Power(bool enable)
        {
            try
            {
                SetPower(enable);
                return enable ? "Адаптер включён." : "Адаптер отключён. Включить снова - 4.";
            }
            catch (Exception ex) { return NetworkCommands.ChangeFailure(enable ? "Включение" : "Отключение", ex) + " Проверьте адаптер по F6."; }
        }

        internal string Restart()
        {
            if (target.Admin != NetworkAdapter.Up) return "Для перезапуска выберите включённый адаптер.";
            try { SetPower(false); }
            catch (Exception ex) { return "Отключение не подтверждено. " + NetworkCommands.ChangeFailure("Отключение", ex) + " Проверьте F6."; }
            ErrorLog.Note("Отключение адаптера подтверждено");
            try { SetPower(true); }
            catch (Exception ex)
            {
                return "Частично выполнено. Адаптер отключён. Включение не подтверждено. " +
                    NetworkCommands.ChangeFailure("Включение", ex) + " Проверьте F6. Для включения выберите 4.";
            }
            return "Отключение подтверждено. Адаптер снова включён и перезапущен. Адрес может появиться позже.";
        }

        internal string LeaseRestriction()
        {
            if (target.Admin != NetworkAdapter.Up || before.Dhcp != true)
                return "Выберите включённый адаптер с автоматическим получением IPv4 (DHCP).";
            if (before.Addresses == null || before.Addresses.Length > 1)
                return "Не удалось выделить один адрес DHCP. Проверьте F6.";
            return null;
        }

        internal string RefreshLease()
        {
            string error = LeaseRestriction();
            if (error != null) return error;
            bool released = false;
            try
            {
                Verify();
                if (commands.RequestLeaseChange(target, false))
                    return "Windows приняла освобождение адреса и требует перезагрузки. Обновление не запускалось.";
                released = true;
                ErrorLog.Note("Адрес DHCP освобождён");
                if (Current().Dhcp != true)
                    throw new InvalidOperationException("Режим DHCP больше не подтверждён.");
                if (commands.RequestLeaseChange(target, true))
                    return "Адрес освобождён. Для завершения обновления Windows требует перезагрузки.";
                for (int i = 0; ; ++i)
                {
                    var now = Current();
                    if (now.Dhcp != true) throw new InvalidOperationException("Режим DHCP изменился.");
                    if (HasAddress(now)) return "Адрес освобождён. Получен IPv4 по DHCP - " + String.Join(", ", now.Addresses);
                    if (i == 8) return "Адрес освобождён. Ожидается новый адрес DHCP. Проверьте связь и обновите по F5.";
                    reader.Wait();
                }
            }
            catch (Exception ex)
            {
                return (released ? "Частично выполнено. Адрес освобождён, новый не подтверждён. " :
                    "Освобождение адреса не подтверждено. ") + NetworkCommands.ChangeFailure(released ? "Обновление" : "Освобождение", ex) +
                    " Проверьте сервер DHCP и состояние адаптера по F6.";
            }
        }

        internal string ToggleIPv6()
        {
            if (!before.IPv6.HasValue || target.SharedDescription || String.IsNullOrWhiteSpace(target.Description))
                return "Привязка IPv6 недоступна.";
            bool enable = !before.IPv6.Value;
            try
            {
                var now = target.Find(reader.Adapters());
                if (now == null || now.SharedDescription || now.Description != target.Description || reader.Settings(now).IPv6 != before.IPv6)
                    return "Адаптер или привязка изменились. Обновите по F5.";
                commands.BindIPv6(now, enable);
                for (int i = 0; i < 10; ++i)
                {
                    now = target.Find(reader.Adapters());
                    if (now != null && reader.Settings(now).IPv6 == enable)
                        return enable ? "IPv6 включён на этом адаптере." : "IPv6 отключён на этом адаптере.";
                    reader.Wait();
                }
                return Unconfirmed("Изменение IPv6 не подтверждено. Проверьте F6.");
            }
            catch (Exception ex) { return NetworkCommands.ChangeFailure("Привязка IPv6", ex) + " Проверьте привязку по F6."; }
        }

        internal string IpRestriction()
        {
            if (!before.Dhcp.HasValue || before.Addresses == null || before.Gateways == null ||
                !before.AutoDns.HasValue || before.Dns == null) return "Не все параметры доступны. Проверьте F6.";
            if (before.Addresses.Length > 1 || before.Gateways.Length > 1)
                return "Несколько адресов или шлюзов. Чтобы сохранить их, используйте F6.";
            return null;
        }

        internal IEnumerable<string> IpPreview(IPDraft draft)
        {
            var old = new IPDraft(before);
            yield return "Адаптер - " + target.Label;
            yield return "Было - " + before.IpMode;
            yield return "IPv4   " + NetworkSettings.DisplayAddresses(before.Addresses);
            yield return "Маска  " + NetworkSettings.DisplayAddresses(before.Masks);
            yield return "Шлюз   " + NetworkSettings.DisplayAddresses(before.Gateways);
            yield return "";
            yield return "Станет - статический IP " + draft.Address + " " + draft.Mask;
            yield return draft.Gateway == old.Gateway ? "Шлюз - оставить как есть" :
                draft.Gateway == "" ? "Убрать шлюз" : "Шлюз - " + draft.Gateway;
            yield return "Режим DNS и привязка IPv6 сохранятся. Связь может прерваться.";
        }

        private static string Unconfirmed(string reason)
        {
            ErrorLog.NetworkIssue(reason);
            return reason;
        }

        internal string ApplyIp(IPDraft draft)
        {
            string error = IpRestriction() ?? draft.Validate();
            if (error != null) return error;
            if (draft.Matches(before)) return "Изменений нет.";
            bool started = false;
            try
            {
                var now = Verify();
                if (!reader.RoutesMatch(target, now)) return "Необычный маршрут по умолчанию. Запись отменена. Проверьте F6.";
                started = true;
                commands.WriteIp(target.Index, draft);
                now = Current();
                if (!draft.Matches(now) || !reader.RoutesMatch(target, now))
                    return Unconfirmed("IPv4 или шлюз не подтверждён. Сверьте результат по F6.");
                if (now.IPv6 != before.IPv6 || now.AutoDns != before.AutoDns || before.AutoDns == false && !before.SameDns(now))
                    return Unconfirmed("IPv4 применён. Не подтверждена сохранность DNS или IPv6. Проверьте F6.");
                return "IPv4 и шлюз проверены.";
            }
            catch (Exception ex)
            {
                return (started ? "Запись IPv4 могла выполниться частично. Проверьте F6. " : "Запись отменена. ") +
                    NetworkCommands.ChangeFailure(started ? "Запись IPv4" : "Проверка IPv4", ex);
            }
        }

        internal IEnumerable<string> DhcpPreview(bool both = false)
        {
            yield return "Адаптер - " + target.Label;
            yield return "Было - " + before.IpMode + " / IPv4  " + NetworkSettings.DisplayAddresses(before.Addresses);
            yield return "Шлюз - " + NetworkSettings.DisplayAddresses(before.Gateways);
            yield return before.Dhcp == true ? "Получение IPv4 по DHCP сохранится." :
                "Станет - DHCP. Статический адрес и его шлюз будут сняты.";
            if (both)
            {
                yield return "DNS - " + before.DnsMode + " / адреса  " + NetworkSettings.DisplayAddresses(before.Dns) + " -> автоматически";
                yield return "При изменении DNS очистится кеш всего ПК. Внутренние имена могут стать недоступны.";
            }
            else yield return "Режим DNS сохранится.";
            yield return "Привязка IPv6 сохранится. Возможна потеря связи.";
        }

        internal string ApplyBoth()
        {
            string restriction = IpRestriction();
            if (restriction != null) return restriction;
            string dns = "";
            try
            {
                if (before.Dhcp == false && !reader.RoutesMatch(target, Verify()))
                    return "Обнаружен другой маршрут. Изменения отменены.";
                bool ready;
                dns = ApplyDns(new string[0], out ready) + "\n";
                if (!ready) return dns + "Переход на DHCP не запрашивался.";
                var now = Current();
                if (!now.SameIp(before) || now.IPv6 != before.IPv6 || now.AutoDns != true)
                    return dns + Unconfirmed("Параметры изменились. Переход на DHCP остановлен.");
                return dns + new NetworkEdit(reader, commands, target, now).ApplyDhcp();
            }
            catch (Exception ex) { return dns + "Переход на DHCP остановлен. " + NetworkCommands.ChangeFailure("Переход на DHCP", ex); }
        }

        internal string ApplyDhcp()
        {
            string error = IpRestriction();
            if (error != null) return error;
            if (before.Dhcp == true) return "DHCP уже включён.";
            bool started = false;
            try
            {
                if (!reader.RoutesMatch(target, Verify())) return Unconfirmed("Обнаружен другой маршрут. Переход на DHCP отменён.");
                // netsh set address removes the previous static gateway. Never delete routes by prefix alone.
                started = true;
                commands.EnableDhcp(target.Index);
                var now = Current();
                for (int i = 0; i < 8 && (!HasAddress(now) || now.Dhcp != true); ++i)
                {
                    reader.Wait();
                    now = Current();
                }
                if (now.Dhcp != true) return Unconfirmed("Переход на DHCP не подтверждён. Проверьте F6.");
                if (now.Gateways == null || !reader.RoutesMatch(target, now))
                    return Unconfirmed("DHCP включён. Удаление прежнего статического маршрута не подтверждено. Проверьте F6.");
                if (now.IPv6 != before.IPv6 || now.AutoDns != before.AutoDns || before.AutoDns == false && !before.SameDns(now))
                    return Unconfirmed("DHCP включён. Сохранность DNS или IPv6 не подтверждена. Проверьте F6.");
                return HasAddress(now) ? "DHCP включён, IPv4 получен." : "DHCP включён, ожидается адрес. Обновите по F5.";
            }
            catch (Exception ex)
            {
                return (started ? "DHCP не подтверждён. Проверьте F6. " : "Переход на DHCP отменён. ") +
                    NetworkCommands.ChangeFailure(started ? "Запись DHCP" : "Проверка DHCP", ex);
            }
        }

        internal static bool HasAddress(NetworkSettings data)
        {
            return data.Addresses != null && data.Addresses.Any(ip => ip != "0.0.0.0" && !ip.StartsWith("169.254.", StringComparison.Ordinal));
        }

        internal IEnumerable<string> DnsPreview(string[] servers)
        {
            yield return "Адаптер - " + target.Label;
            yield return "DNS IPv4 - " + before.DnsMode + " / адреса  " + NetworkSettings.DisplayAddresses(before.Dns);
            yield return "Станет - " + (servers.Length == 0 ? "автоматически" : "вручную " + String.Join(", ", servers));
            yield return "Адрес IPv4, шлюз и IPv6 сохранятся. При изменении очистится кеш DNS всего ПК.";
            yield return "Связь может прерваться. В домене при смене DNS могут стать недоступны внутренние имена.";
        }

        internal string ApplyDns(string[] servers)
        {
            bool ready;
            return ApplyDns(servers, out ready);
        }

        private string ApplyDns(string[] servers, out bool ready)
        {
            ready = false;
            bool automatic = servers != null && servers.Length == 0;
            string error = automatic ? null : IPv4.DnsError(servers);
            if (error != null) return error;
            if (!before.AutoDns.HasValue || before.Dns == null || before.Dns.Length > 2)
                return "Проверьте режим и полный список DNS в F6. Запись отменена.";
            if (before.AutoDns.Value == automatic && (automatic || before.Dns.SequenceEqual(servers)))
            {
                ready = true;
                return "DNS уже настроен. Изменений нет.";
            }
            int attempted = 0;
            bool changed = false;
            string result;
            try
            {
                Verify();
                for (int i = 0; i < Math.Max(1, servers.Length); i++)
                {
                    attempted = i + 1;
                    commands.WriteDns(target.Index, automatic ? null : servers[i], i != 0);
                    var now = Current();
                    if (now.AutoDns.HasValue && now.Dns != null && !now.SameDns(before)) changed = true;
                    if (now.AutoDns != automatic || now.Dns == null || !automatic && !now.Dns.SequenceEqual(servers.Take(i + 1)) ||
                        !now.SameIp(before) || now.IPv6 != before.IPv6)
                        throw new InvalidOperationException("Не подтверждены параметры после записи DNS " + (i + 1) + ". Проверьте F6.");
                    ErrorLog.Note("Подтверждена запись DNS, шаг " + attempted);
                }
                ready = true;
                result = "DNS изменён.";
            }
            catch (Exception ex)
            {
                result = NetworkCommands.ChangeFailure(attempted == 0 ? "Проверка DNS" : "Запись DNS, шаг " + attempted, ex);
                if (attempted != 0 && !changed)
                {
                    try
                    {
                        var now = Current();
                        changed = now.AutoDns.HasValue && now.Dns != null && !now.SameDns(before);
                    }
                    catch (Exception check) { result += " Контроль - " + NetworkCommands.ChangeFailure("Контроль DNS", check); }
                }
                result = (changed ? "Частично выполнено. " : "DNS не подтверждён. ") + result;
                if (changed) ErrorLog.Note("После ошибки подтверждена частичная смена DNS");
            }
            if (changed) result += "\n" + NetworkCommands.Flush(commands.ClearCache);
            return result;
        }
    }
}

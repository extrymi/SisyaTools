using System;
using System.Collections.Generic;
using System.Linq;

namespace SisyaTools
{
    internal sealed partial class Menu
    {
        private static readonly ExternalAddress ExternalIp = new ExternalAddress();
        private static readonly System.Diagnostics.Stopwatch ExternalClock = System.Diagnostics.Stopwatch.StartNew();

        internal static UiReport ExternalResult(ProbeResult answer)
        {
            string result = answer.Status == ProbeStatus.Ok ? answer.Info.Replace(" / ", "\n") :
                "[!] Внешний IP не определён. " + answer.Info;
            return new UiReport("Сеть / Внешний IP", new[] {
                result, "", "VPN или прокси могут менять адрес выхода."
            }, UiLine.Hint("F5", "Повторить"));
        }

        private static void ShowExternal()
        {
            for (;;)
            {
                var progress = ProbeProgress("Сеть / Внешний IP");
                var answer = ExternalIp.Read(geo => {
                    var job = new Probe(geo ? ProbeKind.ExternalGeo : ProbeKind.External, "",
                        geo ? "ifconfig.co" : "ipify.org");
                    new ProbeRunner().Run(new List<Probe> { job }, 6000, progress);
                    return job.Answer;
                }, ExternalClock.ElapsedMilliseconds);
                var view = ExternalResult(answer);
                ConsoleKey key;
                do { key = view.Read(); } while (key != ConsoleKey.Escape && key != ConsoleKey.F5);
                if (key == ConsoleKey.Escape) return;
            }
        }

        private static Func<string, bool> ProbeProgress(string title)
        {
            string previous = null;
            int width = 0, height = 0;
            return status => {
                UiKey input;
                while (UiConsole.TryKey(false, out input)) if (input.Key == ConsoleKey.Escape) return true;
                if (status != previous || width != Console.WindowWidth || height != Console.WindowHeight)
                {
                    width = Console.WindowWidth;
                    height = Console.WindowHeight;
                    previous = status;
                    UiConsole.Wait(title, status, true);
                }
                return false;
            };
        }

        private static void ReadReport(string title, IEnumerable<string> lines)
        {
            var data = lines.ToList();
            if (data.Count == 0) data.Add("Нет записей.");
            var report = new UiReport(title, data);
            while (report.Read() != ConsoleKey.Escape) { }
        }

        private static string ProbeAccount()
        {
            try
            {
                if (ProxyUser.Owner() == ProxyBridge.Sid()) return "Проверка от имени владельца сеанса.";
            }
            catch (Exception ex) { ErrorLog.Note("Не определён владелец проверки, код " + ex.HResult); }
            return "Проверка от администратора запуска. Доступ владельца сеанса может отличаться.";
        }

        internal static UiReport SiteReview(Uri site)
        {
            return new UiReport("Диагностика / Цель проверки", new[] {
                site.AbsoluteUri, "", "Запрос HEAD без переходов. Параметры ссылки будут видны сайту.",
                "Для сравнения будут проверены контрольные сайты."
            }, "Проверить доступность сайта?", true, "Проверить", "Отменить");
        }

        private static Uri InputSite()
        {
            string value = CardInput.Text("Домен или ссылка HTTP/HTTPS без данных для входа", "", SiteAddress.Limit,
                "Диагностика / Проверить сайт");
            if (value.Length == 0) return null;
            Uri site;
            if (!SiteAddress.Parse(value, out site))
            {
                UiReport.Show("Диагностика / Проверить сайт",
                    "[!] Нужен корректный домен или HTTP/HTTPS без логина и пароля.");
                return null;
            }
            return SiteReview(site).Confirm() ? site : null;
        }

        internal static UiList HostsAnalysis(List<HostEntry> entries, int index, string summary)
        {
            var view = new UiList("Диагностика / hosts без сети", entries.Count, index, i => HostLabel(entries[i]));
            view.Context.Add(summary);
            view.Hints.Add(UiLine.Hint("Enter", "В редактор"));
            if (entries.Count > 0)
            {
                view.Notes.Add("[!] Запись может изменить адрес сайта. Проверьте её назначение.");
                view.Hints.Add(UiLine.Hint("F3", "Строка целиком"));
            }
            return view;
        }

        private static void DiagnoseHosts(NetworkCommands commands)
        {
            List<HostEntry> entries;
            UiConsole.Wait("Диагностика / hosts", "Чтение локального файла...");
            try { entries = HostsFile.OpenSystem().Draft.Analyze().Where(r => !r.Disabled).ToList(); }
            catch (Exception ex) { UiReport.Show("Чтение hosts", NetworkCommands.Failure(ex)); return; }
            string summary = "Активных  " + entries.Count(e => e.Valid) + "   Замечаний  " + entries.Count(e => e.Issue != "");
            int index = 0;
            for (;;)
            {
                var view = HostsAnalysis(entries, index, summary);
                var key = view.Read();
                if (key == ConsoleKey.Escape) return;
                if (key == ConsoleKey.Enter)
                {
                    HostsEditor(commands, entries.Count == 0 ? 1 : entries[index].Number);
                    return;
                }
                if (entries.Count == 0) continue;
                if (key == ConsoleKey.F3) UiReport.Show("Диагностика / hosts", UiText.Visible(HostLabel(entries[index])),
                    UiText.Visible(entries[index].Comment));
                index = Move(index, entries.Count, key, view.PageSize);
            }
        }

        internal static UiForm DiagnosticForm(NetworkAdapter selected, string account)
        {
            var form = new UiForm("Сеть / Диагностика сети", "Выбрать");
            form.Context.Add(selected == null ? "Адаптер не выбран." : selected.Label);
            if (selected != null) form.Details.Add(selected.Label);
            form.Add(1, "Быстрая диагностика");
            form.Add(2, "Расширенная диагностика");
            form.Add(3, "Проверить доступность сайта");
            form.Add(4, "Проверить файл hosts (без сети)");
            form.Notes.Add(account);
            form.Notes.Add("1-3 используют системный маршрут Windows и внешние запросы к Яндексу, ВК, Google, Microsoft и Cloudflare.");
            form.Notes.Add("Настройки не изменяются.");
            return form;
        }

        private static void Diagnostics(NetworkReader reader, NetworkAdapter selected, NetworkCommands commands)
        {
            int focus = 1;
            var form = DiagnosticForm(selected, ProbeAccount());
            for (;;)
            {
                ConsoleKey key;
                int mode = form.Read(ref focus, out key);
                if (key == ConsoleKey.Escape) return;
                if (mode == 4) DiagnoseHosts(commands);
                if (mode < 1 || mode > 3) continue;
                Uri site = mode == 3 ? InputSite() : null;
                if (mode != 3 || site != null) RunDiagnostics(reader, selected, commands, mode == 2, site);
            }
        }

        internal static UiReport DiagnosticResult(NetworkAdapter current, string account, string readError,
            IEnumerable<string> summary, List<Probe> jobs)
        {
            var lines = new List<string>();
            if (current != null) lines.Add(current.Label);
            if (!String.IsNullOrEmpty(readError)) lines.Add("[!] " + readError);
            if (jobs.Any(p => p.Answer.Status == ProbeStatus.Skipped))
                lines.Add(jobs.Any(p => p.Answer.Info == "Отменено.") ? "[!] Остановлено. Отчёт неполный. См. F3." :
                    "[!] Отчёт неполный. См. F3.");
            lines.AddRange(summary);
            lines.Add("");
            lines.Add(account);
            var view = new UiReport("Диагностика / Итог", lines, UiLine.Hint("F3", "Подробности"),
                UiLine.Hint("F5", "Повторить"));
            if (current != null) view.Hint("2", "DNS");
            view.Hint("6", "Прокси");
            view.Hint("F6", "Подключения");
            view.Hint("F7", "hosts");
            return view;
        }

        private static void RunDiagnostics(NetworkReader reader, NetworkAdapter selected, NetworkCommands commands,
            bool extended, Uri site)
        {
            for (;;)
            {
                UiConsole.Wait("Сеть / Диагностика", "Чтение параметров Windows...", true);
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                int budget = extended ? 45000 : site == null ? 15000 : 22000;
                NetworkAdapter current = null;
                string readError = null;
                var adapters = new List<NetworkAdapter>();
                try
                {
                    adapters = reader.Adapters();
                    if (selected != null) current = selected.Find(adapters);
                }
                catch (Exception ex) { readError = "Список адаптеров недоступен. " + NetworkCommands.Failure(ex); }
                var settings = current == null ? null : reader.Settings(current);
                var report = new NetworkReport(current, settings, reader.ProxySummary());
                var jobs = site != null ? report.Site(site) : extended ? report.Extended() : report.Quick();
                if (extended || site != null)
                {
                    report.Connections(adapters);
                    try { report.Hosts(HostsFile.OpenSystem().Draft.Analyze()); }
                    catch (Exception ex) { report.Hosts(null); readError += " hosts / код " + ex.HResult; }
                }
                int remaining = (int)Math.Max(0, budget - elapsed.ElapsedMilliseconds);
                new ProbeRunner().Run(jobs, remaining, ProbeProgress("Сеть / Диагностика"));
                var account = ProbeAccount();
                var details = new[] { account, readError ?? "" }.Concat(report.Details()).ToArray();
                var view = DiagnosticResult(current, account, readError, report.Summary(), jobs);
                for (;;)
                {
                    var key = view.Read();
                    if (key == ConsoleKey.Escape) return;
                    if (key == ConsoleKey.F3) ReadReport("Подробности проверки", details);
                    if (key == ConsoleKey.F5) break;
                    if (key == ConsoleKey.F7) { HostsEditor(commands, Math.Max(1, report.HostLine)); return; }
                    if (key == ConsoleKey.F6)
                    {
                        try { reader.Connections(); }
                        catch (Exception ex) { UiReport.Show("Подключения", NetworkCommands.Failure(ex)); }
                    }
                    if (UiMenu.Digit(key) == 6) { ProxyEditor(); return; }
                    if (UiMenu.Digit(key) == 2 && current != null)
                    {
                        DnsEditor(new NetworkEdit(reader, commands, current, settings), settings);
                        return;
                    }
                }
            }
        }
    }
}

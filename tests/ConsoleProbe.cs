// Hosted runner only. The child allocates its own private console, then calls the
// entry point of the packaged EXE in one case and of the test assembly in the
// other cases. Confirmation keys are confined to in-memory account fixtures.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

namespace SisyaTools
{
    internal static class ConsoleProbe
    {
        private static bool Hosted()
        {
            return Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
                Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted" &&
                Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") == "extrymi/SisyaTools";
        }

        internal static void Run()
        {
            if (!Hosted()) return;
            foreach (string sample in new[] { "short", "cyrillic", "medium", "255", "259", "260", "long", "mixed",
                "preview", "invalid", "card", "edit", "sessions", "batch", "partial", "network", "launch" })
            {
                var child = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "--private-console " + sample)
                    { UseShellExecute = false };
                using (var process = Process.Start(child))
                {
                    if (!process.WaitForExit(35000)) throw new TimeoutException("Private console test timeout");
                    int status = process.ExitCode;
                    if (sample == "launch" && status == 0)
                        Console.WriteLine("OK packaged WinExe allocates its own console and exits on Esc");
                    else if (sample == "network" && status == 0)
                        Console.WriteLine("OK console network: 5, NumPad5, F4, F5, DNS cancel, unplug, nested resets on model, Esc");
                    else if (sample == "card" && status == 0)
                        Console.WriteLine("OK console Enter/F4, details, F5, F8 no selection, Insert, hidden matching passwords and rejected paste");
                    else if (sample == "batch" && status == 0)
                        Console.WriteLine("OK console batch: mark two, F8, single F9, unattended cleanup, totals and automatic refresh on fake host");
                    else if (sample == "partial" && status == 0)
                        Console.WriteLine("OK console partial batch, one failure, second success, F5 retries read only");
                    else if (sample == "sessions" && status == 0)
                        Console.WriteLine("OK console F6 cancel and confirm on fake host, only selected session logged off");
                    else if (sample == "edit" && status == 0)
                        Console.WriteLine("OK console create, password mismatch, F10 review, rename, cancel, save and clear mark on fake host");
                    else if (sample == "preview" && status == 32)
                        Console.WriteLine("OK full 320-character path previewed and cancelled");
                    else if (status == 0 && sample == "invalid")
                        Console.WriteLine("OK packaged EXE logs an invalid path once without its clipboard text");
                    else if (status == 0 && sample != "preview")
                    {
                        if (sample == "short") Console.WriteLine("OK SisyaTools.exe 1.4.2 entry point and menu");
                        Console.WriteLine("OK console " + sample + " input length=" + Sample(sample).Length);
                    }
                    else throw new Exception("Console test " + sample + " status " + status);
                }
            }
            Console.WriteLine("REVIEW UI startup, Russian menu, cancel F2, empty path, Esc OK");
        }

        private static string Sample(string sample)
        {
            switch (sample)
            {
                case "short": return new String('x', 32);
                case "cyrillic": return new String('x', 31) + "ж";
                case "medium": return new String('x', 254);
                case "255": case "259": case "260": return new String('x', Int32.Parse(sample));
                case "long": return new String('x', 320);
                case "mixed": return new String('x', 319) + "ж";
                default: throw new ArgumentException("Unknown sample");
            }
        }

        [DllImport("kernel32.dll")] private static extern bool FreeConsole();
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AttachConsole(uint id);
        [DllImport("kernel32.dll")] private static extern bool AllocConsole();
        [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int id);
        [DllImport("kernel32.dll")] private static extern int GetConsoleProcessList([Out] int[] ids, int count);
        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern bool WriteConsoleInputW(IntPtr input, [In] Key[] events, int count, out int sent);
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern bool ReadConsoleOutputCharacterW(IntPtr output, [Out] char[] text, int length, int origin, out int read);

        [StructLayout(LayoutKind.Explicit, Size = 20)]
        private struct Key
        {
            [FieldOffset(0)] public ushort Kind;
            [FieldOffset(4)] public int Down;
            [FieldOffset(8)] public ushort Repeat;
            [FieldOffset(10)] public ushort VirtualKey;
            [FieldOffset(14)] public ushort Character;
        }

        private static void OwnConsole(int worker = 0)
        {
            int[] ids = new int[3];
            using (var self = Process.GetCurrentProcess())
                if (GetConsoleProcessList(ids, ids.Length) != (worker == 0 ? 1 : 2) ||
                    !ids.Contains(self.Id) || (worker != 0 && !ids.Contains(worker)))
                    Environment.Exit(11);
        }

        private static int LaunchWorker()
        {
            string exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SisyaTools.exe");
            using (var worker = Process.Start(new ProcessStartInfo(exe, "--elevated") { UseShellExecute = false }))
            {
                var timer = Stopwatch.StartNew();
                while (!AttachConsole((uint)worker.Id))
                {
                    if (worker.HasExited || timer.ElapsedMilliseconds > 7000) return 60;
                    Thread.Sleep(40);
                }
                OwnConsole(worker.Id);
                char[] screen = new char[Math.Max(4096, Console.BufferWidth * Console.WindowHeight)];
                for (;;)
                {
                    int count;
                    if (!ReadConsoleOutputCharacterW(GetStdHandle(-11), screen, screen.Length, 0, out count)) return 61;
                    string value = new String(screen, 0, count);
                    if (value.Contains("SisyaTools 1.4.2 ") && value.Contains("[5] Сеть") && value.Contains("[Esc] Выход")) break;
                    if (worker.HasExited || timer.ElapsedMilliseconds > 14000) return 62;
                    Thread.Sleep(40);
                }
                OwnConsole(worker.Id);
                Type(ConsoleKey.Escape, '\u001b');
                return worker.WaitForExit(6000) && worker.ExitCode == 0 ? 0 : 63;
            }
        }

        private static void Type(ConsoleKey key, char c)
        {
            var down = new Key { Kind = 1, Down = 1, Repeat = 1, VirtualKey = (ushort)key, Character = c };
            var up = down;
            up.Down = 0;
            int sent;
            if (!WriteConsoleInputW(GetStdHandle(-10), new[] { down, up }, 2, out sent) || sent != 2)
                Environment.Exit(12);
        }

        private static string Screen(string expected, int step, string alternative = null)
        {
            OwnConsole();
            char[] text = new char[Math.Max(2048, Console.BufferWidth * Math.Max(32, Console.WindowHeight))];
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < (alternative == null ? 4000 : 12000))
            {
                int read;
                if (!ReadConsoleOutputCharacterW(GetStdHandle(-11), text, text.Length, 0, out read))
                    Environment.Exit(13);
                string display = new String(text, 0, read);
                if (display.Contains(expected) || (alternative != null && display.Contains(alternative))) return display;
                Thread.Sleep(20);
            }
            Environment.Exit(step);
            return null;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool CreateDirectoryW(string path, IntPtr attributes);

        private sealed class CardHost : WindowsHost
        {
            internal int Reads;
            private readonly Account user = Accounts.All().Single(a => a.BuiltinAdmin);
            internal override Snapshot Read()
            {
                ++Reads;
                return new Snapshot { Users = new List<Account> { user }, Operator = user.Sid,
                    RunAs = user.Sid, Profiles = new List<Profile>(), Sessions = new Dictionary<int, string>() };
            }
        }

        private static int Card()
        {
            Console.InputEncoding = new System.Text.UnicodeEncoding(false, false);
            Console.OutputEncoding = new System.Text.UnicodeEncoding(false, false);
            var host = new CardHost();
            const string sample = "UiTestOnly";
            var thread = new Thread(() => {
                Screen("Карточка (F4)", 46);
                Type(ConsoleKey.F8, '\0');
                Screen("Отметьте пользователей", 47);
                Type(ConsoleKey.F5, '\0');
                Type(ConsoleKey.Enter, '\r');
                Screen("[F3] Подробности", 48);
                Type(ConsoleKey.F3, '\0');
                Screen("[Enter] Вернуться", 49);
                Type(ConsoleKey.Escape, '\u001b');
                Screen("[F3] Подробности", 50);
                Type(ConsoleKey.Escape, '\u001b');
                Screen("Карточка (F4)", 51);
                Type(ConsoleKey.F4, '\0');
                Screen("[F3] Подробности", 52);
                Type(ConsoleKey.Escape, '\u001b');
                Screen("Карточка (F4)", 53);
                Type(ConsoleKey.Insert, '\0');
                Screen("Бессрочный пароль", 54);
                Type(ConsoleKey.Escape, '\u001b');
                Screen("Карточка (F4)", 55);
                Type(ConsoleKey.Escape, '\u001b');
                Screen("Правка имени", 64);
                Type(ConsoleKey.Home, '\0');
                Type(ConsoleKey.RightArrow, '\0');
                Type(ConsoleKey.Delete, '\0');
                Type(ConsoleKey.X, 'Ж');
                Type(ConsoleKey.End, '\0');
                Type(ConsoleKey.Backspace, '\b');
                Type(ConsoleKey.Enter, '\r');
                Screen("Предел поля", 190);
                foreach (char c in "123456789") Type(ConsoleKey.X, c);
                Type(ConsoleKey.Enter, '\r');
                Screen("Слишком длинное значение", 191);
                Type(ConsoleKey.U, '\u0015');
                Type(ConsoleKey.X, 'Ж');
                Type(ConsoleKey.Enter, '\r');
                Screen("Введите новый пароль", 56);
                foreach (char c in sample) Type(ConsoleKey.X, c);
                Type(ConsoleKey.Enter, '\r');
                if (Screen("Повторите пароль", 57).Contains(sample)) Environment.Exit(58);
                foreach (char c in sample) Type(ConsoleKey.X, c);
                Type(ConsoleKey.Enter, '\r');
                Type(ConsoleKey.Tab, '\t');
                foreach (char c in sample) Type(ConsoleKey.X, c);
                Type(ConsoleKey.Enter, '\r');
                Type(ConsoleKey.Escape, '\u001b');
            });
            thread.IsBackground = true;
            thread.Start();
            new Menu(false, host).Users();
            Console.Clear();
            if (CardInput.Text("Правка имени", "АБВГ") != "АЖВ") return 65;
            Console.Clear();
            if (CardInput.Text("Предел поля", "", 4) != "Ж") return 192;
            Console.Clear();
            using (var d = AccountDraft.Open(host.Read(), null))
            {
                CardInput.Password(d);
                if (!thread.Join(2000) || host.Reads < 8 || d.Password == null ||
                    d.Password.Length != sample.Length || !d.Password.IsReadOnly()) return 59;
                var previous = d.Password;
                try { CardInput.Password(d); return 66; }
                catch (InvalidOperationException)
                {
                    if (Console.ReadKey(true).Key != ConsoleKey.Escape || d.Password != previous) return 67;
                    return Screen("Ошибка ввода", 68).Contains(sample) ? 69 : 0;
                }
            }
        }

        private static void InputLine(string text)
        {
            foreach (char c in text) Type(ConsoleKey.X, c);
            Type(ConsoleKey.Enter, '\r');
        }

        private static int Edit()
        {
            var host = new Tests.EditorHost { Login = null };
            const string sample = "TestOnly!95";
            var thread = new Thread(() => {
                Screen("Карточка (F4)", 80);
                Type(ConsoleKey.Insert, '\0');
                Screen("Новая локальная учётка", 81);
                Type(ConsoleKey.Enter, '\r');
                Screen("При переименовании", 82);
                InputLine("Ученик15");
                Type(ConsoleKey.DownArrow, '\0');
                Type(ConsoleKey.Enter, '\r');
                Screen("Можно оставить пустым", 83);
                InputLine("Пробная запись");
                for (int i = 0; i < 4; ++i) Type(ConsoleKey.DownArrow, '\0');
                Type(ConsoleKey.Enter, '\r');
                Screen("Введите новый пароль", 84);
                InputLine(sample);
                InputLine("Different");
                if (Screen("Пароли не совпадают", 85).Contains(sample)) Environment.Exit(86);
                Type(ConsoleKey.Escape, '\u001b');
                Type(ConsoleKey.Enter, '\r');
                Screen("Введите новый пароль", 87);
                InputLine(sample);
                InputLine(sample);
                Type(ConsoleKey.F10, '\0');
                string review = Screen("[Enter] Применить", 88);
                if (review.Contains(sample) || !review.Contains("Пробная запись") || host.Calls.Count != 0)
                    Environment.Exit(89);
                Type(ConsoleKey.Enter, '\r');
                Screen("Создана учётка Ученик15", 90);
                Type(ConsoleKey.Spacebar, ' ');
                Screen("на удаление 1", 91);
                Type(ConsoleKey.F4, '\0');
                Screen("[F3] Подробности", 92);
                Type(ConsoleKey.Enter, '\r');
                Screen("При переименовании", 93);
                Type(ConsoleKey.U, '\u0015');
                InputLine("Ученик16");
                Type(ConsoleKey.F10, '\0');
                Screen("[Enter] Применить", 94);
                Type(ConsoleKey.Escape, '\u001b');
                Screen("[F3] Подробности", 95);
                if (host.Login != "Ученик15") Environment.Exit(96);
                Type(ConsoleKey.F10, '\0');
                Screen("[Enter] Применить", 97);
                Type(ConsoleKey.Enter, '\r');
                string updated = Screen("Отметка удаления снята", 98);
                if (!updated.Contains("Ученик16") || !updated.Contains("на удаление 0")) Environment.Exit(99);
                Type(ConsoleKey.Escape, '\u001b');
            });
            thread.IsBackground = true;
            thread.Start();
            new Menu(false, host).Users();
            return thread.Join(2000) && host.Login == "Ученик16" && host.FullName == "Пробная запись" &&
                host.Groups.SetEquals(new[] { "Users" }) && host.Calls.Count(s => s == "create") == 1 &&
                host.Calls.Count(s => s == "rename") == 1 && (host.Flags & Account.DisabledFlag) == 0 ? 0 : 100;
        }

        private sealed class NetworkModel : NetworkReader
        {
            internal int Reads;
            private readonly NetworkAdapter first = Tests.Cable("Карта А");
            private readonly NetworkAdapter second = Tests.Cable("Карта Б");
            internal int Opened, Details;
            internal override NetworkSettings Settings(NetworkAdapter adapter)
            {
                ++Details;
                return new NetworkSettings { Dhcp = true, AutoDns = true, Dns = new[] { "192.0.2.53" },
                    Addresses = new[] { "192.0.2.15" }, Masks = new[] { "255.255.255.0" }, Gateways = new string[0] };
            }
            internal override void Connections() { ++Opened; }
            internal override string ProxySummary() { return "Автоопределение"; }

            internal override List<NetworkAdapter> Adapters()
            {
                if (++Reads == 2) throw new UnauthorizedAccessException();
                if (Reads == 4) return new List<NetworkAdapter> { second, first };
                if (Reads == 5) return new List<NetworkAdapter> { first };
                return new List<NetworkAdapter>();
            }
        }

        private static int NetworkKeys()
        {
            var model = new NetworkModel();
            var commands = new Tests.EditCommands();
            var thread = new Thread(() => {
                Screen("[5] Сеть", 150);
                if (model.Reads != 0) Environment.Exit(151);
                Type(ConsoleKey.D5, '5');
                Screen("Адаптеры не найдены", 152);
                Type(ConsoleKey.F6, '\0');
                Type(ConsoleKey.D1, '1');
                Type(ConsoleKey.F5, '\0');
                Screen("Не удалось прочитать список", 153);
                Type(ConsoleKey.F5, '\0');
                Screen("Адаптеры не найдены", 154);
                Type(ConsoleKey.Escape, '\u001b');
                Screen("Главное меню", 155);
                Type(ConsoleKey.NumPad5, '5');
                Screen("Выбор адаптера", 156);
                Type(ConsoleKey.DownArrow, '\0');
                Type(ConsoleKey.Enter, '\r');
                if (!Screen("[F4]", 159).Contains("Карта Б")) Environment.Exit(160);
                Type(ConsoleKey.F4, '\0');
                Screen("Выбор адаптера", 161);
                Type(ConsoleKey.UpArrow, '\0');
                Type(ConsoleKey.Escape, '\u001b');
                if (!Screen("[F4]", 162).Contains("Карта Б")) Environment.Exit(163);
                Type(ConsoleKey.DownArrow, '\0');
                Screen("> [2] Настроить DNS", 193);
                Type(ConsoleKey.Enter, '\r');
                Screen("Настроить DNS IPv4", 194);
                Type(ConsoleKey.Escape, '\u001b');
                Screen("> [2] Настроить DNS", 195);
                Type(ConsoleKey.D1, '1');
                Screen("Режим DHCP", 181);
                foreach (var field in new[] { ConsoleKey.D1, ConsoleKey.D2, ConsoleKey.D3 })
                {
                    Type(field, (char)field);
                    Screen("Ctrl+U", 182);
                    Type(ConsoleKey.Escape, '\u001b');
                    Type(ConsoleKey.F10, '\0');
                    Screen("Получение IPv4 по DHCP сохранится", 183);
                    Type(ConsoleKey.Escape, '\u001b');
                    Screen("Режим DHCP", 184);
                }
                Type(ConsoleKey.Escape, '\u001b');
                Screen("[F4]", 185);
                Type(ConsoleKey.NumPad2, '2');
                Screen("Настроить DNS IPv4", 165);
                Type(ConsoleKey.D1, '1');
                Type(ConsoleKey.F10, '\0');
                Screen("Изменить DNS на этом адаптере?", 166);
                Type(ConsoleKey.Escape, '\u001b');
                Screen("Выбрано - 8.8.8.8, 8.8.4.4", 167);
                Type(ConsoleKey.D5, '5');
                Screen("Основной DNS", 186);
                Type(ConsoleKey.Escape, '\u001b');
                Screen("Выбрано - 8.8.8.8, 8.8.4.4", 187);
                Type(ConsoleKey.D5, '5');
                Screen("Основной DNS", 188);
                Type(ConsoleKey.U, '\u0015');
                InputLine("192.0.2.10");
                Screen("Дополнительный DNS", 189);
                Type(ConsoleKey.Escape, '\u001b');
                Screen("Выбрано - 8.8.8.8, 8.8.4.4", 190);
                Type(ConsoleKey.D5, '5');
                Screen("Основной DNS", 191);
                Type(ConsoleKey.Enter, '\r');
                Type(ConsoleKey.Enter, '\r');
                Screen("Выбрано - 192.0.2.53", 192);
                Type(ConsoleKey.Escape, '\u001b');
                Screen("[F4]", 168);
                Type(ConsoleKey.F5, '\0');
                Screen("Выбранный адаптер недоступен", 164);
                Type(ConsoleKey.NumPad9, '9');
                Screen("Продвинутые параметры", 169);
                Type(ConsoleKey.D1, '1');
                Screen("Запустить полный сброс", 170);
                Type(ConsoleKey.Enter, '\r');
                Screen("Продвинутые параметры", 171);
                Type(ConsoleKey.D2, '2');
                Screen("Сбросить Winsock и TCP/IP", 172);
                Type(ConsoleKey.NumPad6, '6');
                Screen("[F9] Подтвердить", 173);
                if (commands.Calls.Count != 0) Environment.Exit(174);
                OwnConsole();
                Type(ConsoleKey.F9, '\0');
                Screen("[F10] Перезагрузить", 175);
                Type(ConsoleKey.F3, '\0');
                Screen("step[U+001B]2", 176);
                Type(ConsoleKey.Escape, '\u001b');
                Screen("[F10] Перезагрузить", 177);
                Type(ConsoleKey.Escape, '\u001b');
                Screen("Для 1 и 2 выберите включённый", 178);
                Type(ConsoleKey.Escape, '\u001b');
                Screen("Полный сброс сети Windows", 179);
                Type(ConsoleKey.Escape, '\u001b');
                Screen("Выбранный адаптер недоступен", 180);
                Type(ConsoleKey.Escape, '\u001b');
                Screen("Главное меню", 157);
                Type(ConsoleKey.Escape, '\u001b');
            });
            thread.IsBackground = true;
            thread.Start();
            int code = new Menu(false, new Tests.Fake(), model, commands).Run();
            return code == 0 && thread.Join(2000) && model.Reads == 6 && model.Opened == 1 && model.Details == 1 &&
                commands.Calls.SequenceEqual(new[] { "winsock", "tcp" }) ? 0 : 158;
        }

        private static int SessionKeys()
        {
            var host = new Tests.Fake();
            host.State.Sessions[2] = host.Student.Sid;
            host.State.States[2] = 4;
            host.P.Loaded = true;
            var thread = new Thread(() => {
                Screen("Карточка (F4)", 101);
                Type(ConsoleKey.DownArrow, '\0');
                Type(ConsoleKey.F6, '\0');
                if (!Screen("[F9] Подтвердить", 102).Contains("2 отключён")) Environment.Exit(103);
                Type(ConsoleKey.Escape, '\u001b');
                Screen("Карточка (F4)", 104);
                if (host.Calls.Count != 0) Environment.Exit(105);
                Type(ConsoleKey.F6, '\0');
                Screen("[F9] Подтвердить", 106);
                OwnConsole();
                Type(ConsoleKey.F9, '\0');
                Screen("Выход подтверждён", 107);
                Type(ConsoleKey.Escape, '\u001b');
            });
            thread.IsBackground = true;
            thread.Start();
            new Menu(false, host).Users();
            return thread.Join(2000) && host.State.Users.Contains(host.Student) && !host.P.Loaded &&
                host.State.Sessions.Single().Value == host.Owner.Sid && host.Calls.SequenceEqual(new[] { "exit" }) ? 0 : 108;
        }

        private static int Batch(bool partial)
        {
            var host = new Tests.Fake();
            host.State.Users.Add(host.Second);
            host.State.Sessions[2] = host.Student.Sid;
            host.P.Loaded = true;
            if (partial)
            {
                host.DeleteErrors.Enqueue(5);
                host.BeforeRead = () => {
                    if (!host.Calls.Contains("forget")) return;
                    host.BeforeRead = null;
                    throw new InvalidOperationException("Temporary refresh error");
                };
            }
            var thread = new Thread(() => {
                Screen("Карточка (F4)", 70);
                Type(ConsoleKey.DownArrow, '\0');
                Type(ConsoleKey.Spacebar, ' ');
                Type(ConsoleKey.End, '\0');
                Type(ConsoleKey.Spacebar, ' ');
                Screen("на удаление 2", 71);
                Type(ConsoleKey.F9, '\0');
                Type(ConsoleKey.F8, '\0');
                Screen("[F9] Подтвердить", 109);
                Type(ConsoleKey.Escape, '\u001b');
                Screen("на удаление 2", 110);
                if (host.Calls.Count != 0) Environment.Exit(111);
                Type(ConsoleKey.F8, '\0');
                string review = Screen("[F9] Подтвердить", 72);
                if (!review.Contains(host.Student.Name) || !review.Contains(host.Second.Name) ||
                    !review.Contains("Выход из сеансов 2") || !review.Contains("Выбрано 2")) Environment.Exit(73);
                OwnConsole();
                Type(ConsoleKey.F9, '\0');
                // No input until the complete batch result is on screen.
                Screen(partial ? "Готово 1 из 2. Не завершено 1" : "Готово 2 из 2. Не завершено 0", 74);
                Type(ConsoleKey.Enter, '\r');
                if (partial)
                {
                    Screen("Актуальные данные недоступны", 112);
                    Type(ConsoleKey.F5, '\0');
                }
                string after = Screen("Карточка (F4)", 75);
                if (!after.Contains("на удаление 0") || after.Contains(host.Student.Name) != partial ||
                    after.Contains(host.Second.Name)) Environment.Exit(76);
                Type(ConsoleKey.Escape, '\u001b');
            });
            thread.IsBackground = true;
            thread.Start();
            new Menu(false, host).Users();
            if (!thread.Join(2000)) return 113;
            if (partial) return host.State.Users.SequenceEqual(new[] { host.Owner, host.Student, host.Admin }) &&
                host.State.Profiles.Single() == host.P && host.Calls.Count(c => c == "account") == 2 &&
                !host.Calls.Contains("tree") && host.BeforeRead == null ? 0 : 114;
            return host.State.Users.SequenceEqual(new[] { host.Owner, host.Admin }) &&
                host.State.Sessions.Single().Value == host.Owner.Sid && host.State.Profiles.Count == 0 &&
                String.Join(",", host.Calls) == "save,exit,account,profile,tree,forget,save,account,forget" ? 0 : 77;
        }

        internal static int Child(string sample)
        {
            if (!Hosted()) return 10;
            FreeConsole();
            if (sample == "launch") return LaunchWorker();
            if (!AllocConsole()) return 14;
            OwnConsole();
            if (Console.IsInputRedirected || Console.IsOutputRedirected) return 15;
            var timeout = new Thread(() => { Thread.Sleep(28000); Environment.Exit(16); });
            timeout.IsBackground = true;
            timeout.Start();
            if (sample == "card") return Card();
            if (sample == "batch" || sample == "partial" || sample == "sessions" || sample == "edit" || sample == "network")
            {
                Console.InputEncoding = new System.Text.UnicodeEncoding(false, false);
                Console.OutputEncoding = new System.Text.UnicodeEncoding(false, false);
                if (sample == "sessions") return SessionKeys();
                if (sample == "network") return NetworkKeys();
                if (sample == "edit") return Edit();
                return Batch(sample == "partial");
            }
            string logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ErrorLog.Name);
            string prior = File.Exists(logPath) ? File.ReadAllText(logPath) : "";
            const string privateText = "not-a-path-SisyaPrivate";
            string parent = null, leaf = null;
            int preview = 0;
            if (sample == "preview")
            {
                string root = Path.Combine(Path.GetTempPath(), "SisyaPreview-" + Guid.NewGuid().ToString("N"));
                if (root.Length >= 245 || File.Exists(root) || Directory.Exists(root)) return 34;
                Directory.CreateDirectory(root);
                parent = root + "\\" + new String('p', 253 - root.Length);
                leaf = parent + "\\" + new String('d', 65);
                if (!CreateDirectoryW(@"\\?\" + parent, IntPtr.Zero) || !CreateDirectoryW(@"\\?\" + leaf, IntPtr.Zero)) return 35;
            }
            var keys = new Thread(() => {
                string menu = Screen("Главное меню", 21);
                if (!menu.Contains("SisyaTools 1.4.2 ")) Environment.Exit(39);
                Screen("[Esc] Выход", 45);
                Type(ConsoleKey.F2, '\0');
                Screen("Смена администратора", 22);
                Type(ConsoleKey.Escape, '\u001b');
                Screen("Главное меню", 23);
                Type(ConsoleKey.D2, '2');
                Screen("Вставьте один полный путь", 24);
                if (leaf != null)
                    foreach (char c in leaf) Type(ConsoleKey.X, c);
                if (sample == "invalid")
                    foreach (char c in privateText) Type(ConsoleKey.X, c);
                Type(ConsoleKey.Enter, '\r');
                if (sample == "invalid")
                {
                    Screen("[Enter] Вернуться", 41);
                    Type(ConsoleKey.Escape, '\u001b');
                }
                if (leaf != null)
                {
                    string screen = Screen("[F9] Подтвердить", 36, "[Enter] Вернуться");
                    int width = Console.BufferWidth;
                    int margin = new UiPage(Console.WindowWidth, Console.WindowHeight).Margin;
                    screen = String.Concat(Enumerable.Range(0, screen.Length / width)
                        .Select(i => screen.Substring(i * width + margin, Console.WindowWidth - 2 * margin).TrimEnd()));
                    if (!screen.Contains("[F9] Подтвердить")) preview = 33;
                    else if (screen.Contains(leaf)) preview = 32;
                    else if (screen.Contains(parent) && !screen.Contains(parent + "\\")) preview = 31;
                    else preview = 37;
                    Type(ConsoleKey.Escape, '\u001b');
                }
                Screen("Главное меню", 25);
                Type(ConsoleKey.Escape, '\u001b');
            });
            keys.IsBackground = true;
            keys.Start();
            int exit;
            if (sample == "short" || sample == "invalid")
            {
                string exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SisyaTools.exe");
                var package = Assembly.LoadFrom(exe);
                if (package.GetName().Version != new Version(1, 4, 1, 0) ||
                    FileVersionInfo.GetVersionInfo(exe).FileVersion != "1.4.2.0") return 40;
                exit = (int)package.EntryPoint.Invoke(null, new object[] { new[] { "--elevated" } });
            }
            else exit = Program.Main(new[] { "--elevated" });
            if (exit != 0 || !keys.Join(1000)) return 26;
            OwnConsole();
            string after = File.Exists(logPath) ? File.ReadAllText(logPath) : "";
            if (sample == "invalid")
            {
                if (!after.StartsWith(prior, StringComparison.Ordinal)) return 42;
                string delta = after.Substring(prior.Length);
                return delta.Contains(" | v1.4.2 | ") && delta.Contains("Проверка пути") &&
                    !delta.Contains(privateText) && delta.Contains("Стек |") &&
                    delta.Split(new[] { "--- ОШИБКА |" }, StringSplitOptions.None).Length == 2 ? 0 : 43;
            }
            if (prior != after) return 44;
            if (leaf != null)
            {
                // Leave both empty folders to the disposable runner. No deletion in this probe.
                if (FileTree.Identify(parent) == "" || FileTree.Identify(leaf) == "") return 38;
                return preview;
            }
            string line = Sample(sample);
            foreach (char c in line) Type(ConsoleKey.X, c);
            Type(ConsoleKey.Enter, '\r');
            string result = Menu.ReadPath();
            if (result == null || result.Length > 999) return 27;
            if (result == line) return 0;
            int same = 0;
            while (same < Math.Min(result.Length, line.Length) && line[same] == result[same]) ++same;
            return 10000000 + result.Length * 10000 + same;
        }
    }
}

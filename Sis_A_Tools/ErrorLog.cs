using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.IO;
using System.Text;

namespace SisyaTools
{
    internal static class ErrorLog
    {
        internal const string Name = "SisyaTools-errors.txt";

        internal static string Describe(Exception e)
        {
            var native = e as Win32Exception;
            if (native == null) return e.Message;
            string suffix = " (" + native.NativeErrorCode + ")";
            return e.Message.EndsWith(suffix, StringComparison.Ordinal) ? e.Message :
                e.Message + " [Windows " + native.NativeErrorCode + "]";
        }

        private static string Clean(string text)
        {
            var b = new StringBuilder();
            foreach (char c in text ?? "")
                b.Append(Char.IsControl(c) || Char.GetUnicodeCategory(c) ==
                    System.Globalization.UnicodeCategory.Format ? ' ' : c);
            return b.ToString();
        }

        // One interactive operation at a time. Keep recent context in RAM and
        // write only failed operations. A long batch cannot grow this indefinitely.
        private sealed class History
        {
            internal readonly string Id = Guid.NewGuid().ToString("N").Substring(0, 12);
            internal readonly Stopwatch Timer = Stopwatch.StartNew();
            internal readonly Queue<string> Events = new Queue<string>();
            internal readonly HashSet<string> Refusals = new HashSet<string>();
            internal string Path;
            internal string NetworkProblem;
            internal int Dropped, Failures;
        }

        [ThreadStatic] private static History history;
        [ThreadStatic] private static Timing active;

        // Measure only machine work. No timer spans a confirmation prompt.
        // A slow success gets its own entry, independent of error history.
        internal sealed class Timing : IDisposable
        {
            private readonly string label, directory;
            private readonly Func<long> elapsed;
            private readonly StringBuilder steps = new StringBuilder();
            private readonly Timing previous;

            internal Timing(string label, string directory, Func<long> elapsed)
            {
                this.label = label;
                this.directory = directory;
                this.elapsed = elapsed;
                previous = active;
                active = this;
            }

            internal void Mark(string step)
            {
                steps.Append("  +").Append(elapsed()).Append(" мс | ").AppendLine(Clean(step));
            }

            public void Dispose()
            {
                if (active != this) return;
                active = previous;
                long ms = elapsed();
                if (ms < 3000) return;
                try
                {
                    var app = typeof(ErrorLog).Assembly;
                    string path = Path.Combine(directory ?? Path.GetDirectoryName(app.Location), Name);
                    var text = new StringBuilder("--- ДОЛГАЯ ОПЕРАЦИЯ | ")
                        .Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz"))
                        .Append(" | ПК ").Append(Environment.MachineName).Append(" | v").Append(Program.DisplayVersion)
                        .Append(" | ").Append(Clean(label)).Append(" | ").Append(ms).AppendLine(" мс")
                        .AppendLine(SystemInfo()).Append(steps).Append("--- Конец замера");
                    FileTree.AppendLog(path, text.ToString());
                }
                catch (Exception ex) { Note("Не удалось записать замер | " + Describe(ex)); }
            }
        }

        internal static Timing Measure(string label)
        {
            var clock = Stopwatch.StartNew();
            return new Timing(label, null, () => clock.ElapsedMilliseconds);
        }

        internal static void Step(string name)
        {
            if (active != null) active.Mark(name);
        }

        internal static void Begin()
        {
            history = new History();
            Note("Начало операции");
        }

        // Only confirmed changes enter this scope. Do not copy console results, URLs,
        // proxy values, hosts lines or arbitrary exception messages to the log.
        internal static string NetworkChange(string stage, Func<string> apply, string directory = null)
        {
            var previous = history;
            history = new History();
            try
            {
                string result = apply();
                if (history.NetworkProblem == null) return result;
                return result + "\n" + Write("Сеть | " + stage, null, null, directory);
            }
            finally { history = previous; }
        }

        internal static void NetworkIssue(string step, Exception error = null)
        {
            if (history == null) return;
            if (error != null)
            {
                step += " | " + error.GetType().Name + " HRESULT=0x" + error.HResult.ToString("X8");
                var native = error as Win32Exception;
                if (native != null) step += " Windows=" + native.NativeErrorCode;
            }
            Note(step);
            if (history.NetworkProblem == null) history.NetworkProblem = step;
        }

        internal static bool FirstRefusal(string sid, string reason)
        {
            return history == null || history.Refusals.Add(sid + "|" + reason);
        }

        internal static void Note(string message)
        {
            if (history == null) return;
            if (history.Events.Count >= 512) { history.Events.Dequeue(); ++history.Dropped; }
            if (message.Length > 2400) message = message.Substring(0, 2397) + "...";
            history.Events.Enqueue("  +" + history.Timer.ElapsedMilliseconds + " мс | " + Clean(message));
        }

        internal static void State(string label, Target t, Snapshot state)
        {
            if (history == null) return;
            try
            {
                var a = state.Users.FirstOrDefault(x => x.Sid == t.Sid);
                Note(label + " | SID " + t.Sid + " | учётка=" + (a == null ? "отсутствует" :
                    a.Name + " admin=" + a.Admin + " enabled=" + a.Enabled + " local=" + a.LocalOnly +
                    " service=" + a.Service + " expires=" + a.Expires + " flags=" + a.Flags +
                    " passwordInDate=" + a.PasswordInDate) +
                    " | текущий=" + (t.Sid == state.Operator) + " запуск=" + (t.Sid == state.RunAs) +
                    " HKU=" + state.Hives.Contains(t.Sid) + " сеансы=[" + String.Join(",", state.LoggedIn(t.Sid)) + "]");
                foreach (Profile p in state.Profiles.Where(p => t.Covers(p.Sid) ||
                    (t.Path.Length != 0 && Paths.Overlap(t.Path, p.Path))))
                    Note("Привязка | " + p.Sid + " | " + p.Path + " | registryOnly=" + p.RegistryOnly +
                        " keys=" + p.Keys + " missingKey=" + p.MissingKey + " источники=[" + p.Sources + "]" +
                        " conflict=" + p.Conflict + " special=" + p.Special + " loaded=" + p.Loaded +
                        " HKU=" + state.Hives.Contains(p.Sid) + " account=" + state.Users.Any(u => u.Sid == p.Sid));
            }
            catch (Exception ex) { Note("Неполный снимок | " + Describe(ex)); }
        }

        private static string SystemInfo()
        {
            string os = Environment.OSVersion.Version.ToString();
            try
            {
                using (var machine = Profiles.Machine())
                using (var cv = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                using (var fx = machine.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full"))
                {
                    if (cv != null) os += "." + cv.GetValue("UBR", "?") + " " + cv.GetValue("EditionID", "?") +
                        " " + cv.GetValue("DisplayVersion", cv.GetValue("ReleaseId", ""));
                    if (fx != null) os += " | Framework Release=" + fx.GetValue("Release", "?");
                }
            }
            catch (Exception ex) { os += " | ОС частично определена " + ex.GetType().Name; }
            return Clean(os) + " | OS=" + (Environment.Is64BitOperatingSystem ? "x64" : "x86") +
                " процесс=" + (IntPtr.Size * 8) + " CLR=" + Environment.Version;
        }

        private static void Events(StringBuilder b, History h)
        {
            if (h.Dropped != 0) b.AppendLine("Более ранних событий вне буфера - " + h.Dropped);
            foreach (string line in h.Events) b.AppendLine(line);
        }

        internal static string Write(string stage, Target t, Exception e, string directory = null)
        {
            try
            {
                var h = history ?? new History();
                var app = typeof(ErrorLog).Assembly;
                string path = Path.Combine(directory ?? Path.GetDirectoryName(app.Location), Name);
                var b = new StringBuilder();
                b.Append("--- ОШИБКА | ").Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz"))
                    .Append(" | ПК ").Append(Environment.MachineName).Append(" | v").Append(Program.DisplayVersion)
                    .Append(" | операция ").Append(h.Id).Append(" | # ").AppendLine((++h.Failures).ToString());
                b.AppendLine(SystemInfo());
                b.Append("Этап | ").AppendLine(Clean(stage));
                if (t != null)
                {
                    b.Append("Цель | ").Append(Clean(t.Name)).Append(" | SID ").Append(Clean(t.Sid))
                        .Append(" | путь ").AppendLine(Clean(t.Path));
                    b.Append("Повтор=").Append(t.Retry).Append(" задание=").Append(t.Saved)
                        .Append(" старый профиль=").Append(t.Orphan).Append(" отсутствие учётки подтверждено=")
                        .Append(t.AccountGone).Append(" | другие SID ").AppendLine(Clean(String.Join(", ", t.Related)));
                    b.Append("Том=").Append(Clean(t.Volume)).Append(" объект=").Append(Clean(t.Stamp))
                        .Append(" метаданные=").AppendLine(Clean(t.Inventory));
                }
                Events(b, h);
                if (h.NetworkProblem != null) b.Append("Ошибка | ").AppendLine(Clean(h.NetworkProblem));
                int depth = 0;
                for (Exception cause = e; cause != null && depth++ < 6; cause = cause.InnerException)
                {
                    b.Append("Ошибка | ").Append(cause.GetType().FullName).Append(" HRESULT=0x")
                        .Append(cause.HResult.ToString("X8"));
                    var native = cause as Win32Exception;
                    if (native != null) b.Append(" Windows=").Append(native.NativeErrorCode);
                    b.Append(" | ").AppendLine(Clean(cause.Message));
                    if (!String.IsNullOrEmpty(cause.StackTrace)) b.Append("Стек | ").AppendLine(Clean(cause.StackTrace));
                }
                b.Append("--- Конец ошибки | +").Append(h.Timer.ElapsedMilliseconds).Append(" мс");
                FileTree.AppendLog(path, b.ToString());
                h.Path = path;
                h.Events.Clear();
                h.Dropped = 0;
                return "Журнал - " + path;
            }
            catch (Exception problem) { return "Журнал не записан - " + Describe(problem); }
        }

        internal static string Finish()
        {
            var h = history;
            history = null;
            if (h == null || h.Path == null || h.Events.Count == 0) return null;
            try
            {
                var b = new StringBuilder("--- Итог операции " + h.Id + " | ПК " + Environment.MachineName + "\r\n");
                Events(b, h);
                b.Append("Всего ошибок - ").Append(h.Failures).Append(" | +").Append(h.Timer.ElapsedMilliseconds).Append(" мс");
                FileTree.AppendLog(h.Path, b.ToString());
                return null;
            }
            catch (Exception ex) { return "Итог не записан - " + Describe(ex); }
        }
    }
}

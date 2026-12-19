using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using Microsoft.Win32.SafeHandles;

namespace SisyaTools
{
    // The Settings app owns the reset and the reboot. Never simulate keystrokes or search the desktop for "Yes".
    internal sealed class WindowsNetworkReset
    {
        private const string LinkId = "SystemSettings_Connections_PushButtonReset_HyperlinkButton";
        private const string ButtonId = "SystemSettings_Network_Status_PushButtonReset_Button";
        private const int TimeoutMs = 12000;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private IntPtr window;
        private int settingsPid;
        private bool submitted;

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out int pid);
        [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(int access, bool inherit, int pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref int length);

        private static bool IsSystemProcess(int pid, string file)
        {
            const int queryLimitedInformation = 0x1000;
            using (var process = OpenProcess(queryLimitedInformation, false, pid))
            {
                var path = new StringBuilder(1024);
                int size = path.Capacity;
                string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), file);
                return !process.IsInvalid && QueryFullProcessImageName(process, 0, path, ref size) &&
                    String.Equals(path.ToString(), expected, StringComparison.OrdinalIgnoreCase);
            }
        }

        private static bool IsFrame(IntPtr handle)
        {
            int pid;
            return handle != IntPtr.Zero && GetWindowThreadProcessId(handle, out pid) != 0 &&
                (IsSystemProcess(pid, @"System32\ApplicationFrameHost.exe") ||
                 IsSystemProcess(pid, @"ImmersiveControlPanel\SystemSettings.exe"));
        }

        private static AutomationElement One(AutomationElement parent, ControlType type, string id)
        {
            var matches = parent.FindAll(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, type),
                new PropertyCondition(AutomationElement.AutomationIdProperty, id)));
            if (matches.Count > 1) throw new InvalidOperationException("Неоднозначный элемент параметров Windows.");
            return matches.Count == 1 ? matches[0] : null;
        }

        private void Invoke(AutomationElement item, bool final)
        {
            var action = (InvokePattern)item.GetCurrentPattern(InvokePattern.Pattern);
            if (item.Current.ProcessId != settingsPid || !item.Current.IsEnabled ||
                !IsSystemProcess(settingsPid, @"ImmersiveControlPanel\SystemSettings.exe") ||
                GetForegroundWindow() != window || !IsFrame(window) || clock.ElapsedMilliseconds >= TimeoutMs)
                throw new InvalidOperationException("Окно параметров изменилось или не отвечает.");
            submitted = final;
            action.Invoke();
        }

        internal static bool MatchesQuestion(string title, string question, string yes, string no)
        {
            return title == "Сброс сети" && question == "Вы действительно хотите сбросить параметры сети?" &&
                    yes == "Да" && no == "Нет" ||
                title == "Network reset" && question == "Are you sure you want to reset your network settings?" &&
                    yes == "Yes" && no == "No";
        }

        internal static bool MatchesDialog(string title, string[] lines, string[] buttons)
        {
            return lines.Length == 2 && title == lines[0] && buttons.Length == 2 &&
                MatchesQuestion(title, lines[1], buttons[0], buttons[1]);
        }

        private static AutomationElement Popup(AutomationElement page)
        {
            AutomationElement result = null;
            foreach (AutomationElement item in page.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ClassNameProperty, "Popup")))
            {
                // Windows 10 can expose an additional empty Popup alongside the actual dialog.
                if (item.FindFirst(TreeScope.Children, Condition.TrueCondition) == null) continue;
                if (result != null) throw new InvalidOperationException("Открыто несколько диалогов.");
                result = item;
            }
            return result;
        }

        private bool Confirm(AutomationElement dialog)
        {
            if (dialog.Current.ControlType != ControlType.Window || dialog.Current.ProcessId != settingsPid ||
                dialog.Current.IsOffscreen) return false;
            var buttons = dialog.FindAll(TreeScope.Children,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
            var text = dialog.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));
            if (buttons.Count != 2 || text.Count != 2) return false;
            foreach (var group in new[] { buttons, text })
                foreach (AutomationElement item in group)
                    if (item.Current.ProcessId != settingsPid || item.Current.IsOffscreen) return false;
            if (!MatchesDialog(dialog.Current.Name, new[] { text[0].Current.Name, text[1].Current.Name },
                new[] { buttons[0].Current.Name, buttons[1].Current.Name })) return false;
            Invoke(buttons[0], true);
            return true;
        }

        private enum Step { Link, Button, Dialog }

        private string Navigate()
        {
            var step = Step.Link;
            while (clock.ElapsedMilliseconds < TimeoutMs)
            {
                Thread.Sleep(150);
                IntPtr active = GetForegroundWindow();
                if (window == IntPtr.Zero)
                {
                    if (!IsFrame(active)) continue;
                    window = active;
                }
                if (active != window) return "Активное окно сменилось. Автоматический переход остановлен.";
                var page = AutomationElement.FromHandle(window);
                var dialog = Popup(page);
                if (dialog != null)
                {
                    if (step != Step.Dialog || !Confirm(dialog))
                        return "Не удалось подтвердить назначение диалога. Проверьте вопрос Windows вручную.";
                    return "Подтверждение передано Windows. Дождитесь системного сообщения о перезагрузке.";
                }
                if (step == Step.Dialog) continue;
                bool link = step == Step.Link;
                var item = One(page, link ? ControlType.Hyperlink : ControlType.Button, link ? LinkId : ButtonId);
                if (item == null || !item.Current.IsEnabled) continue;
                if (link) settingsPid = item.Current.ProcessId;
                Invoke(item, false);
                step = link ? Step.Button : Step.Dialog;
            }
            return "Время ожидания истекло. Проверьте, на каком шаге остановились параметры Windows.";
        }

        internal string Execute()
        {
            // A provider can block Invoke. A late response must never start another step.
            Exception failure = null;
            var work = Task.Run(() => {
                try { return Navigate(); }
                catch (Exception ex)
                {
                    failure = ex;
                    return (submitted ? "Результат не подтверждён. Не повторяйте сброс. " :
                        "Автоматический переход остановлен. ") + NetworkCommands.Failure(ex);
                }
            });
            if (!work.Wait(TimeoutMs + 1000))
            {
                ErrorLog.NetworkIssue("Время ожидания ответа Windows истекло");
                return "Windows не ответила вовремя. Проверьте её сообщения, не повторяйте сброс.";
            }
            if (!submitted || failure != null)
                ErrorLog.NetworkIssue(submitted ? "Ответ после подтверждения" : "Переход к сбросу", failure);
            return work.Result;
        }
    }
}

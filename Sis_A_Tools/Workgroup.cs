using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace SisyaTools
{
    internal sealed class Membership
    {
        internal const int Group = 2, Domain = 3;
        internal const string TargetName = "WORKGROUP";
        internal int Kind;
        internal string Name;

        [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int NetGetJoinInformation(string server, out IntPtr name, out int status);
        [DllImport("netapi32.dll", ExactSpelling = true)]
        private static extern int NetApiBufferFree(IntPtr buffer);
        [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int NetUnjoinDomain(string server, string account, string password, uint options);
        [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int NetJoinDomain(string server, string name, string ou, string account, string password, uint options);

        internal static Membership Read()
        {
            IntPtr name;
            int kind;
            int status = NetGetJoinInformation(null, out name, out kind);
            if (status != 0) throw new Win32Exception(status);
            try
            {
                var value = new Membership { Kind = kind, Name = Marshal.PtrToStringUni(name) ?? "" };
                ErrorLog.Note("Членство ПК | тип=" + kind + " имя=" + value.Name);
                return value;
            }
            finally { if (name != IntPtr.Zero) NetApiBufferFree(name); }
        }

        internal static Account RequireAdmin(IEnumerable<Account> users, string preferred)
        {
            Account admin = users.Where(a => a.AvailableAdmin)
                .OrderByDescending(a => a.Sid == preferred).ThenBy(a => a.BuiltIn).FirstOrDefault();
            if (admin == null)
                throw new InvalidOperationException("Сначала создайте или включите местного администратора в разделе Пользователи.");
            return admin;
        }

        internal static void VerifyLocalLogin(IEnumerable<Account> users, Account admin)
        {
            if (admin == null || !users.Any(a => a.Sid == admin.Sid && a.Name == admin.Name && a.AvailableAdmin))
                throw new InvalidOperationException("Показанный местный администратор недоступен. Проверьте местный вход до перезагрузки.");
        }

        internal void Validate(Membership current, IEnumerable<Account> users, Account admin)
        {
            if (Kind != Domain || current.Kind != Domain || String.IsNullOrWhiteSpace(Name) ||
                !Paths.Same(Name, current.Name))
                throw new InvalidOperationException("Домен изменился. Проверьте данные заново.");
            VerifyLocalLogin(users, admin);
        }

        internal void Apply(Account admin, Func<Membership> read, Func<List<Account>> accounts,
                            Func<int> leave, Func<int> join)
        {
            var recovery = accounts();
            Validate(read(), recovery, admin);
            ErrorLog.Note("Выход из домена | " + Name + " | местный администратор " + admin.Sid);
            int result = leave();
            ErrorLog.Note("NetUnjoinDomain | код=" + result);
            if (result != 0)
                throw new Win32Exception(result, "Windows не подтвердила выход из домена. Переход в WORKGROUP не запускался. " +
                    new Win32Exception(result).Message);
            // No account-disable request to the old DC. Never retry either mutation blindly.
            result = join();
            ErrorLog.Note("NetJoinDomain WORKGROUP | код=" + result);
            if (result != 0)
                throw new Win32Exception(result, "Windows приняла выход из домена, но не установила WORKGROUP. " +
                    "Проверьте рабочую группу в свойствах ПК. " + new Win32Exception(result).Message);
        }

        internal void Move(Account admin)
        {
            try
            {
                Apply(admin, Read, Accounts.All, () => NetUnjoinDomain(null, null, null, 0),
                    () => NetJoinDomain(null, TargetName, null, null, null, 0));
            }
            finally
            {
                try { Read(); }
                catch (Exception e) { ErrorLog.Note("Чтение членства после операции | " + ErrorLog.Describe(e)); }
            }
        }
    }

    internal sealed partial class Menu
    {
        internal static UiReport DomainReview(string machine, string domain, Account admin)
        {
            return new UiReport("Выход из домена в WORKGROUP", new[] {
                "Компьютер       " + machine,
                "Переход         " + domain + " -> WORKGROUP",
                @"Местный вход    .\" + admin.Name,
                "SID             " + admin.Sid, "",
                "[!] После перезагрузки потребуется местная учётная запись.",
                "Убедитесь, что знаете её пароль. Программа его не проверяет."
            }, "Вывести этот ПК из домена и перейти в WORKGROUP?", false);
        }

        private void Workgroup()
        {
            const string title = "Выход из домена в WORKGROUP";
            UiConsole.Wait(title, "Проверка членства компьютера...");
            try
            {
                var current = Membership.Read();
                if (current.Kind == Membership.Group)
                {
                    UiReport.Show(title, "ПК уже вне домена. Изменений нет.", "",
                        "Компьютер       " + Environment.MachineName, "Рабочая группа  " + current.Name);
                    return;
                }
                if (current.Kind != Membership.Domain || String.IsNullOrWhiteSpace(current.Name))
                    throw new InvalidOperationException("Членство в домене не подтверждено. Изменений нет.");
                Account admin;
                using (var identity = WindowsIdentity.GetCurrent())
                    admin = Membership.RequireAdmin(Accounts.All(), identity.User.Value);
                if (!DomainReview(Environment.MachineName, current.Name, admin).Confirm()) return;
                UiConsole.Wait(title, "Переход в WORKGROUP...");
                current.Move(admin);
                if (!UiReport.Restart(title, "[OK] Windows приняла изменения.",
                    "Для завершения перехода нужна перезагрузка.", "Компьютер       " + Environment.MachineName,
                    @"Местный вход    .\" + admin.Name).Confirm()) return;
                // The reboot prompt may remain open long after the domain change.
                try { Membership.VerifyLocalLogin(Accounts.All(), admin); }
                catch (Exception e)
                {
                    Failure("Проверка местного входа перед перезагрузкой", null, e,
                        "Изменения приняты. Перезагрузка отложена. Проверьте местную учётку администратора.");
                    return;
                }
                var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/r /t 0")
                    { UseShellExecute = false, CreateNoWindow = true };
                using (var process = Process.Start(start))
                {
                    if (process == null || !process.WaitForExit(10000) || process.ExitCode != 0)
                        throw new InvalidOperationException("Перезагрузка не подтверждена. Проверьте состояние ПК.");
                }
            }
            catch (Exception e) { Failure("Переход в WORKGROUP", null, e); }
        }
    }
}

using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace SisyaTools
{
    internal sealed class ProxyUser
    {
        internal string Sid, Name, Path;
        internal ProxySettings Before;
        internal bool SessionOwner;
        internal string Skip;

        internal static string Restriction(Profile profile, bool loaded, Account account = null)
        {
            if (account != null && (!account.Visible || account.Service)) return "служебная учётная запись";
            if (profile == null) return "профиль не создан";
            if (profile.Special) return "служебный или перемещаемый профиль";
            if (profile.Conflict || profile.RegistryOnly || profile.Keys != ProfileKeys.Primary ||
                String.IsNullOrEmpty(profile.Path)) return "не подтверждены владелец и путь профиля";
            if (!profile.Loaded && !loaded) return "пользователь вышел, для WinINet нужен его сеанс";
            if (!profile.Loaded || !loaded) return "состояние профиля изменилось";
            return null;
        }

        internal static List<ProxyUser> ListUsers()
        {
            var result = new List<ProxyUser>();
            string admin = ProxyBridge.Sid(), owner = null;
            try { owner = Owner(); }
            catch (Exception ex) { result.Add(new ProxyUser { Name = "Владелец сеанса", Skip = NetworkCommands.Failure(ex) }); }
            var profiles = Profiles.Read();
            var hives = Profiles.LoadedHives();
            var accounts = Accounts.All();
            var ids = new[] { owner, admin }.Concat(accounts.Where(a => a.Visible).Select(a => a.Sid));
            foreach (string sid in ids.Where(s => s != null).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var account = accounts.FirstOrDefault(a => a.Sid == sid);
                var user = new ProxyUser { Name = account == null ? sid : account.Name, Sid = sid, SessionOwner = sid == owner };
                result.Add(user);
                try
                {
                    var profile = profiles.SingleOrDefault(p => p.Sid == sid);
                    user.Skip = Restriction(profile, hives.Contains(sid), account);
                    if (user.Skip != null) continue;
                    if (sid != admin && sid != owner) { user.Skip = "запустите программу в сеансе пользователя"; continue; }
                    user.Name = new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value;
                    user.Path = profile.Path;
                    user.Before = ProxyBridge.Exchange(sid);
                }
                catch (Exception ex) { user.Skip = NetworkCommands.Failure(ex); }
            }
            return result;
        }

        internal static ProxyUser Read(bool owner)
        {
            string sid = owner ? Owner() : ProxyBridge.Sid();
            if (sid == null) throw new InvalidOperationException("Владелец сеанса неизвестен. Выберите пользователя по F2.");
            var profile = Profiles.Read().SingleOrDefault(p => p.Sid == sid);
            var account = Accounts.All().SingleOrDefault(a => a.Sid == sid);
            string problem = Restriction(profile, Profiles.LoadedHives().Contains(sid), account);
            if (problem != null) throw new InvalidOperationException(problem + " - " + sid);
            string name = new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value;
            return new ProxyUser { Name = name, Sid = sid, Path = profile.Path, SessionOwner = owner,
                Before = ProxyBridge.Exchange(sid) };
        }

        internal bool Matches(ProxyUser now)
        {
            return now.Sid == Sid && now.Name == Name && Paths.Same(now.Path, Path) && now.Before.Same(Before);
        }

        internal string Apply(ProxySettings next)
        {
            if (Before.Same(next)) return "Изменений нет.";
            if (!Matches(Read(SessionOwner))) return "Пользователь, профиль или настройки изменились. Запись отменена.";
            var actual = ProxyBridge.Exchange(Sid, Before, next);
            if (actual.Same(next)) return "Параметры LAN проверены. " + actual.Summary;
            ErrorLog.NetworkIssue("Контрольное чтение LAN не совпало");
            return "Часть параметров не подтверждена. Проверьте свойства браузера. Получено - " + actual.Summary;
        }

        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(int access, bool inherit, int pid);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

        // Resolve the interactive shell's SID locally, without a domain account lookup on F5.
        internal static string Owner()
        {
            const int queryLimited = 0x1000, tokenQuery = 8;
            int pid;
            var shell = GetShellWindow();
            if (shell == IntPtr.Zero || GetWindowThreadProcessId(shell, out pid) == 0) return null;
            var process = OpenProcess(queryLimited, false, pid);
            if (process == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                IntPtr token;
                if (!OpenProcessToken(process, tokenQuery, out token)) throw new Win32Exception(Marshal.GetLastWin32Error());
                try
                {
                    int again;
                    if (GetShellWindow() != shell || GetWindowThreadProcessId(shell, out again) == 0 || again != pid) return null;
                    using (var identity = new WindowsIdentity(token)) return identity.User.Value;
                }
                finally { CloseHandle(token); }
            }
            finally { CloseHandle(process); }
        }
    }
}

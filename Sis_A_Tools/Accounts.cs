using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace SisyaTools
{
    internal sealed class Account
    {
        internal string Sid, Name;
        internal string FullName = "";
        internal uint Flags;
        internal const uint DisabledFlag = 2, LockedFlag = 16, PermanentFlag = 0x10000,
            NoChangeFlag = 0x40, ExpiredFlag = 0x800000, SmartCardFlag = 0x40000;
        internal bool Disabled { get { return (Flags & DisabledFlag) != 0; } }
        internal bool Locked { get { return (Flags & LockedFlag) != 0; } }
        internal bool Permanent { get { return (Flags & PermanentFlag) != 0; } }
        internal bool NoChange { get { return (Flags & NoChangeFlag) != 0; } }
        internal bool Expired { get { return (Flags & ExpiredFlag) != 0; } }
        internal bool BuiltinAdmin { get { return Sid.EndsWith("-500", StringComparison.Ordinal); } }
        internal bool Visible { get { return LocalOnly && !NonUser && (!BuiltIn || BuiltinAdmin); } }
        internal bool Admin, Enabled, LocalOnly, Service, NonUser;
        private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        internal uint Expires = UInt32.MaxValue;
        internal bool PasswordInDate = true;

        internal bool AvailableAdmin
        {
            get
            {
                // Recovery requires a local password logon. Guest, managed system
                // identities and smart-card-only accounts cannot serve as backups.
                return Admin && Enabled && !Disabled && !Locked && !Expired && PasswordInDate &&
                    Visible && !Service && (Flags & SmartCardFlag) == 0 &&
                    (Expires == UInt32.MaxValue || Expires > (DateTime.UtcNow - Epoch).TotalSeconds);
            }
        }
        internal bool BuiltIn { get { return UInt32.Parse(Sid.Substring(Sid.LastIndexOf('-') + 1)) < 1000; } }
    }

    internal static partial class Accounts
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Info23
        {
            public IntPtr Name, FullName, Comment;
            public uint Flags;
            public IntPtr Sid;
        }

        [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int NetUserEnum(string server, int level, int filter, out IntPtr data,
            int max, out int count, out int total, ref uint resume);

        [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int NetUserGetInfo(string server, string name, int level, out IntPtr data);

        [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int NetLocalGroupGetMembers(string server, string group, int level,
            out IntPtr data, int max, out int count, out int total, ref UIntPtr resume);

        [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int NetUserDel(string server, string name);

        [DllImport("netapi32.dll")]
        private static extern int NetApiBufferFree(IntPtr data);

        private static void Check(int result)
        {
            if (result != 0) throw new Win32Exception(result);
        }

        internal static string Alias(WellKnownSidType kind)
        {
            var sid = new SecurityIdentifier(kind, null);
            var full = sid.Translate(typeof(NTAccount)).Value;
            return full.Substring(full.LastIndexOf('\\') + 1);
        }

        private static HashSet<string> Admins()
        {
            string name = Alias(WellKnownSidType.BuiltinAdministratorsSid);
            UIntPtr resume = UIntPtr.Zero;
            var members = new HashSet<string>();
            int result;
            do
            {
                IntPtr data;
                int count, total;
                result = NetLocalGroupGetMembers(null, name, 0, out data, -1, out count, out total, ref resume);
                try
                {
                    if (result != 234 || count == 0) Check(result);
                    for (int i = 0; i < count; ++i)
                        members.Add(new SecurityIdentifier(Marshal.ReadIntPtr(data, i * IntPtr.Size)).Value);
                }
                finally { if (data != IntPtr.Zero) NetApiBufferFree(data); }
            } while (result == 234);
            return members;
        }

        // Prefix through usri2_acct_expires. The full buffer is owned by NetAPI.
        [StructLayout(LayoutKind.Sequential)]
        private struct Info2
        {
            public IntPtr Name, Reserved;
            public uint Age, Privilege;
            public IntPtr Home, Comment;
            public uint Flags;
            public IntPtr Script;
            public uint AuthFlags;
            public IntPtr FullName, Note, Parameters, Workstations;
            public uint LastLogon, LastLogoff, AccountExpires;
        }

        internal static bool WithinAge(uint age, uint? maximum, bool permanent)
        {
            return permanent || maximum == UInt32.MaxValue || (maximum.HasValue && age < maximum.Value);
        }

        private static void CheckExpiry(Account user, uint? maximum)
        {
            IntPtr data;
            int code = NetUserGetInfo(null, user.Name, 2, out data);
            try
            {
                if (code != 0)
                {
                    ErrorLog.Note("Не удалось проверить срок учётки | SID=" + user.Sid + " код=" + code);
                    user.Expires = 0;
                    user.PasswordInDate = false;
                    return;
                }
                var info = (Info2)Marshal.PtrToStructure(data, typeof(Info2));
                user.Expires = info.AccountExpires;
                user.PasswordInDate = WithinAge(info.Age, maximum, user.Permanent);
            }
            finally { if (data != IntPtr.Zero) NetApiBufferFree(data); }
        }

        internal static string LocalServiceUser(string principal, string computer)
        {
            if (String.IsNullOrEmpty(principal)) return "";
            if (principal.StartsWith(@".\")) return principal.Substring(2);
            if (principal.StartsWith(computer + "\\", StringComparison.OrdinalIgnoreCase))
                return principal.Substring(computer.Length + 1);
            if (principal.EndsWith("@" + computer, StringComparison.OrdinalIgnoreCase))
                return principal.Substring(0, principal.Length - computer.Length - 1);
            return principal.IndexOf('\\') < 0 && principal.IndexOf('@') < 0 ? principal : "";
        }

        private static HashSet<string> ServiceUsers()
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var search = new ManagementObjectSearcher("SELECT StartName FROM Win32_Service"))
            {
                search.Options.Timeout = TimeSpan.FromSeconds(15);
                using (var rows = search.Get())
                foreach (ManagementObject row in rows)
                using (row)
                {
                    string local = LocalServiceUser((string)row["StartName"], Environment.MachineName);
                    if (local.Length > 0) names.Add(local);
                }
            }
            return names;
        }

        private static Account Read(string name)
        {
            IntPtr data;
            Check(NetUserGetInfo(null, name, 23, out data));
            var a = new Account();
            try
            {
                var info = (Info23)Marshal.PtrToStructure(data, typeof(Info23));
                a.Sid = new SecurityIdentifier(info.Sid).Value;
                a.Name = Marshal.PtrToStringUni(info.Name);
                a.FullName = Marshal.PtrToStringUni(info.FullName) ?? "";
                a.Flags = info.Flags;
                // Disabled, locked out and expired-password accounts are not a fallback admin.
                a.NonUser = (info.Flags & 0x0200) == 0;
                a.Enabled = !a.Disabled && !a.Locked && !a.Expired;
            }
            finally { NetApiBufferFree(data); }

            if (a.NonUser) return a;
            // USER_INFO_24 starts with BOOL usri24_internet_identity.
            Check(NetUserGetInfo(null, name, 24, out data));
            try { a.LocalOnly = Marshal.ReadInt32(data) == 0; }
            finally { NetApiBufferFree(data); }
            return a;
        }

        // A directory check only needs local names, even when WMI or WTS is unavailable.
        internal static List<string> LocalNames()
        {
            var names = new List<string>();
            uint resume = 0;
            int result;
            do
            {
                IntPtr data;
                int count, total;
                result = NetUserEnum(null, 0, 0, out data, -1, out count, out total, ref resume);
                try
                {
                    if (result != 234 || count == 0) Check(result);
                    for (int i = 0; i < count; ++i)
                        names.Add(Marshal.PtrToStringUni(Marshal.ReadIntPtr(data, i * IntPtr.Size)));
                }
                finally { if (data != IntPtr.Zero) NetApiBufferFree(data); }
            } while (result == 234);
            return names;
        }

        internal static List<Account> All()
        {
            var services = ServiceUsers();
            var admins = Admins();
            uint? maximum = MaximumAge();
            var users = new List<Account>();
            foreach (string name in LocalNames())
            {
                Account a = Read(name);
                a.Admin = admins.Contains(a.Sid);
                a.Service = services.Contains(a.Name) || services.Contains(a.Sid);
                if (a.Admin && a.Enabled) CheckExpiry(a, maximum);
                users.Add(a);
            }
            if (!admins.SetEquals(Admins()))
                throw new InvalidOperationException("Состав группы администраторов изменился. Обновите список.");
            return users.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        internal static void Delete(Account expected)
        {
            if (Profiles.LoadedHives().Contains(expected.Sid))
                throw new InvalidOperationException("Профиль снова занят. Учётка сохранена. Повторите после перезагрузки.");
            if (expected.BuiltIn || expected.Service || Admins().Contains(expected.Sid) != expected.Admin)
                throw new InvalidOperationException("Учётная запись защищена или права изменились. Обновите список.");
            Account actual = RequireUnchanged(expected);
            ErrorLog.Note("NetUserDel | SID=" + actual.Sid + " имя=" + actual.Name);
            Check(NetUserDel(null, expected.Name));
        }
    }

    internal static class Sessions
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct SessionInfo
        {
            public int Id;
            public IntPtr Station;
            public int State;
        }

        [DllImport("wtsapi32.dll", SetLastError = true)]
        private static extern bool WTSEnumerateSessionsW(IntPtr server, int reserved, int version,
            out IntPtr data, out int count);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        private static extern bool WTSQuerySessionInformationW(IntPtr server, int id, int kind,
            out IntPtr data, out int size);

        [DllImport("wtsapi32.dll")]
        private static extern void WTSFreeMemory(IntPtr data);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        private static extern bool WTSLogoffSession(IntPtr server, int id, bool wait);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WtsInfo
        {
            public int State, Id;
            public uint InBytes, OutBytes, InFrames, OutFrames, InCompressed, OutCompressed;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Station;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 17)] public string Domain;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 21)] public string User;
            public long Connect, Disconnect, LastInput, Logon, CurrentTime;
        }

        private static WtsInfo Details(int id)
        {
            IntPtr data;
            int size;
            if (!WTSQuerySessionInformationW(IntPtr.Zero, id, 24, out data, out size))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                if (size < Marshal.SizeOf(typeof(WtsInfo))) throw new InvalidOperationException("Неполные данные сеанса.");
                var result = (WtsInfo)Marshal.PtrToStructure(data, typeof(WtsInfo));
                if (result.Id != id) throw new InvalidOperationException("Изменился номер сеанса.");
                return result;
            }
            finally { WTSFreeMemory(data); }
        }

        internal static bool Ended(int id)
        {
            IntPtr data;
            int size;
            if (WTSQuerySessionInformationW(IntPtr.Zero, id, 8, out data, out size))
            {
                WTSFreeMemory(data);
                return false;
            }
            int error = Marshal.GetLastWin32Error();
            ErrorLog.Note("WTSQuerySessionInformation | сеанс=" + id + " код=" + error);
            // A disappearing station can return different query errors. An error
            // alone is never evidence of logoff. Enumerate without resolving owners.
            bool missing = !Stations().Any(s => s.Id == id);
            ErrorLog.Note("Проверка по WTSEnumerateSessions | сеанс=" + id + " отсутствует=" + missing);
            return missing;
        }

        private static string Query(int id, int kind)
        {
            IntPtr data;
            int size;
            if (!WTSQuerySessionInformationW(IntPtr.Zero, id, kind, out data, out size))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            try { return Marshal.PtrToStringUni(data) ?? ""; }
            finally { WTSFreeMemory(data); }
        }

        private static string Owner(int id, out long logon)
        {
            logon = 0;
            string name = Query(id, 5); // WTSUserName
            if (name.Length == 0) return null;
            string domain = Query(id, 7); // WTSDomainName
            if (domain.Length == 0)
                throw new InvalidOperationException("Не удалось определить владельца сеанса " + id);
            var info = Details(id);
            if (info.Logon <= 0 || !Paths.Same(info.User, name) || !Paths.Same(info.Domain, domain))
                throw new InvalidOperationException("Не удалось однозначно определить вход в сеанс " + id);
            logon = info.Logon;
            return new NTAccount(domain, name).Translate(typeof(SecurityIdentifier)).Value;
        }

        internal static int Current
        {
            get { using (var p = Process.GetCurrentProcess()) return p.SessionId; }
        }

        private static List<SessionInfo> Stations()
        {
            IntPtr data;
            int count;
            if (!WTSEnumerateSessionsW(IntPtr.Zero, 0, 1, out data, out count))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            var stations = new List<SessionInfo>();
            try
            {
                int stride = Marshal.SizeOf(typeof(SessionInfo));
                for (int i = 0; i < count; ++i)
                    stations.Add((SessionInfo)Marshal.PtrToStructure(IntPtr.Add(data, i * stride), typeof(SessionInfo)));
            }
            finally { WTSFreeMemory(data); }
            if (!stations.Any(s => s.Id == Current))
                throw new InvalidOperationException("Windows вернула неполный список сеансов.");
            return stations;
        }

        private static Dictionary<int, int> InteractiveStations()
        {
            return Stations().Where(s => s.Id > 0 && s.State != 6).ToDictionary(s => s.Id, s => s.State);
        }

        internal delegate string SessionOwner(int id, out long logon);

        private static bool SameStations(Dictionary<int, int> first, Dictionary<int, int> second)
        {
            return first.Count == second.Count && first.All(p => second.ContainsKey(p.Key) && second[p.Key] == p.Value);
        }

        // Windows can retire a station between enumeration and the owner query.
        // Retry only the read, once, and never publish a partially resolved set.
        internal static Dictionary<int, string> ReadStable(int current, Func<Dictionary<int, int>> enumerate,
            SessionOwner owner, Dictionary<int, long> logons, Dictionary<int, int> states)
        {
            var before = enumerate();
            for (int attempt = 0; ; ++attempt)
            {
                var owners = new Dictionary<int, string>();
                var times = new Dictionary<int, long>();
                int id = -1;
                try
                {
                    foreach (var station in before)
                    {
                        id = station.Key;
                        long logon;
                        string sid = owner(id, out logon);
                        if (String.IsNullOrEmpty(sid) && station.Value != 0 && station.Value != 4) continue;
                        if (String.IsNullOrEmpty(sid) || logon <= 0)
                            throw new InvalidOperationException("Не удалось подтвердить владельца и время входа в сеанс " + id);
                        owners.Add(id, sid);
                        times.Add(id, logon);
                    }
                    if (!owners.ContainsKey(current))
                        throw new InvalidOperationException("Не удалось определить, кто сейчас работает в Windows. Удаление недоступно.");
                }
                catch (Exception ex)
                {
                    ErrorLog.Note("Ошибка WTS | сеанс=" + id + " | " + ErrorLog.Describe(ex));
                    if (attempt != 0 || !(ex is Win32Exception || ex is InvalidOperationException || ex is IdentityNotMappedException))
                        throw;
                    var changed = enumerate();
                    if (SameStations(before, changed)) throw;
                    ErrorLog.Note("Список сеансов изменился. Повтор чтения WTS.");
                    before = changed;
                    continue;
                }
                var after = enumerate();
                if (!SameStations(before, after))
                {
                    if (attempt != 0) throw new InvalidOperationException("Состав сеансов меняется. Обновите список через F5.");
                    ErrorLog.Note("Список сеансов изменился. Повтор чтения WTS.");
                    before = after;
                    continue;
                }
                foreach (var entry in owners)
                {
                    int key = entry.Key;
                    ErrorLog.Note("WTS | сеанс=" + key + " состояние=" + after[key] + " SID=" + entry.Value + " вход=" + times[key]);
                    logons.Add(key, times[key]);
                    if (states != null) states.Add(key, after[key]);
                }
                return owners;
            }
        }

        internal static Dictionary<int, string> All(Dictionary<int, long> logons, Dictionary<int, int> states = null)
        {
            return ReadStable(Current, InteractiveStations, Owner, logons, states);
        }

        internal static void Logoff(int id, string sid, long expected)
        {
            long logon;
            if (id <= 0 || id == Current || expected <= 0 || sid != Owner(id, out logon) || logon != expected)
                throw new InvalidOperationException("Владелец сеанса изменился. Выход отменён.");
            ErrorLog.Note("WTSLogoffSession | сеанс=" + id + " SID=" + sid + " вход=" + logon);
            if (!WTSLogoffSession(IntPtr.Zero, id, false))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }
}

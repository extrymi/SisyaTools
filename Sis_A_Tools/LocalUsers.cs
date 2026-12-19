using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.DirectoryServices;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;

namespace SisyaTools
{
    internal partial class WindowsHost
    {
        internal virtual Account RequireIdentity(Account user) { return Accounts.RequireIdentity(user); }
        internal virtual HashSet<string> GroupsOf(Account user) { return Accounts.GroupsOf(user); }
        internal virtual string GroupSid(string name, string machine) { return Accounts.GroupSid(name, machine); }
        internal virtual bool CanExpire(Account user) { return Accounts.CanExpire(user); }
        internal virtual Account CreateDisabled(string name, SecureString password, bool permanent, bool noChange)
        {
            return Accounts.CreateDisabled(name, password, permanent, noChange);
        }
        internal virtual void ChangeGroup(Account user, string group, bool add) { Accounts.ChangeGroup(user, group, add); }
        internal virtual void SetName(Account user, string value, bool login) { Accounts.SetName(user, value, login); }
        internal virtual void SetFlag(Account user, uint flag, bool enabled)
        {
            if (flag == Account.NoChangeFlag || flag == Account.ExpiredFlag)
                Accounts.PasswordOption(user, flag == Account.ExpiredFlag, enabled);
            else Accounts.Flags(user, flag, enabled);
        }
    }

    internal sealed class LocalGroups
    {
        internal const string AdminSid = "S-1-5-32-544", UserSid = "S-1-5-32-545";
        internal readonly string Admins, Users;
        internal readonly HashSet<string> Names;

        internal LocalGroups(string admins, string users, IEnumerable<string> names)
        {
            Admins = admins;
            Users = users;
            Names = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
            if (!Names.Contains(Admins) || !Names.Contains(Users) || Paths.Same(Admins, Users))
                throw new InvalidOperationException("Не определены стандартные локальные группы.");
        }

        internal string Find(string name)
        {
            var match = Names.SingleOrDefault(g => Paths.Same(name, g));
            if (match == null) throw new InvalidOperationException("Нет такой локальной группы - " + name);
            return match;
        }

        internal static LocalGroups Read()
        {
            return new LocalGroups(Accounts.Alias(WellKnownSidType.BuiltinAdministratorsSid),
                Accounts.Alias(WellKnownSidType.BuiltinUsersSid), Accounts.GroupNames());
        }
    }

    internal static partial class Accounts
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NewAccount
        {
            public string Name;
            public IntPtr Password;
            public uint Age, Privilege;
            public IntPtr Home, Comment;
            public uint Flags;
            public IntPtr Script;
        }

        [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int NetLocalGroupEnum(string server, int level, out IntPtr data,
            int size, out int count, out int total, ref UIntPtr resume);
        [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int NetUserGetLocalGroups(string server, string account, int level,
            int flags, out IntPtr data, int size, out int count, out int total);
        [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int NetLocalGroupAddMembers(string server, string group, int level, ref IntPtr sid, int count);
        [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int NetLocalGroupDelMembers(string server, string group, int level, ref IntPtr sid, int count);
        [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int NetUserAdd(string server, int level, ref NewAccount account, out uint param);
        [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int NetUserSetInfo(string server, string name, int level, ref IntPtr value, out uint param);
        [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int NetUserSetInfo(string server, string name, int level, ref uint flags, out uint param);
        [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int NetUserModalsGet(string server, int level, out IntPtr data);

        internal static List<string> GroupNames()
        {
            var names = new List<string>();
            UIntPtr resume = UIntPtr.Zero;
            int result;
            do
            {
                IntPtr data;
                int count, total;
                result = NetLocalGroupEnum(null, 0, out data, -1, out count, out total, ref resume);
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

        internal static HashSet<string> GroupsOf(Account account)
        {
            IntPtr data;
            int count, total;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int result = NetUserGetLocalGroups(null, account.Name, 0, 0, out data, -1, out count, out total);
            try
            {
                Check(result);
                for (int i = 0; i < count; ++i)
                    names.Add(Marshal.PtrToStringUni(Marshal.ReadIntPtr(data, i * IntPtr.Size)));
                if (names.Count != count || count != total)
                    throw new InvalidOperationException("Windows вернула неполный список групп.");
            }
            finally { if (data != IntPtr.Zero) NetApiBufferFree(data); }
            RequireIdentity(account);
            return names;
        }

        internal static string GroupSid(string name, string machineSid)
        {
            // Resolve the two built-in aliases by their local, well-known SIDs.
            // Do not look up a machine-qualified name that belongs to BUILTIN.
            if (Paths.Same(name, Alias(WellKnownSidType.BuiltinUsersSid))) return LocalGroups.UserSid;
            if (Paths.Same(name, Alias(WellKnownSidType.BuiltinAdministratorsSid))) return LocalGroups.AdminSid;
            // Restrict lookup to aliases on this computer and BUILTIN.
            var builtin = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null)
                .Translate(typeof(NTAccount)).Value.Split('\\')[0];
            foreach (string domain in new[] { Environment.MachineName, builtin })
            {
                try
                {
                    var sid = (SecurityIdentifier)new NTAccount(domain, name).Translate(typeof(SecurityIdentifier));
                    if (sid.Value.StartsWith("S-1-5-32-", StringComparison.Ordinal) ||
                        sid.Value.StartsWith(machineSid + "-", StringComparison.Ordinal)) return sid.Value;
                }
                catch (IdentityNotMappedException) { }
            }
            throw new InvalidOperationException("Не подтверждён локальный SID группы " + name);
        }

        internal static Account RequireIdentity(Account expected)
        {
            var live = Read(expected.Name);
            if (live.Sid != expected.Sid || live.Name != expected.Name || !live.Visible)
                throw new InvalidOperationException("Учётка изменилась. Откройте карточку заново.");
            return live;
        }

        private static Account RequireUnchanged(Account expected)
        {
            var live = RequireIdentity(expected);
            if (live.Flags != expected.Flags || live.FullName != expected.FullName)
                throw new InvalidOperationException("Параметры учётки изменились. Обновите список.");
            return live;
        }

        internal static void ChangeGroup(Account user, string group, bool add)
        {
            var sid = new SecurityIdentifier(user.Sid);
            var bytes = new byte[sid.BinaryLength];
            sid.GetBinaryForm(bytes, 0);
            var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                RequireUnchanged(user);
                IntPtr ptr = pinned.AddrOfPinnedObject();
                Check(add ? NetLocalGroupAddMembers(null, group, 0, ref ptr, 1)
                          : NetLocalGroupDelMembers(null, group, 0, ref ptr, 1));
            }
            finally { pinned.Free(); }
        }

        private static void Result(int code, uint param)
        {
            ErrorLog.Note("NetUser | код=" + code + (code == 87 ? " поле=" + param : ""));
            if (code == 2245 || code == 1325)
                throw new Win32Exception(code, "Пароль отклонён политикой Windows. Проверьте длину, сложность и историю.");
            if (code == 2224) throw new Win32Exception(code, "Это имя пользователя уже занято.");
            if (code == 2246) throw new Win32Exception(code, "Слишком рано для смены пароля.");
            Check(code);
        }

        internal static Account CreateDisabled(string name, SecureString password, bool permanent, bool noChange)
        {
            // Request both options with the initial local write. The writer
            // checks what Windows actually applied before enabling the user.
            uint flags = 0x203;
            if (permanent) flags |= Account.PermanentFlag;
            if (noChange) flags |= Account.NoChangeFlag;
            var item = new NewAccount { Name = name, Privilege = 1, Flags = flags };
            IntPtr buffer = Marshal.SecureStringToGlobalAllocUnicode(password);
            try
            {
                item.Password = buffer;
                uint param;
                Result(NetUserAdd(null, 1, ref item, out param), param);
            }
            finally { Marshal.ZeroFreeGlobalAllocUnicode(buffer); }
            var account = Read(name);
            if (!account.Disabled || !account.Visible || account.BuiltIn || account.Name != name)
                throw new InvalidOperationException("Создание отключённой учётки не подтверждено.");
            return account;
        }

        internal static void Reset(Account user, SecureString password)
        {
            IntPtr buffer = Marshal.SecureStringToGlobalAllocUnicode(password);
            try
            {
                RequireUnchanged(user);
                uint param;
                Result(NetUserSetInfo(null, user.Name, 1003, ref buffer, out param), param);
            }
            finally { Marshal.ZeroFreeGlobalAllocUnicode(buffer); }
        }

        internal static void SetName(Account user, string value, bool login)
        {
            IntPtr ptr = Marshal.StringToHGlobalUni(value);
            try
            {
                RequireUnchanged(user);
                uint param;
                Result(NetUserSetInfo(null, user.Name, login ? 0 : 1011, ref ptr, out param), param);
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }

        internal static void Flags(Account user, uint mask, bool set)
        {
            var current = RequireUnchanged(user);
            uint value = set ? current.Flags | mask : current.Flags & ~mask;
            uint param;
            Result(NetUserSetInfo(null, user.Name, 1008, ref value, out param), param);
        }

        internal static int ChangePermissionFlags(uint expected, object value, bool deny)
        {
            if (value == null) throw new InvalidOperationException("Windows не вернула флаги учётной записи.");
            int flags = Convert.ToInt32(value);
            const uint writable = Account.DisabledFlag | Account.NoChangeFlag | Account.PermanentFlag;
            if ((unchecked((uint)flags) & writable) != (expected & writable))
                throw new InvalidOperationException("Параметры учётки изменились перед записью.");
            const int mask = (int)Account.NoChangeFlag;
            return deny ? flags | mask : flags & ~mask;
        }

        // WinNT exposes the local change-password permission and the next-logon setting.
        internal static void PasswordOption(Account user, bool nextLogon, bool enabled)
        {
            RequireUnchanged(user);
            using (var entry = new DirectoryEntry("WinNT://" + Environment.MachineName + "/" + user.Name + ",user"))
            {
                var sid = new SecurityIdentifier((byte[])entry.Properties["objectSid"].Value, 0);
                if (sid.Value != user.Sid) throw new InvalidOperationException("Изменился SID пользователя.");
                if (nextLogon) entry.Properties["PasswordExpired"].Value = enabled ? 1 : 0;
                else
                {
                    var flags = entry.Properties["UserFlags"];
                    flags.Value = ChangePermissionFlags(user.Flags, flags.Value, enabled);
                }
                // ADSI caches the whole UserFlags value. A SID-only check here
                // would let CommitChanges overwrite a concurrent disable.
                RequireUnchanged(user);
                entry.CommitChanges();
            }
        }

        internal static uint? MaximumAge()
        {
            IntPtr data;
            int code = NetUserModalsGet(null, 0, out data);
            try
            {
                if (code == 0) return unchecked((uint)Marshal.ReadInt32(data, 4));
                ErrorLog.Note("NetUserModalsGet | код=" + code);
                return null;
            }
            finally { if (data != IntPtr.Zero) NetApiBufferFree(data); }
        }

        internal static bool CanExpire(Account user)
        {
            IntPtr data;
            int status = NetUserGetInfo(null, user.Name, 2, out data);
            try
            {
                if (status != 0) return false;
                var info = (Info2)Marshal.PtrToStructure(data, typeof(Info2));
                return WithinAge(info.Age, MaximumAge(), false);
            }
            finally { if (data != IntPtr.Zero) NetApiBufferFree(data); }
        }

        internal static string HomeDirectory(string name)
        {
            IntPtr data;
            int status = NetUserGetInfo(null, name, 2, out data);
            try
            {
                Check(status);
                var info = (Info2)Marshal.PtrToStructure(data, typeof(Info2));
                return Marshal.PtrToStringUni(info.Home) ?? "";
            }
            finally { if (data != IntPtr.Zero) NetApiBufferFree(data); }
        }

        internal static string Dates(Account user)
        {
            IntPtr data;
            int code = NetUserGetInfo(null, user.Name, 2, out data);
            try
            {
                if (code != 0) return "Последний вход и срок пароля неизвестны";
                var info = (Info2)Marshal.PtrToStructure(data, typeof(Info2));
                var maximum = MaximumAge();
                string last = info.LastLogon == 0 ? "нет данных" : EpochLocal(info.LastLogon);
                string expiry = user.Expired ? "истёк" :
                    user.Permanent || maximum == UInt32.MaxValue ? "бессрочный" :
                    maximum.HasValue ? DateTime.Now.AddSeconds((long)maximum.Value - info.Age).ToString("g") : "неизвестен";
                return "Вход: " + last + "    Срок пароля: " + expiry;
            }
            finally { if (data != IntPtr.Zero) NetApiBufferFree(data); }
        }

        private static string EpochLocal(uint seconds)
        {
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(seconds).ToLocalTime().ToString("g");
        }
    }
}

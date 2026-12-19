using System;
using System.Collections.Generic;
using System.Linq;
using System.Security;

namespace SisyaTools
{
    internal static partial class Tests
    {
        // Every read returns new objects, as in Windows. No account, password,
        // membership or profile operation in these writer tests reaches the OS.
        internal sealed class EditorHost : WindowsHost
        {
            internal string Login = "Student", FullName = "Ученик", ExtraSid = Prefix + "2001";
            internal uint Flags = 0x201;
            internal bool Backup = true, RejectReset, NewSession;
            internal bool IgnoreOptions, PathOccupied;
            internal int Reads, Lookups;
            internal Action<string> After;
            internal readonly List<string> Calls = new List<string>();
            internal readonly HashSet<string> Groups = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Users" };

            private Account Current()
            {
                return new Account { Name = Login, FullName = FullName, Flags = Flags, Sid = Prefix + "1003",
                    LocalOnly = true, Admin = Groups.Contains("Admins"),
                    Enabled = (Flags & (Account.DisabledFlag | Account.LockedFlag | Account.ExpiredFlag)) == 0 };
            }

            internal override Snapshot Read()
            {
                ++Reads;
                var s = new Snapshot {
                    Operator = Prefix + "1001", RunAs = Prefix + "1002", Profiles = new List<Profile>(),
                    Sessions = new Dictionary<int, string>(), Users = new List<Account> {
                        new Account { Sid = Prefix + "500", Name = "BuiltIn", LocalOnly = true, Admin = true, Flags = 2 },
                        new Account { Sid = Prefix + "1002", Name = "Tech", LocalOnly = true, Admin = true, Enabled = Backup }
                    }
                };
                if (Login != null) s.Users.Add(Current());
                if (NewSession) { s.Sessions.Add(3, Current().Sid); s.Logons.Add(3, 42); }
                return s;
            }

            internal AccountDraft Open()
            {
                var s = Read();
                return OpenDraft(s, Login == null ? null : s.Users.Last());
            }

            internal override AccountDraft OpenDraft(Snapshot state, Account account)
            {
                return new AccountDraft(state, account, TestGroups, account == null ? new string[0] : Groups.ToArray());
            }

            internal override string AccountDates(Account account) { return "Дата неизвестна"; }
            internal override string ProfileRoot() { return @"C:\Users"; }
            internal override string CheckPath(string path, List<Profile> profiles, string sid)
            {
                return PathOccupied ? FolderId : "";
            }
            internal override string FormerOwner(string path, Snapshot state, bool marker)
            {
                throw new InvalidOperationException("unexpected occupant");
            }
            internal override string HomeDirectory(string name) { return ""; }
            internal override string GroupSid(string name, string machine)
            {
                ++Lookups;
                if (machine + "-" != Prefix) throw new Exception("unexpected machine SID");
                if (name == "Admins") return "S-1-5-32-544";
                if (name == "Users") return "S-1-5-32-545";
                if (name == "Extra") return ExtraSid;
                throw new Exception("unknown group");
            }

            internal override Account RequireIdentity(Account user)
            {
                var a = Current();
                if (a.Sid != user.Sid || a.Name != user.Name) throw new InvalidOperationException("changed user");
                return a;
            }

            internal override HashSet<string> GroupsOf(Account user)
            {
                RequireIdentity(user);
                return new HashSet<string>(Groups, StringComparer.OrdinalIgnoreCase);
            }

            private void Record(string action)
            {
                Calls.Add(action);
                if (After != null) After(action);
            }

            internal override Account CreateDisabled(string name, SecureString password, bool permanent, bool noChange)
            {
                if (Login != null || password == null) throw new Exception("unexpected creation");
                Login = name;
                FullName = "";
                Flags = 0x203;
                if (!IgnoreOptions && permanent) Flags |= Account.PermanentFlag;
                if (!IgnoreOptions && noChange) Flags |= Account.NoChangeFlag;
                Record("create");
                return Current();
            }

            internal override void ResetPassword(Account user, SecureString password)
            {
                RequireIdentity(user);
                Record("reset");
                if (RejectReset) throw new InvalidOperationException("policy");
                Flags &= ~Account.ExpiredFlag;
            }

            internal override void SetName(Account user, string value, bool login)
            {
                RequireIdentity(user);
                if (login) Login = value;
                else FullName = value;
                Record(login ? "rename" : "full");
            }

            internal override void ChangeGroup(Account user, string name, bool add)
            {
                RequireIdentity(user);
                if (!(add ? Groups.Add(name) : Groups.Remove(name)) || Groups.Count == 0)
                    throw new Exception("invalid group transition");
                Record((add ? "+" : "-") + name);
            }

            internal override bool CanExpire(Account user) { return false; }

            internal override void SetFlag(Account user, uint flag, bool enabled)
            {
                RequireIdentity(user);
                Flags = enabled ? Flags | flag : Flags & ~flag;
                Record(flag == Account.DisabledFlag ? (enabled ? "disable" : "enable") : "flag");
            }
        }

        private static void FastCreateChecks()
        {
            foreach (bool ignore in new[] { false, true })
            {
                var f = new EditorHost { Login = null, IgnoreOptions = ignore };
                using (var d = f.Open())
                {
                    d.Name = "Ученик";
                    d.SetPassword(new SecureString());
                    int before = f.Reads;
                    Plan previous;
                    var writer = AccountWriter.Prepare(f, d, out previous);
                    Check(previous == null && f.Reads == before && f.Lookups == 0 && f.Calls.Count == 0,
                        "free login preview needs no snapshot, alias lookup or write");
                    writer.Save();
                    Check(writer.CreationAttempted && f.Calls.Count(c => c == "create") == 1 &&
                        f.Calls.Count(c => c == "flag") == (ignore ? 2 : 0) && f.Calls.Last() == "enable" &&
                        writer.Verified != null && f.Reads - before == (ignore ? 5 : 3),
                        "create once, apply only missing flags, verify before returning, ignored=" + ignore);
                }
            }
            foreach (bool folder in new[] { false, true })
            {
                var f = new EditorHost { Login = null };
                using (var d = f.Open())
                {
                    d.Name = "Ученик";
                    d.SetPassword(new SecureString());
                    Plan previous;
                    var writer = AccountWriter.Prepare(f, d, out previous);
                    if (folder) f.PathOccupied = true;
                    else f.Login = d.Name;
                    Reject<InvalidOperationException>(writer.Save, "occupied after F10, folder=" + folder);
                    Check(!writer.CreationAttempted && writer.Verified == null && f.Calls.Count == 0,
                        "new occupant prevents all writes, folder=" + folder);
                }
            }
        }

        private static void AccountChecks()
        {
            FastCreateChecks();
            Check(Accounts.ChangePermissionFlags(0x10203, 0x10203, true) == 0x10243 &&
                Accounts.ChangePermissionFlags(0x10243, 0x10243, false) == 0x10203,
                "change-password permission preserves disabled, permanent and unrelated flags");
            Reject<InvalidOperationException>(() => Accounts.ChangePermissionFlags(0x201, null, true),
                "missing ADSI flags cannot become zero");
            Reject<InvalidOperationException>(() => Accounts.ChangePermissionFlags(0x203, 0x201, true),
                "stale ADSI flags cannot re-enable an account");

            var backup = new Account { Sid = Prefix + "500", Admin = true, Enabled = true, LocalOnly = true };
            Check(backup.AvailableAdmin, "enabled built-in administrator can provide recovery");
            foreach (string rid in new[] { "501", "503", "504" })
            {
                backup.Sid = Prefix + rid;
                Check(!backup.AvailableAdmin, "protected system identity is not a recovery admin " + rid);
            }
            backup.Sid = Prefix + "1005";
            backup.Flags = Account.SmartCardFlag;
            Check(!backup.AvailableAdmin, "smart-card-only administrator cannot guarantee local password logon");

            foreach (bool automatic in new[] { false, true })
            {
                var fresh = new EditorHost { Login = null };
                if (!automatic) fresh.Groups.Clear();
                using (var d = fresh.Open())
                {
                    d.Name = "Ученик";
                    d.SetPassword(new SecureString());
                    new AccountWriter(fresh, d).Save();
                    Check(fresh.Calls.First() == "create" && fresh.Calls.Last() == "enable" &&
                        fresh.Calls.Contains("+Users") != automatic && fresh.Groups.SetEquals(new[] { "Users" }) &&
                        fresh.Flags == (0x201 | Account.NoChangeFlag | Account.PermanentFlag),
                        "default creation, enable last, Windows assigned Users=" + automatic);
                }
            }

            var h = new EditorHost { Flags = 0x203 | Account.NoChangeFlag | Account.PermanentFlag | Account.LockedFlag };
            using (var d = h.Open())
            {
                d.Name = "Выпускник";
                d.FullName = "";
                d.Disabled = d.Permanent = d.NoChange = false;
                d.Unlock = d.MustChange = true;
                d.Groups.Remove("Users");
                d.Groups.UnionWith(new[] { "Admins", "Extra" });
                var value = new SecureString();
                value.AppendChar('я');
                d.SetPassword(value);
                var writer = new AccountWriter(h, d);
                writer.Save();
                Check(writer.Sid == d.Original.Sid && h.Login == d.Name && h.FullName == "" &&
                    h.Flags == (0x201 | Account.ExpiredFlag) && h.Groups.SetEquals(d.Groups) &&
                    h.Calls.IndexOf("reset") < h.Calls.IndexOf("+Admins") &&
                    h.Calls.IndexOf("+Admins") < h.Calls.IndexOf("-Users") &&
                    h.Calls.IndexOf("+Extra") < h.Calls.IndexOf("-Users") && h.Calls.Last() == "enable",
                    "rename, clear full name, reset, change flags, add before removing, unlock and enable");
                Reject<InvalidOperationException>(writer.Save, "cannot replay a completed save");
            }
            h.Calls.Clear();
            using (var d = h.Open())
            {
                d.Disabled = d.Permanent = d.NoChange = true;
                d.MustChange = false;
                d.SetPassword(new SecureString());
                d.SetPassword(null);
                Check(!d.MustChange, "cancel reset preserves an explicit next-logon edit");
                d.Groups.Remove("Admins");
                d.Groups.Add("Users");
                new AccountWriter(h, d).Save();
                Check(h.Calls.First() == "disable" && h.Groups.SetEquals(new[] { "Users", "Extra" }) &&
                    h.Flags == (0x203 | Account.PermanentFlag | Account.NoChangeFlag), "disable and demote, retain extra group");
            }
            using (var d = h.Open())
            {
                d.Disabled = false;
                new AccountWriter(h, d).Save();
                Check(h.Calls.Last() == "enable" && (h.Flags & Account.DisabledFlag) == 0, "re-enable after reopening");
            }
            AccountSaveFailures();
        }

        private static void AccountSaveFailures()
        {
            var h = new EditorHost { Login = null };
            h.Groups.Add("Admins");
            using (var d = h.Open())
            {
                d.Name = "Student";
                d.SetPassword(new SecureString());
                Reject<InvalidOperationException>(() => new AccountWriter(h, d).Save(), "unexpected initial admin membership");
                Check(h.Calls.SequenceEqual(new[] { "create" }) && (h.Flags & Account.DisabledFlag) != 0,
                    "unexpected membership leaves new account disabled");
            }
            h = new EditorHost { RejectReset = true, Flags = 0x203 };
            using (var d = h.Open())
            {
                d.Disabled = false;
                d.Groups.Add("Admins");
                d.SetPassword(new SecureString());
                var writer = new AccountWriter(h, d);
                Reject<InvalidOperationException>(writer.Save, "policy rejected reset");
                Reject<InvalidOperationException>(writer.Save, "cannot replay failed reset");
                Check(h.Calls.SequenceEqual(new[] { "reset" }), "no grant, enable or replay after failed reset");
            }
            h = new EditorHost();
            using (var d = h.Open())
            {
                d.Groups.Add("Admins");
                d.SetPassword(new SecureString());
                h.After = action => { if (action == "reset") h.Flags |= Account.DisabledFlag; };
                var writer = new AccountWriter(h, d);
                Reject<InvalidOperationException>(writer.Save, "account disabled during password reset");
                Check(writer.Completed.Count == 1 && h.Calls.SequenceEqual(new[] { "reset" }) &&
                    (h.Flags & Account.DisabledFlag) != 0, "report completed reset without overriding external disable");
            }
            h = new EditorHost();
            h.Groups.Add("Extra");
            using (var d = h.Open())
            {
                d.FullName = "Changed";
                var writer = new AccountWriter(h, d);
                h.ExtraSid = Prefix + "2002";
                Reject<InvalidOperationException>(writer.Save, "retained group recreated after confirmation");
                Check(h.Calls.Count == 0, "group SID changed, no write");
            }
            h = new EditorHost { Flags = 0x203 };
            using (var d = h.Open())
            {
                d.Groups.Add("Extra");
                d.Disabled = false;
                h.After = action => { if (action == "+Extra") h.ExtraSid = Prefix + "2002"; };
                Reject<InvalidOperationException>(() => new AccountWriter(h, d).Save(), "group replaced during add");
                Check(h.Calls.SequenceEqual(new[] { "+Extra" }), "no enable after unverified membership");
            }
            h = new EditorHost();
            h.Groups.Add("Admins");
            using (var d = h.Open())
            {
                d.FullName = "Changed";
                d.Groups.Remove("Admins");
                d.SetPassword(new SecureString());
                h.After = action => { if (action == "full") h.Backup = false; };
                Reject<InvalidOperationException>(() => new AccountWriter(h, d).Save(), "backup lost before reset and demotion");
                Check(h.Calls.SequenceEqual(new[] { "full" }), "no reset or demotion when backup disappears");
            }
            h = new EditorHost { Backup = false, Flags = 0x201 | Account.PermanentFlag };
            h.Groups.Add("Admins");
            using (var d = h.Open())
            {
                d.Permanent = false;
                Reject<InvalidOperationException>(() => new AccountWriter(h, d).Save(), "last admin credential would expire");
                Check(h.Calls.Count == 0, "permanent password retained");
            }
            h = new EditorHost();
            using (var d = h.Open())
            {
                d.Name = "Renamed";
                d.FullName = "Changed";
                h.After = action => { if (action == "rename") h.NewSession = true; };
                Reject<InvalidOperationException>(() => new AccountWriter(h, d).Save(), "new session during multi-field edit");
                Check(h.Calls.SequenceEqual(new[] { "rename" }), "no subsequent write after session change");
            }
        }
    }
}

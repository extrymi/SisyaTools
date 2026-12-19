using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace SisyaTools
{
    internal static partial class Tests
    {
        private const string Prefix = "S-1-5-21-1-2-3-";
        private const string FolderId = "D-00000001-0000000000000001-0000000000000002";
        private const string PathA = @"C:\Users\СтароеИмя";
        private static int passed;

        private static void Check(bool success, string title)
        {
            if (!success) throw new Exception("FAIL: " + title);
            Console.WriteLine("OK " + title);
            ++passed;
        }

        private static void Reject<T>(Action operation, string title) where T : Exception
        {
            try { operation(); }
            catch (T) { Check(true, title); return; }
            throw new Exception("Expected rejection: " + title);
        }

        internal sealed class Fake : WindowsHost
        {
            internal readonly Account Owner = new Account { Name = "Operator", Sid = Prefix + "1001", LocalOnly = true };
            internal readonly Account Admin = new Account { Name = "Tech", Sid = Prefix + "1002", Admin = true, Enabled = true, LocalOnly = true };
            internal readonly Account Student = new Account { Name = "NewName", Sid = Prefix + "1003", LocalOnly = true };
            internal readonly Account Second = new Account { Name = "Student2", Sid = Prefix + "1004", LocalOnly = true };
            internal readonly Snapshot State;
            internal readonly Profile P;
            internal readonly List<string> Calls = new List<string>();
            internal string Stamp = FolderId;
            internal bool AccountStays, ProfileStays, RefuseExit, ProfileError;
            internal readonly HashSet<string> Marked;
            internal readonly Cleanup Engine;
            internal Fake()
            {
                P = new Profile { Sid = Student.Sid, Path = PathA };
                State = new Snapshot {
                    Operator = Owner.Sid, RunAs = Admin.Sid,
                    Users = new List<Account> { Owner, Student, Admin },
                    Sessions = new Dictionary<int, string> { { 1, Owner.Sid } },
                    Profiles = new List<Profile> { P }
                };
                for (int id = 1; id <= 16; ++id) State.Logons[id] = 100L + id;
                Marked = new HashSet<string> { Student.Sid };
                Engine = new Cleanup(this, 0);
            }
            internal Action BeforeRead;
            internal override Snapshot Read()
            {
                if (BeforeRead != null) BeforeRead();
                if (ExitPending && Calls.Contains("exit"))
                    throw new Exception("WTS queried for a user name during asynchronous logoff");
                return State;
            }
            internal override List<Profile> GetProfiles() { return State.Profiles; }
            internal override string Identify(string path) { return Stamp; }
            internal override string CheckPath(string path, List<Profile> profiles, string sid)
            {
                Paths.Protect(path, new string[0], @"C:\Users", @"D:\tool.exe", profiles, sid);
                return Stamp;
            }
            internal string Disk = "volume-a";
            internal string PriorOwner = "";
            internal string Home = "";
            internal override IEnumerable<string> LocalNames() { return State.Users.Select(a => a.Name); }
            internal override string HomeDirectory(string name) { return name == Owner.Name ? Home : ""; }
            internal override string ProfileRoot() { return @"C:\Users"; }
            internal override string FormerOwner(string path, Snapshot state, bool requireMarker) { return PriorOwner; }
            internal override string ProfileOwner(string path, bool requireMarker) { return PriorOwner; }
            internal Target Record;
            internal bool ExitPending, SaveDenied;
            internal readonly Queue<int> DeleteErrors = new Queue<int>();
            internal override string Volume(string path) { return Disk; }
            internal readonly HashSet<int> StillEnding = new HashSet<int>();
            internal override bool Ended(int id)
            {
                return !StillEnding.Remove(id) && !ExitPending && !State.Sessions.ContainsKey(id);
            }
            internal Action DuringInventory;
            internal override string Inventory(Target t)
            {
                if (DuringInventory != null) DuringInventory();
                return "test-inventory";
            }
            internal override void Logoff(int id, string sid, long logon)
            {
                if (id == 1 || sid != Student.Sid || State.Logons[id] != logon) throw new Exception("wrong session!");
                Calls.Add("exit");
                if (!RefuseExit) { State.Sessions.Remove(id); P.Loaded = false; }
            }
            internal override void DeleteAccount(Account user)
            {
                if (user != Student && user != Second) throw new Exception("wrong user!");
                Calls.Add("account");
                if (DeleteErrors.Count != 0) throw new Win32Exception(DeleteErrors.Dequeue());
                if (!AccountStays) State.Users.Remove(user);
            }
            internal readonly List<string> Removed = new List<string>();
            internal Action DuringArchive;
            internal bool PrimaryOnly;
            internal override void PromoteBackup(Target item, Action recheck)
            {
                recheck();
                var row = State.Profiles.Single(p => p.Sid == item.Sid);
                if (row.Keys != ProfileKeys.Backup || row.Path != item.Path ||
                    State.Users.Any(a => a.Sid == item.Sid)) throw new Exception("wrong backup!");
                Calls.Add("archive");
                if (DuringArchive != null) DuringArchive();
                recheck();
                Calls.Add("promote");
                row.Keys = ProfileKeys.Primary;
            }
            internal override void DeleteProfile(Target t)
            {
                Calls.Add("profile");
                Removed.Add(t.Sid);
                var row = State.Profiles.FirstOrDefault(p => p.Sid == t.Sid);
                if (PrimaryOnly && row != null && row.HasBackup)
                    row.Keys = ProfileKeys.Backup;
                else if (!ProfileStays) State.Profiles.RemoveAll(p => p.Sid == t.Sid);
                if (ProfileError) throw new Win32Exception(32);
            }
            internal bool BlockTree;
            internal override void DeleteTree(Target t)
            {
                Calls.Add("tree");
                if (BlockTree) throw new Win32Exception(5);
                Stamp = "";
            }
            internal override void Save(Target t)
            {
                Calls.Add("save");
                if (SaveDenied) throw new Win32Exception(5);
                Record = Pending.Decode(Pending.KeyFor(t), Pending.Encode(t));
            }
            internal override void Forget(Target t) { Calls.Add("forget"); }
            internal Plan Pick() { return Engine.Select(Student, State, Marked); }
            internal void Run(Plan p) { Engine.RemoveUser(p, Marked, x => { }); }
        }

        private static void Scenarios()
        {
            var f = new Fake();
            Check(Menu.Selected(f.State.Users, new HashSet<string>()).Count == 0, "empty selection");
            Check(Menu.Selected(f.State.Users, f.Marked).Single() == f.Student, "cursor is not selection");
            Check(f.State.Blocked(f.Owner, f.Marked) != null, "session owner differs from process");
            Check(f.State.Blocked(f.Admin, f.Marked) != null, "last admin protected");
            f.Student.Admin = f.Student.Enabled = true;
            Check(f.State.Blocked(f.Admin, new HashSet<string>()).Contains("F2"), "offer UAC switch");
            Check(f.State.Blocked(f.Student, f.Marked) == null, "other admin selectable");
            f.Marked.Add(f.Admin.Sid);
            Check(f.State.Blocked(f.Student, f.Marked) != null, "batch cannot remove every admin");
            f.Marked.Remove(f.Admin.Sid);
            f.Admin.Enabled = false;
            Check(f.State.Blocked(f.Student, f.Marked) != null, "disabled admin is not sufficient");
            f.Student.LocalOnly = false;
            Check(f.State.Blocked(f.Student, f.Marked) != null, "internet identity protected");
            f = new Fake();
            f.State.Operator = null;
            Reject<InvalidOperationException>(() => f.Pick(), "unknown operator");
            f = new Fake();
            f.P.Conflict = true;
            Reject<InvalidOperationException>(() => f.Pick(), "conflicting profile");
            f = new Fake();
            f.State.Sessions[8] = f.State.Sessions[7] = f.Student.Sid;
            f.P.Loaded = true;
            Plan plan = f.Pick();
            Check(plan.Target.Path == PathA && plan.Target.Name == "NewName", "renamed account uses original profile");
            f.Home = PathA + @"\docs";
            Reject<InvalidOperationException>(() => f.Run(plan), "another user's home appeared after preview");
            f.Home = @"\\?\" + PathA;
            Reject<InvalidOperationException>(() => f.Pick(), "extended local home path is protected");
            Check(f.Calls.Count == 0, "shared home blocks account deletion before any logoff");
            f.Home = "";
            f.Run(plan);
            Check(String.Join(",", f.Calls) == "save,exit,exit,account,profile,tree,forget", "logoff then verify and remove residuals");
            Check(f.State.Sessions.Single().Key == 1, "operator session remains");
            f = new Fake();
            f.State.Sessions[2] = f.State.Sessions[3] = f.Student.Sid;
            f.StillEnding.UnionWith(new[] { 2, 3 });
            // Each station disappears on the second poll. One poll interval
            // already exceeds the timeout, which must restart for station 3.
            new Cleanup(f, 300).RemoveUser(f.Pick(), f.Marked, s => { });
            Check(f.Calls.Count(c => c == "exit") == 2 && f.Calls.IndexOf("account") > f.Calls.LastIndexOf("exit"),
                "slow first logoff does not consume second session timeout");
            f = new Fake();
            f.State.Profiles.Clear();
            f.Run(f.Pick());
            Check(String.Join(",", f.Calls) == "save,account,forget", "never signed in, no guessed path");
            f = new Fake();
            plan = f.Pick();
            f.State.Sessions[3] = f.Student.Sid;
            Reject<InvalidOperationException>(() => f.Run(plan), "unconfirmed new session");
            Check(f.Calls.Count == 0, "no effects after session change");
            f = new Fake();
            plan = f.Pick();
            f.Student.Sid = Prefix + "3000";
            Reject<InvalidOperationException>(() => f.Run(plan), "same name new SID");
            f = new Fake();
            f.P.Loaded = true;
            Reject<InvalidOperationException>(() => f.Run(f.Pick()), "busy after logoff");
            Check(f.Calls.All(call => call == "save") && f.Record != null, "busy profile preserves account");
            f.P.Loaded = false;
            f.Run(f.Engine.PreviewUser(f.Record));
            Check(f.Calls.Last() == "forget", "retry after reboot");
            f = new Fake();
            f.State.Sessions[4] = f.Student.Sid;
            f.RefuseExit = true;
            Reject<InvalidOperationException>(() => f.Run(f.Pick()), "logoff failed");
            Check(!f.Calls.Contains("account"), "no account deletion after failed logoff");
            f = new Fake();
            f.AccountStays = true;
            Reject<InvalidOperationException>(() => f.Run(f.Pick()), "account deletion not confirmed");
            Check(!f.Calls.Contains("profile"), "keep data on account failure");
            f = new Fake();
            f.ProfileStays = true;
            f.State.Users.Add(new Account { Name = "BuiltIn", Sid = Prefix + "500", LocalOnly = true });
            plan = f.Pick();
            Reject<InvalidOperationException>(() => f.Run(plan), "profile still registered");
            Check(!f.Calls.Contains("tree"), "no raw deletion while profile registered");
            f.ProfileStays = false;
            f.Home = PathA;
            Reject<InvalidOperationException>(() => f.Engine.PreviewUser(f.Record), "regular retry protects reassigned home");
            f.Home = "";
            f.Run(f.Engine.PreviewUser(f.Record));
            Check(f.Calls.Count(x => x == "account") == 1, "resume only unfinished work");
            f = new Fake();
            f.ProfileError = true;
            f.Run(f.Pick());
            Check(f.Calls.Contains("tree") && f.Calls.Last() == "forget", "partial Windows cleanup verified before residuals");
            f = new Fake();
            f.ProfileError = f.ProfileStays = true;
            Reject<Win32Exception>(() => f.Run(f.Pick()), "profile removal failed and registration remains");
            Check(!f.Calls.Contains("tree"), "no raw deletion after failed profile removal");
            f = new Fake();
            plan = f.Pick();
            f.Stamp += "0";
            Reject<IOException>(() => f.Run(plan), "changed profile folder");
            Check(f.Calls.Count == 0, "replacement preserved");
            f = new Fake();
            Target file = f.Engine.SelectFile(@"D:\dir");
            f.Stamp = "other";
            Reject<IOException>(() => f.Engine.RemoveFile(file), "changed file job");
            string value = Pending.Encode(file), key = Pending.KeyFor(file);
            Check(Pending.Decode(key, value).Path == file.Path, "file record");
            Reject<InvalidDataException>(() => Pending.Decode(key, value + "changed"), "damaged record");
            f = new Fake();
            var userJob = f.Pick().Target;
            value = Pending.Encode(userJob);
            Check(Pending.Decode(Pending.KeyFor(userJob), value).Sid == f.Student.Sid, "user record");
        }

        private static void PathChecks()
        {
            foreach (string p in new[] { "", @"C:\", @"..\abc", @"C:\foo\..", @"C:\folder\*", @"\\server\share",
                @"\\?\C:\test", @"C:\dir:N", @"C:\NUL.txt", @"C:\x. ", @"C:\foo\.\abc", @"C:\a\\b", "C:\\a\u202eb" })
                Reject<InvalidOperationException>(() => Paths.Parse(p), "bad path");
            Check(Paths.Parse("\"c:\\Файлы & %x%\\\"") == @"C:\Файлы & %x%", "literal path");
            var list = new List<Profile> { new Profile { Sid = "1", Path = PathA } };
            Action<string> protect = p => Paths.Protect(p, new[] { @"C:\Windows" }, @"C:\Users", @"D:\tool\app.exe", list, null);
            foreach (string p in new[] { @"C:\windows\System32", @"C:\Users", @"D:\tool", PathA })
                Reject<InvalidOperationException>(() => protect(p), "protected path");
            protect(@"C:\WindowsTemp");
            Check(!Paths.Overlap(@"C:\User", @"C:\Users"), "path boundary");
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool CreateSymbolicLinkW(string link, string target, int flags);

        private static void NativeChecks()
        {
            // No account mutations, no registry writes, only our own new temp directory.
            string root = Path.Combine(Path.GetTempPath(), "SisyaTools-" + Guid.NewGuid().ToString("N"));
            if (Directory.Exists(root) || File.Exists(root)) throw new IOException("unexpected test directory");
            Directory.CreateDirectory(root);
            HostsFileChecks(root);
            string child = Path.Combine(root, "тест & %var%");
            Directory.CreateDirectory(child);
            string file = Path.Combine(child, "file.txt");
            File.WriteAllText(file, "test");
            string stamp = FileTree.Identify(file);
            Reject<IOException>(() => FileTree.Remove(file, "wrong-id"), "file identity mismatch");
            using (var locked = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
                Reject<Win32Exception>(() => FileTree.Remove(file, stamp), "locked file");
            Check(File.Exists(file), "locked file is still there");
            File.SetAttributes(file, FileAttributes.ReadOnly);
            FileTree.Remove(file, stamp);
            Check(!File.Exists(file), "readonly file");
            string outside = Path.Combine(root, "outside.txt");
            File.WriteAllText(outside, "safe");
            string link = Path.Combine(child, "link");
            if (CreateSymbolicLinkW(link, outside, 0))
            {
                Check((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0, "test link created");
                Reject<IOException>(() => FileTree.Remove(child, FileTree.Identify(child)), "link rejected");
                Check(File.ReadAllText(outside) == "safe", "link destination untouched");
                File.Delete(link);
            }
            else
            {
                int code = Marshal.GetLastWin32Error();
                if (code != 1314) throw new Win32Exception(code);
                Console.WriteLine("SKIP symbolic link needs privilege");
            }
            string deep = child;
            for (int i = 0; i < 12; ++i)
            {
                deep += @"\1234567890123456789012345";
                if (!CreateDirectoryW(@"\\?\" + deep, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            FileTree.Remove(root, FileTree.Identify(root));
            Check(!Directory.Exists(root), "long tree removed");
            Check(Accounts.All().Any(a => a.BuiltIn), "local accounts enumeration (read only)");
            var groups = LocalGroups.Read();
            var machine = Accounts.All().Single(a => a.BuiltinAdmin);
            string prefix = machine.Sid.Substring(0, machine.Sid.LastIndexOf('-'));
            Check(Accounts.GroupSid(groups.Admins, prefix) == "S-1-5-32-544" &&
                Accounts.GroupSid(groups.Users, prefix) == "S-1-5-32-545", "localized group SID lookup");
            Check(Accounts.GroupsOf(machine).Contains(groups.Admins), "local groups by account name");
            Check(Accounts.Dates(machine).Length > 0, "last logon and password policy read");
            Check(Profiles.Root().Length > 3, "local profiles root (read only)");
            Check(Profiles.Read().Any(p => p.Special), "WMI and profile registry (read only)");
            var cards = new NetworkReader().Adapters();
            Check(cards.All(a => a != null), "MSFT_NetAdapter query on Windows (read only)");
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern bool CreateDirectoryW(string path, IntPtr attributes);

        public static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--private-lan") return ProxyChannelChild(args[1]);
            if (args.Length == 2 && args[0] == "--private-console") return ConsoleProbe.Child(args[1]);
            if (args.Length != 0) return 1;
            Console.WriteLine("Pointer bits: " + (IntPtr.Size * 8));
            Scenarios();
            PathChecks();
            NativeChecks();
            ProxyChannelChecks(false);
            ProxyChannelChecks(true);
            Console.WriteLine("PASS " + passed);
            ReviewChecks();
            RegressionChecks();
            WorkgroupChecks();
            UserListChecks();
            EditorChecks();
            NetworkChecks();
            Console.WriteLine("PASS checks before console probes " + passed);
            ConsoleProbe.Run();
            return 0;
        }
    }
}

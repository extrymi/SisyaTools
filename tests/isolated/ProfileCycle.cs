// Separate executable, not linked to the app or invoked by build.cmd.
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace SisyaTools
{
    internal static class ProfileCycle
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NewUser
        {
            public string Name, Password;
            public uint Age, Privilege;
            public string Home, Comment;
            public uint Flags;
            public string Script;
        }

        [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int NetUserAdd(string server, int level, ref NewUser user, out uint parameter);

        [DllImport("userenv.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int CreateProfile(string sid, string name, [Out] StringBuilder path, uint length);

        private static void Require(bool ok, string step)
        {
            if (!ok) throw new InvalidOperationException("FAIL " + step);
            Console.WriteLine("OK " + step);
        }

        private sealed class RejectedReset : Exception { }

        // A hosted job can run in a noninteractive service session. The operator
        // is the runner process for this test only. Logoff is never permitted.
        private sealed class Runner : WindowsHost
        {
            internal string TestSid, TestPath;
            internal bool RejectReset, EditDuringReset;
            internal int Snapshots, Lookups;
            internal long SnapshotMs, AliasMs, MembershipMs, PolicyMs;

            internal override string GroupSid(string name, string machine)
            {
                var clock = Stopwatch.StartNew();
                ++Lookups;
                try { return base.GroupSid(name, machine); }
                finally { AliasMs += clock.ElapsedMilliseconds; }
            }

            internal override HashSet<string> GroupsOf(Account account)
            {
                var clock = Stopwatch.StartNew();
                try { return base.GroupsOf(account); }
                finally { MembershipMs += clock.ElapsedMilliseconds; }
            }

            internal override void SetFlag(Account user, uint flag, bool enabled)
            {
                var clock = Stopwatch.StartNew();
                try { base.SetFlag(user, flag, enabled); }
                finally { PolicyMs += clock.ElapsedMilliseconds; }
            }

            internal void ResetMetrics()
            {
                Snapshots = Lookups = 0;
                SnapshotMs = AliasMs = MembershipMs = PolicyMs = 0;
            }

            internal void Report(string stage, Stopwatch clock)
            {
                Console.WriteLine("PERF {0} ms={1} snapshots={2} snapshot_ms={3} aliases={4} alias_ms={5} groups_ms={6} policy_ms={7}",
                    stage, clock.ElapsedMilliseconds, Snapshots, SnapshotMs, Lookups, AliasMs, MembershipMs, PolicyMs);
            }

            internal override void ResetPassword(Account account, SecureString password)
            {
                Require(account.Sid == TestSid && account.Disabled && !account.Admin, "reset confined to disabled fixture");
                if (RejectReset) throw new RejectedReset();
                if (EditDuringReset)
                {
                    // Simulate another operator changing the disabled fixture
                    // between a successful API return and the writer's readback.
                    Accounts.SetName(account, "External edit", false);
                    return;
                }
                base.ResetPassword(account, password);
            }

            internal override Snapshot Read()
            {
                var clock = Stopwatch.StartNew();
                ++Snapshots;
                string runner;
                using (var identity = WindowsIdentity.GetCurrent()) runner = identity.User.Value;
                var snapshot = new Snapshot {
                    Operator = runner, RunAs = runner, Sessions = new Dictionary<int, string>(),
                    Users = Accounts.All(), Profiles = Profiles.Read(), Hives = Profiles.LoadedHives()
                };
                SnapshotMs += clock.ElapsedMilliseconds;
                return snapshot;
            }

            internal override void Logoff(int id, string sid, long logon) { throw new Exception("No logoff allowed"); }

            internal override void DeleteAccount(Account user)
            {
                Require(user.Sid == TestSid && !user.Enabled && !user.Admin, "only new disabled test account targeted");
                base.DeleteAccount(user);
            }

            internal override void DeleteProfile(Target t)
            {
                Require(t.Sid == TestSid && Paths.Same(t.Path, TestPath), "only new test profile targeted");
                base.DeleteProfile(t);
            }

            internal override void DeleteTree(Target t)
            {
                Require(t.Sid == TestSid && Paths.Same(t.Path, TestPath), "only test folder targeted");
                base.DeleteTree(t);
            }
        }

        private static void OnHostedWindows()
        {
            Require(Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
                Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted" &&
                Environment.GetEnvironmentVariable("RUNNER_OS") == "Windows" &&
                Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") == "extrymi/SisyaTools" &&
                Environment.GetEnvironmentVariable("GITHUB_REF") == "refs/heads/main" &&
                Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME") == "push",
                "isolated hosted Windows runner");
        }

        private static SecureString RandomPassword()
        {
            var value = new SecureString();
            foreach (char c in Guid.NewGuid().ToString("N") + "b!9Z") value.AppendChar(c);
            return value;
        }

        private static void ConcurrentEdit(Runner host)
        {
            var state = host.Read();
            var account = state.Users.Single(a => a.Sid == host.TestSid);
            Require(account.Disabled && !account.Admin && account.NoChange, "disabled fixture ready for competing edit");
            using (var draft = AccountDraft.Open(state, account))
            {
                draft.SetPassword(RandomPassword());
                draft.NoChange = false;
                host.EditDuringReset = true;
                bool stopped = false;
                try { new AccountWriter(host, draft).Save(); }
                catch (InvalidOperationException) { stopped = true; }
                finally { host.EditDuringReset = false; }
                var after = host.Read().Users.Single(a => a.Sid == account.Sid);
                Require(stopped && after.FullName == "External edit" && after.Flags == account.Flags,
                    "competing edit stops save before the subsequent policy change");
            }
        }

        private static string CreateFromCard(Runner host, string name)
        {
            using (var draft = AccountDraft.Open(host.Read(), null))
            {
                draft.Name = name;
                draft.FullName = "Проверка";
                draft.Disabled = true;
                draft.SetPassword(RandomPassword());
                host.ResetMetrics();
                var clock = Stopwatch.StartNew();
                Plan previous;
                var writer = AccountWriter.Prepare(host, draft, out previous);
                if (previous != null) throw new Exception("unexpected pre-existing profile");
                host.Report("preview", clock);
                Require(host.Snapshots == 0 && host.Lookups == 0, "F10 without rescan or group name lookup");
                host.ResetMetrics();
                clock.Restart();
                writer.Save();
                host.Report("save", clock);
                Require(writer.Verified != null && writer.Verified.Users.Any(a => a.Sid == writer.Sid &&
                    a.Disabled && a.Permanent && a.NoChange && a.FullName == draft.FullName),
                    "control read confirms requested flags and supplies current list");
                Require(!String.IsNullOrEmpty(writer.Sid), "editor created a disabled user");
                host.TestSid = writer.Sid;
                return writer.Sid;
            }
        }

        private static void EditorCycle(Runner host, string name)
        {
            string sid = CreateFromCard(host, name);
            ConcurrentEdit(host);
            for (int step = 0; step < 2; ++step)
            {
                var state = host.Read();
                var candidate = state.Users.Single(a => a.Sid == sid);
                Require(candidate.Disabled && !candidate.Admin && !candidate.BuiltIn, "only new disabled test account edited");
                using (var draft = AccountDraft.Open(state, candidate))
                {
                    string guests = Accounts.Alias(WellKnownSidType.BuiltinGuestsSid);
                    if (step == 0) Require(draft.Groups.Add(guests), "temporary membership absent initially");
                    else Require(draft.Groups.Remove(guests), "temporary membership persisted");
                    draft.NoChange = draft.Permanent = false;
                    if (step == 0)
                    {
                        draft.SetPassword(RandomPassword());
                        host.RejectReset = true;
                        bool rejected = false;
                        try { new AccountWriter(host, draft).Save(); }
                        catch (RejectedReset) { rejected = true; }
                        finally { host.RejectReset = false; }
                        var after = host.Read().Users.Single(a => a.Sid == sid);
                        Require(rejected && after.Flags == candidate.Flags &&
                            Accounts.GroupsOf(after).SetEquals(draft.InitialGroups),
                            "simulated password rejection preserves real memberships and flags");
                    }
                    draft.Name = step == 0 ? name + "a" : name;
                    draft.FullName = step == 0 ? "" : "Проверка 2";
                    draft.MustChange = step == 0;
                    var writer = new AccountWriter(host, draft);
                    writer.Save();
                    Require(writer.Sid == sid, "verified rename, password options and stable SID");
                    bool replay = false;
                    try { writer.Save(); }
                    catch (InvalidOperationException) { replay = true; }
                    Require(replay, "confirmed write cannot be replayed");
                }
            }
        }

        private static void RenameWithProfile(Runner host, string name, string expected)
        {
            string stamp = FileTree.Identify(expected);
            foreach (string next in new[] { name + "b", name })
            {
                var before = host.Read();
                var account = before.Users.Single(a => a.Sid == host.TestSid);
                Require(account.Disabled && !account.Admin && !account.BuiltIn, "rename confined to disabled fixture");
                using (var draft = AccountDraft.Open(before, account))
                {
                    draft.Name = next;
                    new AccountWriter(host, draft).Save();
                }
                var after = host.Read();
                Require(after.Users.Any(a => a.Sid == host.TestSid && a.Name == next && a.Disabled && !a.Admin) &&
                    after.Profiles.Any(p => p.Sid == host.TestSid && Paths.Same(p.Path, expected)) &&
                    FileTree.Identify(expected) == stamp, "retained original folder identity and SID after rename");
            }
        }

        private static void NeverSignedIn(Runner host, string name, string expected, string previousSid)
        {
            var before = host.Read();
            Require(!before.Users.Any(u => Paths.Same(u.Name, name)) && FileTree.Identify(expected) == "" &&
                !before.Profiles.Any(p => Paths.Same(p.Path, expected)), "unused name for account without profile");
            host.TestPath = null;
            string sid = CreateFromCard(host, name);
            var state = host.Read();
            var user = state.Users.Single(u => u.Sid == sid);
            Require(sid != previousSid && !before.Users.Any(u => u.Sid == sid) &&
                user.Disabled && !user.Admin && !user.BuiltIn && user.LocalOnly && user.Name == name &&
                user.Permanent && user.NoChange && user.FullName == "Проверка", "card defaults persisted on new disabled user");
            var engine = new Cleanup(host);
            var selected = new HashSet<string> { sid };
            var plan = engine.Select(user, state, selected);
            Require(plan.Target.Path == "" && plan.Registrations.Length == 0, "never signed in, no path inferred");
            engine.RemoveUser(plan, selected, step => Console.WriteLine("  " + step));
            var after = host.Read();
            Require(!after.Users.Any(a => a.Sid == sid || Paths.Same(a.Name, name)) &&
                !after.Profiles.Any(p => p.Sid == sid || Paths.Same(p.Path, expected)) &&
                FileTree.Identify(expected) == "" && before.Users.All(a => after.Users.Any(b => b.Sid == a.Sid)) &&
                !Pending.Read(s => { throw new Exception(s); }).Any(t => t.Sid == sid),
                "ordinary removal of account without profile, no leftover job");
        }

        private static void BackupRegistryProbe()
        {
            const string sid = "S-1-5-21-1-2-3-1777";
            const string path = @"C:\Users\Тест профиля";
            // Only a new scratch key on the disposable hosted VM, never ProfileList.
            string scratch = @"Software\SisyaTools-Test-" + Guid.NewGuid().ToString("N");
            using (var test = Registry.CurrentUser.CreateSubKey(scratch))
            using (var list = test.CreateSubKey("List"))
            using (var copies = test.CreateSubKey("Archives"))
            {
                using (var original = list.CreateSubKey(sid + ".bak"))
                {
                    original.SetValue("ProfileImagePath", path, RegistryValueKind.ExpandString);
                    original.SetValue("RefCount", 0);
                    original.SetValue("Expandable", @"%SystemDrive%\Users", RegistryValueKind.ExpandString);
                    original.SetValue("Binary", new byte[] { 1, 0, 3 });
                    original.SetValue("Unicode", new[] { "тест", "два" });
                    using (var child = original.CreateSubKey("Child")) child.SetValue("Marker", 42);
                }
                int checks = 0;
                ProfileBackup.ArchiveAndRename(list, copies, sid, path, () => { ++checks; });
                Require(checks == 2 && list.GetSubKeyNames().Single() == sid,
                    "native backup promotion after both checks, scratch registry");
                using (var saved = copies.OpenSubKey(copies.GetSubKeyNames().Single()))
                using (var child = saved.OpenSubKey("Child"))
                    Require(saved.GetValueKind("ProfileImagePath") == RegistryValueKind.ExpandString &&
                        (string)saved.GetValue("Expandable", null, RegistryValueOptions.DoNotExpandEnvironmentNames) ==
                            @"%SystemDrive%\Users" &&
                        ((byte[])saved.GetValue("Binary")).SequenceEqual(new byte[] { 1, 0, 3 }) &&
                        ((string[])saved.GetValue("Unicode")).SequenceEqual(new[] { "тест", "два" }) &&
                        (string)saved.GetValue("ProfileImagePath") == path && (int)child.GetValue("Marker") == 42,
                        "archive retains registry value types, Unicode and nested metadata");
                using (var duplicate = list.CreateSubKey(sid + ".bak")) duplicate.SetValue("ProfileImagePath", path);
                bool refused = false;
                try { ProfileBackup.ArchiveAndRename(list, copies, sid, path, () => { }); }
                catch (InvalidOperationException) { refused = true; }
                Require(refused && list.SubKeyCount == 2 && copies.SubKeyCount == 1,
                    "native promotion never overwrites an existing primary");
                const string other = "S-1-5-21-1-2-3-1778";
                using (var changing = list.CreateSubKey(other + ".bak"))
                {
                    changing.SetValue("ProfileImagePath", path);
                    changing.SetValue("State", 0);
                    checks = 0;
                    refused = false;
                    try
                    {
                        ProfileBackup.ArchiveAndRename(list, copies, other, path, () => {
                            if (++checks == 2) changing.SetValue("State", 1);
                        });
                    }
                    catch (IOException) { refused = true; }
                    Require(refused && checks == 2 && list.GetSubKeyNames().Contains(other + ".bak") &&
                        !list.GetSubKeyNames().Contains(other), "changed value after copy stops native promotion");
                }
            }
        }

        public static void Main()
        {
            OnHostedWindows();
            BackupRegistryProbe();
            var host = new Runner();
            var engine = new Cleanup(host);
            string name = "st" + Guid.NewGuid().ToString("N").Substring(0, 15);
            string expected = Path.Combine(Profiles.Root(), name);
            const int MaxPath = 260;
            Require(expected.Length < MaxPath, "test profile fits MAX_PATH");
            Target previous = null;
            for (int pass = 1; pass <= 3; ++pass)
            {
                Console.WriteLine("Cycle " + pass);
                var before = host.Read();
                Require(!before.Users.Any(u => Paths.Same(u.Name, name)) &&
                    !before.Profiles.Any(p => Paths.Same(p.Path, expected)) &&
                    FileTree.Identify(expected) == "", "fresh name and path");
                var newUser = new NewUser {
                    Name = name, Password = Guid.NewGuid().ToString("N") + "b!9Z", Privilege = 1,
                    Flags = 0x0200 | 0x0002 | 0x0001 // normal account, disabled, UF_SCRIPT
                };
                if (pass == 2) EditorCycle(host, name);
                else if (pass == 3) CreateFromCard(host, name);
                else
                {
                    uint parameter;
                    int status = NetUserAdd(null, 1, ref newUser, out parameter);
                    if (status != 0) throw new Win32Exception(status);
                }
                var user = Accounts.All().Single(a => a.Name == name);
                Require(!user.Admin && !user.Enabled && user.LocalOnly && !user.BuiltIn &&
                    !before.Users.Any(a => a.Sid == user.Sid), "new disabled local account without admin rights");
                host.TestSid = user.Sid;
                var path = new StringBuilder(MaxPath);
                int hr = CreateProfile(user.Sid, name, path, MaxPath);
                if (hr != 0) throw new InvalidOperationException("CreateProfile HRESULT " + hr.ToString("X8"));
                host.TestPath = path.ToString();
                Require(Paths.Same(host.TestPath, expected), "original path without suffix");
                if (pass == 2) RenameWithProfile(host, name, expected);
                string marker = Path.Combine(expected, "sisya-profile-test.txt");
                Require(FileTree.Identify(marker) == "", "no previous marker");
                var state = host.Read();
                var selected = new HashSet<string> { user.Sid };
                if (previous != null)
                {
                    Require(user.Sid != previous.Sid, "different SID on recreation");
                    bool refused = false;
                    try { engine.Inspect(previous, state, selected); }
                    catch (InvalidOperationException) { refused = true; }
                    Require(refused, "stale retry rejected");
                    // Model an extra registration in the snapshot only. Use real
                    // local SIDs, volume and path validation. Do not edit ProfileList.
                    var simulation = host.Read();
                    simulation.Profiles.Add(new Profile { Sid = previous.Sid, Path = expected, RegistryOnly = true });
                    var shared = engine.Select(user, simulation, selected);
                    Require(shared.Target.Related.SequenceEqual(new[] { previous.Sid }) &&
                        shared.Target.Stamp == FileTree.Identify(expected), "real path accepts only the confirmed old SID");
                    refused = false;
                    try { engine.SelectOld(previous.Sid, simulation); }
                    catch (InvalidOperationException) { refused = true; }
                    Require(refused, "same path under new owner protected from orphan removal");
                }
                var plan = engine.Select(user, state, selected);
                Require(Paths.Same(plan.Target.Path, expected) && plan.Target.Stamp.StartsWith("D-"), "profile mapped by SID");
                File.WriteAllText(marker, "disposable");
                Require(FileTree.Identify(marker) != "", "test marker written");
                if (pass == 1)
                {
                    // The marker is the test's own file inside the newly created profile.
                    // Observe the actual OS result, then release the lock before retry.
                    Exception stopped = null;
                    using (var locked = File.Open(marker, FileMode.Open, FileAccess.Read, FileShare.None))
                    {
                        try { engine.RemoveUser(plan, selected, s => Console.WriteLine("  " + s)); }
                        catch (Win32Exception ex) { stopped = ex; }
                        catch (InvalidOperationException ex) { stopped = ex; }
                        catch (IOException ex) { stopped = ex; }
                    }
                    var partial = host.Read();
                    Console.WriteLine("REVIEW LOCK status={0} account={1} profile={2} folder={3} marker={4}",
                        stopped == null ? "complete" : stopped.GetType().Name,
                        partial.Users.Any(a => a.Sid == user.Sid), partial.Profiles.Any(p => p.Sid == user.Sid),
                        Directory.Exists(expected), File.Exists(marker));
                    if (stopped != null)
                    {
                        var saved = Pending.Read(s => { throw new Exception(s); }).Single(t => t.Sid == user.Sid);
                        Require(saved.Name == user.Name && Paths.Same(saved.Path, expected) &&
                            saved.Stamp == plan.Target.Stamp, "real pending target read back after locked marker");
                        var retry = new Cleanup(host);
                        retry.RemoveUser(retry.PreviewUser(saved), selected, s => Console.WriteLine("  retry " + s));
                    }
                }
                else if (pass == 2)
                {
                    bool guarded = false;
                    try { engine.ProfileAt(expected); }
                    catch (InvalidOperationException) { guarded = true; }
                    Require(guarded && File.Exists(marker), "manual path protects the recreated live account");
                    // Simulate removing only the account with another tool. No
                    // SisyaTools pending entry exists for this newly created SID.
                    host.DeleteAccount(user);
                    var remnant = host.Read();
                    Require(host.ProfileOwner(expected, true) == user.Sid,
                        "real profile ACL and NTUSER.DAT confirm the deleted fixture SID");
                    var singleSource = host.Read();
                    var simulatedRow = singleSource.Profiles.Single(p => p.Sid == user.Sid);
                    simulatedRow.Keys = ProfileKeys.None;
                    simulatedRow.MissingKey = true;
                    Require(engine.SelectOld(user.Sid, singleSource).PathPresent,
                        "WMI-only simulation accepts independently verified real folder");
                    simulatedRow.MissingKey = false;
                    simulatedRow.Keys = ProfileKeys.Backup;
                    Require(engine.SelectOld(user.Sid, singleSource).BackupWarnings().Any(),
                        "backup-only simulation checks real orphan folder and shows warning");
                    Require(OldProfiles.Candidates(remnant).Any(p => p.Sid == user.Sid &&
                        Paths.Same(p.Path, expected)), "orphan found without a pending job");
                    var fromMenu = engine.SelectOld(user.Sid, remnant);
                    var fromPath = engine.ProfileAt(expected);
                    Require(fromPath != null && !fromPath.HasAccount && fromPath.Target.Orphan &&
                        fromMenu.Target.Stamp == fromPath.Target.Stamp && fromPath.Target.Sid == user.Sid &&
                        fromPath.Target.Related.Length == 0, "menu and path select the same orphan by SID");
                    var creation = new CreationProfile(host);
                    var conflict = creation.Find(name, remnant);
                    Require(conflict.Target.Sid == host.TestSid && conflict.Target.Stamp == fromPath.Target.Stamp,
                        "creation preflight selects only the same test profile");
                    creation.Clear(name, conflict, s => Console.WriteLine("  " + s));
                }
                else
                {
                    // The common case must work on its first attempt without any retry or prompt.
                    var folder = Directory.CreateDirectory(Path.Combine(expected, "Тестовые документы"));
                    string child = Path.Combine(folder.FullName, "Файл с пробелами.txt");
                    File.WriteAllText(child, "fixture");
                    File.SetAttributes(child, FileAttributes.ReadOnly);
                    engine.RemoveUser(plan, selected, s => Console.WriteLine("  " + s));
                    Require(plan.Target.AccountGone && !plan.Target.Saved && !File.Exists(marker) &&
                        !File.Exists(child), "ordinary one-pass removal with populated profile, no retry");
                }
                var after = host.Read();
                Require(!after.Users.Any(a => a.Sid == user.Sid || Paths.Same(a.Name, name)) &&
                    !after.Profiles.Any(p => p.Sid == user.Sid || Paths.Same(p.Path, expected)) &&
                    FileTree.Identify(expected) == "", "account, profile and folder gone");
                Require(before.Users.All(a => after.Users.Any(u => u.Sid == a.Sid)), "all pre-existing accounts retained");
                Require(!Pending.Read(s => { throw new Exception(s); }).Any(t => t.Sid == user.Sid), "no pending record");
                previous = plan.Target;
            }
            NeverSignedIn(host, name, expected, previous.Sid);
            Console.WriteLine("PASS disposable profile recreation");
        }
    }
}

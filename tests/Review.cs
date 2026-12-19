using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Diagnostics;

namespace SisyaTools
{
    internal static partial class Tests
    {
        // Simulate changes at the last progress notification before a mutation.
        private static void LateChange(string title, string progress, Action<Fake> prepare,
                                       Action<Fake> change, string unexpected)
        {
            var f = new Fake();
            prepare(f);
            Plan plan = f.Pick();
            bool reached = false;
            string reason = "completed";
            try
            {
                f.Engine.RemoveUser(plan, f.Marked, message => {
                    if (message != progress) return;
                    reached = true;
                    change(f);
                });
            }
            catch (InvalidOperationException ex) { reason = ex.GetType().Name; }
            catch (IOException ex) { reason = ex.GetType().Name; }
            if (!reached) throw new Exception("Test hook not reached: " + title);
            Check(reason != "completed" && !f.Calls.Contains(unexpected), title);
        }

        private static void Transitions()
        {
            const string deleting = "Удаление учётной записи";
            LateChange("loaded-after-check", deleting, f => {}, f => f.P.Loaded = true, "account");
            LateChange("login-after-check", deleting, f => {}, f => f.State.Sessions[9] = f.Student.Sid, "account");
            LateChange("backup-admin-lost", deleting, f => {
                f.Student.Admin = f.Student.Enabled = true;
                f.State.RunAs = Prefix + "8888";
            }, f => f.Admin.Enabled = false, "account");
            LateChange("changed-directory-before-account", deleting, f => {}, f => f.Stamp += "0", "account");
            LateChange("profile-busy-before-delete", "Удаление профиля Windows",
                f => {}, f => f.P.Loaded = true, "profile");
            LateChange("new-registration-before-tree", "Очистка оставшихся файлов",
                f => {}, f => f.State.Profiles.Add(f.P), "tree");

            var m = new Fake();
            var registered = m.Engine.SelectFile(@"D:\data");
            registered = Pending.Decode(Pending.KeyFor(registered), Pending.Encode(registered));
            m.Disk = "volume-b";
            m.Stamp = "";
            Reject<InvalidOperationException>(() => m.Engine.RemoveFile(registered), "changed volume at same letter");
            Check(!m.Calls.Contains("forget"), "retain missing target until volume verified");
            m = new Fake();
            m.Student.Admin = true;
            m.Admin.Expires = 1;
            m.State.RunAs = Prefix + "8888";
            Reject<InvalidOperationException>(() => m.Pick(), "expired admin is not a fallback");
            m = new Fake();
            m.Student.Service = true;
            Reject<InvalidOperationException>(() => m.Pick(), "service principal");
            Check(Accounts.LocalServiceUser(@".\Service", "PC") == "Service" &&
                Accounts.LocalServiceUser(@"pc\Service", "PC") == "Service" &&
                Accounts.LocalServiceUser(@"OTHER\Service", "PC") == "", "local service names");
            m = new Fake();
            m.State.Profiles.Clear();
            m.State.Hives.Add(m.Student.Sid);
            Reject<InvalidOperationException>(() => m.Run(m.Pick()), "orphan loaded hive");
            Check(!m.Calls.Contains("account"), "hive blocks account deletion even without profile");
            m = new Fake();
            m.State.Sessions[4] = m.Student.Sid;
            var oldSession = m.Pick();
            ++m.State.Logons[4];
            Reject<InvalidOperationException>(() => m.Run(oldSession), "same session number, different logon");
            Check(!m.Calls.Contains("exit"), "new logon not terminated");
            m.ExitPending = true;
            Reject<InvalidOperationException>(() => m.Run(m.Pick()), "unconfirmed logoff");
            Check(!m.Calls.Contains("account"), "session must end before account removal");
            Check(m.Record != null && m.Record.Reason.Contains("Перезагрузите"),
                "pending logoff waits for station without querying a missing owner");

            var jobs = Enumerable.Range(1, 20).Select(i => new Plan { Target = new Target { Name = i.ToString() } }).ToList();
            int ran = 0, failures = 0;
            int ok = Menu.ProcessBatch(jobs, job => {
                if (++ran == 3) throw new IOException("synthetic busy folder");
            }, (job, error) => { ++failures; });
            Check(ok == 19 && failures == 1 && ran == 20, "continue after failure in a batch of 20");

            m = new Fake();
            var p = m.Pick();
            m.State.Sessions.Add(9, m.Student.Sid);
            Reject<InvalidOperationException>(() => m.Run(p), "login before first recheck blocks deletion");
            Check(m.Calls.Count == 0, "early session change has no side effects");
            m = new Fake();
            p = m.Pick();
            m.P.Loaded = true;
            Reject<InvalidOperationException>(() => m.Run(p), "profile loaded after selection but before execution");
            Check(!m.Calls.Contains("account"), "early load preserves account");
            m = new Fake();
            m.Student.Admin = true;
            p = m.Pick();
            m.Admin.Enabled = false;
            Reject<InvalidOperationException>(() => m.Run(p), "backup admin lost before execution");
            Check(m.Calls.Count == 0, "early admin change preserves account");
            m = new Fake();
            m.Admin.Admin = false;
            m.Student.Admin = true;
            m.State.RunAs = Prefix + "9999";
            Check(m.State.Blocked(m.Student, m.Marked) != null, "last admin distinct from process and operator");
            m = new Fake();
            m.Student.LocalOnly = false;
            Check(m.State.Blocked(m.Student, m.Marked) != null, "internet-only guard independent of admin count");
            m = new Fake();
            m.P.Special = true;
            Reject<InvalidOperationException>(() => m.Pick(), "system profile cannot be selected");
            m = new Fake();
            p = m.Pick();
            m.State.Operator = m.Student.Sid;
            Reject<InvalidOperationException>(() => m.Run(p), "operator changed before execution");
            m = new Fake();
            p = m.Pick();
            m.State.RunAs = m.Student.Sid;
            Reject<InvalidOperationException>(() => m.Run(p), "process owner changed before execution");
            m = new Fake();
            p = m.Pick();
            m.State.Profiles.Add(new Profile { Sid = m.Student.Sid, Path = PathA, Conflict = true });
            Reject<InvalidOperationException>(() => m.Run(p), "conflicting profile during retry");
            Check(!m.Calls.Any(), "conflicting profile blocks mutations");
        }

        private static void SelectionMatrix()
        {
            int cases = 0, violations = 0;
            for (int mask = 0; mask < 1024; ++mask)
            {
                var f = new Fake();
                var a = f.Student;
                a.LocalOnly = (mask & 1) != 0;
                a.Admin = (mask & 2) != 0;
                f.Admin.Enabled = (mask & 4) != 0;
                f.Admin.LocalOnly = (mask & 8) != 0;
                if ((mask & 16) != 0) f.Marked.Add(f.Admin.Sid);
                if ((mask & 32) != 0) f.State.Operator = a.Sid;
                if ((mask & 64) != 0) f.State.RunAs = a.Sid;
                f.P.Special = (mask & 128) != 0;
                f.P.Conflict = (mask & 256) != 0;
                if ((mask & 512) != 0) f.State.Operator = "";
                bool noFallback = (mask & 28) != 12;
                bool reject = (mask & 1) == 0 || (mask & 992) != 0 || (a.Admin && noFallback);
                if ((f.State.Blocked(a, f.Marked) != null) != reject) ++violations;
                ++cases;
            }
            Check(violations == 0, "selection policy truth table, combinations=" + cases);
        }

        private sealed class FilesOnly : WindowsHost
        {
            internal Target Record;
            internal override List<Profile> GetProfiles() { return new List<Profile>(); }
            internal override void Save(Target t)
            {
                string data = Pending.Encode(t);
                Record = Pending.Decode(Pending.KeyFor(t), data);
            }
            internal override void Forget(Target t) { Record = null; }
        }

        private static void Scratch()
        {
            string root = Path.Combine(Path.GetTempPath(), "SisyaReview-" + Guid.NewGuid().ToString("N"));
            if (File.Exists(root) || Directory.Exists(root)) throw new IOException("unexpected test directory");
            Directory.CreateDirectory(root);
            string parent = Path.Combine(root, "empty");
            string other = Path.Combine(root, "renamed");
            Directory.CreateDirectory(parent);
            bool movedWithHandle = false;
            using (new FileTree.Parents(Path.Combine(parent, "unused.txt")))
            {
                try { Directory.Move(parent, other); movedWithHandle = true; }
                catch (IOException ex) { Console.WriteLine("REVIEW INFO rename status " + ex.HResult); }
                catch (UnauthorizedAccessException ex) { Console.WriteLine("REVIEW INFO rename status " + ex.HResult); }
            }
            Check(!movedWithHandle, "parent rename denied until Dispose");
            if (!movedWithHandle) Directory.Move(parent, other);
            Check(Directory.Exists(other), "parent rename control after Dispose");
            string child = Path.Combine(root, "чистка");
            Directory.CreateDirectory(child);
            var host = new FilesOnly();
            var engine = new Cleanup(host);
            var watch = Stopwatch.StartNew();
            string held = Path.Combine(child, "held.txt");
            File.WriteAllText(held, "test");
            Target job = engine.SelectFile(child);
            using (var locked = File.Open(held, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                try { engine.RemoveFile(job); throw new Exception("expected a locked file"); }
                catch (FileTree.BusyItems error)
                {
                    var cause = error.InnerException as Win32Exception;
                    Check(cause != null && (cause.NativeErrorCode == 32 || cause.NativeErrorCode == 33),
                        "pending folder retains native sharing error and stack");
                }
            }
            Check(host.Record != null && File.Exists(held), "busy folder recorded and retained");
            string added = Path.Combine(child, "added.txt");
            File.WriteAllText(added, "new");
            Reject<InvalidOperationException>(() => engine.PreviewFile(host.Record), "new contents block preview");
            Reject<InvalidOperationException>(() => engine.RemoveFile(host.Record), "new contents block retry");
            Check(File.Exists(added) && File.Exists(held) && host.Record != null, "new child and pending entry retained");
            File.Move(added, Path.Combine(root, "safe.txt"));
            engine.RemoveFile(host.Record);
            Check(host.Record == null && !Directory.Exists(child), "pending folder clear after unlock");
            Directory.CreateDirectory(child);
            Target before = engine.SelectFile(child);
            string moved = Path.Combine(root, "original");
            Directory.Move(child, moved);
            Directory.CreateDirectory(child);
            File.WriteAllText(added, "replacement");
            Reject<IOException>(() => engine.RemoveFile(before), "real replacement directory rejected");
            Check(File.ReadAllText(added) == "replacement" && Directory.Exists(moved), "replacement and original retained");
            string edited = Path.Combine(root, "edited.txt");
            File.WriteAllText(edited, "old");
            var fileJob = engine.SelectFile(edited);
            using (var locked = File.Open(edited, FileMode.Open, FileAccess.Read, FileShare.None))
                Reject<Win32Exception>(() => engine.RemoveFile(fileJob), "locked single file saved for retry");
            Check(host.Record != null && host.Record.Inventory != "", "single file metadata saved");
            File.AppendAllText(edited, " changed");
            Reject<InvalidOperationException>(() => engine.RemoveFile(host.Record), "same file edited after failure");
            Check(File.ReadAllText(edited) == "old changed", "changed single file kept on retry");
            string file = Path.Combine(root, "single.txt");
            File.WriteAllText(file, "old");
            Target single = engine.SelectFile(file);
            File.Move(file, file + ".old");
            File.WriteAllText(file, "new");
            Reject<IOException>(() => engine.RemoveFile(single), "real replacement file rejected");
            Check(File.ReadAllText(file) == "new", "replacement file retained");
            for (int i = 0; i < 250; ++i) File.WriteAllText(Path.Combine(moved, "a" + i), "test");
            watch.Restart();
            engine.RemoveFile(engine.SelectFile(root));
            Check(!Directory.Exists(root), "complete removal of scratch directory");
            Console.WriteLine("REVIEW INFO scratch 250+ files ms=" + watch.ElapsedMilliseconds);
        }

        private static void ReviewChecks()
        {
            int start = passed;
            SelectionMatrix();
            Transitions();
            foreach (string input in new[] { @"C:\A\..\B", @"C:\AUX.log", @"C:\dir\file:stream",
                @"D:\test\NUL", @"C:\Program\NUL.txt", @"C:\folder\\", @"D:\.", @"C:\...\test" })
                Reject<InvalidOperationException>(() => Paths.Parse(input), "ambiguous path blocked");
            // The raw file remover must keep refusing even a stale registration.
            var old = new Profile { Sid = Prefix + "1234", Path = PathA };
            var raw = new[] { old };
            Reject<InvalidOperationException>(() => Paths.Protect(PathA, new string[0], @"C:\Users",
                @"D:\app.exe", raw, null), "reported refusal for manually entered registered path");
            Reject<InvalidOperationException>(() => Paths.Protect(PathA, new string[0], @"C:\Users",
                @"D:\app.exe", new[] { old, new Profile { Sid = Prefix + "3456", Path = PathA } }, Prefix + "3456"),
                "reported refusal for two SIDs on one directory");
            Paths.Protect(PathA + ".PC", new string[0], @"C:\Users", @"D:\app.exe", raw, Prefix + "3456");
            Check(true, "same name with suffix is not a shared directory");
            var list = new List<Profile> { new Profile { Sid = "x", Path = PathA } };
            Reject<InvalidOperationException>(() => Paths.Protect(PathA, new string[0], @"C:\Users",
                @"D:\app.exe", list, "y"), "two profiles sharing path");
            Reject<InvalidOperationException>(() => Paths.Protect(@"C:\Users\Parent", new string[0], @"C:\Users",
                @"D:\app.exe", new[] { new Profile { Sid = "x", Path = @"C:\Users\Parent\Child" } }, "y"),
                "profile nested in chosen path");
            if (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted") Scratch();
            Console.WriteLine("REVIEW SUMMARY assertions=" + (passed - start));
        }
    }
}

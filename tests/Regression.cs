using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;

namespace SisyaTools
{
    internal static partial class Tests
    {
        private const string OldSid = Prefix + "1777";

        private static Fake WithOld(bool shared)
        {
            var f = new Fake();
            f.State.Users.Add(new Account { Sid = Prefix + "500", Name = "Renamed", LocalOnly = true });
            if (!shared) f.State.Profiles.Clear();
            f.State.Profiles.Add(new Profile { Sid = OldSid, Path = PathA });
            return f;
        }

        private static void OldProfileChecks()
        {
            var f = WithOld(false);
            Check(OldProfiles.Candidates(f.State).Single().Sid == OldSid, "discover stale profile independently of pending");
            Check(f.Engine.ProfileAt(PathA + ".PC") == null, "path requires exact match");
            var p = f.Engine.ProfileAt(PathA);
            Check(p.Target.Orphan && !p.HasAccount && p.Target.Sid == OldSid, "manual path routes to orphan review");
            f.Run(p);
            Check(!f.Calls.Contains("account") && f.Removed.SequenceEqual(new[] { OldSid }) &&
                f.Calls.Last() == "forget", "old profile removal never deletes a user");

            f = WithOld(false);
            f.State.Profiles[0].RegistryOnly = true;
            f.Run(f.Engine.SelectOld(OldSid, f.State));
            Check(f.Removed.Single() == OldSid && !f.Calls.Contains("account"), "unambiguous registry-only orphan");
            f = WithOld(false);
            f.State.Profiles.Add(new Profile { Sid = f.Student.Sid, Path = PathA + ".PC" });
            f.Run(f.Engine.SelectOld(OldSid, f.State));
            Check(f.State.Profiles.Single().Sid == f.Student.Sid && f.State.Users.Contains(f.Student),
                "suffixed replacement profile retained");
            f = WithOld(true);
            Reject<InvalidOperationException>(() => f.Engine.ProfileAt(PathA), "manual path refuses live shared folder");
            Reject<InvalidOperationException>(() => f.Engine.SelectOld(OldSid, f.State), "old profile cannot remove a shared live folder");
            p = f.Pick();
            Check(p.Target.Related.SequenceEqual(new[] { OldSid }) && p.HasAccount, "selected user lists old shared SID before F9");
            f.Run(p);
            Check(f.Removed.SequenceEqual(new[] { f.Student.Sid, OldSid }) &&
                f.Calls.Count(x => x == "account") == 1, "allow only selected account and confirmed old SID");
            f = WithOld(true);
            f.State.Profiles.Add(new Profile { Sid = Prefix + "1888", Path = PathA });
            f.Run(f.Pick());
            Check(f.Removed.Count == 3 && f.Calls.Count(x => x == "tree") == 1, "multiple old registrations, one folder");
            f = WithOld(true);
            f.State.Users.Add(new Account { Sid = OldSid, Name = "Other", LocalOnly = true });
            Reject<InvalidOperationException>(() => f.Pick(), "two live users sharing one folder blocked");
            f = WithOld(true);
            f.State.Profiles.Last().Path += @"\Documents";
            Reject<InvalidOperationException>(() => f.Pick(), "nested profile cannot be grouped");
            f = WithOld(true);
            f.State.Profiles.Last().Loaded = true;
            Reject<InvalidOperationException>(() => f.Pick(), "busy alias blocks user deletion");
            f = WithOld(false);
            f.State.Hives.Add(OldSid);
            Reject<InvalidOperationException>(() => f.Engine.ProfileAt(PathA), "mounted orphan hive");
            f = WithOld(false);
            f.State.Sessions[8] = OldSid;
            Reject<InvalidOperationException>(() => f.Engine.ProfileAt(PathA), "session despite missing account");
            f = WithOld(false);
            f.State.Profiles.Single().Sid = "S-1-5-21-99-99-99-1777";
            Reject<InvalidOperationException>(() => f.Engine.ProfileAt(PathA), "foreign SID never an orphan");
            f = WithOld(false);
            f.State.Profiles.Single().Special = true;
            Reject<InvalidOperationException>(() => f.Engine.ProfileAt(PathA), "special profile cannot be removed");
            f = WithOld(false);
            f.State.Profiles.Add(new Profile { Sid = OldSid, Path = PathA + ".bak", Conflict = true });
            Reject<InvalidOperationException>(() => f.Engine.ProfileAt(PathA), "ambiguous registry backup");
            f = WithOld(true);
            p = f.Pick();
            f.State.Profiles.Add(new Profile { Sid = Prefix + "1999", Path = PathA });
            Reject<InvalidOperationException>(() => f.Run(p), "new unconfirmed SID after review");
            Check(f.Calls.Count == 0, "no effects after alias set changed");
            f = WithOld(false);
            p = f.Engine.ProfileAt(PathA);
            f.State.Profiles.Add(new Profile { Sid = f.Student.Sid, Path = PathA });
            Reject<InvalidOperationException>(() => f.Run(p), "orphan path claimed after review");
            Check(f.Calls.Count == 0, "new profile remains");
            f = WithOld(true);
            f.ProfileStays = true;
            Reject<InvalidOperationException>(() => f.Run(f.Pick()), "failed profile stage after deleting user");
            Check(f.Record.Related.Single() == OldSid && !f.Calls.Contains("tree"), "pending carries confirmed SIDs");
            f.ProfileStays = false;
            f.Run(f.Engine.PreviewUser(f.Record));
            Check(f.Calls.Count(x => x == "account") == 1 && f.Calls.Last() == "forget", "resume without deleting account twice");
            f = WithOld(false);
            f.ProfileStays = true;
            Reject<InvalidOperationException>(() => f.Run(f.Engine.ProfileAt(PathA)), "orphan retry created");
            f.State.Users.Add(new Account { Name = "Replacement", Sid = OldSid, LocalOnly = true });
            Reject<InvalidOperationException>(() => f.Engine.PreviewUser(f.Record), "orphan retry cannot become account deletion");

            var legacy = new Target { Name = "old", Sid = OldSid, Path = PathA, Stamp = FolderId };
            var body = String.Join("\n", new[] { "2", legacy.Sid, legacy.Name, legacy.Path,
                legacy.Stamp, "volume-a", "test-inventory", "stage", "reason" });
            var prior = Pending.Decode(Pending.KeyFor(legacy), body + "\n" + Pending.Fingerprint(body));
            Check(prior.Retry && prior.Related.Length == 0 && !prior.Orphan && prior.Stage == "stage",
                "1.0 pending v2 record read without expanding scope");
        }

        private static void RecoveryChecks()
        {
            var f = new Fake();
            f.DeleteErrors.Enqueue(32);
            f.Run(f.Pick());
            Check(f.Calls.Count(x => x == "account") == 2 && f.Removed.Single() == f.Student.Sid,
                "temporary account sharing failure recovers after revalidation");

            f = new Fake();
            f.DeleteErrors.Enqueue(170);
            Reject<InvalidOperationException>(() => f.Engine.RemoveUser(f.Pick(), f.Marked, message => {
                if (message.StartsWith("Повтор удаления")) f.State.Sessions[4] = f.Student.Sid;
            }), "login during temporary failure stops retry");
            Check(f.Calls.Count(x => x == "account") == 1 && f.Removed.Count == 0,
                "temporary failure does not authorize new session");

            f = new Fake();
            f.DeleteErrors.Enqueue(5);
            Reject<Win32Exception>(() => f.Run(f.Pick()), "permanent access denial");
            Check(f.Calls.Count(x => x == "account") == 1 && f.Removed.Count == 0 &&
                f.Record.Stage == "Удаление учётной записи" && f.Record.Reason.Contains("Windows 5"),
                "access denied once with persisted stage and native code");
            f = new Fake();
            f.SaveDenied = true;
            f.State.Sessions[4] = f.Student.Sid;
            Reject<Win32Exception>(() => f.Run(f.Pick()), "cannot save pending");
            Check(f.Calls.SequenceEqual(new[] { "save" }), "journal failure precedes any logoff");
            f = WithOld(true);
            Reject<InvalidOperationException>(() => f.Engine.RemoveUser(f.Pick(), f.Marked, message => {
                if (message == "Удаление учётной записи") f.State.Hives.Add(OldSid);
            }), "old hive loaded immediately before deleting selected account");
            Check(!f.Calls.Contains("account"), "old hive veto preserves user");

            f = WithOld(true);
            Reject<InvalidOperationException>(() => f.Engine.RemoveUser(f.Pick(), f.Marked, message => {
                if (message == "Удаление профиля Windows")
                    f.State.Users.Add(new Account { Name = "Another", Sid = OldSid, LocalOnly = true });
            }), "owner appears after account removal");
            Check(f.Removed.Count == 0 && !f.Calls.Contains("tree"), "no file or profile removal on new ownership");

            f = WithOld(false);
            var active = f.Engine.ProfileAt(PathA);
            f.State.Profiles.Clear();
            Reject<InvalidOperationException>(() => f.Run(active), "registration vanished before confirmation");
            Check(f.Calls.Count == 0, "orphan never falls back to raw deletion before confirmation");
            f = WithOld(false);
            f.State.Users.RemoveAll(a => a.Sid.EndsWith("-500"));
            Reject<InvalidOperationException>(() => f.Engine.ProfileAt(PathA), "unknown machine blocks orphan cleanup");
        }

        private static void HomeChecks()
        {
            var f = new Fake();
            f.State.Profiles.Clear();
            f.Home = PathA;
            Reject<InvalidOperationException>(() => f.Engine.SelectFile(PathA), "manual path refuses unregistered home");
            f.Home = @"\\localhost\C$\Users\СтароеИмя\docs";
            Reject<InvalidOperationException>(() => f.Engine.SelectFile(PathA), "local share inside selected tree");
            f.Home = PathA;
            Check(f.Engine.SelectFile(PathA + @"\temp").IsFileJob, "manual subfolder remains selectable");
            f.Stamp = "";
            Reject<InvalidOperationException>(() => new CreationProfile(f).RequireFree("СтароеИмя", f.State),
                "absent profile directory is still assigned to another user");
            f.Stamp = FolderId;
            f.Home = PathA + ".PC";
            var file = f.Engine.SelectFile(PathA);
            f.Home = PathA;
            Reject<InvalidOperationException>(() => f.Engine.RemoveFile(file), "manual home assigned after preview");
            Check(f.Calls.Count == 0, "manual home conflict before journal or any deletion");
            f.Home = "";
            file.Retry = true;
            file.Inventory = "test-inventory";
            int scans = 0;
            f.DuringInventory = () => { if (++scans == 2) f.Home = PathA; };
            Reject<InvalidOperationException>(() => f.Engine.RemoveFile(file), "home reassigned during final manual scan");
            Check(scans == 2 && !f.Calls.Contains("tree"), "late reassignment saves the directory");

            f = WithOld(false);
            var old = f.Engine.ProfileAt(PathA).Target;
            f.State.Profiles.Clear();
            old.Retry = true;
            old.Inventory = "test-inventory";
            var retry = f.Engine.PreviewUser(old);
            scans = 0;
            f.DuringInventory = () => { if (++scans == 2) f.Home = PathA; };
            Reject<InvalidOperationException>(() => f.Run(retry), "home assigned during last profile retry scan");
            Check(scans == 2 && !f.Calls.Contains("tree"), "profile retry stops before any file removal");

            f = WithOld(false);
            f.State.Profiles.Clear();
            var pending = f.Engine.PreviewUser(old);
            f.DuringInventory = () => {
                f.DuringInventory = null;
                f.State.Profiles.Add(new Profile { Sid = old.Sid, Path = old.Path });
            };
            Reject<InvalidOperationException>(() => f.Run(pending), "registration added after retry confirmation");
            Check(!f.Calls.Contains("profile") && !f.Calls.Contains("tree"), "new registration and data retained");
        }

        private static void LogChecks()
        {
            string root = Path.Combine(Path.GetTempPath(), "SisyaLog-" + Guid.NewGuid().ToString("N"));
            if (Directory.Exists(root) || File.Exists(root)) throw new IOException("unexpected test directory");
            Directory.CreateDirectory(root);
            string file = Path.Combine(root, ErrorLog.Name);
            ErrorLog.Begin();
            var machine = WithOld(true);
            machine.Run(machine.Pick());
            Check(ErrorLog.Finish() == null && !File.Exists(file), "success discards trace");
            Check(ErrorLog.NetworkChange("DNS", () => "ok", root) == "ok" && !File.Exists(file),
                "successful network change creates no log");
            long ms = 0;
            using (new ErrorLog.Timing("F10", root, () => ms))
            {
                ErrorLog.Step("Проверка");
                ms = 2999;
            }
            Check(!File.Exists(file), "short success does not create a log");
            ms = 10;
            using (new ErrorLog.Timing("F10", root, () => ms))
            {
                ErrorLog.Step("Проверка");
                ms = 3000;
            }
            string slow = File.ReadAllText(file);
            Check(slow.Contains("--- ДОЛГАЯ ОПЕРАЦИЯ |") && slow.Contains("F10 | 3000 мс") &&
                slow.Contains("+10 мс | Проверка") && slow.Contains("--- Конец замера"),
                "slow success records elapsed time and stages at threshold");
            var t = new Target { Sid = OldSid, Path = PathA, Name = "Тест" };
            var error = new Win32Exception(5, "Ошибка\r\nпроверки");
            ErrorLog.Begin();
            for (int i = 0; i < 550; ++i) ErrorLog.Note("sample=" + i);
            ErrorLog.Note("Проверка хронологии");
            ErrorLog.State("После ошибки", t, WithOld(true).State);
            Check(ErrorLog.Write("Проверка", t, error, root).StartsWith("Журнал -"), "write UTF-8 diagnostic");
            ErrorLog.Note("Итог пакета");
            Check(ErrorLog.Finish() == null, "flush batch outcome after error");
            ErrorLog.Begin();
            machine = WithOld(true);
            machine.DeleteErrors.Enqueue(5);
            try { machine.Run(machine.Pick()); throw new Exception("expected denial"); }
            catch (Win32Exception denied)
            {
                ErrorLog.Write("Повтор", machine.Record, denied, root);
            }
            ErrorLog.Finish();
            string log = File.ReadAllText(file);
            Check(log.Split(new[] { "--- ОШИБКА |" }, StringSplitOptions.None).Length == 3 &&
                log.Contains(OldSid) && log.Contains("Windows=5") && log.Contains("HRESULT=0x") &&
                log.Contains("Повтор") && log.Contains("Ошибка  проверки") && log.Contains("Стек |"),
                "two errors, native status and stack, no injected lines");
            Check(log.Contains("Итог пакета") && log.Contains("После ошибки") && log.Contains("sample=549") &&
                !log.Contains("sample=0") && log.Contains("вне буфера") && log.Contains("Framework Release="),
                "bounded history, system version and end-of-batch details");
            Check(log.Contains("Удаление учётки | попытка=1") && log.Contains("Причина сбоя записана в HKLM") &&
                log.Contains("HKU=") && log.Contains("registryOnly=") && log.Contains("Связанные старые SID"),
                "actual account failure captures preflight, timeline and journal");
            ErrorLog.Begin();
            Check(ErrorLog.FirstRefusal(OldSid, "blocked") && !ErrorLog.FirstRefusal(OldSid, "blocked") &&
                ErrorLog.FirstRefusal(OldSid, "different") && ErrorLog.FirstRefusal(Prefix + "1111", "blocked"),
                "repeated selection warning logged once per SID and reason");
            machine = WithOld(false);
            Profiles.MergeRegistration(machine.State.Profiles, OldSid, PathA, false, false);
            Profiles.MergeRegistration(machine.State.Profiles, OldSid + ".bak", PathA + ".PC", false, false);
            try { machine.Engine.ProfileAt(PathA); throw new Exception("expected profile conflict"); }
            catch (InvalidOperationException conflict) { ErrorLog.Write("Профиль", null, conflict, root); }
            ErrorLog.Finish();
            log = File.ReadAllText(file);
            Check(log.Contains("ProfileList " + OldSid + ".bak") && log.Contains(PathA + ".PC") &&
                log.Contains("Разные пути одного SID") && log.Contains("refCountNonZero=False"),
                "preflight log names conflicting registry key and both paths");
            ErrorLog.Begin();
            Check(ErrorLog.FirstRefusal(OldSid, "blocked"), "new operation logs first refusal again");
            ErrorLog.Finish();
            const string privateValue = "https://example.test/?private-query";
            string failed = ErrorLog.NetworkChange("DNS", () => {
                ErrorLog.Note("DNS подтверждён");
                return NetworkCommands.Flush(() => { throw new Win32Exception(5, privateValue); });
            }, root);
            log = File.ReadAllText(file);
            Check(failed.Contains("Журнал -") && log.Contains("Сеть | DNS") && log.Contains("DNS подтверждён") &&
                log.Contains("Очистка кеша DNS") && log.Contains("Windows=5") && !log.Contains(privateValue),
                "network failure records step and code without raw message");
            using (var locked = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Check(ErrorLog.NetworkChange("hosts", () => {
                    ErrorLog.NetworkIssue("Копия");
                    return "stopped";
                }, root).StartsWith("stopped\nЖурнал не записан"), "busy log preserves network outcome");
                using (new ErrorLog.Timing("Enter", root, () => ms)) ErrorLog.Step("Сохранение");
                Check(ErrorLog.Write("Повтор", t, error, root).StartsWith("Журнал не записан"), "busy log does not stop cleanup");
            }
            string old = Path.Combine(root, "first.txt");
            File.Move(file, old);
            File.WriteAllText(file, "unrelated");
            Check(ErrorLog.Write("Повтор", t, error, root).StartsWith("Журнал не записан") &&
                File.ReadAllText(file) == "unrelated", "do not append to an unrelated file");
            FileTree.Remove(root, FileTree.Identify(root));
        }

        private static void RegressionChecks()
        {
            int start = passed;
            OldProfileChecks();
            RecoveryChecks();
            HomeChecks();
            LogChecks();
            Console.WriteLine("PASS 1.1 regression checks " + (passed - start));
            CleanupChecks();
        }
    }
}

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

namespace SisyaTools
{
    internal static partial class Tests
    {
        private static void RegistrationChecks()
        {
            Check(Profiles.RoamingStatus(2) && Profiles.RoamingStatus(10) &&
                !Profiles.RoamingStatus(0) && !Profiles.RoamingStatus(8), "Win32_UserProfile roaming bit");
            var f = WithOld(false);
            Profiles.MergeRegistration(f.State.Profiles, OldSid, PathA + "\\", false, true);
            Check(f.State.Profiles.Single().Special, "matching registry row retains CentralProfile guard");
            Reject<InvalidOperationException>(() => f.Engine.SelectOld(OldSid, f.State),
                "roaming orphan cannot be selected");

            f = WithOld(false);
            Profiles.MergeRegistration(f.State.Profiles, OldSid.ToLowerInvariant() + ".bak", PathA + ".PC", false, false);
            Reject<InvalidOperationException>(() => f.Engine.SelectOld(OldSid, f.State),
                "case-insensitive registry SID conflicts with backup on another path");
            f = WithOld(false);
            f.State.Profiles.Clear();
            Profiles.MergeRegistration(f.State.Profiles, OldSid, PathA, true, false);
            Reject<InvalidOperationException>(() => f.Engine.SelectOld(OldSid, f.State),
                "registry-only busy profile protected");
            f = WithOld(false);
            Profiles.MergeRegistration(f.State.Profiles, OldSid, PathA, false, false);
            f.Stamp = "";
            var plan = f.Engine.SelectOld(OldSid, f.State);
            Check(!plan.PathPresent && plan.Registrations.Single() == OldSid, "registration without a directory");
            f.Run(plan);
            Check(f.Removed.Single() == OldSid && !f.Calls.Contains("tree") && f.Calls.Last() == "forget",
                "remove only a confirmed stale registration");
        }

        private static void ProfileChangeChecks()
        {
            var f = WithOld(false);
            var plan = f.Engine.SelectOld(OldSid, f.State);
            f.Stamp = "";
            Reject<InvalidOperationException>(() => f.Run(plan), "directory disappeared after old profile preview");
            Check(f.Calls.Count == 0, "missing directory requires a new review before deletion");

            f = WithOld(false);
            var job = f.Engine.SelectOld(OldSid, f.State).Target;
            job.Retry = true;
            job.Inventory = "test-inventory";
            plan = f.Engine.PreviewUser(job);
            f.DuringInventory = () => f.State.Profiles.Clear();
            Reject<InvalidOperationException>(() => f.Run(plan), "registration vanished during preflight inventory");
            Check(f.Calls.All(c => c == "save"), "no raw fallback when a registration disappears");

            f = WithOld(true);
            Reject<InvalidOperationException>(() => f.Engine.RemoveUser(f.Pick(), f.Marked, message => {
                if (message == "Удаление старого профиля " + OldSid) f.State.Profiles.Add(f.P);
            }), "first removed registration reappears before processing shared folder");
            Check(f.Removed.Single() == f.Student.Sid && !f.Calls.Contains("tree"), "no second profile or tree deletion");

            f = WithOld(false);
            f.ProfileError = f.BlockTree = true;
            Reject<Win32Exception>(() => f.Run(f.Engine.SelectOld(OldSid, f.State)),
                "partial Windows profile cleanup followed by a locked file");
            Check(f.Record.Inventory == "test-inventory" && f.State.Profiles.Count == 0,
                "remaining folder recorded after removal of registration");
            f.BlockTree = false;
            plan = f.Engine.PreviewUser(f.Record);
            Check(plan.PathPresent && plan.Registrations.Length == 0, "preview only remaining files");
            f.Run(plan);
            Check(f.Removed.Single() == OldSid && f.Stamp == "" && f.Calls.Last() == "forget",
                "retry finishes remaining files without a second profile call");

            f = WithOld(false);
            f.ProfileStays = true;
            Reject<InvalidOperationException>(() => f.Run(f.Engine.SelectOld(OldSid, f.State)),
                "registration remains after first profile call");
            f.ProfileStays = false;
            f.Stamp = "";
            plan = f.Engine.PreviewUser(f.Record);
            Check(!plan.PathPresent && plan.Target.Stamp == FolderId, "retry shows actual absence while retaining original ID");
            f.Run(plan);
            Check(f.Calls.Last() == "forget" && !f.Calls.Contains("tree"), "retry clears only remaining registration");

            foreach (bool profileError in new[] { false, true })
            {
                f = WithOld(false);
                var previous = f.Engine.SelectOld(OldSid, f.State).Target;
                previous.Inventory = "earlier-inventory";
                var retry = Pending.Decode(Pending.KeyFor(previous), Pending.Encode(previous));
                f.Stamp = "";
                plan = f.Engine.PreviewUser(retry);
                Check(!plan.PathPresent && retry.Stamp == FolderId, "confirmed registration only, saved directory ID");
                f.ProfileError = profileError;
                // Simulate the original folder moving back while Windows removes
                // the registration. Its object ID matches, its contents do not.
                f.BeforeRead = () => { if (f.Removed.Count != 0) f.Stamp = FolderId; };
                Reject<InvalidOperationException>(() => f.Run(plan),
                    "returning folder needs a fresh review after profile call, error=" + profileError);
                Check(f.Removed.Single() == OldSid && !f.Calls.Contains("tree") && !f.Calls.Contains("forget") &&
                    f.Record.Inventory == "earlier-inventory", "no implicit deletion or adoption of returning folder");
                Reject<InvalidOperationException>(() => f.Engine.PreviewUser(f.Record),
                    "changed contents still rejected on next retry");
            }
        }

        private static void CreationRaceChecks()
        {
            var state = WithOld(false).State;
            state.Profiles.Clear();
            const string external = "S-1-12-1-10-20-30-40";
            foreach (string owner in new[] { OldSid, "S-1-5-18", "S-1-5-32-544" })
                Check(CreationProfile.CheckFormerOwner(state, owner, new[] { OldSid, "S-1-5-18" }) == OldSid,
                    "unambiguous old local profile owner " + owner);
            Reject<InvalidOperationException>(() => CreationProfile.CheckFormerOwner(state, external, new[] { OldSid }),
                "unknown directory owner despite stale local grant");
            Reject<InvalidOperationException>(() => CreationProfile.CheckFormerOwner(state, OldSid, new[] { external }),
                "other user in explicit permissions makes an unregistered profile ambiguous");

            const string login = "СтароеИмя";
            foreach (bool folderOnly in new[] { false, true })
            {
                var f = WithOld(false);
                if (folderOnly) f.State.Profiles.Clear();
                f.PriorOwner = OldSid;
                var card = new CreationProfile(f);
                var plan = card.Find(login, f.State);
                f.Second.Name = login.ToUpperInvariant();
                Reject<InvalidOperationException>(() => card.Clear(login, plan, step => {
                    if (step == "Существующие учётки не затрагиваются") f.State.Users.Add(f.Second);
                }), "login claimed after card confirmation, folder only=" + folderOnly);
                Check(f.Record.FromCreation && f.Record.FolderOnly == folderOnly && f.Calls.All(c => c == "save"),
                    "creation conflict preserves profile and persists login check");
                Reject<InvalidOperationException>(() => f.Engine.PreviewUser(f.Record),
                    "creation retry still checks the login");
            }
        }

        private sealed class QueueHost : WindowsHost
        {
            internal Target Record;
            internal int TreeCalls, DiagnosticCalls;
            internal bool DenyForget = true;
            internal override Snapshot Read() { throw new Win32Exception(5); }
            internal override string Identify(string path) { ++DiagnosticCalls; throw new Win32Exception(32); }
            internal override string Volume(string path) { return "volume-a"; }
            internal override string CheckPath(string path, List<Profile> profiles, string sid)
            {
                return TreeCalls == 0 ? FolderId : "";
            }
            internal override IEnumerable<string> LocalNames() { return new string[0]; }
            internal override List<Profile> GetProfiles() { return new List<Profile>(); }
            internal override void Save(Target t) { Record = Pending.Decode(Pending.KeyFor(t), Pending.Encode(t)); }
            internal override void DeleteTree(Target t) { ++TreeCalls; }
            internal override void Forget(Target t)
            {
                if (DenyForget) throw new Win32Exception(5);
                Record = null;
            }
        }

        private static void QueueChecks()
        {
            var f = new Fake();
            f.BlockTree = true;
            f.DuringInventory = () => f.Disk = "volume-b";
            Reject<Win32Exception>(() => f.Engine.RemoveFile(f.Engine.SelectFile(@"D:\dir")), "primary tree failure retained");
            Check(f.Record.Inventory == "" && f.Record.Stage.Contains("Том изменился"),
                "a disk change during inventory cannot authorize contents");
            f.Disk = "volume-a";
            Reject<InvalidOperationException>(() => f.Engine.PreviewFile(f.Record), "unsafe residual retry rejected");

            var host = new QueueHost();
            var cleanup = new Cleanup(host);
            var job = cleanup.SelectFile(@"D:\dir");
            Reject<Win32Exception>(() => cleanup.RemoveFile(job), "queue deletion failure is reported");
            var retry = host.Record;
            Check(retry.Stage.Contains("Удаление записи из очереди") && retry.Reason.Contains("Windows 5"),
                "persist the failure of the queue step itself");
            host.DenyForget = false;
            cleanup.RemoveFile(retry);
            Check(host.Record == null && !retry.Saved && retry.Stage == "" && retry.Reason == "" && host.TreeCalls == 1,
                "clear completed job without repeating its file operation");
            cleanup.Diagnose(new Target { Sid = OldSid, Path = PathA, Volume = "volume-a" });
            Check(host.DiagnosticCalls == 1 && host.TreeCalls == 1 && host.Record == null,
                "path diagnostics independent of failed account read and entirely read-only");
        }

        private static void CleanupChecks()
        {
            int start = passed;
            RegistrationChecks();
            ProfileResolutionChecks();
            ProfileChangeChecks();
            CreationRaceChecks();
            QueueChecks();
            Console.WriteLine("PASS cleanup checks " + (passed - start));
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SisyaTools
{
    internal static partial class Tests
    {
        private static Fake BackupFixture(bool primary, bool backupFirst)
        {
            var f = WithOld(false);
            f.PriorOwner = OldSid;
            var rows = f.State.Profiles;
            rows.Clear();
            if (primary)
            {
                Profiles.AddWmi(rows, new Profile { Sid = OldSid, Path = PathA });
                Profiles.AddWmi(rows, new Profile { Sid = OldSid, Path = PathA.ToUpperInvariant() + "\\" });
            }
            if (backupFirst) Profiles.MergeRegistration(rows, OldSid + ".BAK", PathA, false, false);
            if (primary) Profiles.MergeRegistration(rows, OldSid, PathA, false, false);
            if (!backupFirst) Profiles.MergeRegistration(rows, OldSid + ".bak", PathA, false, false);
            return f;
        }

        private static void ProfileResolutionChecks()
        {
            foreach (bool first in new[] { false, true })
            {
                var f = BackupFixture(true, first);
                var p = f.State.Profiles.Single();
                Check(!p.Conflict && !p.RegistryOnly && p.Keys == (ProfileKeys.Primary | ProfileKeys.Backup),
                    "duplicate WMI, primary, backup on one folder, backup first=" + first);
                var fromMenu = f.Engine.SelectOld(OldSid, f.State);
                var byPath = f.Engine.ProfileAt(PathA);
                var card = new CreationProfile(f);
                var plan = card.Find("СтароеИмя", f.State);
                Check(plan.SameRegistrations(fromMenu) && plan.SameRegistrations(byPath) &&
                    plan.BackupWarnings().Single().Contains(OldSid + ".bak"), "three entry points show the same backup");
                f.PrimaryOnly = first;
                card.Clear("СтароеИмя", plan, s => { });
                Check(f.Removed.Count == (first ? 2 : 1) && f.Removed.All(s => s == OldSid) &&
                    f.Calls.Count(c => c == "promote") == (first ? 1 : 0) && !f.Calls.Contains("account") &&
                    f.Stamp == "" && f.Calls.Last() == "forget", "cleanup follows observed primary result, backup left=" + first);
            }
            foreach (bool exists in new[] { true, false })
            {
                var f = BackupFixture(false, true);
                if (!exists) f.Stamp = "";
                f.Run(f.Engine.ProfileAt(PathA));
                Check(f.Calls.Contains("tree") == exists && f.Calls.IndexOf("archive") < f.Calls.IndexOf("promote") &&
                    f.Calls.IndexOf("promote") < f.Calls.IndexOf("profile") && f.Removed.Single() == OldSid &&
                    f.Calls.Last() == "forget", "sole orphan backup, directory present=" + exists);
            }
            foreach (string change in new[] { "owner", "acl", "hive", "logon", "volume", "folder", "primary", "registration", "archive" })
            {
                var f = BackupFixture(false, true);
                var plan = f.Engine.ProfileAt(PathA);
                f.DuringArchive = () => {
                    switch (change)
                    {
                        case "owner": f.State.Users.Add(new Account { Sid = OldSid, Name = "Returned" }); break;
                        case "acl": f.PriorOwner = f.Student.Sid; break;
                        case "hive": f.State.Hives.Add(OldSid); break;
                        case "logon": f.State.Sessions[4] = OldSid; break;
                        case "volume": f.Disk = "new"; break;
                        case "folder": f.Stamp += "0"; break;
                        case "primary": Profiles.MergeRegistration(f.State.Profiles, OldSid, PathA, false, false); break;
                        case "registration": f.State.Profiles.Clear(); break;
                        case "archive": throw new IOException("test archive failure");
                    }
                };
                if (change == "archive" || change == "folder")
                    Reject<IOException>(() => f.Run(plan), "stop during archive " + change);
                else Reject<InvalidOperationException>(() => f.Run(plan), "stop during archive " + change);
                Check(f.Calls.Contains("archive") && f.Calls.All(c => c == "archive" || c == "save") &&
                    f.Record != null, "backup and contents retained on " + change);
            }

            var stale = WithOld(false);
            stale.PriorOwner = OldSid;
            var shown = stale.Engine.SelectOld(OldSid, stale.State);
            Profiles.MergeRegistration(stale.State.Profiles, OldSid + ".bak", PathA, false, false);
            Reject<InvalidOperationException>(() => stale.Run(shown), "new backup after F9 requires another confirmation");
            Check(!stale.Calls.Any(), "no mutation on changed registration set");
            var active = new Fake();
            Profiles.MergeRegistration(active.State.Profiles, active.Student.Sid + ".bak", PathA, false, false);
            Reject<InvalidOperationException>(() => active.Pick(), "never promote backup of existing user");
            Reject<InvalidOperationException>(() => active.Engine.ProfileAt(PathA), "no backup shortcut by manual path");

            foreach (string suffix in new[] { ".bak.tmp", ".tmp", ".bak.bak", "." })
            {
                var f = WithOld(false);
                Profiles.MergeRegistration(f.State.Profiles, OldSid + suffix, PathA, false, false);
                Reject<InvalidOperationException>(() => f.Engine.ProfileAt(PathA), "unknown key suffix " + suffix);
            }
            var mixed = BackupFixture(false, false);
            Profiles.MergeRegistration(mixed.State.Profiles, OldSid, PathA + ".PC", false, false);
            Reject<InvalidOperationException>(() => mixed.Engine.ProfileAt(PathA), "backup first, two different roots");
            Reject<InvalidOperationException>(() => mixed.Engine.ProfileAt(PathA + ".PC"), "second root also protected");
            var busy = BackupFixture(true, false);
            Profiles.MergeRegistration(busy.State.Profiles, OldSid + ".bak", PathA, true, false);
            Reject<InvalidOperationException>(() => busy.Engine.ProfileAt(PathA), "busy backup wins over idle primary");
            var special = BackupFixture(true, true);
            Profiles.AddWmi(special.State.Profiles, new Profile { Sid = OldSid, Path = PathA, Special = true });
            Reject<InvalidOperationException>(() => special.Engine.ProfileAt(PathA), "duplicate WMI retains special flag");

            var missing = WithOld(false);
            missing.State.Profiles.Single().MissingKey = true;
            missing.PriorOwner = missing.Student.Sid;
            Reject<InvalidOperationException>(() => missing.Engine.ProfileAt(PathA), "WMI alone cannot authorize a different owner");
            missing.PriorOwner = OldSid;
            missing.Run(missing.Engine.ProfileAt(PathA));
            Check(missing.Removed.Single() == OldSid, "orphan WMI plus matching ACL identity");
            var local = WithOld(false);
            local.State.Profiles.Clear();
            Profiles.MergeRegistration(local.State.Profiles, local.Student.Sid, PathA, false, false);
            local.PriorOwner = local.Student.Sid;
            var approved = local.Pick();
            local.PriorOwner = OldSid;
            Reject<InvalidOperationException>(() => local.Run(approved), "canonical registry owner changed before removal");
            Check(local.Calls.Count == 0, "ACL disagreement leaves live account in place");
            local.PriorOwner = local.Student.Sid;
            local.Run(local.Pick());
            Check(local.Removed.Single() == local.Student.Sid && local.Calls.Contains("account"),
                "sole canonical registration with independently verified owner");

            var damaged = WithOld(false);
            damaged.State.Profiles.Clear();
            Profiles.MergeRegistration(damaged.State.Profiles, OldSid + ".bak", null, false, false);
            Profiles.AddWmi(damaged.State.Profiles, new Profile { Sid = Prefix + "1778", Path = "" });
            Check(OldProfiles.Candidates(damaged.State).Count == 2, "pathless records kept distinct by SID");
            Reject<InvalidOperationException>(() => damaged.Engine.SelectOld(OldSid, damaged.State),
                "missing profile path never inferred from login");
            Reject<InvalidOperationException>(() => damaged.Engine.SelectFile(PathA),
                "missing path cannot turn a possible profile root into an ordinary folder");
            Check(damaged.Engine.SelectFile(@"D:\ordinary").Stamp == FolderId,
                "incomplete unrelated SID permits ordinary file operations");
            damaged.State.Profiles.Add(damaged.P);
            damaged.Run(damaged.Pick());
            Check(damaged.Removed.Single() == damaged.Student.Sid && damaged.State.Profiles.Count == 2,
                "unrelated damaged SID does not stop regular account removal");
            var affected = new Fake();
            Profiles.MergeRegistration(affected.State.Profiles, affected.Student.Sid, "", false, false);
            Reject<InvalidOperationException>(() => affected.Pick(), "incomplete registration still protects affected user");
            Check(affected.Calls.Count == 0 && affected.P.Conflict, "incomplete registration marks matching WMI entry");
        }
    }
}

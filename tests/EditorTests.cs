using System;
using System.Linq;
using System.Security;

namespace SisyaTools
{
    internal static partial class Tests
    {
        private static readonly LocalGroups TestGroups = new LocalGroups("Admins", "Users", new[] { "Admins", "Users", "Extra" });

        private static void EditorChecks()
        {
            AccountChecks();
            var f = new Fake();
            Check(Accounts.WithinAge(29, 30, false) && !Accounts.WithinAge(30, 30, false) &&
                !Accounts.WithinAge(1, null, false) && Accounts.WithinAge(40, 30, true) &&
                Accounts.WithinAge(40, UInt32.MaxValue, false), "effective password lifetime boundary");
            f.Admin.PasswordInDate = false;
            Reject<InvalidOperationException>(() => Membership.RequireAdmin(f.State.Users, f.Admin.Sid),
                "expired credentials cannot be the local recovery admin");
            f.Admin.PasswordInDate = true;
            using (var first = new SecureString())
            using (var second = new SecureString())
            {
                first.AppendChar('я');
                second.AppendChar('ю');
                Check(!CardInput.Match(first, second), "reject equal-length different passwords");
                second.SetAt(0, 'я');
                Check(CardInput.Match(first, second), "accept matching Unicode passwords");
            }
            using (var d = new AccountDraft(f.State, null, TestGroups, new string[0]))
            {
                Check(!d.Disabled && d.NoChange && d.Permanent && d.Groups.SetEquals(new[] { "Users" }),
                    "default active non-admin with permanent non-changeable password");
                d.Name = "student";
                Reject<InvalidOperationException>(() => d.Validate(f.State), "new password must be explicit");
                d.SetPassword(new SecureString());
                d.Validate(f.State);
                d.Name = "NEWNAME";
                Reject<InvalidOperationException>(() => d.Validate(f.State), "case-insensitive duplicate name");
                d.Name = @"..\Public";
                Reject<InvalidOperationException>(() => d.Validate(f.State), "login cannot redirect profile");
                d.Name = "student";
                d.MustChange = true;
                Reject<InvalidOperationException>(() => d.Validate(f.State), "incompatible password options");
            }

            using (var d = new AccountDraft(f.State, f.Owner, TestGroups, new[] { "Users" }))
            {
                d.Disabled = true;
                Reject<InvalidOperationException>(() => d.Validate(f.State), "interactive operator protected");
                d.Disabled = false;
                d.Groups.Clear();
                Reject<InvalidOperationException>(() => d.Validate(f.State), "empty membership rejected");
                d.Groups.Add("Extra");
                d.Validate(f.State);
                f.State.Users.Remove(f.Owner);
                Reject<InvalidOperationException>(() => d.Validate(f.State), "deleted target rejected");
            }

            f = new Fake();
            f.Student.Flags = 0x800000;
            using (var d = new AccountDraft(f.State, f.Student, TestGroups, new[] { "Users" }))
            {
                d.SetPassword(new SecureString());
                d.SetPassword(null);
                Check(d.MustChange && d.Changes().Count == 0, "cancel reset restores original next-logon flag");
            }

            f = new Fake();
            using (var d = new AccountDraft(f.State, f.Student, TestGroups, new[] { "Users" }))
            {
                d.Unlock = true;
                Reject<InvalidOperationException>(() => d.Validate(f.State), "cannot unlock an unlocked account");
                f.Student.Flags = 16;
                d.Validate(f.State);
                Check(d.Changes().Any(l => l.Contains("Разблокировать")), "unlock included in review");
                f.Student.Flags = 0;
            }
            f.Student.Admin = f.Student.Enabled = true;
            using (var d = new AccountDraft(f.State, f.Admin, TestGroups, new[] { "Admins", "Users" }))
            {
                d.Groups.Remove("Admins");
                Reject<InvalidOperationException>(() => d.Validate(f.State), "cannot demote run-as with backup present");
            }
            using (var d = new AccountDraft(f.State, f.Student, TestGroups, new[] { "Admins" }))
            {
                d.Disabled = true;
                d.Validate(f.State);
                f.Admin.Enabled = false;
                Reject<InvalidOperationException>(() => d.Validate(f.State), "backup lost before write");
            }
            var special = new Account { Name = "Renamed", Sid = Prefix + "500", Admin = true, LocalOnly = true, Enabled = true };
            f.State.Users.Add(special);
            using (var d = new AccountDraft(f.State, special, TestGroups, new[] { "Admins" }))
            {
                d.Disabled = true;
                d.Validate(f.State);
                d.Name = "renamed2";
                Reject<InvalidOperationException>(() => d.Validate(f.State), "built-in administrator rename blocked");
            }

            f = new Fake();
            f.State.Users.Add(special);
            var profiles = new CreationProfile(f);
            const string login = "СтароеИмя";
            Reject<InvalidOperationException>(() => profiles.Find(login, f.State), "renamed existing user still owns path");
            f.State.Users.Remove(f.Student);
            var plan = profiles.Find(login, f.State);
            using (var d = new AccountDraft(f.State, null, TestGroups, new string[0]))
            {
                d.Name = login;
                d.SetPassword(new SecureString());
                Plan previous;
                AccountWriter.Prepare(f, d, out previous);
                Check(previous != null && previous.Target.Sid == plan.Target.Sid && !f.Calls.Any(),
                    "F10 finds a registered old profile without deleting it");
            }
            f.Home = PathA + @"\docs";
            Reject<InvalidOperationException>(() => profiles.Clear(login, plan, s => { }), "new home folder use blocks cleanup");
            f.Home = "";
            f.State.Users.Add(f.Student);
            Reject<InvalidOperationException>(() => profiles.Clear(login, plan, s => { }), "owner returns after preview");
            f.State.Users.Remove(f.Student);
            f.Disk = "other";
            Reject<InvalidOperationException>(() => profiles.Clear(login, plan, s => { }), "volume changed after preview");
            Check(!f.Calls.Any(), "no deletion after ownership or volume change");
            f.Disk = "volume-a";
            profiles.Clear(login, plan, s => { });
            Check(f.Calls.Contains("profile") && f.Stamp == "" && !f.Calls.Contains("account"), "clear profile only");
            f.Stamp = FolderId;
            Reject<InvalidOperationException>(() => profiles.Find(login, f.State), "unknown folder provenance");
            f.PriorOwner = f.Student.Sid;
            plan = profiles.Find(login, f.State);
            f.State.Hives.Add(f.Student.Sid);
            Reject<InvalidOperationException>(() => profiles.Clear(login, plan, s => { }), "orphan hive reloaded");
            f.State.Hives.Clear();
            f.BlockTree = true;
            Reject<System.ComponentModel.Win32Exception>(() => profiles.Clear(login, plan, s => { }), "partial failure stops creation");
            f.Home = PathA;
            Reject<InvalidOperationException>(() => f.Engine.PreviewUser(f.Record), "orphan retry protects reassigned home");
            f.Home = "";
            Reject<InvalidOperationException>(() => profiles.RequireFree(login, f.State), "path still occupied after failure");
            Check(f.Record.FolderOnly && f.Record.Orphan, "folder-only job survives persistence");
            var legacyFolder = new Target { Name = CreationProfile.FolderLabel, Sid = f.Student.Sid,
                Orphan = true, Path = PathA, Stamp = FolderId, Volume = f.Disk };
            Check(Pending.Decode(Pending.KeyFor(legacyFolder), Pending.Encode(legacyFolder)).FolderOnly,
                "prior folder-only jobs retain owner checks");
            f.PriorOwner = f.Owner.Sid;
            Reject<InvalidOperationException>(() => f.Engine.PreviewUser(f.Record), "folder changes owner before retry");
            f.PriorOwner = f.Student.Sid;
            f.State.Profiles.Add(f.P);
            Reject<InvalidOperationException>(() => f.Engine.PreviewUser(f.Record), "folder retry cannot remove new registration");
            f.State.Profiles.Clear();
            f.BlockTree = false;
            int scans = 0, deletes = f.Calls.Count(c => c == "tree");
            var retry = f.Engine.PreviewUser(f.Record);
            f.DuringInventory = () => { if (++scans == 2) f.PriorOwner = f.Owner.Sid; };
            Reject<InvalidOperationException>(() => f.Run(retry), "owner changes during last scan");
            Check(scans == 2 && f.Calls.Count(c => c == "tree") == deletes, "reassigned folder retained");
            f.DuringInventory = null;
            f.PriorOwner = f.Student.Sid;
            f.Run(f.Engine.PreviewUser(f.Record));
            profiles.RequireFree(login, f.State);
            Check(f.Stamp == "", "verified unregistered former profile removed on retry");
        }
    }
}

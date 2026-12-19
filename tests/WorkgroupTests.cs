using System;
using System.ComponentModel;

namespace SisyaTools
{
    internal static partial class Tests
    {
        private static void WorkgroupChecks()
        {
            var f = new Fake();
            var domain = new Membership { Kind = Membership.Domain, Name = "LAB" };
            var group = new Membership { Kind = Membership.Group, Name = "WORKGROUP" };
            string calls = "";
            Func<int> leave = () => { calls += "L"; return 0; };
            Func<int> join = () => { calls += "J"; return 0; };
            var users = f.State.Users;
            var admin = Membership.RequireAdmin(users, f.Owner.Sid);
            Check(admin == f.Admin, "local recovery admin selected");
            Reject<InvalidOperationException>(() => domain.Apply(admin, () => group, () => users, leave, join),
                "membership changed before confirmation");
            var other = new Membership { Kind = Membership.Domain, Name = "OTHER" };
            Reject<InvalidOperationException>(() => domain.Apply(admin, () => other, () => users, leave, join),
                "domain changed after preview");
            var replaced = new Fake();
            replaced.Admin.Sid = Prefix + "2000";
            Reject<InvalidOperationException>(() => domain.Apply(admin, () => domain, () => replaced.State.Users, leave, join),
                "recreated recovery admin with same name cannot authorize unjoin");
            f.Admin.Enabled = false;
            Reject<InvalidOperationException>(() => domain.Apply(admin, () => domain, () => users, leave, join),
                "recovery admin disabled");
            f.Admin.Enabled = true;
            f.Admin.LocalOnly = false;
            Reject<InvalidOperationException>(() => Membership.RequireAdmin(users, admin.Sid), "no domain fallback");
            f.Admin.LocalOnly = true;
            Reject<Win32Exception>(() => domain.Apply(admin, () => domain, () => users, () => 5, join),
                "unjoin failure stops workgroup assignment");
            Check(calls == "", "no changes on guard failures");
            Reject<Win32Exception>(() => domain.Apply(admin, () => domain, () => users, leave, () => 5),
                "partial failure reported");
            domain.Apply(admin, () => domain, () => users, leave, join);
            Check(calls == "LLJ", "one attempt per confirmed step");
            Membership.VerifyLocalLogin(users, admin);
            Reject<InvalidOperationException>(() => Membership.VerifyLocalLogin(replaced.State.Users, admin),
                "recreated recovery admin blocks immediate reboot");
            f.Admin.Flags = Account.LockedFlag;
            Reject<InvalidOperationException>(() => Membership.VerifyLocalLogin(users, admin),
                "lockout while the reboot prompt is open");
            f.Admin.Flags = 0;
            var builtin = new Account { Name = "Local", Sid = Prefix + "500", Admin = true, Enabled = true, LocalOnly = true };
            users.Insert(0, builtin);
            Check(Membership.RequireAdmin(users, builtin.Sid) == builtin &&
                Membership.RequireAdmin(users, "domain-user") == admin, "prefer known login then normal local administrator");
            int cases = 0;
            for (int mask = 0; mask < 1024; ++mask)
            {
                var test = new Account { Sid = Prefix + "1200", Name = "Tech", Admin = (mask & 1) == 0,
                    LocalOnly = (mask & 2) == 0, Enabled = (mask & 4) == 0, Service = (mask & 8) != 0,
                    PasswordInDate = (mask & 16) == 0, NonUser = (mask & 32) != 0,
                    Flags = ((mask & 64) != 0 ? Account.DisabledFlag : 0u) |
                        ((mask & 128) != 0 ? Account.LockedFlag : 0u) |
                        ((mask & 256) != 0 ? Account.ExpiredFlag : 0u) |
                        ((mask & 512) != 0 ? Account.SmartCardFlag : 0u) };
                bool allowed = true;
                try { Membership.VerifyLocalLogin(new[] { test }, test); }
                catch (InvalidOperationException) { allowed = false; }
                if (allowed != (mask == 0)) throw new Exception("Recovery policy, mask " + mask);
                ++cases;
            }
            Check(cases == 1024, "recovery login policy combinations=" + cases);
            var actual = Membership.Read();
            Check(actual.Kind >= 0 && actual.Kind <= Membership.Domain &&
                (actual.Kind < Membership.Group || !String.IsNullOrWhiteSpace(actual.Name)),
                "NetGetJoinInformation real read only, no unjoin or reboot");
        }
    }
}

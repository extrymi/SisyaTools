using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

namespace SisyaTools
{
    internal static partial class Tests
    {
        private static void SessionReadChecks()
        {
            var logons = new Dictionary<int, long>();
            var states = new Dictionary<int, int>();
            var one = new Dictionary<int, int> { { 1, 0 } };
            var two = new Dictionary<int, int> { { 1, 0 }, { 2, 4 } };
            int calls = 0;
            Sessions.SessionOwner identity = delegate(int id, out long time) {
                time = 100 + id;
                return Prefix + (1000 + id);
            };
            var result = Sessions.ReadStable(1, () => ++calls == 1 ? one : two, identity, logons, states);
            Check(calls == 3 && result.Count == 2 && result[2] == Prefix + "1002" && logons[2] == 102 &&
                states[2] == 4, "WTS new disconnected session included after rescan");
            states.Clear();
            logons.Clear();
            calls = 0;
            Sessions.SessionOwner retiring = delegate(int id, out long time) {
                if (id == 2) throw new Win32Exception(7022);
                time = 200 + calls;
                return Prefix + "1001";
            };
            result = Sessions.ReadStable(1, () => ++calls == 1 ? two : one, retiring, logons, states);
            Check(result.Count == 1 && logons.Single().Value == 202 && states.Count == 1,
                "WTS station disappeared mid-read, discard first snapshot");
            states.Clear();
            logons.Clear();
            Reject<Win32Exception>(() => Sessions.ReadStable(1, () => two, retiring, logons, states),
                "WTS error on persistent session is not ignored");
            calls = 0;
            Reject<InvalidOperationException>(() => Sessions.ReadStable(1, () => ++calls % 2 == 0 ? one : two,
                identity, logons, states), "WTS changing twice stops at second snapshot");
            Reject<InvalidOperationException>(() => Sessions.ReadStable(2, () => one, identity, logons, states),
                "WTS missing operator blocks the action");
            Sessions.SessionOwner unknown = delegate(int id, out long time) {
                time = 0;
                return null;
            };
            Reject<InvalidOperationException>(() => Sessions.ReadStable(1, () => two, unknown, logons, states),
                "WTS unknown owner of active session");
            Check(states.Count == 0 && logons.Count == 0, "no partial session metadata after a failed read");
            Check(!Sessions.Ended(Sessions.Current), "real WTS query, own station is still present");
        }

        private static void UserListChecks()
        {
            SessionReadChecks();
            foreach (bool reverse in new[] { false, true })
            {
                var batch = new Fake();
                batch.State.RunAs = Prefix + "8888";
                batch.State.Users.Add(batch.Second);
                batch.Student.Admin = batch.Second.Admin = true;
                batch.Student.Enabled = batch.Second.Enabled = true;
                var ordinary = new Account { Name = "Ordinary", Sid = Prefix + "1005", LocalOnly = true };
                batch.State.Users.Add(ordinary);
                var marks = new HashSet<string> {
                    reverse ? batch.Second.Sid : batch.Student.Sid,
                    reverse ? batch.Student.Sid : batch.Second.Sid,
                    ordinary.Sid
                };
                Menu.RefreshSelection(batch.State.Users, batch.State, marks, ordinary.Sid, 0);
                Check(marks.Count == 3, "refresh keeps both admins with backup, reverse=" + reverse);
                batch.Admin.Enabled = false;
                Menu.RefreshSelection(batch.State.Users, batch.State, marks, ordinary.Sid, 0);
                Check(marks.SetEquals(new[] { ordinary.Sid }), "lost backup clears both admin marks, reverse=" + reverse);
                batch.Admin.Enabled = true;
                Menu.RefreshSelection(batch.State.Users, batch.State, marks, ordinary.Sid, 0);
                Check(marks.SetEquals(new[] { ordinary.Sid }), "restored backup cannot restore marks, reverse=" + reverse);
            }
            foreach (int width in new[] { 40, 80, 120 })
            {
                var home = new MainView(2, 1, new List<string>()).Layout(width, 25);
                int[] columns = home.Rows.Select(row => row.ToString())
                    .Where(row => row.StartsWith("  [") || row.StartsWith("> ["))
                    .Select(row => row.IndexOf('[')).ToArray();
                Check(columns.Length == 6 && columns.All(x => x == 2) && home.Rows.All(row => row.Length < width),
                    "aligned main shortcuts at width " + width);
            }
            var f = new Fake();
            var list = new List<Account> { f.Student, f.Admin, f.Owner };
            int position = Menu.RefreshSelection(list, f.State, f.Marked, f.Student.Sid, 2);
            Check(position == 0 && f.Marked.Contains(f.Student.Sid), "cursor and marks follow SID");
            list[0] = new Account { Name = f.Student.Name, Sid = Prefix + "2000", LocalOnly = true };
            Menu.RefreshSelection(list, f.State, f.Marked, f.Student.Sid, 0);
            Check(f.Marked.Count == 0, "new account with same name is not marked");
            Reject<InvalidOperationException>(() => f.Engine.EndSessions(f.State, f.Owner), "F6 protects operator");
            f.State.Sessions[2] = f.Student.Sid;
            var shown = new Snapshot {
                Operator = f.State.Operator, RunAs = f.State.RunAs,
                Sessions = new Dictionary<int, string>(f.State.Sessions),
                Logons = new Dictionary<int, long>(f.State.Logons)
            };
            shown.Logons[2]++;
            Reject<InvalidOperationException>(() => f.Engine.EndSessions(shown, f.Student), "F6 rejects reused session");
            shown.Logons[2] = f.State.Logons[2];
            f.State.Sessions[3] = f.Student.Sid;
            Reject<InvalidOperationException>(() => f.Engine.EndSessions(shown, f.Student), "F6 rejects extra session");
            shown.Sessions[3] = f.Student.Sid;
            shown.Logons[3]++;
            Reject<InvalidOperationException>(() => f.Engine.EndSessions(shown, f.Student), "F6 checks second session before first exit");
            Check(f.Calls.Count == 0, "no logoff after identity change");
            shown.Logons[3] = f.State.Logons[3];
            f.Engine.EndSessions(shown, f.Student);
            Check(f.Calls.SequenceEqual(new[] { "exit", "exit" }) && f.State.Users.Contains(f.Student) &&
                f.State.Sessions.Single().Value == f.Owner.Sid, "F6 logs off only confirmed sessions and keeps account");
            string summary = Menu.BatchFailure(new Target { Name = "Иван", AccountGone = true, Stage = "Профиль" },
                new System.ComponentModel.Win32Exception(32, new string('x', 160) + "\nскрытая строка"));
            Check(summary.Contains("Иван (учётки уже нет)") && summary.Contains("Профиль [Windows 32]") &&
                !summary.Contains("\n") && summary.Length < 150, "batch recap retains name, account state, stage and code");
        }
    }
}

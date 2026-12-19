using Microsoft.Win32.SafeHandles;
using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Text;

namespace SisyaTools
{
    internal static partial class Tests
    {
        private static void HostsChecks()
        {
            const string text = "# Комментарий\r\n 127.0.0.1\tONE two  # local\n\n# ::1 two\r" +
                "127.0.0.1 ONE.\r\n192.0.2.1 one\r\nbad name\r\n::1 localhost";
            foreach (var encoding in new Encoding[] { new UTF8Encoding(false), Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode })
            {
                var bytes = encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();
                var file = new HostsDocument(bytes);
                Check(file.Bytes().SequenceEqual(bytes) && file.Lines.Count == 8, "mixed endings round trip " + encoding.WebName);
            }
            var doc = new HostsDocument(Encoding.UTF8.GetBytes(text));
            var rows = doc.Analyze();
            Check(rows.Count == 6 && rows[0].Names.Length == 2 && rows[1].Disabled && rows[1].Number == 4,
                "distinguish comments and disabled IPv6, preserve aliases and line numbers");
            Check(rows[0].Issue.Contains("повтор") && rows[0].Issue.Contains("разные") && rows[4].Issue.Length != 0,
                "duplicate, conflict and malformed hosts entries retained");
            Check(rows.Last().Ip == "::1" && rows.Last().Issue == "", "valid IPv6 localhost");
            Check(!HostEntry.Parse("127.1 name", 1).Valid && !HostEntry.Parse("::1 bad/name", 1).Valid, "reject ambiguous hosts values");
            Check(HostEntry.Parse("0.0.0.0 пример.рф", 1).Valid && HostEntry.Parse("# plain comment", 1) == null,
                "hosts sinkhole, IDN and plain comments");
            Reject<InvalidDataException>(() => new HostsDocument(new byte[] { 0, 0, 0 }), "binary file blocked");
            doc.Toggle(1);
            Check(doc.Lines[1].Text.StartsWith(" #127.") && doc.Lines[1].End == "\n", "disable only selected line");
            doc.Toggle(1);
            Check(Encoding.UTF8.GetString(doc.Bytes()) == text, "toggle round trip preserves spacing");
            doc.Toggle(3);
            Check(!doc.Analyze()[1].Disabled, "enable original commented IPv6 rule");
            doc.Toggle(3);
            Check(doc.Text == text, "toggling an originally commented rule twice preserves hash position");
            var spaced = new HostsDocument(Encoding.UTF8.GetBytes(" \t#  \t127.0.0.1 one # note\r\n"));
            string original = spaced.Text;
            spaced.Toggle(0);
            spaced.Toggle(0);
            Check(spaced.Text == original, "preserve spaces and tabs around the hosts marker");
            spaced.Toggle(0);
            spaced.Lines[0].Text = "127.0.0.1 edited";
            spaced.Toggle(0);
            Check(spaced.Text == "#127.0.0.1 edited\r\n", "a new edit invalidates the remembered hosts marker");
            doc.Add("::1 new");
            Check(doc.Analyze().Last().Names.Single() == "new" && doc.Changes(text).Any(l => l.Contains("::1 new")),
                "append to unterminated line and preview");
            doc.Remove(1);
            Check(doc.Changes(text).Any(l => l.Contains("ONE two")), "deletion visible in diff");
            doc.SetText("# text\r\n::1 original\n");
            var editor = new HostsText(doc, 2);
            foreach (char c in "127.0.0.1 one\t# заметка") editor.Key(ConsoleKey.NoName, c, 5);
            editor.Key(ConsoleKey.Enter, '\r', 5);
            Check(doc.Analyze().Count == 2 && doc.Lines[1].End == "\r\n" && doc.Lines[2].End == "\n",
                "free editing and list use one draft, original endings retained");
            editor.Key(ConsoleKey.Backspace, '\b', 5);
            editor.Key(ConsoleKey.Home, '\0', 5);
            editor.Key(ConsoleKey.End, '\0', 5);
            editor.Key(ConsoleKey.Delete, '\0', 5);
            Check(doc.Lines.Count == 2 && editor.Column < doc.Lines[1].Text.Length + 1, "merge lines both directions");
            editor.Key(ConsoleKey.PageUp, '\0', 5);
            Check(editor.Row == 0 && editor.Column == 6, "page up clamps caret");
            editor.Key(ConsoleKey.PageDown, '\0', 5);
            Check(editor.Row == 1, "page down clamps caret");
            string prior = doc.Text;
            var standard = new HostsDocument(doc.Bytes());
            standard.Reset();
            Check(doc.Text == prior && standard.Analyze().All(row => row.Disabled) && standard.Text.Contains("::1"),
                "default draft has no active records and cancel preserves original");
            var reset = standard.Bytes();
            standard.Reset();
            Check(reset.SequenceEqual(standard.Bytes()), "repeat restore produces no further changes");
        }

        private static string HostsPermissions(string path)
        {
            const AccessControlSections rights = AccessControlSections.Access | AccessControlSections.Owner |
                AccessControlSections.Group;
            return File.GetAccessControl(path, rights).GetSecurityDescriptorSddlForm(rights);
        }

        // Report only flags and the positions of changed rules. No file data or account IDs.
        private static void ReportHostsPermissions(string before, string after)
        {
            var old = new RawSecurityDescriptor(before);
            var current = new RawSecurityDescriptor(after);
            Console.WriteLine("hosts ACL flags {0} -> {1}, same owner {2}, same group {3}",
                old.ControlFlags, current.ControlFlags, old.Owner == current.Owner, old.Group == current.Group);
            var a = old.DiscretionaryAcl;
            var b = current.DiscretionaryAcl;
            if (a == null || b == null) return;
            Console.WriteLine("hosts ACE count {0} -> {1}", a.Count, b.Count);
            for (int i = 0; i < Math.Max(a.Count, b.Count); ++i)
            {
                var left = i < a.Count ? a[i] as KnownAce : null;
                var right = i < b.Count ? b[i] as KnownAce : null;
                if (left != null && left.Equals(right)) continue;
                Console.WriteLine("hosts ACE {0}: {1} -> {2}, same trustee {3}", i, HostsRule(left), HostsRule(right),
                    left != null && right != null && left.SecurityIdentifier == right.SecurityIdentifier);
            }
        }

        private static string HostsRule(KnownAce ace)
        {
            return ace == null ? "-" : ace.AceType + " " + ace.AceFlags + " " + ace.AccessMask.ToString("X");
        }

        private static string SaveTestHosts(HostsFile file, string path, string before, Action flush)
        {
            try { return file.Save(flush); }
            catch (IOException)
            {
                Console.WriteLine("hosts backup verified {0}, temporary pending {1}",
                    file.Backup != null, file.Temporary != null);
                if (File.Exists(path)) ReportHostsPermissions(before, HostsPermissions(path));
                throw;
            }
        }

        private static void HostsProtectionChecks(string root)
        {
            string path = Path.Combine(root, "protected-hosts");
            File.WriteAllText(path, "# original");
            var file = HostsFile.Read(path);
            file.Draft.Add("::1 test");
            var acl = File.GetAccessControl(path);
            acl.SetAccessRuleProtection(!acl.AreAccessRulesProtected, true);
            File.SetAccessControl(path, acl);
            int calls = 0;
            Reject<IOException>(() => file.Save(() => ++calls), "external ACL change blocks hosts write");
            Check(file.Backup == null && file.Temporary == null && calls == 0 &&
                File.ReadAllText(path) == "# original", "no copy, replacement or flush on changed ACL");

            acl = File.GetAccessControl(path);
            acl.SetAccessRuleProtection(true, true);
            File.SetAccessControl(path, acl);
            string before = HostsPermissions(path);
            file = HostsFile.Read(path);
            file.Draft.Add("::1 test");
            SaveTestHosts(file, path, before, () => ++calls);
            Check(File.GetAccessControl(path).AreAccessRulesProtected && calls == 1 &&
                HostsFile.SameAfterReplace(before, HostsPermissions(path)) &&
                HostsFile.SameAfterReplace(HostsPermissions(file.Backup), before),
                "protected hosts and backup retain explicit rights without inheriting");
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, int share, IntPtr security,
            int creation, uint flags, IntPtr template);

        private static void HostsMetadataChecks(string root)
        {
            string path = Path.Combine(root, "streams-hosts");
            File.WriteAllText(path, "# original");
            var file = HostsFile.Read(path);
            file.Draft.Add("::1 test");
            int calls = 0;
            File.SetAttributes(path, FileAttributes.ReadOnly);
            try { Reject<IOException>(() => file.Save(() => ++calls), "legacy hosts with special attributes refused"); }
            finally { File.SetAttributes(path, FileAttributes.Archive); }
            const uint write = 0x40000000;
            const int createNew = 1;
            using (var stream = CreateFileW(path + ":marker", write, 0, IntPtr.Zero, createNew, 0, IntPtr.Zero))
            {
                if (stream.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            Reject<IOException>(() => file.Save(() => ++calls), "legacy hosts with extra stream refused");
            Check(file.Backup == null && file.Temporary == null && calls == 0 &&
                File.ReadAllText(path) == "# original", "hosts metadata refusal precedes backup and replacement");
        }

        private static void HostsFileChecks(string root)
        {
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            using (new FileTree.Parents(Path.Combine(windows, @"System32\drivers\etc\hosts"), true))
                Check(windows.Length > 0, "native hosts parents pinned without WOW64 redirection");
            const string initial = "O:SYG:SYD:(A;ID;FA;;;SY)";
            Check(HostsFile.LegacyInheritance(initial) &&
                !HostsFile.LegacyInheritance("O:SYG:SYD:AI(A;ID;FA;;;SY)") &&
                !HostsFile.LegacyInheritance("O:SYG:SYD:P(A;;FA;;;SY)"), "distinguish legacy inherited hosts ACL");
            Check(!HostsFile.SameAfterReplace(initial, "O:SYG:SYD:AI(A;;FA;;;SY)(A;ID;FA;;;SY)"),
                "explicit duplicate of an inherited rule is a real permission change");
            Check(HostsFile.SameAfterReplace(initial, "O:SYG:SYD:AI(A;ID;FA;;;SY)") &&
                !HostsFile.SameAfterReplace("O:SYG:SYD:AI(A;ID;FA;;;SY)", initial) &&
                !HostsFile.SameAfterReplace(initial, "O:SYG:BAD:AI(A;ID;FA;;;SY)"),
                "new copy may lack only AI, never change the group or lose AI after replace");
            Check(HostsFile.SameAfterReplace(initial, "O:SYG:SYD:AI(A;ID;FA;;;SY)") &&
                !HostsFile.SameAfterReplace(initial, "O:BAG:SYD:AI(A;ID;FA;;;SY)") &&
                !HostsFile.SameAfterReplace(initial, "O:SYG:SYD:PAI(A;ID;FA;;;SY)") &&
                !HostsFile.SameAfterReplace(initial, "O:SYG:SYD:AI(A;ID;FA;;;BA)"),
                "replace may add AI only, owner, DACL protection and ACEs remain exact");
            HostsProtectionChecks(root);
            string path = Path.Combine(root, "hosts");
            var bytes = Encoding.UTF8.GetBytes("# test\r\n127.0.0.1 test\r\n");
            File.WriteAllBytes(path, bytes);
            string permissions = HostsPermissions(path);
            var file = HostsFile.Read(path);
            int calls = 0;
            file.Save(() => ++calls);
            Check(!Directory.GetFiles(root, "hosts.bak-*").Any() && calls == 0, "unchanged hosts has no backup or flush");
            file.Draft.Toggle(1);
            string result = SaveTestHosts(file, path, permissions, () => ++calls);
            string backup = Directory.GetFiles(root, "hosts.bak-*").Single();
            Check(HostsFile.SameAfterReplace(HostsPermissions(backup), permissions),
                "hosts backup preserves owner, group and permissions");
            Check(HostsFile.SameAfterReplace(permissions, HostsPermissions(path)), "actual hosts ACL after Windows replace");
            if (HostsFile.LegacyInheritance(permissions))
            {
                Check(permissions == HostsPermissions(path), "legacy inheritance preserved without ACL merge");
                HostsMetadataChecks(root);
            }
            else Console.WriteLine("SKIP legacy ACL metadata tests require inherited rules without AI");
            Check(File.ReadAllBytes(backup).SequenceEqual(bytes) && calls == 1 && result.Contains(backup) &&
                File.ReadAllBytes(path).SequenceEqual(file.Draft.Bytes()), "verified backup, replace and flush");
            file = HostsFile.Read(path);
            file.Draft.Add("::1 test");
            File.WriteAllText(path, "# changed outside");
            Reject<IOException>(() => file.Save(() => ++calls), "external edit blocks hosts write");
            Check(File.ReadAllText(path) == "# changed outside" && calls == 1, "external edit intact");
        }
    }
}

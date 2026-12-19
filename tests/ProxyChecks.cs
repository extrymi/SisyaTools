using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;

namespace SisyaTools
{
    internal static partial class Tests
    {
        private static void ProxyChannelChecks(bool connect)
        {
            using (var self = Process.GetCurrentProcess())
            {
                var start = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
                    "--private-lan " + (connect ? self.Id.ToString() : "idle"))
                    { UseShellExecute = false };
                using (var worker = Process.Start(start))
                {
                    ProxyBridge.WaitForWorker(worker);
                    Check(worker.ExitCode == 0, connect ? "two LAN requests rejected by SID over the real launcher channel" :
                        "worker exits without opening LAN channel");
                }
            }
        }

        private static int ProxyChannelChild(string parent)
        {
            if (parent == "idle") return 0;
            if (!Int32.TryParse(parent, out ProxyBridge.Launcher) || ProxyBridge.Launcher <= 0) return 1;
            // A synthetic SID forces the pipe path without reading or changing the machine's LAN settings.
            for (int i = 0; i < 2; ++i)
            {
                try { ProxyBridge.Exchange("fixture-not-a-sid"); return 2; }
                catch (IOException ex)
                {
                    if (!ex.Message.Contains("Другой владелец процесса запуска")) throw;
                }
            }
            return 0;
        }

        private static void ProxyChecks()
        {
            Check(LanOptions.ValidLayout(), "WinINet pointer layout and union size");
            var old = new ProxySettings(15, "proxy.test:3128", "*.example;<local>", "https://pac.test/proxy.pac");
            var edit = new ProxyDraft();
            edit.Fields[3] = "0";
            var off = edit.Merge(old);
            Check(off.Flags == 13 && off.Server == old.Server && off.Summary.Contains("PAC") &&
                off.Summary.Contains("Автоопределение"), "manual off preserves server and PAC and discovery");
            edit.Fields[6] = "0";
            edit.Fields[7] = "localhost";
            Check(edit.Merge(old).Bypass == "localhost" && old.Bypass.Contains("<local>"), "bypass and exceptions edited independently");
            edit.Fields[3] = "1";
            edit.Fields[4] = "proxy2.test";
            foreach (string port in new[] { "0", "65536", "abc", "-1" })
            {
                edit.Fields[5] = port;
                Reject<InvalidOperationException>(() => edit.Merge(old), "invalid proxy port " + port);
            }
            edit.Fields[5] = "65535";
            Check(edit.Merge(old).Server == "proxy2.test:65535", "proxy port upper boundary");
            edit.Fields[2] = "https://user:pass@pac.test/";
            Reject<InvalidOperationException>(() => edit.Merge(old), "PAC credentials rejected");
            var user = new ProxyUser { Sid = "SID-A", Name = "test", Path = @"C:\Users\test", Before = old };
            var other = new ProxyUser { Sid = "SID-B", Name = user.Name, Path = user.Path, Before = old };
            Check(!user.Matches(other), "same name does not authorize another SID");
            other.Sid = user.Sid;
            other.Path += ".old";
            Check(!user.Matches(other), "changed profile path blocks proxy write");
            other.Path = user.Path;
            other.Before = off;
            Check(!user.Matches(other), "changed LAN configuration invalidates confirmation");
            Check(Menu.ProxyPreview(user, off).Any(row => row.Contains("PAC")) && user.Before.Same(old),
                "preview and cancel keep settings, show PAC remaining enabled");
            Check(user.Apply(old).Contains("Изменений нет"), "no-op skips system access");
            var profile = new Profile { Sid = user.Sid, Path = user.Path, Keys = ProfileKeys.Primary };
            Check(ProxyUser.Restriction(profile, false).Contains("вышел"), "unloaded hive skipped before any change");
            profile.Loaded = true;
            Check(ProxyUser.Restriction(profile, true) == null && ProxyUser.Restriction(null, false) != null,
                "existing profile required for LAN");
            var local = new Account { Sid = "S-1-5-21-1-2-3-1001", LocalOnly = true };
            Check(ProxyUser.Restriction(profile, true, local) == null, "eligible local LAN user");
            local.Service = true;
            Check(ProxyUser.Restriction(profile, true, local) != null, "service assignment blocks LAN even with a loaded profile");
            local.Service = false;
            local.NonUser = true;
            Check(ProxyUser.Restriction(profile, true, local) != null, "non-user account excluded from LAN");
            profile.Conflict = true;
            Check(ProxyUser.Restriction(profile, true) != null, "profile conflict blocks selection");
            other.Sid = "SID-B";
            other.Name = "two";
            other.Before = new ProxySettings(3, "other.test:80", "", "");
            var users = new[] { user, other };
            string[] common = ProxyBatch.Common(users);
            Check(common[0] == null && common[3] == "1" && common[5] == null, "mixed fields not populated from first user");
            edit = new ProxyDraft();
            edit.Fields[3] = "0";
            var batch = ProxyBatch.Prepare(new[] { user, user, other }, edit);
            Check(batch.Count == 2 && batch[1].Next.Flags == 1 && batch[1].Next.Server == "other.test:80" &&
                batch[0].Next.Same(off), "each SID merged independently, once");
            int calls = 0;
            var results = batch.Select(item => item.Run((u, next) => {
                ++calls;
                if (u == user) throw new UnauthorizedAccessException();
                return "OK";
            })).ToArray();
            Check(calls == 2 && results[0].Contains(user.Sid) && results[1].Contains("OK"), "LAN refusal does not block next SID");
            edit = new ProxyDraft();
            edit.Fields[1] = "1";
            batch = ProxyBatch.Prepare(users, edit);
            Check(batch[1].Skip != null && !batch[0].Changed, "missing PAC skips only affected user");
            Check(LanOptions.Changed(old, off).SequenceEqual(new[] { 1 }) && LanOptions.Changed(old, old).Length == 0,
                "changing only proxy flags does not rewrite server, bypass or PAC");
        }
    }
}

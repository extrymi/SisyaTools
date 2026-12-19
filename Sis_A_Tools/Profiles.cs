using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;

namespace SisyaTools
{
    [Flags]
    internal enum ProfileKeys { None = 0, Primary = 1, Backup = 2 }

    internal sealed class Profile
    {
        internal string Sid, Path;
        internal bool Loaded, Special, Conflict, RegistryOnly;
        internal ProfileKeys Keys;
        internal bool HasBackup { get { return (Keys & ProfileKeys.Backup) != 0; } }
        internal string Sources = "";
        internal bool MissingKey;
    }

    internal static class Profiles
    {
        internal const string ListKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";

        [DllImport("userenv.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern bool DeleteProfileW(string sid, string path, string computer);

        [DllImport("userenv.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern bool GetProfilesDirectoryW(StringBuilder path, ref int length);

        internal static string Root()
        {
            int length = 32768;
            var path = new StringBuilder(length);
            if (!GetProfilesDirectoryW(path, ref length)) throw new Win32Exception(Marshal.GetLastWin32Error());
            return path.ToString().TrimEnd('\\');
        }

        internal static RegistryKey Machine()
        {
            return RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,
                Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32);
        }

        internal static List<Profile> Read()
        {
            var list = new List<Profile>();
            const string query = "SELECT SID,LocalPath,Special,Loaded,RoamingConfigured,Status FROM Win32_UserProfile";
            using (var searcher = new ManagementObjectSearcher(query))
            {
                searcher.Options.Timeout = TimeSpan.FromSeconds(15);
                using (var results = searcher.Get())
                foreach (ManagementObject item in results)
                using (item)
                {
                    var p = new Profile {
                        Sid = (string)item["SID"], Path = (string)item["LocalPath"],
                        Loaded = !Object.Equals(item["Loaded"], false),
                        Special = !Object.Equals(item["Special"], false) || Object.Equals(item["RoamingConfigured"], true) ||
                            RoamingStatus(Convert.ToUInt32(item["Status"]))
                    };
                    if (String.IsNullOrWhiteSpace(p.Sid))
                        throw new InvalidOperationException("Windows вернула профиль без SID.");
                    AddWmi(list, p);
                }
            }

            // A missing WMI row is not evidence that the registry entry is gone.
            using (var machine = Machine())
            using (var key = machine.OpenSubKey(ListKey))
            {
                if (key == null) throw new InvalidOperationException("Нет списка профилей Windows.");
                var entries = new HashSet<string>(key.GetSubKeyNames(), StringComparer.OrdinalIgnoreCase);
                foreach (string entry in entries.Where(x => x.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)))
                {
                    string path;
                    bool busy, roaming;
                    using (var sub = key.OpenSubKey(entry))
                    {
                        if (sub == null) throw new InvalidOperationException("Список профилей изменился.");
                        path = sub.GetValue("ProfileImagePath") as string;
                        busy = !Object.Equals(sub.GetValue("RefCount", 0), 0);
                        roaming = !String.IsNullOrEmpty(sub.GetValue("CentralProfile") as string);
                    }
                    MergeRegistration(list, entry, path, busy, roaming);
                }
            }
            foreach (var p in list) p.MissingKey = p.Keys == ProfileKeys.None;
            return list;
        }

        // Win32_UserProfile.Status is a bit field. Roaming is independent of
        // RoamingConfigured (the owner's policy) and can coexist with other bits.
        internal static bool RoamingStatus(uint status) { return (status & 2) != 0; }

        // Fold only identical SID/path pairs. Keep independent evidence for
        // every other path so a conflict protects both directories.
        private static Profile Merge(List<Profile> list, string entry, string path, string source)
        {
            // A damaged record must remain visible and veto that SID, without
            // making every unrelated account and its editor inaccessible.
            path = (path ?? "").TrimEnd('\\');
            if (String.IsNullOrWhiteSpace(path)) path = "";
            string sid = entry.Split('.')[0].ToUpperInvariant();
            var sameSid = list.Where(x => Paths.Same(x.Sid, sid)).ToArray();
            var current = sameSid.FirstOrDefault(x => Paths.Same(x.Path, path));
            if (current == null)
            {
                current = new Profile { Sid = sid, Path = path, RegistryOnly = true };
                list.Add(current);
            }
            if (path.Length == 0 || sameSid.Any(p => !Paths.Same(p.Path, path)) ||
                (!Paths.Same(entry, sid) && !Paths.Same(entry, sid + ".bak")))
            {
                current.Conflict = true;
                foreach (var p in sameSid) p.Conflict = true;
            }
            current.Sources += (current.Sources.Length == 0 ? "" : " ; ") + source + " " + entry;
            return current;
        }

        internal static void AddWmi(List<Profile> list, Profile row)
        {
            var p = Merge(list, row.Sid, row.Path, "WMI");
            p.RegistryOnly = false;
            p.Loaded |= row.Loaded;
            p.Special |= row.Special;
            p.Sources += " loaded=" + row.Loaded + " special=" + row.Special;
        }

        internal static void MergeRegistration(List<Profile> list, string entry, string path, bool busy, bool roaming)
        {
            var p = Merge(list, entry, path, "ProfileList");
            bool backup = Paths.Same(entry, p.Sid + ".bak");
            if (backup) p.Keys |= ProfileKeys.Backup;
            else if (Paths.Same(entry, p.Sid)) p.Keys |= ProfileKeys.Primary;
            p.Special |= roaming;
            // WMI describes the primary. A busy backup must never be promoted.
            if (p.RegistryOnly || backup) p.Loaded |= busy;
            p.Sources += " refCountNonZero=" + busy + " roaming=" + roaming;
        }

        internal static HashSet<string> LoadedHives()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string key in Registry.Users.GetSubKeyNames())
                set.Add(key.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase)
                    ? key.Substring(0, key.Length - 8) : key);
            return set;
        }

        internal static void Delete(string sid, string path)
        {
            if (!DeleteProfileW(sid, path, null)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }
}

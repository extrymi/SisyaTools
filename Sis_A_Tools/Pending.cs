using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SisyaTools
{
    // One HKLM value per target. The key inherits the machine SOFTWARE ACL.
    // The fingerprint catches malformed or accidentally mixed records. It is not a signature.
    internal static class Pending
    {
        private const string Key = @"SOFTWARE\SisyaTools\PendingV1";

        internal static string KeyFor(Target t)
        {
            // Stable key across stages. V1 used this exact fingerprint.
            return Fingerprint(String.Join("\n", new[] { "1", t.Sid, t.Name, t.Path, t.Stamp }));
        }

        private static string SingleLine(string s)
        {
            s = (s ?? "").Replace('\0', ' ').Replace('\r', ' ').Replace('\n', ' ');
            return s.Length <= 300 ? s : s.Substring(0, 300);
        }

        internal static string Encode(Target t)
        {
            string body = String.Join("\n", new[] { "3", t.Sid, t.Name, t.Path, t.Stamp,
                t.Volume, t.Inventory, SingleLine(t.Stage), SingleLine(t.Reason),
                t.FolderOnly ? "folder" : t.FromCreation ? "create" : t.Orphan ? "old" : "normal",
                String.Join(",", t.Related) });
            return body + "\n" + Fingerprint(body);
        }

        internal static string Fingerprint(string value)
        {
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.Unicode.GetBytes(value))).Replace("-", "");
        }

        private static bool ValidSid(string sid)
        {
            return Regex.IsMatch(sid, @"^S-1-5-21-[0-9]+-[0-9]+-[0-9]+-[1-9][0-9]{3,9}$");
        }

        internal static Target Decode(string key, string value)
        {
            if (value == null || value.Length > 34500)
                throw new InvalidDataException("Запись повтора повреждена.");
            string[] fields = value.Split('\n');
            bool legacy = fields.Length == 5 && fields[0] == "1";
            bool v2 = fields.Length == 10 && fields[0] == "2";
            bool v3 = fields.Length == 12 && fields[0] == "3";
            if (!legacy && ((!v2 && !v3) ||
                Fingerprint(value.Substring(0, value.LastIndexOf('\n'))) != fields[fields.Length - 1]))
                throw new InvalidDataException("Неизвестный формат или повреждённая запись.");
            var t = new Target { Key = key, Sid = fields[1], Name = fields[2], Path = fields[3],
                Stamp = fields[4], Retry = true, Saved = true };
            if (KeyFor(t) != key) throw new InvalidDataException("Не совпадает идентификатор задания.");
            if (!legacy)
            {
                t.Volume = fields[5];
                t.Inventory = fields[6];
                t.Stage = fields[7];
                t.Reason = fields[8];
            }
            else t.Reason = "Задание старой версии. Для повтора с путём нужна новая проверка.";
            if (v3)
            {
                if (fields[9] != "old" && fields[9] != "normal" && fields[9] != "folder" && fields[9] != "create")
                    throw new InvalidDataException("Неверный тип задания.");
                t.Orphan = fields[9] != "normal";
                // Earlier builds saved the unregistered-folder case as an old profile.
                t.FolderOnly = fields[9] == "folder" || (t.Orphan && t.Name == CreationProfile.FolderLabel);
                t.FromCreation = fields[9] == "create" || t.FolderOnly;
                if (fields[10] != "") t.Related = fields[10].Split(',');
                if (((t.Orphan || t.Related.Length != 0) && (t.IsFileJob || t.Path.Length == 0)) ||
                    (t.FolderOnly && (t.Related.Length != 0 || t.Stamp.Length == 0)) ||
                    t.Related.Distinct().Count() != t.Related.Length ||
                    t.Related.Any(s => s == t.Sid || !ValidSid(s)))
                    throw new InvalidDataException("Некорректный набор старых профилей.");
            }
            if (t.Path.Length > 0 && t.Path != Paths.Parse(t.Path)) throw new InvalidDataException("Неверный путь.");
            if (t.Stamp.Length > 0 && !Regex.IsMatch(t.Stamp, @"^[FD]-[0-9A-F]{8}-[0-9A-F]{16}-[0-9A-F]{16}$"))
                throw new InvalidDataException("Неверный идентификатор.");
            if (t.IsFileJob)
            {
                if (t.Name != "" || t.Path == "" || t.Stamp == "") throw new InvalidDataException("Неполная запись файла.");
            }
            else if (!ValidSid(t.Sid) ||
                t.Name.Length == 0 || t.Name.Length > 256 || t.Name.IndexOfAny(new[] {'\r','\0','\\','/'}) >= 0 ||
                (t.Stamp.Length > 0 && (t.Path.Length == 0 || !t.Stamp.StartsWith("D-"))))
                throw new InvalidDataException("Неверная запись профиля.");
            return t;
        }

        internal static List<Target> Read(Action<string> warn)
        {
            var list = new List<Target>();
            using (var machine = Profiles.Machine())
            using (var sub = machine.OpenSubKey(Key))
            {
                if (sub == null) return list;
                foreach (string key in sub.GetValueNames())
                {
                    try { list.Add(Decode(key, sub.GetValue(key, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string)); }
                    catch (Exception ex)
                    {
                        warn("Не удалось прочитать запись. Её можно убрать через Del.");
                        list.Add(new Target { Key = key, Invalid = true, Reason = ex.Message });
                    }
                }
            }
            return list;
        }

        internal static void Save(Target t)
        {
            string value = Encode(t);
            t.Key = KeyFor(t);
            Decode(t.Key, value);
            using (var machine = Profiles.Machine())
            using (var sub = machine.CreateSubKey(Key))
            {
                if (sub == null) throw new IOException("Не удалось сохранить задание на этом ПК.");
                sub.SetValue(t.Key, value, RegistryValueKind.String);
                if (sub.GetValue(t.Key) as string != value) throw new IOException("Не удалось проверить сохранённую запись.");
            }
            t.Saved = true;
        }

        internal static void Forget(string key)
        {
            using (var machine = Profiles.Machine())
            using (var sub = machine.OpenSubKey(Key, true))
                if (sub != null) sub.DeleteValue(key, false);
        }
    }
}

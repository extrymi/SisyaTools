using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace SisyaTools
{
    // Only an orphan's sole remaining SID.bak can become SID. Nothing is
    // overwritten or cut out of ProfileList. Windows removes the profile.
    internal static class ProfileBackup
    {
        private const string Archives = @"SOFTWARE\SisyaTools\ProfileBackups";

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int RegRenameKey(SafeRegistryHandle parent, string oldName, string newName);

        internal static void Promote(Target item, Action recheck)
        {
            using (var machine = Profiles.Machine())
            using (var list = machine.OpenSubKey(Profiles.ListKey, true))
            using (var archives = machine.CreateSubKey(Archives))
                ArchiveAndRename(list, archives, item.Sid, item.Path, recheck);
        }

        private static void VerifyKey(RegistryKey key, string path)
        {
            if (key == null || !Paths.Same((key.GetValue("ProfileImagePath") as string ?? "").TrimEnd('\\'), path) ||
                !Object.Equals(key.GetValue("RefCount", 0), 0) ||
                !String.IsNullOrEmpty(key.GetValue("CentralProfile") as string))
                throw new InvalidOperationException("Резервная запись изменилась, занята или относится к перемещаемому профилю.");
        }

        private static void VerifyOnlyBackup(RegistryKey list, string sid, string path)
        {
            var entries = list.GetSubKeyNames().Where(n => Paths.Same(n, sid) ||
                n.StartsWith(sid + ".", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (entries.Length != 1 || !Paths.Same(entries[0], sid + ".bak"))
                throw new InvalidOperationException("Состав записей ProfileList изменился. Обновите список.");
            using (var backup = list.OpenSubKey(sid + ".bak")) VerifyKey(backup, path);
        }

        // Copy metadata only. The new archive inherits its own protection.
        // Keep REG_EXPAND_SZ raw and verify types and contents, including arrays.
        private static void CopyOrCheck(RegistryKey source, RegistryKey copy, bool write)
        {
            if (source == null || copy == null)
                throw new IOException("Исходный ключ или копия .bak недоступны.");
            foreach (string valueName in source.GetValueNames())
            {
                var kind = source.GetValueKind(valueName);
                object value = source.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (kind == RegistryValueKind.Unknown || value == null)
                    throw new IOException("Не удалось прочитать значение .bak. Оригинал сохранён.");
                if (write) copy.SetValue(valueName, value, kind);
                object saved = copy.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (saved == null || copy.GetValueKind(valueName) != kind ||
                    !System.Collections.StructuralComparisons.StructuralEqualityComparer.Equals(value, saved))
                    throw new IOException("Не совпадают значения .bak и копии. Переименование отменено.");
            }
            foreach (string child in source.GetSubKeyNames())
            using (var from = source.OpenSubKey(child))
            using (var to = write ? copy.CreateSubKey(child) : copy.OpenSubKey(child))
                CopyOrCheck(from, to, write);
            if (copy.ValueCount != source.ValueCount || copy.SubKeyCount != source.SubKeyCount)
                throw new IOException("Состав .bak изменился. Оригинал сохранён.");
        }

        // Separate handles allow testing native calls in a disposable registry
        // subtree without changing the runner's ProfileList.
        internal static void ArchiveAndRename(RegistryKey list, RegistryKey archives,
            string sid, string path, Action recheck)
        {
            if (list == null || archives == null || new SecurityIdentifier(sid).Value != sid ||
                !sid.StartsWith("S-1-5-21-", StringComparison.Ordinal) || path != Paths.Parse(path))
                throw new InvalidOperationException("Не подтверждены ключи реестра, SID или путь профиля.");
            recheck();
            VerifyOnlyBackup(list, sid, path);
            string name = sid + ".bak-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N");
            using (var source = list.OpenSubKey(sid + ".bak"))
            using (var copy = archives.CreateSubKey(name))
            {
                VerifyKey(source, path);
                if (copy == null || copy.ValueCount != 0 || copy.SubKeyCount != 0)
                    throw new IOException("Недоступен новый ключ для копии .bak.");
                ErrorLog.Note("Копирование параметров .bak | " + source.Name);
                CopyOrCheck(source, copy, true);
                copy.Flush();
                VerifyKey(copy, path);
                ErrorLog.Note("Копия .bak | " + copy.Name);
            }
            recheck();
            VerifyOnlyBackup(list, sid, path);
            using (var source = list.OpenSubKey(sid + ".bak"))
            using (var copy = archives.OpenSubKey(name))
                CopyOrCheck(source, copy, false);
            int result = RegRenameKey(list.Handle, sid + ".bak", sid);
            ErrorLog.Note("RegRenameKey | " + sid + ".bak | код=" + result);
            if (result != 0) throw new Win32Exception(result, "RegRenameKey " + sid + ".bak: " +
                new Win32Exception(result).Message);
            using (var primary = list.OpenSubKey(sid)) VerifyKey(primary, path);
        }
    }
}

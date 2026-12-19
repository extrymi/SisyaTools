using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace SisyaTools
{
    internal static class Paths
    {
        internal static bool Same(string a, string b)
        {
            return String.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool Contains(string root, string item)
        {
            return Same(root, item) || item.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool Overlap(string a, string b)
        {
            return Contains(a, b) || Contains(b, a);
        }

        internal static void ProtectHome(string path, string name, string home, bool protectContents)
        {
            if (String.IsNullOrWhiteSpace(home)) return;
            home = home.Replace('/', '\\');
            if (home.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                home = @"\\" + home.Substring(8);
            if (home.StartsWith(@"\\?\", StringComparison.Ordinal) || home.StartsWith(@"\\.\", StringComparison.Ordinal))
                home = home.Substring(4);
            else if (home.StartsWith(@"\\", StringComparison.Ordinal))
            {
                int end = home.IndexOf('\\', 2);
                string server = end < 0 ? "" : home.Substring(2, end - 2);
                if (!Same(server, Environment.MachineName) && !Same(server, "localhost") && server != "127.0.0.1")
                    return;
                string share = home.Substring(end + 1);
                if (share.Length >= 2 && share[1] == '$' && (share.Length == 2 || share[2] == '\\'))
                    home = share[0] + ":" + (share.Length == 2 ? @"\" : share.Substring(2));
            }
            if (home.IndexOf('%') >= 0 || home.Length < 3 || home[1] != ':' || home[2] != '\\')
                throw new InvalidOperationException("Не удалось проверить домашнюю папку учётки " + name);
            string directory = Path.GetFullPath(home).TrimEnd('\\');
            if (Contains(path, directory) || (protectContents && Contains(directory, path)))
                throw new InvalidOperationException("Путь используется как домашняя папка учётки " + name);
        }

        internal static bool ValidPart(string part)
        {
            if (part.Length == 0 || part.Length > 255 || part.EndsWith(".") || part.EndsWith(" ")) return false;
            if (part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                part.Any(c => Char.IsControl(c) || Char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
                return false;
            string stem = part.Split('.')[0].TrimEnd();
            return !Regex.IsMatch(stem, @"^(CON|NUL|AUX|PRN|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        internal static string Parse(string input)
        {
            string path = input ?? "";
            if (path.Length >= 2 && path[0] == '"' && path[path.Length - 1] == '"')
                path = path.Substring(1, path.Length - 2);
            if (path.EndsWith("\\")) path = path.Substring(0, path.Length - 1);
            if (path.Length > 32000 || !Regex.IsMatch(path, @"^[A-Za-z]:\\.") ||
                !path.Substring(3).Split('\\').All(ValidPart))
                throw new InvalidOperationException(@"Укажите полный путь вида D:\Папка\Файл без масок, точек перехода и сетевых адресов.");
            return Char.ToUpperInvariant(path[0]) + path.Substring(1);
        }

        internal static void Protect(string path, IEnumerable<string> reserved, string root, string exe,
                                         IEnumerable<Profile> profiles, string allowedSid)
        {
            if (Contains(path, root) || Contains(path, exe) ||
                reserved.Any(r => !String.IsNullOrEmpty(r) && Overlap(path, r)))
                throw new InvalidOperationException("Системная папка или каталог программы защищён.");
            if (allowedSid != null && !Same(path.Substring(0, path.LastIndexOf('\\')), root))
                throw new InvalidOperationException("Профиль вне штатной папки профилей. Требуется проверка.");
            foreach (Profile p in profiles)
            {
                if (allowedSid != null && p.Sid == allowedSid)
                {
                    if (p.Conflict || p.Special || !Same(p.Path, path))
                        throw new InvalidOperationException("Нельзя однозначно определить папку профиля.");
                    continue;
                }
                if (Contains(path, p.Path) || ((allowedSid != null || p.Special || p.Conflict || p.RegistryOnly) && Contains(p.Path, path)))
                    throw new InvalidOperationException("Путь затрагивает профиль Windows " + p.Path + " (" + p.Sid + "). Проверьте раздел Старые профили.");
            }
        }

        internal static void Check(string path, List<Profile> profiles, string allowedSid)
        {
            if (path != Parse(path)) throw new InvalidOperationException("Путь изменился.");
            var drive = new DriveInfo(path.Substring(0, 3));
            if (drive.DriveType != DriveType.Fixed || !drive.IsReady || !Same(drive.DriveFormat, "NTFS"))
                throw new InvalidOperationException("Нужен локальный диск NTFS.");
            string root = Profiles.Root();
            var dirs = new List<string> {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                root + @"\Default", root + @"\Default User", root + @"\Public", root + @"\All Users"
            };
            foreach (string part in new[] { "Windows", "Windows.old", "System Volume Information", "Recovery",
                "$Recycle.Bin", "EFI", "Boot", "Program Files", "Program Files (x86)", "ProgramData",
                "pagefile.sys", "swapfile.sys", "hiberfil.sys", "bootmgr", "Documents and Settings" })
                dirs.Add(path.Substring(0, 3) + part);
            Protect(path, dirs, root, Assembly.GetExecutingAssembly().Location, profiles, allowedSid);
        }
    }
}

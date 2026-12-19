using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SisyaTools
{
    // All callers pass paths checked by Paths.Check. Keep ancestors open without
    // FILE_SHARE_DELETE so they cannot be renamed during the walk.
    internal static class FileTree
    {
        private const string Prefix = @"\\?\";
        private const uint ListDirectory = 1, DeleteAccess = 0x10000, WriteAttributes = 0x100;
        private const uint BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;

        [StructLayout(LayoutKind.Sequential)]
        private struct Info
        {
            public FileAttributes Attributes;
            public uint CreatedLow, CreatedHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
            public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
            public string Stamp
            {
                get
                {
                    if ((IndexHigh | IndexLow) == 0) throw new IOException("Недоступен идентификатор файла.");
                    return String.Format("{0}-{1:X8}-{2:X8}{3:X8}-{4:X8}{5:X8}",
                        (Attributes & FileAttributes.Directory) != 0 ? "D" : "F",
                        Volume, IndexHigh, IndexLow, CreatedHigh, CreatedLow);
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BasicInfo
        {
            public long Created, Access, Written, Changed;
            public FileAttributes Attributes;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct FindData
        {
            public uint Attributes, CreatedLow, CreatedHigh, AccessLow, AccessHigh;
            public uint WriteLow, WriteHigh, SizeHigh, SizeLow, Reserved0, Reserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string ShortName;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, int share, IntPtr security,
            int creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle h, out Info info);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder path, int length, int options);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle h, int kind, ref byte delete, int size);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle h, int kind, ref BasicInfo basic, int size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr FindFirstFileW(string path, out FindData item);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern bool FindNextFileW(IntPtr cursor, out FindData item);
        [DllImport("kernel32.dll")]
        private static extern bool FindClose(IntPtr cursor);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern bool GetVolumeNameForVolumeMountPointW(string root, StringBuilder volume, int length);

        internal static string Volume(string path)
        {
            string root = path.Substring(0, 3);
            var volume = new StringBuilder(128);
            if (!GetVolumeNameForVolumeMountPointW(root, volume, volume.Capacity))
                throw Error(Marshal.GetLastWin32Error(), root);
            return volume.ToString();
        }

        // Only a failed attempt to open a name can establish absence. Errors
        // resolving a handle or reading attributes describe an unknown state.
        private sealed class Missing : Win32Exception
        {
            internal Missing(int code, string path) : base(code, path + " - путь отсутствует.") { }
        }

        private static Win32Exception Error(int code, string path)
        {
            return new Win32Exception(code, path + " - " + new Win32Exception(code).Message + " (" + code + ")");
        }

        private static SafeFileHandle Open(string path, uint access, out Info info, int share = 3, int creation = 3,
            string nativeAlias = null)
        {
            var h = CreateFileW(Prefix + (nativeAlias ?? path), access, share, IntPtr.Zero, creation,
                BackupSemantics | OpenReparsePoint, IntPtr.Zero);
            try
            {
                if (h.IsInvalid)
                {
                    int openError = Marshal.GetLastWin32Error();
                    if (openError == 2 || openError == 3) throw new Missing(openError, path);
                    throw Error(openError, path);
                }
                if (!GetFileInformationByHandle(h, out info))
                    throw Error(Marshal.GetLastWin32Error(), path);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Пропущена ссылка или точка подключения: " + path);
                var actual = new StringBuilder(path.Length + 8);
                uint length = GetFinalPathNameByHandleW(h, actual, actual.Capacity, 0);
                if (length == 0) throw Error(Marshal.GetLastWin32Error(), path);
                if (length >= actual.Capacity || !Paths.Same(actual.ToString(), Prefix + path))
                    throw new IOException("Путь перенаправлен или сокращён: " + path);
                return h;
            }
            catch { h.Dispose(); throw; }
        }

        // The hosts editor also pins every parent through the final replacement.
        internal static FileStream OpenSingleFile(string path, out string stamp)
        {
            Info info;
            const uint genericRead = 0x80000000;
            var handle = Open(path, genericRead, out info, (int)FileShare.Read);
            try
            {
                if (info.Links != 1 || (info.Attributes & FileAttributes.Directory) != 0)
                    throw new IOException("Ожидался обычный файл без дополнительных ссылок.");
                stamp = info.Stamp;
                return new FileStream(handle, FileAccess.Read);
            }
            catch { handle.Dispose(); throw; }
        }

        // Open the log by handle, without truncating it or following a link.
        // This path is also used on removable FAT/exFAT media.
        internal static void AppendLog(string path, string line)
        {
            if (path.Length < 4 || path[1] != ':' || path[2] != '\\')
                throw new IOException("Журналу нужен локальный путь.");
            var drive = new DriveInfo(path.Substring(0, 3));
            if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable)
                throw new IOException("Журнал доступен только на локальном носителе.");
            Info info;
            using (new Parents(path))
            using (var h = Open(path, 0xC0000000, out info, 1, 4)) // read/write, OPEN_ALWAYS
            {
                if (info.Links != 1 || (info.Attributes & FileAttributes.Directory) != 0)
                    throw new IOException("Нельзя записать журнал в ссылку или каталог.");
                using (var file = new FileStream(h, FileAccess.ReadWrite))
                {
                    byte[] signature = Encoding.UTF8.GetBytes("\uFEFFSisyaTools\r\n");
                    if (file.Length == 0) file.Write(signature, 0, signature.Length);
                    else
                    {
                        byte[] header = new byte[signature.Length];
                        if (file.Read(header, 0, header.Length) != header.Length || !signature.SequenceEqual(header))
                            throw new IOException("Имя журнала уже занято другим файлом.");
                        file.Seek(0, SeekOrigin.End);
                    }
                    byte[] entry = Encoding.UTF8.GetBytes(line + "\r\n");
                    file.Write(entry, 0, entry.Length);
                    file.Flush();
                }
            }
        }

        internal sealed class Parents : IDisposable
        {
            private readonly List<SafeFileHandle> handles = new List<SafeFileHandle>();

            internal Parents(string path, bool systemHosts = false)
            {
                try
                {
                    // WOW64 exempts drivers\etc, but not the System32 and drivers handles
                    // we pin first. Open via Sysnative and still verify the real path.
                    string windows = systemHosts && Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess
                        ? Environment.GetFolderPath(Environment.SpecialFolder.Windows) : null;
                    for (int end = path.IndexOf('\\', 3); end >= 0; end = path.IndexOf('\\', end + 1))
                    {
                        Info parent;
                        string folder = path.Substring(0, end);
                        string alias = null;
                        if (windows != null && folder == windows + @"\System32") alias = windows + @"\Sysnative";
                        if (windows != null && folder == windows + @"\System32\drivers") alias = windows + @"\Sysnative\drivers";
                        handles.Add(Open(folder, ListDirectory, out parent, nativeAlias: alias));
                        if ((parent.Attributes & FileAttributes.Directory) == 0)
                            throw new IOException("Часть пути не является папкой.");
                    }
                }
                catch { Dispose(); throw; }
            }

            public void Dispose()
            {
                for (int i = handles.Count - 1; i >= 0; --i) handles[i].Dispose();
                handles.Clear();
            }
        }

        // Only a confirmed absence counts. A sharing violation or denied access
        // must never be treated like File.Exists returning false.
        internal static string Identify(string path)
        {
            try
            {
                Info info;
                using (new Parents(path))
                using (Open(path, 0, out info)) return info.Stamp;
            }
            catch (Missing) { return ""; }
        }

        // Only build a manifest for interrupted recursive operations. The
        // digest fits in the pending record regardless of the number of files.
        internal static string Inventory(string path, string expected)
        {
            using (new Parents(path))
            using (var hash = SHA256.Create())
            {
                Digest(path, expected, 0, hash);
                hash.TransformFinalBlock(new byte[0], 0, 0);
                return BitConverter.ToString(hash.Hash).Replace("-", "");
            }
        }

        private static void Digest(string path, string expected, int depth, HashAlgorithm hash)
        {
            if (depth > 256 || path.Length > 32760) throw new IOException("Слишком глубокий путь: " + path);
            Info info;
            using (Open(path, 0, out info))
            {
                if (expected != null && expected != info.Stamp) throw new IOException("Объект заменён.");
                bool directory = (info.Attributes & FileAttributes.Directory) != 0;
                string fileData = directory ? "" : String.Format("{0:X8}{1:X8}{2:X8}{3:X8}",
                    info.SizeHigh, info.SizeLow, info.WriteHigh, info.WriteLow);
                byte[] bytes = Encoding.Unicode.GetBytes(path + "\0" + info.Stamp + fileData + "\0");
                hash.TransformBlock(bytes, 0, bytes.Length, bytes, 0);
                if (!directory) return;
                // A zero-access metadata handle does not prevent a directory
                // rename. Pin the verified directory while scanning its children.
                Info pinned;
                using (Open(path, ListDirectory, out pinned))
                {
                    if (pinned.Stamp != info.Stamp) throw new IOException("Папка заменена: " + path);
                    foreach (string part in Children(path).OrderBy(n => n, StringComparer.Ordinal))
                    {
                        if (!Paths.ValidPart(part)) throw new IOException("Неоднозначное имя в " + path);
                        Digest(path + "\\" + part, null, depth + 1, hash);
                    }
                }
            }
        }

        private static IEnumerable<string> Children(string path)
        {
            FindData item;
            IntPtr cursor = FindFirstFileW(Prefix + path + @"\*", out item);
            if (cursor == new IntPtr(-1))
            {
                int code = Marshal.GetLastWin32Error();
                if (code == 2) yield break;
                throw Error(code, path);
            }
            try
            {
                do
                {
                    if (item.Name != "." && item.Name != "..") yield return item.Name;
                } while (FindNextFileW(cursor, out item));
                int code = Marshal.GetLastWin32Error();
                if (code != 18) throw Error(code, path);
            }
            finally { FindClose(cursor); }
        }

        private static void Mark(SafeFileHandle h, Info info, string path)
        {
            byte yes = 1;
            if (SetFileInformationByHandle(h, 4, ref yes, 1)) return;
            int code = Marshal.GetLastWin32Error();
            if ((info.Attributes & FileAttributes.ReadOnly) == 0 || info.Links != 1)
                throw Error(code, path);

            // Never change a hard-linked file's attributes through another name.
            Info again;
            using (var attr = Open(path, WriteAttributes, out again, 7))
            {
                if (info.Stamp != again.Stamp || again.Links != 1) throw new IOException("Файл изменился: " + path);
                BasicInfo basic = new BasicInfo { Attributes = again.Attributes & ~FileAttributes.ReadOnly };
                if (basic.Attributes == 0) basic.Attributes = FileAttributes.Normal;
                int size = Marshal.SizeOf(typeof(BasicInfo));
                if (!SetFileInformationByHandle(attr, 0, ref basic, size))
                    throw Error(Marshal.GetLastWin32Error(), path);
                if (SetFileInformationByHandle(h, 4, ref yes, 1)) return;
                int failed = Marshal.GetLastWin32Error();
                basic.Attributes = again.Attributes;
                if (!SetFileInformationByHandle(attr, 0, ref basic, size))
                    throw new IOException("Удаление не выполнено, не удалось вернуть атрибуты: " + path);
                throw Error(failed, path);
            }
        }

        internal sealed class BusyItems : IOException
        {
            internal BusyItems(string message, Exception cause) : base(message, cause) { }
        }

        private sealed class Failures
        {
            private int count, retries;
            private bool busy;
            private Exception cause;
            internal bool Retry(Win32Exception error)
            {
                if (error.NativeErrorCode != 32 && error.NativeErrorCode != 33) return false;
                if (retries >= 2) return false;
                ErrorLog.Note("Повтор из-за блокировки | " + ErrorLog.Describe(error));
                Thread.Sleep(150 * ++retries);
                return true;
            }
            private readonly List<string> examples = new List<string>();
            internal void Add(Exception error)
            {
                ++count;
                if (cause == null) cause = error;
                var native = error as Win32Exception;
                if (native != null && (native.NativeErrorCode == 32 || native.NativeErrorCode == 33 ||
                    native.NativeErrorCode == 145)) busy = true;
                if (count <= 40) ErrorLog.Note("Ошибка обхода #" + count + " | " + ErrorLog.Describe(error));
                if (examples.Count < 3) examples.Add(error.Message);
            }
            internal int Count { get { return count; } }
            internal int Files, Directories;
            internal IOException Report()
            {
                string message = "Ошибок при обходе: " + count + "\n" + String.Join("\n", examples);
                return busy ? new BusyItems(message, cause) : new IOException(message, cause);
            }
        }

        private static void Walk(string path, string expected, int depth, Failures failures)
        {
            if (depth > 256 || path.Length > 32760) throw new IOException("Слишком глубокий путь: " + path);
            Info info;
            using (var h = Open(path, DeleteAccess, out info))
            {
                if (expected != null && expected != info.Stamp)
                    throw new IOException("Объект заменён. Удаление отменено: " + path);
                if ((info.Attributes & FileAttributes.Directory) != 0)
                {
                    int before = failures.Count;
                    foreach (string part in Children(path))
                    {
                        try
                        {
                            if (!Paths.ValidPart(part)) throw new IOException("Неоднозначное имя в " + path);
                            for (;;)
                            {
                                try { Walk(path + "\\" + part, null, depth + 1, failures); break; }
                                catch (Win32Exception error) { if (!failures.Retry(error)) throw; }
                            }
                        }
                        catch (Missing) { continue; }
                        catch (Win32Exception ex) { failures.Add(ex); }
                        catch (IOException ex) { failures.Add(ex); }
                    }
                    if (failures.Count != before) return;
                }
                Mark(h, info, path);
                if ((info.Attributes & FileAttributes.Directory) == 0) ++failures.Files;
                else ++failures.Directories;
            }
        }

        internal static void Remove(string path, string expected)
        {
            if (String.IsNullOrEmpty(expected)) throw new IOException("Нет идентификатора объекта.");
            using (new Parents(path))
            for (int attempt = 0; ; ++attempt)
            {
                try
                {
                    var failures = new Failures();
                    try { Walk(path, expected, 0, failures); }
                    finally
                    {
                        ErrorLog.Note("Обход | попытка=" + (attempt + 1) + " отмечено файлов=" + failures.Files +
                            " папок=" + failures.Directories + " ошибок внутри=" + failures.Count);
                    }
                    if (failures.Count > 0) throw failures.Report();
                    if (Identify(path) != "") throw new IOException("Путь остался занят: " + path);
                    return;
                }
                catch (Win32Exception ex)
                {
                    int code = ex.NativeErrorCode;
                    if (ex is Missing && Identify(path) == "") return;
                    if (attempt >= 2 || (code != 32 && code != 33)) throw;
                    ErrorLog.Note("Повтор обхода | " + ErrorLog.Describe(ex));
                    Thread.Sleep(150 * (attempt + 1));
                }
            }
        }
    }
}

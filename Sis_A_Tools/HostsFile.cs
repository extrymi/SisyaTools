using Microsoft.Win32.SafeHandles;
using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace SisyaTools
{
    internal sealed class HostsFile
    {
        private const AccessControlSections Rights = AccessControlSections.Access | AccessControlSections.Owner |
            AccessControlSections.Group;
        private const int Limit = 4 * 1024 * 1024;
        private string path, stamp, security;
        private bool systemHosts;
        private byte[] original;
        internal string OriginalText { get; private set; }
        internal HostsDocument Draft { get; private set; }
        internal string Backup { get; private set; }
        internal string Temporary { get; private set; }
        internal bool Changed { get { return Draft.Text != OriginalText; } }

        internal static HostsFile OpenSystem()
        {
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (String.IsNullOrEmpty(windows)) throw new IOException("Каталог Windows не найден.");
            return Read(Path.Combine(windows, @"System32\drivers\etc\hosts"), true);
        }

        internal static HostsFile Read(string path)
        {
            return Read(path, false);
        }

        private static HostsFile Read(string path, bool systemHosts)
        {
            var file = new HostsFile { path = path, systemHosts = systemHosts };
            using (new FileTree.Parents(path, systemHosts))
            using (var stream = FileTree.OpenSingleFile(path, out file.stamp))
            {
                file.original = Contents(stream);
                file.security = Permissions(path);
            }
            file.Draft = new HostsDocument(file.original);
            file.OriginalText = file.Draft.Text;
            return file;
        }

        private static string Permissions(string file)
        {
            return File.GetAccessControl(file, Rights).GetSecurityDescriptorSddlForm(Rights);
        }

        private static byte[] Contents(FileStream input)
        {
            if (input.Length > Limit) throw new IOException("Файл hosts больше 4 МиБ. Редактор не будет его менять.");
            using (var memory = new MemoryStream())
            {
                input.CopyTo(memory);
                return memory.ToArray();
            }
        }

        // CreateNew can omit SE_DACL_AUTO_INHERITED and ReplaceFile can add it.
        // Only allow this one directional change. Preserve every ACE and protection flag.
        internal static bool SameAfterReplace(string before, string after)
        {
            if (before == after) return true;
            var descriptor = new RawSecurityDescriptor(before);
            descriptor.SetFlags(descriptor.ControlFlags | ControlFlags.DiscretionaryAclAutoInherited);
            return descriptor.GetSddlForm(Rights) == after;
        }

        // On Server 2022 ReplaceFile can turn inherited rules into explicit copies
        // and inherit the same rules again if the original DACL lacks the AI flag.
        internal static bool LegacyInheritance(string permissions)
        {
            var descriptor = new RawSecurityDescriptor(permissions);
            return (descriptor.ControlFlags & ControlFlags.DiscretionaryAclAutoInherited) == 0 &&
                descriptor.DiscretionaryAcl != null &&
                descriptor.DiscretionaryAcl.Cast<GenericAce>().Any(rule => rule.IsInherited);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern bool MoveFileExW(string source, string destination, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, IntPtr data, int length);

        // A rename keeps the verified temporary file's DACL but does not merge
        // the original file's other streams or special attributes.
        private static void CheckPlainFile(string file, FileStream input)
        {
            const FileAttributes ordinary = FileAttributes.Normal | FileAttributes.Archive;
            if ((File.GetAttributes(file) & ~ordinary) != 0)
                throw new IOException("У hosts особые атрибуты. Безопасная замена невозможна.");
            // FILE_STREAM_INFO needs 8-byte alignment even in an x86 process.
            const int fileStreamInfo = 7, capacity = 4096;
            IntPtr streams = Marshal.AllocHGlobal(capacity);
            try
            {
                if (!GetFileInformationByHandleEx(input.SafeFileHandle, fileStreamInfo, streams, capacity))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                // NextEntryOffset is zero only for the last stream.
                if (Marshal.ReadInt32(streams) != 0)
                    throw new IOException("У hosts есть дополнительные потоки данных. Замена отменена.");
            }
            finally { Marshal.FreeHGlobal(streams); }
        }

        private enum Verification { Exact, BeforeRename, AfterReplace }

        private string Verify(string file, string expected, byte[] bytes, Verification check = Verification.Exact)
        {
            string actual;
            using (var input = FileTree.OpenSingleFile(file, out actual))
            {
                if (expected != null && actual != expected) throw new IOException("Изменился идентификатор файла. Проверьте " + file);
                string permissions = Permissions(file);
                bool matches = permissions == security;
                if (file != path) matches = SameAfterReplace(permissions, security);
                if (check == Verification.AfterReplace) matches = SameAfterReplace(security, permissions);
                if (!matches)
                    throw new IOException("Изменились права или владелец. Проверьте " + file);
                if (check == Verification.BeforeRename) CheckPlainFile(file, input);
                if (!Contents(input).SequenceEqual(bytes))
                    throw new IOException("Содержимое файла изменилось. Проверьте " + file);
                if (check == Verification.AfterReplace) security = permissions;
                return actual;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Luid
        {
            public uint Low;
            public int High;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct OnePrivilege
        {
            public uint Count;
            public Luid Id;
            public uint Attributes;
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool DuplicateTokenEx(SafeAccessTokenHandle source, TokenAccessLevels access,
            IntPtr attributes, int level, int type, out SafeAccessTokenHandle copy);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool LookupPrivilegeValue(string system, string name, out Luid id);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(SafeAccessTokenHandle token, bool disableAll,
            ref OnePrivilege requested, int length, IntPtr previous, IntPtr returned);

        private FileStream NewCopy(string file)
        {
            var acl = new FileSecurity();
            acl.SetSecurityDescriptorSddlForm(security, Rights);
            Func<FileStream> create = () => new FileStream(file, FileMode.CreateNew, FileSystemRights.Write,
                FileShare.None, 4096, FileOptions.WriteThrough, acl);
            if (!systemHosts) return create();

            // SYSTEM normally owns hosts. Use only a copy of the caller's token, only for
            // CreateNew with the original security descriptor. Replace runs as the caller.
            const int securityImpersonation = 2, tokenImpersonation = 2;
            const uint enabled = 2;
            const TokenAccessLevels access = TokenAccessLevels.Query | TokenAccessLevels.Duplicate |
                TokenAccessLevels.Impersonate | TokenAccessLevels.AdjustPrivileges;
            SafeAccessTokenHandle copy;
            using (var caller = WindowsIdentity.GetCurrent(TokenAccessLevels.Query | TokenAccessLevels.Duplicate))
            {
                if (!DuplicateTokenEx(caller.AccessToken, access, IntPtr.Zero, securityImpersonation, tokenImpersonation, out copy))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            using (copy)
            {
                var privilege = new OnePrivilege { Count = 1, Attributes = enabled };
                if (!LookupPrivilegeValue(null, "SeRestorePrivilege", out privilege.Id))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                bool adjusted = AdjustTokenPrivileges(copy, false, ref privilege, 0, IntPtr.Zero, IntPtr.Zero);
                int error = Marshal.GetLastWin32Error();
                // The API can return true with ERROR_NOT_ALL_ASSIGNED.
                if (!adjusted || error != 0) throw new Win32Exception(error);
                return WindowsIdentity.RunImpersonated(copy, create);
            }
        }

        private string Create(string file, byte[] bytes)
        {
            using (var output = NewCopy(file))
            {
                output.Write(bytes, 0, bytes.Length);
                output.Flush(true);
            }
            return Verify(file, null, bytes);
        }

        internal string OriginalState()
        {
            try { Verify(path, stamp, original); return "Исходный файл не изменился."; }
            catch (Exception ex) { return "Состояние оригинала не подтверждено. " + NetworkCommands.Failure(ex); }
        }

        internal string Save(Action flush)
        {
            Backup = Temporary = null;
            byte[] updated = Draft.Bytes();
            if (updated.SequenceEqual(original)) return "Изменений нет.";
            if (updated.Length > Limit) throw new IOException("Черновик больше 4 МиБ.");
            using (new FileTree.Parents(path, systemHosts))
            {
                bool rename = LegacyInheritance(security);
                var preflight = rename ? Verification.BeforeRename : Verification.Exact;
                Verify(path, stamp, original, preflight);
                string copy = path + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                string backupId = Create(copy, original);
                Backup = copy;
                ErrorLog.Note("Копия hosts проверена");
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                Temporary = temp;
                string tempId = Create(temp, updated);
                Verify(copy, backupId, original);
                Verify(temp, tempId, updated);
                Verify(path, stamp, original, preflight);
                if (rename)
                {
                    // Same directory only. Never copy across volumes or retry a failed replacement.
                    const uint replaceExisting = 1, writeThrough = 8;
                    if (!MoveFileExW(temp, path, replaceExisting | writeThrough))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                else File.Replace(temp, path, null, false);
                ErrorLog.Note("Windows завершила замену hosts");
                Temporary = null;
                // ReplaceFile preserves creation time, so the resulting stamp can differ from tempId.
                stamp = Verify(path, null, updated, rename ? Verification.Exact : Verification.AfterReplace);
                ErrorLog.Note("Сохранение hosts подтверждено");
                original = updated;
                OriginalText = Draft.Text;
            }
            return "Файл hosts сохранён. Копия - " + Backup + "\n" + NetworkCommands.Flush(flush);
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;

namespace SisyaTools
{
    // An account name is a reason to check a location, never proof of its owner.
    internal sealed class CreationProfile
    {
        internal const string FolderLabel = "Папка прежнего пользователя";
        private readonly WindowsHost host;
        private readonly Cleanup cleanup;

        internal CreationProfile(WindowsHost host)
        {
            this.host = host;
            cleanup = new Cleanup(host);
        }

        internal static string FormerOwner(string path, Snapshot state, bool requireMarker)
        {
            string sid = OwnerSid(path, requireMarker);
            return RequireFormer(state, sid);
        }

        internal static string OwnerSid(string path, bool requireMarker)
        {
            string marker = Path.Combine(path, "NTUSER.DAT");
            if (requireMarker && !FileTree.Identify(marker).StartsWith("F-"))
                throw new InvalidOperationException("Не подтверждено, что это прежний профиль Windows. Папка сохранена.");
            var acl = Directory.GetAccessControl(path, AccessControlSections.Owner | AccessControlSections.Access);
            string owner = acl.GetOwner(typeof(SecurityIdentifier)).Value;
            var grants = acl.GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                .Where(rule => rule.AccessControlType == AccessControlType.Allow)
                .Select(rule => rule.IdentityReference.Value);
            return UniqueOwner(owner, grants);
        }

        internal static string CheckFormerOwner(Snapshot state, string owner, IEnumerable<string> grants)
        {
            return RequireFormer(state, UniqueOwner(owner, grants));
        }

        private static string RequireFormer(Snapshot state, string sid)
        {
            if (!OldProfiles.LocalSid(state, sid) || state.Users.Any(a => a.Sid == sid) ||
                state.Profiles.Any(p => p.Sid == sid))
                throw new InvalidOperationException("Не подтверждён единственный прежний местный владелец. Папка сохранена.");
            return sid;
        }

        private static string UniqueOwner(string owner, IEnumerable<string> grants)
        {
            var ids = new HashSet<string>();
            // SYSTEM and Administrators may own a profile on a user's behalf.
            // An unrelated owner cannot be overridden by one stale ACL grant.
            if (owner != "S-1-5-18" && owner != "S-1-5-32-544") ids.Add(owner);
            foreach (string sid in grants)
                if (sid.StartsWith("S-1-5-21-", StringComparison.Ordinal) || sid.StartsWith("S-1-12-", StringComparison.Ordinal))
                    ids.Add(sid);
            if (ids.Count != 1)
                throw new InvalidOperationException("Права на папку не подтверждают единственного владельца. Папка сохранена.");
            return ids.Single();
        }

        internal Plan Preview(AccountDraft draft)
        {
            string path = Paths.Parse(Path.Combine(host.ProfileRoot(), draft.Name));
            if (!draft.Opened.Profiles.Any(p => Paths.Same(p.Path, path)) &&
                host.CheckPath(path, draft.Opened.Profiles, null) == "") return null;
            ErrorLog.Step("Уточнение владельца старого профиля");
            var live = host.Read();
            draft.Validate(live);
            return Find(draft.Name, live);
        }

        internal Plan Find(string login, Snapshot state)
        {
            AccountDraft.ValidateName(login);
            if (state.Users.Any(a => Paths.Same(a.Name, login)))
                throw new InvalidOperationException("Логин уже занят. Очистка отменена.");
            string path = Paths.Parse(Path.Combine(host.ProfileRoot(), login));
            var existing = state.Profiles.FirstOrDefault(p => Paths.Same(p.Path, path));
            if (existing != null)
            {
                var registered = cleanup.SelectOld(existing.Sid, state);
                registered.Target.FromCreation = true;
                return registered;
            }

            string stamp = host.CheckPath(path, state.Profiles, null);
            if (stamp == "")
            {
                host.ProtectHomeFolders(path, state, null);
                return null;
            }
            if (!stamp.StartsWith("D-")) throw new IOException("На месте папки профиля находится файл.");
            var t = new Target {
                Orphan = true, FolderOnly = true, FromCreation = true,
                Sid = host.FormerOwner(path, state, true), Path = path, Stamp = stamp,
                Volume = host.Volume(path), Name = FolderLabel
            };
            OldProfiles.Bind(t, state);
            return cleanup.Inspect(t, state, new HashSet<string>());
        }

        internal void RequireFree(string login, Snapshot state)
        {
            if (Find(login, state) != null)
                throw new InvalidOperationException("Путь профиля занят. Повторно проверьте его перед созданием.");
        }

        internal void Clear(string login, Plan confirmed, Action<string> progress)
        {
            var now = Find(login, host.Read());
            if (now == null || !confirmed.Target.Orphan || !confirmed.Target.FromCreation ||
                now.Target.Sid != confirmed.Target.Sid || now.Target.FolderOnly != confirmed.Target.FolderOnly ||
                !Paths.Same(now.Target.Path, confirmed.Target.Path) || now.Target.Stamp != confirmed.Target.Stamp ||
                !Paths.Same(now.Target.Volume, confirmed.Target.Volume) ||
                !confirmed.SameRegistrations(now))
                throw new InvalidOperationException("Профиль или владелец изменился. Удаление отменено.");
            cleanup.RemoveUser(confirmed, new HashSet<string>(), progress);
            RequireFree(login, host.Read());
        }
    }
}

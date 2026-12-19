using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SisyaTools
{
    // Do not infer identity from C:\Users\<name>. The local RID 500 is present
    // even if the built-in administrator is disabled or has been renamed.
    internal static class OldProfiles
    {
        internal static bool LocalSid(Snapshot state, string sid)
        {
            var admins = state.Users.Where(a => a.Sid.EndsWith("-500", StringComparison.Ordinal)).ToArray();
            if (admins.Length != 1 || String.IsNullOrEmpty(sid)) return false;
            string prefix = admins[0].Sid.Substring(0, admins[0].Sid.Length - 3);
            if (!prefix.StartsWith("S-1-5-21-", StringComparison.Ordinal) ||
                !sid.StartsWith(prefix, StringComparison.Ordinal)) return false;
            uint rid;
            string tail = sid.Substring(prefix.Length);
            return UInt32.TryParse(tail, NumberStyles.None, CultureInfo.InvariantCulture, out rid) &&
                rid >= 1000 && tail == rid.ToString(CultureInfo.InvariantCulture);
        }

        internal static List<Profile> Candidates(Snapshot state)
        {
            return state.Profiles.Where(p => LocalSid(state, p.Sid) && !p.Special &&
                    !state.Users.Any(a => a.Sid == p.Sid))
                .GroupBy(p => p.Path.Length == 0 ? p.Sid : p.Path, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderBy(p => p.Sid, StringComparer.Ordinal).First())
                .OrderBy(p => p.Path, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        internal static Profile Single(Snapshot state, string sid)
        {
            var entries = state.Profiles.Where(p => p.Sid == sid).ToArray();
            if (entries.Length > 1 || (entries.Length == 1 && entries[0].Conflict))
            {
                ErrorLog.State("Конфликт профиля до подтверждения", new Target { Sid = sid }, state);
                if (entries.Any(p => p.Path.Length == 0))
                    throw new InvalidOperationException("У профиля " + sid +
                        " отсутствует путь в WMI или ProfileList. Проверьте запись этого SID.");
                var paths = entries.Select(p => p.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                string reason = paths.Length > 1 ? "Разные пути одного SID: " + String.Join(" и ", paths) :
                    "Неоднозначная запись профиля " + paths[0];
                throw new InvalidOperationException(reason + ". SID " + sid + ". Данные сохранены.");
            }
            return entries.SingleOrDefault();
        }

        private static void RequireOrphan(Snapshot state, string sid, string path)
        {
            var owner = state.Users.FirstOrDefault(a => a.Sid == sid);
            if (owner != null)
                throw new InvalidOperationException("Папка зарегистрирована за существующей учёткой " +
                    owner.Name + " (" + sid + "). Файлы защищены.");
            if (!LocalSid(state, sid))
                throw new InvalidOperationException("Не подтверждён локальный профиль этого ПК. SID " + sid);
            if (String.IsNullOrEmpty(state.Operator) || String.IsNullOrEmpty(state.RunAs) ||
                sid == state.Operator || sid == state.RunAs || state.LoggedIn(sid).Length != 0 ||
                state.Hives.Contains(sid))
                throw new InvalidOperationException("Профиль используется в Windows. SID " + sid);
            var p = Single(state, sid);
            if (p != null && (p.Special || p.Loaded || !Paths.Same(p.Path, path)))
                throw new InvalidOperationException("Профиль занят, служебный или сменил путь. SID " + sid);
        }

        // The confirmation screen enumerates ALL additional SIDs on this one path.
        // Never expand this set while executing or replaying a saved job.
        internal static void Bind(Target t, Snapshot state)
        {
            t.Related = state.Profiles.Where(p => p.Sid != t.Sid && Paths.Same(p.Path, t.Path))
                .Select(p => p.Sid).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToArray();
            Verify(t, state);
        }

        internal static void Verify(Target t, Snapshot state)
        {
            if (t.Orphan) RequireOrphan(state, t.Sid, t.Path);
            foreach (string sid in t.Related) RequireOrphan(state, sid, t.Path);
            if (t.Path.Length == 0) return;
            foreach (Profile p in state.Profiles)
            {
                if (!Paths.Overlap(t.Path, p.Path)) continue;
                if (Paths.Same(t.Path, p.Path) && t.Covers(p.Sid)) continue;
                throw new InvalidOperationException("Путь пересекается с другим профилем " + p.Path +
                    " (" + p.Sid + "). Обновите список и проверьте владельца.");
            }
        }

        // Only the already verified aliases are removed from the generic
        // overlap check. System folders, alternate paths and links stay blocked.
        internal static List<Profile> ForPath(Target t, List<Profile> profiles)
        {
            if (t.IsFileJob || t.Related.Length == 0) return profiles;
            return profiles.Where(p => !t.Related.Contains(p.Sid) || !Paths.Same(p.Path, t.Path)).ToList();
        }
    }
}

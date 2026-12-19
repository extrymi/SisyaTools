using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Security.Principal;
using System.Threading;

namespace SisyaTools
{
    internal sealed class Target
    {
        internal string Key = Guid.NewGuid().ToString("N");
        internal string Sid = "", Name = "", Path = "", Stamp = "";
        internal string Volume = "", Inventory = "", Stage = "", Reason = "";
        internal bool Saved, Retry, Invalid, Orphan, FolderOnly, FromCreation, AccountGone;
        internal string[] Related = new string[0];
        internal bool Covers(string sid) { return Sid == sid || Related.Contains(sid); }
        internal bool IsFileJob { get { return Sid.Length == 0; } }
        internal string Label { get { return Invalid ? "Повреждённая запись" : (IsFileJob ? Path : Name); } }
    }

    internal sealed class Snapshot
    {
        internal List<Account> Users;
        internal List<Profile> Profiles;
        internal Dictionary<int, string> Sessions;
        internal string Operator, RunAs;
        internal HashSet<string> Hives = new HashSet<string>();
        internal Dictionary<int, long> Logons = new Dictionary<int, long>();
        internal Dictionary<int, int> States = new Dictionary<int, int>();

        internal int[] LoggedIn(string sid)
        {
            return Sessions.Where(x => x.Value == sid).Select(x => x.Key).OrderBy(x => x).ToArray();
        }

        internal bool MatchesLogons(string sid, IEnumerable<int> expected, Dictionary<int, long> logons)
        {
            var ids = LoggedIn(sid);
            return ids.SequenceEqual(expected) && ids.All(id =>
                logons.ContainsKey(id) && Logons.ContainsKey(id) &&
                logons[id] > 0 && logons[id] == Logons[id]);
        }

        internal string Blocked(Account a, ISet<string> batch)
        {
            if (String.IsNullOrEmpty(Operator) || String.IsNullOrEmpty(RunAs))
                return "Неизвестен владелец текущего сеанса.";
            if (a.Sid == Operator) return "Вы вошли в Windows под этой учётной записью.";
            if (a.BuiltIn) return "Встроенная учётная запись Windows.";
            if (!a.LocalOnly) return "Учётная запись связана с интернет-входом.";
            if (a.Service) return "Учётная запись используется службой Windows.";
            if (a.Admin && !Users.Any(x => x.AvailableAdmin && x.Sid != a.Sid && !batch.Contains(x.Sid)))
                return "Должен остаться хотя бы один доступный локальный администратор.";
            if (a.Sid == RunAs) return "От имени этого администратора запущена программа. [F2] Сменить администратора.";
            if (Profiles.Any(p => p.Sid == a.Sid && p.Special)) return "Служебный или перемещаемый профиль.";
            if (Profiles.Any(p => p.Sid == a.Sid && p.HasBackup))
                return "У действующей учётки есть резервная запись .bak. Проверьте профиль перед удалением.";
            if (Profiles.Any(p => p.Sid == a.Sid && (p.Conflict || p.MissingKey ||
                (p.RegistryOnly && p.Keys != ProfileKeys.Primary))))
                return "Данные WMI и ProfileList не совпадают для действующей учётки. SID " + a.Sid;
            return null;
        }
    }

    internal partial class WindowsHost
    {
        internal virtual Snapshot Read()
        {
            ErrorLog.Step("Локальные учётки и службы");
            ErrorLog.Note("Чтение локальных учёток, служб и группы администраторов");
            var state = new Snapshot { Users = Accounts.All() };
            ErrorLog.Note("Учёток=" + state.Users.Count + " | чтение Win32_UserProfile и ProfileList");
            ErrorLog.Step("Профили Windows");
            state.Profiles = Profiles.Read();
            ErrorLog.Note("Регистраций=" + state.Profiles.Count + " | чтение HKEY_USERS и сеансов WTS");
            ErrorLog.Step("Реестр и сеансы");
            state.Hives = Profiles.LoadedHives();
            state.Sessions = Sessions.All(state.Logons, state.States);
            state.Operator = state.Sessions[Sessions.Current];
            using (var identity = WindowsIdentity.GetCurrent()) state.RunAs = identity.User.Value;
            ErrorLog.Note("Сеансов=" + state.Sessions.Count + " запуск от владельца сеанса=" + (state.Operator == state.RunAs));
            ErrorLog.Step("Данные Windows прочитаны");
            return state;
        }

        internal virtual string Volume(string path) { return FileTree.Volume(path); }
        internal virtual string Identify(string path) { return FileTree.Identify(path); }
        internal virtual string ProfileRoot() { return Profiles.Root(); }
        internal virtual IEnumerable<string> LocalNames() { return Accounts.LocalNames(); }
        internal virtual string HomeDirectory(string name) { return Accounts.HomeDirectory(name); }

        // Manual cleanup may target an explicitly selected subfolder, never the home itself.
        internal void ProtectHomeFolders(string path, Snapshot state, string targetSid)
        {
            var names = state == null ? LocalNames() : state.Users.Where(a => a.Sid != targetSid).Select(a => a.Name);
            foreach (string name in names)
                Paths.ProtectHome(path, name, HomeDirectory(name), state != null);
        }

        internal virtual void ResetPassword(Account account, System.Security.SecureString password)
        {
            Accounts.Reset(account, password);
        }
        internal virtual string FormerOwner(string path, Snapshot state, bool requireMarker)
        {
            return CreationProfile.FormerOwner(path, state, requireMarker);
        }
        internal virtual string ProfileOwner(string path, bool requireMarker)
        {
            return CreationProfile.OwnerSid(path, requireMarker);
        }
        internal virtual string Inventory(Target t) { return FileTree.Inventory(t.Path, t.Stamp); }
        internal virtual bool Ended(int id) { return Sessions.Ended(id); }

        internal virtual string CheckPath(string path, List<Profile> profiles, string sid)
        {
            Paths.Check(path, profiles, sid);
            return Identify(path);
        }

        internal virtual void Logoff(int id, string sid, long logon) { Sessions.Logoff(id, sid, logon); }
        internal virtual void DeleteAccount(Account user) { Accounts.Delete(user); }
        internal virtual void PromoteBackup(Target item, Action recheck)
        {
            using (new FileTree.Parents(item.Path))
            {
                if (!Paths.Same(FileTree.Volume(item.Path), item.Volume) || FileTree.Identify(item.Path) != item.Stamp)
                    throw new IOException("Том или папка профиля изменились.");
                ProfileBackup.Promote(item, recheck);
            }
        }
        internal virtual void DeleteProfile(Target t)
        {
            using (new FileTree.Parents(t.Path))
            {
                if (!Paths.Same(FileTree.Volume(t.Path), t.Volume) || FileTree.Identify(t.Path) != t.Stamp)
                    throw new IOException("Том или папка профиля изменились.");
                if (Profiles.LoadedHives().Any(t.Covers)) throw new InvalidOperationException("Профиль снова занят.");
                Profiles.Delete(t.Sid, t.Path);
            }
        }
        internal virtual void DeleteTree(Target t)
        {
            if (!Paths.Same(t.Volume, FileTree.Volume(t.Path))) throw new IOException("Том изменился.");
            if (!t.IsFileJob && Profiles.LoadedHives().Any(t.Covers))
                throw new InvalidOperationException("Профиль снова занят.");
            FileTree.Remove(t.Path, t.Stamp);
        }
        internal virtual void Save(Target t) { Pending.Save(t); }
        internal virtual void Forget(Target t) { Pending.Forget(t.Key); }
        internal virtual List<Profile> GetProfiles() { return Profiles.Read(); }
    }

    internal sealed class Plan
    {
        internal Target Target;
        internal bool HasAccount, Admin, PathPresent;
        internal int[] Sessions = new int[0];
        internal readonly SortedDictionary<string, ProfileKeys> Keys =
            new SortedDictionary<string, ProfileKeys>(StringComparer.Ordinal);
        internal string[] Registrations { get { return Keys.Keys.ToArray(); } }
        internal bool SameRegistrations(Plan other) { return Keys.SequenceEqual(other.Keys); }

        internal IEnumerable<string> BackupWarnings()
        {
            foreach (var pair in Keys)
                if ((pair.Value & ProfileKeys.Backup) != 0)
                    yield return "Также будет обработана запись " + pair.Key +
                        ".bak. Перед переименованием сохраняется копия ключа в HKLM. Файлы не копируются.";
        }
        internal bool Loaded;
        internal readonly Dictionary<int, long> Logons = new Dictionary<int, long>();
    }

    internal sealed class Cleanup
    {
        private readonly WindowsHost host;
        private readonly int timeout;

        internal Cleanup(WindowsHost host, int timeoutMilliseconds = 20000)
        {
            this.host = host;
            timeout = timeoutMilliseconds;
        }

        internal Plan Select(Account a, Snapshot state, ISet<string> batch)
        {
            ErrorLog.Note("Проверка выбора | " + a.Name + " | " + a.Sid + " | группа=" + batch.Count);
            string reason = state.Blocked(a, batch);
            if (reason != null) throw new InvalidOperationException(reason);
            var p = OldProfiles.Single(state, a.Sid);
            var target = new Target { Sid = a.Sid, Name = a.Name };
            if (p != null) BindPath(target, state, p);
            return Inspect(target, state, batch);
        }

        private void BindPath(Target target, Snapshot state, Profile p)
        {
            target.Path = Paths.Parse(p.Path);
            ErrorLog.State("До проверки папки", target, state);
            OldProfiles.Bind(target, state);
            ErrorLog.Note("Связанные старые SID [" + String.Join(",", target.Related) + "]");
            target.Volume = host.Volume(target.Path);
            target.Stamp = host.CheckPath(target.Path, OldProfiles.ForPath(target, state.Profiles), target.Sid);
            if (target.Stamp.StartsWith("F-")) throw new IOException("Вместо профиля обнаружен файл.");
        }

        internal Plan SelectOld(string sid, Snapshot state)
        {
            ErrorLog.State("Проверка старого профиля", new Target { Sid = sid, Orphan = true }, state);
            var p = OldProfiles.Single(state, sid);
            if (p == null) throw new InvalidOperationException("Профиль больше не зарегистрирован. Обновите список.");
            var t = new Target { Sid = sid, Name = "Старый профиль " + sid.Substring(sid.LastIndexOf('-') + 1), Orphan = true };
            BindPath(t, state, p);
            return Inspect(t, state, new HashSet<string>());
        }

        // Exact roots can only go through the profile workflow. Never convert
        // a rejected profile to a raw recursive deletion.
        internal Plan ProfileAt(string path)
        {
            path = Paths.Parse(path);
            ErrorLog.Note("Ручной выбор пути | " + path);
            if (!host.GetProfiles().Any(p => Paths.Same(p.Path, path))) return null;
            var state = host.Read();
            var profile = state.Profiles.FirstOrDefault(p => Paths.Same(p.Path, path));
            if (profile == null) throw new InvalidOperationException("Список профилей изменился. Проверьте путь заново.");
            return SelectOld(profile.Sid, state);
        }

        internal Target SelectFile(string input)
        {
            var t = new Target { Path = Paths.Parse(input) };
            var profiles = host.GetProfiles();
            t.Stamp = host.CheckPath(t.Path, profiles, null);
            ProtectUnidentifiedRoot(t, profiles);
            t.Volume = host.Volume(t.Path);
            if (t.Stamp.Length == 0) throw new IOException("Файл или папка не найдены.");
            if (t.Stamp.StartsWith("D-")) host.ProtectHomeFolders(t.Path, null, null);
            return t;
        }

        private void ProtectUnidentifiedRoot(Target t, List<Profile> profiles)
        {
            if (!t.IsFileJob || !t.Stamp.StartsWith("D-") || !profiles.Any(p => p.Path.Length == 0)) return;
            if (Paths.Same(t.Path.Substring(0, t.Path.LastIndexOf('\\')), host.ProfileRoot()))
                throw new InvalidOperationException("В списке профилей есть запись без пути. Проверьте владельца папки в разделе \"Старые профили\".");
        }

        private string CheckOriginal(Target t, List<Profile> profiles)
        {
            if (t.Path.Length == 0) return "";
            if (t.Invalid || t.Volume.Length == 0 || !Paths.Same(t.Volume, host.Volume(t.Path)))
                throw new InvalidOperationException("Не подтверждён исходный том. Проверьте диск и букву пути.");
            string now = host.CheckPath(t.Path, OldProfiles.ForPath(t, profiles), t.IsFileJob ? null : t.Sid);
            if (now.Length != 0) ProtectUnidentifiedRoot(t, profiles);
            if (!Paths.Same(t.Volume, host.Volume(t.Path)))
                throw new InvalidOperationException("Диск изменился во время проверки.");
            ErrorLog.Note("Объект | ожидался=" + t.Stamp + " найден=" + now + " том=" + t.Volume);
            if (now.Length != 0 && now != t.Stamp)
                throw new IOException("На этом месте уже другой объект. Удаление запрещено.");
            return now;
        }

        internal Plan Inspect(Target t, Snapshot state, ISet<string> batch)
        {
            if (t.IsFileJob) throw new InvalidOperationException("Ожидалась учётная запись.");
            ErrorLog.State("Проверка состояния", t, state);
            OldProfiles.Verify(t, state);
            if (t.FromCreation || t.FolderOnly)
            {
                string login = t.Path.Substring(t.Path.LastIndexOf('\\') + 1);
                if (!t.Orphan || state.Users.Any(a => Paths.Same(a.Name, login)))
                    throw new InvalidOperationException("Логин уже занят. Очистка прежнего профиля отменена.");
            }
            if (t.Path.Length != 0) host.ProtectHomeFolders(t.Path, state, t.Sid);
            var user = state.Users.SingleOrDefault(x => x.Sid == t.Sid);
            if ((!t.Orphan && state.Users.Any(x => Paths.Same(x.Name, t.Name) && x.Sid != t.Sid)) ||
                (user != null && user.Name != t.Name))
                throw new InvalidOperationException("Имя или SID изменились. Повтор для этого пользователя запрещён.");

            var profile = OldProfiles.Single(state, t.Sid);
            if (t.FolderOnly && (profile != null || !t.Orphan || t.Related.Length != 0))
                throw new InvalidOperationException("Появилась регистрация профиля. Удаление папки отменено.");
            if (profile != null && (profile.Special || profile.Conflict || !Paths.Same(profile.Path, t.Path)))
                throw new InvalidOperationException("Привязка профиля изменилась. Удаление остановлено.");
            var plan = new Plan { Target = t, HasAccount = user != null, Admin = user != null && user.Admin,
                Sessions = state.LoggedIn(t.Sid), Loaded = state.Hives.Contains(t.Sid) || (profile != null && profile.Loaded) };
            var registered = state.Profiles.Where(p => t.Covers(p.Sid)).ToArray();
            foreach (var row in registered) plan.Keys.Add(row.Sid, row.Keys);
            foreach (int id in plan.Sessions)
            {
                long time;
                if (!state.Logons.TryGetValue(id, out time) || time <= 0)
                    throw new InvalidOperationException("Неизвестно время входа в сеанс.");
                plan.Logons.Add(id, time);
                ErrorLog.Note("WTS | сеанс=" + id + " время входа=" + time);
            }
            if (user == null && t.Retry && !OldProfiles.LocalSid(state, t.Sid))
                throw new InvalidOperationException("Не подтверждён локальный SID задания. Очистка остановлена.");
            if (user != null)
            {
                ErrorLog.Note("Доступных администраторов вне группы=" +
                    state.Users.Count(a => a.AvailableAdmin && !batch.Contains(a.Sid) && a.Sid != t.Sid));
                string reason = state.Blocked(user, batch);
                if (reason != null) throw new InvalidOperationException(reason);
                if ((profile != null) != (t.Path.Length != 0))
                    throw new InvalidOperationException("Состав профилей изменился. Обновите список.");
            }
            else if (t.Sid == state.Operator || t.Sid == state.RunAs || plan.Sessions.Length != 0 || plan.Loaded)
                throw new InvalidOperationException("Профиль используется. Перезагрузите ПК и повторите.");
            string current = CheckOriginal(t, state.Profiles);
            plan.PathPresent = current.Length != 0;
            // A stale WMI row alone or a live account missing from WMI needs
            // independent proof of the same SID at this exact directory.
            foreach (var row in registered.Where(p => p.MissingKey ||
                (p.RegistryOnly && !t.Orphan && p.Sid == t.Sid && (user != null || plan.PathPresent))))
            {
                string owner = plan.PathPresent ? host.ProfileOwner(t.Path, true) : "";
                ErrorLog.Note("Сверка ACL | путь=" + t.Path + " ожидался=" + row.Sid + " получен=" + owner);
                if (owner != row.Sid || !OldProfiles.LocalSid(state, row.Sid))
                    throw new InvalidOperationException("Путь " + t.Path +
                        " не подтверждён одновременно регистрацией и правами профиля. SID " + row.Sid);
            }
            if (plan.PathPresent && registered.Any(p => p.HasBackup))
            {
                // A stale backup must not claim a directory since reassigned to
                // somebody else. A partly removed profile can lack NTUSER.DAT.
                string owner = host.ProfileOwner(t.Path, false);
                ErrorLog.Note("Проверка владельца папки с .bak | " + t.Path + " SID=" + owner);
                if (!t.Covers(owner))
                    throw new InvalidOperationException("Права на папку не совпадают с подтверждёнными SID. Папка сохранена.");
            }
            // An unregistered directory was identified by its ACL. The directory
            // ID and inventory alone cannot reveal reassignment to a new owner.
            // A partial cleanup may already have removed NTUSER.DAT.
            if (t.FolderOnly && current.Length != 0 &&
                host.FormerOwner(t.Path, state, !t.Retry || t.Inventory.Length == 0) != t.Sid)
                throw new InvalidOperationException("Изменился владелец прежней папки профиля. Удаление остановлено.");
            if (user != null && current != t.Stamp)
                throw new InvalidOperationException("Папка профиля изменилась. Обновите список.");
            return plan;
        }

        private Plan Recheck(Plan confirmed, Snapshot state, ISet<string> batch)
        {
            var now = Inspect(confirmed.Target, state, batch);
            if (now.PathPresent != confirmed.PathPresent)
                throw new InvalidOperationException("Папка профиля изменилась. Проверьте путь заново.");
            if (now.HasAccount != confirmed.HasAccount || now.Admin != confirmed.Admin ||
                !confirmed.SameRegistrations(now) ||
                now.Sessions.Any(id => !confirmed.Logons.ContainsKey(id) ||
                    confirmed.Logons[id] != now.Logons[id]))
                throw new InvalidOperationException("Учётка, права или сеансы изменились. Подтвердите новый список.");
            return now;
        }

        private static void Busy(string reason)
        {
            throw new InvalidOperationException(reason + " Учётка сохранена. Перезагрузите ПК и повторите.");
        }

        private void WaitForExit(int id)
        {
            // A station may still exist after Windows clears the owner's name.
            // Avoid resolving other session owners until this one is gone.
            var watch = Stopwatch.StartNew();
            ErrorLog.Note("Ожидание исчезновения сеанса " + id + " | лимит мс=" + timeout);
            while (!host.Ended(id))
            {
                if (watch.ElapsedMilliseconds >= timeout)
                {
                    ErrorLog.Note("Истекло ожидание сеанса " + id + " | прошло мс=" + watch.ElapsedMilliseconds);
                    Busy("Windows не завершила сеанс " + id + ".");
                }
                Thread.Sleep(400);
            }
            ErrorLog.Note("Выход подтверждён | сеанс=" + id + " прошло мс=" + watch.ElapsedMilliseconds);
        }

        private void WaitForProfile(Plan plan, ISet<string> batch)
        {
            var watch = Stopwatch.StartNew();
            for (;;)
            {
                var state = host.Read();
                var current = Recheck(plan, state, batch);
                if (current.Sessions.Length == 0 && !current.Loaded) return;
                if (watch.ElapsedMilliseconds >= timeout)
                {
                    if (current.Sessions.Length != 0) Busy("Сеанс всё ещё активен.");
                    if (state.Hives.Contains(plan.Target.Sid)) Busy("Windows не выгрузила реестр пользователя (HKEY_USERS).");
                    Busy("Windows сообщает, что профиль загружен (Win32_UserProfile).");
                }
                Thread.Sleep(400);
            }
        }

        internal void EndSessions(Snapshot shown, Account account)
        {
            var ids = shown.LoggedIn(account.Sid);
            if (ids.Length == 0) throw new InvalidOperationException("Нет сеансов для выхода.");
            for (int index = 0; index < ids.Length; ++index)
            {
                int id = ids[index];
                var now = host.Read();
                if (!account.Visible || account.BuiltIn || account.Service || account.Sid == now.Operator ||
                    account.Sid == now.RunAs || now.Operator != shown.Operator || now.RunAs != shown.RunAs ||
                    String.IsNullOrEmpty(now.Operator) || String.IsNullOrEmpty(now.RunAs) ||
                    !now.Users.Any(x => x.Sid == account.Sid && x.Name == account.Name && x.Visible && !x.Service) ||
                    !now.MatchesLogons(account.Sid, ids.Skip(index), shown.Logons))
                    throw new InvalidOperationException("Сеанс защищён или изменился. Выход отменён.");
                host.Logoff(id, account.Sid, shown.Logons[id]);
                WaitForExit(id);
            }
            var timer = Stopwatch.StartNew();
            for (;;)
            {
                var state = host.Read();
                if (state.LoggedIn(account.Sid).Length != 0)
                    throw new InvalidOperationException("Обнаружен новый сеанс. Он не затронут.");
                if (!state.Hives.Contains(account.Sid) && !state.Profiles.Any(p => p.Sid == account.Sid && p.Loaded)) return;
                if (timer.ElapsedMilliseconds >= timeout) Busy("Выход выполнен, профиль ещё занят.");
                Thread.Sleep(400);
            }
        }

        private static bool Transient(int code)
        {
            return code == 32 || code == 33 || code == 170 || code == 1237;
        }

        private void DeleteConfirmed(Plan plan, ISet<string> batch, Action<string> progress)
        {
            var t = plan.Target;
            for (int attempt = 0; ; ++attempt)
            {
                var last = host.Read();
                Plan verified = Recheck(plan, last, batch);
                if (verified.Loaded || verified.Sessions.Length != 0 || !plan.Sessions.All(host.Ended))
                    Busy("Прямо перед удалением профиль или сеанс снова занят.");
                try
                {
                    ErrorLog.Note("Удаление учётки | попытка=" + (attempt + 1) + " SID=" + t.Sid);
                    host.DeleteAccount(last.Users.Single(a => a.Sid == t.Sid));
                    ErrorLog.Note("NetUserDel завершён успешно");
                    return;
                }
                catch (Win32Exception error)
                {
                    ErrorLog.Note("Сбой при удалении учётки | " + ErrorLog.Describe(error));
                    if (!Transient(error.NativeErrorCode) || attempt >= 2) throw;
                    // Every retry starts at the full identity and safety checks.
                    t.Stage = "Повтор удаления учётки после ошибки Windows " + error.NativeErrorCode;
                    progress(t.Stage);
                    Thread.Sleep(250 * (attempt + 1));
                }
            }
        }

        private void VerifyContents(Target t, bool present)
        {
            if (!t.Retry || !present) return;
            string current = t.Inventory.Length == 0 ? "" : host.Inventory(t);
            ErrorLog.Note("Сверка метаданных | сохранено=" + t.Inventory + " сейчас=" + current);
            if (t.Inventory == "" || t.Inventory != current)
                throw new InvalidOperationException("Содержимое изменилось или его нельзя подтвердить. " +
                    "Повтор заблокирован. Проверьте данные и заново выберите путь в разделе 2 или профиль в разделе \"Старые профили\".");
        }

        private void Track(Target t, string stage, Action action)
        {
            t.Reason = "Операция прервана до итоговой проверки.";
            t.Stage = stage;
            ErrorLog.Note("Сохранение задания в HKLM перед операцией | " + stage);
            try { host.Save(t); }
            catch { t.Stage = "Запись задания повтора"; throw; }
            t.Saved = true;
            try
            {
                action();
                ForgetCompleted(t);
            }
            catch (Exception ex)
            {
                t.Reason = ErrorLog.Describe(ex);
                ErrorLog.Note("Остановлено | " + t.Stage + " | " + t.Reason);
                try { host.Save(t); ErrorLog.Note("Причина сбоя записана в HKLM"); }
                catch (Exception journal)
                {
                    throw new IOException(t.Reason + " Не удалось обновить задание: " + ErrorLog.Describe(journal), ex);
                }
                throw;
            }
        }

        private void ForgetCompleted(Target t)
        {
            t.Stage = "Удаление завершено. Удаление записи из очереди";
            host.Forget(t);
            ErrorLog.Note("Проверка завершена. Задание удалено из HKLM");
            t.Stage = t.Reason = "";
            t.Saved = false;
        }

        // Capture the remaining set only after a real removal attempt. A failed
        // preflight must never authorize newly added files on the next retry.
        private void RecordRemaining(Target t)
        {
            t.Inventory = "";
            if (t.Stamp.Length == 0) return;
            try
            {
                if (!Paths.Same(t.Volume, host.Volume(t.Path))) throw new IOException("Том изменился.");
                string inventory = host.Inventory(t);
                if (!Paths.Same(t.Volume, host.Volume(t.Path))) throw new IOException("Том изменился.");
                t.Inventory = inventory;
                ErrorLog.Note("Оставшиеся файлы | метаданные=" + t.Inventory);
            }
            catch (Exception ex) { t.Stage += " (состав не проверен: " + ErrorLog.Describe(ex) + ")"; }
        }

        internal Plan PreviewUser(Target t)
        {
            var state = host.Read();
            var plan = Inspect(t, state, new HashSet<string> { t.Sid });
            if (!plan.HasAccount) VerifyContents(t, plan.PathPresent);
            return plan;
        }

        internal void RemoveUser(Plan plan, ISet<string> batch, Action<string> progress)
        {
            Target t = plan.Target;
            ErrorLog.Note("Начало обработки | " + t.Name + " SID=" + t.Sid + " путь=" + t.Path + " повтор=" + t.Retry);
            t.Stage = "Повторная проверка перед началом";
            var initial = host.Read();
            Plan now = Recheck(plan, initial, batch);
            if (!plan.HasAccount) VerifyContents(t, now.PathPresent);
            Track(t, "Проверка пользователя", () => {
                if (now.HasAccount)
                {
                    foreach (int id in now.Sessions)
                    {
                        t.Stage = "Выход из сеанса " + id;
                        progress(t.Stage);
                        if (Recheck(plan, host.Read(), batch).Sessions.Contains(id))
                            host.Logoff(id, t.Sid, plan.Logons[id]);
                        WaitForExit(id);
                    }
                    t.Stage = "Проверка выгрузки профиля";
                    progress(t.Stage);
                    foreach (int id in plan.Sessions.Except(now.Sessions)) WaitForExit(id);
                    WaitForProfile(plan, batch);
                    t.Stage = "Удаление учётной записи";
                    progress(t.Stage);
                    DeleteConfirmed(plan, batch, progress);
                    t.Stage = "Проверка результата удаления учётки";
                    // A retry explicitly confirmed a still-existing user and its
                    // present profile. Only residual-only retries need a digest.
                    t.Retry = false;
                }
                FinishProfile(plan, batch, progress);
            });
        }

        private Plan NoAccount(Target t, ISet<string> batch, Plan expected = null,
            string deleted = null, string promoted = null)
        {
            var state = host.Read();
            t.AccountGone = !state.Users.Any(a => a.Sid == t.Sid);
            var live = Inspect(t, state, batch);
            if (live.HasAccount)
                throw new InvalidOperationException("Учётка существует. Профиль сохранён.");
            if (live.Keys.Keys.Any(sid => expected == null || !expected.Keys.ContainsKey(sid)))
                throw new InvalidOperationException("Обнаружена неподтверждённая регистрация профиля. Удаление остановлено.");
            // Only the requested SID may change its registry keys. In particular
            // a new .bak must never inherit an earlier F9 for a primary key.
            if (expected != null)
            foreach (var pair in expected.Keys)
            {
                ProfileKeys actual;
                bool found = live.Keys.TryGetValue(pair.Key, out actual);
                if (pair.Key == deleted && (!found || (actual & ~pair.Value) == 0)) continue;
                var required = pair.Key == promoted ? ProfileKeys.Primary : pair.Value;
                if (!found || actual != required)
                    throw new InvalidOperationException("Регистрация профиля изменилась. Проверьте SID " + pair.Key);
            }
            // A retry can carry the ID of an earlier directory even when the
            // operator confirmed only a stale registration. DeleteProfileW may
            // remove a directory, but cannot authorize a directory returning.
            if (expected != null && !expected.PathPresent && live.PathPresent)
                throw new InvalidOperationException("Папка профиля снова появилась. Проверьте содержимое и подтвердите путь заново.");
            // Only a call to DeleteProfileW can explain the disappearance of a
            // registration. Never turn a failed recheck into a raw tree removal.
            if (expected != null && deleted == null && live.PathPresent != expected.PathPresent)
                throw new InvalidOperationException("Регистрация или папка профиля изменилась. Проверьте остатки.");
            return live;
        }

        private Plan RemoveRegistration(Plan live, string sid, ISet<string> batch, Action<string> progress)
        {
            var t = live.Target;
            // One call per confirmed key. A second call is possible only when
            // Windows removed the primary and left the confirmed .bak behind.
            while (live.Keys.ContainsKey(sid))
            {
                t.Stage = sid == t.Sid && !t.Orphan ? "Удаление профиля Windows" : "Удаление старого профиля " + sid;
                progress(t.Stage);
                live = NoAccount(t, batch, live);
                VerifyContents(t, live.PathPresent);
                if (t.Retry && live.PathPresent) live = NoAccount(t, batch, live);
                // A previous SID may already have removed the shared directory.
                // Keep the original stamp in the journal to reject replacements.
                string present = live.PathPresent ? t.Stamp : "";
                var item = new Target { Sid = sid, Path = t.Path, Stamp = present, Volume = t.Volume,
                    Related = new[] { t.Sid }.Concat(t.Related).Where(x => x != sid).ToArray() };
                if (live.Keys[sid] == ProfileKeys.Backup)
                {
                    t.Stage = "Подготовка оставшейся записи " + sid + ".bak";
                    progress(t.Stage);
                    host.PromoteBackup(item, () => NoAccount(t, batch, live));
                    live = NoAccount(t, batch, live, promoted: sid);
                    t.Stage = "Удаление профиля после обработки .bak";
                    VerifyContents(t, live.PathPresent);
                    if (t.Retry && live.PathPresent) live = NoAccount(t, batch, live);
                }
                var keys = live.Keys[sid];
                Win32Exception failure = null;
                ErrorLog.Note("DeleteProfileW | SID=" + sid + " путь=" + t.Path + " объект=" + present);
                try { host.DeleteProfile(item); ErrorLog.Note("DeleteProfileW завершён успешно"); }
                catch (Win32Exception ex) { ErrorLog.Note("DeleteProfileW | " + ErrorLog.Describe(ex)); failure = ex; }
                live = NoAccount(t, batch, live, deleted: sid);
                if (live.Keys.ContainsKey(sid))
                {
                    RecordRemaining(t);
                    if (keys == (ProfileKeys.Primary | ProfileKeys.Backup) && live.Keys[sid] == ProfileKeys.Backup)
                    {
                        t.Retry = live.PathPresent;
                        continue;
                    }
                    if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
                    throw new InvalidOperationException("Windows сохранила регистрацию " + sid +
                        ". Закройте программы пользователя и повторите очистку.");
                }
                t.Retry = false;
                if (failure != null)
                    progress("Регистрация снята. Проверяем оставшиеся файлы.");
            }
            return live;
        }

        private void FinishProfile(Plan confirmed, ISet<string> batch, Action<string> progress)
        {
            var t = confirmed.Target;
            var live = NoAccount(t, batch, confirmed);
            progress(t.Orphan ? "Существующие учётки не затрагиваются" : "Учётная запись отсутствует");
            foreach (string sid in new[] { t.Sid }.Concat(t.Related))
                live = RemoveRegistration(live, sid, batch, progress);
            if (live.Registrations.Length != 0)
                throw new InvalidOperationException("Профиль снова зарегистрирован. Папка сохранена.");
            if (live.PathPresent)
            {
                t.Stage = "Очистка оставшихся файлов";
                progress(t.Stage);
                live = NoAccount(t, batch, live);
                DeleteVerified(t, live.PathPresent, batch);
            }
            t.Stage = "Проверка результата очистки";
            if (NoAccount(t, batch).PathPresent)
                throw new IOException("Очистка не завершена. Проверьте остатки.");
        }

        private void DeleteVerified(Target t, bool present, ISet<string> batch)
        {
            if (!present) return;
            VerifyContents(t, present);
            if (t.Retry)
            {
                // A long inventory scan can outlive the snapshot used to authorize it.
                if (t.IsFileJob ? CheckOriginal(t, host.GetProfiles()) != t.Stamp : !NoAccount(t, batch).PathPresent)
                    throw new InvalidOperationException("Путь изменился во время проверки. Повтор остановлен.");
            }
            if (t.IsFileJob && t.Stamp.StartsWith("D-")) host.ProtectHomeFolders(t.Path, null, null);
            ErrorLog.Note("Удаление по дескриптору | " + t.Path + " объект=" + t.Stamp);
            try { host.DeleteTree(t); }
            catch { RecordRemaining(t); throw; }
        }

        // Diagnostics never issue another mutation and never replace the root error.
        internal void Diagnose(Target t)
        {
            if (!t.IsFileJob)
            {
                try { ErrorLog.State("После ошибки", t, host.Read()); }
                catch (Exception ex) { ErrorLog.Note("Состояние учётки не подтверждено | " + ErrorLog.Describe(ex)); }
            }
            if (t.Path.Length == 0 || t.Volume.Length == 0) return;
            try
            {
                if (!Paths.Same(t.Volume, host.Volume(t.Path)))
                {
                    ErrorLog.Note("После ошибки | исходный том не подтверждён.");
                    return;
                }
                string found = host.Identify(t.Path);
                ErrorLog.Note("После ошибки | объект на диске=" + (found == "" ? "отсутствует" : found));
            }
            catch (Exception ex) { ErrorLog.Note("Состояние пути не подтверждено | " + ErrorLog.Describe(ex)); }
        }

        internal bool PreviewFile(Target t)
        {
            if (t.Invalid || !t.IsFileJob || String.IsNullOrEmpty(t.Stamp)) throw new IOException("Ошибка задания.");
            string current = CheckOriginal(t, host.GetProfiles());
            VerifyContents(t, current.Length != 0);
            if (current.StartsWith("D-")) host.ProtectHomeFolders(t.Path, null, null);
            return current.Length != 0;
        }

        internal void RemoveFile(Target t)
        {
            t.Stage = "Проверка файла или папки";
            if (!PreviewFile(t))
            {
                if (t.Saved) ForgetCompleted(t);
                else t.Stage = "";
                return;
            }
            Track(t, "Удаление по пути", () => {
                DeleteVerified(t, CheckOriginal(t, host.GetProfiles()) != "", null);
                if (CheckOriginal(t, host.GetProfiles()) != "")
                    throw new IOException("Объект остался на диске.");
            });
        }
    }
}

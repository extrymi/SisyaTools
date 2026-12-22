using System;
using System.Collections.Generic;
using System.Linq;

namespace SisyaTools
{
    // Binds confirmed group names to SIDs. A failed operation is never replayed.
    internal sealed class AccountWriter
    {
        private readonly WindowsHost host;
        private readonly AccountDraft draft;
        private readonly string machine;
        private readonly Dictionary<string, string> aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private Account current;
        private HashSet<string> groups;
        private bool started;

        internal readonly List<string> Completed = new List<string>();
        internal string Stage = "Подготовка";
        internal string Sid { get { return current == null ? null : current.Sid; } }
        internal Snapshot Verified { get; private set; }
        internal bool CreationAttempted { get; private set; }
        internal Action<string> Progress { private get; set; }

        internal static AccountWriter Prepare(WindowsHost host, AccountDraft draft, out Plan previous)
        {
            // A preview authorizes no writes. Re-read Windows for an existing
            // account or old profile, and always after the user confirms.
            ErrorLog.Step("Проверка полей");
            bool freeAtOpen = draft.Creating && !draft.Opened.Users.Any(a => Paths.Same(a.Name, draft.Name));
            draft.Validate(freeAtOpen ? draft.Opened : host.Read());
            ErrorLog.Step("Проверка групп");
            var writer = new AccountWriter(host, draft);
            previous = null;
            if (draft.Creating)
            {
                ErrorLog.Step("Проверка пути профиля");
                previous = new CreationProfile(host).Preview(draft);
            }
            return writer;
        }

        internal AccountWriter(WindowsHost host, AccountDraft draft)
        {
            this.host = host;
            this.draft = draft;
            current = draft.Original;
            string builtin = draft.Opened.Users.Single(a => a.BuiltinAdmin).Sid;
            machine = builtin.Substring(0, builtin.LastIndexOf('-'));
            foreach (string key in draft.InitialGroups.Union(draft.Groups, StringComparer.OrdinalIgnoreCase))
            {
                string sid = Paths.Same(key, draft.Catalog.Admins) ? LocalGroups.AdminSid :
                    Paths.Same(key, draft.Catalog.Users) ? LocalGroups.UserSid : host.GroupSid(key, machine);
                aliases.Add(key, sid);
            }
        }

        private void Start(string stage)
        {
            Stage = stage;
            if (Progress != null) Progress(stage);
            ErrorLog.Step(stage);
            ErrorLog.Note("Начало | " + stage + " | SID=" + Sid);
        }

        private void Done()
        {
            Completed.Add(Stage);
            ErrorLog.Note("Подтверждено | " + Stage + " | SID=" + Sid + " флаги=" + current.Flags);
        }

        private static void Ensure(bool condition)
        {
            if (!condition) throw new InvalidOperationException("Состояние Windows отличается от ожидаемого. Проверьте карточку заново.");
        }

        private void CheckAliases()
        {
            // A group can be recreated under the same name or a standard
            // alias can be renamed while the confirmation screen is open.
            foreach (var pair in aliases)
            {
                if (host.GroupSid(pair.Key, machine) != pair.Value ||
                    Paths.Same(pair.Key, draft.Catalog.Admins) != (pair.Value == LocalGroups.AdminSid) ||
                    Paths.Same(pair.Key, draft.Catalog.Users) != (pair.Value == LocalGroups.UserSid))
                    throw new InvalidOperationException("Изменилась локальная группа " + pair.Key + ". Откройте карточку заново.");
            }
        }

        private void CheckGroups()
        {
            ErrorLog.Step("Членство в группах");
            Ensure(host.GroupsOf(current).SetEquals(groups));
            ErrorLog.Step("Сверка SID групп");
            CheckAliases();
        }

        private void CheckAccess(bool losingAccess)
        {
            var state = host.Read();
            var live = state.Users.SingleOrDefault(a => a.Sid == Sid);
            Ensure(live != null && live.Name == current.Name && live.Visible && !live.Service &&
                live.Flags == current.Flags && live.FullName == current.FullName &&
                live.Admin == groups.Contains(draft.Catalog.Admins) &&
                state.Operator == draft.Opened.Operator && state.RunAs == draft.Opened.RunAs &&
                state.MatchesLogons(Sid, draft.Opened.LoggedIn(Sid), draft.Opened.Logons));
            if (losingAccess && live.Admin) AccountDraft.RequireBackup(state, Sid);
            CheckGroups();
        }

        private void ChangeGroup(string key, bool add)
        {
            Start((add ? "Добавление в группу " : "Исключение из группы ") + key);
            bool admin = Paths.Same(key, draft.Catalog.Admins);
            Ensure(aliases.ContainsKey(key));
            if (!add) Ensure(groups.Count > 1 && (!admin || Sid != draft.Opened.RunAs));
            CheckAccess(!add && admin);
            host.ChangeGroup(current, key, add);
            if (add) groups.Add(key);
            else groups.Remove(key);
            CheckGroups();
            Done();
        }

        // Never adopt an unrelated edit as our new baseline. In particular a
        // concurrent disable must not turn into an implicit request to enable.
        private void Reload(uint expectedFlags, string name = null, string fullName = null, uint mayClear = 0)
        {
            var live = host.RequireIdentity(new Account { Name = name ?? current.Name, Sid = Sid });
            bool sameFullName = live.FullName == (fullName ?? current.FullName);
            uint optional = expectedFlags & mayClear;
            if (!sameFullName || (live.Flags | optional) != expectedFlags)
            {
                ErrorLog.Note("Несовпадение после записи | SID=" + Sid + " ожидались флаги=" + expectedFlags +
                    " получены=" + live.Flags + " полное имя совпало=" + sameFullName);
                throw new InvalidOperationException("Параметры учётки изменились во время сохранения. Откройте карточку заново.");
            }
            current = live;
        }

        private void Setting(string stage, uint flag, bool enabled)
        {
            Start(stage);
            bool losesAccess = (enabled && (flag == Account.DisabledFlag || flag == Account.ExpiredFlag ||
                flag == Account.NoChangeFlag)) ||
                (!enabled && flag == Account.PermanentFlag && groups.Contains(draft.Catalog.Admins) && !host.CanExpire(current));
            CheckAccess(losesAccess);
            ErrorLog.Step("Запись параметра - " + stage);
            host.SetFlag(current, flag, enabled);
            Reload(enabled ? current.Flags | flag : current.Flags & ~flag);
            Done();
        }

        private void NextLogon(bool enabled)
        {
            Setting("Смена при следующем входе", Account.ExpiredFlag, enabled);
        }

        internal void Save()
        {
            if (started) throw new InvalidOperationException("Откройте свежую карточку перед повтором.");
            started = true;
            Start("Повторная проверка перед записью");
            var state = host.Read();
            draft.Validate(state);
            ErrorLog.Note("Проверка записи | логин=" + draft.Name + " оператор=" + state.Operator +
                " запуск=" + state.RunAs + " создать=" + draft.Creating + " отключить=" + draft.Disabled +
                " бессрочный=" + draft.Permanent + " запрет смены=" + draft.NoChange +
                " смена при входе=" + draft.MustChange + " разблокировать=" + draft.Unlock +
                " запрошены группы=[" + String.Join(", ", draft.Groups) + "]");
            ErrorLog.Step("Проверка выбранных групп");
            CheckAliases();
            if (draft.Creating)
            {
                ErrorLog.Step("Проверка свободного пути и домашних папок");
                new CreationProfile(host).RequireFree(draft.Name, state);
                Start("Создание отключённой учётки");
                CreationAttempted = true;
                current = host.CreateDisabled(draft.Name, draft.Password, draft.Permanent, draft.NoChange);
                Ensure(current.Disabled && !state.Users.Any(a => a.Sid == Sid));
                Done();
                ErrorLog.Step("Начальные группы");
                groups = host.GroupsOf(current);
                // Windows can automatically assign Users. An unexpected membership
                // is not permission to remove it or to enable a privileged account.
                Ensure(groups.All(n => Paths.Same(n, draft.Catalog.Users)));
                if (groups.Contains(draft.Catalog.Users) && !aliases.ContainsKey(draft.Catalog.Users))
                    aliases.Add(draft.Catalog.Users, LocalGroups.UserSid);
                // Every following mutation starts with CheckAccess. With no
                // further mutations the final read verifies the disabled user.
            }
            else
            {
                groups = host.GroupsOf(current);
                Ensure(groups.SetEquals(draft.InitialGroups));
                ErrorLog.State("До сохранения", new Target { Name = current.Name, Sid = Sid }, state);
            }
            ErrorLog.Note("Исходные параметры | имя=" + current.Name + " флаги=" + current.Flags +
                          " группы=" + String.Join(", ", groups));

            if (current.Name != draft.Name)
            {
                Start("Переименование в " + draft.Name);
                CheckAccess(false);
                host.SetName(current, draft.Name, true);
                Reload(current.Flags, name: draft.Name);
                Done();
            }
            if (current.FullName != draft.FullName)
            {
                Start("Полное имя");
                CheckAccess(false);
                host.SetName(current, draft.FullName, false);
                Reload(current.Flags, fullName: draft.FullName);
                Done();
            }

            if (draft.Disabled && !current.Disabled)
                Setting("Отключение учётки", Account.DisabledFlag, true);
            // A rejected reset must never grant access with the old password.
            if (!draft.Creating && draft.Password != null)
            {
                Start("Сброс пароля");
                CheckAccess(!draft.Groups.Contains(draft.Catalog.Admins) || draft.MustChange ||
                    (draft.NoChange && !current.NoChange));
                host.ResetPassword(current, draft.Password);
                Done();
                Reload(current.Flags, mayClear: Account.ExpiredFlag | Account.LockedFlag);
            }
            if (current.Expired && !draft.MustChange) NextLogon(false);
            if (current.Permanent != draft.Permanent)
                Setting("Срок пароля", Account.PermanentFlag, draft.Permanent);
            if (current.NoChange != draft.NoChange)
                Setting("Право менять пароль", Account.NoChangeFlag, draft.NoChange);
            if (current.Expired != draft.MustChange) NextLogon(draft.MustChange);
            foreach (string name in draft.Groups.Where(n => !groups.Contains(n)).ToArray()) ChangeGroup(name, true);
            foreach (string name in groups.Where(n => !draft.Groups.Contains(n)).ToArray()) ChangeGroup(name, false);
            if (draft.Unlock && current.Locked)
                Setting("Разблокировка", Account.LockedFlag, false);
            if (current.Disabled && !draft.Disabled)
                Setting("Включение учётки", Account.DisabledFlag, false);
            Start("Контрольное чтение");
            var after = host.Read();
            var saved = after.Users.SingleOrDefault(a => a.Sid == Sid);
            ErrorLog.State("После сохранения", new Target { Name = draft.Name, Sid = Sid }, after);
            Ensure(saved != null && saved.Visible && !saved.Service && saved.Flags == current.Flags &&
                saved.Name == draft.Name && saved.FullName == draft.FullName &&
                saved.Disabled == draft.Disabled && saved.NoChange == draft.NoChange &&
                saved.Permanent == draft.Permanent && saved.Expired == draft.MustChange &&
                (!draft.Unlock || !saved.Locked) && saved.Admin == draft.Groups.Contains(draft.Catalog.Admins) &&
                groups.SetEquals(draft.Groups));
            CheckGroups();
            Verified = after;
            ErrorLog.Note("Проверено | имя=" + saved.Name + " флаги=" + saved.Flags +
                          " группы=" + String.Join(", ", draft.Groups));
        }
    }
}

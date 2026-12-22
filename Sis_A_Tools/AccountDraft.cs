using System;
using System.Collections.Generic;
using System.Linq;
using System.Security;

namespace SisyaTools
{
    internal enum AccountField { Other, Login, FullName, Groups, Password, MustChange, NoChange }

    internal sealed class AccountFieldError : InvalidOperationException
    {
        internal readonly AccountField Field;
        internal AccountFieldError(AccountField field, string reason) : base(reason) { Field = field; }
    }

    // One card, one target. Only AccountWriter can commit this draft.
    internal sealed class AccountDraft : IDisposable
    {
        internal readonly Snapshot Opened;
        internal readonly Account Original;
        internal readonly LocalGroups Catalog;
        internal readonly HashSet<string> InitialGroups, Groups;
        internal string Name, FullName;
        internal bool Disabled, NoChange, Permanent, MustChange, Unlock;
        internal SecureString Password { get; private set; }
        private bool restoreMustChange;

        internal bool Creating { get { return Original == null; } }
        internal bool Builtin { get { return !Creating && Original.BuiltinAdmin; } }
        internal bool Protected { get { return !Creating && (Original.Sid == Opened.Operator || Original.Sid == Opened.RunAs); } }

        internal AccountDraft(Snapshot opened, Account original, LocalGroups catalog, IEnumerable<string> groups)
        {
            Opened = opened;
            Original = original;
            Catalog = catalog;
            Name = Creating ? "" : Original.Name;
            FullName = Creating ? "" : Original.FullName;
            Disabled = !Creating && Original.Disabled;
            NoChange = Creating || Original.NoChange;
            Permanent = Creating || Original.Permanent;
            MustChange = !Creating && Original.Expired;
            Unlock = false;
            InitialGroups = new HashSet<string>(groups, StringComparer.OrdinalIgnoreCase);
            Groups = new HashSet<string>(InitialGroups, StringComparer.OrdinalIgnoreCase);
            if (Creating) Groups.Add(Catalog.Users);
        }

        internal static AccountDraft Open(Snapshot state, Account account)
        {
            var catalog = LocalGroups.Read();
            var groups = account == null ? new HashSet<string>() : Accounts.GroupsOf(account);
            if (account != null && groups.Contains(catalog.Admins) != account.Admin)
                throw new InvalidOperationException("Состав группы администраторов изменился. Обновите список.");
            return new AccountDraft(state, account, catalog, groups);
        }

        internal void SetPassword(SecureString value)
        {
            bool hadReset = Password != null;
            if (Password != null) Password.Dispose();
            Password = value;
            if (value != null) value.MakeReadOnly();
            if (Builtin && Original.Expired) MustChange = value == null;
            else if (!Creating && Original.Expired && !hadReset && value != null)
            {
                restoreMustChange = MustChange;
                MustChange = false;
            }
            else if (hadReset && value == null && restoreMustChange)
            {
                MustChange = true;
                restoreMustChange = false;
            }
        }

        public void Dispose() { SetPassword(null); }

        internal static void ValidateName(string name)
        {
            if (String.IsNullOrWhiteSpace(name)) throw new AccountFieldError(AccountField.Login, "Введите логин.");
            if (name.Length > 20) throw new AccountFieldError(AccountField.Login, "Сократите логин до 20 символов.");
            if (name.Trim() != name || name.EndsWith("."))
                throw new AccountFieldError(AccountField.Login, "Уберите пробелы по краям и точку в конце логина.");
            const string forbidden = "[]:;|=,+*?<>\"/\\";
            if (name.IndexOfAny(forbidden.ToCharArray()) >= 0)
                throw new AccountFieldError(AccountField.Login, "В логине нельзя использовать " + forbidden);
            if (!Paths.ValidPart(name))
                throw new AccountFieldError(AccountField.Login, "Логин зарезервирован Windows или содержит недопустимые символы.");
        }

        internal static void RequireBackup(Snapshot state, string sid)
        {
            if (!state.Users.Any(a => a.Sid != sid && a.AvailableAdmin))
                throw new InvalidOperationException("Должен остаться другой доступный локальный администратор.");
        }

        internal void Validate(Snapshot state)
        {
            if (String.IsNullOrEmpty(state.Operator) || String.IsNullOrEmpty(state.RunAs) ||
                state.Operator != Opened.Operator || state.RunAs != Opened.RunAs)
                throw new InvalidOperationException("Не подтверждены владелец сеанса и администратор запуска.");
            if (Creating || Name != Original.Name) ValidateName(Name);
            if (FullName.Length > 256 || FullName.Any(Char.IsControl))
                throw new AccountFieldError(AccountField.FullName, "Проверьте полное имя. Допустимо до 256 символов.");
            if (state.Users.Any(a => Paths.Same(a.Name, Name) && (Creating || a.Sid != Original.Sid)) ||
                Catalog.Names.Contains(Name)) throw new AccountFieldError(AccountField.Login, "Имя уже занято пользователем или группой.");
            if (Groups.Count == 0) throw new AccountFieldError(AccountField.Groups,
                "Выберите хотя бы одну группу. Для обычной учётной записи отметьте группу Пользователи.");
            if (!Groups.IsSubsetOf(Catalog.Names))
                throw new AccountFieldError(AccountField.Groups, "Неизвестная локальная группа. Откройте карточку заново.");
            if (MustChange && (Permanent || NoChange) && (Creating || Password != null ||
                Permanent != Original.Permanent || NoChange != Original.NoChange || !Original.Expired))
                throw new AccountFieldError(AccountField.MustChange, "Для смены при входе разрешите смену пароля и снимите галочку Бессрочный пароль.");
            if (Password != null && Password.Length == 0 && MustChange)
                throw new AccountFieldError(AccountField.Password, "Для смены при входе задайте временный пароль.");
            if (Creating)
            {
                if (Password == null) throw new AccountFieldError(AccountField.Password, "Введите пароль или явно выберите пустой пароль.");
                return;
            }

            var a0 = Original;
            var live = state.Users.SingleOrDefault(a => a.Sid == a0.Sid);
            if (live == null || !live.Visible || live.Service || live.Name != a0.Name ||
                live.FullName != a0.FullName || live.Flags != a0.Flags || live.Admin != a0.Admin ||
                live.Expires != a0.Expires || live.PasswordInDate != a0.PasswordInDate ||
                !state.MatchesLogons(a0.Sid, Opened.LoggedIn(a0.Sid), Opened.Logons))
                throw new InvalidOperationException("Учётка, её параметры или сеансы изменились. Откройте карточку заново.");
            bool losesAdmin = live.Admin && !Groups.Contains(Catalog.Admins);
            if (Protected && (Disabled != a0.Disabled || Name != a0.Name))
                throw new InvalidOperationException("Нельзя отключать или переименовывать владельца сеанса и администратора запуска.");
            if (losesAdmin && live.Sid == state.RunAs)
                throw new InvalidOperationException("Сначала смените администратора запуска через F2.");
            if (Builtin && (Name != a0.Name || FullName != a0.FullName || !InitialGroups.SetEquals(Groups) ||
                NoChange != a0.NoChange || Permanent != a0.Permanent || Unlock || (a0.Disabled && !Disabled) ||
                (MustChange != a0.Expired && (Password == null || MustChange))))
                throw new InvalidOperationException("Для встроенного администратора доступны только сброс пароля и отключение.");
            // Validate before the first write, especially before a simultaneous password reset.
            if (live.Admin && NoChange && !live.NoChange && !state.Users.Any(a => a.Sid != live.Sid && a.AvailableAdmin))
                throw new AccountFieldError(AccountField.NoChange,
                    "Нет другого доступного локального администратора. Снимите отметку Запретить смену пароля.");
            if (live.Admin && (losesAdmin || (Disabled && !live.Disabled) || (MustChange && (!live.Expired || Password != null))))
                RequireBackup(state, live.Sid);
            if (Unlock && !live.Locked) throw new InvalidOperationException("Учётка уже разблокирована.");
        }

        private static string Yes(bool value) { return value ? "да" : "нет"; }

        internal List<string> Changes()
        {
            var lines = new List<string>();
            if (Creating) lines.Add("Создать локальную учётку " + Name);
            else if (Original.Name != Name) lines.Add("Логин: " + Original.Name + " -> " + Name + " (папка останется прежней)");
            if (Creating || Original.FullName != FullName)
                lines.Add("Полное имя: " + (Creating ? "" : UiText.Visible(Original.FullName) + " -> ") +
                          (FullName.Length == 0 ? "(пусто)" : UiText.Visible(FullName)));
            foreach (string key in Groups.Where(g => !InitialGroups.Contains(g))) lines.Add("Добавить в группу " + key);
            foreach (string key in InitialGroups.Where(g => !Groups.Contains(g))) lines.Add("Исключить из группы " + key);
            Action<string, bool, bool> flag = (label, before, after) => {
                if (Creating || before != after) lines.Add(label + ": " + (Creating ? "" : Yes(before) + " -> ") + Yes(after));
            };
            flag("Отключена", !Creating && Original.Disabled, Disabled);
            flag("Запретить смену пароля", !Creating && Original.NoChange, NoChange);
            flag("Бессрочный пароль", !Creating && Original.Permanent, Permanent);
            flag("Сменить при входе", !Creating && Original.Expired, MustChange);
            if (Unlock) lines.Add("Разблокировать учётку");
            if (Password != null)
            {
                lines.Add(Password.Length == 0 ? "Пароль будет пустым!" : "Установить новый пароль");
                if (!Creating) lines.Add("При сбросе можно потерять доступ к файлам EFS и сохранённым данным входа.");
                if (!Creating && NoChange != Original.NoChange)
                    lines.Add("[!] Пароль изменится до изменения прав. Если Windows отклонит изменение прав, новый пароль останется в силе.");
            }
            return lines;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace SisyaTools
{
    internal sealed class ProxyBatch
    {
        internal ProxyUser User;
        internal ProxySettings Next;
        internal string Skip;
        internal bool Changed { get { return Skip == null && !User.Before.Same(Next); } }
        internal string Label { get { return UiText.Visible(User.Name) + "   " + User.Sid; } }

        internal static string[] Common(IEnumerable<ProxyUser> users)
        {
            var values = users.Select(user => user.Before.Values()).ToArray();
            var result = values[0];
            for (int i = 0; i < result.Length; ++i)
                if (values.Any(row => row[i] != result[i])) result[i] = null;
            return result;
        }

        internal static List<ProxyBatch> Prepare(IEnumerable<ProxyUser> users, ProxyDraft draft)
        {
            var changes = new List<ProxyBatch>();
            foreach (var user in users.GroupBy(u => u.Sid, StringComparer.OrdinalIgnoreCase).Select(g => g.First()))
            {
                var item = new ProxyBatch { User = user, Skip = user.Skip };
                if (item.Skip == null)
                {
                    try { item.Next = draft.Merge(user.Before); }
                    catch (InvalidOperationException ex) { item.Skip = ex.Message; }
                }
                changes.Add(item);
            }
            return changes;
        }

        internal string Run(Func<ProxyUser, ProxySettings, string> save)
        {
            if (Skip != null) return Label + " - пропуск. " + Skip;
            if (!Changed) return Label + " - без изменений.";
            try { return Label + " - " + save(User, Next); }
            catch (Exception ex) { return Label + " - не подтверждено. Проверьте свойства браузера. " +
                NetworkCommands.ChangeFailure("Проверка или запись LAN", ex); }
        }
    }
}

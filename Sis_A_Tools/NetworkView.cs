using System;
using System.Collections.Generic;

namespace SisyaTools
{
    // One snapshot serves all key presses and resizes until the operator changes the target or refreshes.
    internal sealed class NetworkView
    {
        private readonly NetworkAdapter adapter;
        private readonly NetworkSettings data;
        private readonly string notice, proxy;
        private readonly UiMenu actions = new UiMenu();
        private readonly int firstColumn;
        private int offset, pageSize, rowCount;

        internal NetworkView(NetworkAdapter adapter, NetworkSettings data, string notice, string proxy, int selected)
        {
            this.adapter = adapter;
            this.data = data;
            this.notice = notice;
            this.proxy = proxy;
            if (adapter != null)
            {
                actions.Add(1, "Настроить IPv4");
                actions.Add(2, "Настроить DNS");
                actions.Add(3, "Получать IP и DNS автоматически");
                if (adapter.Admin == NetworkAdapter.Up) actions.Add(4, "Отключить адаптер");
                if (adapter.Admin == NetworkAdapter.Down) actions.Add(4, "Включить адаптер");
                if (data.IPv6.HasValue) actions.Add(5, data.IPv6.Value ? "Отключить IPv6" : "Включить IPv6");
            }
            firstColumn = actions.Count;
            actions.Add(6, "Настроить прокси");
            actions.Add(7, "Очистить кеш DNS (весь ПК)");
            actions.Add(8, "Диагностика сети");
            actions.Add(9, "Сброс сети");
            actions.Add(0, "Узнать внешний IP");
            actions.Select(selected);
        }

        internal int Current { get { return actions.Current; } }

        internal int Input(ConsoleKey key)
        {
            if (key == ConsoleKey.PageUp) offset = Math.Max(0, offset - pageSize);
            if (key == ConsoleKey.PageDown && offset + pageSize < rowCount) offset += pageSize;
            return actions.Input(key);
        }

        private string Name
        {
            get { return UiText.Visible(String.IsNullOrWhiteSpace(adapter.Name) ? adapter.Id.ToString() : adapter.Name); }
        }

        private static void Field(List<UiLine> rows, int width, string label, string value)
        {
            rows.AddRange(UiLine.Field(label, String.IsNullOrWhiteSpace(value) ? NetworkSettings.Unknown : value, 15, width));
        }

        private void Addresses(List<UiLine> rows, int width)
        {
            if (data.Addresses == null || data.Addresses.Length == 0)
                Field(rows, width, "IPv4", data.Addresses == null ? null : "Нет адреса");
            else for (int i = 0; i < data.Addresses.Length; ++i)
            {
                Field(rows, width, "IPv4", data.Addresses[i]);
                Field(rows, width, "Маска", data.Masks != null && i < data.Masks.Length ? data.Masks[i] : null);
            }
            if (data.Gateways == null || data.Gateways.Length == 0)
                Field(rows, width, "Шлюз", data.Gateways == null ? null : "Нет");
            else foreach (string gateway in data.Gateways) Field(rows, width, "Шлюз", gateway);
            if (data.Dns == null || data.Dns.Length == 0)
                Field(rows, width, "DNS IPv4", data.Dns == null ? null : "Нет адресов");
            else for (int i = 0; i < data.Dns.Length; ++i)
                Field(rows, width, i == 0 ? "Основной DNS" : "DNS " + (i + 1), data.Dns[i]);
            Field(rows, width, "MAC-адрес", data.Mac);
        }

        private void Settings(List<UiLine> rows, int width)
        {
            Field(rows, width, "Режим IP", data.Dhcp == true ? "DHCP" : data.IpMode);
            if (adapter.Online) Field(rows, width, "Скорость", NetworkSettings.Speed(adapter.LinkSpeed));
            Field(rows, width, "IPv6", !data.IPv6.HasValue ? null : data.IPv6.Value ? "Включён" : "Отключён");
            Field(rows, width, "Режим DNS", data.DnsMode);
            Field(rows, width, "Прокси сеанса", proxy);
            if (adapter.Wireless && adapter.Online) Field(rows, width, "Сеть Wi-Fi", data.Wireless);
        }

        private List<UiLine> Details(int width, bool fullName)
        {
            var rows = new List<UiLine>();
            if (adapter == null)
            {
                foreach (string line in UiText.Wrap(UiText.Visible(notice), width)) rows.Add(new UiLine(line, Ink.Warning));
                Field(rows, width, "Прокси сеанса", proxy);
                return rows;
            }
            if (fullName) foreach (string part in UiText.Wrap(Name, width)) rows.Add(new UiLine(part));
            if (!String.IsNullOrWhiteSpace(adapter.Description))
                foreach (string part in UiText.Wrap(UiText.Visible(adapter.Description), width))
                    rows.Add(new UiLine(part, Ink.Label));
            if (width >= 76)
            {
                int cell = (width - 2) / 2;
                var left = new List<UiLine>();
                var right = new List<UiLine>();
                Addresses(left, cell);
                Settings(right, cell);
                for (int i = 0; i < Math.Max(left.Count, right.Count); ++i)
                {
                    var row = i < left.Count ? left[i] : new UiLine();
                    if (i < right.Count) row.Column(width - cell, right[i]);
                    rows.Add(row);
                }
            }
            else
            {
                Addresses(rows, width);
                Settings(rows, width);
            }
            foreach (string error in data.Errors)
                foreach (string line in UiText.Wrap("[!] " + UiText.Visible(error), width)) rows.Add(new UiLine(line, Ink.Warning));
            return rows;
        }

        private static List<UiLine> Hints(UiPage page, bool scrolling)
        {
            bool small = page.Width < 70;
            var hints = new List<UiLine> {
                UiLine.Hint("Enter", "Открыть"), UiLine.Hint("F4", small ? "Адаптер" : "Выбор адаптера"),
                UiLine.Hint("F5", "Обновить"), UiLine.Hint("F7", small ? "hosts" : "Редактор hosts"),
                UiLine.Hint("F6", small ? "Подключения Windows" : "Сетевые подключения Windows")
            };
            if (scrolling) hints.Add(UiLine.Hint("PgUp/PgDn", "Данные"));
            return page.Footer(hints);
        }

        internal UiPage Layout(int width, int height)
        {
            var page = new UiPage(width, height);
            if (page.Width < 37) return page.ResizeNotice();
            page.Header("Сеть");
            bool roomy = height >= 24 && page.Width >= 76;
            if (roomy) page.Rows.Add(new UiLine());
            bool fullName = false;
            if (adapter != null)
            {
                string state = adapter.Kind + " / " + adapter.State;
                int available = page.Width - state.Length - 2;
                fullName = Name.Length > available;
                page.Rows.Add(new UiLine(UiText.Fit(Name, available), Ink.Accent)
                    .Column(page.Width - state.Length, new UiLine(state, adapter.Online ? Ink.Success : Ink.Warning)));
            }
            else page.Rows.Add(new UiLine("Без выбранного адаптера", Ink.Accent));

            var details = Details(page.Width, fullName);
            var menu = actions.Rows(page.Width, firstColumn, "Настройки", "Инструменты");
            var footer = Hints(page, false);
            int room = height - page.Rows.Count - menu.Count - 2;
            rowCount = details.Count;
            if (rowCount > room - footer.Count) footer = Hints(page, true);
            pageSize = room - footer.Count;
            if (pageSize < 1) return page.ResizeNotice();
            offset = Math.Min(offset, rowCount - 1) / pageSize * pageSize;
            if (rowCount > pageSize)
            {
                string count = (offset / pageSize + 1) + "/" + ((rowCount - 1) / pageSize + 1);
                page.Rows[0].Column(page.Width - count.Length, new UiLine(count, Ink.Label));
            }
            if (roomy && rowCount < pageSize && adapter != null && !fullName && !String.IsNullOrWhiteSpace(adapter.Description))
                details.Insert(1, new UiLine());
            page.Rows.AddRange(details.GetRange(offset, Math.Min(pageSize, details.Count - offset)));
            if (rowCount > pageSize) page.PadTo(height - footer.Count - menu.Count - 2);
            page.Rows.Add(new UiLine());
            page.Rows.AddRange(menu);
            page.PadTo(height - footer.Count);
            page.Rows.AddRange(footer);
            return page;
        }
    }
}

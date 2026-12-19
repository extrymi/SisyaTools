using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using System.Collections.Generic;

namespace SisyaTools
{
    internal static class CardInput
    {
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr process);
        [DllImport("user32.dll")]
        private static extern IntPtr GetKeyboardLayout(uint thread);

        private static string Keyboard()
        {
            uint thread = GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero);
            int id = thread == 0 ? 0 : (int)(GetKeyboardLayout(thread).ToInt64() & 0xffff);
            string locale = "Раскладка неизвестна";
            try { if (id > 0) locale = CultureInfo.GetCultureInfo(id).TwoLetterISOLanguageName.ToUpperInvariant(); }
            catch (CultureNotFoundException) { locale = "Неизвестная раскладка"; }
            return locale + (Console.CapsLock ? "   CAPS LOCK ВКЛ" : "   Caps Lock выкл");
        }

        internal static UiPage SecretPage(int width, int height, bool repeat, string keyboard, bool filled, bool invalid)
        {
            var page = new UiPage(width, height);
            if (page.Width < 30) return page.ResizeNotice();
            page.Header("Карточка  /  Новый пароль");
            page.Rows.Add(new UiLine());
            page.Rows.Add(new UiLine(repeat ? "Повторите пароль" : "Введите новый пароль", Ink.Accent));
            page.Rows.Add(new UiLine(filled ? "[ *** ]  Ввод скрыт" : "[     ]  Пусто"));
            page.Rows.Add(new UiLine(UiText.Fit(keyboard, page.Width), Ink.Label));
            page.Rows.Add(new UiLine());
            var hints = new List<UiLine>();
            if (invalid) page.Rows.Add(new UiLine("[!] Ошибка ввода", Ink.Warning));
            else
            {
                if (!repeat)
                    foreach (var part in UiText.Wrap("Пустой ввод отменяет запланированную смену пароля.", page.Width, true))
                        page.Rows.Add(new UiLine(part));
                hints.Add(UiLine.Hint("Enter", "Принять"));
            }
            hints.Add(UiLine.Hint("Ctrl+U", "Очистить"));
            return page.Finish(page.Footer(hints, "Отменить"));
        }

        internal static string Text(string label, string initial, int limit = 512, string title = "Ввод значения")
        {
            return EditText(label, initial, limit, title) ?? initial;
        }

        // Esc must be distinguishable from accepting an empty or unchanged field.
        internal static string EditText(string label, string initial, int limit = 512, string title = "Ввод значения")
        {
            return new UiField(title, label, initial, limit).Read();
        }

        private static SecureString ReadSecret(bool repeat)
        {
            var secret = new SecureString();
            try
            {
                bool invalid = false;
                for (;;)
                {
                    string keyboard = Keyboard();
                    var key = UiConsole.ReadInput((width, height) =>
                        SecretPage(width, height, repeat, keyboard, secret.Length != 0, invalid), true, () => {
                            string next = Keyboard();
                            if (next == keyboard) return false;
                            keyboard = next;
                            return true;
                        });
                    if (key.Key == ConsoleKey.Escape) { secret.Dispose(); return null; }
                    if (key.Key == ConsoleKey.Enter)
                    {
                        if (invalid)
                            throw new InvalidOperationException("Недопустимый символ или слишком длинный пароль. Введите заново.");
                        secret.MakeReadOnly();
                        return secret;
                    }
                    if (key.KeyChar == '\u0015') { secret.Clear(); invalid = false; continue; }
                    // Finish consuming a rejected paste here. Its remainder must
                    // not become menu shortcuts or appear in another input field.
                    if (invalid) continue;
                    if (key.Key == ConsoleKey.Backspace)
                    {
                        for (int i = 0; i < key.Repeat && secret.Length > 0; ++i) secret.RemoveAt(secret.Length - 1);
                    }
                    else if (key.KeyChar != '\0')
                    {
                        if (Char.IsControl(key.KeyChar) || key.Repeat > 256 - secret.Length)
                        {
                            secret.Clear();
                            invalid = true;
                            continue;
                        }
                        for (int i = 0; i < key.Repeat; ++i) secret.AppendChar(key.KeyChar);
                    }
                }
            }
            catch { secret.Dispose(); throw; }
        }

        internal static bool Match(SecureString a, SecureString b)
        {
            if (a.Length != b.Length) return false;
            IntPtr x = Marshal.SecureStringToGlobalAllocUnicode(a);
            try
            {
                IntPtr y = Marshal.SecureStringToGlobalAllocUnicode(b);
                try
                {
                    int diff = 0;
                    for (int i = 0; i < a.Length; ++i)
                        diff |= Marshal.ReadInt16(x, i * 2) ^ Marshal.ReadInt16(y, i * 2);
                    return diff == 0;
                }
                finally { Marshal.ZeroFreeGlobalAllocUnicode(y); }
            }
            finally { Marshal.ZeroFreeGlobalAllocUnicode(x); }
        }

        internal static void Password(AccountDraft draft)
        {
            using (var first = ReadSecret(false))
            {
                if (first == null) return;
                if (first.Length == 0) { draft.SetPassword(null); return; }
                using (var second = ReadSecret(true))
                {
                    if (second == null) return;
                    if (!Match(first, second))
                        throw new InvalidOperationException("Пароли не совпадают. Черновик не изменён.");
                    draft.SetPassword(first.Copy());
                }
            }
        }
    }
}

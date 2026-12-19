using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace SisyaTools
{
    internal struct UiKey
    {
        internal ConsoleKey Key;
        internal char KeyChar;
        internal int Repeat;
    }

    internal static class UiConsole
    {
        private const int StandardOutput = -11;
        private const int StandardInput = -10;
        private const int KeyEvent = 1;
        private static readonly HashSet<ConsoleKey> Held = new HashSet<ConsoleKey>();

        [StructLayout(LayoutKind.Explicit, Size = 20, CharSet = CharSet.Unicode)]
        private struct InputRecord
        {
            [FieldOffset(0)] internal ushort Kind;
            [FieldOffset(4)] internal int Down;
            [FieldOffset(8)] internal ushort Repeat;
            [FieldOffset(10)] internal ushort Code;
            [FieldOffset(14)] internal char Character;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNumberOfConsoleInputEvents(IntPtr input, out uint count);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool ReadConsoleInputW(IntPtr input, out InputRecord record, uint count, out uint read);

        [StructLayout(LayoutKind.Sequential)]
        private struct Cell { internal ushort Character, Attributes; }

        [StructLayout(LayoutKind.Sequential)]
        private struct Size { internal short X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct Region { internal short Left, Top, Right, Bottom; }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetStdHandle(int id);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool WriteConsoleOutputW(IntPtr output, [In] Cell[] cells,
            Size size, Size origin, ref Region region);

        internal static bool LayoutValid()
        {
            return Marshal.SizeOf(typeof(InputRecord)) == 20 && Marshal.SizeOf(typeof(Cell)) == 4 && Marshal.SizeOf(typeof(Size)) == 4 &&
                Marshal.SizeOf(typeof(Region)) == 8;
        }

        internal static ushort Color(Ink ink, ConsoleColor background)
        {
            bool light = background == ConsoleColor.Gray || background == ConsoleColor.White ||
                background == ConsoleColor.Cyan || background == ConsoleColor.Yellow || background == ConsoleColor.Green;
            ConsoleColor foreground;
            switch (ink)
            {
                case Ink.Selected:
                    foreground = light ? ConsoleColor.White : ConsoleColor.Black;
                    background = light ? ConsoleColor.DarkBlue : ConsoleColor.Cyan;
                    break;
                case Ink.Accent: foreground = light ? ConsoleColor.DarkBlue : ConsoleColor.Cyan; break;
                case Ink.Label: foreground = light ? ConsoleColor.Black : ConsoleColor.Gray; break;
                case Ink.Warning: foreground = light ? ConsoleColor.DarkRed : ConsoleColor.Yellow; break;
                case Ink.Error: foreground = light ? ConsoleColor.DarkRed : ConsoleColor.Red; break;
                case Ink.Success: foreground = light ? ConsoleColor.Black : ConsoleColor.Green; break;
                default: foreground = light ? ConsoleColor.Black : ConsoleColor.White; break;
            }
            if (foreground == background) foreground = light ? ConsoleColor.Black : ConsoleColor.White;
            return (ushort)(((int)background << 4) | (int)foreground);
        }

        private static Cell[] Cells(UiPage page, int width, ConsoleColor background)
        {
            var cells = new Cell[width * page.Height];
            var space = new Cell { Character = ' ', Attributes = Color(Ink.Normal, background) };
            for (int i = 0; i < cells.Length; ++i) cells[i] = space;
            for (int y = 0; y < page.Rows.Count; ++y)
            {
                if (y >= page.Height || page.Rows[y].Length > page.Width)
                    throw new InvalidOperationException("Строка не помещается в окно.");
                int next = y * width + page.Margin;
                foreach (var part in page.Rows[y].Parts)
                {
                    ushort color = Color(part.Key, background);
                    foreach (char c in part.Value)
                        cells[next++] = new Cell { Character = c, Attributes = color };
                }
            }
            return cells;
        }

        // A single rectangle does not advance the caret, scroll the last row or change the console palette.
        private static bool Paint(UiPage page, int width)
        {
            var cells = Cells(page, width, Console.BackgroundColor);
            var size = new Size { X = checked((short)width), Y = checked((short)page.Height) };
            var region = new Region { Left = (short)Console.WindowLeft, Top = (short)Console.WindowTop };
            region.Right = (short)(region.Left + width - 1);
            region.Bottom = (short)(region.Top + page.Height - 1);
            if (!WriteConsoleOutputW(GetStdHandle(StandardOutput), cells, size, new Size(), ref region))
            {
                int code = Marshal.GetLastWin32Error();
                if (width != Console.WindowWidth || page.Height != Console.WindowHeight) return false;
                throw new Win32Exception(code);
            }
            if (region.Right - region.Left + 1 == width && region.Bottom - region.Top + 1 == page.Height) return true;
            if (width == Console.WindowWidth && page.Height == Console.WindowHeight)
                throw new IOException("Окно консоли отображается не полностью.");
            return false;
        }

        internal static UiPage Progress(int width, int height, string title, string message, bool cancel)
        {
            var page = new UiPage(width, height);
            if (page.Width < 24 || height < 7) return page.ResizeNotice(cancel ? "Остановить" : null);
            page.Header(title);
            page.Rows.Add(new UiLine());
            // Full paths are available before and after the operation. Keep its actual controls visible here.
            int capacity = Math.Min(3, height - 6) * page.Width;
            foreach (string row in UiText.Wrap(UiText.Fit(UiText.Visible(message), capacity), page.Width))
                page.Rows.Add(new UiLine(row));
            return page.Finish(cancel ? page.Footer(new UiLine[0], "Остановить") :
                new List<UiLine> { page.Rule(), new UiLine("Подождите...", Ink.Label) });
        }

        internal static void Wait(string title, string message, bool cancel = false)
        {
            for (;;)
            {
                int width = Console.WindowWidth;
                if (Paint(Progress(width, Console.WindowHeight, title, message, cancel), width)) return;
            }
        }

        // Consume key-up events as well. A held key may generate many separate key-downs.
        internal static bool Press(HashSet<ConsoleKey> held, ConsoleKey key, bool down, bool typing = false)
        {
            if (!down) { held.Remove(key); return false; }
            if (held.Contains(key)) return false;
            if (key == ConsoleKey.UpArrow || key == ConsoleKey.DownArrow ||
                key == ConsoleKey.LeftArrow || key == ConsoleKey.RightArrow ||
                key == ConsoleKey.PageUp || key == ConsoleKey.PageDown) return true;
            if (!typing || key == ConsoleKey.Enter || key == ConsoleKey.Escape ||
                key == ConsoleKey.F4 || key == ConsoleKey.F10) held.Add(key);
            return true;
        }

        internal static bool TryKey(bool typing, out UiKey key)
        {
            key = new UiKey();
            IntPtr input = GetStdHandle(StandardInput);
            uint count;
            if (!GetNumberOfConsoleInputEvents(input, out count)) throw new Win32Exception(Marshal.GetLastWin32Error());
            while (count-- > 0)
            {
                InputRecord record;
                uint read;
                if (!ReadConsoleInputW(input, out record, 1, out read)) throw new Win32Exception(Marshal.GetLastWin32Error());
                if (read == 0 || record.Kind != KeyEvent) continue;
                // Pasted Unicode need not have a virtual key. Alt+numpad completes on Alt release.
                bool altCode = record.Code == 0x12 && record.Down == 0 && record.Character != 0;
                if (!Enum.IsDefined(typeof(ConsoleKey), (int)record.Code) && (!typing || record.Character == 0)) continue;
                var code = (ConsoleKey)record.Code;
                if (!Press(Held, code, record.Down != 0 || altCode, typing)) continue;
                key.Key = code;
                key.KeyChar = record.Character;
                key.Repeat = typing && !Held.Contains(code) ? Math.Max(1, (int)record.Repeat) : 1;
                return true;
            }
            return false;
        }

        internal static ConsoleKey Read(Func<int, int, UiPage> layout)
        {
            return ReadInput(layout, false).Key;
        }

        internal static UiKey ReadInput(Func<int, int, UiPage> layout, bool typing = true, Func<bool> changed = null)
        {
            bool visible = Console.CursorVisible;
            try
            {
                for (;;)
                {
                    int width = Console.WindowWidth, height = Console.WindowHeight;
                    var page = layout(width, height);
                    if (Console.CursorVisible) Console.CursorVisible = false;
                    if (!Paint(page, width)) continue;
                    if (page.CursorRow >= 0)
                    {
                        try
                        {
                            Console.SetCursorPosition(Console.WindowLeft + page.Margin + page.CursorColumn,
                                Console.WindowTop + page.CursorRow);
                            Console.CursorVisible = true;
                        }
                        catch (ArgumentOutOfRangeException)
                        {
                            if (width == Console.WindowWidth && height == Console.WindowHeight) throw;
                            continue;
                        }
                    }
                    while (width == Console.WindowWidth && height == Console.WindowHeight)
                    {
                        UiKey key;
                        if (!TryKey(typing, out key))
                        {
                            Thread.Sleep(35);
                            if (changed != null && changed()) break;
                            continue;
                        }
                        if (key.Key == ConsoleKey.Escape) return key;
                        if (typing && key.Key != ConsoleKey.Enter && key.Key != ConsoleKey.F10) return key;
                        if (width != Console.WindowWidth || height != Console.WindowHeight) break;
                        if (!page.TooSmall) return key;
                    }
                }
            }
            finally { if (Console.CursorVisible != visible) Console.CursorVisible = visible; }
        }
    }
}

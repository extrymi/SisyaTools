using System;
using System.Collections.Generic;

namespace SisyaTools
{
    // Commands are stored in reading order, first the left column, then the right.
    internal sealed class UiMenu
    {
        private readonly List<int> digits = new List<int>();
        private readonly List<string> labels = new List<string>();
        private int index, split;

        internal int Current { get { return digits[index]; } }
        internal int Count { get { return digits.Count; } }

        internal void Add(int digit, string label)
        {
            digits.Add(digit);
            labels.Add(label);
        }

        internal void Select(int digit)
        {
            index = Math.Max(0, digits.IndexOf(digit));
        }

        internal static int Digit(ConsoleKey key)
        {
            if (key >= ConsoleKey.D0 && key <= ConsoleKey.D9) return key - ConsoleKey.D0;
            if (key >= ConsoleKey.NumPad0 && key <= ConsoleKey.NumPad9) return key - ConsoleKey.NumPad0;
            return -1;
        }

        internal int Input(ConsoleKey key)
        {
            switch (key)
            {
                case ConsoleKey.Enter: return Current;
                case ConsoleKey.Home: index = 0; break;
                case ConsoleKey.End: index = Count - 1; break;
                case ConsoleKey.UpArrow:
                    if (index > 0 && index != split) --index;
                    break;
                case ConsoleKey.DownArrow:
                    if (index + 1 < Count && index + 1 != split) ++index;
                    break;
                case ConsoleKey.LeftArrow:
                    if (split > 0 && index >= split) index = Math.Min(index - split, split - 1);
                    break;
                case ConsoleKey.RightArrow:
                    if (index < split) index = Math.Min(index + split, Count - 1);
                    break;
                default:
                    int digit = Digit(key);
                    if (digits.Contains(digit)) return digit;
                    break;
            }
            return -1;
        }

        private UiLine Choice(int i, int width)
        {
            return UiLine.Choice(digits[i].ToString(), labels[i], i == index, width);
        }

        internal List<UiLine> Groups(int width, int firstColumn, string first, string second)
        {
            split = 0;
            var rows = new List<UiLine> { new UiLine(first, Ink.Accent) };
            for (int i = 0; i < Count; ++i)
            {
                if (i == firstColumn)
                {
                    rows.Add(new UiLine());
                    rows.Add(new UiLine(second, Ink.Accent));
                }
                rows.Add(Choice(i, Math.Min(44, width)));
            }
            return rows;
        }

        internal List<UiLine> Rows(int width, int firstColumn, string left, string right)
        {
            var rows = new List<UiLine>();
            int cell = (width - 2) / 2;
            split = firstColumn;
            if (split == Count || labels.Exists(text => text.Length + 6 > cell)) split = 0;
            if (split == 0)
            {
                for (int i = 0; i < Count; ++i) rows.Add(Choice(i, width));
                return rows;
            }
            int next = width - cell;
            rows.Add(new UiLine(left, Ink.Accent).Column(next, new UiLine(right, Ink.Accent)));
            for (int i = 0; i < Math.Max(split, Count - split); ++i)
            {
                var row = i < split ? Choice(i, cell) : new UiLine();
                if (split + i < Count) row.Column(next, Choice(split + i, cell));
                rows.Add(row);
            }
            return rows;
        }
    }
}

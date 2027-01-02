using System;
using System.Collections.Generic;
using System.Text;

namespace SuixinNotepad.Core
{
    internal sealed class FindOptions
    {
        public string Find { get; set; } = "";
        public string Replace { get; set; } = "";
        public bool MatchCase { get; set; }
        public bool WrapAround { get; set; }
        public bool Up { get; set; }

        public StringComparison Comparison => MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
    }

    /// <summary>一处匹配：在正文中的起点和所在的逻辑行号（从 1 开始）。</summary>
    internal readonly struct SearchMatch
    {
        public SearchMatch(int start, int line)
        {
            Start = start;
            Line = line;
        }

        public int Start { get; }
        public int Line { get; }
    }

    /// <summary>正文中的一段范围。</summary>
    internal readonly struct TextRange
    {
        public TextRange(int start, int length)
        {
            Start = start;
            Length = length;
        }

        public int Start { get; }
        public int Length { get; }
    }

    /// <summary>匹配所在行的摘录，分为匹配之前、匹配和匹配之后三段。</summary>
    internal sealed class SearchSnippet
    {
        public SearchSnippet(string before, string match, string after)
        {
            Before = before;
            Match = match;
            After = after;
        }

        public string Before { get; }
        public string Match { get; }
        public string After { get; }
    }

    /// <summary>查找、替换和行定位。查找下一个的规则与 Windows 记事本一致。</summary>
    internal static class TextSearch
    {
        private const int SnippetBefore = 40;
        private const int SnippetAfter = 200;

        /// <summary>
        /// 从当前选区出发查找下一个匹配。向下从选区末尾开始，向上从选区开头之前开始。
        /// 返回匹配起点，找不到返回 -1。
        /// </summary>
        public static int FindNext(string text, FindOptions options, int selectionStart, int selectionLength)
        {
            string query = options.Find;
            if (query.Length == 0 || text.Length == 0) return -1;

            if (!options.Up)
            {
                int from = Math.Min(selectionStart + selectionLength, text.Length);
                int hit = text.IndexOf(query, from, options.Comparison);
                if (hit < 0 && options.WrapAround) hit = text.IndexOf(query, 0, options.Comparison);
                return hit;
            }
            else
            {
                // LastIndexOf 的起点是匹配可以结束的最后位置
                int end = selectionStart - 1;
                int hit = end >= 0 ? text.LastIndexOf(query, end, end + 1, options.Comparison) : -1;
                if (hit < 0 && options.WrapAround) hit = text.LastIndexOf(query, text.Length - 1, text.Length, options.Comparison);
                return hit;
            }
        }

        /// <summary>按出现顺序列出全部匹配，互不重叠，与 ReplaceAll 会替换的位置相同。</summary>
        public static List<SearchMatch> FindAll(string text, FindOptions options)
        {
            var matches = new List<SearchMatch>();
            string query = options.Find;
            if (query.Length == 0) return matches;

            int line = 1;
            int counted = 0;
            for (int hit = text.IndexOf(query, 0, options.Comparison); hit >= 0;
                 hit = text.IndexOf(query, hit + query.Length, options.Comparison))
            {
                for (; counted < hit; counted++) if (text[counted] == '\n') line++;
                matches.Add(new SearchMatch(hit, line));
            }
            return matches;
        }

        /// <summary>
        /// 摘录匹配所在的行。行很长时匹配前保留 SnippetBefore 字、匹配后保留 SnippetAfter 字，截断处用省略号表示。
        /// </summary>
        public static SearchSnippet Snippet(string text, int start, int length)
        {
            int end = start + length;
            int from = Math.Max(0, start - SnippetBefore);
            int lineBreak = start == from ? -1 : text.LastIndexOf('\n', start - 1, start - from);
            if (lineBreak >= 0) from = lineBreak + 1;
            bool cutBefore = from > 0 && text[from - 1] != '\n';
            if (cutBefore && char.IsLowSurrogate(text[from])) from++;

            int to = Math.Min(text.Length, end + SnippetAfter);
            lineBreak = text.IndexOf('\n', end, to - end);
            if (lineBreak >= 0) to = lineBreak;
            bool cutAfter = to < text.Length && text[to] != '\n';
            if (cutAfter && to > end && char.IsHighSurrogate(text[to - 1])) to--;

            string before = text.Substring(from, start - from).Replace('\t', ' ');
            return new SearchSnippet(
                cutBefore ? "…" + before : before.TrimStart(),
                text.Substring(start, length).Replace('\t', ' '),
                text.Substring(end, to - end).Replace('\t', ' ') + (cutAfter ? "…" : ""));
        }

        /// <summary>替换全部匹配，返回新文本与替换次数。</summary>
        public static string ReplaceAll(string text, FindOptions options, out int count)
        {
            count = 0;
            string query = options.Find;
            if (query.Length == 0) return text;

            var sb = new StringBuilder(text.Length);
            int pos = 0;
            while (true)
            {
                int hit = text.IndexOf(query, pos, options.Comparison);
                if (hit < 0) break;
                sb.Append(text, pos, hit - pos).Append(options.Replace);
                pos = hit + query.Length;
                count++;
            }
            if (count == 0) return text;
            sb.Append(text, pos, text.Length - pos);
            return sb.ToString();
        }

        /// <summary>第 line 行（从 1 开始）的起始下标；超出总行数返回 -1。</summary>
        public static int LineStart(string text, int line)
        {
            if (line < 1) return -1;
            int index = 0;
            for (int current = 1; current < line; current++)
            {
                int nl = text.IndexOf('\n', index);
                if (nl < 0) return -1;
                index = nl + 1;
            }
            return index;
        }
    }
}

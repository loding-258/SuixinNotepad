using System;
using System.Collections.Generic;
using System.Text;

namespace SuixinNotepad.Core
{
    /// <summary>JSON 语法错误。Message 可直接展示，Position 是出错处在正文中的下标。</summary>
    internal sealed class JsonSyntaxException : Exception
    {
        public JsonSyntaxException(string message, int position) : base(message)
        {
            Position = position;
        }

        public int Position { get; }
    }

    /// <summary>对象或数组中连续的若干项。Position 是第一项的起点，First 是它的序号。</summary>
    internal readonly struct JsonItems
    {
        public JsonItems(int position, int first, int count, bool keyed)
        {
            Position = position;
            First = first;
            Count = count;
            Keyed = keyed;
        }

        public int Position { get; }
        public int First { get; }
        public int Count { get; }

        /// <summary>各项带有键名（属于对象）。</summary>
        public bool Keyed { get; }
    }

    /// <summary>一个值在正文中的位置。</summary>
    internal readonly struct JsonNode
    {
        public JsonNode(int keyStart, int keyEnd, int start, int end, int count)
        {
            KeyStart = keyStart;
            KeyEnd = keyEnd;
            Start = start;
            End = end;
            Count = count;
        }

        /// <summary>键名的范围，包含引号。数组中的项和最外层的值没有键名，为 -1。</summary>
        public int KeyStart { get; }
        public int KeyEnd { get; }

        public int Start { get; }
        public int End { get; }

        /// <summary>对象或数组的项数，其他值为 0。</summary>
        public int Count { get; }

        public bool HasKey => KeyStart >= 0;

        /// <summary>这一项的起点，有键名时从键名算起。</summary>
        public int ItemStart => HasKey ? KeyStart : Start;
    }

    /// <summary>
    /// 一份语法正确的 JSON 正文。按 RFC 8259 严格检查，只记录正文，不为每个值建立对象：
    /// 结构在展开时才从对应的范围中读出，所以大文件不会额外占用大量内存。
    /// 检查和读取都不用递归，嵌套很深时不会耗尽调用栈。数字、重复的键和键的顺序都保持原文。
    /// </summary>
    internal sealed class JsonText
    {
        private const int IndentWidth = 2;

        private JsonText(string text)
        {
            Text = text;
            Check();
            Root = ReadItem(SkipSpace(0), keyed: false);
        }

        /// <summary>检查语法。有错误时抛 JsonSyntaxException。</summary>
        public static JsonText Parse(string text) => new JsonText(text);

        public string Text { get; }

        public JsonNode Root { get; }

        #region 检查语法

        private void Check()
        {
            // 尚未结束的各层括号，true 表示对象
            var open = new Stack<bool>();
            int pos = SkipSpace(0);
            if (pos == Text.Length) throw new JsonSyntaxException("没有 JSON 内容", 0);

            while (true)
            {
                // 此处应为一个值。遇到非空的对象或数组时进入下一层，继续读它的第一个值
                char c = At(pos);
                if (c == '{' || c == '[')
                {
                    bool isObject = c == '{';
                    pos = SkipSpace(pos + 1);
                    if (At(pos) != (isObject ? '}' : ']'))
                    {
                        open.Push(isObject);
                        if (isObject) pos = CheckKey(pos);
                        continue;
                    }
                    pos++;
                }
                else
                {
                    pos = CheckScalar(pos);
                }

                // 一个值已结束：依次结束外层，直到遇到逗号
                while (true)
                {
                    pos = SkipSpace(pos);
                    if (open.Count == 0)
                    {
                        if (pos < Text.Length) throw new JsonSyntaxException("JSON 结束后还有多余的内容", pos);
                        return;
                    }
                    bool isObject = open.Peek();
                    char close = isObject ? '}' : ']';
                    c = At(pos);
                    if (c == close)
                    {
                        open.Pop();
                        pos++;
                        continue;
                    }
                    if (c != ',')
                        throw new JsonSyntaxException(pos == Text.Length ? "缺少结尾的 " + close : "此处缺少逗号或 " + close, pos);
                    int comma = pos;
                    pos = SkipSpace(pos + 1);
                    if (At(pos) == close) throw new JsonSyntaxException("最后一项后面多了逗号", comma);
                    if (isObject) pos = CheckKey(pos);
                    break;
                }
            }
        }

        /// <summary>检查键名和冒号，返回值的起点。</summary>
        private int CheckKey(int pos)
        {
            if (At(pos) != '"')
                throw new JsonSyntaxException(pos == Text.Length ? "缺少结尾的 }" : "此处应为双引号括起的键名", pos);
            pos = SkipSpace(CheckString(pos));
            if (At(pos) != ':') throw new JsonSyntaxException("键名后面缺少冒号", pos);
            return SkipSpace(pos + 1);
        }

        private int CheckScalar(int pos)
        {
            char c = At(pos);
            if (c == '"') return CheckString(pos);
            if (c == '-' || IsDigit(c)) return CheckNumber(pos);
            if (pos == Text.Length) throw new JsonSyntaxException("内容不完整，此处应为一个值", pos);
            if (c == '\'') throw new JsonSyntaxException("字符串必须使用双引号", pos);
            if (c == '/') throw new JsonSyntaxException("JSON 中不能有注释", pos);

            int end = SkipWord(pos);
            foreach (string word in new[] { "true", "false", "null" })
            {
                if (end - pos == word.Length && string.CompareOrdinal(Text, pos, word, 0, word.Length) == 0) return end;
            }
            throw new JsonSyntaxException("此处应为一个值", pos);
        }

        private int CheckString(int start)
        {
            int pos = start + 1;
            while (pos < Text.Length)
            {
                char c = Text[pos];
                if (c == '"') return pos + 1;
                if (c == '\n') break;
                if (c < ' ') throw new JsonSyntaxException("字符串中的控制字符需要转义", pos);
                if (c != '\\')
                {
                    pos++;
                    continue;
                }
                c = At(pos + 1);
                int length = 2;
                if (c == 'u')
                {
                    length = 6;
                    for (int i = 2; i < length; i++)
                        if (!Uri.IsHexDigit(At(pos + i))) throw new JsonSyntaxException("\\u 后面应为四位十六进制数", pos);
                }
                else if ("\"\\/bfnrt".IndexOf(c) < 0)
                {
                    throw new JsonSyntaxException("字符串中的转义符无效", pos);
                }
                pos += length;
            }
            throw new JsonSyntaxException("字符串缺少结尾的双引号", start);
        }

        private int CheckNumber(int start)
        {
            int pos = start;
            if (At(pos) == '-') pos++;
            bool valid = IsDigit(At(pos));
            if (At(pos) == '0') pos++;
            else pos = SkipDigits(pos);
            if (valid && At(pos) == '.')
            {
                pos++;
                valid = IsDigit(At(pos));
                pos = SkipDigits(pos);
            }
            if (valid && (At(pos) == 'e' || At(pos) == 'E'))
            {
                pos++;
                if (At(pos) == '+' || At(pos) == '-') pos++;
                valid = IsDigit(At(pos));
                pos = SkipDigits(pos);
            }
            // 正确的数字后面不会紧跟字母、数字或小数点，如 01、1.2.3
            if (!valid || SkipWord(pos) > pos) throw new JsonSyntaxException("数字格式不正确", start);
            return pos;
        }

        #endregion

        #region 读取结构

        /// <summary>对象或数组的全部项。</summary>
        public JsonItems ItemsOf(JsonNode node) =>
            new JsonItems(SkipSpace(node.Start + 1), 0, node.Count, Text[node.Start] == '{');

        /// <summary>依次读出各项。耗时与这些项的正文长度成正比。</summary>
        public IEnumerable<JsonNode> Read(JsonItems items)
        {
            int pos = items.Position;
            for (int i = 0; i < items.Count; i++)
            {
                if (i > 0) pos = SkipSpace(SkipSpace(pos) + 1);
                JsonNode node = ReadItem(pos, items.Keyed);
                yield return node;
                pos = node.End;
            }
        }

        private JsonNode ReadItem(int pos, bool keyed)
        {
            int keyStart = -1, keyEnd = -1;
            if (keyed)
            {
                keyStart = pos;
                keyEnd = SkipString(pos);
                pos = SkipSpace(SkipSpace(keyEnd) + 1);
            }
            int end = SkipValue(pos, out int count);
            return new JsonNode(keyStart, keyEnd, pos, end, count);
        }

        /// <summary>返回值的终点。count 是对象或数组的项数。</summary>
        private int SkipValue(int pos, out int count)
        {
            count = 0;
            char c = Text[pos];
            if (c == '"') return SkipString(pos);
            if (c != '{' && c != '[') return SkipWord(pos);

            int first = SkipSpace(pos + 1);
            if (Text[first] == '}' || Text[first] == ']') return first + 1;
            count = 1;
            int depth = 1;
            pos = first;
            while (depth > 0)
            {
                switch (Text[pos])
                {
                    case '"':
                        pos = SkipString(pos);
                        continue;
                    case '{':
                    case '[':
                        depth++;
                        break;
                    case '}':
                    case ']':
                        depth--;
                        break;
                    case ',':
                        if (depth == 1) count++;
                        break;
                }
                pos++;
            }
            return pos;
        }

        /// <summary>
        /// 键名或值的单行预览。字符串中的转义符还原成对应的字符，控制字符显示为空格，超过 maxLength 时截断。
        /// </summary>
        public string Preview(int start, int end, int maxLength)
        {
            var result = new StringBuilder();
            for (int pos = start; pos < end;)
            {
                if (result.Length >= maxLength)
                {
                    if (char.IsHighSurrogate(result[result.Length - 1])) result.Length--;
                    return result.Append('…').ToString();
                }
                char c = Text[pos++];
                if (c == '\\')
                {
                    c = Text[pos++];
                    switch (c)
                    {
                        case 'u':
                            c = (char)Convert.ToInt32(Text.Substring(pos, 4), 16);
                            pos += 4;
                            break;
                        case 'b':
                        case 'f':
                        case 'n':
                        case 'r':
                        case 't':
                            c = ' ';
                            break;
                    }
                }
                result.Append(char.IsControl(c) ? ' ' : c);
            }
            return result.ToString();
        }

        #endregion

        #region 格式化与压缩

        /// <summary>
        /// 重新排布空白：indented 为 true 时每项一行并缩进，否则去掉全部空白。其余内容与原文逐字相同。
        /// position 是原文中的下标，返回时换成同一处内容在结果中的下标。结果过大时抛 FileTooLargeException。
        /// </summary>
        public string Rewrite(bool indented, ref int position)
        {
            var result = new StringBuilder(Text.Length);
            int depth = 0;
            int moved = -1;
            for (int pos = SkipSpace(0); pos < Text.Length;)
            {
                char c = Text[pos];
                int end = c == '"' ? SkipString(pos) : Math.Max(pos + 1, SkipWord(pos));
                int next = SkipSpace(end);
                bool closing = c == '}' || c == ']';
                if (closing && indented && !IsOpening(result[result.Length - 1])) NewLine(result, --depth);

                if (moved < 0 && position < end) moved = result.Length + Math.Max(0, position - pos);
                result.Append(Text, pos, end - pos);

                if (indented)
                {
                    bool emptyContainer = IsOpening(c) && (Text[next] == '}' || Text[next] == ']');
                    if (IsOpening(c) && !emptyContainer) NewLine(result, ++depth);
                    else if (c == ',') NewLine(result, depth);
                    else if (c == ':') result.Append(' ');
                }
                pos = next;
            }
            // 保留文件末尾的换行
            if (indented && Text[Text.Length - 1] == '\n') result.Append('\n');
            position = moved < 0 ? result.Length : moved;
            return result.ToString();
        }

        private static bool IsOpening(char c) => c == '{' || c == '[';

        private static void NewLine(StringBuilder result, int depth)
        {
            // 嵌套很深时，缩进会让结果按层数的平方变长
            long length = (long)result.Length + 1 + (long)depth * IndentWidth;
            if (length > TextFile.MaxFileSize) throw new FileTooLargeException(length);
            result.Append('\n').Append(' ', depth * IndentWidth);
        }

        #endregion

        #region 扫描

        /// <summary>pos 处的字符，超出末尾时为 NUL（不会出现在正确的 JSON 中）。</summary>
        private char At(int pos) => pos < Text.Length ? Text[pos] : '\0';

        private int SkipSpace(int pos)
        {
            while (pos < Text.Length && (Text[pos] == ' ' || Text[pos] == '\n' || Text[pos] == '\r' || Text[pos] == '\t')) pos++;
            return pos;
        }

        /// <summary>跳过已检查过的字符串，返回结尾引号之后的位置。</summary>
        private int SkipString(int pos)
        {
            for (pos++; Text[pos] != '"'; pos++)
                if (Text[pos] == '\\') pos++;
            return pos + 1;
        }

        /// <summary>跳过数字或 true、false、null。</summary>
        private int SkipWord(int pos)
        {
            while (pos < Text.Length && (char.IsLetterOrDigit(Text[pos]) || Text[pos] == '.' || Text[pos] == '+' || Text[pos] == '-')) pos++;
            return pos;
        }

        private int SkipDigits(int pos)
        {
            while (IsDigit(At(pos))) pos++;
            return pos;
        }

        private static bool IsDigit(char c) => c >= '0' && c <= '9';

        #endregion
    }
}

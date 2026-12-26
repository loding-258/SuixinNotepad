using System.Linq;
using SuixinNotepad.Core;
using Xunit;

namespace SuixinNotepad.Tests
{
    public class TextSearchTests
    {
        private const string Text = "abc ABC abc";

        [Fact]
        public void 向下查找从选区末尾开始_可循环()
        {
            var o = new FindOptions { Find = "abc", MatchCase = true, WrapAround = true };
            Assert.Equal(8, TextSearch.FindNext(Text, o, 0, 3));
            Assert.Equal(0, TextSearch.FindNext(Text, o, 8, 3));
            o.WrapAround = false;
            Assert.Equal(-1, TextSearch.FindNext(Text, o, 8, 3));
        }

        [Fact]
        public void 向上查找从选区开头之前开始()
        {
            var o = new FindOptions { Find = "abc", MatchCase = false, Up = true, WrapAround = false };
            Assert.Equal(4, TextSearch.FindNext(Text, o, 8, 3));
            Assert.Equal(0, TextSearch.FindNext(Text, o, 4, 3));
            Assert.Equal(-1, TextSearch.FindNext(Text, o, 0, 3));
            o.WrapAround = true;
            Assert.Equal(8, TextSearch.FindNext(Text, o, 0, 3));
        }

        [Fact]
        public void 全部替换区分大小写并返回次数()
        {
            string result = TextSearch.ReplaceAll(Text, new FindOptions { Find = "abc", Replace = "x", MatchCase = true }, out int count);
            Assert.Equal("x ABC x", result);
            Assert.Equal(2, count);
            TextSearch.ReplaceAll(Text, new FindOptions { Find = "abc", Replace = "x" }, out count);
            Assert.Equal(3, count);
        }

        [Fact]
        public void 查找全部列出每处匹配的位置和行号()
        {
            const string text = "abc x ABC\n\naaaa\nabc";
            var matches = TextSearch.FindAll(text, new FindOptions { Find = "abc" });
            Assert.Equal(new[] { 0, 6, 16 }, matches.ConvertAll(m => m.Start));
            Assert.Equal(new[] { 1, 1, 4 }, matches.ConvertAll(m => m.Line));
            Assert.Equal(2, TextSearch.FindAll(text, new FindOptions { Find = "abc", MatchCase = true }).Count);
            Assert.Equal(new[] { 11, 13 }, TextSearch.FindAll(text, new FindOptions { Find = "aa" }).ConvertAll(m => m.Start));
            Assert.Empty(TextSearch.FindAll(text, new FindOptions { Find = "没有" }));
        }

        [Fact]
        public void 匹配摘录只含所在行且截断长行()
        {
            SearchSnippet snippet = TextSearch.Snippet("上一行\n\t这里有词，后文\n下一行", 8, 1);
            Assert.Equal("这里有", snippet.Before);
            Assert.Equal("词", snippet.Match);
            Assert.Equal("，后文", snippet.After);

            string text = string.Concat(Enumerable.Repeat("😀", 100)) + "a词" + string.Concat(Enumerable.Repeat("😀", 150));
            snippet = TextSearch.Snippet(text, 201, 1);
            Assert.Equal("…" + string.Concat(Enumerable.Repeat("😀", 19)) + "a", snippet.Before);
            Assert.Equal(string.Concat(Enumerable.Repeat("😀", 100)) + "…", snippet.After);
        }

        [Fact]
        public void 行首位置()
        {
            Assert.Equal(0, TextSearch.LineStart("a\nbb\nc", 1));
            Assert.Equal(5, TextSearch.LineStart("a\nbb\nc", 3));
            Assert.Equal(-1, TextSearch.LineStart("a\nbb\nc", 4));
        }
    }
}

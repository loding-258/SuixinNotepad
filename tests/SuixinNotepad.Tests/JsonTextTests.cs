using System.Linq;
using SuixinNotepad.Core;
using Xunit;

namespace SuixinNotepad.Tests
{
    public class JsonTextTests
    {
        [Theory]
        [InlineData("", 0)]
        [InlineData("{\"a\": 1", 7)]
        [InlineData("{\"a\" 1}", 5)]
        [InlineData("{\"a\": }", 6)]
        [InlineData("{a: 1}", 1)]
        [InlineData("[1, 2,]", 5)]
        [InlineData("[1 2]", 3)]
        [InlineData("[1, 2}", 5)]
        [InlineData("[01]", 1)]
        [InlineData("[1.]", 1)]
        [InlineData("[-]", 1)]
        [InlineData("[1e+]", 1)]
        [InlineData("[True]", 1)]
        [InlineData("[nullx]", 1)]
        [InlineData("['a']", 1)]
        [InlineData("[1] 2", 4)]
        [InlineData("[1, // 注释\n2]", 4)]
        [InlineData("[\"a\n\"]", 1)]
        [InlineData("[\"a\tb\"]", 3)]
        [InlineData("[\"\\x\"]", 2)]
        [InlineData("[\"\\u12g4\"]", 2)]
        [InlineData("[\"\\", 2)]
        public void 语法错误指出位置(string text, int position)
        {
            Assert.Equal(position, Assert.Throws<JsonSyntaxException>(() => JsonText.Parse(text)).Position);
        }

        [Fact]
        public void 逐级读出各项的位置和项数()
        {
            const string text = " { \"名\" : [1, {\"x\": [2, 3]}, \"],\\\"\"], \"a\": -0.5e+3, \"a\": {} } ";
            JsonText json = JsonText.Parse(text);
            Assert.Equal(3, json.Root.Count);
            JsonNode[] members = json.Read(json.ItemsOf(json.Root)).ToArray();
            Assert.Equal(new[] { "\"名\"", "\"a\"", "\"a\"" }, members.Select(m => text.Substring(m.KeyStart, m.KeyEnd - m.KeyStart)));
            Assert.Equal("-0.5e+3", text.Substring(members[1].Start, members[1].End - members[1].Start));
            Assert.Equal(new[] { 3, 0, 0 }, members.Select(m => m.Count));
            JsonNode[] elements = json.Read(json.ItemsOf(members[0])).ToArray();
            Assert.Equal(new[] { "1", "{\"x\": [2, 3]}", "\"],\\\"\"" }, elements.Select(e => text.Substring(e.Start, e.End - e.Start)));
        }

        [Fact]
        public void 预览还原转义符并截断()
        {
            const string text = "\"\\u4e2d\\n\\\"文\\ud83d\\ude00尾\"";
            JsonText json = JsonText.Parse(text);
            Assert.Equal("\"中 \"文😀尾\"", json.Preview(json.Root.Start, json.Root.End, 100));
            Assert.Equal("\"中 \"文…", json.Preview(json.Root.Start, json.Root.End, 6));
        }

        [Fact]
        public void 格式化和压缩只改变空白()
        {
            const string compact = "{\"b\":[1.50,1e400,{}],\"a\":\"x : , \\u4e2d\",\"a\":[],\"c\":{\"d\":null}}";
            const string indented = "{\n  \"b\": [\n    1.50,\n    1e400,\n    {}\n  ],\n  \"a\": \"x : , \\u4e2d\",\n  \"a\": [],\n  \"c\": {\n    \"d\": null\n  }\n}";
            int position = compact.IndexOf("400");
            Assert.Equal(indented, JsonText.Parse(compact).Rewrite(true, ref position));
            Assert.Equal(indented.IndexOf("400"), position);
            Assert.Equal(compact, JsonText.Parse(indented + "\n").Rewrite(false, ref position));
            Assert.Equal(compact.IndexOf("400"), position);
            Assert.Equal(indented + "\n", JsonText.Parse(indented + "\n").Rewrite(true, ref position));
        }

        [Fact]
        public void 嵌套极深时不耗尽调用栈且拒绝过大的结果()
        {
            string text = new string('[', 1000000) + new string(']', 1000000);
            JsonText json = JsonText.Parse(text);
            Assert.Equal(1, json.Root.Count);
            int position = 0;
            Assert.Equal(text, json.Rewrite(false, ref position));
            Assert.Throws<FileTooLargeException>(() => json.Rewrite(true, ref position));
        }
    }
}

using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using SuixinNotepad.UI;
using Xunit;

namespace SuixinNotepad.Tests
{
    /// <summary>
    /// 验证编辑器对 RichEdit 的几个关键假设：纯文本模式、换行与字符下标对齐、多级撤销。
    /// RichEdit 需要在 STA 线程中创建，使用 TOM 的测试编入同一组，避免并发释放 COM 类型信息。
    /// </summary>
    [Collection("Windows 界面")]
    public class NoteEditorTests
    {
        private static void OnSta(Action<NoteEditor> test)
        {
            Exception? error = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using (var form = new Form())
                    using (var editor = new NoteEditor { Dock = DockStyle.Fill })
                    {
                        form.Controls.Add(editor);
                        IntPtr unused = editor.Handle;
                        test(editor);
                    }
                }
                catch (Exception ex)
                {
                    error = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
        }

        /// <summary>类纸风格使用富文本模式，正文的存取、撤消和滚动应与原生风格一致。</summary>
        private static void OnEveryStyle(Action<NoteEditor> test)
        {
            foreach (UiStyle style in UiStyle.All)
            {
                OnSta(editor =>
                {
                    editor.ApplyLook(LookOf(style));
                    test(editor);
                });
            }
        }

        private static EditorLook LookOf(UiStyle style)
        {
            var normal = new Font("Consolas", 11f);
            return new EditorLook(style, style.FontName == null ? normal : style.CreateFont(), normal);
        }

        [Fact]
        public void 读写全文时换行统一为LF且长度与控件一致()
        {
            OnEveryStyle(editor =>
            {
                editor.SetText("第一行\n第二行\n\n末行");
                Assert.Equal("第一行\n第二行\n\n末行", editor.GetText());
                Assert.Equal(editor.GetText().Length, editor.TextLength);
                Assert.False(editor.CanUndo);
            });
        }

        [Fact]
        public void 频繁交替的中英文能快速载入且仍可编辑和撤销()
        {
            OnSta(editor =>
            {
                editor.Font = new Font("Consolas", 11f);
                // 约 1 MB。逐段绑定字体时，这个样本仅写入控件就需要约 10 秒。
                const string row = "第1234章 太阳升起 2026年12月22日，大家聚在一起，讨论关于ABC协会会员的12项提议。\n";
                string text = string.Concat(Enumerable.Repeat(row, 9500)) + "末尾😀\uFFFD";
                var watch = Stopwatch.StartNew();
                editor.SetText(text);
                watch.Stop();

                Assert.True(watch.ElapsedMilliseconds < 3000, "混排文本载入耗时 " + watch.ElapsedMilliseconds + " ms");
                Assert.Equal(text, editor.GetText());
                Assert.False(editor.CanUndo);
                Assert.False(editor.Modified);
                editor.Select(editor.TextLength, 0);
                editor.ReplaceSelection("新增");
                Assert.Equal("新增", editor.GetTextRange(text.Length, editor.TextLength));
                Assert.Equal(FontAt(editor, 0), FontAt(editor, text.Length));
                editor.Undo();
                Assert.Equal(text, editor.GetText());

                editor.SetText("中文abc");
                Assert.Equal(NoteEditor.DefaultCjkFace, FontAt(editor, 0));
            });
        }

        [Fact]
        public void 大段粘贴撤销和重做后新输入的字体跟随正文()
        {
            OnSta(editor =>
            {
                editor.Font = new Font("Consolas", 11f);
                const string original = "中文abc";
                string text = string.Concat(Enumerable.Repeat("混排123", 15000));
                editor.SetText(original);
                editor.Select(editor.TextLength, 0);
                editor.ReplaceSelection(text);
                editor.Undo();
                Assert.Equal(original, editor.GetText());
                editor.Redo();
                int end = editor.TextLength;
                editor.Select(end, 0);
                editor.ReplaceSelection("字");
                Assert.Equal(FontAt(editor, original.Length), FontAt(editor, end));
                editor.Undo();
                editor.Undo();
                Assert.Equal(original, editor.GetText());
                editor.Select(editor.TextLength, 0);
                editor.ReplaceSelection("汉");
                Assert.Equal(NoteEditor.DefaultCjkFace, FontAt(editor, editor.TextLength - 1));
            });
        }

        [Fact]
        public void CRLF文本写入后同样按单字符换行处理()
        {
            OnEveryStyle(editor =>
            {
                editor.SetText("a\r\nb");
                Assert.Equal("a\nb", editor.GetText());
                Assert.Equal(3, editor.TextLength);
            });
        }

        [Fact]
        public void 光标行列按逻辑行计算()
        {
            OnEveryStyle(editor =>
            {
                editor.SetText("abc\nde\nfghij");
                editor.Select(9, 0);
                editor.GetCaretLineColumn(out int line, out int column);
                Assert.Equal(3, line);
                Assert.Equal(3, column);
                Assert.Equal("de", editor.GetTextRange(4, 6));
            });
        }

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [Fact]
        public void 从右往左选中时光标在选区开头()
        {
            OnEveryStyle(editor =>
            {
                editor.SetText("abc\nde\nfghij");
                // EM_SETSEL：锚点在第 3 行第 3 列，光标停在第 2 行第 1 列
                SendMessage(editor.Handle, 0x00B1, (IntPtr)9, (IntPtr)4);
                editor.GetCaretLineColumn(out int line, out int column);
                Assert.Equal(2, line);
                Assert.Equal(1, column);

                editor.Select(4, 5);
                editor.GetCaretLineColumn(out line, out column);
                Assert.Equal(3, line);
                Assert.Equal(3, column);
            });
        }

        [Fact]
        public void 自动换行时行列仍按逻辑行计算()
        {
            OnEveryStyle(editor =>
            {
                editor.WrapLines = true;
                string longLine = new string('x', 2000);
                editor.SetText(longLine + "\nend");
                editor.Select(1500, 0);
                editor.GetCaretLineColumn(out int line, out int column);
                Assert.Equal(1, line);
                Assert.Equal(1501, column);

                editor.Select(editor.TextLength, 0);
                editor.GetCaretLineColumn(out line, out column);
                Assert.Equal(2, line);
                Assert.Equal(4, column);
            });
        }

        [Theory]
        [InlineData(420, 100)]
        [InlineData(100, 500)]
        public void 编辑区能容纳更多行后文末仍位于视口底部(int tallerHeight, int initialZoom)
        {
            OnEveryStyle(editor =>
            {
                Form form = Assert.IsType<Form>(editor.Parent);
                form.ClientSize = new Size(640, 100);
                editor.ZoomPercent = initialZoom;
                string text = string.Concat(Enumerable.Repeat("中文正文\n", 180)) + "最后一行";
                editor.SetText(text);
                int selectionStart = text.Length - 3;
                editor.Select(selectionStart, 3);
                const int verticalScroll = 0x0115;
                const int scrollToBottom = 7;
                SendMessage(editor.Handle, verticalScroll, (IntPtr)scrollToBottom, IntPtr.Zero);

                if (initialZoom == 100)
                    form.ClientSize = new Size(640, tallerHeight);
                else
                    editor.ZoomPercent = 100;

                int lastLineY = editor.GetPositionFromCharIndex(text.Length - 1).Y;
                Assert.InRange(lastLineY, editor.ClientSize.Height / 2, editor.ClientSize.Height - 1);
                Assert.Equal(text, editor.GetText());
                Assert.Equal(selectionStart, editor.SelectionStart);
                Assert.Equal(3, editor.SelectionLength);
            });
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ImeCharPosition
        {
            public int Size, CharPos, X, Y, LineHeight, Left, Top, Right, Bottom;
        }

        /// <summary>微软拼音开始组字时用这个请求查询光标位置，RichEdit 会滚动没有完整露出的光标行。</summary>
        [Theory]
        [InlineData(1)]
        [InlineData(17)]
        [InlineData(400)]
        public void 末行被遮住时输入法查询光标位置只滚到末行完整可见(int hiddenPixels)
        {
            OnEveryStyle(editor =>
            {
                Form form = Assert.IsType<Form>(editor.Parent);
                form.ClientSize = new Size(640, 415);
                editor.SetText(string.Concat(Enumerable.Repeat("中文正文\n", 200)) + "末行");
                editor.Select(editor.TextLength, 0);
                const int verticalScroll = 0x0115;
                const int scrollToBottom = 7;
                SendMessage(editor.Handle, verticalScroll, (IntPtr)scrollToBottom, IntPtr.Zero);
                int bottomY = editor.GetPositionFromCharIndex(0).Y;
                SetScrollY(editor, -bottomY - hiddenPixels);
                Assert.Equal(bottomY + hiddenPixels, editor.GetPositionFromCharIndex(0).Y);

                QueryImeCharPosition(editor, 0);

                Assert.Equal(bottomY, editor.GetPositionFromCharIndex(0).Y);
            });
        }

        [Theory]
        [InlineData(2)]
        [InlineData(5)]
        public void 拼音折到窗口外的下一行时查询位置不滚动(int charPos)
        {
            OnEveryStyle(editor =>
            {
                Form form = Assert.IsType<Form>(editor.Parent);
                form.ClientSize = new Size(640, 415);
                editor.WrapLines = true;
                string before = string.Concat(Enumerable.Repeat("短句\n\n", 20));
                editor.SetText(before + new string('写', 300) + "\n\n下一段");
                int line = editor.GetLineFromCharIndex(before.Length) + 2;
                int nextRow = editor.GetFirstCharIndexFromLine(line + 1);
                editor.Select(nextRow - 1, 0);
                // 光标所在行的底边与窗口底边对齐，下一行刚好在窗口外
                int origin = editor.GetPositionFromCharIndex(0).Y;
                SetScrollY(editor, editor.GetPositionFromCharIndex(nextRow).Y - origin - editor.ClientSize.Height);
                int top = editor.GetPositionFromCharIndex(0).Y;

                QueryImeCharPosition(editor, charPos);

                Assert.Equal(top, editor.GetPositionFromCharIndex(0).Y);
            });
        }

        /// <summary>模拟输入法查询组字中第 charPos 个字符的屏幕位置。</summary>
        private static void QueryImeCharPosition(NoteEditor editor, int charPos)
        {
            var query = new ImeCharPosition { Size = Marshal.SizeOf(typeof(ImeCharPosition)), CharPos = charPos };
            IntPtr buffer = Marshal.AllocHGlobal(query.Size);
            try
            {
                Marshal.StructureToPtr(query, buffer, false);
                const int imeRequest = 0x0288;
                const int queryCharPosition = 6;
                SendMessage(editor.Handle, imeRequest, (IntPtr)queryCharPosition, buffer);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        [Fact]
        public void 定位匹配时保留上下文且已可见时不滚动()
        {
            OnEveryStyle(editor =>
            {
                Form form = Assert.IsType<Form>(editor.Parent);
                form.ClientSize = new Size(640, 415);
                const string row = "中文正文\n";
                editor.SetText(string.Concat(Enumerable.Repeat(row, 200)));

                editor.SelectAndReveal(100 * row.Length, 2);
                int middle = editor.GetPositionFromCharIndex(100 * row.Length).Y;
                Assert.InRange(middle, 415 / 4, 415 / 2);

                editor.SelectAndReveal(101 * row.Length, 2);
                Assert.Equal(middle, editor.GetPositionFromCharIndex(100 * row.Length).Y);

                // 文末的匹配完整可见，且窗口里仍是满屏正文
                editor.SelectAndReveal(199 * row.Length, 2);
                Assert.InRange(editor.GetPositionFromCharIndex(199 * row.Length).Y, 415 / 2, 415 - 15);
                editor.SelectAndReveal(0, 2);
                Assert.InRange(editor.GetPositionFromCharIndex(0).Y, 0, 5);
            });
        }

        private static void SetScrollY(NoteEditor editor, int y)
        {
            const int setScrollPos = 0x0400 + 222;
            IntPtr point = Marshal.AllocHGlobal(8);
            try
            {
                Marshal.WriteInt32(point, 0, 0);
                Marshal.WriteInt32(point, 4, y);
                SendMessage(editor.Handle, setScrollPos, IntPtr.Zero, point);
            }
            finally
            {
                Marshal.FreeHGlobal(point);
            }
        }

        [Fact]
        public void 垂直制表符和替换字符原样保存()
        {
            OnEveryStyle(editor =>
            {
                const string text = "a\vb\uFFFDc\td\n\u00A0e";
                Assert.True(NoteEditor.CanHold(text));
                editor.SetText(text);
                Assert.Equal(text, editor.GetText());
                Assert.Equal(text, editor.GetTextRange(0, editor.TextLength));
                Assert.Equal(text.Length, editor.TextLength);
            });
        }

        [Theory]
        [InlineData("\u2028")]
        [InlineData("\u2029")]
        [InlineData("\uFFFC")]
        [InlineData("\uFDD0")]
        [InlineData("\uFDEF")]
        public void 编辑器会改写的字符能被识别(string special)
        {
            OnEveryStyle(editor =>
            {
                string text = "a" + special + "b";
                Assert.False(NoteEditor.CanHold(text));
                // 前提假设：写入控件后确实会被改写，否则就不必只读打开这类文件
                editor.SetText(text);
                Assert.NotEqual(text, editor.GetText());
            });
        }

        [Fact]
        public void 内嵌空字符不能原样保存但可显示后续正文()
        {
            OnEveryStyle(editor =>
            {
                const string text = "开头\0结尾";
                Assert.False(NoteEditor.CanHold(text));
                editor.ReadOnly = true;
                editor.SetText(text);
                Assert.Equal("开头\uFFFD结尾", editor.GetText());
            });
        }

        [Fact]
        public void 支持多级撤销与重做()
        {
            OnEveryStyle(editor =>
            {
                editor.SetText("");
                editor.ReplaceSelection("一");
                editor.Select(editor.TextLength, 0);
                editor.ReplaceSelection("\n二");
                editor.Undo();
                Assert.Equal("一", editor.GetText());
                editor.Undo();
                Assert.Equal("", editor.GetText());
                editor.Redo();
                Assert.Equal("一", editor.GetText());
            });
        }

        [Fact]
        public void 整体替换可以撤销()
        {
            OnEveryStyle(editor =>
            {
                editor.SetText("原文");
                editor.ReplaceAllUndoable("新内容\n两行");
                Assert.Equal("新内容\n两行", editor.GetText());
                editor.Undo();
                Assert.Equal("原文", editor.GetText());
            });
        }

        [Fact]
        public void 以RTF开头的内容按纯文本保存()
        {
            OnEveryStyle(editor =>
            {
                const string rtf = @"{\rtf1\ansi hello}";
                editor.SetText(rtf);
                Assert.Equal(rtf, editor.GetText());
            });
        }

        [Fact]
        public void 切换风格后正文选区和修改标记不变()
        {
            OnSta(editor =>
            {
                const string text = "{\\rtf1 第一行}\n\n  中文 abc\t末行\n";
                editor.SetText(text);
                editor.Select(14, 3);
                foreach (UiStyle style in new[] { UiStyle.Letter, UiStyle.PlainPaper, UiStyle.Native, UiStyle.Letter })
                {
                    editor.Modified = style == UiStyle.Letter;
                    editor.ApplyLook(LookOf(style));
                    Assert.Equal(text, editor.GetText());
                    Assert.Equal(14, editor.SelectionStart);
                    Assert.Equal(3, editor.SelectionLength);
                    Assert.Equal(style == UiStyle.Letter, editor.Modified);
                    editor.SelectAll();
                    Assert.Equal(text.Length, editor.SelectionLength);
                    editor.Select(14, 3);
                }
            });
        }

        [Fact]
        public void 类纸风格载入长文档不会随长度急剧变慢()
        {
            OnSta(editor =>
            {
                editor.ApplyLook(LookOf(UiStyle.PlainPaper));
                string text = string.Concat(Enumerable.Repeat("第1234章 2026年12月22日，讨论关于ABC协会会员的12项提议。\n", 10000));
                var watch = System.Diagnostics.Stopwatch.StartNew();
                editor.SetText(text);
                Assert.True(watch.ElapsedMilliseconds < 3000, "载入用了 " + watch.ElapsedMilliseconds + " 毫秒");
                Assert.Equal(text, editor.GetText());
            });
        }

        [Theory]
        [InlineData(null)]
        [InlineData("Consolas")]
        public void 类纸风格中键入的字母使用当前字体(string? chosen)
        {
            OnSta(editor =>
            {
                var font = new Font(chosen ?? UiStyle.Letter.FontName!, 13f);
                editor.ApplyLook(new EditorLook(UiStyle.Letter, font, font));
                editor.SetText("中文");
                editor.Select(2, 0);
                SendMessage(editor.Handle, 0x0102, (IntPtr)'b', (IntPtr)1);
                Assert.Equal("中文b", editor.GetText());
                Assert.Equal(font.Name, FontAt(editor, 2));
            });
        }

        [Fact]
        public void 类纸风格的行高固定且编辑后保持()
        {
            OnSta(editor =>
            {
                editor.ApplyLook(LookOf(UiStyle.Letter));
                editor.SetText("中文\nabc\n\n中文 abc\n末行");
                editor.Select(2, 0);
                editor.ReplaceSelection("\n插入");
                int[] rows = Enumerable.Range(0, 6).Select(i => editor.GetPositionFromCharIndex(editor.GetFirstCharIndexFromLine(i)).Y).ToArray();
                int height = rows[1] - rows[0];
                Assert.True(height > editor.Font.Height * 1.4, "行高 " + height);
                Assert.All(Enumerable.Range(1, 5), i => Assert.Equal(height, rows[i] - rows[i - 1]));
            });
        }

        private static string FontAt(NoteEditor editor, int index)
        {
            editor.Select(index, 1);
            return editor.SelectionFont?.Name ?? "(混合)";
        }

        [Fact]
        public void 所选字体不含中文时中文使用微软雅黑_拉丁字符使用所选字体()
        {
            OnSta(editor =>
            {
                editor.Font = new Font("Consolas", 11f);
                editor.SetText("abc中文");
                Assert.Equal("Consolas", FontAt(editor, 0));
                Assert.Equal(NoteEditor.DefaultCjkFace, FontAt(editor, 3));

                editor.Select(editor.TextLength, 0);
                editor.ReplaceSelection("汉");
                Assert.Equal(NoteEditor.DefaultCjkFace, FontAt(editor, editor.TextLength - 1));
            });
        }

        [Fact]
        public void 中文字体随所选字体切换且可切回()
        {
            OnSta(editor =>
            {
                editor.Font = new Font("Consolas", 11f);
                editor.SetText("abc中文");

                editor.Font = new Font("KaiTi", 12f);
                Assert.Equal("楷体", editor.CjkFace);
                Assert.Equal("楷体", FontAt(editor, 3));

                editor.Font = new Font("Lucida Console", 12f);
                Assert.Equal("Lucida Console", FontAt(editor, 0));
                Assert.Equal(NoteEditor.DefaultCjkFace, FontAt(editor, 3));
            });
        }
    }
}

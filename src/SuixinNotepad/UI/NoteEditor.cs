using System;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SuixinNotepad.UI
{
    /// <summary>编辑器的外观。bulkFont 用于很长的文档，见 NoteEditor.SlowFontLength。</summary>
    internal sealed class EditorLook
    {
        public EditorLook(UiStyle style, Font font, Font bulkFont)
        {
            Style = style;
            Font = font;
            BulkFont = bulkFont;
        }

        public UiStyle Style { get; }
        public Font Font { get; }
        public Font BulkFont { get; }
    }

    /// <summary>
    /// 纯文本编辑器：使用 RichEdit 5.0（msftedit.dll，与 Win11 记事本相同）的纯文本模式，
    /// 支持多级撤销，粘贴时只取纯文本。
    /// 文本读写直接走 EM_GETTEXTEX / EM_REPLACESEL，不经过 .NET RichTextBox 的 RTF 逻辑；
    /// 取一段文本、行号和光标位置用 RichEdit 的 TOM 接口（ITextDocument）。
    /// 所选字体缺少中文字形时，普通文本关联微软雅黑，大段文本由系统在绘制时补齐缺字。
    /// 控件内部的换行是单个 '\r'，对外统一为 '\n'，两者长度一致，因此字符下标可以直接对应。
    /// 少数字符写入控件后会被改掉（见 CanHold），含有这些字符的文件不能在编辑器中原样保存。
    /// 注意：不要在句柄创建后修改 WordWrap、ScrollBars 等会触发句柄重建的属性，
    /// 重建会丢失纯文本模式与撤销记录。自动换行请用 WrapLines。
    /// RichEdit 的纯文本模式不允许设置行距，需要行距的风格改用富文本模式（见 ApplyLook）。
    /// 这时插入、粘贴、复制和剪切仍只处理纯文本，格式只来自当前外观。
    /// </summary>
    internal sealed class NoteEditor : RichTextBox
    {
        public const int MinZoom = 10;
        public const int MaxZoom = 500;

        /// <summary>双字体模式下，所选字体不含中文字形时关联的字体。</summary>
        public const string DefaultCjkFace = "Microsoft YaHei UI";

        /// <summary>一次写入达到此长度时，避免 RichEdit 逐段绑定字体。长度与选区一样按 UTF-16 计。</summary>
        private const int BulkTextLength = 64 * 1024;

        /// <summary>
        /// 含中文字形的字体排版较慢（30 万字约 0.7 秒，Consolas 约 0.01 秒）。
        /// 风格自带字体时，达到此长度的文档改用设置中的字体。
        /// </summary>
        private const int SlowFontLength = 256 * 1024;

        /// <summary>需要关联中文字体的字符集：GB2312、Big5。</summary>
        private static readonly byte[] CjkCharsets = { 134, 136 };

        /// <summary>
        /// 无法原样写入 RichEdit 的字符。内嵌 NUL 在传给控件前换成 U+FFFD，
        /// 防止控件把它当作字符串末尾；其余字符由 RichEdit 改写。
        /// </summary>
        private static readonly char[] Unsupported =
            new[] { '\0', '\u0007', '\u2028', '\u2029', '\uFFF9', '\uFFFA', '\uFFFB', '\uFFFC', '\uFFFE', '\uFFFF' }
                .Concat(Enumerable.Range(0xFDD0, 32).Select(code => (char)code)).ToArray();

        private bool wrapLines = true;
        private bool clampScrollOnPaint;
        private bool systemFontFallback;
        private bool richText;
        private EditorLook? look;

        /// <summary>RichEdit 的 TOM 文档对象（ITextDocument），通过 IDispatch 调用。句柄存在期间有效。</summary>
        private object? tomDocument;

        static NoteEditor()
        {
            if (LoadLibrary("msftedit.dll") == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法加载 msftedit.dll");
        }

        public NoteEditor()
        {
            BorderStyle = BorderStyle.None;
            DetectUrls = false;
            AcceptsTab = true;
            HideSelection = false;
            Multiline = true;
            WordWrap = false;
            ScrollBars = RichTextBoxScrollBars.Both;
            EnableAutoDragDrop = false;
            AllowDrop = true;
            ShortcutsEnabled = true;
            MaxLength = int.MaxValue;
        }

        /// <summary>用户通过 Ctrl+滚轮改变了缩放。</summary>
        public event EventHandler? ZoomChangedByUser;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassName = "RICHEDIT50W";
                return cp;
            }
        }

        public bool WrapLines
        {
            get => wrapLines;
            set
            {
                wrapLines = value;
                if (IsHandleCreated) ApplyWrap();
            }
        }

        public int ZoomPercent
        {
            get
            {
                int num = 0, den = 0;
                SendMessage(Handle, EM_GETZOOM, ref num, ref den);
                if (num == 0 || den == 0) return 100;
                return (int)Math.Round(num * 100.0 / den);
            }
            set
            {
                int p = Math.Max(MinZoom, Math.Min(MaxZoom, value));
                if (p == 100) SendMessage(Handle, EM_SETZOOM, IntPtr.Zero, IntPtr.Zero);
                else SendMessage(Handle, EM_SETZOOM, (IntPtr)p, (IntPtr)100);
                ClampVerticalScroll();
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);

            SetTextMode(rich: false);
            ConfigureFonts(useSystemFallback: false);

            SendMessage(Handle, EM_GETOLEINTERFACE, IntPtr.Zero, out IntPtr ole);
            if (ole == IntPtr.Zero) throw new InvalidOperationException("无法取得编辑器的 TOM 接口。");
            try
            {
                tomDocument = Marshal.GetObjectForIUnknown(ole);
            }
            finally
            {
                Marshal.Release(ole);
            }

            SetSideMargin(UiStyle.Native.SideMargin);
            ApplyWrap();
            // 文本模式切换后重新应用字体
            OnFontChanged(EventArgs.Empty);
        }

        /// <summary>切换纯文本或富文本模式。编辑器中没有文字时才能切换。</summary>
        private void SetTextMode(bool rich)
        {
            int wanted = (rich ? TM_RICHTEXT : TM_PLAINTEXT) | TM_MULTILEVELUNDO;
            SendMessage(Handle, EM_SETTEXTMODE, (IntPtr)(wanted | TM_MULTICODEPAGE), IntPtr.Zero);
            int mode = (int)SendMessage(Handle, EM_GETTEXTMODE, IntPtr.Zero, IntPtr.Zero);
            if ((mode & wanted) != wanted)
                throw new InvalidOperationException("编辑器无法切换文本模式。");
            richText = rich;
            SendMessage(Handle, EM_SETUNDOLIMIT, (IntPtr)1000, IntPtr.Zero);
        }

        private void SetSideMargin(int logical)
        {
            int margin = Dpi.Scale(logical);
            SendMessage(Handle, EM_SETMARGINS, (IntPtr)(EC_LEFTMARGIN | EC_RIGHTMARGIN), (IntPtr)(margin | (margin << 16)));
        }

        /// <summary>
        /// 应用外观，正文和选区不变。只有原生风格下的短文档换字体时保留撤消记录；
        /// 其余情况重新写入正文，因为撤消会恢复旧的格式，长文档逐段改字体也要十几秒。
        /// </summary>
        public void ApplyLook(EditorLook value)
        {
            if (look == value) return;
            look = value;
            UiStyle style = value.Style;
            style.ApplyScrollBars(this);
            bool rich = style.LineSpacing > 0;
            if (!rich && !richText && TextLength > 0 && TextLength < BulkTextLength)
            {
                if (!Font.Equals(value.Font)) Font = value.Font;
                return;
            }

            string text = GetText();
            int start = SelectionStart;
            int length = SelectionLength;
            bool modified = Modified;
            int zoom = ZoomPercent;
            ClearText();
            if (rich != richText) SetTextMode(rich);
            // 原生风格用控件的默认颜色，只读时底色为灰
            BackColor = style == UiStyle.Native ? Color.Empty : style.Paper;
            ForeColor = style == UiStyle.Native ? Color.Empty : style.Ink;
            SetSideMargin(style.SideMargin);
            SetText(text);
            if (ZoomPercent != zoom) ZoomPercent = zoom;
            Modified = modified;
            SelectAndReveal(start, length);
        }

        private void ClearText()
        {
            if (TextLength == 0) return;
            SelectAll();
            SendMessage(Handle, EM_REPLACESEL, IntPtr.Zero, string.Empty);
        }

        /// <summary>按当前外观设置字体和行距。只在编辑器为空时调用，之后写入的正文沿用。</summary>
        private void ApplyTextFormat(int textLength)
        {
            if (look == null) return;
            Font font = textLength >= SlowFontLength ? look.BulkFont : look.Font;
            if (!Font.Equals(font)) Font = font;
            if (!richText) return;
            var format = new PARAFORMAT2
            {
                Size = Marshal.SizeOf(typeof(PARAFORMAT2)),
                Mask = PFM_LINESPACING,
                LineSpacing = (int)Math.Round(font.SizeInPoints * look.Style.LineSpacing * 20),
                LineSpacingRule = ExactLineSpacing,
                Tabs = new int[32],
            };
            if (SendMessage(Handle, EM_SETPARAFORMAT, IntPtr.Zero, ref format) == IntPtr.Zero)
                throw new InvalidOperationException("编辑器无法设置行距。");
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (tomDocument != null)
            {
                Marshal.ReleaseComObject(tomDocument);
                tomDocument = null;
            }
            base.OnHandleDestroyed(e);
        }

        private dynamic Tom => tomDocument ?? throw new InvalidOperationException("编辑器句柄尚未创建。");

        /// <summary>文本能否在编辑器中原样保存。不能时写入后再取出会得到不同的文本。</summary>
        public static bool CanHold(string text) => text.IndexOfAny(Unsupported) < 0;

        /// <summary>RichEdit 自动绑定中文字符时使用的字体名。</summary>
        public string CjkFace { get; private set; } = DefaultCjkFace;

        private void ConfigureFonts(bool useSystemFallback)
        {
            int lang = (int)SendMessage(Handle, EM_GETLANGOPTIONS, IntPtr.Zero, IntPtr.Zero);
            lang &= ~(IMF_AUTOKEYBOARD | IMF_AUTOFONT);
            lang |= IMF_DUALFONT;
            if (!useSystemFallback) lang |= IMF_AUTOFONT;
            SendMessage(Handle, EM_SETLANGOPTIONS, IntPtr.Zero, (IntPtr)lang);
            systemFontFallback = useSystemFallback;
        }

        protected override void OnFontChanged(EventArgs e)
        {
            if (IsHandleCreated)
            {
                CjkFace = HasCjkGlyphs(Font) ? Font.Name : DefaultCjkFace;
                foreach (byte charset in CjkCharsets) AssociateFont(charset, CjkFace);
                // 不关联时，富文本模式下键入的字母和数字会变成 Calibri
                AssociateFont(ANSI_CHARSET, Font.Name);

                // 双字体模式下设置不含中文的字体只作用于非中文字符，
                // 所以先用中文字体刷一遍全文，已有中文才会换成新的中文字体
                if (CjkFace != Font.Name)
                {
                    var all = new CHARFORMAT2
                    {
                        cbSize = Marshal.SizeOf(typeof(CHARFORMAT2)),
                        dwMask = CFM_FACE | CFM_CHARSET | CFM_SIZE,
                        bCharSet = DEFAULT_CHARSET,
                        yHeight = (int)Math.Round(Font.SizeInPoints * 20),
                        szFaceName = CjkFace,
                    };
                    SendMessage(Handle, EM_SETCHARFORMAT, (IntPtr)SCF_ALL, ref all);
                }
            }
            base.OnFontChanged(e);
            ClampVerticalScroll();
        }

        private void AssociateFont(byte charset, string face)
        {
            var assoc = new CHARFORMAT2
            {
                cbSize = Marshal.SizeOf(typeof(CHARFORMAT2)),
                dwMask = CFM_FACE | CFM_CHARSET,
                bCharSet = charset,
                szFaceName = face,
            };
            SendMessage(Handle, EM_SETCHARFORMAT, (IntPtr)SCF_ASSOCIATEFONT, ref assoc);
        }

        /// <summary>字体本身是否包含常用汉字字形。</summary>
        private static bool HasCjkGlyphs(Font font)
        {
            using (var bitmap = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                IntPtr hdc = g.GetHdc();
                IntPtr hfont = font.ToHfont();
                IntPtr old = SelectObject(hdc, hfont);
                try
                {
                    var glyphs = new ushort[2];
                    GetGlyphIndices(hdc, "中文", 2, glyphs, GGI_MARK_NONEXISTING_GLYPHS);
                    return glyphs[0] != 0xFFFF && glyphs[1] != 0xFFFF;
                }
                finally
                {
                    SelectObject(hdc, old);
                    DeleteObject(hfont);
                    g.ReleaseHdc(hdc);
                }
            }
        }

        /// <summary>取全文，换行为 '\n'。</summary>
        public string GetText()
        {
            var lengthEx = new GETTEXTLENGTHEX { flags = GTL_PRECISE | GTL_NUMCHARS, codepage = CP_UNICODE };
            int length = (int)SendMessage(Handle, EM_GETTEXTLENGTHEX, ref lengthEx, IntPtr.Zero);
            if (length <= 0) return string.Empty;

            int bytes = (length + 1) * 2;
            IntPtr buffer = Marshal.AllocHGlobal(bytes);
            try
            {
                // GT_DEFAULT 会把 U+FFFD 等字符换成空格，GT_RAWTEXT 取控件中保存的原字符
                var getEx = new GETTEXTEX { cb = bytes, flags = GT_RAWTEXT, codepage = CP_UNICODE };
                int copied = (int)SendMessage(Handle, EM_GETTEXTEX, ref getEx, buffer);
                return FromControl(Marshal.PtrToStringUni(buffer, copied));
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        /// <summary>替换全文并清空撤销记录（用于打开文件）。</summary>
        public void SetText(string text)
        {
            string body = ToControl(text);
            ClearText();
            ApplyTextFormat(body.Length);
            // 换字体会触发 OnTextChanged，按空文档恢复自动绑定，所以字体绑定要在它之后设置。
            // 中英文频繁交替时，RichEdit 会反复拆分已有字体区段。大文档统一在绘制时补齐缺字，
            // 让载入的正文和后续输入使用同一种字体。重新载入短文时先恢复自动绑定。
            ConfigureFonts(useSystemFallback: body.Length >= BulkTextLength);
            InsertText(body, undoable: false);
            SendMessage(Handle, EM_EMPTYUNDOBUFFER, IntPtr.Zero, IntPtr.Zero);
            Select(0, 0);
            Modified = false;
        }

        /// <summary>用新文本替换当前选区，可撤销。EM_REPLACESEL 不受只读限制，只读时这里不做任何修改。</summary>
        public void ReplaceSelection(string text)
        {
            if (ReadOnly) return;
            string body = ToControl(text);
            if (!systemFontFallback && body.Length >= BulkTextLength)
                ConfigureFonts(useSystemFallback: true);
            InsertText(body, undoable: true);
        }

        private void InsertText(string body, bool undoable)
        {
            if (!richText || !body.StartsWith("{\\", StringComparison.Ordinal))
            {
                SendMessage(Handle, EM_REPLACESEL, (IntPtr)(undoable ? 1 : 0), body);
                return;
            }

            // 富文本模式下 EM_REPLACESEL 会把“{\rtf”开头的文字当作格式代码解析，TOM 按原文写入
            bool readOnly = ReadOnly;
            if (readOnly) ReadOnly = false;
            dynamic selection = Tom.Selection;
            try
            {
                selection.Text = body;
                selection.Collapse(TomEnd);
            }
            finally
            {
                Marshal.ReleaseComObject(selection);
                if (readOnly) ReadOnly = true;
            }
        }

        protected override void OnTextChanged(EventArgs e)
        {
            // 控件直接处理撤销、重做和键盘编辑，按操作后的实际长度同步后续输入的字体。
            if (IsHandleCreated)
            {
                bool large = TextLength >= BulkTextLength;
                if (large != systemFontFallback) ConfigureFonts(useSystemFallback: large);
            }
            base.OnTextChanged(e);
        }

        /// <summary>替换全文，可撤销（用于全部替换、恢复备份）。</summary>
        public void ReplaceAllUndoable(string text)
        {
            SelectAll();
            ReplaceSelection(text);
        }

        /// <summary>取 [start, end) 范围的文本，换行为 '\n'。EM_GETTEXTRANGE 会把 U+FFFD 换成空格，这里用 TOM 取原字符。</summary>
        public string GetTextRange(int start, int end)
        {
            if (end <= start) return string.Empty;
            dynamic range = Tom.Range(start, end);
            try
            {
                string? text = range.Text;
                return FromControl(text ?? string.Empty);
            }
            finally
            {
                Marshal.ReleaseComObject(range);
            }
        }

        /// <summary>
        /// 选区长度，与控件下标一致。RichTextBox 的实现会取出选中文字（EM_STREAMOUT），
        /// RichEdit 处理这个消息时会强制结束输入法组字，把还没选字的拼音直接写进正文，
        /// 所以这里用 EM_EXGETSEL 只取选区位置。
        /// </summary>
        public override int SelectionLength
        {
            get
            {
                var range = new CHARRANGE();
                SendMessage(Handle, EM_EXGETSEL, IntPtr.Zero, ref range);
                // 富文本模式下全选会包含控件自带的末尾段落标记，它不属于正文
                return Math.Min(range.cpMax, TextLength) - range.cpMin;
            }
        }

        /// <summary>按当前视口滚动到活动光标。</summary>
        public void RevealCaret() => SendMessage(Handle, EM_SCROLLCARET, IntPtr.Zero, IntPtr.Zero);

        /// <summary>
        /// 选中一段文字并让它可见。所在行已经完整露出时不上下滚动，否则把它放在窗口上方三分之一处，
        /// 前后文都能看到。RichTextBox.ScrollToCaret 总把光标行顶到窗口最上方，不要使用。
        /// </summary>
        public void SelectAndReveal(int start, int length)
        {
            // 设置选区时 RichEdit 会自行滚动，是否需要移动视图要按设置之前的视口判断
            int viewTop = ScrollTop;
            Select(start, length);
            GetCaretLineBounds(out int top, out int bottom);
            int lineTop = ScrollTop + top;
            bool wasVisible = lineTop >= viewTop && lineTop + bottom - top <= viewTop + ClientSize.Height;
            ScrollTop = wasVisible ? viewTop : lineTop - ClientSize.Height / 3;
            ClampVerticalScroll();
            RevealCaret();
        }

        /// <summary>光标所在行没有完整露出时，按最小距离上下滚动，让整行可见。</summary>
        private void ScrollCaretLineIntoView()
        {
            GetCaretLineBounds(out int top, out int bottom);
            // 一行比窗口还高时以行首为准
            if (top < 0 || bottom - top > ClientSize.Height) ScrollTop += top;
            else if (bottom > ClientSize.Height) ScrollTop += bottom - ClientSize.Height;
        }

        /// <summary>
        /// 回答输入法对组字中某个字符屏幕位置的查询，用来放置候选框。
        /// 不能交给 RichEdit 回答：所查字符没有完整露出，或拼音折到下一行、新字母还没写入正文时，
        /// 它会先滚动，把光标所在行顶到窗口第一行。
        /// </summary>
        private bool AnswerImeCharPosition(IntPtr request)
        {
            var info = (IMECHARPOSITION)Marshal.PtrToStructure(request, typeof(IMECHARPOSITION));
            if (info.Size < Marshal.SizeOf(typeof(IMECHARPOSITION))) return false;

            ScrollCaretLineIntoView();
            // 字符序号从组字开头算起。以光标为基准换算，查询早于正文更新时得到的仍是光标处
            int index = Math.Max(0, Math.Min(GetCaretIndex() + info.CharPos - CompositionCursor(), TextLength));
            dynamic range = Tom.Range(index, index);
            int x, top, bottom;
            try
            {
                range.GetPoint(TomStart | TomClientCoord | TomAllowOffClient | TA_TOP, out x, out top);
                range.GetPoint(TomStart | TomClientCoord | TomAllowOffClient | TA_BOTTOM, out int _, out bottom);
            }
            finally
            {
                Marshal.ReleaseComObject(range);
            }

            Point origin = PointToScreen(new Point(x, top));
            Rectangle document = RectangleToScreen(ClientRectangle);
            info.X = origin.X;
            info.Y = origin.Y;
            info.LineHeight = bottom - top;
            info.Left = document.Left;
            info.Top = document.Top;
            info.Right = document.Right;
            info.Bottom = document.Bottom;
            Marshal.StructureToPtr(info, request, false);
            return true;
        }

        /// <summary>光标在组字串中的位置，没有组字时为 0。</summary>
        private int CompositionCursor()
        {
            IntPtr context = ImmGetContext(Handle);
            if (context == IntPtr.Zero) return 0;
            try
            {
                return Math.Max(0, ImmGetCompositionString(context, GCS_CURSORPOS, IntPtr.Zero, 0));
            }
            finally
            {
                ImmReleaseContext(Handle, context);
            }
        }

        /// <summary>视口顶端在全文中的纵向位置（像素）。</summary>
        private int ScrollTop
        {
            get
            {
                var position = new POINT();
                SendMessage(Handle, EM_GETSCROLLPOS, IntPtr.Zero, ref position);
                return position.Y;
            }
            set
            {
                var position = new POINT();
                SendMessage(Handle, EM_GETSCROLLPOS, IntPtr.Zero, ref position);
                position.Y = Math.Max(0, value);
                SendMessage(Handle, EM_SETSCROLLPOS, IntPtr.Zero, ref position);
            }
        }

        /// <summary>光标所在行的上下边界（相对编辑区，光标在视口外时也有效）。</summary>
        private void GetCaretLineBounds(out int top, out int bottom)
        {
            dynamic range = CaretRange();
            GetRangeBounds(range, out top, out bottom);
        }

        private void GetLineBounds(int index, out int top, out int bottom)
        {
            dynamic range = Tom.Range(index, index);
            GetRangeBounds(range, out top, out bottom);
        }

        /// <summary>取空范围所在行的上下边界，并释放 range。</summary>
        private static void GetRangeBounds(dynamic range, out int top, out int bottom)
        {
            try
            {
                range.GetPoint(TomStart | TomClientCoord | TomAllowOffClient | TA_TOP, out int _, out top);
                range.GetPoint(TomStart | TomClientCoord | TomAllowOffClient | TA_BOTTOM, out int _, out bottom);
            }
            finally
            {
                Marshal.ReleaseComObject(range);
            }
        }

        /// <summary>光标处的空范围，调用方负责释放。</summary>
        private dynamic CaretRange()
        {
            int caret = GetCaretIndex();
            return Tom.Range(caret, caret);
        }

        /// <summary>光标的下标。有选区时光标在选区的活动端：从右往左选时在开头，否则在末尾。</summary>
        private int GetCaretIndex()
        {
            dynamic selection = Tom.Selection;
            try
            {
                return ((int)selection.Flags & TomSelStartActive) != 0 ? (int)selection.Start : (int)selection.End;
            }
            finally
            {
                Marshal.ReleaseComObject(selection);
            }
        }

        /// <summary>
        /// 光标所在的逻辑行与列（从 1 开始，不受自动换行影响）。
        /// </summary>
        public void GetCaretLineColumn(out int line, out int column)
        {
            dynamic range = CaretRange();
            try
            {
                int caret = (int)range.Start;
                line = (int)range.GetIndex(TomParagraph);
                range.StartOf(TomParagraph, 0);
                column = caret - (int)range.Start + 1;
            }
            finally
            {
                Marshal.ReleaseComObject(range);
            }
        }

        /// <summary>粘贴剪贴板中的纯文本。U+2028、U+2029 会被控件改掉，粘贴前换成普通换行。</summary>
        public void PastePlainText()
        {
            if (ReadOnly) return;
            string text;
            try
            {
                if (!Clipboard.ContainsText()) return;
                text = Clipboard.GetText(TextDataFormat.UnicodeText);
            }
            catch (ExternalException)
            {
                // 剪贴板正被其他程序占用，这一次粘贴不生效，用户可以再按一次
                return;
            }
            ReplaceSelection(text.Replace('\u2028', '\n').Replace('\u2029', '\n'));
        }

        /// <summary>把选中的文字按纯文本放入剪贴板。富文本模式下控件自带的复制会带上字体和颜色。</summary>
        private void CopyPlainText(bool cut)
        {
            int start = SelectionStart;
            int length = SelectionLength;
            if (length == 0) return;
            try
            {
                Clipboard.SetText(GetTextRange(start, start + length).Replace("\n", "\r\n"), TextDataFormat.UnicodeText);
            }
            catch (ExternalException)
            {
                // 剪贴板正被其他程序占用，保留选中的文字，用户可以再按一次
                return;
            }
            if (cut) ReplaceSelection("");
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (base.ProcessCmdKey(ref msg, keyData)) return true;
            switch (keyData)
            {
                // RichEdit 自己处理这两个粘贴键时不发 WM_PASTE，在这里统一走纯文本粘贴
                case Keys.Control | Keys.V:
                case Keys.Shift | Keys.Insert:
                    PastePlainText();
                    return true;
                case Keys.Control | Keys.C when richText:
                case Keys.Control | Keys.Insert when richText:
                    CopyPlainText(cut: false);
                    return true;
                case Keys.Control | Keys.X when richText:
                case Keys.Shift | Keys.Delete when richText:
                    CopyPlainText(cut: true);
                    return true;
                // Shift+Enter 在 RichEdit 中插入垂直制表符（软换行），纯文本里按普通换行处理
                case Keys.Shift | Keys.Enter:
                    ReplaceSelection("\n");
                    return true;
            }
            return IsRichFormattingShortcut(keyData);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_PASTE)
            {
                PastePlainText();
                return;
            }
            if (richText && (m.Msg == WM_COPY || m.Msg == WM_CUT))
            {
                CopyPlainText(cut: m.Msg == WM_CUT);
                return;
            }
            if (m.Msg == WM_IME_REQUEST && (int)m.WParam == IMR_QUERYCHARPOSITION)
            {
                m.Result = AnswerImeCharPosition(m.LParam) ? (IntPtr)1 : IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
            if (m.Msg == WM_PAINT && look != null && !look.Style.Rule.IsEmpty) DrawRules(look.Style.Rule);
            if (m.Msg == WM_SIZE)
            {
                // 最大化时 RichEdit 可能要等到绘制才更新滚动范围。
                clampScrollOnPaint = true;
                ClampVerticalScroll();
                // 变窄时 RichEdit 不重画右侧留白，会残留旧的文字
                Invalidate();
            }
            else if (m.Msg == WM_PAINT && clampScrollOnPaint)
            {
                clampScrollOnPaint = false;
                ClampVerticalScroll();
            }
            else if (m.Msg == WM_MOUSEWHEEL && (ModifierKeys & Keys.Control) == Keys.Control)
            {
                int zoom = ZoomPercent;
                if (zoom < MinZoom || zoom > MaxZoom) ZoomPercent = zoom;
                else ClampVerticalScroll();
                ZoomChangedByUser?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>
        /// 沿每行底边画横格线，一直画到窗口底部。各行高度相同，由第一个可见行推算其余位置。
        /// 滚动时控件搬移已有画面，线随文字一起移动，重画后仍落在相同位置。
        /// </summary>
        private void DrawRules(Color color)
        {
            int first = (int)SendMessage(Handle, EM_GETFIRSTVISIBLELINE, IntPtr.Zero, IntPtr.Zero);
            int index = GetFirstCharIndexFromLine(first);
            GetLineBounds(index, out int top, out int bottom);
            int height = bottom - top;
            if (height <= 0) return;

            int margin = Dpi.Scale(look!.Style.SideMargin);
            HideCaret(Handle);
            using (Graphics g = Graphics.FromHwnd(Handle))
            using (var pen = new Pen(color))
            {
                for (int y = bottom - 1; y < ClientSize.Height; y += height)
                    g.DrawLine(pen, margin, y, ClientSize.Width - margin, y);
            }
            ShowCaret(Handle);
        }

        /// <summary>
        /// RichEdit 自带的对齐、行距、上下标、大小写切换等格式快捷键在纯文本编辑器里没有意义，
        /// 且会改变整篇文本的显示，全部屏蔽。只放行编辑相关的 Ctrl 组合键。
        /// </summary>
        private static bool IsRichFormattingShortcut(Keys keyData)
        {
            Keys modifiers = keyData & Keys.Modifiers;
            if ((modifiers & Keys.Control) == 0) return false;
            if ((modifiers & Keys.Alt) != 0) return false; // AltGr 输入字符
            bool shift = (modifiers & Keys.Shift) != 0;
            switch (keyData & Keys.KeyCode)
            {
                case Keys.Z:
                case Keys.Y:
                case Keys.X:
                case Keys.C:
                case Keys.V:
                case Keys.A:
                    return shift; // Ctrl+Shift+A 等是大小写切换之类的格式键
                case Keys.Insert:
                case Keys.Delete:
                case Keys.Back:
                case Keys.Left:
                case Keys.Right:
                case Keys.Up:
                case Keys.Down:
                case Keys.Home:
                case Keys.End:
                case Keys.PageUp:
                case Keys.PageDown:
                case Keys.ControlKey:
                case Keys.ShiftKey:
                case Keys.Menu:
                    return false;
                default:
                    return true;
            }
        }

        private void ApplyWrap()
        {
            SendMessage(Handle, EM_SETTARGETDEVICE, IntPtr.Zero, (IntPtr)(wrapLines ? 0 : 1));
            ClampVerticalScroll();
        }

        /// <summary>重新排版后把超出文末的滚动位置移回底部，保留选区和正文。</summary>
        private void ClampVerticalScroll()
        {
            if (!IsHandleCreated || ClientSize.Height == 0) return;

            int top = ScrollTop;
            if (top <= 0) return;

            // RichEdit 可能保留超出新范围的首行；滚动条的位置已经被 Windows 限制，不能用于判断。
            var scroll = new SCROLLINFO { Size = Marshal.SizeOf(typeof(SCROLLINFO)), Mask = SIF_RANGE | SIF_PAGE };
            if (GetScrollInfo(Handle, SB_VERT, ref scroll) && scroll.Page != 0 &&
                top > Math.Max(scroll.Min, scroll.Max - scroll.Page))
                SendMessage(Handle, WM_VSCROLL, (IntPtr)SB_BOTTOM, IntPtr.Zero);
        }

        private static string FromControl(string text) => text.Replace('\r', '\n');

        private static string ToControl(string text) => text.Replace("\r\n", "\r").Replace('\n', '\r').Replace('\0', '\uFFFD');

        #region Win32

        private const int WM_USER = 0x0400;
        private const int WM_SIZE = 0x0005;
        private const int WM_PAINT = 0x000F;
        private const int WM_VSCROLL = 0x0115;
        private const int WM_MOUSEWHEEL = 0x020A;
        private const int WM_CUT = 0x0300;
        private const int WM_COPY = 0x0301;
        private const int WM_PASTE = 0x0302;
        private const int WM_IME_REQUEST = 0x0288;
        private const int IMR_QUERYCHARPOSITION = 6;
        private const int GCS_CURSORPOS = 0x0080;
        private const int EM_GETOLEINTERFACE = WM_USER + 60;
        private const int TomParagraph = 4;
        private const int TomSelStartActive = 1;
        private const int TomStart = 32;
        private const int TomEnd = 0;
        private const int TomClientCoord = 256;
        private const int TomAllowOffClient = 512;
        private const int TA_TOP = 0;
        private const int TA_BOTTOM = 8;
        private const int GT_RAWTEXT = 4;
        private const int EM_REPLACESEL = 0x00C2;
        private const int EM_SETMARGINS = 0x00D3;
        private const int EM_SCROLLCARET = 0x00B7;
        private const int EC_LEFTMARGIN = 1;
        private const int EC_RIGHTMARGIN = 2;
        private const int EM_EMPTYUNDOBUFFER = 0x00CD;
        private const int EM_EXGETSEL = WM_USER + 52;
        private const int EM_SETTARGETDEVICE = WM_USER + 72;
        private const int EM_SETUNDOLIMIT = WM_USER + 82;
        private const int EM_SETTEXTMODE = WM_USER + 89;
        private const int EM_GETTEXTMODE = WM_USER + 90;
        private const int EM_GETTEXTEX = WM_USER + 94;
        private const int EM_GETTEXTLENGTHEX = WM_USER + 95;
        private const int EM_SETLANGOPTIONS = WM_USER + 120;
        private const int EM_GETLANGOPTIONS = WM_USER + 121;
        private const int EM_GETZOOM = WM_USER + 224;
        private const int EM_SETZOOM = WM_USER + 225;
        private const int EM_GETSCROLLPOS = WM_USER + 221;
        private const int EM_SETSCROLLPOS = WM_USER + 222;
        private const int SB_VERT = 1;
        private const int SB_BOTTOM = 7;
        private const int SIF_RANGE = 1;
        private const int SIF_PAGE = 2;

        private const int EM_SETCHARFORMAT = WM_USER + 68;
        private const int TM_PLAINTEXT = 1;
        private const int TM_RICHTEXT = 2;
        private const int EM_SETPARAFORMAT = WM_USER + 71;
        private const int PFM_LINESPACING = 0x100;
        private const byte ExactLineSpacing = 4;
        private const int EM_GETFIRSTVISIBLELINE = 0x00CE;
        private const int IMF_DUALFONT = 0x80;
        private const int SCF_ALL = 0x0004;
        private const int SCF_ASSOCIATEFONT = 0x0010;
        private const int CFM_SIZE = unchecked((int)0x80000000);
        private const int CFM_CHARSET = 0x08000000;
        private const int CFM_FACE = 0x20000000;
        private const byte ANSI_CHARSET = 0;
        private const byte DEFAULT_CHARSET = 1;
        private const int GGI_MARK_NONEXISTING_GLYPHS = 1;
        private const int TM_MULTILEVELUNDO = 8;
        private const int TM_MULTICODEPAGE = 32;
        private const int IMF_AUTOKEYBOARD = 0x0001;
        private const int IMF_AUTOFONT = 0x0002;
        private const int GTL_PRECISE = 2;
        private const int GTL_NUMCHARS = 8;
        private const int CP_UNICODE = 1200;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
        private struct CHARFORMAT2
        {
            public int cbSize;
            public int dwMask;
            public int dwEffects;
            public int yHeight;
            public int yOffset;
            public int crTextColor;
            public byte bCharSet;
            public byte bPitchAndFamily;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szFaceName;
            public short wWeight;
            public short sSpacing;
            public int crBackColor;
            public int lcid;
            public int dwCookie;
            public short sStyle;
            public short wKerning;
            public byte bUnderlineType;
            public byte bAnimation;
            public byte bRevAuthor;
            public byte bUnderlineColor;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref CHARFORMAT2 lParam);

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct PARAFORMAT2
        {
            public int Size;
            public int Mask;
            public short Numbering;
            public short Effects;
            public int StartIndent;
            public int RightIndent;
            public int Offset;
            public short Alignment;
            public short TabCount;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
            public int[] Tabs;
            public int SpaceBefore;
            public int SpaceAfter;
            public int LineSpacing;
            public short StyleHandle;
            public byte LineSpacingRule;
            public byte OutlineLevel;
            public short ShadingWeight;
            public short ShadingStyle;
            public short NumberingStart;
            public short NumberingStyle;
            public short NumberingTab;
            public short BorderSpace;
            public short BorderWidth;
            public short Borders;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref PARAFORMAT2 lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct IMECHARPOSITION
        {
            public int Size;
            public int CharPos;
            public int X;
            public int Y;
            public int LineHeight;
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("imm32.dll")]
        private static extern IntPtr ImmGetContext(IntPtr hWnd);

        [DllImport("imm32.dll")]
        private static extern bool ImmReleaseContext(IntPtr hWnd, IntPtr context);

        [DllImport("imm32.dll", CharSet = CharSet.Unicode)]
        private static extern int ImmGetCompositionString(IntPtr context, int index, IntPtr buffer, int length);

        [DllImport("user32.dll")]
        private static extern bool HideCaret(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowCaret(IntPtr hWnd);

        [StructLayout(LayoutKind.Sequential)]
        private struct CHARRANGE
        {
            public int cpMin;
            public int cpMax;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref CHARRANGE lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SCROLLINFO
        {
            public int Size;
            public int Mask;
            public int Min;
            public int Max;
            public int Page;
            public int Position;
            public int TrackPosition;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetScrollInfo(IntPtr hWnd, int bar, ref SCROLLINFO info);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref POINT lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct GETTEXTLENGTHEX
        {
            public int flags;
            public int codepage;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GETTEXTEX
        {
            public int cb;
            public int flags;
            public int codepage;
            public IntPtr lpDefaultChar;
            public IntPtr lpUsedDefChar;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibrary(string fileName);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr obj);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetGlyphIndicesW")]
        private static extern int GetGlyphIndices(IntPtr hdc, string text, int count, [Out] ushort[] glyphs, int flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, ref int wParam, ref int lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, ref GETTEXTLENGTHEX wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, ref GETTEXTEX wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, out IntPtr lParam);

        #endregion
    }
}

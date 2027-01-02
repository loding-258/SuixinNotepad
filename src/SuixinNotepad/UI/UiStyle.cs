using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SuixinNotepad.UI
{
    /// <summary>界面风格：窗口各部分的颜色，以及编辑区的字体、行距、页边距和横格线。</summary>
    internal sealed class UiStyle
    {
        private UiStyle(string id, string name)
        {
            Id = id;
            Name = name;
        }

        /// <summary>写入设置文件的标识。</summary>
        public string Id { get; }

        /// <summary>菜单中显示的名称。</summary>
        public string Name { get; }

        /// <summary>深色风格。标题栏按钮和滚动条也要换成系统的深色样式。</summary>
        public bool Dark { get; private set; }

        /// <summary>标签栏、状态栏和结果列表标题的底色。</summary>
        public Color Chrome { get; private set; }

        public Color Menu { get; private set; }
        public Color DropDown { get; private set; }
        public Color Paper { get; private set; }
        public Color Ink { get; private set; }

        /// <summary>标签文字的颜色。</summary>
        public Color TabInk { get; private set; }

        /// <summary>未选中的标签、行号等次要文字。</summary>
        public Color FaintInk { get; private set; }

        /// <summary>标签栏上的关闭和新建图标。</summary>
        public Color Glyph { get; private set; }

        public Color Border { get; private set; }
        public Color TabHover { get; private set; }
        public Color MenuHover { get; private set; }
        public Color MenuHoverBorder { get; private set; }
        public Color MatchBack { get; private set; }

        /// <summary>结果列表中选中行的底色和文字颜色。</summary>
        public Color Selection { get; private set; }
        public Color SelectionInk { get; private set; }

        /// <summary>选中标签的下划线颜色。为空时用填色的卡片表示选中。</summary>
        public Color TabUnderline { get; private set; }

        /// <summary>选中标签的卡片顶边颜色。为空时不画。</summary>
        public Color TabTopLine { get; private set; }

        /// <summary>读写出错的标签文字。</summary>
        public Color Error { get; private set; } = Color.FromArgb(196, 43, 28);

        /// <summary>状态栏中的链接。</summary>
        public Color Link { get; private set; } = Color.FromArgb(0, 0, 255);

        /// <summary>标题栏底色。为空时用系统颜色。</summary>
        public Color Caption { get; private set; }

        /// <summary>编辑区的横格线颜色。为空时不画。</summary>
        public Color Rule { get; private set; }

        /// <summary>用户没有另选字体时使用的字体。为 null 时用设置中的字体。</summary>
        public string? FontName { get; private set; }

        /// <summary>系统中没有 FontName 时改用的字体。</summary>
        public string FallbackFontName { get; private set; } = "Microsoft YaHei UI";
        public float FontSize { get; private set; }

        /// <summary>行高相对字号的倍数。为 0 时用字体自身的行高，编辑器保持纯文本模式。</summary>
        public float LineSpacing { get; private set; }

        /// <summary>正文左右和上方的留白（逻辑像素）。</summary>
        public int SideMargin { get; private set; }
        public int TopMargin { get; private set; }

        public static readonly UiStyle Native = new UiStyle("Native", "原生")
        {
            Chrome = Color.FromArgb(243, 243, 243),
            Menu = Color.White,
            DropDown = Color.White,
            Paper = SystemColors.Window,
            Ink = SystemColors.WindowText,
            TabInk = Color.FromArgb(32, 32, 32),
            FaintInk = Color.FromArgb(32, 32, 32),
            Glyph = Color.FromArgb(70, 70, 70),
            Border = Color.FromArgb(220, 220, 220),
            TabHover = Color.FromArgb(232, 232, 232),
            MenuHover = Color.FromArgb(229, 241, 251),
            MenuHoverBorder = Color.FromArgb(204, 228, 247),
            MatchBack = Color.FromArgb(255, 226, 130),
            Selection = SystemColors.Highlight,
            SelectionInk = SystemColors.HighlightText,
            SideMargin = 6,
        };

        public static readonly UiStyle PlainPaper = new UiStyle("PlainPaper", "素纸")
        {
            Chrome = Color.FromArgb(250, 246, 238),
            Menu = Color.FromArgb(250, 246, 238),
            DropDown = Color.FromArgb(253, 250, 244),
            Paper = Color.FromArgb(250, 246, 238),
            Ink = Color.FromArgb(56, 49, 42),
            TabInk = Color.FromArgb(56, 49, 42),
            FaintInk = Color.FromArgb(120, 108, 94),
            Glyph = Color.FromArgb(120, 108, 94),
            Border = Color.FromArgb(232, 223, 208),
            TabHover = Color.FromArgb(243, 236, 224),
            MenuHover = Color.FromArgb(243, 234, 219),
            MenuHoverBorder = Color.FromArgb(226, 212, 190),
            MatchBack = Color.FromArgb(244, 214, 160),
            Selection = Color.FromArgb(240, 217, 200),
            SelectionInk = Color.FromArgb(56, 49, 42),
            TabUnderline = Color.FromArgb(177, 69, 47),
            Caption = Color.FromArgb(250, 246, 238),
            FontName = "等线",
            FontSize = 12f,
            LineSpacing = 1.75f,
            SideMargin = 44,
            TopMargin = 14,
        };

        public static readonly UiStyle Letter = new UiStyle("Letter", "信笺")
        {
            Chrome = Color.FromArgb(244, 239, 227),
            Menu = Color.FromArgb(244, 239, 227),
            DropDown = Color.FromArgb(253, 250, 242),
            Paper = Color.FromArgb(253, 250, 242),
            Ink = Color.FromArgb(47, 54, 64),
            TabInk = Color.FromArgb(47, 54, 64),
            FaintInk = Color.FromArgb(102, 106, 108),
            Glyph = Color.FromArgb(102, 106, 108),
            Border = Color.FromArgb(221, 213, 195),
            TabHover = Color.FromArgb(236, 229, 213),
            MenuHover = Color.FromArgb(226, 232, 234),
            MenuHoverBorder = Color.FromArgb(198, 210, 218),
            MatchBack = Color.FromArgb(244, 220, 160),
            Selection = Color.FromArgb(207, 220, 232),
            SelectionInk = Color.FromArgb(47, 54, 64),
            Caption = Color.FromArgb(244, 239, 227),
            Rule = Color.FromArgb(217, 223, 226),
            FontName = "楷体",
            FontSize = 13.5f,
            LineSpacing = 1.7f,
            SideMargin = 40,
            TopMargin = 8,
        };

        public static readonly UiStyle Bamboo = new UiStyle("Bamboo", "竹纸")
        {
            Chrome = Color.FromArgb(239, 242, 226),
            Menu = Color.FromArgb(239, 242, 226),
            DropDown = Color.FromArgb(246, 248, 236),
            Paper = Color.FromArgb(239, 242, 226),
            Ink = Color.FromArgb(47, 56, 44),
            TabInk = Color.FromArgb(47, 56, 44),
            FaintInk = Color.FromArgb(102, 112, 89),
            Glyph = Color.FromArgb(102, 112, 89),
            Border = Color.FromArgb(218, 224, 200),
            TabHover = Color.FromArgb(229, 234, 212),
            MenuHover = Color.FromArgb(224, 232, 205),
            MenuHoverBorder = Color.FromArgb(200, 212, 174),
            MatchBack = Color.FromArgb(240, 218, 140),
            Selection = Color.FromArgb(208, 223, 182),
            SelectionInk = Color.FromArgb(47, 56, 44),
            TabUnderline = Color.FromArgb(86, 120, 58),
            Caption = Color.FromArgb(239, 242, 226),
            FontName = "等线",
            FontSize = 12f,
            LineSpacing = 1.75f,
            SideMargin = 44,
            TopMargin = 14,
        };

        public static readonly UiStyle Lamp = new UiStyle("Lamp", "灯下")
        {
            Dark = true,
            Chrome = Color.FromArgb(38, 33, 28),
            Menu = Color.FromArgb(38, 33, 28),
            DropDown = Color.FromArgb(49, 43, 36),
            Paper = Color.FromArgb(45, 39, 33),
            Ink = Color.FromArgb(227, 213, 189),
            TabInk = Color.FromArgb(227, 213, 189),
            FaintInk = Color.FromArgb(172, 157, 135),
            Glyph = Color.FromArgb(172, 157, 135),
            Border = Color.FromArgb(64, 55, 46),
            TabHover = Color.FromArgb(52, 45, 38),
            MenuHover = Color.FromArgb(70, 59, 46),
            MenuHoverBorder = Color.FromArgb(92, 77, 58),
            MatchBack = Color.FromArgb(130, 92, 32),
            Selection = Color.FromArgb(72, 60, 46),
            SelectionInk = Color.FromArgb(240, 228, 207),
            TabTopLine = Color.FromArgb(223, 165, 87),
            Error = Color.FromArgb(240, 128, 108),
            Link = Color.FromArgb(223, 165, 87),
            Caption = Color.FromArgb(38, 33, 28),
            FontName = "Noto Serif SC",
            FallbackFontName = "宋体",
            FontSize = 12f,
            LineSpacing = 1.85f,
            SideMargin = 44,
            TopMargin = 14,
        };

        public static readonly IReadOnlyList<UiStyle> All = new[] { Native, PlainPaper, Letter, Bamboo, Lamp };

        /// <summary>建立风格自带的字体。FontName 为 null 时不能调用。</summary>
        public Font CreateFont()
        {
            var font = new Font(FontName!, FontSize);
            // 没有这种字体时，GDI+ 会换成不含中文的默认字体
            if (font.Name != FontFamily.GenericSansSerif.Name) return font;
            font.Dispose();
            return new Font(FallbackFontName, FontSize);
        }

        /// <summary>让控件的滚动条跟随深色或浅色。lightTheme 是浅色时使用的系统主题，为 null 时用默认主题。</summary>
        public void ApplyScrollBars(Control control, string? lightTheme = null)
        {
            // 句柄重建后主题会丢失，窗口还没有句柄时由控件自己在建立句柄后再调用
            if (control.IsHandleCreated) SetWindowTheme(control.Handle, Dark ? "DarkMode_Explorer" : lightTheme, null);
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hWnd, string? appName, string? idList);

        /// <summary>按标识查找。设置来自其他版本、没有这种风格时用原生风格。</summary>
        public static UiStyle Find(string id)
        {
            foreach (UiStyle style in All) if (style.Id == id) return style;
            return Native;
        }
    }
}

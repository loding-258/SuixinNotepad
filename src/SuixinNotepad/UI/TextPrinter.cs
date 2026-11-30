using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Printing;
using System.Windows.Forms;

namespace SuixinNotepad.UI
{
    /// <summary>打印纯文本：自动折行，页眉为文件名，页脚为页码。没有可用打印机或打印失败时提示用户。</summary>
    internal sealed class TextPrinter
    {
        private readonly PageSettings pageSettings = new PageSettings { Margins = new Margins(75, 75, 100, 100) };

        public void PageSetup(IWin32Window owner)
        {
            try
            {
                using (var dialog = new PageSetupDialog { PageSettings = pageSettings, EnableMetric = true })
                {
                    dialog.ShowDialog(owner);
                }
            }
            catch (Exception ex) when (ex is InvalidPrinterException || ex is Win32Exception)
            {
                MessageBox.Show(owner, "无法打开页面设置：" + ex.Message, MainForm.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        public void Print(IWin32Window owner, string text, Font font, string title)
        {
            try
            {
                PrintText(owner, text, font, title);
            }
            catch (Exception ex) when (ex is InvalidPrinterException || ex is Win32Exception || ex is InvalidOperationException)
            {
                MessageBox.Show(owner, "无法打印：" + ex.Message, MainForm.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void PrintText(IWin32Window owner, string text, Font font, string title)
        {
            using (var document = new PrintDocument { DocumentName = title, DefaultPageSettings = (PageSettings)pageSettings.Clone() })
            using (var dialog = new PrintDialog { Document = document, UseEXDialog = true, AllowSomePages = false })
            {
                if (dialog.ShowDialog(owner) != DialogResult.OK) return;

                string remaining = text.Replace("\n", "\r\n");
                int page = 0;
                using (var format = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.Word })
                using (var small = new Font(SystemFonts.MessageBoxFont.FontFamily, 9f))
                using (var header = new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisPath })
                using (var footer = new StringFormat { Alignment = StringAlignment.Center })
                {
                    format.FormatFlags |= StringFormatFlags.LineLimit | StringFormatFlags.MeasureTrailingSpaces;
                    document.PrintPage += (s, e) =>
                    {
                        page++;
                        Graphics g = e.Graphics!;
                        Rectangle bounds = e.MarginBounds;
                        if (bounds.Width <= 0 || bounds.Height <= 0)
                            throw new InvalidOperationException("页边距过大，没有可用的正文区域。");

                        // 制表位与正文使用同一台打印机的度量单位，并保留空格宽度。
                        float spaceWidth = g.MeasureString(" ", font, PointF.Empty, format).Width;
                        format.SetTabStops(0, new[] { 4 * spaceWidth });
                        g.MeasureString(remaining, font, bounds.Size, format, out int chars, out _);
                        if (remaining.Length > 0 && chars == 0)
                            throw new InvalidOperationException("正文区域容纳不了文字，请调整页边距或字号。");

                        float headerHeight = small.GetHeight(g);

                        g.DrawString(title, small, Brushes.Black, new RectangleF(bounds.Left, bounds.Top - headerHeight * 2, bounds.Width, headerHeight), header);
                        g.DrawString("第 " + page + " 页", small, Brushes.Black, new RectangleF(bounds.Left, bounds.Bottom + headerHeight, bounds.Width, headerHeight), footer);

                        g.DrawString(remaining.Substring(0, chars), font, Brushes.Black, bounds, format);
                        remaining = remaining.Substring(chars);
                        e.HasMorePages = remaining.Length > 0;
                    };
                    document.Print();
                }
            }
        }
    }
}

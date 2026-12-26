using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using SuixinNotepad.Core;

namespace SuixinNotepad.UI
{
    /// <summary>
    /// 主窗口底部的查找结果：列出当前标签页中的全部匹配及所在行，选中一项时通知主窗口定位。
    /// 列表使用虚拟模式，只为可见的行取文字，匹配很多时也能立即显示。
    /// </summary>
    internal sealed class SearchResultsPanel : Panel
    {
        private const TextFormatFlags CellFlags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.PreserveGraphicsClipping;

        private readonly Label summary = new Label
        {
            Dock = DockStyle.Fill,
            AutoEllipsis = true,
            UseMnemonic = false,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = Dpi.Scale(new Padding(6, 0, 0, 0)),
        };
        private readonly Button close = new Button
        {
            Text = "×",
            AccessibleName = "关闭查找结果",
            Dock = DockStyle.Right,
            Width = Dpi.Scale(32),
            FlatStyle = FlatStyle.Flat,
            TabStop = false,
        };
        private readonly Panel header = new Panel { Dock = DockStyle.Top, Height = Dpi.Scale(26) };
        private readonly ResultList list = new ResultList();
        private readonly ColumnHeader lineColumn = new ColumnHeader { Text = "行", TextAlign = HorizontalAlignment.Right };
        private readonly ColumnHeader textColumn = new ColumnHeader { Text = "内容" };

        private string text = "";
        private int matchLength;
        private List<SearchMatch> matches = new List<SearchMatch>();
        private bool updating;
        private UiStyle style = UiStyle.Native;

        public SearchResultsPanel()
        {
            Visible = false;

            list.Columns.AddRange(new[] { lineColumn, textColumn });
            list.RetrieveVirtualItem += (s, e) => e.Item = MakeItem(matches[e.ItemIndex]);
            list.DrawColumnHeader += DrawHeader;
            list.DrawSubItem += DrawCell;
            list.SelectedIndexChanged += (s, e) => { if (!updating) Raise(MatchSelected); };
            list.ItemActivate += (s, e) => Raise(MatchActivated);
            list.HandleCreated += (s, e) => style.ApplyScrollBars(list);
            list.ClientSizeChanged += (s, e) => LayoutColumns();
            close.FlatAppearance.BorderSize = 0;
            close.Click += (s, e) => CloseRequested?.Invoke(this, EventArgs.Empty);

            header.Controls.Add(summary);
            header.Controls.Add(close);
            Controls.Add(list);
            Controls.Add(header);
            ApplyStyle(style);
        }

        public void ApplyStyle(UiStyle style)
        {
            this.style = style;
            BackColor = list.BackColor = style.Paper;
            list.ForeColor = style.Ink;
            header.BackColor = style.Chrome;
            style.ApplyScrollBars(list);
            summary.ForeColor = close.ForeColor = style.TabInk;
            Invalidate(true);
        }

        /// <summary>选中了一项（单击或方向键），参数是它在结果中的序号。</summary>
        public event Action<int>? MatchSelected;

        /// <summary>双击或按回车确认了一项。</summary>
        public event Action<int>? MatchActivated;

        public event EventHandler? CloseRequested;

        public int MatchCount => matches.Count;

        public SearchMatch MatchAt(int index) => matches[index];

        /// <summary>显示一次查找的结果。text 是查找时的正文，matches 中的位置以它为准。不选中任何一项。</summary>
        public void ShowMatches(string text, FindOptions options, List<SearchMatch> matches)
        {
            updating = true;
            list.BeginUpdate();
            try
            {
                list.SelectedIndices.Clear();
                this.text = text;
                this.matches = matches;
                matchLength = options.Find.Length;
                summary.Text = "“" + options.Find + "”共 " + matches.Count.ToString("N0", CultureInfo.CurrentCulture) + " 处";
                list.VirtualListSize = matches.Count;
                LayoutColumns();
            }
            finally
            {
                list.EndUpdate();
                updating = false;
            }
            list.Invalidate();
        }

        /// <summary>选中第 index 项并滚动到可见，不触发 MatchSelected。</summary>
        public void SelectMatch(int index)
        {
            updating = true;
            try
            {
                list.SelectedIndices.Clear();
                list.SelectedIndices.Add(index);
                list.FocusedItem = list.Items[index];
                list.EnsureVisible(index);
            }
            finally
            {
                updating = false;
            }
        }

        public void FocusList() => list.Focus();

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                CloseRequested?.Invoke(this, EventArgs.Empty);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void Raise(Action<int>? handler)
        {
            if (list.SelectedIndices.Count == 1) handler?.Invoke(list.SelectedIndices[0]);
        }

        private ListViewItem MakeItem(SearchMatch match)
        {
            SearchSnippet snippet = TextSearch.Snippet(text, match.Start, matchLength);
            var item = new ListViewItem(match.Line.ToString(CultureInfo.InvariantCulture)) { Tag = snippet };
            item.SubItems.Add(snippet.Before + snippet.Match + snippet.After);
            return item;
        }

        private void LayoutColumns()
        {
            string widest = matches.Count == 0 ? "" : matches[matches.Count - 1].Line.ToString(CultureInfo.InvariantCulture);
            lineColumn.Width = Math.Max(Dpi.Scale(56), TextRenderer.MeasureText(widest, Font).Width + Dpi.Scale(12));
            textColumn.Width = Math.Max(Dpi.Scale(60), list.ClientSize.Width - lineColumn.Width);
        }

        private void DrawHeader(object? sender, DrawListViewColumnHeaderEventArgs e)
        {
            if (style == UiStyle.Native)
            {
                e.DrawDefault = true;
                return;
            }
            using (var brush = new SolidBrush(style.Paper)) e.Graphics.FillRectangle(brush, e.Bounds);
            using (var pen = new Pen(style.Border)) e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            TextRenderer.DrawText(e.Graphics, e.Header.Text, list.Font, Rectangle.Inflate(e.Bounds, -Dpi.Scale(6), 0), style.FaintInk,
                CellFlags | (e.ColumnIndex == 0 ? TextFormatFlags.Right : TextFormatFlags.Left));
        }

        private void DrawCell(object? sender, DrawListViewSubItemEventArgs e)
        {
            bool selected = e.Item.Selected;
            Color back = !selected ? list.BackColor : list.Focused ? style.Selection : style == UiStyle.Native ? SystemColors.Control : style.Chrome;
            Color fore = selected && list.Focused ? style.SelectionInk : list.ForeColor;
            using (var brush = new SolidBrush(back)) e.Graphics.FillRectangle(brush, e.Bounds);

            Rectangle bounds = Rectangle.Inflate(e.Bounds, -Dpi.Scale(6), 0);
            if (e.ColumnIndex == 0)
            {
                TextRenderer.DrawText(e.Graphics, e.SubItem.Text, list.Font, bounds, selected ? fore : style == UiStyle.Native ? Color.Gray : style.FaintInk, CellFlags | TextFormatFlags.Right);
                return;
            }

            var snippet = (SearchSnippet)e.Item.Tag;
            int x = DrawPart(e.Graphics, snippet.Before, bounds, bounds.Left, fore, Color.Empty);
            x = DrawPart(e.Graphics, snippet.Match, bounds, x, style.Ink, style.MatchBack);
            DrawPart(e.Graphics, snippet.After, bounds, x, fore, Color.Empty);
        }

        /// <summary>从 x 起画一段文字，返回这段文字的右边界。</summary>
        private int DrawPart(Graphics g, string part, Rectangle bounds, int x, Color fore, Color back)
        {
            if (part.Length == 0 || x >= bounds.Right) return x;
            int width = TextRenderer.MeasureText(g, part, list.Font, new Size(int.MaxValue, bounds.Height), CellFlags).Width;
            var area = new Rectangle(x, bounds.Top, Math.Min(width, bounds.Right - x), bounds.Height);
            TextRenderer.DrawText(g, part, list.Font, area, fore, back, CellFlags);
            return x + width;
        }

        private sealed class ResultList : ListView
        {
            public ResultList()
            {
                View = View.Details;
                VirtualMode = true;
                OwnerDraw = true;
                FullRowSelect = true;
                MultiSelect = false;
                HideSelection = false;
                HeaderStyle = ColumnHeaderStyle.Nonclickable;
                BorderStyle = BorderStyle.None;
                Dock = DockStyle.Fill;
                DoubleBuffered = true;
                AccessibleName = "查找结果";
            }
        }
    }
}

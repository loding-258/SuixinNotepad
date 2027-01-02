using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using SuixinNotepad.Core;

namespace SuixinNotepad.UI
{
    /// <summary>结构树的展开情况、选中项和滚动位置，以键名和序号表示，正文修改后仍可恢复。</summary>
    internal sealed class JsonTreeState
    {
        /// <summary>最外层是否展开。</summary>
        public bool RootExpanded { get; set; }

        public Branch Root { get; set; } = new Branch();

        /// <summary>从最外层的下一级起，各级的名称。没有选中项时为 null。</summary>
        public string[]? Selected { get; set; }

        /// <summary>显示在最上方的一项。</summary>
        public string[]? Top { get; set; }

        /// <summary>已展开的下级，按名称查找。</summary>
        public sealed class Branch : Dictionary<string, Branch>
        {
            public Branch() : base(StringComparer.Ordinal) { }
        }
    }

    /// <summary>
    /// 主窗口右侧的 JSON 结构：用树列出键名、值和项数，选中一项时通知主窗口定位。
    /// 节点在展开时才建立；项数很多时先按序号分段，每级最多 GroupSize 个节点。
    /// </summary>
    internal sealed class JsonPanel : Panel
    {
        /// <summary>一级中最多直接列出的项数。</summary>
        private const int GroupSize = 1000;

        /// <summary>键名和值各自显示的最大长度。树控件每个节点最多显示约 260 个字符。</summary>
        private const int KeyLength = 80;
        private const int ValueLength = 160;

        /// <summary>数组中的值在这个长度以内时，定位时选中整个值。</summary>
        private const int SelectableLength = 200;

        private const TextFormatFlags LabelFlags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.PreserveGraphicsClipping;

        private readonly Label title = new Label
        {
            Text = "JSON 结构",
            Dock = DockStyle.Fill,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = Dpi.Scale(new Padding(6, 0, 0, 0)),
        };
        private readonly Button close = new Button
        {
            Text = "×",
            AccessibleName = "关闭 JSON 结构",
            Dock = DockStyle.Right,
            Width = Dpi.Scale(32),
            FlatStyle = FlatStyle.Flat,
            TabStop = false,
        };
        private readonly Panel header = new Panel { Dock = DockStyle.Top, Height = Dpi.Scale(26) };
        private readonly StructureTree tree = new StructureTree();
        private readonly LinkLabel error = new LinkLabel
        {
            Dock = DockStyle.Fill,
            Visible = false,
            UseMnemonic = false,
            LinkBehavior = LinkBehavior.HoverUnderline,
            Padding = Dpi.Scale(new Padding(6, 8, 6, 0)),
        };

        private JsonText? json;
        private JsonTreeState? savedState;
        private UiStyle style = UiStyle.Native;

        public JsonPanel()
        {
            tree.BeforeExpand += (s, e) => Populate((Entry)e.Node);
            tree.DrawNode += DrawLabel;
            tree.HandleCreated += (s, e) => style.ApplyScrollBars(tree, "Explorer");
            tree.AfterSelect += (s, e) => { if (e.Action == TreeViewAction.ByKeyboard) NodeSelected?.Invoke(this, EventArgs.Empty); };
            // 再次单击已选中的一项不会触发 AfterSelect，但仍应回到它的位置，所以单击在这里处理
            tree.NodeMouseClick += (s, e) =>
            {
                if (e.Button != MouseButtons.Left || tree.HitTest(e.Location).Location == TreeViewHitTestLocations.PlusMinus) return;
                tree.SelectedNode = e.Node;
                NodeSelected?.Invoke(this, EventArgs.Empty);
            };
            tree.NodeMouseDoubleClick += (s, e) => { if (e.Node.Nodes.Count == 0) NodeActivated?.Invoke(this, EventArgs.Empty); };
            tree.Activated += (s, e) => { if (tree.SelectedNode != null) NodeActivated?.Invoke(this, EventArgs.Empty); };
            error.LinkClicked += (s, e) => ErrorActivated?.Invoke(this, EventArgs.Empty);
            close.FlatAppearance.BorderSize = 0;
            close.Click += (s, e) => CloseRequested?.Invoke(this, EventArgs.Empty);

            header.Controls.Add(title);
            header.Controls.Add(close);
            Controls.Add(tree);
            Controls.Add(error);
            Controls.Add(header);
            ApplyStyle(style);
        }

        /// <summary>单击或用方向键选中了一项。</summary>
        public event EventHandler? NodeSelected;

        /// <summary>双击没有下级的一项，或按回车确认了选中项。</summary>
        public event EventHandler? NodeActivated;

        /// <summary>点击了错误信息。</summary>
        public event EventHandler? ErrorActivated;

        public event EventHandler? CloseRequested;

        /// <summary>选中项在正文中对应的选区。没有选中项时为 null。</summary>
        public TextRange? SelectedRange => (tree.SelectedNode as Entry)?.Target;

        public void ApplyStyle(UiStyle style)
        {
            this.style = style;
            BackColor = tree.BackColor = error.BackColor = style.Paper;
            tree.ForeColor = error.ForeColor = style.Ink;
            header.BackColor = style.Chrome;
            title.ForeColor = close.ForeColor = style.TabInk;
            error.LinkColor = error.ActiveLinkColor = error.VisitedLinkColor = style.Link;
            style.ApplyScrollBars(tree, "Explorer");
            Invalidate(true);
        }

        /// <summary>显示一份 JSON 的结构，恢复上一份结构的展开情况、选中项和滚动位置。</summary>
        public void ShowStructure(JsonText json)
        {
            JsonTreeState? state = State;
            tree.BeginUpdate();
            try
            {
                tree.Nodes.Clear();
                this.json = json;
                Entry root = CreateEntry(json.Root, "", "");
                tree.Nodes.Add(root);
                if (state == null || state.RootExpanded) Expand(root, state?.Root ?? new JsonTreeState.Branch());
                tree.SelectedNode = state?.Selected == null ? null : FindEntry(root, state.Selected);
                tree.TopNode = (state?.Top == null ? null : FindEntry(root, state.Top)) ?? root;
            }
            finally
            {
                tree.EndUpdate();
            }
            error.Visible = false;
            tree.Visible = true;
        }

        /// <summary>正文不是正确的 JSON 时，用错误信息代替结构。</summary>
        public void ShowError(string message)
        {
            savedState = State;
            json = null;
            tree.Nodes.Clear();
            error.Text = message;
            tree.Visible = false;
            error.Visible = true;
        }

        /// <summary>换到另一个标签页：清除内容，以后按 state 恢复。</summary>
        public void Reset(JsonTreeState? state)
        {
            json = null;
            savedState = state;
            tree.Nodes.Clear();
            tree.Visible = true;
            error.Visible = false;
        }

        /// <summary>当前的展开情况。显示错误期间为出错之前的情况，还没有显示过结构时为 null。</summary>
        public JsonTreeState? State
        {
            get
            {
                if (json == null) return savedState;
                var root = (Entry)tree.Nodes[0];
                return new JsonTreeState
                {
                    RootExpanded = root.IsExpanded,
                    Root = ExpandedBelow(root),
                    Selected = PathOf(tree.SelectedNode),
                    Top = PathOf(tree.TopNode),
                };
            }
        }

        private static JsonTreeState.Branch ExpandedBelow(Entry entry)
        {
            var branch = new JsonTreeState.Branch();
            foreach (TreeNode node in entry.Nodes)
                if (node.IsExpanded) branch[node.Name] = ExpandedBelow((Entry)node);
            return branch;
        }

        private static string[]? PathOf(TreeNode? node)
        {
            if (node == null) return null;
            var path = new List<string>();
            for (; node.Parent != null; node = node.Parent) path.Add(node.Name);
            path.Reverse();
            return path.ToArray();
        }

        private static Entry? FindEntry(Entry root, string[] path)
        {
            Entry? entry = root;
            foreach (string name in path)
            {
                entry = entry.Nodes.Cast<TreeNode>().FirstOrDefault(node => node.Name == name) as Entry;
                if (entry == null) return null;
            }
            return entry;
        }

        private void Expand(Entry entry, JsonTreeState.Branch expanded)
        {
            Populate(entry);
            entry.Expand();
            if (expanded.Count == 0) return;
            foreach (Entry child in entry.Nodes.Cast<TreeNode>().OfType<Entry>().ToArray())
                if (child.Items.Count > 0 && expanded.TryGetValue(child.Name, out JsonTreeState.Branch below)) Expand(child, below);
        }

        /// <summary>首次展开时建立下一级节点。</summary>
        private void Populate(Entry entry)
        {
            if (entry.Populated) return;
            entry.Populated = true;

            JsonItems items = entry.Items;
            int step = 1;
            while ((items.Count - 1) / step >= GroupSize) step *= GroupSize;

            var children = new List<TreeNode>();
            int index = 0;
            foreach (JsonNode node in json!.Read(items))
            {
                if (step == 1) children.Add(CreateItem(node, items.First + index));
                else if (index % step == 0) children.Add(CreateGroup(node, items, index, Math.Min(step, items.Count - index)));
                index++;
            }
            tree.BeginUpdate();
            try
            {
                entry.Nodes.Clear();
                entry.Nodes.AddRange(children.ToArray());
            }
            finally
            {
                tree.EndUpdate();
            }
        }

        private Entry CreateItem(JsonNode node, int index)
        {
            string position = index.ToString(CultureInfo.InvariantCulture);
            if (!node.HasKey) return CreateEntry(node, position, position);
            string key = json!.Text.Substring(node.KeyStart + 1, node.KeyEnd - node.KeyStart - 2);
            string label = key.Length == 0 ? "\"\"" : json.Preview(node.KeyStart + 1, node.KeyEnd - 1, KeyLength);
            return CreateEntry(node, key, label);
        }

        private Entry CreateEntry(JsonNode node, string name, string label)
        {
            string value = Describe(node);
            TextRange target = node.HasKey ? new TextRange(node.KeyStart, node.KeyEnd - node.KeyStart)
                : node.Count > 0 ? new TextRange(node.Start, 1)
                : new TextRange(node.Start, node.End - node.Start <= SelectableLength ? node.End - node.Start : 0);
            JsonItems items = node.Count > 0 ? json!.ItemsOf(node) : default;
            return new Entry(name, label.Length == 0 ? "" : label + ": ", value, target, items);
        }

        /// <summary>一段连续的项，如“1000 – 1999”。</summary>
        private static Entry CreateGroup(JsonNode first, JsonItems items, int offset, int count)
        {
            int from = items.First + offset;
            string range = from.ToString(CultureInfo.InvariantCulture) + " – " + (from + count - 1).ToString(CultureInfo.InvariantCulture);
            return new Entry(from.ToString(CultureInfo.InvariantCulture), range, "", new TextRange(first.ItemStart, 0),
                new JsonItems(first.ItemStart, from, count, items.Keyed));
        }

        private string Describe(JsonNode node)
        {
            string count = node.Count.ToString("N0", CultureInfo.CurrentCulture) + " 项";
            switch (json!.Text[node.Start])
            {
                case '{': return node.Count == 0 ? "{ }" : "{ " + count + " }";
                case '[': return node.Count == 0 ? "[ ]" : "[ " + count + " ]";
                default: return json.Preview(node.Start, node.End, ValueLength);
            }
        }

        /// <summary>键名用正文颜色，值用较浅的颜色。</summary>
        private void DrawLabel(object? sender, DrawTreeNodeEventArgs e)
        {
            // 节点不在可见区域时，控件也会以空的范围要求绘制
            if (e.Bounds.Width <= 0 || e.Bounds.Height <= 0) return;
            var entry = (Entry)e.Node;
            bool selected = entry.IsSelected;
            Color back = !selected ? tree.BackColor : tree.Focused ? style.Selection : style == UiStyle.Native ? SystemColors.Control : style.Chrome;
            Color ink = selected && tree.Focused ? style.SelectionInk : tree.ForeColor;
            Color faint = selected && tree.Focused ? style.SelectionInk : style == UiStyle.Native ? SystemColors.GrayText : style.FaintInk;

            Size unlimited = new Size(int.MaxValue, e.Bounds.Height);
            int keyWidth = TextRenderer.MeasureText(e.Graphics, entry.Label, tree.Font, unlimited, LabelFlags).Width;
            int valueWidth = TextRenderer.MeasureText(e.Graphics, entry.Value, tree.Font, unlimited, LabelFlags).Width;
            int padding = Dpi.Scale(2);
            // 深色主题会在选中项左侧多画一条蓝线，向左多填一个像素盖住它
            var area = new Rectangle(e.Bounds.Left - 1, e.Bounds.Top, Math.Max(e.Bounds.Width, keyWidth + valueWidth + 2 * padding) + 1, e.Bounds.Height);
            using (var brush = new SolidBrush(back)) e.Graphics.FillRectangle(brush, area);
            var text = new Rectangle(area.Left + padding, area.Top, keyWidth, area.Height);
            TextRenderer.DrawText(e.Graphics, entry.Label, tree.Font, text, ink, LabelFlags);
            text = new Rectangle(text.Right, area.Top, valueWidth, area.Height);
            TextRenderer.DrawText(e.Graphics, entry.Value, tree.Font, text, entry.Label.Length == 0 ? ink : faint, LabelFlags);
        }

        /// <summary>树中的一项，或按序号划分的一段。</summary>
        private sealed class Entry : TreeNode
        {
            public Entry(string name, string label, string value, TextRange target, JsonItems items) : base(label + value)
            {
                Name = name;
                Label = label;
                Value = value;
                Target = target;
                Items = items;
                Populated = items.Count == 0;
                // 先放一个空节点，让控件显示展开按钮
                if (!Populated) Nodes.Add(new TreeNode());
            }

            public string Label { get; }
            public string Value { get; }

            /// <summary>定位时在正文中选中的范围：键名，数组中较短的值，或括号。</summary>
            public TextRange Target { get; }

            /// <summary>下级的各项。</summary>
            public JsonItems Items { get; }

            public bool Populated { get; set; }
        }

        private sealed class StructureTree : TreeView
        {
            public StructureTree()
            {
                Dock = DockStyle.Fill;
                BorderStyle = BorderStyle.None;
                DrawMode = TreeViewDrawMode.OwnerDrawText;
                HideSelection = false;
                ShowLines = false;
                ItemHeight = Dpi.Scale(22);
                Indent = Dpi.Scale(18);
                AccessibleName = "JSON 结构";
            }

            /// <summary>按下回车。</summary>
            public event EventHandler? Activated;

            protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
            {
                if (keyData == Keys.Enter)
                {
                    Activated?.Invoke(this, EventArgs.Empty);
                    return true;
                }
                return base.ProcessCmdKey(ref msg, keyData);
            }
        }
    }
}

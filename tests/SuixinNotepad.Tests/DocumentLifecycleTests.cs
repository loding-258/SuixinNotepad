using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using SuixinNotepad.Core;
using SuixinNotepad.UI;
using Xunit;

namespace SuixinNotepad.Tests
{
    [Collection("Windows 界面")]
    public class DocumentLifecycleTests
    {
        [Fact]
        public void 大文件按缩放恢复文末选区且编辑后完整写回()
        {
            WithDocument(NoteKind.File, "起始标签", (form, first, _) =>
            {
                string path = Path.Combine(Path.GetDirectoryName(first.Path)!, "长笔记.txt");
                const string row = "开头123，正文包含中文和 English，保留原来的换行。\r\n";
                var content = new StringBuilder();
                int rows = 10 * 1024 * 1024 / Encoding.UTF8.GetByteCount(row);
                for (int i = 0; i < rows; i++) content.Append(row);
                content.Append("最后一行");
                File.WriteAllText(path, content.ToString());

                int start = content.Length - rows - 2;
                var doc = new NoteDocument(path, NoteKind.File) { PendingSelectionStart = start, PendingSelectionLength = 2 };
                RunCommand(form, "SetZoom", 150);
                RunCommand(form, "AddDocument", doc, 1);
                Assert.Equal(true, RunCommand(form, "ActivateDocument", doc, false));

                NoteEditor editor = doc.Editor!;
                Assert.False(doc.Dirty);
                Assert.Equal(150, editor.ZoomPercent);
                Assert.Equal(start, editor.SelectionStart);
                Assert.Equal(2, editor.SelectionLength);
                Assert.InRange(editor.GetPositionFromCharIndex(start).Y, 0, editor.ClientSize.Height - 1);
                editor.GetCaretLineColumn(out int line, out int column);
                Assert.Equal(rows + 1, line);
                Assert.Equal(5, column);

                editor.ReplaceSelection("一段文字");
                Assert.True(doc.Dirty);
                RunCommand(form, "AutosaveTick");
                Assert.False(doc.Dirty);
                content.Length -= 2;
                Assert.Equal(content.Append("一段文字").ToString(), File.ReadAllText(path));
            });
        }

        [Fact]
        public void 关闭空白笔记保留磁盘上被其他程序写入的内容()
        {
            WithDocument(NoteKind.Named, "", (form, doc, paths) =>
            {
                File.WriteAllText(doc.Path, "其他程序写入");

                RunCommand(form, "CloseTab", 0);

                Assert.Equal("其他程序写入", File.ReadAllText(doc.Path));
                var history = JsonFile.LoadOrDefault(paths.HistoryFile, () => new TabHistory(), out string? warning);
                Assert.Null(warning);
                Assert.Contains(history.Entries, entry => entry.Path == doc.Path);
            });
        }

        [Fact]
        public void 手动保存未编辑的文件时存档保留原始换行()
        {
            const string original = "第一行\r\n第二行\n第三行\r";
            WithDocument(NoteKind.File, original, (form, doc, paths) =>
            {
                RunCommand(form, "ManualSave");

                byte[] expected = Encoding.UTF8.GetBytes(original);
                Assert.Equal(expected, File.ReadAllBytes(doc.Path));
                var backups = new BackupStore(paths.BackupRoot);
                Assert.Equal(expected, backups.Read(Assert.Single(backups.List(doc.Path))));
            });
        }

        [Fact]
        public void 恢复草稿的多行存档时保留原有文件名和撤消记录()
        {
            WithDocument(NoteKind.Draft, "原来的一行", (form, doc, paths) =>
            {
                const string restored = "另一行\r\n存档中的第二行\n";
                var backups = new BackupStore(paths.BackupRoot);
                backups.Create(doc.Path, Encoding.UTF8.GetBytes(restored));
                BackupEntry entry = Assert.Single(backups.List(doc.Path));
                string originalPath = doc.Path;

                RunCommand(form, "RestoreBackup", doc, entry);

                Assert.Equal(originalPath, doc.Path);
                Assert.Equal(restored, File.ReadAllText(originalPath));
                Assert.Equal(TextFile.NormalizeNewlines(restored), doc.Editor!.GetText());
                Assert.False(doc.Dirty);
                doc.Editor.Undo();
                Assert.Equal("原来的一行", doc.Editor.GetText());
            });
        }

        [Fact]
        public void 清空标签页后重新打开时恢复指定编码且仍以BOM为准()
        {
            WithDocument(NoteKind.File, "é", (form, doc, paths) =>
            {
                RunCommand(form, "ReopenWithEncoding", TextEncoding.Gbk);
                Assert.Equal("茅", doc.Editor!.GetText());
                RunCommand(form, "ClearAllTabs");

                TabHistory history = JsonFile.Load<TabHistory>(paths.HistoryFile);
                TabHistoryEntry entry = Assert.Single(history.Entries);
                Assert.Equal(TextEncoding.Gbk.Name, entry.Encoding);
                RunCommand(form, "OpenFromHistory", entry);
                Assert.Equal("茅", ActiveDocument(form).Editor!.GetText());

                RunCommand(form, "ClearAllTabs");
                RunCommand(form, "OpenFiles", (object)new[] { doc.Path });
                Assert.Equal("茅", ActiveDocument(form).Editor!.GetText());

                RunCommand(form, "ClearAllTabs");
                File.WriteAllText(doc.Path, "外部程序使用 UTF-8", new UTF8Encoding(true));
                RunCommand(form, "OpenFiles", (object)new[] { doc.Path });
                NoteDocument reopened = ActiveDocument(form);
                Assert.Equal("外部程序使用 UTF-8", reopened.Editor!.GetText());
                Assert.Same(TextEncoding.Utf8Bom, reopened.Encoding);
                Assert.False(reopened.EncodingForced);
            });
        }

        [Fact]
        public void 外部打开请求在窗口可用后依次切换标签()
        {
            WithDocument(NoteKind.File, "当前正在编辑", (form, doc, paths) =>
            {
                string directory = Path.GetDirectoryName(doc.Path)!;
                string first = Path.Combine(directory, "第一个请求.txt");
                string second = Path.Combine(directory, "第二个请求.txt");
                File.WriteAllText(first, "先打开");
                File.WriteAllText(second, "后打开");

                form.Enabled = false;
                form.OpenFromOtherInstance(new[] { first });
                form.OpenFromOtherInstance(new[] { second });
                Assert.Same(doc, ActiveDocument(form));
                Assert.Single(JsonFile.Load<SessionState>(paths.SessionFile).Tabs);

                form.Enabled = true;
                RunCommand(form, "OpenPendingFiles");
                Assert.Equal(second, ActiveDocument(form).Path);
                Assert.Equal(new[] { doc.Path, first, second },
                    JsonFile.Load<SessionState>(paths.SessionFile).Tabs.ConvertAll(tab => tab.Path));
            });
        }

        [Fact]
        public void Json结构随正文更新并在切换标签后恢复展开情况()
        {
            WithDocument(NoteKind.File, "普通文本", (form, text, paths) =>
            {
                string path = Path.Combine(Path.GetDirectoryName(text.Path)!, "数据.json");
                File.WriteAllText(path, "{\"a\":{\"b\":[1,2]},\"c\":3}");
                RunCommand(form, "OpenFiles", (object)new[] { path });
                NoteDocument doc = ActiveDocument(form);
                TreeView tree = JsonTree(form);
                WaitForStructure(form);
                Assert.Equal(new[] { "a: { 1 项 }", "c: 3" }, Labels(tree.Nodes[0]));
                tree.Nodes[0].Nodes[0].Expand();
                tree.SelectedNode = tree.Nodes[0].Nodes[0].Nodes[0];

                // 结构还没有跟上正文时选中一项，更新后定位到新的位置
                doc.Editor!.Select(0, 0);
                doc.Editor.ReplaceSelection("\n\n");
                RunCommand(form, "LocateJsonNode");
                WaitForStructure(form);
                Assert.Equal("\"b\"", doc.Editor.GetTextRange(doc.Editor.SelectionStart, doc.Editor.SelectionStart + doc.Editor.SelectionLength));

                RunCommand(form, "RewriteJson", true);
                Assert.Equal("{\n  \"a\": {\n    \"b\": [\n      1,\n      2\n    ]\n  },\n  \"c\": 3\n}", doc.Editor.GetText());
                doc.Editor.Undo();
                Assert.Equal("\n\n{\"a\":{\"b\":[1,2]},\"c\":3}", doc.Editor.GetText());

                // 出错期间不显示结构，改正后恢复原来的展开情况
                doc.Editor.Select(2, 1);
                doc.Editor.ReplaceSelection("");
                WaitForStructure(form);
                Assert.Empty(tree.Nodes);
                doc.Editor.Undo();
                WaitForStructure(form);
                Assert.True(tree.Nodes[0].Nodes[0].IsExpanded);

                RunCommand(form, "ActivateDocument", text, false);
                Assert.Empty(tree.Nodes);
                RunCommand(form, "ActivateDocument", doc, false);
                WaitForStructure(form);
                Assert.Equal(new[] { "b: [ 2 项 ]" }, Labels(tree.Nodes[0].Nodes[0]));
                Assert.Equal("b", tree.SelectedNode.Name);
            });
        }

        [Fact]
        public void Json项数很多时按序号分段()
        {
            WithDocument(NoteKind.File, "", (form, text, paths) =>
            {
                string path = Path.Combine(Path.GetDirectoryName(text.Path)!, "数组.json");
                File.WriteAllText(path, "[" + string.Join(",", Enumerable.Range(0, 2500)) + "]");
                RunCommand(form, "OpenFiles", (object)new[] { path });
                WaitForStructure(form);
                TreeNode root = JsonTree(form).Nodes[0];
                Assert.Equal(new[] { "0 – 999", "1000 – 1999", "2000 – 2499" }, Labels(root));
                root.Nodes[2].Expand();
                Assert.Equal(500, root.Nodes[2].Nodes.Count);
                Assert.Equal("2499: 2499", root.Nodes[2].Nodes[499].Text);
            });
        }

        private static TreeView JsonTree(MainForm form)
        {
            var panel = (Control)typeof(MainForm).GetField("jsonPanel", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form);
            TreeView tree = Assert.Single(panel.Controls.OfType<TreeView>());
            IntPtr unused = tree.Handle;
            return tree;
        }

        private static string[] Labels(TreeNode node) =>
            node.Nodes.Cast<TreeNode>().Select(child => child.Text).ToArray();

        /// <summary>处理窗口消息，直到结构树与正文一致。</summary>
        private static void WaitForStructure(MainForm form)
        {
            int Revision(string name) => (int)typeof(MainForm).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form);
            var watch = Stopwatch.StartNew();
            while (Revision("jsonShownRevision") != Revision("jsonRevision"))
            {
                Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "结构树没有更新。");
                Application.DoEvents();
                Thread.Sleep(5);
            }
        }

        private static void WithDocument(NoteKind kind, string content, Action<MainForm, NoteDocument, AppPaths> test)
        {
            Exception? error = null;
            var thread = new Thread(() =>
            {
                try
                {
                    // 没有 Application.Run 时，DoEvents 结束会卸下自动安装的同步上下文，后台操作就回不到这个线程
                    WindowsFormsSynchronizationContext.AutoInstall = false;
                    SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                    using (var temp = new TempDir())
                    {
                        var paths = new AppPaths(temp.File("data"));
                        var settings = new AppSettings { NotesFolder = temp.Path, AutoCheckUpdates = false };
                        using (var form = new MainForm(paths, settings, new SessionState(), new TabHistory(), Array.Empty<string>()))
                        {
                            string path = temp.File("原文件.txt");
                            File.WriteAllText(path, content);
                            var doc = new NoteDocument(path, kind);
                            RunCommand(form, "AddDocument", doc, 0);
                            Assert.Equal(true, RunCommand(form, "ActivateDocument", doc, false));
                            test(form, doc, paths);
                        }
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

        private static NoteDocument ActiveDocument(MainForm form) =>
            Assert.IsType<NoteDocument>(typeof(MainForm).GetField("active", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form));

        private static object? RunCommand(MainForm form, string name, params object[] arguments)
        {
            MethodInfo method = typeof(MainForm).GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new MissingMethodException(typeof(MainForm).Name, name);
            return method.Invoke(form, arguments);
        }
    }
}

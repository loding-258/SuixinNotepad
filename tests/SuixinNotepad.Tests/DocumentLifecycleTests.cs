using System;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using SuixinNotepad.Core;
using SuixinNotepad.UI;
using Xunit;

namespace SuixinNotepad.Tests
{
    [Collection("Windows 界面")]
    public class DocumentLifecycleTests
    {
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

        private static void WithDocument(NoteKind kind, string content, Action<MainForm, NoteDocument, AppPaths> test)
        {
            Exception? error = null;
            var thread = new Thread(() =>
            {
                try
                {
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

        private static object? RunCommand(MainForm form, string name, params object[] arguments)
        {
            MethodInfo method = typeof(MainForm).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingMethodException(typeof(MainForm).Name, name);
            return method.Invoke(form, arguments);
        }
    }
}

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using SuixinNotepad.Core;

namespace SuixinNotepad.UI
{
    /// <summary>编辑、查找、格式、查看、更新等菜单命令。</summary>
    internal sealed partial class MainForm : IFindHost
    {
        #region 编辑

        private void SearchWithBing()
        {
            NoteEditor? editor = Editor;
            if (editor == null || editor.SelectionLength == 0) return;
            string query = editor.GetTextRange(editor.SelectionStart, editor.SelectionStart + Math.Min(editor.SelectionLength, 500)).Trim();
            if (query.Length == 0) return;
            StartProcess(new ProcessStartInfo("https://www.bing.com/search?q=" + Uri.EscapeDataString(query)) { UseShellExecute = true });
        }

        /// <summary>启动外部程序（浏览器、资源管理器）。启动失败时在状态栏提示。</summary>
        private void StartProcess(ProcessStartInfo info)
        {
            try
            {
                Process.Start(info);
            }
            catch (Win32Exception ex)
            {
                ShowMessage("无法打开“" + info.FileName + "”：" + ex.Message);
            }
        }

        private static string DateTimeStamp()
        {
            DateTime now = DateTime.Now;
            return now.ToString("t", CultureInfo.CurrentCulture) + " " + now.ToString("d", CultureInfo.CurrentCulture);
        }

        private void InsertDateTime() => Editor?.ReplaceSelection(DateTimeStamp());

        private void GoToLine()
        {
            NoteEditor? editor = Editor;
            if (editor == null) return;
            string text = editor.GetText();
            int lineCount = 1;
            foreach (char c in text) if (c == '\n') lineCount++;
            editor.GetCaretLineColumn(out int currentLine, out _);

            string? input = InputDialog.Ask(this, "转到指定行", "行号(&L):", currentLine.ToString(CultureInfo.InvariantCulture), "转到", value =>
            {
                if (!int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n < 1) return "请输入行号。";
                return n > lineCount ? "行数超过了总行数" : null;
            });
            if (input == null) return;

            int start = TextSearch.LineStart(text, int.Parse(input.Trim(), CultureInfo.InvariantCulture));
            editor.SelectAndReveal(start, 0);
        }

        #endregion

        #region 查找

        private FindOptions RememberedFindOptions() => new FindOptions
        {
            Find = settings.FindText,
            Replace = settings.ReplaceText,
            MatchCase = settings.FindMatchCase,
            WrapAround = settings.FindWrapAround,
        };

        private void Remember(FindOptions options)
        {
            settings.FindText = options.Find;
            settings.ReplaceText = options.Replace;
            settings.FindMatchCase = options.MatchCase;
            settings.FindWrapAround = options.WrapAround;
        }

        private void OpenFind(bool replaceMode)
        {
            NoteEditor? editor = Editor;
            if (editor == null) return;
            if (findDialog == null) findDialog = new FindReplaceDialog(this);
            findDialog.Open(this, replaceMode, SelectedQuery(editor), RememberedFindOptions());
        }

        /// <summary>可以当作查找内容的选中文字：不跨行、不超过 200 字，否则返回空串。</summary>
        private static string SelectedQuery(NoteEditor editor)
        {
            if (editor.SelectionLength == 0 || editor.SelectionLength > 200) return "";
            string selected = editor.GetTextRange(editor.SelectionStart, editor.SelectionStart + editor.SelectionLength);
            return selected.IndexOf('\n') < 0 ? selected : "";
        }

        /// <summary>Ctrl+Shift+F：列出选中文字的全部匹配。没有选中文字时打开查找窗口。</summary>
        private void FindAllSelected()
        {
            NoteEditor? editor = Editor;
            if (editor == null) return;
            FindOptions options = RememberedFindOptions();
            options.Find = SelectedQuery(editor);
            if (options.Find.Length == 0) OpenFind(false);
            else FindAll(options);
        }

        public bool FindAll(FindOptions options)
        {
            NoteEditor? editor = Editor;
            if (editor == null || options.Find.Length == 0) return false;
            Remember(options);
            searchOptions = options;
            RefreshSearchResults();
            if (searchResults.MatchCount == 0)
            {
                CloseSearchResults();
                ShowNotFound(options);
                return false;
            }

            if (!searchResults.Visible)
            {
                searchResults.Height = Math.Min(searchResults.Height, editorHost.Height / 2);
                searchResults.Visible = searchSplitter.Visible = true;
            }
            // 从光标处的匹配开始看，光标之后没有匹配时从头开始
            int current = 0;
            int caret = editor.SelectionStart;
            while (current < searchResults.MatchCount && searchResults.MatchAt(current).Start < caret) current++;
            if (current == searchResults.MatchCount) current = 0;
            searchResults.SelectMatch(current);
            ShowSearchMatch(current);
            Activate();
            searchResults.FocusList();
            return true;
        }

        /// <summary>按当前标签页的正文重新查找，更新结果列表。</summary>
        private void RefreshSearchResults()
        {
            searchTimer.Stop();
            if (Editor == null) return;
            string text = Editor.GetText();
            searchResults.ShowMatches(text, searchOptions, TextSearch.FindAll(text, searchOptions));
        }

        /// <summary>在编辑器中选中第 index 处匹配。</summary>
        private void ShowSearchMatch(int index)
        {
            // 正文刚改过、列表还没更新时，先更新再定位
            if (searchTimer.Enabled)
            {
                RefreshSearchResults();
                if (searchResults.MatchCount == 0) return;
                index = Math.Min(index, searchResults.MatchCount - 1);
                searchResults.SelectMatch(index);
            }
            Editor?.SelectAndReveal(searchResults.MatchAt(index).Start, searchOptions.Find.Length);
        }

        private void CloseSearchResults()
        {
            // 从查找窗口发起时焦点不在列表中，留在原处
            bool focused = searchResults.ContainsFocus;
            searchTimer.Stop();
            searchResults.Visible = searchSplitter.Visible = false;
            searchResults.ShowMatches("", searchOptions, new List<SearchMatch>());
            if (focused) Editor?.Focus();
        }

        private void ShowNotFound(FindOptions options)
        {
            IWin32Window owner = findDialog != null && findDialog.Visible ? (IWin32Window)findDialog : this;
            MessageBox.Show(owner, "找不到“" + options.Find + "”", AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        /// <summary>F3 / Shift+F3：用上次的查找内容继续查找。</summary>
        private void FindAgain(bool up)
        {
            if (settings.FindText.Length == 0)
            {
                OpenFind(false);
                return;
            }
            FindOptions options = RememberedFindOptions();
            options.Up = up;
            FindNext(options);
        }

        public void FindNext(FindOptions options)
        {
            NoteEditor? editor = Editor;
            if (editor == null || options.Find.Length == 0) return;
            Remember(options);
            int hit = TextSearch.FindNext(editor.GetText(), options, editor.SelectionStart, editor.SelectionLength);
            if (hit < 0)
            {
                ShowNotFound(options);
                return;
            }
            editor.SelectAndReveal(hit, options.Find.Length);
        }

        public void Replace(FindOptions options)
        {
            NoteEditor? editor = Editor;
            if (editor == null || options.Find.Length == 0) return;
            if (editor.ReadOnly)
            {
                Remember(options);
                ShowMessage(ReadOnlyHint(active!));
                return;
            }
            string selected = editor.GetTextRange(editor.SelectionStart, editor.SelectionStart + editor.SelectionLength);
            if (string.Equals(selected, options.Find, options.Comparison))
                editor.ReplaceSelection(options.Replace);
            FindNext(options);
        }

        public void ReplaceAll(FindOptions options)
        {
            NoteEditor? editor = Editor;
            if (editor == null || options.Find.Length == 0) return;
            Remember(options);
            if (editor.ReadOnly)
            {
                ShowMessage(ReadOnlyHint(active!));
                return;
            }
            string result = TextSearch.ReplaceAll(editor.GetText(), options, out int count);
            if (count == 0)
            {
                ShowNotFound(options);
                return;
            }
            int caret = editor.SelectionStart;
            editor.ReplaceAllUndoable(result);
            editor.SelectAndReveal(Math.Min(caret, editor.TextLength), 0);
            ShowMessage("已替换 " + count + " 处");
        }

        #endregion

        #region 格式与查看

        private void SetWordWrap(bool wrap)
        {
            settings.WordWrap = wrap;
            wordWrapItem.Checked = wrap;
            foreach (NoteDocument doc in docs)
            {
                if (doc.Editor != null) doc.Editor.WrapLines = wrap;
            }
            SaveSettings();
        }

        private void ChooseFont()
        {
            using (var dialog = new FontDialog
            {
                Font = look.Font,
                ShowEffects = false,
                FontMustExist = true,
                AllowVerticalFonts = false,
                AllowScriptChange = true,
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                Font chosen = dialog.Font;
                // 没有改动时不记录，否则类纸风格自带的字体会变成所有风格的字体
                if (chosen.Name == look.Font.Name && chosen.SizeInPoints == look.Font.SizeInPoints && chosen.Style == look.Font.Style) return;
                settings.FontName = chosen.Name;
                settings.FontSize = chosen.SizeInPoints;
                settings.FontStyle = (int)chosen.Style;
                settings.FontChosen = true;
                ReplaceLook();
                SaveSettings();
            }
        }

        private void ChangeStyle(UiStyle choice)
        {
            if (choice == style) return;
            style = choice;
            settings.Style = choice.Id;
            ApplyStyleColors();
            ReplaceLook();
            SaveSettings();
        }

        /// <summary>重建编辑器外观并用于当前标签页，其余标签页在切换过去时更新。</summary>
        private void ReplaceLook()
        {
            look = CreateLook();
            if (Editor != null) ApplyViewSettings(Editor);
            UpdateStatus();
        }

        /// <summary>用户选过字体时各风格都用所选字体，否则用风格自带的字体。</summary>
        private EditorLook CreateLook()
        {
            Font font = CreateEditorFont(settings);
            Font bulkFont = font;
            if (!settings.FontChosen && style.FontName != null) font = style.CreateFont();
            return new EditorLook(style, font, bulkFont);
        }

        private void ApplyStyleColors()
        {
            var renderer = new StyleRenderer(style);
            menu.Renderer = status.Renderer = renderer;
            menu.BackColor = style.Menu;
            status.BackColor = searchSplitter.BackColor = jsonSplitter.BackColor = BackColor = style.Chrome;
            foreach (ContextMenuStrip popup in new[] { editorMenu, tabMenu })
            {
                if (style == UiStyle.Native) popup.RenderMode = ToolStripRenderMode.ManagerRenderMode;
                else popup.Renderer = renderer;
            }
            editorHost.BackColor = style.Paper;
            editorHost.Padding = new Padding(0, Dpi.Scale(style.TopMargin), 0, 0);
            tabStrip.Style = style;
            updateLabel.LinkColor = updateLabel.ActiveLinkColor = updateLabel.VisitedLinkColor = style.Link;
            searchResults.ApplyStyle(style);
            jsonPanel.ApplyStyle(style);
            for (int i = 0; i < UiStyle.All.Count; i++)
                ((ToolStripMenuItem)styleMenu.DropDownItems[i]).Checked = UiStyle.All[i] == style;
            if (IsHandleCreated) ApplyCaptionColor();
        }

        private void ChangeZoom(int delta) => SetZoom(settings.ZoomPercent + delta);

        private void SetZoom(int percent)
        {
            settings.ZoomPercent = Math.Max(NoteEditor.MinZoom, Math.Min(NoteEditor.MaxZoom, percent));
            if (Editor != null) Editor.ZoomPercent = settings.ZoomPercent;
            UpdateStatus();
        }

        private void SetStatusBarVisible(bool show)
        {
            settings.ShowStatusBar = show;
            statusBarItem.Checked = show;
            status.Visible = show;
            if (show) UpdateStatus();
            SaveSettings();
        }

        private void UpdateStatus()
        {
            NoteDocument? doc = active;
            if (doc?.Editor == null || !settings.ShowStatusBar) return;
            NoteEditor editor = doc.Editor;
            editor.GetCaretLineColumn(out int line, out int column);
            positionLabel.Text = "第 " + line + " 行，第 " + column + " 列";
            string total = editor.TextLength.ToString("N0", CultureInfo.CurrentCulture) + " 个字符";
            int selected = editor.SelectionLength;
            charsLabel.Text = selected == 0 ? total : "已选 " + selected.ToString("N0", CultureInfo.CurrentCulture) + " / " + total;
            int charsWidth = Math.Max(Dpi.Scale(CharsWidth), charsLabel.GetPreferredSize(Size.Empty).Width);
            if (charsWidth != charsLabel.Width)
            {
                charsLabel.Width = charsWidth;
                FitStatusCells();
            }
            zoomLabel.Text = settings.ZoomPercent + "%";
            lineEndingButton.Text = TextFile.DisplayName(doc.LineEnding);
            encodingButton.Text = doc.Lossy ? doc.Encoding.Name + "（只读）" : doc.Encoding.Name;
            if (doc.IsDraft && doc.RefreshTitle()) UpdateTab(doc);
        }

        /// <summary>改变保存时使用的编码，内容不变。文本中有该编码无法表示的字符时拒绝。</summary>
        private void SaveWithEncoding(TextEncoding encoding)
        {
            NoteDocument? doc = active;
            if (doc?.Editor == null || doc.Lossy) return;
            try
            {
                TextFile.Encode(doc.Editor.GetText(), encoding, doc.LineEnding);
            }
            catch (UnrepresentableTextException)
            {
                MessageBox.Show(this, "当前内容中有 " + encoding.Name + " 无法表示的字符，不能用这种编码保存。", AppName,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            catch (FileTooLargeException ex)
            {
                MessageBox.Show(this, ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            doc.EncodingForced = true;
            if (doc.Encoding != encoding)
            {
                doc.Encoding = encoding;
                doc.Dirty = true;
                RestartTimer(autosaveTimer);
                UpdateStatus();
            }
            SaveSession();
        }

        /// <summary>按指定编码重新读取磁盘上的文件。未写回的修改先写回。</summary>
        private void ReopenWithEncoding(TextEncoding encoding)
        {
            NoteDocument? doc = active;
            if (doc?.Editor == null || !File.Exists(doc.Path)) return;
            if (doc.Dirty && WriteDocument(doc) == null)
            {
                MessageBox.Show(this, "无法保存“" + doc.Path + "”：" + doc.SaveError, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            FileStamp? stamp = FileStamp.Of(doc.Path);
            DecodedText content;
            try
            {
                content = TextFile.Load(doc.Path, encoding);
            }
            catch (Exception ex) when (IsFileError(ex))
            {
                MessageBox.Show(this, "无法打开“" + doc.Path + "”：" + ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            doc.Encoding = encoding;
            doc.EncodingForced = true;
            ShowDecoded(doc, content, stamp);
            if (content.Encoding != encoding)
                ShowMessage("文件开头的标记表明它是 " + content.Encoding.Name + "，已按 " + content.Encoding.Name + " 打开");
            else if (doc.LossReason == LossReason.Undecodable)
                ShowMessage("按 " + encoding.Name + " 无法完整识别这个文件，已只读打开");
            else if (doc.LossReason == LossReason.UnsupportedChars)
                ShowMessage("文件中有本程序无法原样保留的特殊字符，已只读打开");
            SaveSession();
        }

        private void ChangeLineEnding(LineEnding lineEnding)
        {
            if (active == null || active.Lossy || active.LineEnding == lineEnding) return;
            active.LineEnding = lineEnding;
            active.Dirty = true;
            RestartTimer(autosaveTimer);
            UpdateStatus();
        }

        #endregion

        #region 文件

        private void Print()
        {
            if (active?.Editor == null) return;
            printer.Print(this, active.Editor.GetText(), look.Font, active.Title);
        }

        private void OpenContainingFolder(NoteDocument? doc)
        {
            if (doc == null) return;
            if (File.Exists(doc.Path))
                StartProcess(new ProcessStartInfo("explorer.exe", "/select,\"" + doc.Path + "\""));
            else
                StartProcess(new ProcessStartInfo("explorer.exe", "\"" + Path.GetDirectoryName(doc.Path) + "\""));
        }

        private void ShowSettings()
        {
            using (var dialog = new SettingsDialog(settings, paths.BackupRoot))
            {
                if (dialog.ShowDialog(this) == DialogResult.OK) SaveSettings();
            }
        }

        #endregion

        #region 更新

        /// <summary>检查更新。手动检查时直接询问是否安装；启动时的自动检查只在状态栏给出提示。</summary>
        private async void CheckForUpdates(bool manual)
        {
            string source = settings.EffectiveUpdateSource;
            UpdateInfo? info;
            try
            {
                info = await Task.Run(() => UpdateService.Check(source));
            }
            catch (UpdateException ex)
            {
                if (manual) MessageBox.Show(this, "检查更新失败：" + ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            settings.LastUpdateCheck = DateTime.Now;
            SaveSettings();

            if (info == null)
            {
                if (manual) MessageBox.Show(this, "当前已是最新版本（" + UpdateService.CurrentVersion + "）。", AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            pendingUpdate = info;
            updateLabel.Text = "新版本 " + info.Version + " 可用";
            updateLabel.Visible = true;
            FitStatusCells();
            if (manual) InstallUpdate(info);
        }

        /// <summary>下载并校验安装包，保存全部内容后启动安装程序并退出；安装完成后程序自动重新打开。</summary>
        private async void InstallUpdate(UpdateInfo info)
        {
            if (installingUpdate) return;
            var answer = MessageBox.Show(this, "发现新版本 " + info.Version + "（当前 " + UpdateService.CurrentVersion + "）。\r\n\r\n现在更新吗？更新完成后会自动重新打开。",
                AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes || installingUpdate) return;

            installingUpdate = true;
            try
            {
                ShowMessage("正在下载更新…");
                string setup;
                try
                {
                    setup = await Task.Run(() => UpdateService.Download(info, paths.UpdateDownloadDir));
                }
                catch (UpdateException ex)
                {
                    MessageBox.Show(this, "下载更新失败：" + ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                if (!Shutdown()) return;
                try
                {
                    Process.Start(new ProcessStartInfo(setup, "/SILENT /SUPPRESSMSGBOXES /NORESTART") { UseShellExecute = true });
                }
                catch (Win32Exception ex)
                {
                    // 安装程序没有启动，程序继续运行；内容已经写回，之后关闭窗口仍会正常保存
                    MessageBox.Show(this, "无法启动安装程序：" + ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                shutdownDone = true;
                Close();
            }
            finally
            {
                installingUpdate = false;
            }
        }

        #endregion
    }
}

using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using SuixinNotepad.Core;

namespace SuixinNotepad.UI
{
    /// <summary>JSON：右侧结构树的显示、更新和定位，格式化与压缩。</summary>
    internal sealed partial class MainForm
    {
        /// <summary>结构树和编辑区各自的最小宽度（逻辑像素）。</summary>
        private const int JsonMinWidth = 120;

        private const int JsonDefaultWidth = 300;

        /// <summary>结构树所属的标签页。没有显示结构树时为 null。</summary>
        private NoteDocument? jsonDocument;

        /// <summary>正文每次变化时加一。与 jsonShownRevision 相同时，结构树中的位置与正文一致。</summary>
        private int jsonRevision;
        private int jsonShownRevision;

        /// <summary>选中一项时结构树还没有跟上正文，更新后再定位。</summary>
        private bool jsonLocatePending;
        private int jsonErrorPosition;

        private static bool IsJson(string fileName) =>
            Path.GetExtension(fileName).Equals(".json", StringComparison.OrdinalIgnoreCase);

        /// <summary>.json 文件按设置显示结构树，其他文件在用户从菜单打开后显示。</summary>
        private bool ShowsJsonTree(NoteDocument doc) => IsJson(doc.FileName) ? settings.ShowJsonTree : doc.ShowJsonTree;

        /// <summary>窗口较窄时结构树最多占一半宽度。</summary>
        private int JsonPanelWidth =>
            Math.Min(settings.JsonTreeWidth > 0 ? settings.JsonTreeWidth : Dpi.Scale(JsonDefaultWidth), ClientSize.Width / 2);

        /// <summary>结构树显示时占用的总宽度。</summary>
        private int JsonPanelSpace => JsonPanelWidth + jsonSplitter.Width;

        private void ToggleJsonTree()
        {
            if (active == null) return;
            if (IsJson(active.FileName))
            {
                settings.ShowJsonTree = !settings.ShowJsonTree;
                SaveSettings();
            }
            else
            {
                active.ShowJsonTree = !active.ShowJsonTree;
            }
            bool focused = jsonPanel.ContainsFocus;
            UpdateJsonPanel();
            if (focused) Editor?.Focus();
        }

        /// <summary>按当前标签页显示或收起结构树。标签页没有变化时不做任何事。</summary>
        private void UpdateJsonPanel()
        {
            NoteDocument? doc = active != null && ShowsJsonTree(active) ? active : null;
            if (doc == jsonDocument) return;
            if (jsonDocument != null) jsonDocument.JsonTreeState = jsonPanel.State;
            jsonDocument = doc;
            jsonTimer.Stop();
            jsonRevision++;
            jsonLocatePending = false;
            jsonPanel.Reset(doc?.JsonTreeState);
            if (doc != null) jsonPanel.Width = JsonPanelWidth;
            jsonPanel.Visible = jsonSplitter.Visible = doc != null;
            if (doc != null) ParseJson();
        }

        private void OnJsonTextChanged()
        {
            jsonRevision++;
            RestartTimer(jsonTimer);
        }

        /// <summary>在后台检查正文，再更新结构树。检查期间正文又有变化时放弃这次结果。</summary>
        private async void ParseJson()
        {
            jsonTimer.Stop();
            NoteEditor? editor = jsonDocument?.Editor;
            if (editor == null) return;
            int revision = jsonRevision;
            string text = editor.GetText();
            JsonText? json = null;
            JsonSyntaxException? error = null;
            try
            {
                json = await Task.Run(() => JsonText.Parse(text));
            }
            catch (JsonSyntaxException ex)
            {
                error = ex;
            }
            if (IsDisposed || revision != jsonRevision) return;

            jsonShownRevision = revision;
            bool locate = jsonLocatePending;
            jsonLocatePending = false;
            if (error != null)
            {
                jsonErrorPosition = error.Position;
                jsonPanel.ShowError(DescribeJsonError(text, error));
                return;
            }
            jsonPanel.ShowStructure(json!);
            if (locate) LocateJsonNode();
        }

        private static string DescribeJsonError(string text, JsonSyntaxException error)
        {
            int line = 1;
            int lineStart = 0;
            for (int i = 0; i < error.Position; i++)
            {
                if (text[i] != '\n') continue;
                line++;
                lineStart = i + 1;
            }
            return "第 " + line + " 行，第 " + (error.Position - lineStart + 1) + " 列：" + error.Message;
        }

        /// <summary>在编辑器中选中结构树的选中项。</summary>
        private void LocateJsonNode()
        {
            if (jsonShownRevision != jsonRevision)
            {
                jsonLocatePending = true;
                if (jsonTimer.Enabled) ParseJson();
                return;
            }
            if (jsonPanel.SelectedRange is TextRange range) Editor?.SelectAndReveal(range.Start, range.Length);
        }

        private void LocateJsonError()
        {
            // 正文刚改过时错误位置已经不准，更新后的错误信息很快会显示出来
            if (jsonShownRevision != jsonRevision) return;
            Editor?.SelectAndReveal(jsonErrorPosition, 0);
            Editor?.Focus();
        }

        /// <summary>确认写成文件后不超过大小上限，超过时抛 FileTooLargeException。</summary>
        private static void VerifyFits(string text, NoteDocument doc)
        {
            try
            {
                TextFile.Encode(text, doc.Encoding, doc.LineEnding);
            }
            catch (UnrepresentableTextException)
            {
                // 保存时也会这样改用 UTF-8
                TextFile.Encode(text, TextEncoding.Utf8, doc.LineEnding);
            }
        }

        /// <summary>格式化或压缩当前标签页的 JSON，可撤消。光标留在原来的内容上。</summary>
        private void RewriteJson(bool indented)
        {
            NoteDocument? doc = active;
            if (doc?.Editor == null) return;
            NoteEditor editor = doc.Editor;
            if (editor.ReadOnly)
            {
                ShowMessage(ReadOnlyHint(doc));
                return;
            }

            Cursor.Current = Cursors.WaitCursor;
            string action = indented ? "格式化" : "压缩";
            string text = editor.GetText();
            int caret = editor.SelectionStart;
            string result;
            try
            {
                result = JsonText.Parse(text).Rewrite(indented, ref caret);
                if (indented) VerifyFits(result, doc);
            }
            catch (JsonSyntaxException ex)
            {
                editor.SelectAndReveal(ex.Position, 0);
                MessageBox.Show(this, "无法" + action + "，内容不是正确的 JSON。\r\n\r\n" + DescribeJsonError(text, ex), AppName,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            catch (FileTooLargeException ex)
            {
                MessageBox.Show(this, "无法" + action + "：" + ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (result == text)
            {
                ShowMessage("内容已是" + action + "后的样子");
                return;
            }
            editor.ReplaceAllUndoable(result);
            editor.SelectAndReveal(caret, 0);
            ShowMessage("已" + action);
        }
    }
}

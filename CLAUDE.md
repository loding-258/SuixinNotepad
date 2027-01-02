# 随心记事本 项目说明

Windows 记事本的改进版，需求原文见 `readme.txt`，面向用户的说明见 `README.md`。每次修改代码后同步更新这两份文档中受影响的部分。

## 技术选型

- C# WinForms，目标框架 .NET Framework 4.8（Windows 10/11 自带，exe 约 270 KB）。用 SDK 风格项目编译，需要 .NET SDK 8+。
- `Directory.Build.props` 是版本号的唯一来源，并统一开启 `Nullable`、`TreatWarningsAsErrors`、`LangVersion latest`。
- 只依赖框架自带程序集；JSON 用 `DataContractJsonSerializer`（`Core/JsonFile.cs`）。不要引入第三方运行时依赖。
- 安装包用 Inno Setup 6.7.1（`installer/SuixinNotepad.iss`），由 `build.ps1` 从 nuget.org 下载到 `tools/` 并校验 SHA-256。

## 构建与测试

```powershell
.\build.ps1 [-Proxy http://127.0.0.1:7890] [-SkipTests]   # 测试 → 编译到 build\app → 安装包和 latest.json 到 dist\
dotnet test tests\SuixinNotepad.Tests                      # 只跑测试
```

本机访问 GitHub 需要代理 `http://127.0.0.1:7890`，nuget.org 不需要。编译前要先关闭正在运行的 SuixinNotepad.exe，否则 exe 被占用。

## 代码结构

- `Core/`：与界面无关、可单元测试的逻辑。
  - `TextEncoding`：支持的编码表（`All`、菜单分组 `Groups`），按引用比较，会话里存 `Name`。`SystemLegacy` 是系统默认的旧编码，简体中文系统用 GB18030 代替 GBK。`Utf16LENoBom`/`Utf16BENoBom` 只用于自动识别出的无 BOM UTF-16 文件，在 `All` 中但不在菜单中，保存时不加 BOM。
  - `EncodingDetector`：BOM → 含 NUL 时判断无 BOM 的 UTF-16，否则抛 `NotTextFileException` → 严格 UTF-8 → 旧编码。无 BOM 的 UTF-16 返回 NoBom 编码。旧编码中能严格解码的候选按“非 ASCII 字符里该语言常用字的比例”打分，系统默认编码领先 0.2 以内时仍用默认编码。韩文按中文解码时汉字全部落在 GBK/Big5 的 B0–C8 区段，以此压低中文分数。打分对每段连续的非 ASCII 字符只计算一次长度，耗时与文件长度成正比，测试里有长单行的耗时上限。调整打分后用 `EncodingDetectorTests` 的样本验证。
  - `EncodingDetector.DetectWithoutBom` 将选中编码的严格解码结果交回 `TextFile.Decode`。旧编码按候选顺序保留当前最佳正文，后续候选无法胜出时停止。严格识别的无 BOM UTF-8、UTF-16 直接判定无损，旧编码、带 BOM 或手动指定编码的文件仍重新编码并核对原字节。
  - `TextFile` 负责解码、编码和识别换行符。`ReadBytes` 允许其他程序同时写入。读取和编码后的文件均受 `MaxFileSize`（64 MB）限制，超限抛 `FileTooLargeException`。`DecodedText.Lossless` 表示按该编码重新编码能得到与文件相同的字节。`MixedLineEndings` 表示原文混用了换行符，编辑后写回时才统一。目标编码无法表示正文字符时抛 `UnrepresentableTextException`。UTF-32 的 BOM 优先于 UTF-16 的 BOM，文件末尾截断时保留只读标记。
  - `TextFile.WriteAtomic` 在同目录写入临时文件（`~sx` 加 8 位十六进制），再替换解析后的目标文件。`CreateNew` 使用同目录临时文件，以拒绝覆盖的方式创建目标。`ReplaceExisting` 在临时文件写完后、替换之前检查文件身份、大小和修改时间。文件有多个硬链接、目录不允许新建文件或文件系统不支持替换（错误码 1、50）时，已有文件在拒绝其他写入和删除的句柄上核对状态并原地写回。
  - `FilePath`：`Normalize`（完整路径并展开 8.3 短文件名）、`SameFile`（按卷序列号和文件编号判断同一文件）、`ResolveLinks`。查找已打开的文档一律用 `SameFile`，不要比较路径字符串。
  - `BackupStore` 为每个文件建一个存档目录，目录名为“文件名_完整路径 SHA256 前 16 位”，`source.txt` 记录原路径。存档按时间和同一毫秒内的数字编号排序，完整写入后才出现在列表中。`Create` 遇到与最新存档相同的内容返回 false。`Cleanup` 按一年、50 份清理，保留 `keep` 指定的存档。`MoveHistory` 用于另存为和重命名，按原顺序迁移，并保留目录内其他文件。
  - `NoteNaming`：`NoteKind` 表示标签页文件的来历：`Draft`（默认文件夹中的“无标题-时间”临时文件，标签显示首行）、`Named`（默认文件夹中已命名的笔记：自动命名、在默认文件夹中重命名、退出时的恢复文件）、`File`（用户打开或指定位置的文件）。`Draft` 和 `Named` 合称程序管理的笔记（`NoteDocument.Managed`）。`CompletedFirstLine` 判断第一个非空行是否已写完，`ToFileStem` 把它变成可用的文件名（非法字符换下划线、截到 50 字且不拆代理对、避开 CON 等设备名）。
  - `TabHistory` 将最近查看的 500 个文件和用户指定的编码存于 `history.json`。路径经 `FilePath.Normalize`，按不区分大小写的字符串比较。查看时间按秒保存，重新载入时保持同秒条目的已有顺序。查看时间未变时直接更新条目信息。`Move` 用于让记录跟随文件改名。
  - `JsonText`：JSON 的严格检查（RFC 8259）、结构读取和重新排版。`Parse` 出错时抛带位置的 `JsonSyntaxException`，消息可直接展示。它只保存正文，不为每个值建立对象，`Read` 按范围逐项读出下一级，避免大文件占用大量内存。所有扫描都不用递归。`Rewrite` 只改变空白，并换算光标位置；结果超过 `MaxFileSize` 时抛 `FileTooLargeException`。设置、会话等程序自己的文件仍用 `JsonFile` 读写。
  - `AppSettings` / `SessionState`：设置和会话，存于 `%LOCALAPPDATA%\SuixinNotepad`（经 `Environment.GetFolderPath` 取得，设置 `LOCALAPPDATA` 环境变量不能改变它，手工测试会用到真实数据）。新增字段的默认值写在 `[OnDeserializing]` 方法里，旧文件缺字段时才能拿到正确默认值；会话中的 `Kind` 取代旧版本的 `Untitled`：旧文件只有 `Untitled` 时由它推出 `Kind`，新文件不再写出 `Untitled`。`[OnDeserialized]` 校验字段，null、空字体名、无效字号等抛 `SerializationException`，由 `JsonFile.LoadOrDefault` 按损坏处理（改名留档、用默认内容）。读文件本身出错（被占用、无权限）时 `Program` 提示后退出，不用默认内容覆盖。
  - `UpdateService` 从 HTTPS 或完整文件路径读取 `latest.json`，验证三段版本号、安装包位置和 SHA-256。每次重定向须使用 HTTPS，最多 10 次。清单和安装包读取上限分别为 128 KB 和 64 MB。文件夹清单中的安装包须在同一文件夹。安装包校验通过后才写入，写入成功后按版本文件名清理本程序的旧安装包。`UpdateException` 的消息可直接展示，自动检查失败时安静退出。
  - `AppSettings.DefaultUpdateSource` 指向 GitHub 最新发布的下载目录（`releases/latest/download/`），发布时同时上传安装包和 `latest.json`。`UpdateSource` 供自行架设更新地址时使用，留空时采用 `EffectiveUpdateSource` 的默认地址。早期设置中的 GitHub 地址（含 `FormerUpdateSource`）读入时清空。界面通过 `AutoCheckUpdates` 控制自动检查。
  - `DefaultApp`：.txt 默认打开程序。Windows 不允许程序直接改默认程序，只能用 `SHOpenWithDialog` 弹出系统对话框由用户确认；对话框关闭时总返回成功，结果用 `AssocQueryString` 重新查询。安装包用 `--choose-default-txt` 参数调用它。
  - `SingleInstance` 用互斥体和命名管道将文件路径转交给已运行的窗口。监听线程上的回调不能抛异常。`Program` 取得单实例后立即开始监听。`FileRelay` 在窗口恢复会话后按接收顺序交付路径，关闭窗口后丢弃后续回调。主窗口在另存为等对话框期间暂存请求，恢复可操作后依次打开。退出时取消未完成的管道操作，等监听退出再释放互斥体。
- `UI/`：
  - `NoteEditor`：继承 RichTextBox，窗口类换成 RICHEDIT50W 纯文本模式。对外文本统一用 `\n` 换行，下标与控件一致；读写文本一律用 `GetText`/`SetText`/`ReplaceSelection`，不要用 `Text` 属性。富文本格式快捷键在 `ProcessCmdKey` 中屏蔽。
  - `UiStyle` 定义界面风格（`Native` 原生、`PlainPaper` 素纸、`Letter` 信笺、`Bamboo` 竹纸、`Lamp` 灯下）的颜色、字体、行距、页边距和横格线，新增风格只需在这里加一项并放进 `All`。`AppSettings.Style` 存标识，未知标识按原生处理。`MainForm.ApplyStyleColors` 给窗口各部分上色，标题栏颜色用 `DwmSetWindowAttribute`（Windows 10 无效）。`AppSettings.FontChosen` 为真时各风格都用用户所选字体。对话框和编辑区选区保持系统颜色。`Dark` 为真的风格还要换深色滚动条（`ApplyScrollBars`）和标题栏按钮，并由 `StyleRenderer` 自绘勾选标记、停用文字和状态栏分隔线。`CreateFont` 在系统没有风格自带字体时改用 `FallbackFontName`。
  - `NoteEditor.ApplyLook` 应用 `EditorLook`。RichEdit 的纯文本模式不能设置行距，所以有行距的风格用富文本模式（`richText`），这时复制和剪切改走 `CopyPlainText`，`{\` 开头的正文经 TOM 写入，避免被当作 RTF 解析。换风格时清空后重新写入正文，撤消记录随之清空，选区、缩放和修改标记保留。其余标签页在切换过去时由 `ApplyViewSettings` 更新。
  - 富文本模式下 `IMF_AUTOFONT` 开启时，不含中文的字体载入耗时随长度的平方增长。`SetText` 要先 `ApplyTextFormat` 再 `ConfigureFonts`，因为换字体会触发 `OnTextChanged` 恢复自动绑定。西文也要用 `AssociateFont` 关联，否则键入的字母变成 Calibri。达到 `SlowFontLength`（262,144）的文档改用 `BulkFont`。
  - 信笺的横格线由 `DrawRules` 在 `WM_PAINT` 之后按首个可见行推算位置画出，依赖各行高度相同。组字过程中不要调用 `GetPositionFromCharIndex`，它会结束组字，位置用 TOM 取得。
  - `NoteEditor.ConfigureFonts` 在普通笔记中启用双字体关联。所选字体缺少中文字形时关联微软雅黑。一次载入或替换达到 `BulkTextLength`（65,536 个 UTF-16 代码单元）时，先关闭 `IMF_AUTOFONT`，由系统在绘制时补齐缺字，避免中英文频繁交替时逐段绑定字体导致长时间卡顿。编辑、撤销和重做后，`OnTextChanged` 按正文实际长度同步后续输入的字体设置，低于阈值时恢复自动绑定。
  - `NoteEditor` 取文本：全文用 `EM_GETTEXTEX` 的 `GT_RAWTEXT`，范围和光标行列用 TOM（`EM_GETOLEINTERFACE` 取得 ITextDocument，经 `dynamic` 调用）。`GT_DEFAULT` 和 `EM_GETTEXTRANGE` 会把 U+FFFD 换成空格，不能用。光标在选区的活动端，行号是逻辑行，不受自动换行影响。
  - `NoteEditor` 重新排版时（编辑区尺寸、字体、换行或缩放变化），用 `EM_GETSCROLLPOS` 取得实际纵向滚动位置。RichEdit 可能保留旧的视口首行，导致文末贴在顶部并留下大块空白。实际位置超过更新后的底部范围时滚回文末，保留原选区和正文。
  - `NoteEditor` 定位：跳转到某处一律用 `SelectAndReveal`。所在行在原视口中已完整露出时保持视图，否则放在窗口上方三分之一处。是否可见按设置选区之前的视口判断，因为 RichEdit 设置选区时会自行滚动。`RichTextBox.ScrollToCaret` 总把光标行顶到窗口最上方，不要使用。
- `NoteEditor` 与输入法：RichEdit 收到 `EM_STREAMOUT` 时会强制结束组字，把未选字的拼音写进正文。RichTextBox 的 `SelectionLength`、`SelectedText`、`Text`、`Rtf` 都走 `EM_STREAMOUT`，所以 `SelectionLength` 已改写为 `EM_EXGETSEL`；`SelectedText`、`Text`、`Rtf` 不要使用。定时器（自动保存、状态栏）在组字过程中也会触发，新增的定时操作要用真实输入法确认不会打断组字。微软拼音每次按键都会发送 `WM_IME_REQUEST`（`IMR_QUERYCHARPOSITION`）查询组字中某个字符的屏幕位置，由 `AnswerImeCharPosition` 用 TOM 计算并回答，不要转给 RichEdit。所查字符没有完整露出，或拼音折到下一行、新字母还没写入正文时，RichEdit 会先滚动，把光标所在行顶到窗口第一行。回答前用 `ScrollCaretLineIntoView` 按最小距离露出光标所在行。用真实输入法检查时，要覆盖段落中间行尾处拼音折行的情况。
  - `CanHold` 将 U+0000、U+0007、U+2028、U+2029、U+FDD0–U+FDEF、U+FFF9–U+FFFC、U+FFFE、U+FFFF 标记为无法原样写入编辑器。显示时将 U+0000 换为 U+FFFD，保留后续正文。垂直制表符和 U+FFFD 能原样保存。粘贴统一走 `PastePlainText`（Ctrl+V、Shift+Insert、`WM_PASTE`、菜单），把 U+2028/U+2029 换成换行。Shift+Enter 插入普通换行。
  - `MainForm.cs`（窗口、菜单、状态栏、快捷键）、`MainForm.Documents.cs`（标签页、载入、自动保存、手动保存与存档、另存为、关闭、会话）、`MainForm.Commands.cs`（编辑、查找、格式、查看、更新命令）、`MainForm.Json.cs`（JSON 结构的显示、更新和定位，格式化与压缩）。
  - `JsonPanel` 是主窗口右侧的 JSON 结构树，节点在展开时才建立，一级超过 1000 项时按序号分段。`JsonTreeState` 用键名和序号记录展开情况、选中项和滚动位置，正文更新、出错后改正、切换标签页时据此恢复。单击由 `NodeMouseClick` 处理，方向键由 `AfterSelect` 处理，程序设置选中项时不触发定位。
  - `.json` 文件按 `AppSettings.ShowJsonTree` 显示结构树，其他文件按 `NoteDocument.ShowJsonTree`（只在本次运行中有效）。`jsonDocument` 是结构树所属的标签页，判断结构树是否显示用它，不要用 `Visible`。正文每次变化时 `jsonRevision` 加一，停顿 500 毫秒后在后台检查；与 `jsonShownRevision` 不同时结构树中的位置已经过时，定位要等更新完成。结构树的宽度影响编辑区，`EnsureLoaded` 按激活后的宽度创建编辑器，`ActivateDocument` 在显示编辑器之前调用 `UpdateJsonPanel`。
  - `SearchResultsPanel` 是主窗口底部的“查找全部”结果列表，用虚拟模式的 `ListView` 自绘。结果由 `TextSearch.FindAll` 得出，与 `ReplaceAll` 替换的位置相同，行内摘录由 `TextSearch.Snippet` 截取。`MainForm` 用 `searchOptions` 记住列表的查找条件，切换标签页时立即重新查找，正文变化后由 `searchTimer` 延迟 300 毫秒更新；此时选中列表项会先更新再定位。
  - 状态栏的字符数和选中字数都取控件下标长度（UTF-16，换行算一个字符），两者口径一致。选中字数只能用 `SelectionLength` 取得。
  - 状态栏各项宽度由 `FitStatusCells` 分配，提示格占剩余空间，窗口窄时收起次要项目。改变状态栏项目的宽度或可见性后要调用它。不要用 `Spring`，放不下的项目被移出后不会恢复。
  - `NoteEditor` 在 `WM_SIZE` 后整块重画，否则变窄时右侧留白会残留旧文字。
  - `TabStrip` 自绘标签栏，颜色取自 `UiStyle`，标签绘制和鼠标命中采用同一可视区域。`MainForm` 在激活成功后设置 `SelectedIndex`。关闭需要鼠标在同一标签上按下和松开，拖动标签时按相邻标签的中心位置换位。失去鼠标捕获或增删标签时清除按键状态。界面尺寸统一用 `Dpi.Scale` 换算。
  - `TextPrinter` 用打印页面的绘图对象测量空格和正文。正文区域容纳不了任何文字时提示调整页边距或字号。
  - 对话框继承 `DialogBase`。可调整大小的列表对话框（`HistoryDialog` 存档历史、`TabHistoryDialog` 标签页历史）直接继承 `Form`。
  - `FindReplaceDialog` 首次打开时按实际尺寸在主窗口上居中，并限制在所在屏幕的工作区内。同一次运行中再次打开保留对话框位置，焦点在查找窗口时 F3 和 Shift+F3 使用当前输入的查找词。

## 关键行为约定

- 关闭程序（包括更新前退出）走 `MainForm.Shutdown()`，写回修改并保存会话。写不回原位置的内容另存到默认文件夹里的“恢复-…”文件，用户取消退出时也会告知已另存的路径。更新时安装程序启动成功后才设置 `shutdownDone`。安装脚本的 `PrepareToInstall` 在静默安装时等待旧程序释放互斥体及 exe，等待超过 30 秒则中止。手动安装时由 Restart Manager 关闭正在运行的程序。安装脚本和 `SingleInstance.MutexName` 使用相同的互斥体名。
- 只有“清空标签页”会关闭全部标签页。`RetireDocument` 仅删除确认仍为空白的程序管理笔记，并移出标签页历史。磁盘已变化、只读或放弃未保存修改时保留原文件。会话恢复时打不开的文件照样保留标签。
- 自动命名：草稿每次编辑后检查 `CompletedFirstLine`，第一个非空行写完时把文件移到 `UniqueNotePath(首行)` 并改为 `Named`，立即写出，之后不再改名。文件被其他程序改过或移动失败时保持草稿，下次编辑再试。改路径后的存档历史、标签页历史迁移统一走 `AfterMove`。
- 标签页上限 `MaxTabs` = 30：新建、打开文件、从历史打开以及启动后调用 `TrimTabs`，按 `LastViewed` 从早到晚关闭，当前标签和刚打开的标签除外，写不回文件的跳过。`LastViewed` 在切入、切出、关闭、退出和打开标签页历史时更新（`MarkViewed`），并记入会话；旧会话没有它时用文件修改时间代替。空白草稿不记入历史。
- 从标签页历史打开时按记录的 `Kind` 重建标签页，默认文件夹中的笔记仍是程序管理的。从历史或文件打开时使用历史条目中的显式编码，文件上的 BOM 优先。
- `ActivateDocument` 读取失败时当前标签不变：刚打开的文件（`closeOnFailure`）直接关闭标签，其余情况询问是否关闭。首次载入标签时，用容器的实际大小创建编辑器，载入正文前设置换行和缩放，显示后恢复选区并滚到光标。窗口显示后才恢复会话和打开命令行文件。`RestoreSession` 只建立标签，`OpenFiles` 之后仍没有活动标签才调用 `ActivateNearest`，从指定位置起找第一个能打开的标签，都打不开时新建空白页。批量关闭（清空、关闭其他）先切到保留的标签或不激活，避免逐个读入将被关闭的文件。
- `WriteDocument` 写回前比较磁盘上的 `FileStamp` 与 `DiskStamp`。磁盘文件有变化且编辑器中有修改时，询问覆盖或重新载入。编辑器没有修改时直接重新载入。窗口激活时也走 `KeepLocalAfterExternalChange`，询问期间暂停自动保存。读文件前取状态，准备写入时再核对状态。
- 自动保存失败时每 10 秒重试（`retryTimer`）。
- 重命名：还没有文件的笔记在新位置建立文件；文件移动成功后，即使迁移存档历史失败也要改用新路径。重命名不改变位置，草稿重命名后是 `Named`，`File` 仍是 `File`。
- 另存为先完整写入新位置。原文件可编辑且磁盘状态未变化时，程序管理的笔记删除原文件并迁移存档和历史。其他情况保留原文件及存档，新文件另记一条历史。
- 手动保存写回修改，按设置存档和清理。未编辑的文件直接按原始字节存档。自动保存只写回修改。
- 恢复存档前先手动保存当前内容。启用的备份或清理失败时取消恢复。将存档原始字节安全写回后才替换编辑器内容。普通文档的恢复可撤消，恢复过程保持草稿原有文件名。
- 读写文件出错时，标签显示红色并保留内容，不静默丢弃。
- 不能原样写回的文档（`NoteDocument.LossReason`：`Undecodable` 解码有损，`UnsupportedChars` 含编辑器会改写的字符）编辑器只读，`WriteDocument` 遇到它直接抛异常；只能按编码重新打开（仅对 `Undecodable` 有用）或另存为。全部保存跳过它们。这类文档恢复存档不进入撤消记录，否则撤消会把有损文本放回可编辑的编辑器。用户选定的编码记在 `EncodingForced`，载入、重新载入、存档预览和恢复都按它解码。
- 安装包总是注册打开方式、ProgId 和“默认应用”功能（`Software\SuixinNotepad\Capabilities`），默认打开程序只经用户在系统对话框中确认后改变。

## 规范

- 注释、界面文字、提交说明都用中文。界面只放用户操作需要的文字，不加解释性小字。
- `build.ps1` 和 `.iss` 含中文，必须保存为带 BOM 的 UTF-8（Windows PowerShell 5.1 和 ISCC 需要）。
- 修改代码后提交到本地 git，中文提交说明，不 push。提交说明不加 `Co-Authored-By` 等署名行，GitHub 贡献者中只保留项目作者。
- 项目以 MIT 许可证开源，远程仓库为 https://github.com/loding-258/SuixinNotepad（`origin` 仍记着改名前的地址，经 GitHub 跳转），只在用户要求时推送。
- 按用户要求发布二进制更新时，把安装包和 `latest.json` 上传为正式发布的附件，并验证公开更新地址返回的两个文件。构建提交仅在本地时，发布说明记录完整构建提交号和 GitHub 自动源码归档对应的远端提交。
- 验证程序内升级时，可用上一正式版的 `UpdateService.Check` 和 `Download` 分别检查本地 `dist` 和默认公开更新地址。下载目录使用独立的临时目录，核对安装包文件名及 SHA-256。新版检查同一清单应返回无更新。

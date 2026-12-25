# 开发说明

这份文档写编译、代码结构和几个踩过的坑。想直接用程序的话看 [README.md](README.md) 就够了。

## 环境

- .NET SDK 6 以上（够编译 `net48` 就行），或者 .NET Framework 4.8 Developer Pack + MSBuild
- Python 3（只有构建和打包脚本用得到，程序本身不依赖）
- Windows

## 编译

一条命令跑完主程序、`payload.zip` 和安装器：

```bash
python tools/build.py            # 编译，产物复制到 artifacts/，不碰发布区
python tools/build.py --apply    # 编译并把源码同步到发布区（不含构建产物）
python tools/build.py --clean    # 先清 bin/obj 再编译
```

构建前会运行 `tools/no_system_popup.py`，扫描主程序和安装器源码中的系统消息框、提示音和网页原生弹窗等禁止项；有命中时停止编译。可单独运行 `python tools/no_system_popup.py`，或加 `--list` 查看规则。

安装器依赖主程序产物打成的 `payload.zip`；请使用上面的构建脚本，脚本会在编译主程序后生成 payload，再编译安装器。

构建产物统一复制到编辑区根的 **`artifacts/`**（每次构建整目录重建；`config.json` / `config.path` / `*.log` 这些运行文件先备份再放回，不会被删掉）：安装包是 `artifacts/ComicManager-<版本>-setup.exe`（文件名带版本号，构建时从 `version.props` 自动取），旁边是主程序运行文件。`src/*/bin/` 只是编译中间目录。发布区仓库不放任何构建产物，安装包直接从 `artifacts/` 传 GitHub Releases。`payload.zip` 在 `.gitignore` 里。

## 改动范围

- 菜单项在 `src/app/AppMenu.cs` 的数据表里加，命令实现在 `MainWindow.Run` 里加一个 `case`
- 「帮助 → 关于」的文案在 `src/app/ABOUT.md`，Markdown 格式，占位符 `{NAME}` `{VERSION}` `{AUTHOR}` `{TAGLINE}` 启动时替换
- 界面本体是 `src/app/Web/index.html`，一个文件装完 HTML、CSS 和 JS，经本地 HTTP 服务加载
- 四个页面都在同一个 `index.html` 里（`section.page#pg-home|pg-convert|pg-scrape|pg-reader`），靠 `go(page)` 切显示、不重新加载；加页面要同时改 `AppMenu.Build()` 的「页面」组与 `AppMenu` 里的 `page:*` 命令
- 加界面开关时三处一起改：`Web/index.html` 的控件 + `getCfg()` + `loadCfg()`，`Api.cs` 的 `DefaultConfig()` 加默认值，`Core.cs` 里用 `GetBool` / `GetStr` 读（`t2s_label` 就是一个例子：控制括号里的原卷标签要不要跟着繁转简）
- 版本号只改 `src/version.props`，主程序和安装器都导入它；安装器文件名（`ComicManager-<版本>-setup.exe`）跟着自动变
- 刮削侧加字段：`Metadata` 加属性 → 表单 `index.html` 加输入 → `Scrape.MetaFromJson` / `MetaToJson` 补映射 → `ComicInfo.Render` 加 `Tag(...)`。少一环就会出现「界面上填了但没写进 XML」（只存 `series.json` 的字段如收藏完整度是例外，见刮削链路）

**README.md 和 LICENSE 会被编进安装器**（`src/installer/Installer.csproj` 里的 `EmbeddedResource`），装完写到安装目录，完成页可以打开。所以改完 README 要重新编译安装器，否则新编出来的安装包带的还是旧文案。也因为这个，README 要能脱离 GitHub 单独读懂，别放相对路径的图片。

## 图标与配色

图标就是 `src/app/app.ico` 和 `src/installer/app.ico` 两份文件，直接改图、直接提交，没有生成脚本（原来的 `make_icon.py` 已删）。两份内容保持一致。

强调色没有写死。`Accent.cs` 在启动时读 `app.ico` 的像素，取主色再派生出浅底、深底、边框几个值，塞进 `Application.Resources`。网页那边是另一套：`Page.cs` 把 `index.html` 里三个占位色值替换成实际颜色再发出去。换图标之后两边一起变，但要注意网页里的色值是**故意留的占位符**，不是漏改的硬编码。

## 代码结构

```
src/app/           主程序
  MainWindow.xaml  菜单栏 / WebView2 / 状态栏
  Theme.xaml       菜单、按钮、中性色
  Accent.cs        从图标取主色，派生强调色
  AppMenu.cs       菜单数据表
  MenuBuilder.cs   数据表 → MenuItem
  WindowChrome.cs  原生标题栏的 DWM 配色（主窗口 / 关于框 / 错误框共用）
  MsgDialog.xaml   程序自己的错误框（唯一允许的弹窗），别再用系统 MessageBox
  Icons.cs         24×24 线性图标路径
  Core.cs          扫描、页序、命名、ComicInfo、打包、转换覆盖与互转扫描
  Repack.cs        CBZ 互转
  Chinese.cs       OpenCC 词表繁转简（Data/ 下三张表）
  Meta.cs          元数据模型（ComicInfo 超集）→ 渲染 XML / series.json；MetaWriter 写包、备份、封面；Net 网络层与链接拆分
  Sources.cs       七个来源（Bangumi / MangaUpdates / MangaDex / MangaBaka / AniList / MAL / KMOE）：仅 Bangumi 出搜索候选，其余按语言优先级补空；匹配打分、按 id 直取；搜索与抓取排除小说
  Scrape.cs        刮削编排：扫目录成系列、册号与排序、预览渲染、批量写入、读回留档
  Rename.cs        按模板重命名（预览与执行共用同一套渲染）
  Api.cs           本地 HTTP 接口与任务调度（转换、刮削与在线阅读；转换扫描/命名、阅读页与阅读元数据）
  Page.cs          下发 index.html，替换品牌色
  AboutDialog.xaml 关于窗
  AboutDoc.cs      Markdown → FlowDocument
  BrandIcon.cs     从 app.ico 挑最大帧当品牌图标（启动画面 / 窗口图标）
  Brand.cs         程序名 / 版本 / 作者的唯一出口
  Web/index.html   界面（四页：首页 / 格式转换 / 元数据刮削 / 漫画在线阅读）
  app.ico          程序图标（与 src/installer/app.ico 保持一致）
src/installer/     安装 / 卸载向导（WinForms）
  WizardShell.cs   向导外壳（页面切换、按钮布局）
  Controls.cs      自绘控件（标题、正文、进度条）
  InstallForm.cs   安装流程各页（含 1.x 旧版检测的「附加任务」块）
  UninstallForm.cs 卸载页
  Program.cs       payload 解包、快捷方式、注册表（卸载项固定写 64 位视图）、1.x 迁移
  MsgDialog.cs     自绘对话框（Info / Ask），安装器里唯一允许的弹窗
  Theme.cs         从图标派生整套配色
src/version.props  版本与作者信息
tools/
  build.py         构建入口
  no_system_popup.py  构建前检查系统弹框、提示音和网页原生弹窗
  sync_to_code.py  把当前目录同步到另一个发布目录（按哈希比较，目标被外部改过就跳过）
  ui_render/       界面离屏渲染器（含菜单结构自检）
  _shot_page.py    用无头 Chrome 渲染 Web/index.html（确认条 / 提示条）；下划线开头，只在本机用
```

> `tools/` 下划线开头的脚本（`_uicheck_*.py`、`_shot_page.py`、`_stub_102.cs`）是本机的回归 / 截图工具，
> 不同步到发布区；`_shots/` 是它们的输出目录。

主程序是 WPF 外壳加 WebView2 渲染界面，后端用 `TcpListener` 起一个只监听 `127.0.0.1` 的 HTTP 服务承接界面请求，相当于把一个本地网页包在原生窗口里。压缩用 `System.IO.Compression` 的 `ZipArchive`，繁简用 OpenCC 的纯文本词表做最长匹配，除此之外没有第三方依赖。

## 刮削链路

```
Scrape.Scan        目录 → 系列（父文件夹 = 系列）→ 每本的卷 / 话 / 标题 / Format
Sources.Search     仅 Bangumi：关键词 / 条目链接 → 候选（多轮变体取最高分，整串精确命中优先；同分保持来源顺序）
Sources.Fetch      候选 id 或已记下的外部 id → Metadata；补空前按「同一本认定分」校验，跨源并发拉取后按语言优先级合并
Sources.FetchVolumeIsbns  Bangumi 单行本逐卷（普通刮削 / 单本系列）→ 逐卷标题 / ISBN / 链接 / 日期 / 简介
Sources.RelatedVolumes    Bangumi 关联条目 BFS（前传 / 续集 / 系列 / 单行本）→ 多卷合一的逐卷条目
Scrape.Logs / LogReport   刮削日志带递增 seq；按类别分组着色，写入不删旧日志
index.html         用户改字段，「对比」看将要覆盖什么；写完重扫并从磁盘读回
MetaWriter.Write   按档位渲染 ComicInfo，只替换包内 XML；附带 .bak / 留档 / series.json / 封面；先写临时文件再替换
```

几点是设计上刻意这么做的：

- **`Metadata` 是中间模型，不直接拼 XML**：Kavita 按 `Volume` 排、Komga 按 `Number` 排，番外的表示法也不同（`Format=Special` vs `x.5`）。先落地一份数据，才能「同一份数据、三种档位输出」，也能在表单里自由改。
- **写入是「读原包 → 写同目录 .tmp → 替换」**：替换前按开关留 `.bak`，中途失败不会留下半截包。图片条目原样拷贝，只重写 `ComicInfo.xml` 一个条目。
- **留档原 XML**：覆盖前的完整 XML 以注释形式附在文件末尾，服务器解析时忽略注释；`Scrape.ReadOriginal` 能从系列里任意一本带留档的文件还原整组，供「元数据回退」。回退刻意只还原留档里的字段，不把当前 XML / `series.json` 的外部 id 补回去。
- **系列级产物失败不算整次失败**：`series.json` 与 `cover.jpg` 写不进去只记日志，`ComicInfo.xml` 写成功就算这一本成功。
- **只收 `.cbz`**：CBR 是 RAR，`ZipArchive` 写不回，界面上直接说明，避免用户误点。
- **册号**：正传按卷号编 `V01`，番外按出现顺序编 `SP01`；番外不拿卷号编号，否则和正传同号分不清。`SpecialAsNumber` 只在 Komga 档生效。
- **链接分两级**：`<Web>` 只放系列链接（由各库 id 拼成），单册自己的条目页进 `<VolumeUrl>`；`BuildWeb` 会丢弃没有 id 支撑的库链接，但丢弃前先用 `ScanExternalLinks` 从链接本身认回 id —— KMOE 短码（如 `6179bf`）以前解析不出来，链接就被当垃圾删了。KMOE 域名可配（`kzo` / `kxx`），同一条目两种写法要用 `SameDbLink` 比。
- **已刮削标记**：`ScrapedAt` 首次写入打戳、以后沿用，避免每次「应用」都因时间戳不同而重打包所有 cbz；判定是否刮过依次看这个戳、外部 id、`Source:` 留痕，不看有没有元数据（转换出来的包也有元数据）。
- **锁定与多卷合一都是元数据**：`Locked` / `MultiVolume` 同时写 ComicInfo 与 `series.json`，`ReadExternalIds` 采用「侧车存在就以它为准、键不在就是关」，否则关掉开关后旧 ComicInfo 的 `true` 会把它顶回来。旧的 `.locked` 标记只在扫描时迁移后删除。
- **日期只从可信来源取**：`SetDate` 解析 `YYYY-MM-DD` / `YYYY/MM/DD` / `YYYY年M月D日` 三段，年空时整组不写；KMOE 的「最後出版」一律不读，`Core.BuildComicInfo` 里也不再拿 EPUB 的 `dc:date`（压制站制作日期）当出版年。
- **写入后重扫**：`SC_WRITE` 记录本次受理的写入，轮询到完成后按路径清理草稿快照再 `doScan(true, true, dirs)` 只重扫受影响的系列目录；对比基线 `FILE_KEYS` 必须覆盖所有会写的字段（含 year / month / day），否则写完会凭空显示差异。
- **只写入系列元数据**：job 带 `seriesOnly`，只写 `series.json` 并用 `SeriesFields` 把共有的系列字段同步进各册 `ComicInfo.xml`；不碰单册字段，也不触发外部 id 反查。
- **收藏完整度只存 `series.json`**：`completeness` 在 Kavita Custom 与 Mylar 两种侧车里都写，不写进 `ComicInfo.xml`；`Metadata.NormalizeCompleteness` 把空值与旧称呼归一为「完整」。抓取、自动刮削、多卷合一通过前端 `LOCAL_KEYS` 保留它，回退也保留表单现值；`MergeSeriesXml` 会顺手清掉旧包残留的 `SeriesCompleteness` 标签。
- **写入前置检查与按册收窄**：对比页与三个写入按钮共用 `seriesDiffRows` / `fileDiffRows`；`pendingSummary` 判断本次是否真有落盘内容（无改动时拦截并不发请求）。`应用全部` 按 `SERIES_XML_KEYS` 区分两种情况：只有单册改动时只写改动册（`partial`）；系列 XML 字段也有改动时，未改动的册以 `ScrapeWriteFile.SeriesOnly` 交给后端走 `MergeSeriesXml` 只合并系列字段；没有单册改动但有系列改动或待写封面时降级为仅系列写入。
- **封面先缓存后落盘**：`/api/scrape/fetch-cover` 只把图下载到 `%TEMP%/ComicManager/CoverCache` 并返回 token（`/api/cover?cache=` 预览）；前端把 token 放在 `COVER_PENDING` 与 job 的 `coverCache` 里，`WriteSeriesAssets` 只在「仅写入系列元数据」或「应用全部」时写 `cover.jpg`。`series.json` 的 `coverUrl*` 字段由 `SeriesJson` 读写。
- **局部重扫与并发**：`Scrape.Scan(..., onlyDirs)` 支持只扫指定系列目录，写完由 `doScan(true, true, dirs)` 触发；`partial` 与 `seriesOnly` 跳过外部 id 反查；写入线程数只保底为 1、不设上限，实际线程数不超过本次写入的系列数。
- **标题候选不直接落表单**：`TITLE_PREVIEW` 只在抓取本册后存于前端，标题框下方以 `.tprev` 浮层显示，点「替换标题」才写进草稿；单册链接框的多条链接由 `FetchBangumiVolumeLink` 逐条拆出 Bangumi `/subject/数字`。
- **简介分两级**：系列简介只存 `series.json`（Custom 档的 `summary` / `description_text`），单册简介存包内 `ComicInfo.xml` 的 `<Summary>`；`ReadExternalIds` 读侧车时把系列简介读进 `m.Summary`，没写简介的 Custom 侧车按空处理。`buildJob` 用 `keepFileSummary` 判断这一册是否发自己的简介并带 `summaryOverride`：手动编辑 / 清空、回退、或已有简介才发自己的；否则发空让写入端沿用系列简介；`previewOne` 要带 `seriesMeta`，整组预览的 `series.json` 才不会被单册简介污染。
- **刮削排除小说**：`Sources.cs` 的 `IsNovelWork` 统一识别 novel / book / text / prose 类型，`IsBangumiNovelPlatform` 识别 Bangumi 的「小说 / 小說」平台；Bangumi 搜索按 `platform` 过滤、抓取直接拒绝，MangaBaka 按 `type`，AniList 查询带 `format`、MAL 查询带 `media_type`，搜索与抓取两条路径都过滤。
- **号位规则按格式**：`ComicInfo.IsNormalFormat` / `IsOneShot` / `IsTpb` 供 `Meta.Normalize` 与前端 `fileFormatKind` 共用同一套语义：`SkipNumber` 只在 Kavita 系 + 普通格式生效；番外（非 Komga 档）卷号固定 `0`、话号保留；One-Shot 清空卷号与话号；TPB 不拆分、不补号。`MetaOptions.SpecialVolumeZero` 已移除，改号时前端 `syncPerFileFields` 负责实时清空 / 置灰 / 恢复输入框。
- **转换页按选中项执行**：`/api/convert/scan` 列出源文件，`items` 随 `/api/preview` 与 `/api/start` 提交（`/api/start` 不把 `items` 写进配置）；`Core.ApplyOverrides` 按完整路径套用前端手改的 `series / vol / special / title / label / folder / file` 与 `folderEdited / fileEdited`，`/api/convert/names` 只重算未手改的输出名；`Core.Item.OutFolder` / `OutFile` 参与输出路径计算。表格列宽用 `table-layout:fixed` + `<colgroup>`，拖动 `.crsz` 改列宽并写 `localStorage['cm.convcols']`，双击恢复该列默认。
- **在线阅读**：`/api/read/pages` 列出包内图片条目（按名称排序，跳过 `__MACOSX` 与点文件），`/api/read/page` 按索引输出图片字节，`/api/read/meta` 返回 `Scrape.MetaToJson` 字段、原始 XML 与 `series.json`；前端 `RD` 保存系列 / 册 / 页码 / 模式 / 缩放。缩放：滚动模式用 `--rdz` 缩放 `.rdpage` 宽度；左右翻页模式由 `readerApplyZoom` 按「适配舞台尺寸 × 缩放」写 `#rdImg` 宽高，`.rdpan` 负责滚动，`readerImgFit` 在图片加载与换页后重算。三栏布局存 `cm.layout.reader`，转换页布局存 `cm.layout.convert`。
- **刮削日志分组**：`Scrape.Log` 给每条记录递增 `seq`；前端统一走 `/api/log` 的 `lines`（`类别\t文本`），后端 `LogReport` 按 系列 / 命中 / 未命中 / 跳过 / 获取 / 补充 / 替换 / 单册 / 提示 的固定次序补 `[类别]` 前缀写入。`Scrape.StartWrite` 不再 `Logs.Clear()`（自动写入不能清掉刮削阶段的日志）；日志栏「清空」只是前端把 `SC_LOG_HIDDEN_THROUGH` 设到当前最大 `seq`，不删后台记录，轮询按 `seq` 判断增量。

## 看界面长什么样

本机和无显卡的会话里，WPF 窗口用 `PrintWindow` 或者屏幕 `BitBlt` 抓出来都是纯黑，所以别用屏幕截图验证界面，用离屏渲染器：

```bash
dotnet run -c Release --project tools/ui_render -- tools/_shots/ui
```

会输出 `menu-bar.png`、`menu-convert.png`、`menu-output.png`、`menu-tools.png`、`menu-help.png`、`about.png`、`about-copied.png`、`dlg-error.png`、`dlg-error-brief.png`、`splash-icon.png`，同时自检：

- 程序图标表中每个键都经 `Icons.Get` + `RenderTargetBitmap` 逐个离屏渲染，断言存在非透明墨迹；未知键在该自检中强制失败，不会静默返回空；这条测试捕获 WPF 路径解析成功但最终没有像素的静默消失；
- 菜单结构（一级 ≥ 2 栏、每栏至少一项可用、有「帮助」、其下有 `about` 命令）—— 任一条不满足会打印 `!` 并以退出码 1 结束；
- 每个弹层真的打开了（`popup.IsOpen`），按标题找一级菜单，不用 `Items[n]` 索引（加一栏就错位）；宿主忙时弹层偶尔没展开，会收起重开一次再判失败；
- 启动画面图标取的是 `BrandIcon` 挑出的最大帧（宽 ≥ 256 才算过，取不到直接报失败）；
- 关于窗的富文本没有溢出（`ExtentHeight` 与 `ViewportHeight` 对比）、`PagePadding` 仍是 `0,0,0,0`；
- 关于窗与错误框宽度在 320–640 DIP 之间，不同内容的错误框宽度不同，改宽后仍水平居中。

页面（Web/index.html）用无头 Chrome 看：`python tools/_shot_page.py confirm` 会打桩 `fetch`、调起内联确认条再截图，`toast` 同理。

改主程序之后要先把 `ui_render` 重新编译再跑，否则它引用的还是旧程序集，看出来的效果和改动前一样，很容易误判成「改了没生效」。

## 几个坑

- **WPF 解码 ico 会重排帧序，首帧只有 48px**（本机实测顺序：48, 64, 32, 24, 128, 16, 256）。直接写 `Source="app.ico"` 拿到的永远是 48px 首帧，放到 60px 启动位、高缩放标题栏上就发虚。图标一律走 `BrandIcon.Source`（`BitmapDecoder` 遍历全部帧挑最大），XAML 里的 `Source` 只作兜底。
- **相对的 pack URI 按入口程序集解析**：`pack://application:,,,/app.ico` 在主程序里没问题，在 `ui_render` 这类引用主程序集的外壳工具里就找不到资源。库代码里要写显式的 `pack://application:,,,/ComicManager;component/app.ico`（`Accent.cs`、`BrandIcon.cs` 都已这么写）。改程序集名时这两处一起改，否则图标会静默变成空白。
- **`VisualBrush` 不含 Margin**。离屏渲染按元素内容区截的话，截出来会像是「按钮贴底、卡片右边框没了」，其实是渲染器的问题。`ui_render` 里已经改成按 Margin 偏移绘制。
- **`RichTextBox.Document` 赋值后 `PagePadding` 会被强制改回 `5,0,5,0`**，赋值时设一次没用 —— 必须在 `Doc.Loaded` 之后再压一次，并且每次自适应高度都顺手压（`AboutDialog.ZeroPadding`）。漏掉的现象是正文整体右移 5px，跟卡片内边距对不齐。
- **`FlowDocument` 不计首段上边距和末段下边距**，所以关于窗卡片的上下留白只能放在 Border 的内边距里，放段落 Margin 上不会生效。
- **`SizeToContent` 量不准含富文本的窗口**，会量偏小把底部按钮挤出窗口。关于窗改成在 `ContentRendered` 里按 `ExtentHeight − ViewportHeight` 自动校正。
- **弹窗不要用系统 MessageBox，页面里不要用 `alert`**。前者是灰底直角方块、后者是 Chromium 自带样式，放到卡片界面里一眼就不搭。而且先问一句「能不能不弹」：成功 / 已复制 / 已保存走状态栏或页面 `toast()`；清缓存、恢复默认这类不可逆操作走页面底部的内联确认条（主按钮语义红、焦点先落「取消」）；只有未捕获异常这种「必须中断」的才用 `MsgDialog.Error`（写入 `ComicManager.log` + 状态栏红字 + 带「打开日志」的错误框）。安装器同理走 `src/installer/MsgDialog.cs`；路径非法、权限不足做成页内一行警示色提示 + 主按钮置灰（`InstallForm.ValidateDir`），比弹窗少一次打断。
- **菜单里的快捷键由页面执行**：键盘焦点几乎总在 WebView2 里，宿主窗口的 `PreviewKeyDown` 收不到，所以 `index.html` 里监听 `keydown`，宿主动作（如打开输出目录）用 `post({act:'open-out'})` 回传。窗口级全局热键仍然不注册。
- **卸载登记项必须显式写 64 位注册表视图**：安装器是 AnyCPU + Prefer32Bit（32 位进程），`RegistryView.Default` 会写到 `HKCU\Software\WOW6432Node\…`，64 位的「设置 → 应用」读不到，卸载项等于没写。读取时两个视图都看，清理由此也覆盖旧版本留下的 32 位项。
- **WinForms 的 TextBox 只认 CRLF**。内嵌的 LICENSE 常是 LF 行尾，直接塞进许可页会整篇挤成一段。`Program.cs` 的 `ToCrlf` 在展示前统一行尾。
- **逐文件 `TryDelete` 会吞掉失败**。一个文件被占用或权限不足，卸载照样往下走，最后报「已从您的计算机上移除」——用户打开目录发现东西还在。删完必须用 `Program.RemainingFiles` 复查安装目录（豁免勾了保留的 `config.json` 和 `uninstall.exe` 自己），有残留就走「卸载未完全成功」页。别用「抛自定义异常」表达残留：那是预期内的正常分支，返回值 + 专用页更清楚。
- **卸载向导一进入就检测占用会挡住信息**。程序开着时点卸载，向导直接落在「正在运行」页，用户连卸载内容、安装位置、「保留配置文件」都没看见。检测放在点「卸载」那一刻；`RemoveAll` 开头只复查占用并抛 `StillRunningException`，由向导切回占用页，绝不静默杀进程。
- **改程序名不是改 exe 名就完事**：卸载登记项、安装目录、缓存目录、快捷方式文件名都带着旧名字。1.x 叫 ComicConverter，2.0 改名后老用户升级会变成两份并存（旧版还在应用列表里、旧快捷方式指向旧 exe、旧 `config.json` 新版读不到）。`Program.MigrateLegacyAfterInstall` 负责收尾：先搬 `config.json` 与 `origin-cache.json`，再删旧目录 / 卸载项 / 快捷方式。**设置复制失败或旧版正在运行时保留旧目录**，原因写进 `LegacyResult`，完成页用警示色说出来；`--silent` 一律不迁移。
- 端口 `8765` 被上一个没退干净的实例占着的话，本地服务起不来。测试前先 `taskkill`。Bangumi OAuth 的本地回调默认用 `8767`，需要在应用后台登记同一个地址。
- **配置路径有两层**：程序目录的 `config.path` 是指针文件，真正的配置由它指向；测试时改 `config.json` 前先确认指针指向哪里，别改错文件。`MoveConfig` 失败会保留原位，不要把指针当成唯一真相。
- **接口地址都能配**：Bangumi / MangaBaka / AniList / MAL / KMOE 各有独立的 base 键，留空走官方；MAL 另需 `mal_client_id`。KMOE 的 Cookie 支持换行分隔（`VLIBSID` / `VOLSKEY` / `VOLSESS` 三项），保存前会规范化，否则拼请求头时会因非法字符报成「连接失败」。KMOE 站内搜索的空格要写成 `+`（`%20` 返回 0 条），id 允许十六进制短码，别把正则写死成 `\\d+`。
- **配置只能合并不能整份覆盖**：`/api/start` 的请求体只带转换那几个字段，直接 `SaveConfig(data)` 会把 kxx_cookie、Bangumi 凭据和全部 `scrape_*` 当成删除写盘。以 `LoadConfig()` 为底逐键覆盖；同时 `MainWindow.OnLoaded` 要在 `Api.InitConfigPath` 后立刻 `LoadConfig()`，否则冷启动第一次 fetch 时凭据还是空的。
- **多卷合一的硬闸要覆盖所有入口**：自动刮削 / 刮削全部 / 点 Bangumi 候选三条路径都要拦「多册目录 + 无 KMOE id」，KMOE 站内搜索要登录、只靠标题猜会撞很高的错条目；单册系列不算多卷，不要拦。主库顺序按 `scrape_db_order`，多卷合一固定 Bangumi 当锚点。
- **逐册字段别用竖线拼接**：标题或简介里本身带 `|` 会把字段串位，用 `ScrapeWriteFile` 结构化传递；`/api/scrape/write` 是异步排队，接口返回 `ok` 不代表落盘，测试要轮询 `/api/scrape/status` 等 `running:false`。
- **单册简介和系列简介别混写**：`ScrapeWriteFile.SummaryOverride` 没带上，或 `previewOne` 没传 `seriesMeta`，单册简介就会把 `series.json` 的系列简介覆盖掉；手动改过或清空的单册简介要记进 `FILE_SUMMARY_INPUTS`，否则下次刮削会被补回。单册留下空简介时不要发 `summary` 当「沿用系列」的判定依据，要看 `summaryOverride`。
- **逐卷缓存等抓齐再存**：`FetchOneIsbn` 的 `complete` 只在 ISBN、日期、简介都拿到（网页 `subject_summary` 或 API `summary`）时才为真；未完整的详情不进 `VolIsbnCache`，否则网络恢复后也补不回来。逐卷标题优先 `name_cn`，没有再用原名。
- **单本系列已有日期不要被系列日期盖**：`applyScrapedFileDefaults` 只在 `f` 没有任何日期时才 `applySeriesDateToFiles`，否则刚抓到的单册日期会被旧的系列日期顶回去。
- **发布前确认 Dev 标识**：`Brand.IsDev` 为 `true` 时，标题、关于和 `/api/version` 都会带 ` Dev` 后缀；用户文档里不要写 Dev 字样，打包前按发布状态确认该值。
- **页面脚本的定时器要在事件绑定之前注册**。曾把不存在的 `renderRenTokens` 当函数裸传给 `addEventListener`，绑定阶段抛 `ReferenceError`，脚本在注册 `setInterval(poll/pollScrape)` 之前就中断 —— 表现是进度条和日志全停，看着像「写入没反应」。事件绑定一律用匿名函数包一层。
- **设了 `display:flex/grid` 的元素，`hidden` 属性会失效**：浏览器默认的 `[hidden]{display:none}` 被作者样式盖掉，代码里 `el.hidden=true` 了界面还挂着破图。本项目全局加了 `[hidden]{display:none!important}`。
- **面板搬出原容器会丢后代选择器给的布局**。进度面板挪进 `.bottomrow` 后少了 `.col3 .panel` 的 flex 列布局，日志框只剩几行。挪完要重新确认内部还能伸展。
- **`WriteExternalIds` 会改写入内容**：默认开，写入前 AniList / MangaBaka 的 id 空着就按名字反查一次；测试比对 XML 时要先固定这个开关。
- **工具版本只写版本props + Brand.cs**：2.1.3 是开发期代号，发布时版本号定为 2.2.0 并把 `IsDev` 改回 `false`；源码注释和页面提示里残留的「2.1.3」是当时的说明，不要当成现行版本。
- **固定列宽表格用 `<colgroup>` + `table-layout:fixed`**：只改 `th` 宽度不会带动整列；表头 `th` 要保留 `position:sticky` 且不要在 `th` 上设 `overflow:hidden`（会把右侧拖动条裁掉），省略号放到内部 `.tht`。
- **滚动容器里居中会裁掉溢出侧**：flex 的 `justify-content:center` / `align-items:center` 在子项比容器宽时，左侧内容滚不到。阅读器缩放后改用 `margin:auto` 居中（溢出时自动退化为 0），左右翻页用独立 `.rdpan` 负责滚动，翻页按钮留在不滚动的外层。
- **设置页间距只由 `.ssec` 规则控制**：`#sec-convopt` 重排时把 inline margin / 固定宽度全部去掉，统一用 `.fgrid two`、`.switches`、`.hint`；开关补充说明用 `.thint` 跟在开关右侧，不再另占一行。
- **行尾**：仓库里的文本文件是 LF。用 Windows 上的编辑器改完记得确认没被转成 CRLF。

## 同步到发布目录

如果你习惯在一个干净目录里维护对外仓库，`tools/sync_to_code.py` 可以按白名单（`README.md`、`CHANGELOG.md`、`DEVELOPMENT.md`、`LICENSE`、`.gitignore`、`src`、`tools`、`releases`）同步过去：

```bash
python tools/sync_to_code.py            # 预演，只打印计划
python tools/sync_to_code.py --apply    # 写入（不另存备份，回滚靠目标仓库的 git 历史）
```

默认不删目标里多出来的文件，要删得显式加 `--prune`。目标文件在两次同步之间被外部改过会报冲突并跳过：先 diff 目标版本，有手动改过的地方先拉回来源目录作基底，确认无手改才加 `--force` 覆盖。新增根目录 md 或新目录要先加进脚本顶部的 `SOURCE_FILES` / `SOURCE_DIRS` 白名单，否则永远同步不过去。

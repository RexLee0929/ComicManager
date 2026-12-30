# 在 Windows 上运行 ComicManager

[使用说明](README.md) · [版本记录](CHANGELOG.md) · [主程序项目](src/app/ComicManager.csproj)

主窗口用 WPF，工作区由 WebView2 显示。界面资源随程序编译，启动时由进程内的本地服务提供。调试页面交互时需要一起启动 Windows 程序。

## 第一次构建

准备支持 WPF 的 .NET SDK、.NET Framework 4.8 运行环境和 [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。在仓库根目录打开 PowerShell。首次构建会通过 NuGet 还原 `Microsoft.NETFramework.ReferenceAssemblies` 和 `Microsoft.Web.WebView2`。

```powershell
dotnet build src/app/ComicManager.csproj -c Release
.\src\app\bin\Release\net48\ComicManager.exe
```

正式版从 [src/version.props](src/version.props) 读取版本号，构建时写入程序集。[Brand.cs](src/app/Brand.cs) 从程序集读取窗口显示的版本，正式版的 `Brand.IsDev` 为 `false`。

### 配置、日志与缓存

| 文件或目录 | 正式版默认位置 | 如何确认或更改 |
| --- | --- | --- |
| 配置 | `ComicManager.exe` 同目录下的 `config.json` | 更改位置后，程序从 EXE 同目录的 `config.path` 读取实际路径。可用 **工具 → 打开配置目录** 确认。 |
| 日志 | `ComicManager.exe` 同目录下的 `ComicManager.log` | 通过 **工具 → 查看日志** 查看当前记录。 |
| WebView2 用户数据 | `%LOCALAPPDATA%\ComicManager\WebView2` | 启动前可用环境变量 `WEBVIEW2_USER_DATA_FOLDER` 指定其他目录。 |

同一程序目录只允许启动一个实例。调试元数据写入前，先检查扫描范围，选择测试书库的副本。

## 从界面追到源码

| 想查的行为 | 从哪里看 |
| --- | --- |
| 菜单命令、页面切换与状态栏 | [AppMenu.cs](src/app/AppMenu.cs) 定义菜单，[MainWindow.xaml.cs](src/app/MainWindow.xaml.cs) 把操作转给页面，并接收页面消息 |
| 页面、表单、快捷键 | [Web/index.html](src/app/Web/index.html) 包含样式和交互。[Page.cs](src/app/Page.cs) 读嵌入资源，注入图标和主题色。改完 HTML 要重新构建 |
| 本机接口、配置、进度 | [Api.cs](src/app/Api.cs) 从 `127.0.0.1:8765` 开始尝试，最后一个候选端口是 `8804`。按 `/api/` 路径找处理分支 |
| EPUB 扫描、命名、转包 | [Core.cs](src/app/Core.cs) 解析 OPF，按 spine 取图，[Repack.cs](src/app/Repack.cs) 处理已有 CBZ |
| 来源匹配、批量写入 | [Sources.cs](src/app/Sources.cs) 取远端条目，[Scrape.cs](src/app/Scrape.cs) 组织系列和单册，[Meta.cs](src/app/Meta.cs) 读写包内 XML 和系列资料 |
| 重命名预览 | [Rename.cs](src/app/Rename.cs) 计算目录和文件的新路径 |

例如，预演卷号正确，生成的文件名却不对，可以从 `doConvScan()` 开始，跟进 `/api/convert/scan` 的返回值，再比对 `/api/preview` 和 `/api/start` 收到的 `items`。重点看手工覆盖的文件名、模板和卷号，最后核对压缩包内的 `ComicInfo.xml`。

## 验证改动

基础检查需要 Python 3 和 .NET SDK。下面的命令将界面检查结果写到临时目录。

```powershell
python tools/no_system_popup.py
$shots = Join-Path $env:TEMP 'ComicManager-ui'
dotnet run -c Release --project tools/ui_render -- $shots
```

菜单或图标有变动时，检查 `comicrender` 的退出码和输出图片。主工作区走 WebView2，仍需在主程序里核对。测试数据可以只用自制图片和几份小文件。

| 场景 | 核对结果 |
| --- | --- |
| 两套 EPUB 只选一套，修改第 2 卷文件名后预演 | 预演只列选中系列，输出文件名与预演一致，阅读页能打开第 2 卷 |
| 改第 1 卷的 ISBN，点“仅应用本册” | 重扫后第 1 卷显示新值，第 2 卷文件内容与原来一致 |
| 改系列作者，再点“仅写入系列元数据” | 检查 `series.json` 与两册的共有字段，并比对各自的书号、标题和出版日期 |
| 开启备份，连续写入两次 | 第一份 `.cbz.bak` 仍能打开，里面是首次写入前的内容 |

### 重扫、回退和格式互转

完成上面的 `Release` 构建后，可运行[回归脚本](tools/_probe_restore.py)。界面检查需要 Google Chrome。脚本会将构建目录复制到临时工作区，在副本里创建测试用的 `config.json`，再启动程序。

```powershell
python tools/_probe_restore.py --temp-root "$env:TEMP"
```

脚本默认使用 `src/app/bin/Release/net48/ComicManager.exe`。要检查其他构建，可用 `--exe` 指定可执行文件路径。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace ComicManager
{
    public partial class MainWindow : Window
    {
        /// <summary>命令 id → 菜单项。用于回填勾选状态。</summary>
        readonly Dictionary<string, MenuItem> _byCommand = new Dictionary<string, MenuItem>();

        /// <summary>分组 → 当前选中值（page / mode / target）。</summary>
        readonly Dictionary<string, string> _checked = new Dictionary<string, string>();

        /// <summary>状态栏中段瞬时提示的定时器（1.8 秒自消，规范 §六）。</summary>
        DispatcherTimer _toast;

        public MainWindow()
        {
            InitializeComponent();

            // 窗口/任务栏图标与启动画面：用 BrandIcon 挑出的最大帧。
            // XAML 里写的 app.ico 是兜底 —— WPF 的 ICO 解码器首帧只有 48px，
            // 高 DPI 下标题栏和启动位会被放大发虚（详见 BrandIcon.cs）。
            var brand = BrandIcon.Source;
            if (brand != null)
            {
                Icon = brand;
                SplashIcon.Source = brand;
            }

            // 标题栏 = 程序名 + 空格 + 版本号（版本唯一来源是 version.props，不写字面量）
            Title = Brand.Name + " " + Brand.Version;
            TxtVersion.Text = "版本 " + Brand.Version + BuildStamp();
            BuildMenu();

            Loaded += OnLoaded;
            Closed += delegate { Api.Stop(); };
        }

        // ------------------------------------------------------------ 菜单

        /// <summary>
        /// 版本号后面跟一个「构建时间」：exe 自身的写时间。
        /// 这台机器上装过一份、源码旁又编一份，两边长得一模一样 ——
        /// 改了半天没效果，最后发现跑的是安装目录里那个两天前的 exe。
        /// 有了这个时间戳，一眼能看出手里这个是不是刚编出来的那个。
        /// </summary>
        static string BuildStamp()
        {
            try
            {
                var exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
                if (string.IsNullOrEmpty(exe)) return "";
                return "  ·  " + System.IO.File.GetLastWriteTime(exe).ToString("MM-dd HH:mm");
            }
            catch { return ""; }
        }

        /// <summary>
        /// 菜单结构完全来自 AppMenu.Build()，XAML 里不写死任何一项：
        /// 加功能 = 在 AppMenu 里加一条 + 在本类的 Run 里加一个分支。
        /// </summary>
        void BuildMenu()
        {
            var built = MenuBuilder.Build(MainMenu, Run);
            foreach (var mi in built.Items)
            {
                var it = mi.Tag as AppMenu.Item;
                if (it != null) _byCommand[it.Command] = mi;
            }

            SetCheck("page", "home");
            SetCheck("mode", "convert");
            SetCheck("target", "both");
        }

        /// <summary>同组内互斥勾选，并记住当前值。</summary>
        void SetCheck(string group, string value)
        {
            _checked[group] = value;
            foreach (var mi in _byCommand.Values)
            {
                var it = mi.Tag as AppMenu.Item;
                if (it != null && it.Group == group)
                    mi.IsChecked = it.Value == value;
            }
        }

        // ------------------------------------------------------------ 分发

        /// <summary>菜单命令的唯一分发点。新增菜单项时在这里加一个 case。</summary>
        void Run(AppMenu.Item it)
        {
            // 可勾选项：只更新勾号并同步到界面，真正的状态由页面回写
            if (it.Group != null)
            {
                SetCheck(it.Group, it.Value);
                if (it.Group == "mode") Js("UI.setMode('" + it.Value + "')");
                else if (it.Group == "target") Js("UI.setTarget('" + it.Value + "')");
                else if (it.Group == "page") Js("UI.go('" + it.Value + "')");
                return;
            }

            switch (it.Command)
            {
                case "add-source": Js("UI.addSource()"); break;
                case "pick-out": Js("UI.pickOut()"); break;

                // 转换：菜单只管「去转换页 + 做那件事」，跟页面上的按钮同一条路
                case "preview": GoPage("convert"); Js("UI.preview()"); break;
                case "start": GoPage("convert"); Js("UI.start()"); break;
                case "stop": Js("UI.stop()"); break;

                // 刮削：同上，先切页再动手
                case "scrape-scan": GoPage("scrape"); Js("UI.scan()"); break;
                case "scrape-search": GoPage("scrape"); Js("UI.search()"); break;
                case "scrape-preview": GoPage("scrape"); Js("UI.preview()"); break;
                case "scrape-auto": GoPage("scrape"); Js("UI.batch()"); break;
                case "scrape-start": GoPage("scrape"); Js("UI.start()"); break;
                case "scrape-write-group": GoPage("scrape"); Js("UI.writeGroup()"); break;
                case "scrape-stop": Js("UI.stop()"); break;
                case "scrape-open": GoPage("scrape"); Js("UI.openSelected()"); break;
                case "scrape-rename": GoPage("scrape"); Js("UI.rename()"); break;
                case "scrape-rename-preview": GoPage("scrape"); Js("UI.renamePreview()"); break;
                case "scrape-clear-log": Js("UI.clearLog()"); break;

                case "open-out": OpenFolder(GetCfgString("out")); break;
                case "open-appdir": OpenFolder(AppDomain.CurrentDomain.BaseDirectory); break;
                case "open-config-dir": OpenFolder(Path.GetDirectoryName(Api.ConfigPath)); break;
                case "open-log": OpenPath(App.LogPath); break;
                case "clear-log-file": ClearLogFile(); break;
                case "settings": Js("UI.settings()"); break;

                case "clear-log": Js("UI.clearLog()"); break;
                case "clear-preview": Js("UI.clearPreview()"); break;

                // 不可逆操作不弹窗：交给页面底部的内联确认条（规范 §七 级③）
                case "reset-config": Js("UI.confirm('reset-config')"); break;

                case "copy-email": CopyEmail(); break;

                case "reload": Js("UI.reload()"); break;

                case "about": ShowAbout(); break;

                case "webview2":
                    OpenUrl("https://developer.microsoft.com/microsoft-edge/webview2/");
                    break;

                case "exit": Close(); break;
            }
        }

        /// <summary>
        /// 切页并同步菜单勾号。菜单里的「开始转换 / 写入已匹配」都先经过这里，
        /// 保证动作落在用户看得见的那一页上。
        /// </summary>
        void GoPage(string page)
        {
            SetCheck("page", page);
            Js("UI.go('" + page + "')");
        }

        /// <summary>
        /// 页面替宿主发起的命令（页面内联确认点了「确认」、页面里的快捷键）走这里，
        /// 与菜单命令同一个分发器，避免两套逻辑各写一遍。
        /// </summary>
        void RunCommand(string command)
        {
            if (string.IsNullOrEmpty(command)) return;
            Run(new AppMenu.Item { Text = command, Command = command });
        }

        // ------------------------------------------------------------ 小工具

        void Js(string script)
        {
            try
            {
                if (Web.CoreWebView2 != null) Web.CoreWebView2.ExecuteScriptAsync(script);
            }
            catch { }
        }

        static string CacheDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "ComicManager");
            }
        }

        /// <summary>读取 config.json 里的一个字符串字段（菜单要用输出目录等）。</summary>
        string GetCfgString(string key)
        {
            try
            {
                var cfg = Api.LoadConfig();
                return Core.GetStr(cfg, key, "");
            }
            catch { return ""; }
        }

        /// <summary>状态栏中段的瞬时提示：成功、已复制、已保存一类「知道了就行」的反馈（§六 级①）。</summary>
        public void Toast(string msg)
        {
            if (StSaved == null) return;

            if (_toast == null)
            {
                _toast = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.8) };
                _toast.Tick += delegate
                {
                    _toast.Stop();
                    StSaved.Foreground = (Brush)FindResource("DimBrush");
                    StSaved.Text = "";
                };
            }

            StSaved.Foreground = (Brush)FindResource("DimBrush");
            StSaved.Text = msg ?? "";
            _toast.Stop();
            _toast.Start();
        }

        /// <summary>
        /// 未捕获异常的出口（规范 §七.4）：写 error.log + 状态栏红字 + 自绘错误框。
        /// 绝不允许「弹个框说完蛋了然后界面啥也没变」，也不静默吞掉。
        /// </summary>
        public void ReportError(string detail)
        {
            App.Dump(detail);

            var danger = (Brush)FindResource("DangerBrush");
            StPhase.Text = "出错";
            StPhase.Foreground = danger;
            Toast("出错：详情已写入 error.log");

            MsgDialog.Error(this, "刚才的操作没有完成",
                FirstLine(detail) + "\n\n错误详情已写入 error.log，程序可以继续使用。",
                App.LogPath);
        }

        /// <summary>取异常消息的第一行、压到一句话长度，正文只留「发生了什么」。</summary>
        static string FirstLine(string s)
        {
            if (string.IsNullOrEmpty(s)) return "程序遇到了未预料的情况。";
            var one = s.Replace("\r", " ").Replace("\n", " ").Trim();
            if (one.Length > 110) one = one.Substring(0, 110) + "…";
            return one;
        }

        void OpenFolder(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                Toast("目录还不存在：" + (string.IsNullOrEmpty(dir) ? "未设置" : dir));
                App.Dump("open folder: " + dir);
                return;
            }
            OpenPath(dir);
        }

        void OpenPath(string path)
        {
            try { Process.Start("explorer.exe", "\"" + path + "\""); }
            catch (Exception ex) { ReportError("打开 " + path + " 失败：" + ex.Message); }
        }

        void OpenUrl(string url)
        {
            try { Process.Start(url); }
            catch (Exception ex) { ReportError("打开网页失败：" + url + " — " + ex.Message); }
        }

        /// <summary>清空日志文件（保留文件本身，只清内容）。</summary>
        void ClearLogFile()
        {
            try
            {
                if (File.Exists(App.LogPath)) File.WriteAllText(App.LogPath, "");
                Toast("日志已清空");
            }
            catch (Exception ex) { ReportError("清空日志失败：" + ex.Message); }
        }

        /// <summary>复制作者邮箱。点击邮箱不打开邮件客户端，只复制到剪贴板。</summary>
        void CopyEmail()
        {
            if (Api.CopyToClipboard(Brand.Email))
            {
                Toast("已复制：" + Brand.Email);
                return;
            }
            Toast("剪贴板不可用，请手动复制：" + Brand.Email);
            App.Dump("clipboard unavailable: " + Brand.Email);
        }

        void ResetConfig()
        {
            try { Api.SaveConfig(Api.DefaultConfig()); }
            catch (Exception ex) { ReportError("恢复默认设置失败：" + ex.Message); return; }

            SetCheck("mode", "convert");
            SetCheck("target", "both");
            Js("UI.reload()");
            Toast("已恢复默认设置");
        }

        void ShowAbout()
        {
            var dlg = new AboutDialog { Owner = this };
            dlg.ShowDialog();
        }

        // ------------------------------------------------------------ 窗口外观

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            WindowChrome.Apply(this);
        }

        async void OnLoaded(object sender, RoutedEventArgs e)
        {
            // 配置可能在别的盘（设置页可改）：先读程序目录的 config.path 指针
            Api.InitConfigPath(AppDomain.CurrentDomain.BaseDirectory);

            /* 启动时就把配置灌进静态字段里。
               以前只有页面加载后调一次 /api/config 才会应用 —— 在此之前
               MetaSources.KxxCookie / KxxBase / Bangumi token 全是空的。
               表现就是「冷启动后第一次搜索 / 刮削，KMOE 一律取不到、日志说没登录」，
               要等页面刷过一次配置才恢复正常。这里显式读一遍，别依赖前端先开口。 */
            try { Api.LoadConfig(); } catch { }

            if (!Api.Start())
            {
                TxtSplash.Text = "本地服务启动失败（端口 8765-8804 全被占用）。\n请关闭占用端口的程序后重试。";
                return;
            }

            // 首次启动就落盘一份默认配置：安装器/卸载器靠安装目录里有没有 config.json
            // 决定要不要显示「覆盖现有配置」「保留配置文件」。只有改设置才写文件的话，
            // 从没动过设置的用户重装时永远看不到这些选项，配置的保留/覆盖也就无从谈起。
            if (!File.Exists(Api.ConfigPath))
            {
                try { Api.SaveConfig(Api.DefaultConfig()); } catch { }
            }

            try
            {
                var udf = Environment.GetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER");
                if (string.IsNullOrWhiteSpace(udf)) udf = Path.Combine(CacheDir, "WebView2");
                Directory.CreateDirectory(udf);

                var env = await CoreWebView2Environment.CreateAsync(null, udf);
                await Web.EnsureCoreWebView2Async(env);

                Web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
                Web.CoreWebView2.Settings.IsStatusBarEnabled = false;
                Web.CoreWebView2.Settings.AreDevToolsEnabled = false;
                Web.CoreWebView2.Settings.IsZoomControlEnabled = false;

                // 「保存的信息」自动填充会盖在输入框下面弹历史值，跟元数据毫无关系，一律关掉。
                // 这是 WebView2 侧的总开关，比页面里逐个加 autocomplete 更可靠。
                try
                {
                    Web.CoreWebView2.Settings.IsGeneralAutofillEnabled = false;
                    Web.CoreWebView2.Settings.IsPasswordAutosaveEnabled = false;
                }
                catch { }   // 老运行时没有这两个属性，页面侧已有 autocomplete=off 兜底

                // 菜单勾选状态跟随界面回填，避免菜单与面板不一致
                Web.CoreWebView2.WebMessageReceived += OnWebMessage;

                // 页面里的 alert/confirm 一律不弹浏览器原生框：整页已经不可用时才由宿主开自绘框（§七.4）
                Web.CoreWebView2.ScriptDialogOpening += OnScriptDialog;

                Web.NavigationCompleted += delegate
                {
                    Splash.Visibility = Visibility.Collapsed;
                    SyncMenuFromPage();
                };
                Web.Source = new Uri("http://127.0.0.1:" + Api.Port);
            }
            catch (WebView2RuntimeNotFoundException)
            {
                ShowRuntimeHelp();
            }
            catch (Exception ex)
            {
                if (ex is DllNotFoundException || ex is TypeInitializationException)
                    ShowRuntimeHelp();
                else
                    TxtSplash.Text = "WebView2 初始化失败：" + ex.Message;
            }
        }

        /// <summary>
        /// 页面里遗留的 alert / confirm / prompt：取消原生框，改走宿主自己的提示层（规范 §七.4）。
        /// 取消的方式是**不调 Accept()**——WebView2 文档原话是「Not run this method to indicate cancel」：
        /// confirm 返回 false、prompt 返回空串。这条兜底路径的方向必须是「拒绝」，
        /// 宁可让那个动作不执行，也不能替用户点掉一个本该被拦下的确认框。
        /// </summary>
        void OnScriptDialog(object sender, CoreWebView2ScriptDialogOpeningEventArgs e)
        {
            try
            {
                switch (e.Kind)
                {
                    case CoreWebView2ScriptDialogKind.Alert:
                        // alert 没有返回值，接受即关闭；正文转成状态栏瞬时提示。
                        e.Accept();
                        Toast(e.Message);
                        break;

                    case CoreWebView2ScriptDialogKind.Beforeunload:
                        // 这里不接受就等于否掉卸载/跳转，会让关窗和导航卡住；放行。
                        e.Accept();
                        break;

                    case CoreWebView2ScriptDialogKind.Prompt:
                        // 不调 Accept = 取消，prompt 返回 false/空值。
                        Toast("已拦截页面弹出的输入框，操作未执行");
                        break;

                    default:
                        // Confirm：不调 Accept = 取消，confirm 返回 false，那个动作不执行。
                        Toast("已拦截页面弹出的确认框，操作未执行");
                        break;
                }
            }
            catch { }
        }

        /// <summary>页面把界面上的模式/方向/目标回传，菜单勾号跟着走。</summary>
        void OnWebMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                var msg = e.TryGetWebMessageAsString();
                if (string.IsNullOrEmpty(msg)) return;

                var parsed = MiniJson.Parse(msg) as Dictionary<string, object>;
                if (parsed == null) return;

                // 页面发起的动作：内联确认后的清除/恢复、页面快捷键
                if (parsed.ContainsKey("act"))
                {
                    var act = Convert.ToString(parsed["act"]);
                    if (act == "reset-config") ResetConfig();
                    else if (act == "open-path")
                    {
                        // 页面上按 Ctrl+E：把选中的漫画目录/文件交给资源管理器定位
                        var path = Convert.ToString(parsed["path"]);
                        if (!string.IsNullOrEmpty(path) && !Api.Reveal(path))
                            Toast("这个路径不存在：" + path);
                    }
                    else RunCommand(act);
                    return;
                }

                if (parsed.ContainsKey("page")) SetCheck("page", Convert.ToString(parsed["page"]));
                if (parsed.ContainsKey("mode")) SetCheck("mode", Convert.ToString(parsed["mode"]));
                if (parsed.ContainsKey("target")) SetCheck("target", Convert.ToString(parsed["target"]));
                if (parsed.ContainsKey("saved")) StSaved.Text = Convert.ToString(parsed["saved"]);
                if (parsed.ContainsKey("phase"))
                {
                    StPhase.Text = Convert.ToString(parsed["phase"]);
                    StPhase.Foreground = (Brush)FindResource("InkBrush");   // 恢复正常态，撤掉出错红
                }
                if (parsed.ContainsKey("count")) StCount.Text = Convert.ToString(parsed["count"]);
                if (parsed.ContainsKey("current")) StCurrent.Text = Convert.ToString(parsed["current"]);
                // 状态栏右侧三段：文案由页面整段给（转换页是「目标 X / 压缩 X / 并发 N」，
                // 刮削页换成本页参数），宿主不再自己拼前缀 —— 一页一套参数，拼死前缀就串味了
                if (parsed.ContainsKey("targetText")) StTarget.Text = Convert.ToString(parsed["targetText"]);
                if (parsed.ContainsKey("readingText")) StReading.Text = Convert.ToString(parsed["readingText"]);
                if (parsed.ContainsKey("jobs")) StJobs.Text = Convert.ToString(parsed["jobs"]);
            }
            catch { }
        }

        /// <summary>启动后主动问一次页面当前状态，把菜单与状态栏对齐。</summary>
        void SyncMenuFromPage()
        {
            Js("UI.report()");
        }

        /// <summary>Win10 没装 WebView2 Runtime 时的提示，给出下载入口而不是干等。</summary>
        void ShowRuntimeHelp()
        {
            TxtSplash.Text = "缺少 WebView2 运行时\n\n程序界面由 WebView2 渲染，需要先安装它。\n"
                           + "Win11 已自带；Win10 可从微软官网下载 “Evergreen Bootstrapper”。";

            var btn = new System.Windows.Controls.Button
            {
                Content = "打不开？点这里下载 WebView2 运行时",
                Margin = new Thickness(0, 14, 0, 0),
                Padding = new Thickness(14, 6, 14, 6),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            // 品牌色一律走资源字典（Accent 派生），代码里不写色值——规范 §三
            btn.SetResourceReference(System.Windows.Controls.Button.BackgroundProperty, "CardBrush");
            btn.SetResourceReference(System.Windows.Controls.Button.BorderBrushProperty, "AccentBrush");
            btn.SetResourceReference(System.Windows.Controls.Button.ForegroundProperty, "AccentBrush");
            btn.Click += delegate
            {
                OpenUrl("https://developer.microsoft.com/microsoft-edge/webview2/");
            };

            if (Splash.Child is System.Windows.Controls.StackPanel sp) sp.Children.Add(btn);
        }
    }
}

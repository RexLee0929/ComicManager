using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace ComicManager
{
    /// <summary>本地 HTTP 服务（TcpListener 实现，避免 HttpListener 的 URL ACL 限制）。</summary>
    public static class Api
    {
        public static int Port = 8765;
        public static string ConfigPath;

        static TcpListener _tcp;
        static Thread _accept;
        static Thread _worker;
        static volatile bool _stop;
        static readonly object Sync = new object();
        static readonly object StartGate = new object();

        static readonly List<Dictionary<string, object>> Logs = new List<Dictionary<string, object>>();
        static bool _running;
        static string _phase = "待命";
        static int _total, _done, _ok, _err, _skip;
        static string _current = "";

        // ---------------------------------------------------------------- Bangumi 认证
        public static string BangumiAccessToken = "";
        public static string BangumiRefreshToken = "";
        public static string BangumiAppId = "";
        public static string BangumiAppSecret = "";
        public static DateTime BangumiTokenExpire = DateTime.MinValue;
        public const string DefaultBangumiRedirect = "http://127.0.0.1:8767/callback";

        static TcpListener _oauthListener;
        static Thread _oauthThread;
        static string _oauthState = "";
        static string _oauthRedirect = DefaultBangumiRedirect;
        static string _oauthStatus = "idle";
        static string _oauthMessage = "";

        static string _lastAppliedToken = null;

        public static void ApplyBangumiAuth(Dictionary<string, object> cfg)
        {
            var previous = _lastAppliedToken;
            BangumiAccessToken = Core.GetStr(cfg, "bangumi_access_token", "");
            BangumiRefreshToken = Core.GetStr(cfg, "bangumi_refresh_token", "");
            BangumiAppId = Core.GetStr(cfg, "bangumi_app_id", "");
            BangumiAppSecret = Core.GetStr(cfg, "bangumi_app_secret", "");
            BangumiRedirectUri = Core.GetStr(cfg, "bangumi_redirect_uri", DefaultBangumiRedirect);
            var secs = Core.GetInt(cfg, "bangumi_token_expire", 0);
            BangumiTokenExpire = secs > 0 ? EpochUtc.AddSeconds(secs).ToLocalTime() : DateTime.MinValue;
            if (previous != null && previous != BangumiAccessToken) MetaSources.ClearBangumiCache();
            _lastAppliedToken = BangumiAccessToken;
        }

        public static string BangumiRedirectUri = DefaultBangumiRedirect;
        static readonly DateTime EpochUtc = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        /// <summary>把授权得到的 token 落回配置；凭据变了要作废短时缓存。</summary>
        public static void UpdateBangumiTokens(string access, string refresh, DateTime expire)
        {
            BangumiAccessToken = access ?? "";
            BangumiRefreshToken = refresh ?? BangumiRefreshToken;
            BangumiTokenExpire = expire;
            var cfg = LoadConfig();
            cfg["bangumi_access_token"] = BangumiAccessToken;
            cfg["bangumi_refresh_token"] = BangumiRefreshToken;
            cfg["bangumi_token_expire"] = expire > DateTime.MinValue
                ? (long)(expire.ToUniversalTime() - EpochUtc).TotalSeconds : 0;
            SaveConfig(cfg);
            MetaSources.ClearBangumiCache();
        }

        /// <summary>
        /// 启动本机回调监听并生成授权链接。Bangumi 只支持 authorization code，
        /// App ID/Secret 不能单独换 token，必须在浏览器里完成一次用户授权。
        /// </summary>
        public static Dictionary<string, object> StartBangumiOAuth(string appId, string secret, string redirect)
        {
            if (string.IsNullOrEmpty(appId) || string.IsNullOrEmpty(secret))
                return new Dictionary<string, object> { { "err", "请先填写 App ID 和 App Secret" } };

            BangumiAppId = appId; BangumiAppSecret = secret;
            BangumiRedirectUri = string.IsNullOrEmpty(redirect) ? DefaultBangumiRedirect : redirect.Trim();

            StopBangumiOAuth();
            try
            {
                var uri = new Uri(BangumiRedirectUri);
                _oauthListener = new TcpListener(IPAddress.Loopback, uri.Port);
                _oauthListener.Start();
                _oauthState = Guid.NewGuid().ToString("N");
                _oauthRedirect = BangumiRedirectUri;
                _oauthStatus = "waiting";
                _oauthMessage = "等待浏览器授权…";

                var url = "https://bgm.tv/oauth/authorize?response_type=code&client_id="
                        + Uri.EscapeDataString(appId)
                        + "&redirect_uri=" + Uri.EscapeDataString(BangumiRedirectUri)
                        + "&state=" + Uri.EscapeDataString(_oauthState);

                _oauthThread = new Thread(delegate() { OAuthLoop(); });
                _oauthThread.IsBackground = true;
                _oauthThread.Start();
                return new Dictionary<string, object>
                {
                    {"url", url}, {"redirect", BangumiRedirectUri}, {"status", _oauthStatus}
                };
            }
            catch (Exception ex)
            {
                _oauthStatus = "error"; _oauthMessage = "无法启动本地回调：" + ex.Message;
                return new Dictionary<string, object> { { "err", _oauthMessage } };
            }
        }

        public static void StopBangumiOAuth()
        {
            try { if (_oauthListener != null) _oauthListener.Stop(); } catch { }
            _oauthListener = null;
            _oauthThread = null;
        }

        public static Dictionary<string, object> BangumiOAuthStatus()
        {
            return new Dictionary<string, object>
            {
                {"status", _oauthStatus}, {"message", _oauthMessage}, {"redirect", BangumiRedirectUri}
            };
        }

        static void OAuthLoop()
        {
            try
            {
                using (var c = _oauthListener.AcceptTcpClient())
                {
                    var buf = new byte[8192];
                    var sb = new StringBuilder();
                    c.ReceiveTimeout = 15000;
                    int n = c.GetStream().Read(buf, 0, buf.Length);
                    if (n > 0) sb.Append(Encoding.UTF8.GetString(buf, 0, n));
                    var first = sb.ToString().Split(new[] { "\r\n" }, StringSplitOptions.None)[0];
                    var query = first.Length > 0 && first.Contains(" ") ? first.Split(' ')[1] : "";
                    var code = QueryValue(query, "code");
                    var state = QueryValue(query, "state");

                    if (code.Length == 0 || state != _oauthState)
                    {
                        _oauthStatus = "error";
                        _oauthMessage = "回调参数不对（code 缺失或 state 不匹配）";
                        ReplyOAuth(c, false);
                        return;
                    }

                    var token = ExchangeCode(code);
                    if (string.IsNullOrEmpty(Core.GetStr(token, "access_token", "")))
                    {
                        _oauthStatus = "error";
                        _oauthMessage = Core.GetStr(token, "err", "换 token 失败");
                        ReplyOAuth(c, false);
                        return;
                    }

                    var secs = Core.GetInt(token, "expires_in", 604800);
                    UpdateBangumiTokens(Core.GetStr(token, "access_token", ""),
                                        Core.GetStr(token, "refresh_token", ""),
                                        DateTime.Now.AddSeconds(secs));
                    _oauthStatus = "ok";
                    _oauthMessage = "Bangumi 授权完成";
                    ReplyOAuth(c, true);
                }
            }
            catch (Exception ex)
            {
                _oauthStatus = "error"; _oauthMessage = "授权失败：" + ex.Message;
            }
            finally { StopBangumiOAuth(); }
        }

        static Dictionary<string, object> ExchangeCode(string code)
        {
            var body = "grant_type=authorization_code"
                     + "&client_id=" + Uri.EscapeDataString(BangumiAppId)
                     + "&client_secret=" + Uri.EscapeDataString(BangumiAppSecret)
                     + "&code=" + Uri.EscapeDataString(code)
                     + "&redirect_uri=" + Uri.EscapeDataString(BangumiRedirectUri);
            for (int i = 0; i < 2; i++)   // 官方文档提到 token 端点偶发 500，直接重试一次
            {
                var txt = Net.PostForm("https://bgm.tv/oauth/access_token", body, 20000);
                if (!string.IsNullOrEmpty(txt))
                {
                    var d = MiniJson.Parse(txt) as Dictionary<string, object>;
                    if (d != null && Core.GetStr(d, "access_token", "").Length > 0) return d;
                }
            }
            return new Dictionary<string, object> { { "err", "没有拿到 access token，请检查 App ID/Secret 与回调地址" } };
        }

        static string QueryValue(string query, string key)
        {
            foreach (var part in (query ?? "").TrimStart('?').Split('&'))
            {
                var kv = part.Split(new[] { '=' }, 2);
                if (kv.Length == 2 && kv[0] == key) return Uri.UnescapeDataString(kv[1]);
            }
            return "";
        }

        static void ReplyOAuth(TcpClient c, bool ok)
        {
            try
            {
                var html = ok ? "Bangumi 授权完成，可以回到 ComicManager 了。"
                              : "授权失败，可以回到 ComicManager 查看原因。";
                var bytes = Encoding.UTF8.GetBytes("<meta charset=\"utf-8\"><h3>" + html + "</h3>");
                var head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: "
                                                   + bytes.Length + "\r\nConnection: close\r\n\r\n");
                var s = c.GetStream();
                s.Write(head, 0, head.Length); s.Write(bytes, 0, bytes.Length); s.Flush();
            }
            catch { }
        }

        public static Dictionary<string, object> DefaultConfig()
        {
            return new Dictionary<string, object>
            {
                {"sources", new object[0]},
                {"out", ""},
                {"target", "both"},
                {"reading", "auto"},
                {"t2s", "tw2s"},
                {"compress", "store"},
                {"special", "series"},
                {"special_suffix", "番外"},
                {"name_template", "{series} v{vol:02d}"},
                {"name_template_komga", "{series} #{vol3}"},
                {"volume_title_fallback", false},
                {"jobs", 6},
                {"overwrite", false},
                {"drop_junk", true},
                {"keep_label", true},
                {"t2s_label", true},
                {"limit", 0},
                {"mode", "convert"},

                // 刮削页的设置与转换页分开存：两页各自的参数互不干扰
                {"page", "home"},
                {"scrape_sources", new object[] { MetaSources.Bangumi, MetaSources.MangaUpdates }},
                // 数据库优先级：设置里拖动排序的结果。顺序就是「刮削全部 / 自动刮削」挑主库的次序，
                // 也是「外部数据库 id」那排与系列链接的先后（多卷合一时 KMOE 固定排第一）
                {"scrape_db_order", new object[] { MetaSources.Bangumi, MetaSources.MangaUpdates,
                                                   MetaSources.MangaDex, MetaSources.MangaBaka,
                                                   MetaSources.AniList, MetaSources.Mal, MetaSources.Kxx }},
                {"scrape_dirs", new object[0]},
                {"scrape_target", "kavitacustom"},
                {"scrape_backup", false},
                {"scrape_skip_number", true},
                {"scrape_series_json", true},
                {"scrape_cover", true},
                {"scrape_cover_overwrite", false},
                {"scrape_collections", true},
                {"scrape_threads", 3},
                {"scrape_cover_pick", "auto"},
                {"scrape_cover_width", 800},
                {"scrape_fill_missing", true},
                {"scrape_min_score", 100},
                {"scrape_loose_check", false},
                // 搜索 / 匹配时先拿哪个名字去撞：中文名 → 英文名 → 原名（可在设置里手动排序）
                {"scrape_name_order", new List<object> { "chinese", "english", "original" }},
                // 按系列记录「这个源对应哪一条」的人工锁定：{ "bangumi:419814": { "mangadex": {id,title} } }
                {"scrape_pins", new Dictionary<string, object>()},
                {"scrape_keep_old", false},
                {"bangumi_access_token", ""},
                {"bangumi_refresh_token", ""},
                {"bangumi_token_expire", 0},
                {"bangumi_app_id", ""},
                {"bangumi_app_secret", ""},
                {"bangumi_redirect_uri", DefaultBangumiRedirect},
                // 接口地址：留空用官方；网络环境需要镜像时在设置里改
                {"bangumi_api_base", ""},
                {"bangumi_web_base", ""},
                // 语言优先级：抓到的字段按这个顺序挑；zh-Hans / zh-Hant / ja / en
                {"lang_priority", new object[] { "zh-Hans", "zh-Hant", "en" }},
                {"lang_fill_other", true},
                // 其余数据源的地址与凭据
                {"mangabaka_base", ""},
                {"anilist_base", ""},
                {"mal_base", ""},
                {"mal_client_id", ""},
                {"kxx_base", ""},
                {"kxx_cookie", ""},
                {"scrape_rename", false},
                {"rename_template", "{series}/{prefix}{id}"},
                // 重命名：文件夹名 / 文件名各一个模板，三条字符替换规则各一个开关
                {"rename_dir_tpl", "{series}"},
                {"rename_file_tpl", "{prefix}{id}"},
                {"rename_dir_space_on", false},
                {"rename_dir_space", "."},
                {"rename_file_space_on", false},
                {"rename_file_space", "."},
                {"rename_colon_on", false},
                {"rename_colon", "-"},
                {"last_dir", ""},
                // 设置页：日志与配置文件路径（config_path 由 App 启动时写入指针文件）
                {"log_enabled", true},
                {"log_path", ""},
                {"config_path", ""},
            };
        }

        public static Dictionary<string, object> LoadConfig()
        {
            var cfg = DefaultConfig();
            try
            {
                if (ConfigPath != null && File.Exists(ConfigPath))
                {
                    var d = MiniJson.Parse(File.ReadAllText(ConfigPath, Encoding.UTF8)) as Dictionary<string, object>;
                    if (d != null) foreach (var kv in d) cfg[kv.Key] = kv.Value;
                }
            }
            catch { }
            ApplyBangumiAuth(cfg);
            MetaSources.ApplyEndpoints(cfg);
            MetaSources.ApplyLangConfig(cfg);
            MetaSources.ApplyPins(cfg);
            ApplyLogging(cfg);
            cfg["config_path"] = ConfigPath ?? "";
            return cfg;
        }

        /// <summary>最近一次保存失败的原因，给设置页的提示用。</summary>
        public static string LastSaveError = "";

        /// <summary>只把磁盘上的锁定表读出来（设置页整份写回时用它兜住这一项）。</summary>
        static object LoadPinsFromDisk()
        {
            try
            {
                if (ConfigPath != null && File.Exists(ConfigPath))
                {
                    var d = MiniJson.Parse(File.ReadAllText(ConfigPath, Encoding.UTF8)) as Dictionary<string, object>;
                    object v;
                    if (d != null && d.TryGetValue("scrape_pins", out v)) return v;
                }
            }
            catch { }
            return new Dictionary<string, object>();
        }

        /// <summary>
        /// 记 / 删一条「这个源对应哪一条」的锁定。entry 为 null 表示解除。
        /// 单独走一次读改写：这个动作发生在刮削页，而那时设置页里可能还有未保存的改动，
        /// 不能让它顺带把那些改动写成默认值。
        /// </summary>
        public static bool SavePin(string key, string source, MetaSources.PinEntry entry)
        {
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(source)) return false;
            var cfg = LoadConfig();
            object raw;
            var all = new Dictionary<string, object>();
            if (cfg.TryGetValue("scrape_pins", out raw) && raw is Dictionary<string, object>)
                all = (Dictionary<string, object>)raw;

            var inner = new Dictionary<string, object>();
            object cur;
            if (all.TryGetValue(key, out cur) && cur is Dictionary<string, object>)
                inner = (Dictionary<string, object>)cur;

            if (entry == null) inner.Remove(source);
            else
                inner[source] = new Dictionary<string, object>
                {
                    {"id", entry.Id}, {"title", entry.Title}
                };

            if (inner.Count == 0) all.Remove(key);
            else all[key] = inner;
            cfg["scrape_pins"] = all;
            var ok = SaveConfig(cfg);
            MetaSources.ApplyPins(cfg);
            return ok;
        }

        public static bool SaveConfig(Dictionary<string, object> cfg)
        {
            try
            {
                if (ConfigPath == null) return false;
                ApplyBangumiAuth(cfg);
                /* Cookie 先收拢成单行再落盘：粘贴时常常带换行（VLIBSID / VOLSKEY / VOLSESS 各占一行），
                   存进去的换行会在下次拼请求头时变成「头部值里有非法字符」，
                   报出来却是「连接失败」，看不出是 Cookie 的问题。 */
                if (cfg.ContainsKey("kxx_cookie"))
                    cfg["kxx_cookie"] = MetaSources.NormalizeCookie(Core.GetStr(cfg, "kxx_cookie", ""));
                if (cfg.ContainsKey("mal_client_id"))
                    cfg["mal_client_id"] = (Core.GetStr(cfg, "mal_client_id", "") ?? "").Trim();
                /* 设置页只提交它自己认识的那些字段，整份写回时会把「按源锁定」的表抹掉
                   （那张表是刮削页按需增加的，不在设置页的表单里）。
                   发来的配置里没有这一项就沿用磁盘上的，删不掉也冲不掉。 */
                if (!cfg.ContainsKey("scrape_pins")) cfg["scrape_pins"] = LoadPinsFromDisk();
                MetaSources.ApplyEndpoints(cfg);
                MetaSources.ApplyLangConfig(cfg);
                MetaSources.ApplyPins(cfg);
                ApplyLogging(cfg);
                if (cfg.ContainsKey("config_path")) cfg["config_path"] = ConfigPath;
                File.WriteAllText(ConfigPath, MiniJson.Serialize(cfg), new UTF8Encoding(false));
                LastSaveError = "";
                return true;
            }
            catch (Exception ex)
            {
                LastSaveError = ex.Message;
                return false;
            }
        }

        /// <summary>日志开关与路径：保存即生效，不用重启。</summary>
        static void ApplyLogging(Dictionary<string, object> cfg)
        {
            App.LogEnabled = Core.GetBool(cfg, "log_enabled", true);
            var p = Core.GetStr(cfg, "log_path", "").Trim();
            if (p.Length > 0)
            {
                try { p = Environment.ExpandEnvironmentVariables(p); } catch { }
            }
            App.LogPath = p.Length > 0 ? p : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ComicManager.log");
        }

        /// <summary>
        /// 配置文件位置。指针文件固定放在程序目录（config.path），里面写真正的配置文件路径：
        /// 换路径时不用改程序，下次启动先读指针。程序目录不可写时指针写失败，只影响下次启动。
        /// </summary>
        public static string BootstrapPath = "";

        public static void InitConfigPath(string appDir)
        {
            BootstrapPath = Path.Combine(appDir, "config.path");
            ConfigPath = Path.Combine(appDir, "config.json");
            try
            {
                if (!File.Exists(BootstrapPath)) return;
                var p = File.ReadAllText(BootstrapPath, Encoding.UTF8).Trim();
                if (p.Length == 0) return;
                p = Environment.ExpandEnvironmentVariables(p);
                if (!Path.IsPathRooted(p)) p = Path.Combine(appDir, p);
                if (Directory.Exists(p)) p = Path.Combine(p, "config.json");
                ConfigPath = p;
            }
            catch { }
        }

        /// <summary>
        /// 把配置迁到新路径并切换过去。空路径 = 回到程序目录。
        /// 先写新文件再写指针，任何一步失败都保持原来的位置。
        /// </summary>
        public static string MoveConfig(string path)
        {
            var appDir = AppDomain.CurrentDomain.BaseDirectory;
            var target = (path ?? "").Trim();
            if (target.Length == 0) target = Path.Combine(appDir, "config.json");
            try { target = Environment.ExpandEnvironmentVariables(target); } catch { }
            if (Directory.Exists(target)) target = Path.Combine(target, "config.json");
            if (!Path.IsPathRooted(target)) target = Path.Combine(appDir, target);
            if (!target.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) target += ".json";

            try
            {
                var dir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

                var cfg = LoadConfig();
                cfg["config_path"] = target;
                File.WriteAllText(target, MiniJson.Serialize(cfg), new UTF8Encoding(false));

                var pointer = target;
                bool back = string.Equals(Path.GetFullPath(target),
                                          Path.GetFullPath(Path.Combine(appDir, "config.json")),
                                          StringComparison.OrdinalIgnoreCase);
                if (back)
                {
                    try { if (File.Exists(BootstrapPath)) File.Delete(BootstrapPath); } catch { }
                }
                else File.WriteAllText(BootstrapPath, pointer, new UTF8Encoding(false));

                ConfigPath = target;
                return "";
            }
            catch (Exception ex) { return ex.Message; }
        }

        static void Log(string msg, string level)
        {
            lock (Sync)
            {
                Logs.Add(new Dictionary<string, object>
                {
                    {"t", DateTime.Now.ToString("HH:mm:ss")},
                    {"m", msg != null && msg.Length > 400 ? msg.Substring(0, 400) : (msg ?? "")},
                    {"l", level}
                });
                if (Logs.Count > 900) Logs.RemoveRange(0, 300);
            }
        }

        static bool ArchiveTaskRunning()
        {
            lock (Sync) return _running || Scrape.Running;
        }

        static void ResetState()
        {
            lock (Sync)
            {
                _running = true; _phase = "准备中";
                _total = 0; _done = 0; _ok = 0; _err = 0; _skip = 0;
                _current = ""; Logs.Clear();
            }
        }

        static void Bump(string field)
        {
            lock (Sync)
            {
                if (field == "ok") _ok++;
                else if (field == "err") _err++;
                else if (field == "skip") _skip++;
                _done++;
            }
        }

        static void Finish(string phase)
        {
            lock (Sync) { _running = false; _phase = phase; }
        }

        public static Dictionary<string, object> Status()
        {
            lock (Sync)
            {
                return new Dictionary<string, object>
                {
                    {"running", _running}, {"phase", _phase},
                    {"total", _total}, {"done", _done},
                    {"ok", _ok}, {"err", _err}, {"skip", _skip},
                    {"current", _current},
                    {"log", Logs.ToArray()}
                };
            }
        }

        // ---------------------------------------------------------------- 任务
        static void RunConvert(Dictionary<string, object> cfg)
        {
            try
            {
                var hasSelection = cfg.ContainsKey("items");
                Log(hasSelection ? "读取选中系列…" : "扫描源目录…", "i");
                var errors = new List<string>();
                var items = Core.ScanSources(cfg, errors, delegate(string m) { Log(m, "i"); });
                if (hasSelection) items = Core.ApplyOverrides(items, cfg["items"]);
                lock (Sync) { _total = items.Count; _phase = "转换中"; }
                foreach (var e in errors.Take(80)) Log("跳过 " + e, "w");
                if (items.Count == 0) { Finish(hasSelection ? "选中的系列没有可转换的文件" : "没有可转换的文件"); return; }

                int jobs = Math.Max(1, Core.GetInt(cfg, "jobs", 6));
                Log("共 " + items.Count + " 个文件，" + jobs + " 并发", "i");

                int idx = -1;
                var threads = new List<Thread>();
                for (int t = 0; t < jobs; t++)
                {
                    var th = new Thread(delegate()
                    {
                        while (true)
                        {
                            int i = Interlocked.Increment(ref idx);
                            if (i >= items.Count || _stop) break;
                            var it = items[i];
                            try
                            {
                                var r = Core.ConvertOne(it, cfg, null);
                                if (r.Skip) Bump("skip");
                                else if (r.Err != null) { Bump("err"); Log("失败 " + Path.GetFileName(it.Src) + "：" + r.Err, "e"); }
                                else
                                {
                                    Bump("ok");
                                    lock (Sync) { _current = r.Series + " v" + r.Vol; }
                                    Log("成功 " + Path.GetFileName(r.Dst) + "  " + r.Mb + " MB", "i");
                                }
                            }
                            catch (Exception ex)
                            {
                                Bump("err");
                                Log("失败 " + Path.GetFileName(it.Src) + "：" + ex.Message, "e");
                            }
                        }
                    });
                    th.IsBackground = true;
                    threads.Add(th);
                    th.Start();
                }
                foreach (var th in threads) th.Join();

                int ok, er, sk;
                lock (Sync) { ok = _ok; er = _err; sk = _skip; }
                Log("完成：成功 " + ok + "，跳过 " + sk + "，失败 " + er, er == 0 ? "s" : "w");
                Finish(_stop ? "已停止" : "完成");
            }
            catch (Exception ex)
            {
                Log("致命错误：" + ex.Message, "e");
                Finish("出错");
            }
        }

        static void RunRepack(Dictionary<string, object> cfg)
        {
            try
            {
                var files = new List<string>();
                if (cfg.ContainsKey("items"))
                {
                    foreach (var o in Core.ItemList(cfg["items"]))
                    {
                        var path = Core.GetStr(o, "path", "").Trim();
                        if (path.Length > 0 && File.Exists(path)) files.Add(path);
                    }
                }
                else
                {
                    foreach (var s in Core.GetList(cfg, "sources"))
                        if (Directory.Exists(s))
                            files.AddRange(Directory.GetFiles(s, "*.cbz", SearchOption.AllDirectories).OrderBy(x => x));
                }

                lock (Sync) { _total = files.Count; _phase = "互转中"; }
                Log("找到 " + files.Count + " 个 CBZ → 目标 " + Core.GetStr(cfg, "target", "both"), "i");
                if (files.Count == 0) { Finish("没有 CBZ"); return; }

                foreach (var f in files)
                {
                    if (_stop) break;
                    try
                    {
                        var r = Repack.RepackOne(f, cfg);
                        if (r == "skip" || r == "same") { Bump("skip"); continue; }
                        if (r != null) { Bump("err"); Log("失败 " + Path.GetFileName(f) + "：" + r, "e"); continue; }
                        Bump("ok");
                        Log("成功 " + Path.GetFileName(f), "i");
                    }
                    catch (Exception ex)
                    {
                        Bump("err");
                        Log("失败 " + Path.GetFileName(f) + "：" + ex.Message, "e");
                    }
                }
                int ok, er, sk;
                lock (Sync) { ok = _ok; er = _err; sk = _skip; }
                Log("完成：成功 " + ok + "，跳过 " + sk + "，失败 " + er, er == 0 ? "s" : "w");
                Finish(_stop ? "已停止" : "完成");
            }
            catch (Exception ex)
            {
                Log("致命错误：" + ex.Message, "e");
                Finish("出错");
            }
        }

        static Dictionary<string, object> RunPreview(Dictionary<string, object> cfg)
        {
            var errors = new List<string>();
            var mode = Core.GetStr(cfg, "mode", "convert");
            var items = mode == "repack"
                ? Core.ScanRepack(cfg, errors, delegate(string m) { Log(m, "i"); })
                : Core.ScanSources(cfg, errors, delegate(string m) { Log(m, "i"); });
            if (cfg.ContainsKey("items"))
                items = Core.ApplyOverrides(items, cfg["items"]);
            var rows = new List<object>();
            foreach (var it in items)
            {
                var row = new Dictionary<string, object>
                {
                    {"src", Path.GetFileName(it.Src)},
                    {"path", SafeFullPath(it.Src)},
                    {"series", it.Series},
                    {"title", it.Title},
                    {"label", it.Label},
                    {"folder", mode == "repack" ? Core.RepackFolder(it) : Core.SeriesFolder(it, cfg)},
                    {"file", mode == "repack" ? Core.RepackFileName(it, cfg) : Core.BuildFileName(it, cfg)},
                    {"pages", it.Pages},
                    {"vol", it.Vol ?? 0},
                    {"special", it.IsSpecial}
                };
                rows.Add(row);
            }
            return new Dictionary<string, object> { { "rows", rows }, { "errors", errors }, { "mode", mode } };
        }

        static string SafeFullPath(string path)
        {
            try { return Path.GetFullPath(path); } catch { return path ?? ""; }
        }

        static List<object> ItemRows(List<Item> items, Dictionary<string, object> cfg, string mode)
        {
            var rows = new List<object>();
            foreach (var it in items)
            {
                rows.Add(new Dictionary<string, object>
                {
                    {"src", Path.GetFileName(it.Src)},
                    {"path", SafeFullPath(it.Src)},
                    {"series", it.Series},
                    {"title", it.Title},
                    {"label", it.Label},
                    {"folder", mode == "repack" ? Core.RepackFolder(it) : Core.SeriesFolder(it, cfg)},
                    {"file", mode == "repack" ? Core.RepackFileName(it, cfg) : Core.BuildFileName(it, cfg)},
                    {"pages", it.Pages},
                    {"vol", it.Vol ?? 0},
                    {"special", it.IsSpecial}
                });
            }
            return rows;
        }

        // ---------------------------------------------------------------- TCP HTTP
        class Req
        {
            public string Method = "";
            public string Path = "";
            public string Query = "";   // 问号后面那一段（/api/cover?dir=… 要用）
            public string Body = "";
        }

        public static bool Start()
        {
            for (int i = 0; i < 40; i++)
            {
                try
                {
                    _tcp = new TcpListener(IPAddress.Loopback, Port);
                    _tcp.Start();
                    _accept = new Thread(AcceptLoop) { IsBackground = true };
                    _accept.Start();
                    return true;
                }
                catch { Port++; }
            }
            return false;
        }

        public static void Stop()
        {
            _stop = true;
            try { if (_tcp != null) _tcp.Stop(); } catch { }
        }

        static void AcceptLoop()
        {
            while (true)
            {
                TcpClient c;
                try { c = _tcp.AcceptTcpClient(); }
                catch { return; }
                var t = new Thread(delegate() { Serve(c); }) { IsBackground = true };
                t.Start();
            }
        }

        static void Serve(TcpClient client)
        {
            try
            {
                using (client)
                using (var ns = client.GetStream())
                {
                    ns.ReadTimeout = 120000;
                    ns.WriteTimeout = 120000;
                    var req = ReadRequest(ns);
                    if (req == null) return;

                    // 封面是二进制，走不了 Route 的字符串通道，单独在这里出
                    if (req.Method == "GET" && req.Path == "/api/cover")
                    {
                        WriteCover(ns, req);
                        return;
                    }
                    // 在线阅读：按页取 CBZ 里的单张图片
                    if (req.Method == "GET" && req.Path == "/api/read/page")
                    {
                        WriteReaderPage(ns, req);
                        return;
                    }

                    int code; string body, type;
                    Route(req, out code, out body, out type);
                    WriteResponse(ns, code, body, type);
                }
            }
            catch (Exception ex)
            {
                // 单个请求出错不能连累整个服务，但要把原因留在日志里
                Log("请求处理失败：" + ex.Message, "e");
            }
        }

        static Req ReadRequest(NetworkStream ns)
        {
            var buf = new List<byte>(4096);
            var one = new byte[1];
            while (true)
            {
                int n;
                try { n = ns.Read(one, 0, 1); }
                catch { return null; }
                if (n <= 0) return null;
                buf.Add(one[0]);
                int c = buf.Count;
                if (c >= 4 && buf[c - 4] == 13 && buf[c - 3] == 10 && buf[c - 2] == 13 && buf[c - 1] == 10) break;
                if (c > 32768) return null;
            }

            var head = Encoding.UTF8.GetString(buf.ToArray());
            var lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
            var req = new Req();
            var first = lines[0].Split(' ');
            if (first.Length >= 2) { req.Method = first[0].ToUpperInvariant(); req.Path = first[1]; }

            int len = 0;
            for (int i = 1; i < lines.Length; i++)
            {
                var idx = lines[i].IndexOf(':');
                if (idx <= 0) continue;
                if (lines[i].Substring(0, idx).Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                    int.TryParse(lines[i].Substring(idx + 1).Trim(), out len);
            }

            if (len > 0)
            {
                var body = new byte[len];
                int read = 0;
                while (read < len)
                {
                    int n;
                    try { n = ns.Read(body, read, len - read); }
                    catch { break; }
                    if (n <= 0) break;
                    read += n;
                }
                req.Body = Encoding.UTF8.GetString(body, 0, read);
            }

            var q = req.Path.IndexOf('?');
            if (q >= 0)
            {
                req.Query = req.Path.Substring(q);   // 带问号，交给 QueryValue 自己去处理
                req.Path = req.Path.Substring(0, q);
            }
            return req;
        }

        /// <summary>
        /// 系列目录里的封面（刮削时下载下来的 cover.jpg）。
        /// 页面是 http://127.0.0.1 起的，img 直接写 file:/// 会被同源策略挡掉，只能由这里吐字节。
        /// 只认 cover.jpg / .png / .webp 三个名字，不按传入路径随便读文件。
        /// </summary>
        static void WriteCover(NetworkStream ns, Req req)
        {
            try
            {
                /* file=：单册封面 —— 包里第一张图。单本没有 cover.jpg，
                   但每一册的封面本来就在包里，不用另外下载。 */
                var file = QueryValue(req.Query, "file");
                if (!string.IsNullOrEmpty(file)) { WriteFirstPage(ns, file); return; }

                /* cache=：界面点「下载封面」先放进缓存的图（还没写入系列目录）。
                   只认 32 位十六进制令牌，不按任意路径读文件。 */
                var token = QueryValue(req.Query, "cache");
                if (!string.IsNullOrEmpty(token))
                {
                    var cached = Cover.ReadCache(token);
                    if (cached == null) { WriteResponse(ns, 404, "{}", "application/json; charset=utf-8"); return; }
                    var chead = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: image/jpeg"
                        + "\r\nContent-Length: " + cached.Length
                        + "\r\nCache-Control: no-cache\r\nConnection: close\r\n\r\n");
                    ns.Write(chead, 0, chead.Length);
                    ns.Write(cached, 0, cached.Length);
                    ns.Flush();
                    return;
                }

                var dir = QueryValue(req.Query, "dir");
                if (string.IsNullOrEmpty(dir)) { WriteResponse(ns, 404, "{}", "application/json; charset=utf-8"); return; }

                string path = null;
                foreach (var name in new[] { "cover.jpg", "cover.jpeg", "cover.png", "cover.webp" })
                {
                    var p = Path.Combine(dir, name);
                    if (File.Exists(p)) { path = p; break; }
                }
                if (path == null) { WriteResponse(ns, 404, "{}", "application/json; charset=utf-8"); return; }

                var bytes = File.ReadAllBytes(path);
                var type = path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png"
                         : path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) ? "image/webp"
                         : "image/jpeg";
                var head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: " + type
                    + "\r\nContent-Length: " + bytes.Length
                    + "\r\nCache-Control: no-cache\r\nConnection: close\r\n\r\n");
                ns.Write(head, 0, head.Length);
                ns.Write(bytes, 0, bytes.Length);
                ns.Flush();
            }
            catch (Exception ex) { Log("封面试读失败：" + ex.Message, "w"); }
        }

        static bool IsImageName(string name)
        {
            var n = (name ?? "").ToLowerInvariant();
            return n.EndsWith(".jpg") || n.EndsWith(".jpeg") || n.EndsWith(".png")
                || n.EndsWith(".webp") || n.EndsWith(".gif") || n.EndsWith(".bmp")
                || n.EndsWith(".avif");
        }

        /// <summary>
        /// 单册封面 = 包里的第一张图（cbz 的页序就是文件名序，第一张通常就是封面）。
        /// 只读，不改包。只认 .cbz/.zip，别的路径一律不读 —— 这是本地服务，
        /// 但也没理由让它变成任意文件读取器。
        /// </summary>
        static void WriteFirstPage(NetworkStream ns, string file)
        {
            var ext = (Path.GetExtension(file) ?? "").ToLowerInvariant();
            if ((ext != ".cbz" && ext != ".zip") || !File.Exists(file))
            {
                WriteResponse(ns, 404, "{}", "application/json; charset=utf-8");
                return;
            }

            byte[] bytes = null;
            var type = "image/jpeg";
            using (var fs = File.OpenRead(file))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                ZipArchiveEntry hit = null;
                foreach (var e in zip.Entries)
                {
                    var n = e.FullName;
                    if (n.IndexOf("__MACOSX", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    var slash = n.LastIndexOf('/');
                    if (slash >= 0 && n.Substring(slash + 1).StartsWith(".")) continue;   // ._xxx
                    if (!IsImageName(n)) continue;
                    if (hit == null || string.Compare(n, hit.FullName, StringComparison.OrdinalIgnoreCase) < 0)
                        hit = e;
                }
                if (hit == null)
                {
                    WriteResponse(ns, 404, "{}", "application/json; charset=utf-8");
                    return;
                }
                using (var s = hit.Open())
                using (var ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    bytes = ms.ToArray();
                }
                var hn = hit.FullName.ToLowerInvariant();
                type = hn.EndsWith(".png") ? "image/png"
                     : hn.EndsWith(".webp") ? "image/webp"
                     : hn.EndsWith(".gif") ? "image/gif"
                     : hn.EndsWith(".bmp") ? "image/bmp"
                     : hn.EndsWith(".avif") ? "image/avif" : "image/jpeg";
            }

            var head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: " + type
                + "\r\nContent-Length: " + bytes.Length
                + "\r\nCache-Control: no-cache\r\nConnection: close\r\n\r\n");
            ns.Write(head, 0, head.Length);
            ns.Write(bytes, 0, bytes.Length);
            ns.Flush();
        }

        /// <summary>阅读接口只读 .cbz / .zip：先确认路径与扩展名再打开压缩包。</summary>
        static bool ReadableArchivePath(string path, out string full)
        {
            full = "";
            if (string.IsNullOrWhiteSpace(path)) return false;
            try { full = Path.GetFullPath(path.Trim()); } catch { return false; }
            var ext = (Path.GetExtension(full) ?? "").ToLowerInvariant();
            if (ext != ".cbz" && ext != ".zip") return false;
            return File.Exists(full);
        }

        /// <summary>包内可作为阅读页的图片条目，按文件名排序（与首图封面同一套过滤规则）。</summary>
        static List<ZipArchiveEntry> ReaderPageEntries(ZipArchive zip)
        {
            var list = new List<ZipArchiveEntry>();
            foreach (var e in zip.Entries)
            {
                var n = e.FullName;
                if (string.IsNullOrEmpty(n) || n.EndsWith("/")) continue;
                if (n.IndexOf("__MACOSX", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                var slash = n.LastIndexOf('/');
                var name = slash >= 0 ? n.Substring(slash + 1) : n;
                if (name.Length == 0 || name.StartsWith(".")) continue;
                if (!IsImageName(n)) continue;
                list.Add(e);
            }
            list.Sort((a, b) => string.Compare(a.FullName, b.FullName, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        static void WriteReaderPage(NetworkStream ns, Req req)
        {
            try
            {
                var file = QueryValue(req.Query, "path");
                var idx = QueryValue(req.Query, "index");
                string full;
                if (!ReadableArchivePath(file, out full))
                {
                    WriteResponse(ns, 404, "{}", "application/json; charset=utf-8");
                    return;
                }
                int index;
                if (!int.TryParse(idx, out index) || index < 0)
                {
                    WriteResponse(ns, 404, "{}", "application/json; charset=utf-8");
                    return;
                }
                byte[] bytes = null;
                string type = "image/jpeg";
                using (var fs = File.OpenRead(full))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
                {
                    var pages = ReaderPageEntries(zip);
                    if (index >= pages.Count)
                    {
                        WriteResponse(ns, 404, "{}", "application/json; charset=utf-8");
                        return;
                    }
                    var entry = pages[index];
                    using (var st = entry.Open())
                    using (var ms = new MemoryStream())
                    {
                        st.CopyTo(ms);
                        bytes = ms.ToArray();
                    }
                    var ext = Path.GetExtension(entry.FullName).ToLowerInvariant();
                    type = ext == ".png" ? "image/png" : ext == ".webp" ? "image/webp"
                         : ext == ".gif" ? "image/gif" : ext == ".bmp" ? "image/bmp"
                         : ext == ".avif" ? "image/avif" : "image/jpeg";
                }
                var head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: " + type
                    + "\r\nContent-Length: " + bytes.Length
                    + "\r\nCache-Control: private, max-age=300\r\nConnection: close\r\n\r\n");
                ns.Write(head, 0, head.Length);
                ns.Write(bytes, 0, bytes.Length);
                ns.Flush();
            }
            catch (Exception ex) { Log("读取漫画页失败：" + ex.Message, "w"); }
        }

        static void WriteResponse(NetworkStream ns, int code, string body, string type)
        {
            var bytes = Encoding.UTF8.GetBytes(body ?? "");
            var head = "HTTP/1.1 " + code + " " +
                       (code == 200 ? "OK" : code == 404 ? "Not Found" : code == 409 ? "Conflict" : "Error") + "\r\n" +
                       "Content-Type: " + type + "\r\n" +
                       "Content-Length: " + bytes.Length + "\r\n" +
                       "Cache-Control: no-store\r\n" +
                       "Connection: close\r\n\r\n";
            var hb = Encoding.ASCII.GetBytes(head);
            ns.Write(hb, 0, hb.Length);
            ns.Write(bytes, 0, bytes.Length);
            ns.Flush();
        }

        static void Route(Req req, out int code, out string body, out string type)
        {
            code = 200; type = "application/json; charset=utf-8"; body = "{}";

            if (req.Method == "GET" && (req.Path == "/" || req.Path == "/index.html"))
            {
                type = "text/html; charset=utf-8";
                body = Page.Html;
                return;
            }
            if (req.Method == "GET" && req.Path == "/api/status")
            {
                body = MiniJson.Serialize(Status());
                return;
            }
            if (req.Method == "GET" && req.Path == "/api/version")
            {
                body = MiniJson.Serialize(new Dictionary<string, object>
                {
                    {"name", Brand.Name},
                    {"version", Brand.Version},
                    {"tagline", Brand.Tagline},
                    {"author", Brand.Author},
                    {"email", Brand.Email}
                });
                return;
            }
            if (req.Method == "GET" && req.Path == "/api/config")
            {
                body = MiniJson.Serialize(new Dictionary<string, object> { { "cfg", LoadConfig() } });
                return;
            }

            if (req.Method == "GET" && req.Path == "/api/scrape/status")
            {
                body = MiniJson.Serialize(Scrape.Status());
                return;
            }
            if (req.Method == "GET" && req.Path == "/api/scrape/bangumi/auth/status")
            {
                body = MiniJson.Serialize(BangumiOAuthStatus());
                return;
            }
            if (req.Method == "POST")
            {
                var data = MiniJson.Parse(req.Body) as Dictionary<string, object>;
                if (data == null) data = new Dictionary<string, object>();

                if (req.Path == "/api/config")
                {
                    Dictionary<string, object> cfg;
                    if (data.ContainsKey("cfg") && data["cfg"] is Dictionary<string, object>)
                        cfg = (Dictionary<string, object>)data["cfg"];
                    else cfg = data;
                    body = MiniJson.Serialize(new Dictionary<string, object> { { "ok", SaveConfig(cfg) } });
                    return;
                }
                if (req.Path == "/api/pick")
                {
                    // path = 输入框现值：有这个值就先从它所在的目录打开
                    body = MiniJson.Serialize(new Dictionary<string, object>
                    {
                        {"path", PickFolder(Core.GetStr(data, "path", ""))}
                    });
                    return;
                }
                if (req.Path == "/api/pick-config")
                {
                    body = MiniJson.Serialize(new Dictionary<string, object>
                    {
                        {"path", PickSaveFile(Core.GetStr(data, "path", ""))}
                    });
                    return;
                }
                if (req.Path == "/api/config/path")
                {
                    var want = Core.GetStr(data, "path", "");
                    var err = MoveConfig(want);
                    body = MiniJson.Serialize(new Dictionary<string, object>
                    {
                        {"ok", err.Length == 0}, {"path", ConfigPath ?? ""}, {"err", err}
                    });
                    return;
                }
                if (req.Path == "/api/copy")
                {
                    body = MiniJson.Serialize(new Dictionary<string, object>
                    {
                        {"ok", CopyText(Core.GetStr(data, "text", ""))}
                    });
                    return;
                }
                if (req.Path == "/api/preview")
                {
                    body = MiniJson.Serialize(RunPreview(data));
                    return;
                }
                /* 在线阅读：列出 CBZ 的图片页条目（只返回页数与条目名，不吐图片）。 */
                if (req.Path == "/api/read/pages")
                {
                    body = MiniJson.Serialize(Guard(delegate
                    {
                        string full;
                        if (!ReadableArchivePath(Core.GetStr(data, "path", ""), out full))
                            return new Dictionary<string, object> { { "err", "文件不存在或不是 CBZ" } };
                        using (var fs = File.OpenRead(full))
                        using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
                        {
                            var pages = ReaderPageEntries(zip);
                            var entries = new List<object>();
                            foreach (var e in pages) entries.Add(e.FullName);
                            return new Dictionary<string, object>
                            {
                                {"pages", pages.Count}, {"entries", entries.ToArray()},
                                {"file", Path.GetFileName(full)}
                            };
                        }
                    }));
                    return;
                }
                /* 在线阅读：读取该册包内 ComicInfo.xml（以及同目录 series.json，如果有）。 */
                if (req.Path == "/api/read/meta")
                {
                    body = MiniJson.Serialize(Guard(delegate
                    {
                        string full;
                        if (!ReadableArchivePath(Core.GetStr(data, "path", ""), out full))
                            return new Dictionary<string, object> { { "err", "文件不存在或不是 CBZ" } };
                        Metadata meta = null;
                        string rawXml = null;
                        int pages = 0;
                        using (var fs = File.OpenRead(full))
                        using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
                        {
                            pages = ReaderPageEntries(zip).Count;
                            meta = ComicInfo.ReadFromArchive(zip);
                            if (meta != null) rawXml = ComicInfo.ReadRawFromArchive(zip);
                        }
                        Dictionary<string, object> series = null;
                        try
                        {
                            var side = Path.Combine(Path.GetDirectoryName(full) ?? "", "series.json");
                            if (File.Exists(side))
                                series = MiniJson.Parse(File.ReadAllText(side, Encoding.UTF8)) as Dictionary<string, object>;
                        }
                        catch { }
                        return new Dictionary<string, object>
                        {
                            {"file", Path.GetFileName(full)}, {"pages", pages},
                            {"meta", meta == null ? null : Scrape.MetaToJson(meta)},
                            {"xml", rawXml ?? ""}, {"series", series}
                        };
                    }));
                    return;
                }
                /* 转换页扫描源目录：返回按文件列出的「可转换系列」条目（含将被识别与转换的字段）。 */
                if (req.Path == "/api/convert/scan")
                {
                    body = MiniJson.Serialize(Guard(delegate
                    {
                        var cfg = LoadConfig();
                        foreach (var kv in data) if (kv.Key != "items") cfg[kv.Key] = kv.Value;
                        var mode = Core.GetStr(data, "mode", "convert");
                        var errors = new List<string>();
                        var items = mode == "repack"
                            ? Core.ScanRepack(cfg, errors, null)
                            : Core.ScanSources(cfg, errors, null);
                        return new Dictionary<string, object>
                        {
                            {"items", ItemRows(items, cfg, mode).ToArray()},
                            {"errors", errors.ToArray()},
                            {"mode", mode}
                        };
                    }));
                    return;
                }
                /* 转换结果手动编辑后，按当前模板重算未手改的输出文件夹 / 文件名。 */
                if (req.Path == "/api/convert/names")
                {
                    body = MiniJson.Serialize(Guard(delegate
                    {
                        var cfg = LoadConfig();
                        foreach (var kv in data) if (kv.Key != "items") cfg[kv.Key] = kv.Value;
                        var rows = new List<object>();
                        foreach (var o in Core.ItemList(data.ContainsKey("items") ? data["items"] : null))
                        {
                            var it = new Item
                            {
                                Src = Core.GetStr(o, "path", ""),
                                Series = Core.GetStr(o, "series", ""),
                                Title = Core.GetStr(o, "title", ""),
                                Label = Core.GetStr(o, "label", ""),
                                IsSpecial = Core.GetBool(o, "special", false),
                                OutFolder = Core.GetBool(o, "folderEdited", false) ? Core.GetStr(o, "folder", "") : "",
                                OutFile = Core.GetBool(o, "fileEdited", false) ? Core.GetStr(o, "file", "") : ""
                            };
                            int n;
                            if (int.TryParse(Core.GetStr(o, "vol", ""), out n) && n >= 0) it.Vol = n;
                            rows.Add(new Dictionary<string, object>
                            {
                                {"path", it.Src},
                                {"folder", Core.SeriesFolder(it, cfg)},
                                {"file", Core.BuildFileName(it, cfg)}
                            });
                        }
                        return new Dictionary<string, object> { { "rows", rows.ToArray() } };
                    }));
                    return;
                }
                if (req.Path == "/api/start")
                {
                    lock (StartGate)
                    {
                        if (ArchiveTaskRunning()) { code = 409; body = "{\"err\":\"已有转换或刮削写入任务在跑\"}"; return; }
                        var cfg = LoadConfig();
                        object jobItems = null;
                        foreach (var kv in data)
                        {
                            if (kv.Key == "items") { jobItems = kv.Value; continue; }
                            cfg[kv.Key] = kv.Value;
                        }
                        SaveConfig(cfg);
                        /* 选中列表只用于本次任务，不落配置；后台线程按它筛文件 */
                        if (jobItems != null) cfg["items"] = jobItems;
                        var mode = Core.GetStr(cfg, "mode", "convert");
                        _stop = false;
                        ResetState();
                        try
                        {
                            _worker = new Thread(delegate() { if (mode == "repack") RunRepack(cfg); else RunConvert(cfg); });
                            _worker.IsBackground = true;
                            _worker.Start();
                        }
                        catch { Finish("出错"); throw; }
                    }
                    body = "{\"ok\":true}";
                    return;
                }
                if (req.Path == "/api/stop")
                {
                    _stop = true;
                    Log("收到停止指令…", "w");
                    body = "{\"ok\":true}";
                    return;
                }

                // ------------------------------------------------ 刮削
                if (req.Path == "/api/scrape/scan")
                {
                    body = MiniJson.Serialize(Guard(delegate
                    {
                        // 扫描过程写进刮削日志：加了新文件却「没扫出来」时，
                        // 一眼就能看到这次到底扫到几个文件、归成几个系列
                        var dirs = Core.GetList(data, "dirs");
                        Action<string> scanLog = Core.GetBool(data, "log", true)
                            ? (Action<string>)delegate(string m) { Scrape.Log(m, "i"); } : null;
                        var series = Scrape.Scan(Core.GetList(data, "sources"), scanLog,
                                                 dirs.Count > 0 ? dirs : null);
                        var rows = new List<object>();
                        int files = 0;
                        foreach (var s in series) { rows.Add(s.ToJson()); files += s.Files.Count; }
                        return new Dictionary<string, object>
                        {
                            {"series", rows.ToArray()}, {"files", files}
                        };
                    }));
                    return;
                }
                if (req.Path == "/api/kxx/test")
                {
                    body = MiniJson.Serialize(Guard(delegate
                    {
                        var b = MetaSources.NormalizeBase(Core.GetStr(data, "base", ""), "https://kxx.moe");
                        var cookie = MetaSources.NormalizeCookie(Core.GetStr(data, "cookie", ""));
                        if (cookie.Length == 0)
                            return new Dictionary<string, object> { { "ok", false }, { "msg", "还没有填 Cookie" } };

                        // 先请求一次搜索：未登录时会被 302 到 login.php，GetHtml 会直接返回错误原因
                        var html = Net.GetHtml(b + "/list.php?s=" + Uri.EscapeDataString("福音"), 20000, cookie, b + "/");
                        if (string.IsNullOrEmpty(html))
                            return new Dictionary<string, object>
                            {
                                { "ok", false },
                                { "msg", Net.LastError },
                                { "cookies", MetaSources.CookieCount(cookie) },
                                { "names", MetaSources.CookieNames(cookie) }
                            };

                        /* 光验证「能搜到」不够 —— 真正容易出错的是搜索列表与详情页的字段解析
                           （列表是 JS 写进去的，详情页把多个字段塞在同一行）。
                           顺手拉第一条详情，把识别结果回显，用户点一下就知道解析对不对。
                           注意别再用正则从列表 HTML 里抠 /comic/N.htm —— 那只在页面注释里出现过。 */
                        MetaSources.KxxBase = b;
                        MetaSources.KxxCookie = cookie;
                        var cands = MetaSources.Search("福音", new List<string> { MetaSources.Kxx }, null);
                        if (cands == null || cands.Count == 0)
                            return new Dictionary<string, object>
                            {
                                { "ok", true },
                                { "msg", "能访问，但「福音」搜不到条目（Cookie 可能已失效，或列表模板变了）" },
                                { "cookies", MetaSources.CookieCount(cookie) },
                                { "names", MetaSources.CookieNames(cookie) }
                            };

                        var firstId = cands[0].Id;
                        var one = MetaSources.Fetch(MetaSources.Kxx, firstId, null);
                        var bits = new List<string>();
                        if (one != null)
                        {
                            if (!string.IsNullOrEmpty(one.Series)) bits.Add("书名「" + one.Series + "」");
                            if (!string.IsNullOrEmpty(one.Writer)) bits.Add("作者 " + one.Writer);
                            bits.Add("地区 " + (string.IsNullOrEmpty(one.Region) ? "未识别" : one.Region));
                            bits.Add("状态 " + (string.IsNullOrEmpty(one.Status) ? "未识别" : one.Status));
                            bits.Add("年份 " + (string.IsNullOrEmpty(one.Year) ? "未识别" : one.Year));
                            bits.Add("分类 " + (string.IsNullOrEmpty(one.Genre) ? "未识别" : one.Genre));
                            bits.Add("简介 " + (string.IsNullOrEmpty(one.Summary) ? "站点这页不提供" : "已抓到"));
                        }
                        var msg = "已登录，搜索命中 " + cands.Count + " 条；第一条 #" + firstId + " 解析："
                                + (bits.Count > 0 ? string.Join("，", bits.ToArray()) : "取不到");
                        return new Dictionary<string, object>
                        {
                            { "ok", true }, { "msg", msg },
                            { "cookies", MetaSources.CookieCount(cookie) },
                            { "names", MetaSources.CookieNames(cookie) }
                        };
                    }));
                    return;
                }
                if (req.Path == "/api/scrape/bangumi/auth/start")
                {
                    body = MiniJson.Serialize(Guard(delegate
                    {
                        return StartBangumiOAuth(Core.GetStr(data, "appId", ""),
                                                 Core.GetStr(data, "appSecret", ""),
                                                 Core.GetStr(data, "redirect", ""));
                    }));
                    return;
                }
                if (req.Path == "/api/scrape/bangumi/auth/cancel")
                {
                    StopBangumiOAuth();
                    _oauthStatus = "idle"; _oauthMessage = "";
                    body = "{\"ok\":true}";
                    return;
                }
                /* 锁定 / 解锁：只写系列目录里的 .locked 标记，不动书。
                   锁定的含义见 ScrapeSeries.Locked —— 只禁止「自动刮削」，手动写入照旧。 */
                if (req.Path == "/api/scrape/lock")
                {
                    body = MiniJson.Serialize(Guard(delegate
                    {
                        var dirs = new List<string>();
                        var arr = data.ContainsKey("dirs") ? data["dirs"] as object[] : null;
                        if (arr != null)
                            foreach (var o in arr)
                            {
                                var one = (o as string ?? "").Trim();
                                if (one.Length > 0) dirs.Add(one);
                            }
                        var single = (Core.GetStr(data, "dir", "") ?? "").Trim();
                        if (dirs.Count == 0 && single.Length > 0) dirs.Add(single);
                        var locked = Core.GetBool(data, "locked", false);
                        var n = Scrape.SetLocked(dirs, locked, delegate(string m) { Scrape.Log(m, "w"); });
                        return new Dictionary<string, object>
                        {
                            {"ok", true}, {"locked", locked}, {"count", n},
                            {"dirs", dirs.ToArray()}
                        };
                    }));
                    return;
                }

                /* 多卷合一：只把这个开关写进系列目录的 series.json，不动包（不用重打包）。
                   ComicInfo 里的 <MultiVolume> 要等下一次「应用」才落盘，但侧车优先级更高，
                   所以开关从这一下起就生效 —— 换系列、重启、重扫都还在。 */
                if (req.Path == "/api/scrape/multi")
                {
                    body = MiniJson.Serialize(Guard(delegate
                    {
                        var dir = (Core.GetStr(data, "dir", "") ?? "").Trim();
                        var on = Core.GetBool(data, "on", false);
                        if (dir.Length == 0 || !Directory.Exists(dir))
                            return new Dictionary<string, object> { { "ok", false }, { "err", "目录不存在" } };
                        var path = Path.Combine(dir, SeriesJson.FileName);
                        var o = new Dictionary<string, object>();
                        try
                        {
                            if (File.Exists(path))
                            {
                                var old = MiniJson.Parse(File.ReadAllText(path, Encoding.UTF8)) as Dictionary<string, object>;
                                if (old != null) o = old;
                            }
                        }
                        catch { }
                        if (on) o["multiVolume"] = "true";
                        else o.Remove("multiVolume");
                        try
                        {
                            File.WriteAllText(path, MiniJson.Serialize(o), new UTF8Encoding(false));
                        }
                        catch (Exception ex)
                        {
                            return new Dictionary<string, object> { { "ok", false }, { "err", ex.Message } };
                        }
                        return new Dictionary<string, object> { { "ok", true }, { "on", on }, { "path", path } };
                    }));
                    return;
                }

                if (req.Path == "/api/scrape/search")
                {
                    body = MiniJson.Serialize(Guard(delegate
                    {
                        var term = Core.GetStr(data, "term", "");
                        // 贴进搜索框的站点链接直接定位条目，不受数据库勾选影响
                        if (MetaSources.LooksLikeUrl(term))
                        {
                            var direct = MetaSources.SearchUrl(term, delegate(string m) { Scrape.Log(m, "w"); });
                            var directRows = new List<object>();
                            foreach (var c in direct) directRows.Add(Scrape.CandidateToJson(c));
                            return new Dictionary<string, object> { { "candidates", directRows.ToArray() } };
                        }
                        // 2.1.3：搜索结果只出 Bangumi 的条目。别的数据库照旧参与「补空」，
                        // 但不再往候选列表里塞它们的同名条目 —— 多源混排时排序不可控，
                        // 用户实际只想从 Bangumi 里挑一条。想直取别家条目就贴链接。
                        /* source 指定了就只查这一个库：外部 id 那一栏的「抓取」是单库动作，
                           把七个库的结果混在一起，用户点哪一行都得到同一批候选，分不清是谁的。 */
                        var only = (Core.GetStr(data, "source", "") ?? "").Trim();
                        var searchOnly = only.Length > 0 ? new List<string> { only }
                                                         : new List<string> { MetaSources.Bangumi };
                        var list = MetaSources.Search(term, searchOnly, delegate(string m) { Scrape.Log(m, "w"); });
                        var rows = new List<object>();
                        foreach (var c in list) rows.Add(Scrape.CandidateToJson(c));
                        return new Dictionary<string, object> { { "candidates", rows.ToArray() } };
                    }));
                    return;
                }
                /* 外部 id 那一栏的「预览」：按 id / 链接取回那一条，把**站上的标题**回给页面。
                   目的只有一个 —— 让人一眼确认这个 id 是不是要的那本书。
                   不去抓整页 HTML 的 <title>：有的源是 JSON 接口（AniList / MangaBaka），
                   而 Fetch 解析出来的书名本来就是站点标题，还顺手把 id 规范化了。 */
                if (req.Path == "/api/scrape/title")
                {
                    body = MiniJson.Serialize(Guard(delegate
                    {
                        var src = (Core.GetStr(data, "source", "") ?? "").Trim();
                        var term = (Core.GetStr(data, "term", "") ?? "").Trim();
                        if (src.Length == 0) return new Dictionary<string, object> { { "ok", false }, { "msg", "没说查哪个库" } };
                        if (term.Length == 0) return new Dictionary<string, object> { { "ok", false }, { "msg", "先填 id 或链接" } };

                        var id = term;
                        if (MetaSources.LooksLikeUrl(term))
                        {
                            var one = MetaSources.SearchUrl(term, null).FirstOrDefault();
                            if (one == null) return new Dictionary<string, object> { { "ok", false }, { "msg", "这个链接没有返回条目" } };
                            id = one.Id; src = one.Source;   // 贴的是别家的链接就以它为准
                        }
                        else id = MetaSources.NormalizeId(src, term);

                        var m = MetaSources.Fetch(src, id, null);
                        if (m == null) return new Dictionary<string, object> { { "ok", false }, { "msg", "取不到条目，检查 id 或链接" } };
                        /* 回填的 id 用「这个库真正认的写法」，不是用户粘进来的那串。
                           MangaUpdates 的 API 数字 id 打不开站点（站点认短码 anfwmqg），
                           以前把数字写回输入框，之后就再也点不开了。 */
                        var canon = id;
                        switch (src)
                        {
                            case MetaSources.Bangumi: if (!string.IsNullOrEmpty(m.BangumiId)) canon = m.BangumiId; break;
                            case MetaSources.MangaUpdates: if (!string.IsNullOrEmpty(m.MangaUpdatesId)) canon = m.MangaUpdatesId; break;
                            case MetaSources.MangaDex: if (!string.IsNullOrEmpty(m.MangaDexId)) canon = m.MangaDexId; break;
                            case MetaSources.MangaBaka: if (!string.IsNullOrEmpty(m.MangaBakaId)) canon = m.MangaBakaId; break;
                            case MetaSources.AniList: if (!string.IsNullOrEmpty(m.AniListId)) canon = m.AniListId; break;
                            case MetaSources.Mal: if (!string.IsNullOrEmpty(m.MalId)) canon = m.MalId; break;
                            case MetaSources.Kxx: if (!string.IsNullOrEmpty(m.KxxId)) canon = m.KxxId; break;
                        }
                        return new Dictionary<string, object>
                        {
                            { "ok", true }, { "title", m.Series ?? "" }, { "id", canon },
                            { "source", src }, { "url", MetaSources.EntryUrl(src, canon) },
                            { "year", m.Year ?? "" }, { "writer", m.Writer ?? "" }
                        };
                    }));
                    return;
                }

                /* 多卷合一（KMOE 为主）用：从一个 Bangumi 条目出发，把「关联条目」里的书籍
                   连同它自己排成 1..N 卷，带标题 / 条目页 / ISBN。只读，不写任何东西。 */
                if (req.Path == "/api/scrape/volumes")
                {
                    body = MiniJson.Serialize(Guard(delegate
                    {
                        var src = Core.GetStr(data, "source", "bangumi");
                        var id = MetaSources.NormalizeId(src, Core.GetStr(data, "id", ""));
                        var name = Core.GetStr(data, "name", "");
                        var take = Core.GetInt(data, "take", 0);
                        if (src != MetaSources.Bangumi || id.Length == 0)
                            return new Dictionary<string, object> { { "ok", false }, { "msg", "只支持 Bangumi 条目 id" } };

                        var trace = new List<string>();
                        var vols = MetaSources.RelatedVolumes(id, name, take, trace.Add, Core.GetStr(data, "series", ""));
                        var rows = new List<object>();
                        foreach (var v in vols)
                            rows.Add(new Dictionary<string, object>
                            {
                                { "volume", v.Volume }, { "title", v.Title },
                                { "url", v.Url }, { "gtin", v.Gtin }, { "date", v.Date }, { "summary", v.Summary }
                            });
                        return new Dictionary<string, object>
                        {
                            { "ok", rows.Count > 0 }, { "items", rows.ToArray() }, { "count", rows.Count }, { "trace", trace.ToArray() }
                        };
                    }));
                    return;
                }

                if (req.Path == "/api/scrape/fetch-volume-link")
                {
                    body = MiniJson.Serialize(Guard(delegate
                    {
                        var v = MetaSources.FetchBangumiVolumeLink(Core.GetStr(data, "link", "").Trim());
                        return new Dictionary<string, object> { {"title", v.Title}, {"gtin", v.Gtin},
                            {"summary", v.Summary}, {"date", v.Date} };
                    }));
                    return;
                }
                /* 按系列元数据里记下的封面链接重新下载 cover.jpg：
                   图片语言按设置里的封面语言（从保存的各语言链接里挑），尺寸按设置里的封面宽度。 */
                if (req.Path == "/api/scrape/fetch-cover")
                {
                    body = MiniJson.Serialize(Guard(delegate
                    {
                        var dir = (Core.GetStr(data, "dir", "") ?? "").Trim();
                        if (dir.Length == 0 || !Directory.Exists(dir))
                            return new Dictionary<string, object> { { "err", "系列目录不存在" } };
                        var pick = Core.GetStr(data, "coverPick", "auto");
                        var width = Core.GetInt(data, "coverWidth", 800);
                        var input = (Core.GetStr(data, "link", "") ?? "").Trim();

                        var meta = new Metadata();
                        try { SeriesJson.ReadExternalIds(dir, meta, true); } catch { }
                        /* 页面把当前草稿里的封面候选一起带过来（只在输入框仍等于草稿里的
                           coverUrl 时带）：草稿比 series.json 新，有草稿就以草稿为准，
                           这样语言设置同样能在这里挑中对应语言的封面链接。 */
                        var draftCover = (Core.GetStr(data, "coverUrl", "") ?? "").Trim();
                        if (draftCover.Length > 0)
                        {
                            meta.CoverUrl = draftCover;
                            meta.CoverUrls = Core.GetStr(data, "coverUrls", meta.CoverUrls);
                            meta.CoverUrlZh = Core.GetStr(data, "coverUrlZh", meta.CoverUrlZh);
                            meta.CoverUrlOriginal = Core.GetStr(data, "coverUrlOriginal", meta.CoverUrlOriginal);
                        }
                        var links = ComicInfo.SplitWebLinks(input)
                            .Where(x => x.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                                     || x.StartsWith("https://", StringComparison.OrdinalIgnoreCase)).ToList();

                        string url = "";
                        bool custom = false;
                        if (links.Count > 0)
                        {
                            var first = links[0];
                            if (!string.IsNullOrEmpty(meta.CoverUrl) &&
                                string.Equals(first, meta.CoverUrl, StringComparison.OrdinalIgnoreCase))
                            {
                                url = MetaWriter.PickCover(meta, pick);
                                if (string.IsNullOrEmpty(url)) url = first;
                            }
                            else
                            {
                                url = first;
                                custom = true;
                            }
                        }
                        else
                        {
                            url = MetaWriter.PickCover(meta, pick);
                        }
                        if (string.IsNullOrEmpty(url))
                            return new Dictionary<string, object> { { "err", "没有可用的封面链接" } };

                        var bytes = Cover.Fetch(url, width);
                        if (bytes == null || bytes.Length == 0)
                            return new Dictionary<string, object> { { "err", "封面下载失败：" + Net.LastError } };

                        /* 只放进缓存并返回令牌：不写系列目录的 cover.jpg，也不改 series.json。
                           界面先用它做预览；等用户点「仅写入系列元数据 / 应用全部」，
                           写入任务带着 coverCache 令牌，再真正创建 / 替换 cover.jpg。 */
                        var token = Cover.SaveCache(bytes);
                        return new Dictionary<string, object>
                        {
                            {"ok", true}, {"url", url}, {"bytes", bytes.Length},
                            {"cache", token}, {"custom", custom}
                        };
                    }));
                    return;
                }
                if (req.Path == "/api/scrape/fetch")
                {
                    body = MiniJson.Serialize(Guard(delegate
                    {
                        var src = Core.GetStr(data, "source", "");
                        var id = Core.GetStr(data, "id", "");
                        // 手填的可能是整条网址（或复制时带了标题）：先收成纯 id 再请求
                        id = MetaSources.NormalizeId(src, id);
                        var term = Core.GetStr(data, "term", "");
                        var srcs = Core.GetList(data, "sources");
                        var trace = new List<string>();
                        var log = new Action<string>(m => { lock (trace) trace.Add(m); });

                        // 页面把「系列里已记下的外部 id」一起送过来：有 id 的源直接按 id 取，
                        // 不再拿标题去搜（标题搜不到 / 撞名时才需要人工锁定）
                        var known = new Dictionary<string, string>();
                        object rawIds;
                        if (data.TryGetValue("ids", out rawIds))
                        {
                            var o = rawIds as Dictionary<string, object>;
                            if (o != null)
                                foreach (var kv in o)
                                {
                                    var v = (kv.Value as string ?? "").Trim();
                                    if (v.Length > 0) known[kv.Key] = v;
                                }
                        }

                        Metadata meta;
                        if (Core.GetBool(data, "fillMissing", false))
                            meta = MetaSources.FetchMerged(src, id, term, srcs, log,
                                                           !Core.GetBool(data, "looseCheck", false),
                                                           Core.GetInt(data, "minScore", MetaSources.MatchScore),
                                                           known,
                                                           Core.GetStr(data, "kmoeName", ""));
                        else
                            meta = MetaSources.Fetch(src, id, log);

                        if (meta == null)
                        {
                            log("未命中\t" + MetaSources.LabelOf(src) + " #" + id + "：未返回详情");
                            return new Dictionary<string, object> { { "err", "这个来源没有返回详情" }, { "trace", trace.ToArray() } };
                        }

                        /* 手填 id 的最后一道检查：这个 id 取回来的书名，和系列名是不是同一本。
                           实测把 EVA 本体的 MangaDex id 填进「四格新世紀」，数据照样被抓了进来 ——
                           错一个数字，后面所有字段都跟着错，而日志只写「补了 N 项」。
                           只在单库直取时查（合并模式下 Series 来自主库，比的是主库名，没有意义）。 */
                        var checkName = (Core.GetStr(data, "checkName", "") ?? "").Trim();
                        if (checkName.Length > 0 && !Core.GetBool(data, "fillMissing", false)
                            && !Core.GetBool(data, "force", false))
                        {
                            var sc = MetaSources.BestTitleScore(checkName, meta);
                            var need = Core.GetInt(data, "minScore", MetaSources.MatchScore) / 100.0;
                            if (sc + 0.001 < need)
                                return new Dictionary<string, object>
                                {
                                    { "needConfirm", true },
                                    { "title", meta.Series ?? "" },
                                    { "score", Math.Round(sc * 100) },
                                    { "msg", "这个 id 取回的是《" + (meta.Series ?? "") + "》，与《"
                                             + checkName + "》只有 " + Math.Round(sc * 100) + "% 相似" }
                                };
                        }

                        if (!Core.GetBool(data, "fillMissing", false))
                            MetaSources.LogScrapeSource(log, src, id, meta, "按条目 ID 读取");
                        var res = new Dictionary<string, object> { { "meta", Scrape.MetaToJson(meta) } };

                        if (Core.GetBool(data, "volumes", false))
                        {
                            var bid = src == MetaSources.Bangumi ? id : meta.BangumiId;
                            if (string.IsNullOrEmpty(bid)) known.TryGetValue(MetaSources.Bangumi, out bid);
                            bid = MetaSources.NormalizeId(MetaSources.Bangumi, bid);
                            var vols = MetaSources.FetchVolumeIsbns(MetaSources.Bangumi, bid, log, meta.Count);
                            var list = new List<object>();
                            foreach (var v in vols)
                                list.Add(new Dictionary<string, object>
                                {
                                    {"volume", v.Volume}, {"gtin", v.Gtin}, {"url", v.Url}, {"date", v.Date}, {"summary", v.Summary},
                                    {"title", Scrape.CleanTitle(v.Title, meta.Series, meta.SeriesOriginal,
                                        meta.SeriesChinese, meta.SeriesEnglish, meta.KmoeName, meta.LocalizedSeries)}
                                });
                            res["volumes"] = list.ToArray();
                        }
                        res["trace"] = trace.ToArray();
                        return res;
                    }));
                    return;
                }

                // 「按源锁定」接口已撤：页面上换成「外部数据库 id」框，同一个用途，
                // 而且 id 会写进 XML / series.json，跨次、跨重扫都还在。
                // 旧的 scrape_pins 表不再读取，留着只是不让老配置里那段 JSON 报错。

                // 「获取额外数据库 id」：对选中的、已经刮过的系列，拿原名 / 英文名去
                // AniList / MAL / MangaBaka 反查 id，然后只把 id 补进包内 XML（别的字段不动）。
                if (req.Path == "/api/scrape/extraids")
                {
                    body = MiniJson.Serialize(Guard(delegate
                    {
                        var apply = Core.GetBool(data, "apply", false);
                        // 分隔符跟着目标服务器走：Kavita 只按逗号认外部 id，Komga 只按空格认链接
                        var target = Core.GetStr(data, "target", "kavitacustom");
                        var webSep = MetaOptions.Preset(target).WebSep;
                        var rows = new List<object>();
                        int ok = 0, none = 0, failed = 0;

                        var arr = data.ContainsKey("items") ? data["items"] as object[] : null;
                        if (arr != null)
                        {
                            foreach (var o in arr)
                            {
                                var d = o as Dictionary<string, object>;
                                if (d == null) continue;
                                var dir = Core.GetStr(d, "dir", "");
                                if (dir.Length == 0) continue;

                                var terms = Core.GetList(d, "terms");
                                var r = MetaSources.FindExternalIds(terms,
                                    delegate(string msg) { Scrape.Log(msg, "i"); });

                                var row = new Dictionary<string, object>
                                {
                                    {"dir", dir}, {"matched", r.Matched},
                                    {"score", Math.Round(r.Score, 3)},
                                    {"ids", r.Describe()},
                                    {"aniList", r.AniListId}, {"mal", r.MalId},
                                    {"mangaBaka", r.MangaBakaId},
                                    {"missing", string.Join("、", r.Missed.ToArray())},
                                    {"wrote", 0}, {"err", ""}
                                };

                                if (!r.Any) none++;
                                else if (!apply) ok++;
                                else
                                {
                                    var ids = new Metadata();
                                    r.ApplyTo(ids);
                                    int wrote = 0;
                                    var errs = new List<string>();
                                    try
                                    {
                                        foreach (var f in Directory.GetFiles(dir, "*.cbz", SearchOption.TopDirectoryOnly))
                                        {
                                            bool changed; string e2;
                                            if (!ComicInfo.PatchExternalIds(f, ids, webSep, out changed, out e2))
                                            { errs.Add(Path.GetFileName(f) + "：" + e2); continue; }
                                            if (changed) wrote++;
                                        }
                                    }
                                    catch (Exception ex) { errs.Add(ex.Message); }

                                    // series.json 的 webLinks 一起补：侧车不更新的话，
                                    // Kavita 重扫后「外部元数据」还是旧的，包内 XML 和侧车就对不上了
                                    if (target == "kavitacustom")
                                    {
                                        var sjAdded = SeriesJson.MergeWebLinks(
                                            Path.Combine(dir, SeriesJson.FileName), ids);
                                        if (sjAdded > 0)
                                            Scrape.Log("series.json 链接已更新（+" + sjAdded + "）："
                                                + Path.GetFileName(dir), "i");
                                    }

                                    row["wrote"] = wrote;
                                    if (errs.Count > 0)
                                    {
                                        row["err"] = string.Join("；", errs.Take(3).ToArray());
                                        failed++;
                                    }
                                    else
                                    {
                                        ok++;
                                        Scrape.Log("已写入外部 id：" + Path.GetFileName(dir)
                                            + "（" + wrote + " 本）" + r.Describe(), "i");
                                    }
                                }
                                rows.Add(row);
                            }
                        }

                        return new Dictionary<string, object>
                        {
                            {"items", rows.ToArray()},
                            {"ok", ok}, {"none", none}, {"failed", failed}
                        };
                    }));
                    return;
                }

                /* 页面算出来的结论（某次单库补充具体补了哪几项）也要进同一份日志 ——
                   日志框只读后端的 Scrape.Logs，前端自己 toast 完就没了。 */
                if (req.Path == "/api/log")
                {
                    var msg = (Core.GetStr(data, "msg", "") ?? "").Trim();
                    if (msg.Length > 0) Scrape.Log(msg, "i");
                    Scrape.LogReport(Core.GetList(data, "lines"));
                    body = MiniJson.Serialize(new Dictionary<string, object> { { "ok", true } });
                    return;
                }

                if (req.Path == "/api/reveal")
                {
                    var path = Core.GetStr(data, "path", "");
                    body = MiniJson.Serialize(new Dictionary<string, object> { { "ok", Reveal(path) } });
                    return;
                }
                /* 用默认浏览器打开一条链接：外部数据库 id 那一栏 Ctrl+点击库名时用。
                   只放行 http/https —— 这个接口能把任意字符串交给 ShellExecute，
                   不做限制等于给了页面一个「运行任意命令」的口子。 */
                if (req.Path == "/api/open-url")
                {
                    var url = (Core.GetStr(data, "url", "") ?? "").Trim();
                    bool ok = false;
                    Uri u;
                    if (Uri.TryCreate(url, UriKind.Absolute, out u)
                        && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
                    {
                        try
                        {
                            System.Diagnostics.Process.Start(url);
                            ok = true;
                        }
                        catch (Exception ex) { App.Dump("打开链接失败 " + url + "：" + ex.Message); }
                    }
                    body = MiniJson.Serialize(new Dictionary<string, object> { { "ok", ok } });
                    return;
                }
                if (req.Path == "/api/scrape/preview")
                {
                    body = MiniJson.Serialize(Guard(delegate
                    {
                        var meta = Scrape.MetaFromJson(data.ContainsKey("meta")
                            ? data["meta"] as Dictionary<string, object> : null);
                        // 拆卷号 / 番外小数号不再由界面给：按目标服务器套预设值
                        // 刮削页三档：Kavita Custom / Kavita（原版）/ Komga，缺省按 Kavita Custom
                        var opt = MetaOptions.Preset(Core.GetStr(data, "target", "kavitacustom"));
                        opt.WriteSeriesGroup = Core.GetBool(data, "collections", true);
                        // 「不写 Number」：Kavita 系档位的界面开关，只作用于普通类型
                        opt.SkipNumber = Core.GetBool(data, "skipNumber", false);
                        opt.PreserveValues = Core.GetBool(data, "restore", false);
                        if (Core.GetBool(data, "manual", false))
                        {
                            opt.FillMissingNumbers = false;
                            opt.ManualEdit = true;
                        }
                        int pages = Core.GetInt(data, "pageCount", 0);
                        int total = Core.GetInt(data, "totalIssues", 0);
                        // 回传的号 / 系列名用按档位收拾过的：界面拿它对齐表单与预览，
                        // 不能给原始值（否则「不写 Number」开着时表单和 XML 对不上）
                        var shown = meta.Clone();
                        if (!opt.PreserveValues) ComicInfo.Normalize(shown, opt);
                        var xml = Scrape.PreviewXml(meta, opt, pages);
                        if (Core.GetBool(data, "seriesOnly", false) && !opt.PreserveValues)
                            xml = MetaWriter.PreviewSeriesXml(Core.GetStr(data, "filePath", ""), xml);
                        return new Dictionary<string, object>
                        {
                            {"xml", xml},
                            {"seriesJson", Scrape.PreviewSeriesJson(data.TryGetValue("seriesMeta", out var seriesData)
                                ? Scrape.MetaFromJson(seriesData as Dictionary<string, object>) : meta, total,
                                Core.GetStr(data, "target", "kavitacustom"))},
                            {"number", shown.Number}, {"volume", shown.Volume}, {"series", shown.Series}
                        };
                    }));
                    return;
                }
                if (req.Path == "/api/scrape/write")
                {
                    if (ArchiveTaskRunning()) { code = 409; body = "{\"err\":\"已有转换或刮削写入任务在跑\"}"; return; }

                    body = MiniJson.Serialize(Guard(delegate
                    {
                        var target = Core.GetStr(data, "target", "kavitacustom");
                        var metaOpt = MetaOptions.Preset(target);
                        // 生成收藏：Kavita 靠 SeriesGroup 自动建 Collections，关掉就不写这个标签
                        metaOpt.WriteSeriesGroup = Core.GetBool(data, "collections", true);
                        // 「不写 Number」：Kavita 系档位的界面开关，只作用于普通类型
                        metaOpt.SkipNumber = Core.GetBool(data, "skipNumber", false);
                        var opt = new MetaWriter.Options
                        {
                            // series.json 固定写（Kavita Custom 的系列数据全靠它），界面不再给开关
                            WriteSeriesJson = true,
                            Backup = Core.GetBool(data, "backup", false),
                            WriteCover = Core.GetBool(data, "cover", true),
                            OverwriteCover = Core.GetBool(data, "coverOverwrite", false),
                            CoverPick = Core.GetStr(data, "coverPick", "auto"),
                            CoverMaxWidth = Core.GetInt(data, "coverWidth", 800),
                            // 外部 id 自动补：默认开，前端不再提供单独按钮
                            WriteExternalIds = Core.GetBool(data, "extraIds", true),
                            KeepOriginal = true,      // 固定保留最原始那份，不给界面关
                            // 拆卷号 / 番外小数号：按目标服务器套预设值，不再由界面传
                            Meta = metaOpt
                        };

                        var jobs = new List<ScrapeJob>();
                        var arr = data.ContainsKey("jobs") ? data["jobs"] as object[] : null;
                        if (arr != null)
                        {
                            foreach (var o in arr)
                            {
                                var d = o as Dictionary<string, object>;
                                if (d == null) continue;
                                var job = new ScrapeJob
                                {
                                    Dir = Core.GetStr(d, "dir", ""),
                                    Series = Core.GetStr(d, "series", ""),
                                    TotalIssues = Core.GetInt(d, "totalIssues", 0),
                                    Restore = Core.GetBool(d, "restore", false),
                                    SeriesAssets = Core.GetBool(d, "seriesAssets", true),
                                    SeriesOnly = Core.GetBool(d, "seriesOnly", false) && !Core.GetBool(d, "restore", false),
                                    Partial = Core.GetBool(d, "partial", false),
                                    CoverCache = (Core.GetStr(d, "coverCache", "") ?? "").Trim(),
                                    Meta = Scrape.MetaFromJson(d.ContainsKey("meta")
                                        ? d["meta"] as Dictionary<string, object> : null)
                                };
                                var files = d.ContainsKey("files") ? d["files"] as object[] : null;
                                if (files != null)
                                {
                                    foreach (var fo in files)
                                    {
                                        var fd = fo as Dictionary<string, object>;
                                        if (fd == null) continue;
                                        var path = Core.GetStr(fd, "path", "");
                                        if (path.Length == 0) continue;
                                        job.Files.Add(new ScrapeWriteFile
                                        {
                                            Path = path,
                                            Volume = Core.GetStr(fd, "volume", ""), Number = Core.GetStr(fd, "number", ""),
                                            Title = Core.GetStr(fd, "title", ""), Format = Core.GetStr(fd, "format", ""),
                                            Gtin = Core.GetStr(fd, "gtin", ""), Web = Core.GetStr(fd, "web", "").Trim(),
                                            Summary = Core.GetStr(fd, "summary", "").Trim(),
                                            SummaryOverride = Core.GetBool(fd, "summaryOverride", false),
                                            Year = Core.GetStr(fd, "year", "").Trim(), Month = Core.GetStr(fd, "month", "").Trim(),
                                            Day = Core.GetStr(fd, "day", "").Trim(),
                                            DateOverride = Core.GetBool(fd, "dateOverride", false),
                                            Manual = Core.GetBool(fd, "manual", false),
                                            SeriesOnly = Core.GetBool(fd, "seriesOnly", false)
                                        });
                                    }
                                }
                                if (job.Files.Count > 0)
                                {
                                    // 外部 id 收成纯 id 再落盘：手填时常常粘的是整条网址，
                                    // 原样写进 <MangaDexId> 就再也认不出来了
                                    MetaSources.CleanIds(job.Meta);
                                    jobs.Add(job);
                                }
                            }
                        }

                        if (jobs.Count == 0) return new Dictionary<string, object> { { "err", "没有可写入的系列" } };
                        // 写入并发只保底为 1，不设上限（真正启动的线程数会被系列数夹住，见 Scrape.RunWrite）
                        int threads = Math.Max(1, Core.GetInt(data, "threads", 3));
                        lock (StartGate)
                        {
                            if (ArchiveTaskRunning()) return new Dictionary<string, object> { { "err", "已有转换或刮削写入任务在跑" } };
                            Scrape.StartWrite(jobs, opt, threads);
                        }
                        return new Dictionary<string, object> { { "ok", true }, { "count", jobs.Count } };
                    }));
                    return;
                }
                if (req.Path == "/api/scrape/original")
                {
                    body = MiniJson.Serialize(Guard(delegate
                    {
                        var dir = Core.GetStr(data, "dir", "");
                        string from;
                        List<Dictionary<string, object>> perFile;
                        var m = Scrape.ReadOriginal(dir, out from, out perFile);
                        if (m == null)
                            return new Dictionary<string, object> { { "err", "这个系列没有可还原的留档（写入时没开「留档原 XML」）" } };
                        return new Dictionary<string, object>
                        {
                            {"meta", Scrape.MetaToJson(m)},
                            {"file", from},
                            {"files", perFile.ToArray()}
                        };
                    }));
                    return;
                }

                if (req.Path == "/api/scrape/rename" || req.Path == "/api/scrape/rename/preview")
                {
                    var preview = req.Path.EndsWith("/preview");
                    body = MiniJson.Serialize(Guard(delegate
                    {
                        // 模板要区分「没传」和「传了空串」：空串 = 这一边保持原名（GetStr 会把空串当缺省）
                        var opts = new Renamer.Opts
                        {
                            DirTemplate = RawStr(data, "dir_tpl", Renamer.DefaultDirTemplate),
                            FileTemplate = RawStr(data, "file_tpl", Renamer.DefaultFileTemplate),
                            DirSpace = RawStr(data, "dir_space", ""),
                            FileSpace = RawStr(data, "file_space", ""),
                            Colon = RawStr(data, "colon", "")
                        };
                        var plans = new List<Renamer.Plan>();

                        var arr = data.ContainsKey("jobs") ? data["jobs"] as object[] : null;
                        if (arr != null)
                        {
                            foreach (var o in arr)
                            {
                                var d = o as Dictionary<string, object>;
                                if (d == null) continue;
                                var dir = Core.GetStr(d, "dir", "");
                                var series = Core.GetStr(d, "series", "");
                                var year = Core.GetStr(d, "year", "");
                                if (dir.Length == 0) continue;

                                var ctx = new Renamer.Ctx
                                {
                                    Series = series,
                                    Year = year,
                                    Chinese = Core.GetStr(d, "chinese", ""),
                                    Original = Core.GetStr(d, "original", ""),
                                    English = Core.GetStr(d, "english", "")
                                };

                                var pairs = new List<KeyValuePair<string, string>>();
                                var files = d.ContainsKey("files") ? d["files"] as object[] : null;
                                if (files != null)
                                {
                                    foreach (var fo in files)
                                    {
                                        var fd = fo as Dictionary<string, object>;
                                        if (fd == null) continue;
                                        var path = Core.GetStr(fd, "path", "");
                                        if (path.Length == 0) continue;
                                        // 顺序：册号 | 卷 | 话 | 单册标题
                                        pairs.Add(new KeyValuePair<string, string>(path,
                                            Core.GetStr(fd, "label", "") + "|" +
                                            Core.GetStr(fd, "volume", "") + "|" +
                                            Core.GetStr(fd, "number", "") + "|" +
                                            Core.GetStr(fd, "title", "")));
                                    }
                                }
                                var plan = Renamer.Build(opts, ctx, dir, pairs);
                                if (plan.Items.Count > 0) plans.Add(plan);
                            }
                        }

                        if (plans.Count == 0)
                            return new Dictionary<string, object> { { "err", "没有可重命名的文件" } };

                        if (preview)
                        {
                            var rows = new List<object>();
                            foreach (var p in plans)
                            {
                                // 文件夹那一行先给出来：让用户看清是「改文件夹名」而不是「搬到新文件夹」
                                if (!string.IsNullOrEmpty(p.DirDst))
                                    rows.Add(new Dictionary<string, object>
                                    {
                                        {"kind", "dir"},
                                        {"src", p.DirSrc}, {"dst", p.DirDst},
                                        {"same", false},
                                        {"exists", Directory.Exists(p.DirDst)},
                                        {"note", ""}
                                    });
                                else if (!string.IsNullOrEmpty(p.Note))
                                    rows.Add(new Dictionary<string, object>
                                    {
                                        {"kind", "dir"},
                                        {"src", p.DirSrc}, {"dst", p.DirSrc},
                                        {"same", true}, {"exists", false},
                                        {"note", p.Note}
                                    });

                                foreach (var it in p.Items)
                                    rows.Add(new Dictionary<string, object>
                                    {
                                        {"kind", "file"},
                                        {"src", it.Src}, {"dst", it.Dst},
                                        {"same", it.Same},
                                        {"exists", !it.Same && File.Exists(it.Dst)},
                                        {"note", ""}
                                    });
                            }
                            return new Dictionary<string, object> { { "rows", rows.ToArray() } };
                        }

                        int moved = 0, skipped = 0, failed = 0;
                        var errs = new List<string>();
                        foreach (var p in plans)
                        {
                            var r = Renamer.Apply(p, delegate(string msg, string lv) { Scrape.Log(msg, lv); });
                            moved += Convert.ToInt32(r["moved"]);
                            skipped += Convert.ToInt32(r["skipped"]);
                            failed += Convert.ToInt32(r["failed"]);
                            var e = Convert.ToString(r["err"]);
                            if (!string.IsNullOrEmpty(e)) errs.Add(e);
                        }
                        return new Dictionary<string, object>
                        {
                            {"ok", errs.Count == 0}, {"moved", moved}, {"skipped", skipped},
                            {"failed", failed}, {"err", string.Join("；", errs.ToArray())}
                        };
                    }));
                    return;
                }

                if (req.Path == "/api/scrape/stop")
                {
                    Scrape.Stop();
                    body = "{\"ok\":true}";
                    return;
                }
            }

            code = 404;
            body = "{\"err\":\"not found\"}";
        }

        /// <summary>
        /// 接口兜底：任何异常都变成 {"err": "..."} 交给页面显示。
        /// 不兜的话请求会静默断开 —— 页面上只剩一个转不动的「查询中…」。
        /// </summary>
        static Dictionary<string, object> Guard(Func<Dictionary<string, object>> f)
        {
            try { return f(); }
            catch (Exception ex)
            {
                Log("接口出错：" + ex.Message, "e");
                return new Dictionary<string, object> { { "err", ex.Message } };
            }
        }

        /// <summary>写系统剪贴板。剪贴板需要 STA 线程，这里单开一个再等它结束。</summary>
        public static bool CopyToClipboard(string text)
        {
            return CopyText(text);
        }

        static bool CopyText(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            if (text.Length > 4096) text = text.Substring(0, 4096);

            bool ok = false;
            var th = new Thread(delegate()
            {
                for (int i = 0; i < 4 && !ok; i++)
                {
                    try { System.Windows.Forms.Clipboard.SetText(text); ok = true; }
                    catch { Thread.Sleep(40); }   // 剪贴板被别的程序占用时重试
                }
            });
            th.SetApartmentState(ApartmentState.STA);
            th.IsBackground = true;
            th.Start();
            th.Join(2000);
            return ok;
        }

        /// <summary>
        /// 选目录。这件事**必须回到 WPF 的 UI 线程**做，而且要给 Owner：
        /// 请求是在后台线程上处理的，WinForms 的文件夹框要求 STA，从后台线程直接 ShowDialog 会抛异常；
        /// 就算侥幸弹出来，没有 Owner 也会掉到主窗口后面去 —— 用户看到的就是「点浏览没反应」。
        ///
        /// start 是输入框里现有的值：有这个值就以它为准打开（用户点某个已填好的路径旁边
        /// 的「浏览」，多半是想在那附近换一个目录），空着才回退到上次选过的目录。
        /// </summary>
        static string PickFolder(string start)
        {
            var app = System.Windows.Application.Current;
            if (app == null) return "ERR:程序界面还没准备好";

            string result = "";
            try
            {
                app.Dispatcher.Invoke(new Action(delegate
                {
                    try
                    {
                        using (var dlg = new System.Windows.Forms.FolderBrowserDialog())
                        {
                            dlg.Description = "选择目录";
                            dlg.ShowNewFolderButton = true;

                            // 根节点定在「此电脑」：默认的桌面/文档树里大半是用不上的，
                            // 漫画库多半在别的盘，多一层层点进去很烦。
                            try { dlg.RootFolder = Environment.SpecialFolder.MyComputer; } catch { }

                            var begin = StartDir(start);
                            if (begin.Length == 0)
                            {
                                // 输入框是空的：回到上次选过的目录；目录不在了就当没记忆
                                var cfg = LoadConfig();
                                var last = cfg.ContainsKey("last_dir") ? Convert.ToString(cfg["last_dir"]) : "";
                                if (!string.IsNullOrEmpty(last) && Directory.Exists(last)) begin = last;
                            }
                            if (begin.Length > 0) dlg.SelectedPath = begin;

                            var owner = app.MainWindow == null ? null : new OwnerHandle(app.MainWindow);
                            var r = owner == null ? dlg.ShowDialog() : dlg.ShowDialog(owner);
                            if (r == System.Windows.Forms.DialogResult.OK)
                            {
                                result = dlg.SelectedPath;
                                var cfg = LoadConfig();
                                cfg["last_dir"] = result;
                                SaveConfig(cfg);
                            }
                            else result = "";
                        }
                    }
                    catch (Exception ex) { result = "ERR:" + ex.Message; }
                }));
            }
            catch (Exception ex) { return "ERR:" + ex.Message; }
            return result;
        }

        /// <summary>选「配置文件保存到哪儿」：默认给程序目录的 config.json，也接受已存在的 json。</summary>
        static string PickSaveFile(string start)
        {
            var app = System.Windows.Application.Current;
            if (app == null) return "ERR:程序界面还没准备好";

            string result = "";
            try
            {
                app.Dispatcher.Invoke(new Action(delegate
                {
                    try
                    {
                        using (var dlg = new System.Windows.Forms.SaveFileDialog())
                        {
                            dlg.Title = "选择配置文件位置";
                            dlg.Filter = "配置文件 (*.json)|*.json|所有文件 (*.*)|*.*";
                            dlg.FileName = "config.json";
                            dlg.OverwritePrompt = false;   // 直接覆盖旧配置是允许的，这里只是换位置
                            var begin = StartDir(start);
                            if (begin.Length > 0) dlg.InitialDirectory = begin;
                            var owner = app.MainWindow == null ? null : new OwnerHandle(app.MainWindow);
                            var r = owner == null ? dlg.ShowDialog() : dlg.ShowDialog(owner);
                            result = r == System.Windows.Forms.DialogResult.OK ? dlg.FileName : "";
                        }
                    }
                    catch (Exception ex) { result = "ERR:" + ex.Message; }
                }));
            }
            catch (Exception ex) { return "ERR:" + ex.Message; }
            return result;
        }

        /// <summary>
        /// 从输入框的现值推出「从哪儿打开」：目录本身、文件所在目录、或者还不存在的路径的父目录。
        /// 一路都不存在就返回空，交给「上次的目录」兜底。
        /// </summary>
        static string StartDir(string start)
        {
            var s = (start ?? "").Trim().Trim('"');
            for (int i = 0; i < 4 && s.Length > 0; i++)
            {
                try
                {
                    if (Directory.Exists(s)) return s;
                    if (File.Exists(s)) return Path.GetDirectoryName(s) ?? "";
                    s = Path.GetDirectoryName(s.TrimEnd('\\', '/')) ?? "";
                }
                catch { return ""; }
            }
            return "";
        }

        /// <summary>把 WPF 窗口包成 WinForms 认的 Owner，保证对话框压在主窗口上、模态跟着主窗口。</summary>
        sealed class OwnerHandle : System.Windows.Forms.IWin32Window
        {
            readonly IntPtr _h;
            public OwnerHandle(System.Windows.Window w)
            {
                _h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            }
            public IntPtr Handle { get { return _h; } }
        }

        /// <summary>
        /// 读字符串但**保留空串**：请求里显式传 ""（模板留空 = 保持原名）时不能回落到默认值，
        /// 只有键根本不存在才用 def。
        /// </summary>
        static string RawStr(Dictionary<string, object> c, string k, string def)
        {
            object v;
            if (c != null && c.TryGetValue(k, out v) && v != null) return v.ToString();
            return def;
        }

        /// <summary>在资源管理器里定位一个文件/目录（选中漫画路径用）。</summary>
        public static bool Reveal(string path)
        {
            try
            {
                if (File.Exists(path))
                    System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + path + "\"");
                else if (Directory.Exists(path))
                    System.Diagnostics.Process.Start("explorer.exe", "\"" + path + "\"");
                else return false;
                return true;
            }
            catch (Exception ex)
            {
                App.Dump("打开路径失败 " + path + "：" + ex.Message);
                return false;
            }
        }
    }
}

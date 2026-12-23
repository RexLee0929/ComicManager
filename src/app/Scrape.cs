using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace ComicManager
{
    /// <summary>扫描到的一个文件。卷/话从包内 ComicInfo 或文件名解析，逐文件保留 —— 刮的是系列，写的是每本。</summary>
    public sealed class ScrapeFile
    {
        public string Path = "";
        public string Name = "";
        public string Volume = "";
        public string Number = "";
        public string Title = "";      // 保留盘上原值用于对比及回退
        public string LocalTitle = "";  // 整理后的本地候选，与磁盘原值分开
        public string Format = "";     // Special / Annual…：番外的标记，决定它算不算正传
        public string GTIN = "";       // ISBN：每本一个，系列级没有
        public string Web = "";        // 这一本自己的条目页（回读时带上，避免重写把单册链接冲掉）
        /// <summary>包里 &lt;VolumeUrl&gt; 原样那一份（可能有多条链接，全部属于单册）。</summary>
        public string VolumeUrl = "";
        /// <summary>包里 &lt;Web&gt; 原样那一份（系列级链接）。与单册链接分开存，互不串味。</summary>
        public string SeriesWeb = "";
        public string Summary = "";    // 本册简介：留空就用系列简介
        /* 出版时间：每本一个（ComicInfo 的 Year / Month / Day 本来就是每包一份）。
           以前只在系列级留一份，多卷合一逐卷抓到的发售日全丢了 —— 三卷共用系列年份，
           单册页也看不到这一册是哪年出的。 */
        public string Year = "";
        public string Month = "";
        public string Day = "";
        public string Label = "";      // 展示与命名用的册号：V01 / SP01
        public int Pages;
        public bool HasMeta;
        public string Err = "";

        public Dictionary<string, object> ToJson()
        {
            return new Dictionary<string, object>
            {
                {"path", Path}, {"name", Name},
                {"volume", Volume}, {"number", Number},
                {"title", Title}, {"localTitle", LocalTitle},
                {"format", Format}, {"gtin", GTIN}, {"label", Label},
                {"pages", Pages}, {"hasMeta", HasMeta}, {"err", Err},
                {"web", Web}, {"summary", Summary},
                {"year", Year}, {"month", Month}, {"day", Day}
            };
        }
    }

    /// <summary>一个系列 = 一个文件夹。Komga/Kavita 都是这么认的，刮削也按这个粒度走。</summary>
    public sealed class ScrapeSeries
    {
        public string Dir = "";
        public string Name = "";
        public readonly List<ScrapeFile> Files = new List<ScrapeFile>();
        public bool HasMeta;
        /// <summary>这个系列刮过没有（看 &lt;ScrapedAt&gt; / 外部 id / 来源留痕，见 LooksScraped）。</summary>
        public bool Scraped;
        /// <summary>
        /// 锁定：系列目录里有 `.locked` 标记。锁定只表达一件事 —— **不允许自动刮削**；
        /// 「仅应用本册 / 应用全部」这些手动写入照旧。标记放在目录里（不是 ComicInfo）：
        /// 它管的是这一组书怎么用，不是书本身的元数据，也不该为了改它去重打包几十 MB。
        /// </summary>
        public bool Locked;
        public Metadata Existing;      // 第一个文件的既有元数据，给「读回现有」用

        public Dictionary<string, object> ToJson()
        {
            var files = new List<object>();
            foreach (var f in Files) files.Add(f.ToJson());
            return new Dictionary<string, object>
            {
                {"dir", Dir}, {"name", Name},
                {"hasMeta", HasMeta}, {"scraped", Scraped}, {"files", files.ToArray()},
                {"locked", Locked},
                /* 封面在不在、什么时候的版本：页面靠它决定要不要显示预览图，
                   顺带用时间戳破缓存（同一个目录换了封面不会立刻生效） */
                {"cover", CoverStamp()},
                {"existing", Scrape.MetaToJson(Existing)}
            };
        }

        /// <summary>目录里有没有 cover.jpg（及其变体）。有就返回「文件名 + 修改时间」，没有返回空串。</summary>
        public string CoverStamp()
        {
            foreach (var n in new[] { "cover.jpg", "cover.jpeg", "cover.png", "cover.webp" })
            {
                var p = Path.Combine(Dir ?? "", n);
                try
                {
                    if (!File.Exists(p)) continue;
                    return n + "@" + File.GetLastWriteTimeUtc(p).Ticks;
                }
                catch { }
            }
            return "";
        }
    }

    /// <summary>一次写入任务：一个系列 + 用户确认后的元数据。</summary>
    public sealed class ScrapeJob
    {
        public string Dir = "";
        public string Series = "";
        public Metadata Meta = new Metadata();
        public int TotalIssues;
        public bool Restore;
        public bool SeriesAssets = true;
        public bool SeriesOnly;
        /// <summary>只写系列里的某几册（不是整组）：不顺手反查外部 id，避免一次单册写入做整组的网络操作。</summary>
        public bool Partial;
        /// <summary>界面上点「下载封面」放进缓存的令牌；写入时直接落成 cover.jpg。</summary>
        public string CoverCache = "";
        public readonly List<ScrapeWriteFile> Files = new List<ScrapeWriteFile>();
    }

    public sealed class ScrapeWriteFile
    {
        public string Path, Volume, Number, Title, Format, Gtin, Web, Summary, Year, Month, Day;
        public bool DateOverride, SummaryOverride, Manual;
        /// <summary>这一册只把系列级字段合并进原有 XML（不写卷/话/标题等单册字段）：「应用全部」里没有改动的册。</summary>
        public bool SeriesOnly;

        public void ApplyTo(Metadata m, bool restore)
        {
            m.Volume = Volume; m.Number = Number; m.Title = Title; m.Format = Format; m.GTIN = Gtin;
            m.VolumeUrl = Web;
            if (restore || SummaryOverride || Summary.Length > 0) m.Summary = Summary;
            if (restore || DateOverride || Year.Length > 0 || Month.Length > 0 || Day.Length > 0)
            {
                m.Year = Year; m.Month = Month; m.Day = Day;
            }
        }
    }

    /// <summary>
    /// 刮削侧的编排：扫描目录成系列、渲染预览、批量写入。
    /// 状态独立于「转换」任务（Api 里那一套是转换的）：两边可以各自看各自的进度，
    /// 但页面同时只跑一个 —— 界面上按页面切，后端按 running 标志挡。
    /// </summary>
    public static class Scrape
    {
        static readonly object Sync = new object();
        static readonly List<Dictionary<string, object>> Logs = new List<Dictionary<string, object>>();
        static bool _running;
        static string _phase = "待命";
        static int _total, _done, _ok, _err, _skip;
        static string _current = "";
        static volatile bool _stop;

        public static bool Running { get { lock (Sync) return _running; } }

        static long _logSeq;
        public static void Log(string msg, string level)
        {
            // 文件日志：设置页打开「写日志」后，每条步骤都会落盘，事后能查到是哪一步慢/失败
            App.WriteLog(level == "e" ? "scrape/err" : "scrape", msg);
            lock (Sync)
            {
                Logs.Add(new Dictionary<string, object>
                {
                    {"seq", ++_logSeq}, {"t", DateTime.Now.ToString("HH:mm:ss")},
                    {"m", msg != null && msg.Length > 400 ? msg.Substring(0, 400) : (msg ?? "")},
                    {"l", level}
                });
                if (Logs.Count > 900) Logs.RemoveRange(0, 300);
            }
        }

        public static void LogReport(List<string> lines)
        {
            if (lines == null || lines.Count == 0) return;
            var labels = new[] { "系列", "命中", "未命中", "跳过", "获取", "补充", "替换", "单册", "提示" };
            var levels = new[] { "group", "match", "miss", "miss", "fetch", "fill", "replace", "volume", "w" };
            var entries = lines.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().Select(x => {
                var parts = x.Split(new[] { '\t' }, 2);
                var rank = parts.Length == 2 ? Array.IndexOf(labels, parts[0]) : -1;
                return new { Rank = rank < 0 ? labels.Length - 1 : rank, Text = rank < 0 ? x : parts[1] };
            }).OrderBy(x => x.Rank).ToArray();
            lock (Sync)
                foreach (var row in entries) Log("[" + labels[row.Rank] + "] " + row.Text, levels[row.Rank]);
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

        public static void ClearLog()
        {
            lock (Sync) Logs.Clear();
        }

        // ------------------------------------------------------------ 锁定
        /* 锁定管的是「这一组书怎么用」，不是书本身的元数据 —— 但它也该跟着书走。
           2.2.1 起写在元数据里：series.json 的 `locked`（点开关时立刻写，不重打包）
           + 每本 ComicInfo 的 <Locked>（下次「应用」时落盘）。
           老版本往系列目录里丢过 `.locked` 标记文件：扫到了就搬进 series.json 并删掉，
           用户的书目录里不该有程序留下的杂物。 */
        public const string LockFile = ".locked";

        /// <summary>老版本的标记文件还在不在（只为迁移用）。</summary>
        public static bool HasLockFile(string dir)
        {
            try { return !string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, LockFile)); }
            catch { return false; }
        }

        /// <summary>批量上锁 / 解锁。只改 series.json 里的一个键，返回实际改动的系列数。</summary>
        public static int SetLocked(IEnumerable<string> dirs, bool locked, Action<string> log)
        {
            int n = 0;
            foreach (var d in dirs)
            {
                if (string.IsNullOrEmpty(d) || !Directory.Exists(d)) continue;
                try
                {
                    var path = Path.Combine(d, SeriesJson.FileName);
                    var o = new Dictionary<string, object>();
                    if (File.Exists(path))
                    {
                        var old = MiniJson.Parse(File.ReadAllText(path, Encoding.UTF8)) as Dictionary<string, object>;
                        if (old != null) o = old;
                    }
                    object raw;
                    var was = o.TryGetValue("locked", out raw) && Metadata.IsOn(Convert.ToString(raw));
                    var marker = Path.Combine(d, LockFile);
                    if (was == locked && !File.Exists(marker)) continue;   // 状态没变，别白写一遍

                    if (locked) o["locked"] = "true";
                    else o.Remove("locked");
                    File.WriteAllText(path, MiniJson.Serialize(o), new UTF8Encoding(false));
                    if (File.Exists(marker)) File.Delete(marker);          // 老标记顺手清掉
                    n++;
                }
                catch (Exception ex)
                {
                    if (log != null) log("锁定状态写不进 series.json：" + d + "（" + ex.Message + "）");
                }
            }
            return n;
        }

        // ------------------------------------------------------------ 扫描
        /// <summary>
        /// 扫源目录，按「父文件夹 = 系列」分组。只收 .cbz：CBR 写不回去（RAR 不支持写入），
        /// 列出来也只是让人误点，不如在提示里说清楚。
        /// </summary>
        public static List<ScrapeSeries> Scan(List<string> sources, Action<string> log,
                                              List<string> onlyDirs = null)
        {            var map = new Dictionary<string, ScrapeSeries>(StringComparer.OrdinalIgnoreCase);
            var files = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            /* 写完一册后只重读受影响的那几个系列目录，不再把整个库的 CBZ 全部拆包重扫。
               onlyDirs 非空时只扫这些系列目录（只取其直接子文件，子目录是另一个系列）。 */
            if (onlyDirs != null && onlyDirs.Count > 0)
            {
                var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var d in onlyDirs)
                {
                    if (string.IsNullOrEmpty(d)) continue;
                    try { wanted.Add(Path.GetFullPath(d).TrimEnd('\\', '/')); } catch { }
                }
                foreach (var d in wanted)
                {
                    if (!Directory.Exists(d)) continue;
                    foreach (var f in Directory.GetFiles(d, "*.cbz", SearchOption.TopDirectoryOnly))
                    {
                        string full;
                        try { full = Path.GetFullPath(f); } catch { full = f; }
                        if (seen.Add(full)) files.Add(full);
                    }
                }
            }
            else
            {
                foreach (var s in sources)
                {
                    if (string.IsNullOrEmpty(s) || !Directory.Exists(s)) continue;
                    // 统一成完整路径：扫描目录可能写成 E:/lib、也可能写成 E:\lib，
                    // 混在一起会让后面的「改名前后的路径比较」永远不相等
                    foreach (var f in Directory.GetFiles(s, "*.cbz", SearchOption.AllDirectories))
                    {
                        string full;
                        try { full = Path.GetFullPath(f); } catch { full = f; }
                        if (seen.Add(full)) files.Add(full);
                    }
                }
            }
            files.Sort(StringComparer.Ordinal);
            if (log != null) log("找到 " + files.Count + " 个 CBZ");

            var titleAliases = new Dictionary<ScrapeFile, string[]>();
            foreach (var f in files)
            {
                var dir = Path.GetDirectoryName(f) ?? "";
                ScrapeSeries series;
                if (!map.TryGetValue(dir, out series))
                {
                    series = new ScrapeSeries { Dir = dir, Name = Path.GetFileName(dir),
                                                Locked = HasLockFile(dir) };
                    map[dir] = series;
                }

                var sf = new ScrapeFile { Path = f, Name = Path.GetFileName(f) };
                try
                {
                    using (var fs = File.OpenRead(f))
                    using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
                    {
                        var meta = ComicInfo.ReadFromArchive(zip);
                        if (meta != null)
                        {
                            sf.HasMeta = true;
                            sf.Volume = meta.Volume;
                            sf.Number = meta.Number;
                            sf.Title = meta.Title;
                            if (!string.IsNullOrWhiteSpace(sf.Title))
                                titleAliases[sf] = new[] { meta.Series, meta.KmoeName, meta.SeriesChinese,
                                    meta.SeriesOriginal, meta.SeriesEnglish, meta.LocalizedSeries, Path.GetFileName(dir) };
                            sf.Format = meta.Format;
                            sf.GTIN = meta.GTIN;
                            // 系列链接（<Web>）与单册链接（<VolumeUrl>）分开保存，绝不先混成一串：
                            // 以前合并后再按「几本共有」拆，单册条目页会漏进系列链接里；
                            // 而 <VolumeUrl> 里多条链接（条目页 + 商店页）又会被只认 Bangumi 的规则丢掉。
                            sf.SeriesWeb = (meta.Web ?? "").Trim();
                            sf.VolumeUrl = (meta.VolumeUrl ?? "").Trim();
                            sf.Web = string.Join(" ", ComicInfo.SplitWebLinks(sf.VolumeUrl).ToArray());
                            sf.Summary = meta.Summary;
                            sf.Year = meta.Year; sf.Month = meta.Month; sf.Day = meta.Day;
                            int pc;
                            if (int.TryParse(meta.PageCount, out pc)) sf.Pages = pc;
                            if (series.Existing == null) series.Existing = meta;
                            if (!string.IsNullOrEmpty(meta.Series)) series.Name = meta.Series;
                        }

                        if (sf.Pages == 0) sf.Pages = CountPages(zip);
                    }
                }
                catch (Exception ex)
                {
                    sf.Err = ex.Message;
                }

                // 只有没有 ComicInfo 的文件才从文件名取号、标题和类型。
                string stem = Path.GetFileNameWithoutExtension(f);
                string pname, plabel; int? pvol; bool pspecial;
                Core.SplitStem(stem, out pname, out pvol, out plabel, out pspecial);

                // 包里已经有 ComicInfo 就是「准的」：里面没有号，说明用户就是要它空着。
                // 只有压根没有元数据的老文件，才从文件名里补 —— 否则在界面上把「话/号」
                // 删掉、应用之后扫一遍又原样长回来，看着像根本没写进去。
                if (!sf.HasMeta)
                {
                    if (pvol.HasValue) sf.Volume = sf.Number = pvol.Value.ToString();
                    sf.LocalTitle = CleanTitle(GuessTitle(stem, plabel), pname, Path.GetFileName(dir));
                    if (pspecial) sf.Format = "Special";
                }

                if (sf.HasMeta) series.HasMeta = true;
                series.Files.Add(sf);
            }

            foreach (var s in map.Values)
                s.Files.Sort(CompareFiles);

            // 文件名里既没有卷也没有话（比如 001.cbz、002.cbz 之外的乱名）时按顺序补号，
            // 否则多本会全写成同一个 Number，服务器上会看到一堆同号的书
            foreach (var s in map.Values) FillMissingNumbers(s);

            // 番外被旧版写成 x.5 的，这里还原成卷号：界面先显示对，写出去才不会再错一次
            foreach (var s in map.Values) HealSpecialNumbers(s);

            // 系列链接 / 单册链接按「几本共有」分开：共有的属于系列，只在一本里出现的属于那一本。
            // 以前按「整串是否一字不差」比较，一旦每本都带了自己那一条，就没有一串是相同的 ——
            // 于是系列级直接取了第一本的全部链接，series.json 的 webLinks 也跟着带上某一卷的条目页。
            foreach (var s in map.Values) SplitWebs(s);

            // 排好序再发册号：番外按出现顺序 SP01/SP02，正传按卷号 V01/V02
            foreach (var s in map.Values) AssignLabels(s);

            /* 系列级的外部 id 以 series.json 为准（它比每本的 ComicInfo 新、也不受重打包影响）：
               读出来的 id 直接进 Existing，页面一选中就能看到、也能「按 id 直接抓」。
               没有包内元数据的系列也建一份空元数据，只为了把 id 带出去。 */
            foreach (var s in map.Values)
            {
                if (s.Existing == null) s.Existing = new Metadata();
                var got = SeriesJson.ReadExternalIds(s.Dir, s.Existing);
                if (got > 0 && log != null)
                    log("系列 id（series.json）：" + Path.GetFileName(s.Dir) + " 读到 " + got + " 项");

                // 侧车的多卷合一设置优先于包内 XML，等系列设置确定后再清理标题。
                bool combined = s.Files.Count > 1 && Metadata.IsOn(s.Existing.MultiVolume);
                foreach (var f in s.Files)
                    if (titleAliases.TryGetValue(f, out var aliases))
                        f.LocalTitle = combined ? CleanRelatedTitle(f.Title, f.Volume, aliases) : CleanTitle(f.Title, aliases);

                /* 锁定的权威来源是元数据（series.json 的 locked / 包内 <Locked>）。
                   老版本用 `.locked` 标记文件：读到就迁进 series.json 并删掉那个文件 ——
                   迁移失败（只读目录）也照样算锁定，只是文件先留着。 */
                if (Metadata.IsOn(s.Existing.Locked)) s.Locked = true;
                if (HasLockFile(s.Dir))
                {
                    s.Locked = true;
                    if (SetLocked(new[] { s.Dir }, true, log) > 0)
                    {
                        s.Existing.Locked = "true";
                        if (log != null) log("锁定标记已并入元数据：" + Path.GetFileName(s.Dir)
                                             + "（删掉了旧的 .locked 文件）");
                    }
                }
                s.Scraped = LooksScraped(s.Existing);
            }

            var list = map.Values.OrderBy(x => x.Dir, StringComparer.OrdinalIgnoreCase).ToList();
            if (log != null) log("归成 " + list.Count + " 个系列");
            return list;
        }

        /// <summary>
        /// 这个系列算不算「已刮削」。
        ///
        /// 判据依次是：
        /// 1. `<ScrapedAt>` 时间戳 —— 只有本程序在刮削写入时才会打，最准确；
        /// 2. 老文件没有这个标签，退一步看「有没有外部库 id」；
        /// 3. 再退一步看备注里的 `Source: Bangumi #123` 这类来源留痕。
        ///
        /// **不看「有没有元数据」**：格式转换出来的包也有 Series / Publisher / Genre，
        /// 那是转换时写的，跟刮没刮过无关 —— 以前按这个判定，转换过的书全被标成「有元数据」。
        /// </summary>
        static bool LooksScraped(Metadata m)
        {
            if (m == null) return false;
            if (!string.IsNullOrEmpty((m.ScrapedAt ?? "").Trim())) return true;
            foreach (var id in new[] { m.BangumiId, m.MangaUpdatesId, m.MangaDexId, m.KxxId,
                                       m.MangaBakaId, m.AniListId, m.MalId,
                                       m.HardcoverId, m.ComicVineId, m.MetronId, m.ComicBookRoundupId })
                if (!string.IsNullOrEmpty((id ?? "").Trim())) return true;
            return !string.IsNullOrEmpty((m.SourceName ?? "").Trim());
        }

        /// <summary>
        /// 缺号的按排序补：整组都没号就从 1 开始，部分有号就接在最大值后面。
        /// 番外那种 x.5 的小数号不参与补号（解析时只认整数）。
        ///
        /// 只补「包里没有元数据」的老文件。带 ComicInfo 的文件，号空着是用户的决定
        /// （他把号删了），补上去等于把删除动作又撤销一遍。
        /// </summary>
        static void FillMissingNumbers(ScrapeSeries s)
        {
            int max = 0;
            foreach (var f in s.Files)
            {
                int v;
                if (int.TryParse(f.Volume, out v) && v > max) max = v;
            }
            foreach (var f in s.Files)
            {
                if (f.HasMeta) continue;
                if (!string.IsNullOrEmpty(f.Volume) && !string.IsNullOrEmpty(f.Number)) continue;
                max++;
                if (string.IsNullOrEmpty(f.Volume)) f.Volume = max.ToString();
                if (string.IsNullOrEmpty(f.Number)) f.Number = max.ToString();
            }
        }

        /// <summary>
        /// 系列级链接与单册链接分开：
        /// 在两本以上出现的链接算「系列共用」（实际就是作品主页），只在一本里出现的算那一本的条目页。
        ///
        /// 必须按**单条链接**判断，不能拿整串比。真实事故：每本都写了「系列链接 + 自己那卷的
        /// Bangumi 条目页」，串串都不一样，「取出现次数最多的那一串」永远只有 1 票，
        /// 结果系列链接变成第一本的整串（含 183322 那个单卷页），写进 series.json 的 webLinks，
        /// 单册链接也跟着每本都带着全套系列链接。
        /// 顺带修好旧包：旧包里单卷页就混在 &lt;Web&gt; 里，这一次照样能把它认出来并挪到单册那栏。
        /// </summary>
        static void SplitWebs(ScrapeSeries s)
        {
            if (s.Existing == null || s.Files.Count == 0) return;

            var seriesMaps = new Dictionary<ScrapeFile, List<string>>();
            var volMaps = new Dictionary<ScrapeFile, List<string>>();
            foreach (var f in s.Files)
            {
                seriesMaps[f] = ComicInfo.SplitWebLinks(f.SeriesWeb);   // <Web> 原样
                volMaps[f] = ComicInfo.SplitWebLinks(f.VolumeUrl);      // <VolumeUrl> 原样（多条都算单册）
            }

            /* 只有一本：系列链接只来自 <Web>，单册链接只来自 <VolumeUrl>（逐条保留，不再只认 Bangumi）。
               以前把两者合在一起塞进 Existing.Web，于是单册条目页也被读成系列链接。 */
            if (s.Files.Count == 1)
            {
                var only = s.Files[0];
                s.Existing.Web = string.Join(" ", seriesMaps[only].ToArray());
                only.Web = string.Join(" ", volMaps[only].ToArray());
                return;
            }

            /* 系列级链接：只从每本的 <Web> 里找「两本以上共有」的。
               &lt;VolumeUrl&gt; 里的链接一律不进系列 —— 哪怕它只出现在一本；
               多卷合一的锚点页同时也写在 <Web> 里，那会按「共有」正常留在系列链接。 */
            var common = new List<string>();
            foreach (var one in seriesMaps.Values)
                foreach (var link in one)
                {
                    if (common.Contains(link)) continue;
                    int hit = 0;
                    foreach (var other in seriesMaps.Values) if (other.Contains(link)) hit++;
                    if (hit >= 2) common.Add(link);
                }

            /* 只在一本 <Web> 里出现的链接：
               Bangumi 单卷页 → 兼容老包，挪到这一册的单册链接；
               其余（MangaUpdates / MangaDex / KMOE / 商店页…）→ 系列级。 */
            var perFile = new Dictionary<ScrapeFile, List<string>>();
            foreach (var f in s.Files)
            {
                var solo = seriesMaps[f].Where(l => !common.Contains(l)).ToList();
                foreach (var l in solo)
                    if (!IsVolumeLink(l) && !common.Contains(l)) common.Add(l);

                var keep = new List<string>(volMaps[f]);
                foreach (var l in solo.Where(IsVolumeLink))
                    if (!keep.Any(x => string.Equals(x, l, StringComparison.OrdinalIgnoreCase)))
                        keep.Insert(0, l);
                perFile[f] = keep;
            }

            s.Existing.Web = string.Join(" ", common.ToArray());
            foreach (var f in s.Files)
                f.Web = string.Join(" ", perFile[f].ToArray());
        }

        /// <summary>
        /// 只有 Bangumi 能给出「这一卷」的条目页（bgm.tv/subject/&lt;单卷 id&gt;）；
        /// MangaUpdates / MangaDex / KMOE 这些最多到作品页，给不出单册。
        /// 所以单册链接只认 Bangumi 的单卷页 —— 别的库的链接即使只出现在一本里，
        /// 也是系列级链接，写进 &lt;VolumeUrl&gt; 会让那一册看起来有个专属条目页。
        /// </summary>
        static bool IsVolumeLink(string link)
        {
            var t = (link ?? "").Trim();
            // 整条就是一个 Bangumi 单卷页：带空格 / 逗号的拼接串不是（避免慢半拍地匹配整串前缀）
            if (t.Length == 0 || t.IndexOf(' ') >= 0 || t.IndexOf(',') >= 0 || t.IndexOf('，') >= 0) return false;
            return Regex.IsMatch(t, @"^https?://(?:bgm|bangumi)\.tv/subject/\d+/?(?:[?#]\S*)?$",
                                 RegexOptions.IgnoreCase);
        }

        /// <summary>
        /// 番外的号曾经被写成「卷号 - 0.5」（Komga 档插队用）。开关默认关掉以后，
        /// 这些残留的 0.5 / 1.5 要让用户看见真实的卷号，而不是以为库里的号就是错的。
        /// </summary>
        static void HealSpecialNumbers(ScrapeSeries s)
        {
            foreach (var f in s.Files)
            {
                var fmt = (f.Format ?? "");
                if (fmt.IndexOf("special", StringComparison.OrdinalIgnoreCase) < 0) continue;

                decimal n, v;
                if (!decimal.TryParse(f.Number, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out n)) continue;
                if (!decimal.TryParse(f.Volume, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out v)) continue;
                if (v > 0 && Math.Abs(n - (v - 0.5m)) < 0.0001m) f.Number = f.Volume;
            }
        }

        static readonly Regex BookNumberSuffix = new Regex(
            @"(?:[卷巻册冊]\s*\d{1,4}|第?\s*\d{1,4}\s*[卷巻册冊话話]|\bvol\.?\s*\d{1,4}|\bv\s*\d{1,4}|#\s*\d{1,4}|[（(]\s*\d{1,4}\s*[）)]|(?:^第?|[\s\-–—_:：]+)\d{1,4})$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex TitleSeparator = new Regex(@"\s+[-–—]\s+|[–—:：]\s*", RegexOptions.Compiled);

        static readonly Regex NamedVolumeSuffix = new Regex(
            @"(?:第\s*([0-9]{1,4})\s*[巻卷冊册]|\bvol\.?\s*([0-9]{1,4}))\s*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // 多卷合一的正式单册书名可以是「系列原名 第1巻」。写回后即使锚点别名变成了
        // 不带卷号的系列原名，也不能把整条书名清掉。纯卷号和「系列 - 卷号」仍按占位处理。
        internal static string CleanRelatedTitle(string title, string volume, params string[] seriesNames)
        {
            var text = (title ?? "").Trim();
            if (int.TryParse(volume, out var number) && number > 0)
            {
                var match = NamedVolumeSuffix.Match(text);
                if (match.Success && int.TryParse(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value,
                    out var namedVolume) && namedVolume == number)
                {
                    var head = text.Substring(0, match.Index).TrimEnd();
                    if (Core.SeriesKey(head).Length > 0 && "-–—:：_".IndexOf(head[head.Length - 1]) < 0)
                        return text;
                }
            }
            return CleanTitle(text, seriesNames);
        }

        // 系列名和纯卷号不是单册标题；带明确分隔符时，只去掉确认属于系列名的前缀。
        internal static string CleanTitle(string title, params string[] seriesNames)
        {
            var text = (title ?? "").Trim();
            if (text.Length == 0) return "";
            var seriesKeys = new HashSet<string>(seriesNames.Select(Core.SeriesKey));
            seriesKeys.Remove("");
            if (seriesKeys.Contains(Core.SeriesKey(text))) return "";

            // 倒序以优先匹配较长的系列别名，例如「EVA:碇真嗣育成计划」，而非「EVA」。
            foreach (var sep in TitleSeparator.Matches(text).Cast<Match>().Reverse())
            {
                if (!seriesKeys.Contains(Core.SeriesKey(text.Substring(0, sep.Index)))) continue;
                text = text.Substring(sep.Index + sep.Length).Trim();
                break;
            }
            var suffix = BookNumberSuffix.Match(text);
            if (suffix.Success && (suffix.Index == 0 || seriesKeys.Contains(Core.SeriesKey(text.Substring(0, suffix.Index)))))
                return "";
            return text;
        }

        /// <summary>
        /// 从文件名里取单册标题。优先用解析出的 label，没有就取末尾括号里的内容。
        /// 纯数字、纯年份、纯卷号都不算标题 —— 那些是号，不是书名。
        /// </summary>
        static string GuessTitle(string stem, string label)
        {
            var t = (label ?? "").Trim(' ', '-', '_', '(', ')', '（', '）');
            if (t.Length == 0)
            {
                var m = System.Text.RegularExpressions.Regex.Match(stem, @"[\(（]([^\)）]{1,60})[\)）]\s*$");
                if (m.Success) t = m.Groups[1].Value.Trim();
            }
            if (t.Length == 0) return "";
            if (System.Text.RegularExpressions.Regex.IsMatch(t, @"^[\d\s\-\.]+$")) return "";
            if (System.Text.RegularExpressions.Regex.IsMatch(t, @"^(19|20)\d{2}$")) return "";
            if (System.Text.RegularExpressions.Regex.IsMatch(t, @"^v?0*\d{1,4}$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return "";
            return t;
        }

        /// <summary>
        /// 正传在前、番外在后；各自按卷号排，同号再按文件名。
        /// 之前一律按文件名排，番外（v01 (增刊…)）会插在正传 v01 前面，
        /// 列表看起来就是 SP1、v1、SP2、v2 这种交错。
        /// </summary>
        static int CompareFiles(ScrapeFile a, ScrapeFile b)
        {
            bool sa = IsSpecialFormat(a.Format), sb = IsSpecialFormat(b.Format);
            if (sa != sb) return sa ? 1 : -1;

            decimal va, vb;
            bool oka = decimal.TryParse(a.Volume, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out va);
            bool okb = decimal.TryParse(b.Volume, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out vb);
            if (oka && okb && va != vb) return va.CompareTo(vb);
            if (oka != okb) return oka ? -1 : 1;

            return CompareName(a.Name, b.Name);
        }

        static bool IsSpecialFormat(string fmt)
        {
            return !string.IsNullOrEmpty(fmt) &&
                   fmt.IndexOf("special", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// 册号：正传用卷号补两位（V01），番外按顺序 SP01/SP02。
        /// 番外不拿卷号当编号 —— 番外常常和正传同卷号，两个 V01 分不清谁是谁。
        /// </summary>
        static void AssignLabels(ScrapeSeries s)
        {
            int sp = 0, seq = 0;
            foreach (var f in s.Files)
            {
                if (IsSpecialFormat(f.Format))
                {
                    sp++;
                    f.Label = "SP" + sp.ToString("00");
                }
                else
                {
                    int v;
                    if (int.TryParse(f.Volume, out v) && v > 0) f.Label = "V" + v.ToString("00");
                    else { seq++; f.Label = "V" + seq.ToString("00"); }
                }
            }
        }

        static int CompareName(string a, string b)        {
            var ka = Core.NaturalKey(a);
            var kb = Core.NaturalKey(b);
            for (int i = 0; i < Math.Min(ka.Count, kb.Count); i++)
                if (ka[i] != kb[i]) return ka[i].CompareTo(kb[i]);
            return ka.Count.CompareTo(kb.Count);
        }

        static int CountPages(ZipArchive zip)
        {
            int n = 0;
            foreach (var e in zip.Entries)
            {
                var ext = Path.GetExtension(e.FullName).ToLowerInvariant();
                if (ext == ".jpg" || ext == ".jpeg" || ext == ".png" || ext == ".webp" ||
                    ext == ".gif" || ext == ".bmp") n++;
            }
            return n;
        }

        /// <summary>
        /// 读回「写入前留档」里的原始元数据：系列里任意一本带留档就能还原。
        /// 用于「回归原始」——刮错了想退回文件原本的样子。
        ///
        /// 回退就是回退：外部 id 也不再补回来。以前会把 series.json / 当前 XML 里的 id
        /// 盖回回退结果，于是「回退 + 写入」写出来的文件仍带着 &lt;BangumiId&gt;、&lt;Web&gt;
        /// 和备注尾巴 —— 那不是「最原始的样子」。id 是刮削攒下的索引，
        /// 想要就重新按 id 抓一次，它自然会再写回去。
        /// </summary>
        public static Metadata ReadOriginal(string seriesDir, out string fromFile,
                                            out List<Dictionary<string, object>> perFile)
        {
            fromFile = "";
            perFile = new List<Dictionary<string, object>>();
            if (!Directory.Exists(seriesDir)) return null;

            Metadata series = null;
            var files = Directory.GetFiles(seriesDir, "*.cbz");
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);

            foreach (var f in files)
            {
                try
                {
                    using (var fs = File.OpenRead(f))
                    using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
                    {
                        var raw = ComicInfo.ReadRawFromArchive(zip);
                        var orig = ComicInfo.ExtractOriginal(raw);
                        if (orig.Length == 0) continue;

                        var m = ComicInfo.Parse(orig);
                        if (m == null) continue;

                        // 逐本回滚：每本自己留档里的号、标题、书号、单册页、本册简介
                        perFile.Add(new Dictionary<string, object>
                        {
                            {"path", f}, {"volume", m.Volume}, {"number", m.Number},
                            {"title", m.Title}, {"format", m.Format}, {"gtin", m.GTIN},
                            {"web", m.VolumeUrl}, {"summary", m.Summary},
                            {"year", m.Year}, {"month", m.Month}, {"day", m.Day}
                        });

                        if (series == null)
                        {
                            series = m;
                            fromFile = Path.GetFileName(f);
                        }
                    }
                }
                catch { }
            }
            return series;
        }

        // ------------------------------------------------------------ 预览
        public static string PreviewXml(Metadata meta, MetaOptions opt, int pageCount)
        {
            var m = meta.Clone();
            if (string.IsNullOrEmpty(m.PageCount) && pageCount > 0) m.PageCount = pageCount.ToString();
            return ComicInfo.Render(m, opt);
        }

        public static string PreviewSeriesJson(Metadata meta, int totalIssues, string target)
        {
            return SeriesJson.Build(meta.Clone(), totalIssues, target);
        }

        // ------------------------------------------------------------ 写入
        public static void StartWrite(List<ScrapeJob> jobs, MetaWriter.Options opt, int threads)
        {
            lock (Sync)
            {
                _running = true; _phase = "写入中";
                _total = jobs.Count; _done = 0; _ok = 0; _err = 0; _skip = 0;
                _current = "";
                _stop = false; // 保留刮削结果，自动写入不能清掉上一阶段的日志
            }

            var th = new Thread(delegate() { RunWrite(jobs, opt, threads); });
            th.IsBackground = true;
            th.Start();
        }

        public static void Stop()
        {
            _stop = true;
            Log("收到停止指令…", "w");
        }

        static void RunWrite(List<ScrapeJob> jobs, MetaWriter.Options opt, int threads)
        {
            try
            {
                if (threads < 1) threads = 1;
                if (threads > jobs.Count) threads = jobs.Count;
                Log("开始写入 " + jobs.Count + " 个系列，" + threads + " 并发", "i");

                int idx = -1;
                var list = new List<Thread>();
                for (int t = 0; t < threads; t++)
                {
                    var th = new Thread(delegate()
                    {
                        while (true)
                        {
                            int i = Interlocked.Increment(ref idx);
                            if (i >= jobs.Count || _stop) break;
                            WriteOne(jobs[i], opt);
                        }
                    });
                    th.IsBackground = true;
                    list.Add(th);
                    th.Start();
                }
                foreach (var th in list) th.Join();

                int ok, err, skip;
                lock (Sync) { ok = _ok; err = _err; skip = _skip; _running = false; _phase = _stop ? "已停止" : "完成"; }
                Log("完成：成功 " + ok + " 个系列，跳过 " + skip + "，失败 " + err, err == 0 ? "s" : "w");
            }
            catch (Exception ex)
            {
                lock (Sync) { _running = false; _phase = "出错"; }
                Log("致命错误：" + ex.Message, "e");
            }
        }

        static void WriteOne(ScrapeJob job, MetaWriter.Options opt)
        {
            var name = string.IsNullOrEmpty(job.Series) ? Path.GetFileName(job.Dir) : job.Series;
            lock (Sync) _current = name;

            try
            {
                if (!Directory.Exists(job.Dir)) throw new Exception("系列目录不存在");

                int changed = 0, skipped = 0, failed = 0, synced = 0;
                var stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");   // 这一次刮削写入的时间

                // 外部 id 自动补齐（2.1.3）：写这个系列之前先反查一次 AniList / MangaBaka，
                // 命中的 id 直接进这一批的元数据，随 ComicInfo 与 series.json 一起落盘。
                // 只查「还缺 id」的系列，且一个系列只查一次 —— 每本查一遍会白跑几十次请求。
                // 「仅写入系列元数据」不联网补 id：那一步只做本地写入，编辑原名 / 封面后
                // 再点一次不该把 AniList / MangaBaka 全查一遍（既慢又刷屏）。
                if (!job.Partial && !job.Restore && !job.SeriesOnly && opt.WriteExternalIds &&
                    (string.IsNullOrEmpty(job.Meta.AniListId) || string.IsNullOrEmpty(job.Meta.MangaBakaId)))
                {
                    try
                    {
                        var terms = new List<string>();
                        foreach (var s in new[] { job.Meta.SeriesChinese, job.Meta.SeriesOriginal,
                                                  job.Meta.SeriesEnglish, job.Meta.Series })
                            if (!string.IsNullOrEmpty(s) && !terms.Contains(s)) terms.Add(s);

                        if (terms.Count > 0)
                        {
                            var ids = MetaSources.FindExternalIds(terms,
                                delegate(string msg) { Log(msg, "i"); });
                            if (ids.Any)
                            {
                                ids.ApplyTo(job.Meta);
                                Log("外部 id 已补：" + Path.GetFileName(job.Dir) + "　" + ids.Describe(), "i");
                            }
                        }
                    }
                    catch (Exception ex) { Log("外部 id 补齐失败：" + ex.Message, "w"); }
                }

                foreach (var f in job.Files)
                {
                    // 整个任务仅系列字段，或这一册只同步系列字段：走 MergeSeriesXml，不碰单册自己的字段
                    bool seriesFile = job.SeriesOnly || f.SeriesOnly;
                    var m = job.Meta.Clone();
                    f.ApplyTo(m, job.Restore);

                    int pages = 0;
                    string hadStamp = "";
                    try
                    {
                        using (var fs = File.OpenRead(f.Path))
                        using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
                        {
                            var old = ComicInfo.ReadFromArchive(zip);
                            if (old != null)
                            {
                                int pc; if (int.TryParse(old.PageCount, out pc)) pages = pc;
                                hadStamp = old.ScrapedAt ?? "";
                            }
                        }
                    }
                    catch { }

                    /* 「已刮削」的凭据：第一次写这个文件时打上时间戳，之后一直沿用。
                       不能每次写入都刷新时间 —— 那样每次「应用」都会因为时间戳不同
                       判定为「内容有变」，把每个包重新打包一遍（几十 MB 的书很贵）。 */
                    if (!job.Restore && !seriesFile) m.ScrapedAt = hadStamp.Trim().Length > 0 ? hadStamp.Trim() : stamp;

                    // 用户明确发满了 7 段 → 这一段发的就是最终值，缺号互补必须关掉。
                    // 否则「清空话、留着卷」会被互补抄回来，渲染和磁盘一模一样 → 判定未变化 → 不写盘。
                    var oneOpt = opt;
                    if (job.Restore)
                    {
                        oneOpt = opt.Clone();
                        oneOpt.Meta.PreserveValues = true;
                    }
                    else if (f.Manual)
                    {
                        oneOpt = opt.Clone();
                        // 只有用户亲手改过的册才完全按「发的值就是最终值」处理：
                        // 缺号互补、番外清卷号全关。纯刮削写入的册仍走档位规则
                        //（番外照样不挂卷号，不能因为改成 7 段协议就把这条丢了）。
                        // 例外：「不写 Number」是写入时的明确开关，对手动册同样生效
                        //（Normalize 5b 不受 ManualEdit 门控）—— 开关开着，
                        // 表单里填的 Number 也不落盘。
                        oneOpt.Meta.FillMissingNumbers = false;
                        oneOpt.Meta.ManualEdit = true;
                    }

                    var r = MetaWriter.WriteCbz(f.Path, seriesFile ? job.Meta : m, oneOpt, pages, seriesFile);
                    // 每本一行：把「实际写进去的卷 / 话」摊在日志里。
                    // 界面上看不出来到底发了什么，只报「成功 N 本」时，
                    // 清空号没清掉根本无从判断是没发出去还是没写进去。
                    var shown = Path.GetFileName(r.File);
                    var volTxt = string.IsNullOrEmpty(m.Volume) ? "(空)" : m.Volume;
                    var numTxt = string.IsNullOrEmpty(m.Number) ? "(空)" : m.Number;
                    var tail = seriesFile ? "　仅系列字段" : "　卷 " + volTxt + "　话 " + numTxt;
                    if (r.Err != null)
                    {
                        failed++;
                        Log("失败 " + shown + "：" + r.Err, "e");
                    }
                    else if (r.Skipped)
                    {
                        skipped++;
                        // 仅系列元数据 / 只同步系列字段：没变的册不再逐本刷「跳过」，汇总里带一句数量就够了
                        if (!job.SeriesOnly && !f.SeriesOnly) Log(shown + tail + "　跳过（文件里已经是这样）", "i");
                    }
                    else
                    {
                        changed++;
                        if (f.SeriesOnly && !job.SeriesOnly) synced++;
                        // 只同步系列字段的册不逐本刷行，汇总里报告数量；真正改了单册字段的册照旧逐本一行
                        if (!job.SeriesOnly && !f.SeriesOnly) Log(shown + tail, "i");
                    }
                }

                if (failed > 0)
                {
                    lock (Sync) { _err++; _done++; }
                    Log("部分失败 " + name + "：" + failed + " 本没写成功", "e");
                    return;
                }

                /* 系列资产（series.json / 缓存的 cover.jpg）：返回值告诉下面这次到底改没改东西，
                   只改链接 / 封面而没有 CBZ 变化时也应算写入而不是跳过。 */
                bool assetsChanged = false;
                if (job.SeriesAssets)
                    assetsChanged = MetaWriter.WriteSeriesAssets(job.Dir, job.Meta, job.TotalIssues, opt,
                                                                 job.CoverCache);

                if (changed == 0 && !assetsChanged)
                {
                    lock (Sync) { _skip++; _done++; }
                    Log("跳过 " + name + "：元数据没有变化", "i");
                    return;
                }

                lock (Sync) { _ok++; _done++; }
                if (job.SeriesOnly)
                {
                    var bits = "写入 " + name + "：系列元数据";
                    if (changed > 0) bits += "，更新 " + changed + " 本";
                    if (skipped > 0) bits += "，其余 " + skipped + " 本无变化";
                    Log(bits, "i");
                }
                else
                {
                    var bits = "写入 " + name + "：" + (changed - synced) + " 本";
                    if (synced > 0) bits += "，系列字段同步 " + synced + " 本";
                    Log(bits, "i");
                }
            }
            catch (Exception ex)
            {
                lock (Sync) { _err++; _done++; }
                Log("失败 " + name + "：" + ex.Message, "e");
            }
        }

        // ------------------------------------------------------------ 模型 ⇄ JSON
        static readonly string[] Fields =
        {
            "series", "seriesSort", "localizedSeries",
            "seriesChinese", "seriesOriginal", "seriesEnglish", "seriesRomaji",
            "volume", "number", "count",
            "title", "summary", "year", "month", "day", "pageCount",
            "publisher", "imprint", "region", "status", "completeness",
            "writer", "penciller", "inker", "colorist", "letterer", "coverArtist", "editor", "translator",
            "genre", "tags", "characters", "teams", "locations", "web", "volumeUrl",
            "language", "ageRating", "format", "manga", "gtin", "scanInformation", "notes",
            "aniListId", "malId", "mangaBakaId", "hardcoverId",
            "comicVineId", "metronId", "comicBookRoundupId",
            "bangumiId", "mangaUpdatesId", "mangaUpdatesSlug", "mangaDexId", "kxxId",
            "kmoeName",
            "seriesGroup", "storyArc", "storyArcNumber", "alternateSeries", "alternateNumber",
            "coverUrl", "coverUrlZh", "coverUrlOriginal", "coverUrls", "sourceName", "sourceId", "sourceUrl",
            "scrapedAt", "multiVolume", "locked"
        };

        public static Metadata MetaFromJson(Dictionary<string, object> d)
        {
            var m = new Metadata();
            if (d == null) return m;

            Func<string, string> g = delegate(string k)
            {
                object v;
                if (!d.TryGetValue(k, out v) || v == null) return "";
                return Convert.ToString(v).Trim();
            };

            m.Series = g("series"); m.SeriesSort = g("seriesSort"); m.LocalizedSeries = g("localizedSeries");
            m.SeriesChinese = g("seriesChinese"); m.SeriesOriginal = g("seriesOriginal");
            m.SeriesEnglish = g("seriesEnglish");
            m.SeriesRomaji = g("seriesRomaji");
            m.Volume = g("volume"); m.Number = g("number"); m.Count = g("count");
            m.Title = g("title"); m.Summary = g("summary");
            m.Year = g("year"); m.Month = g("month"); m.Day = g("day"); m.PageCount = g("pageCount");
            m.Publisher = g("publisher"); m.Imprint = g("imprint");
            m.Region = g("region"); m.Status = g("status");
            m.Completeness = Metadata.NormalizeCompleteness(g("completeness"));
            m.Writer = g("writer"); m.Penciller = g("penciller"); m.Inker = g("inker");
            m.Colorist = g("colorist"); m.Letterer = g("letterer"); m.CoverArtist = g("coverArtist");
            m.Editor = g("editor"); m.Translator = g("translator");
            m.Genre = g("genre"); m.Tags = g("tags");
            m.Characters = g("characters"); m.Teams = g("teams"); m.Locations = g("locations");
            m.Web = g("web"); m.VolumeUrl = g("volumeUrl");
            m.LanguageISO = g("language"); m.AgeRating = g("ageRating"); m.Format = g("format");
            m.Manga = g("manga"); m.GTIN = g("gtin");
            m.AniListId = g("aniListId"); m.MalId = g("malId"); m.MangaBakaId = g("mangaBakaId");
            /* 2.1.3 的四个主源 id：漏了这行，页面上手填/抓到的外部 id 在写入时全被丢掉 ——
               XML 里没有标签、series.json 没有 externalIds、下次重扫又得靠标题重猜一遍。 */
            m.BangumiId = g("bangumiId"); m.MangaUpdatesId = g("mangaUpdatesId");
            m.MangaUpdatesSlug = g("mangaUpdatesSlug");
            m.MangaDexId = g("mangaDexId"); m.KxxId = g("kxxId");
            m.KmoeName = g("kmoeName");
            m.HardcoverId = g("hardcoverId"); m.ComicVineId = g("comicVineId");
            m.MetronId = g("metronId"); m.ComicBookRoundupId = g("comicBookRoundupId");
            m.ScanInformation = g("scanInformation"); m.Notes = g("notes");
            m.SeriesGroup = g("seriesGroup"); m.StoryArc = g("storyArc"); m.StoryArcNumber = g("storyArcNumber");
            m.AlternateSeries = g("alternateSeries"); m.AlternateNumber = g("alternateNumber");
            m.CoverUrl = g("coverUrl"); m.CoverUrlZh = g("coverUrlZh");
            m.CoverUrlOriginal = g("coverUrlOriginal"); m.CoverUrls = g("coverUrls");
            m.SourceName = g("sourceName");
            m.SourceId = g("sourceId"); m.SourceUrl = g("sourceUrl"); m.ScrapedAt = g("scrapedAt");
            m.MultiVolume = Metadata.IsOn(g("multiVolume")) ? "true" : "";
            m.Locked = Metadata.IsOn(g("locked")) ? "true" : "";
            return m;
        }

        public static Dictionary<string, object> MetaToJson(Metadata m)
        {
            var d = new Dictionary<string, object>();
            if (m == null)
            {
                foreach (var k in Fields) d[k] = "";
                return d;
            }
            d["series"] = m.Series; d["seriesSort"] = m.SeriesSort; d["localizedSeries"] = m.LocalizedSeries;
            d["seriesChinese"] = m.SeriesChinese; d["seriesOriginal"] = m.SeriesOriginal;
            d["seriesEnglish"] = m.SeriesEnglish;
            d["seriesRomaji"] = m.SeriesRomaji;
            d["volume"] = m.Volume; d["number"] = m.Number; d["count"] = m.Count;
            d["title"] = m.Title; d["summary"] = m.Summary;
            d["year"] = m.Year; d["month"] = m.Month; d["day"] = m.Day; d["pageCount"] = m.PageCount;
            d["publisher"] = m.Publisher; d["imprint"] = m.Imprint;
            d["region"] = m.Region; d["status"] = m.Status;
            d["completeness"] = Metadata.NormalizeCompleteness(m.Completeness);
            d["writer"] = m.Writer; d["penciller"] = m.Penciller; d["inker"] = m.Inker;
            d["colorist"] = m.Colorist; d["letterer"] = m.Letterer; d["coverArtist"] = m.CoverArtist;
            d["editor"] = m.Editor; d["translator"] = m.Translator;
            d["genre"] = m.Genre; d["tags"] = m.Tags;
            d["characters"] = m.Characters; d["teams"] = m.Teams; d["locations"] = m.Locations;
            d["web"] = m.Web; d["volumeUrl"] = m.VolumeUrl;
            d["language"] = m.LanguageISO; d["ageRating"] = m.AgeRating; d["format"] = m.Format;
            d["manga"] = m.Manga; d["gtin"] = m.GTIN;
            d["aniListId"] = m.AniListId; d["malId"] = m.MalId; d["mangaBakaId"] = m.MangaBakaId;
            d["bangumiId"] = m.BangumiId; d["mangaUpdatesId"] = m.MangaUpdatesId;
            d["mangaUpdatesSlug"] = m.MangaUpdatesSlug;
            d["mangaDexId"] = m.MangaDexId; d["kxxId"] = m.KxxId; d["kmoeName"] = m.KmoeName;
            d["hardcoverId"] = m.HardcoverId; d["comicVineId"] = m.ComicVineId;
            d["metronId"] = m.MetronId; d["comicBookRoundupId"] = m.ComicBookRoundupId;
            d["scanInformation"] = m.ScanInformation; d["notes"] = m.Notes;
            d["seriesGroup"] = m.SeriesGroup; d["storyArc"] = m.StoryArc; d["storyArcNumber"] = m.StoryArcNumber;
            d["alternateSeries"] = m.AlternateSeries; d["alternateNumber"] = m.AlternateNumber;
            d["coverUrl"] = m.CoverUrl; d["coverUrlZh"] = m.CoverUrlZh;
            d["coverUrlOriginal"] = m.CoverUrlOriginal; d["coverUrls"] = m.CoverUrls;
            d["sourceName"] = m.SourceName;
            d["sourceId"] = m.SourceId; d["sourceUrl"] = m.SourceUrl; d["scrapedAt"] = m.ScrapedAt;
            d["multiVolume"] = m.MultiVolume;
            d["locked"] = m.Locked;
            return d;
        }

        public static Dictionary<string, object> CandidateToJson(Candidate c)
        {
            return new Dictionary<string, object>
            {
                {"source", c.Source}, {"sourceLabel", MetaSources.LabelOf(c.Source)},
                {"id", c.Id}, {"title", c.Title}, {"titleAlt", c.TitleAlt},
                {"year", c.Year}, {"type", c.Type}, {"cover", c.CoverUrl},
                {"summary", c.Summary}, {"score", c.Score}, {"sub", c.Sub}
            };
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace ComicManager
{
    /// <summary>一卷的 ISBN。来源只按系列给一条时，靠它把书号发到每一本上。</summary>
    public sealed class VolumeIsbn
    {
        public string Volume = "";
        public string Title = "";
        public string Gtin = "";
        public string Summary = "";
        internal bool DetailsComplete;

        /// <summary>这一卷（单行本子条目）自己的页面地址，写进那一本的 Web。</summary>
        public string Url = "";

        /// <summary>这一卷的发售日（yyyy-MM-dd，拿不到就给空）。单册页的出版时间用它。</summary>
        public string Date = "";
    }

    /// <summary>其他数据库里的同一条目：名字 + id + 链接（链接要写进 Notes 给 Kavita 认）。</summary>
    public sealed class ExternalId
    {
        public string Name = "";
        public string Id = "";
        public string Url = "";
    }
    /// <summary>一条搜索结果。列表里只显示标题/年份/来源，详情等选中后再拉。</summary>
    public sealed class Candidate
    {
        public string Source = "";
        public string Id = "";
        public string Title = "";
        public string TitleAlt = "";
        public string Aliases = "";   // 全部别名（"A | B | C"），跨语言匹配靠它
        public string Year = "";
        public string Type = "";
        public string CoverUrl = "";
        public string Summary = "";
        public double Score;

        /// <summary>原始搜索词（不是去括号后的变体）与主/副标题完全一致；排序时优先。</summary>
        public bool ExactHit;

        public Candidate Clone()
        {
            return (Candidate)MemberwiseClone();
        }

        /// <summary>给界面看的一行小字：年份 · 类型 · 匹配度。</summary>
        public string Sub
        {
            get
            {
                var parts = new List<string>();
                if (!string.IsNullOrEmpty(Year)) parts.Add(Year);
                if (!string.IsNullOrEmpty(Type)) parts.Add(Type);
                /* 与搜索词一字不差时直接写「同名」而不是 100%：
                   候选列表里几十条看起来都沾边，只有这一条是能放心点的，
                   把「100%」换成文字比数字更一眼认得出。 */
                parts.Add(ExactHit ? "同名" : Math.Round(Score * 100) + "%");
                return string.Join(" · ", parts.ToArray());
            }
        }
    }

    /// <summary>
    /// 元数据源。每个源只做两件事：按关键词搜（返回候选）、按 id 拉详情（返回统一模型）。
    /// 网络相关的收口在 Net 里，这里只管字段映射。
    ///
    /// 三个源的分工（也是界面上的排序依据）：
    ///   bangumi     中文书名 / 出版社 / 卷数最全，中文漫画库首选
    ///   mangaupdates 英文与日文条目最全，作者、出版社、年份稳
    ///   mangadex    封面质量最好，简介多语言，条目标题语言最杂
    /// </summary>
    /// <summary>外部数据库 id 的查询结果。只带 id，不碰别的字段。</summary>
    public sealed class ExternalIdResult
    {
        public string AniListId = "", MalId = "", MangaBakaId = "", HardcoverId = "",
                      ComicVineId = "", MetronId = "", ComicBookRoundupId = "";
        public string Matched = "";
        public double Score;
        public readonly List<string> Titles = new List<string>();
        public readonly List<string> Missed = new List<string>();

        public bool Any
        {
            get
            {
                return AniListId.Length + MalId.Length + MangaBakaId.Length
                     + HardcoverId.Length + ComicVineId.Length + MetronId.Length
                     + ComicBookRoundupId.Length > 0;
            }
        }

        public string Describe()
        {
            var parts = new List<string>();
            if (AniListId.Length > 0) parts.Add("AniList " + AniListId);
            if (MalId.Length > 0) parts.Add("MAL " + MalId);
            if (MangaBakaId.Length > 0) parts.Add("MangaBaka " + MangaBakaId);
            if (HardcoverId.Length > 0) parts.Add("Hardcover " + HardcoverId);
            if (ComicVineId.Length > 0) parts.Add("ComicVine " + ComicVineId);
            if (MetronId.Length > 0) parts.Add("Metron " + MetronId);
            if (ComicBookRoundupId.Length > 0) parts.Add("CBR " + ComicBookRoundupId);
            return string.Join("、", parts.ToArray());
        }

        /// <summary>只把查到的 id 写进元数据，原有字段一律不动。</summary>
        public void ApplyTo(Metadata m)
        {
            if (m == null) return;
            if (AniListId.Length > 0) m.AniListId = AniListId;
            if (MalId.Length > 0) m.MalId = MalId;
            if (MangaBakaId.Length > 0) m.MangaBakaId = MangaBakaId;
            if (HardcoverId.Length > 0) m.HardcoverId = HardcoverId;
            if (ComicVineId.Length > 0) m.ComicVineId = ComicVineId;
            if (MetronId.Length > 0) m.MetronId = MetronId;
            if (ComicBookRoundupId.Length > 0) m.ComicBookRoundupId = ComicBookRoundupId;
        }
    }

    public static class MetaSources
    {
        public const string Bangumi = "bangumi";
        public const string MangaUpdates = "mangaupdates";
        public const string MangaDex = "mangadex";
        public const string MangaBaka = "mangabaka";
        public const string AniList = "anilist";
        public const string Mal = "mal";
        public const string Kxx = "kxx";

        /// <summary>
        /// 全部可用的补全源。顺序 = 补空时的默认优先序（用户可在设置里按语言调）。
        /// 注意：搜索结果只走 Bangumi（见 Api 的 /api/scrape/search），这里的顺序
        /// 只影响「补空」用哪个源先填。
        /// </summary>
        public static readonly string[] All =
        {
            Bangumi, MangaUpdates, MangaDex, MangaBaka, AniList, Mal, Kxx
        };

        // ------------------------------------------------------------ 语言优先级
        // 语言代码直接用 BCP-47 的粗粒度写法，够用且好读：
        //   zh-Hans 简体中文 / zh-Hant 繁体中文 / ja 日文 / en 英文
        public static string[] LangPriority = { "zh-Hans", "zh-Hant", "en" };

        /// <summary>没抓到优先级语言时，是否允许用其他语言的源补。</summary>
        public static bool AllowOtherLang = true;

        // ------------------------------------------------------------ 搜索名字顺序
        /// <summary>
        /// 拿哪个名字去搜 / 去判同一本：默认 中文名 → 英文名 → 原名，可在设置里手动排序。
        /// 主力库是 Bangumi（中文条目表现最好），所以默认中文在前；跨语言库搜不到时自动落到后面的名字。
        /// </summary>
        public static string[] NameOrder = { "chinese", "english", "original" };

        /// <summary>
        /// 「认定是同一本」的最低标题分（百分比）。默认 100 = 必须完全同名才补。
        ///
        /// 之前只靠「严格 / 宽松」两个布尔值兜，76% 这种「候选标题里包含搜索词」的
        /// 弱证据，只要作者或年份随便沾一项就能凑够 2 分过审 —— 于是搜「EVANGELION四格新世纪」
        /// 把《Neon Genesis Evangelion》整组（英文名/作者/分级/阅读方向）补了进来。
        /// 分数摆到明面上：低于这个数一律不认，边界不用再猜。
        /// </summary>
        public static int MatchScore = 100;

        /* 人工锁定：某个系列在某个库里到底对应哪一条。
           自动匹配做得再保守，也总有「这个库根本没有这本书」「它在别的库叫另一个名字」的情况 ——
           此时搜索只会返回一堆同名热门条目，靠分数闸门只能保证「不写错」，救不回「写得对」。
           唯一的解法是让人指着说「就是这条」：锁定的源不再搜索，直接用这条的详情补空，
           也就跳过了同一作品判定（人已经确认过，不需要程序再猜）。

           key 用主库键 + 主库 id（bangumi:419814），不用书名 —— 书名会改、
           而且同一部作品在磁盘上的系列名和主库标题未必一致。 */
        public static Dictionary<string, Dictionary<string, PinEntry>> Pins =
            new Dictionary<string, Dictionary<string, PinEntry>>(StringComparer.OrdinalIgnoreCase);

        public sealed class PinEntry
        {
            public string Id = "";
            public string Title = "";
        }

        /// <summary>从配置里读回锁定表。值是 { "id": ..., "title": ... }。</summary>
        public static void ApplyPins(Dictionary<string, object> cfg)
        {
            Pins.Clear();
            if (cfg == null) return;
            object raw;
            if (!cfg.TryGetValue("scrape_pins", out raw)) return;
            var all = raw as Dictionary<string, object>;
            if (all == null) return;

            foreach (var kv in all)
            {
                if (string.IsNullOrEmpty(kv.Key)) continue;
                var inner = kv.Value as Dictionary<string, object>;
                if (inner == null) continue;
                var map = new Dictionary<string, PinEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var iv in inner)
                {
                    if (string.IsNullOrEmpty(iv.Key)) continue;
                    var entry = new PinEntry();
                    var one = iv.Value as Dictionary<string, object>;
                    if (one != null)
                    {
                        entry.Id = (Core.GetStr(one, "id", "") ?? "").Trim();
                        entry.Title = (Core.GetStr(one, "title", "") ?? "").Trim();
                    }
                    else
                    {
                        entry.Id = (iv.Value as string ?? "").Trim();   // 早期写法只存 id
                    }
                    if (entry.Id.Length > 0) map[iv.Key] = entry;
                }
                if (map.Count > 0) Pins[kv.Key] = map;
            }
        }

        /// <summary>
        /// 把「手填的一串东西」收成纯 id。用户常常直接粘整条网址（或者复制时带了标题），
        /// 原样写进 &lt;MangaDexId&gt; 会变成一坨 URL，下次既认不出也用不了。
        /// 认不出就原样返回（比如 MangaUpdates 的短码，宁可留着也别吞掉）。
        /// </summary>
        public static string NormalizeId(string source, string raw)
        {
            var s = (raw ?? "").Trim().Trim('"', '\'', '<', '>', ' ');
            if (s.Length == 0) return "";
            if (s.StartsWith("http", StringComparison.OrdinalIgnoreCase)) s = s.TrimEnd('/');

            string hit;
            switch (source)
            {
                case Bangumi:
                    if (Regex.IsMatch(s, @"^\d+$")) return s;
                    hit = Regex.Match(s, @"(?:subject|subjects)/(\d+)", RegexOptions.IgnoreCase).Groups[1].Value;
                    return hit.Length > 0 ? hit : s;
                case MangaDex:
                    if (Regex.IsMatch(s, @"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$"))
                        return s.ToLowerInvariant();
                    hit = Regex.Match(s, @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})").Groups[1].Value;
                    return hit.Length > 0 ? hit.ToLowerInvariant() : s;
                case Kxx:
                    /* KMOE 的条目 id 有数字也有十六进制短码（6179bf），两种都要认；
                       以前只认 \d+，整条网址形式会被原样当成 id 塞进 /c/…htm → 404 */
                    if (Regex.IsMatch(s, @"^[0-9A-Za-z]+$")) return s;
                    hit = Regex.Match(s, @"/(?:c|comic)/([0-9A-Za-z]+)\.htm", RegexOptions.IgnoreCase).Groups[1].Value;
                    return hit.Length > 0 ? hit : s;
                case MangaUpdates:
                    if (Regex.IsMatch(s, @"^\d+$")) return s;
                    hit = Regex.Match(s, @"/series/([^/?#\s]+)", RegexOptions.IgnoreCase).Groups[1].Value;
                    return hit.Length > 0 ? hit : s;
                case AniList:
                    hit = Regex.Match(s, @"/manga/(\d+)", RegexOptions.IgnoreCase).Groups[1].Value;
                    if (hit.Length > 0) return hit;
                    return Regex.Replace(s, "[^0-9]", "");
                case Mal:
                    hit = Regex.Match(s, @"/manga/(\d+)", RegexOptions.IgnoreCase).Groups[1].Value;
                    if (hit.Length > 0) return hit;
                    return Regex.Replace(s, "[^0-9]", "");
                case MangaBaka:
                    hit = Regex.Match(s, @"/manga/(\d+)", RegexOptions.IgnoreCase).Groups[1].Value;
                    return hit.Length > 0 ? hit : s;
                default:
                    return s;
            }
        }

        /// <summary>写盘前把所有外部 id 收成纯 id（表单里可能粘的是整条网址）。</summary>
        public static void CleanIds(Metadata m)
        {
            if (m == null) return;
            m.BangumiId = NormalizeId(Bangumi, m.BangumiId);
            m.MangaUpdatesId = NormalizeId(MangaUpdates, m.MangaUpdatesId);
            m.MangaDexId = NormalizeId(MangaDex, m.MangaDexId);
            m.KxxId = NormalizeId(Kxx, m.KxxId);
            m.AniListId = NormalizeId(AniList, m.AniListId);
            m.MalId = NormalizeId(Mal, m.MalId);
            m.MangaBakaId = NormalizeId(MangaBaka, m.MangaBakaId);
        }

        public static string PinId(string key, string source)        {
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(source)) return "";
            Dictionary<string, PinEntry> map;
            if (!Pins.TryGetValue(key, out map) || map == null) return "";
            PinEntry e;
            return map.TryGetValue(source, out e) && e != null ? (e.Id ?? "") : "";
        }

        /// <summary>某个系列的锁定表：源 → { id, title }，直接给页面渲染。</summary>
        public static Dictionary<string, object> PinMap(string key)
        {
            var res = new Dictionary<string, object>();
            if (string.IsNullOrEmpty(key)) return res;
            Dictionary<string, PinEntry> map;
            if (!Pins.TryGetValue(key, out map) || map == null) return res;
            foreach (var kv in map)
                res[kv.Key] = new Dictionary<string, object>
                {
                    {"id", kv.Value.Id}, {"title", kv.Value.Title}
                };
            return res;
        }

        public static void ApplyLangConfig(Dictionary<string, object> cfg)
        {
            int min = 100;
            var raw = (Core.GetStr(cfg, "scrape_min_score", "") ?? "").Trim();
            if (raw.EndsWith("%")) raw = raw.Substring(0, raw.Length - 1).Trim();
            if (int.TryParse(raw, out min))
                MatchScore = Math.Max(50, Math.Min(100, min));
            else
                MatchScore = 100;      // 没填 / 填错：回到「必须完全同名」

            var arr = Core.GetList(cfg, "lang_priority");
            var list = new List<string>();
            foreach (var one in arr)
            {
                var v = NormalizeLang(one);
                if (v.Length > 0 && !list.Contains(v)) list.Add(v);
            }
            if (list.Count == 0) list.AddRange(new[] { "zh-Hans", "zh-Hant", "en" });
            LangPriority = list.ToArray();
            AllowOtherLang = Core.GetBool(cfg, "lang_fill_other", true);

            /* 搜索 / 匹配时先拿哪个名字去撞：中文名 → 英文名 → 原名（默认），可手动排序。
               默认中文在前是因为主力库是 Bangumi、目的是拿中文元数据；
               但跨语言库里中文名常常一条都搜不到，这时才轮到英文名、原名。 */
            var order = Core.GetList(cfg, "scrape_name_order");
            var names = new List<string>();
            foreach (var one in order)
            {
                var v = NormalizeNameKind(one);
                if (v.Length > 0 && !names.Contains(v)) names.Add(v);
            }
            if (names.Count == 0) names.AddRange(new[] { "chinese", "english", "original" });
            NameOrder = names.ToArray();
        }

        /// <summary>名字种类的合法值：chinese / english / original（兼容旧写法 zh / en / jp）。</summary>
        public static string NormalizeNameKind(string v)
        {
            var s = (v ?? "").Trim().ToLowerInvariant();
            if (s == "chinese" || s == "zh" || s == "zh-hans" || s == "zh-hant" || s == "cn") return "chinese";
            if (s == "english" || s == "en") return "english";
            if (s == "original" || s == "jp" || s == "ja" || s == "raw") return "original";
            return "";
        }

        public static string NameKindLabel(string k)
        {
            switch (NormalizeNameKind(k))
            {
                case "chinese": return "中文名";
                case "english": return "英文名";
                case "original": return "原名";
            }
            return k;
        }

        /// <summary>按设置里的顺序挑出可用于搜索的名字（去空、去重）。</summary>
        public static List<string> SearchNames(Metadata m)
        {
            var list = new List<string>();
            if (m == null) return list;
            /* KMOE 站名排最前：它是站上的原始写法（`EVA:碇真嗣侦探日记`），
               而系列名常常是转换时被合法化过的目录名（`EVA_碇真嗣侦探日记`），
               拿后者去搜，下划线会当成关键词的一部分，命中率明显更差。 */
            var kmoe = (m.KmoeName ?? "").Trim();
            if (kmoe.Length > 0) list.Add(kmoe);
            foreach (var k in NameOrder)
            {
                var v = PickName(m, k);
                if (!string.IsNullOrEmpty(v) && !list.Contains(v)) list.Add(v);
            }
            // 一个都没挑到（三个字段全空）：退回系列名，至少别让搜索直接空转
            if (list.Count == 0 && !string.IsNullOrEmpty(m.Series)) list.Add(m.Series);
            return list;
        }

        /// <summary>
        /// 某一类名字取哪一个字段：中文名优先 SeriesChinese，没有就看显示名够不够「中文」；
        /// 英文名优先 SeriesEnglish（字段定义就是英文），其次是拉丁字母的系列名。
        /// </summary>
        static string PickName(Metadata m, string kind)
        {
            switch (NormalizeNameKind(kind))
            {
                case "chinese":
                    if (!string.IsNullOrEmpty(m.SeriesChinese)) return m.SeriesChinese.Trim();
                    if (Metadata.HasChinese(m.LocalizedSeries)) return m.LocalizedSeries.Trim();
                    if (Metadata.HasChinese(m.Series)) return m.Series.Trim();
                    return "";
                case "english":
                    if (!string.IsNullOrEmpty(m.SeriesEnglish)) return m.SeriesEnglish.Trim();
                    if (IsAsciiTitle(m.Series)) return m.Series.Trim();
                    return "";
                case "original":
                    if (!string.IsNullOrEmpty(m.SeriesOriginal)) return m.SeriesOriginal.Trim();
                    // 原名没单独存时，系列名只在它确实不是中文、也不是纯英文时才算原名
                    if (!Metadata.HasChinese(m.Series) && !IsAsciiTitle(m.Series)) return m.Series.Trim();
                    return "";
            }
            return "";
        }

        public static string NormalizeLang(string v)
        {
            var s = (v ?? "").Trim().ToLowerInvariant();
            if (s.Length == 0) return "";
            if (s == "zh" || s == "zh-cn" || s == "zh-sg" || s == "chs" || s == "sc") return "zh-Hans";
            if (s == "zh-tw" || s == "zh-hk" || s == "zh-mo" || s == "cht" || s == "tc") return "zh-Hant";
            if (s == "ja" || s == "jp" || s == "jpn") return "ja";
            if (s == "en" || s == "eng") return "en";
            if (s == "ko" || s == "kor") return "ko";
            return s;
        }

        public static string LangLabel(string lang)
        {
            switch (NormalizeLang(lang))
            {
                case "zh-Hans": return "简体中文";
                case "zh-Hant": return "繁体中文";
                case "ja": return "日文";
                case "en": return "英文";
                case "ko": return "韩文";
            }
            return lang;
        }

        /// <summary>某个源返回的内容主要是什么语言 —— 决定它在补空队列里的位置。</summary>
        public static string LangOf(string source)
        {
            switch (source)
            {
                case Bangumi: return "zh-Hans";      // 中文站，summary / 标签都是中文
                case Kxx: return "zh-Hant";          // 繁体站，取值时转简体
                default: return "en";                // MangaUpdates / MangaDex 默认 / MangaBaka / AniList / MAL
            }
        }

        /// <summary>
        /// 源在补空队列里的语言等级：0 = 优先级最高。
        /// Kxx.Moe 是「兜底库」，不管语言排第几都放到队列最后 —— 它只补别人都没有的字段。
        /// </summary>
        static int LangRank(string source)
        {
            if (source == Kxx) return LangPriority.Length + 1;

            var lang = LangOf(source);
            int i = Array.IndexOf(LangPriority, lang);
            if (i >= 0) return i;
            if (lang == "zh-Hans" && Array.IndexOf(LangPriority, "zh-Hant") >= 0)
                return Array.IndexOf(LangPriority, "zh-Hant");
            if (lang == "zh-Hant" && Array.IndexOf(LangPriority, "zh-Hans") >= 0)
                return Array.IndexOf(LangPriority, "zh-Hans");
            return LangPriority.Length + 2;
        }

        /// <summary>
        /// 该源是否允许参与补空（按「允许其他语言补全」开关）。
        /// 判定看真实内容语言，不看排队顺序 —— 兜底库的语言在列表里就允许。
        /// </summary>
        public static bool LangAllowed(string source)
        {
            var lang = LangOf(source);
            if (Array.IndexOf(LangPriority, lang) >= 0) return true;
            if (lang == "zh-Hans" && Array.IndexOf(LangPriority, "zh-Hant") >= 0) return true;
            if (lang == "zh-Hant" && Array.IndexOf(LangPriority, "zh-Hans") >= 0) return true;
            return AllowOtherLang;
        }


        // ------------------------------------------------------------ 可配置的接口地址
        // 部分网络环境下 api.bgm.tv / bgm.tv 直连不稳，用户可以在设置里换成镜像。
        // 默认值与官方一致；换成自定义地址后，搜索 / 详情 / ISBN 全部跟着走。
        public static string ApiBase = "https://api.bgm.tv";
        public static string WebBase = "https://bgm.tv";

        // 其余几个源也都允许改地址：MangaBaka 从 api.mangabaka.dev 迁到了 .org，
        // Kxx.Moe 的域名更是会换（kzo.moe / kxx.moe 都见过），写死必然失效。
        public static string MangaBakaBase = "https://api.mangabaka.org";
        public static string AniListBase = "https://graphql.anilist.co";
        public static string MalBase = "https://api.myanimelist.net/v2";
        public static string KxxBase = "https://kxx.moe";

        /// <summary>KxxBase 的主机名（设置里可以改成别的镜像域名）。</summary>
        static string KxxHostOf()
        {
            Uri u;
            if (Uri.TryCreate(KxxBase, UriKind.Absolute, out u)) return u.Host.ToLowerInvariant();
            return "";
        }
        public static string KxxCookie = "";
        public static string MalClientId = "";

        public static void ApplyEndpoints(Dictionary<string, object> cfg)
        {
            var api = NormalizeBase(Core.GetStr(cfg, "bangumi_api_base", ""), "https://api.bgm.tv");
            var web = NormalizeBase(Core.GetStr(cfg, "bangumi_web_base", ""), "https://bgm.tv");
            MangaBakaBase = NormalizeBase(Core.GetStr(cfg, "mangabaka_base", ""), "https://api.mangabaka.org");
            AniListBase = NormalizeBase(Core.GetStr(cfg, "anilist_base", ""), "https://graphql.anilist.co");
            MalBase = NormalizeBase(Core.GetStr(cfg, "mal_base", ""), "https://api.myanimelist.net/v2");
            KxxBase = NormalizeBase(Core.GetStr(cfg, "kxx_base", ""), "https://kxx.moe");
            KxxCookie = NormalizeCookie(Core.GetStr(cfg, "kxx_cookie", ""));
            MalClientId = (Core.GetStr(cfg, "mal_client_id", "") ?? "").Trim();

            // 设置是每次保存都整体回写的，地址没变就别清缓存，否则一旦输入就白等一次网络
            if (api == ApiBase && web == WebBase) return;
            ApiBase = api;
            WebBase = web;
            ClearBangumiCache();
        }

        public static string NormalizeBase(string v, string fallback)
        {
            var s = (v ?? "").Trim();
            if (s.Length == 0) return fallback;
            if (!s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                && !s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) s = "https://" + s;
            return s.TrimEnd('/');
        }

        /// <summary>
        /// Cookie 文本规范化。浏览器里抄出来的形态很杂：
        /// 有的带 "Cookie:" 前缀、有的分好几行（VLIBSID / VOLSKEY / VOLSESS 各一行）、
        /// 有的分号后面没空格、有的从 DevTools 表格视图复制成「键&lt;TAB&gt;值」。
        /// HttpWebRequest 的头部值里不允许出现 CR/LF，原样塞进 Headers.Add 会直接抛异常
        /// （表现为「连接失败」而不是「Cookie 失效」，很难查），所以统一在这里收拢成
        /// 单行 `k=v; k=v` 的规范形态；顺手丢掉不是 k=v 的碎片与重复项。
        /// </summary>
        public static string NormalizeCookie(string raw)
        {
            var s = (raw ?? "").Trim();
            if (s.Length == 0) return "";
            s = Regex.Replace(s, @"^[ \t]*cookie[ \t]*:[ \t]*", "", RegexOptions.IgnoreCase);
            // 换行是「分隔」不是「空格」：分行粘贴的三行如果只折成空格，
            // 会并成一条 `VLIBSID=abc VOLSKEY=def`，值里带着下一个键名，站点永远不认。
            s = Regex.Replace(s, @"[\r\n]+", ";");
            s = s.Replace("\t", " ");

            var parts = new List<string>();
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var seg in s.Split(';'))
            {
                var p = seg.Trim();
                if (p.Length == 0) continue;

                string k, v;
                var eq = p.IndexOf('=');
                if (eq > 0)
                {
                    k = p.Substring(0, eq).Trim();
                    v = p.Substring(eq + 1).Trim().Trim('"');
                }
                else
                {
                    // DevTools 表格视图复制出来是「键<空白>值」，换成 ; 之后只剩空格
                    var sp = p.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (sp.Length != 2) continue;
                    k = sp[0]; v = sp[1].Trim('"');
                }
                // 键必须是 token：`Accept:` / `Accept-Language:` 这类别的请求头会被切成
                // 「Accept: */*」两段，放进来就是一条垃圾 cookie，还占着位置。
                if (!Regex.IsMatch(k, @"^[A-Za-z0-9_\-\.]+$")) continue;
                if (!keys.Add(k)) continue;                  // 同名只留第一份
                parts.Add(k + "=" + v);
            }
            return string.Join("; ", parts.ToArray());
        }

        /// <summary>规范化之后有几个 k=v：给设置页的「测试连接」回显用。</summary>
        public static int CookieCount(string cookie)
        {
            var s = (cookie ?? "").Trim();
            if (s.Length == 0) return 0;
            var n = 0;
            foreach (var seg in s.Split(';'))
                if (seg.IndexOf('=') > 0) n++;
            return n;
        }

        /// <summary>Cookie 里的键名（不含值）：测试连接时回显「认出了哪几项」，值不落日志。</summary>
        public static string CookieNames(string cookie)
        {
            var s = (cookie ?? "").Trim();
            if (s.Length == 0) return "";
            var list = new List<string>();
            foreach (var seg in s.Split(';'))
            {
                var p = seg.Trim();
                var eq = p.IndexOf('=');
                if (eq <= 0) continue;
                list.Add(p.Substring(0, eq).Trim());
            }
            return string.Join(" + ", list.ToArray());
        }

        public static string ApiUrl(string path)
        {
            return ApiBase + (path != null && path.StartsWith("/") ? path : "/" + (path ?? ""));
        }

        public static string WebUrl(string path)
        {
            return WebBase + (path != null && path.StartsWith("/") ? path : "/" + (path ?? ""));
        }

        public static string LabelOf(string key)
        {
            switch (key)
            {
                case Bangumi: return "Bangumi";
                case MangaUpdates: return "MangaUpdates";
                case MangaDex: return "MangaDex";
                case MangaBaka: return "MangaBaka";
                case AniList: return "AniList";
                case Mal: return "MAL";
                case Kxx: return "KMOE";
            }
            return key;
        }

        /// <summary>
        /// 某一条目在站点上的地址。「预览」按钮要给出可点开的链接，就靠它。
        /// 前端也有一份同样的映射（dbPath），两边改动要一起改。
        /// </summary>
        public static string EntryUrl(string source, string id)
        {
            if (string.IsNullOrEmpty(id)) return "";
            var q = Uri.EscapeDataString(id);
            switch (source)
            {
                case Bangumi: return WebBase + "/subject/" + q;
                case MangaUpdates: return "https://www.mangaupdates.com/series/" + q;
                case MangaDex: return "https://mangadex.org/title/" + q;
                case Kxx: return (KxxBase ?? "https://kxx.moe").TrimEnd('/') + "/c/" + q + ".htm";
                case MangaBaka: return "https://mangabaka.org/manga/" + q;
                case AniList: return "https://anilist.co/manga/" + q;
                case Mal: return "https://myanimelist.net/manga/" + q;
            }
            return "";
        }

        /// <summary>搜索框里贴的是站点条目链接（而不是书名）时走直取流程。</summary>
        public static bool LooksLikeUrl(string term)
        {
            if (string.IsNullOrEmpty(term)) return false;
            var s = term.Trim();
            if (!s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                && !s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;
            Uri u;
            return Uri.TryCreate(s, UriKind.Absolute, out u)
                && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps);
        }

        /// <summary>
        /// 从条目链接直接定位：只认三个源自己域名下的条目地址。
        /// 解析不出来就抛错给页面显示，不能默默变成「没有结果」。
        /// </summary>
        public static List<Candidate> SearchUrl(string url, Action<string> log)
        {
            Uri u;
            if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out u))
                throw new FormatException("链接无法解析，请检查是否复制完整");

            var host = u.Host.ToLowerInvariant();
            if (host.StartsWith("www.") || host.StartsWith("api.")) host = host.Substring(host.IndexOf('.') + 1);
            var path = u.AbsolutePath ?? "";

            string source = "", id = "";
            Metadata m = null;

            if (host == "bgm.tv" || host == "bangumi.tv" || host == "chobits.tv")
            {
                var mm = Regex.Match(path, @"/(?:subject|subjects)/(\d+)", RegexOptions.IgnoreCase);
                if (!mm.Success) throw new FormatException("不是 Bangumi 条目链接（需要 bgm.tv/subject/数字）");
                source = Bangumi; id = mm.Groups[1].Value;
                m = FetchBangumi(id);
            }
            else if (host == "mangadex.org")
            {
                var mm = Regex.Match(path, @"/(?:title|manga)/([0-9a-fA-F]{8}-[0-9a-fA-F-]{27})", RegexOptions.IgnoreCase);
                if (!mm.Success) throw new FormatException("不是 MangaDex 条目链接（需要 mangadex.org/title/UUID）");
                source = MangaDex; id = mm.Groups[1].Value.ToLowerInvariant();
                m = FetchMangaDex(id);
            }
            else if (host == "mangaupdates.com")
            {
                var mm = Regex.Match(path, @"/series/([^/?#]+)", RegexOptions.IgnoreCase);
                if (!mm.Success) throw new FormatException("不是 MangaUpdates 条目链接（需要 mangaupdates.com/series/…）");
                id = Uri.UnescapeDataString(mm.Groups[1].Value);
                if (!Regex.IsMatch(id, @"^\d+$"))
                {
                    // 站点链接用的是短码，API 只认数字 id：从页面的结构化数据里取 identifier。
                    var page = Net.GetText("https://www.mangaupdates.com/series/" + Uri.EscapeDataString(id), 15000);
                    var im = string.IsNullOrEmpty(page) ? null : Regex.Match(page, "\"identifier\"\\s*:\\s*(\\d+)");
                    if (im == null || !im.Success)
                        throw new FormatException("没能从这个 MangaUpdates 链接里找到条目 id，请改用标题搜索");
                    id = im.Groups[1].Value;
                }
                source = MangaUpdates;
                m = FetchMangaUpdates(id);
            }
            else if (host == "kzo.moe" || host == "kxx.moe" || host == KxxHostOf())
            {
                // 详情页是 /c/<id>.htm（老的 /comic/<id>.htm 已经 404，但留着无妨，
                // 用户可能从旧书签里粘过来）。**id 不一定是纯数字**：实测 /c/6179bf.htm
                // 就是十六进制短码，只认 \d+ 会把这一整条链接判成「不是 KMOE 条目链接」。
                var mm = Regex.Match(path, @"/(?:c|comic)/([0-9A-Za-z]+)\.htm", RegexOptions.IgnoreCase);
                if (!mm.Success) throw new FormatException("不是 KMOE 条目链接（需要 /c/<id>.htm）");
                source = Kxx; id = mm.Groups[1].Value;
                m = FetchKxx(id);
            }
            else throw new FormatException("暂不支持这个站点：" + u.Host + "（支持 Bangumi / MangaUpdates / MangaDex / KMOE）");

            if (m == null) throw new FormatException("这个链接没有返回条目详情，请确认地址或稍后重试");
            Finalize(m);

            var names = NamesOf(m).ToArray();
            var list = new List<Candidate>();
            list.Add(new Candidate
            {
                Source = source,
                Id = id,
                Title = m.Series,
                TitleAlt = names.Length > 1 ? names[1] : "",
                Aliases = string.Join("|", names),
                Year = m.Year,
                CoverUrl = m.CoverUrl,
                Summary = m.Summary,
                Score = 1.0
            });
            if (log != null) log("链接直取：" + LabelOf(source) + " #" + id + " " + m.Series);
            return list;
        }

        public static List<Candidate> Search(string term, List<string> sources, Action<string> log)
        {
            var all = new List<Candidate>();
            if (string.IsNullOrEmpty(term)) return all;
            if (LooksLikeUrl(term))
            {
                try { return SearchUrl(term, log); }
                catch (Exception ex)
                {
                    if (log != null) log("链接直取失败：" + ex.Message);
                    throw;
                }
            }
            if (sources == null || sources.Count == 0) sources = All.ToList();

            // 目录名常带卷号/括号/出版社前缀，原样搜 API 会零命中。
            // 先用原词，再退到剥掉这些噪音的变体；同一个源凑够结果就停，别把请求数翻几倍。
            var terms = SearchTerms(term);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var src in sources)
            {
                int found = 0;
                // API 挂掉时 Bangumi 每多一个变体就是一次站内搜索；只保留原词和去噪词。
                var useTerms = (src == Bangumi && DateTime.Now < _bangumiApiRetryAt)
                             ? terms.Take(2).ToList() : terms;
                foreach (var t in useTerms)
                {
                    List<Candidate> part = null;
                    try
                    {
                        part = CachedSearch(src, t, log);
                    }
                    catch (Exception ex)
                    {
                        if (log != null) log("查询 " + LabelOf(src) + " 失败：" + ex.Message);
                    }

                    if (part == null) continue;
                    foreach (var c in part)
                    {
                        if (!seen.Add(c.Source + ":" + c.Id)) continue;
                        // 用任一变体算分取最高：目录名里的噪音不该把真实标题拉低。
                        // 但「按 Bangumi 原名一字不差搜」的那条必须排在带头衔的短标题前面。
                        double sc = 0;
                        foreach (var q in terms) sc = Math.Max(sc, Score(q, c.Title, c.TitleAlt, c.Aliases));
                        var full = Score(term, c.Title, c.TitleAlt, c.Aliases);
                        c.ExactHit = full >= 0.999;
                        c.Score = sc;
                        all.Add(c);
                        found++;
                    }
                    if (found >= 12) break;
                }
            }

            // 精确整串命中优先，其次匹配度；同分时保持「源顺序」（Bangumi 在前）
            return all.OrderByDescending(x => x.ExactHit)
                      .ThenByDescending(x => x.Score)
                      .ThenBy(x => Array.IndexOf(All, x.Source))
                      .ThenBy(x => x.Title, StringComparer.OrdinalIgnoreCase)
                      .ToList();
        }

        // 补空时同一个词会被多个名称/来源反复命中；缓存 5 分钟，返回副本避免互相改分。
        static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Tuple<DateTime, List<Candidate>>> SearchCache =
            new System.Collections.Concurrent.ConcurrentDictionary<string, Tuple<DateTime, List<Candidate>>>();

        static List<Candidate> CachedSearch(string src, string term, Action<string> log)
        {
            var key = src + "\u0001" + term;
            Tuple<DateTime, List<Candidate>> hit;
            if (SearchCache.TryGetValue(key, out hit) && DateTime.Now < hit.Item1)
                return hit.Item2.Select(c => c.Clone()).ToList();

            List<Candidate> part;
            if (src == Bangumi) part = SearchBangumi(term, log);
            else if (src == MangaUpdates) part = SearchMangaUpdates(term, log);
            else if (src == MangaDex) part = SearchMangaDex(term, log);
            else if (src == MangaBaka) part = SearchMangaBaka(term, log);
            else if (src == AniList) part = SearchAniList(term, log);
            else if (src == Mal) part = SearchMal(term, log);
            else if (src == Kxx) part = SearchKxx(term, log);
            else part = new List<Candidate>();

            if (part != null)
            {
                var stored = part.Select(c => c.Clone()).ToList();
                SearchCache[key] = Tuple.Create(DateTime.Now.AddMinutes(5), stored);
                return part;
            }
            return null;
        }

        /// <summary>搜索词的几个变体：原词 → 去括号/卷号 → 去空格 → 最长一段。</summary>
        static List<string> SearchTerms(string term)
        {
            var list = new List<string>();
            AddTerm(list, term);

            var core = Regex.Replace(term ?? "", @"[\[【（(][^\]】）)]{0,40}[\]】）)]", " ");
            core = Regex.Replace(core, @"\s*(?:vol\.?|第)?\s*\d{1,3}\s*(?:卷|册|话|話|集)?\s*$", "", RegexOptions.IgnoreCase);
            core = Regex.Replace(core, @"\s*(?:全|共)\s*\d{1,3}\s*(?:卷|册)\s*$", "");
            AddTerm(list, core);
            AddTerm(list, Regex.Replace(core, @"\s+", ""));

            var segs = Regex.Split(core ?? "", @"[\s\-_|/]+")
                            .Where(s => s.Length >= 2)
                            .OrderByDescending(s => s.Length)
                            .Take(1);
            foreach (var seg in segs) AddTerm(list, seg);
            return list.Take(4).ToList();
        }

        static void AddTerm(List<string> list, string s)
        {
            var v = (s ?? "").Trim();
            if (v.Length >= 2 && !list.Contains(v, StringComparer.OrdinalIgnoreCase)) list.Add(v);
        }

        // ------------------------------------------------------------ 类型过滤
        /// <summary>这些来源会混进小说 / 轻小说，抓取前要先剔除，否则会把小说条目当成漫画。</summary>
        static bool IsNovelWork(string kind)
        {
            var t = (kind ?? "").Trim().ToLowerInvariant().Replace('-', '_').Replace(' ', '_');
            if (t.Length == 0) return false;
            return t.Contains("novel") || t == "book" || t == "text" || t == "prose";
        }

        /// <summary>Bangumi 书籍条目里的小说 / 轻小说（platform 可能是「小说」「小說」「轻小说」等）。</summary>
        static bool IsBangumiNovelPlatform(string platform)
        {
            var t = (platform ?? "").Trim();
            return t.IndexOf("小说", StringComparison.Ordinal) >= 0
                || t.IndexOf("小說", StringComparison.Ordinal) >= 0;
        }

        // ------------------------------------------------------------ 匹配度
        /// <summary>
        /// 关键词与标题的相似度。中文没有词边界，做不了分词，所以用「去掉标点后的整串比较 + 二元组重合度」，
        /// 比单纯 contains 稳，也不需要额外词典。
        /// </summary>
        public static double Score(string term, string title, string alt)
        {
            return Score(term, title, alt, "");
        }

        /// <summary>
        /// aliases 是候选的全部别名（各语言标题）。中文名去搜 MangaDex 时主标题是英文，
        /// 只比主标题必然 0 分；别名里有原文名就能命中，补字段才不会白跑。
        /// </summary>
        public static double Score(string term, string title, string alt, string aliases)
        {
            var t = Norm(term);
            if (t.Length == 0) return 0;

            var pool = new List<string>();
            pool.Add(title);
            pool.Add(alt);
            if (!string.IsNullOrEmpty(aliases))
                pool.AddRange(aliases.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries));

            double best = 0;
            foreach (var raw in pool)
            {
                var s = Norm(raw);
                if (s.Length == 0) continue;

                if (s == t) best = Math.Max(best, 1.0);
                else if (s.StartsWith(t) || t.StartsWith(s))
                {
                    /* 前缀只有在长度接近时才算证据：残缺的 "Evangelion" 是
                       "Evangelion: 3.0 (-120min.)" 的前缀，但显然不是同一本。
                       短于对方一半的串按半个信号算。 */
                    var r = Math.Min(t.Length, s.Length) / (double)Math.Max(t.Length, s.Length);
                    best = Math.Max(best, r < 0.5 ? 0.5 : 0.86);
                }
                else if (s.IndexOf(t, StringComparison.Ordinal) >= 0)
                {
                    /* 「包含」同理。真实事故：包内英文名被写成残缺的 "Evangelion"，
                       而 EVA 本体的完整标题 "Neon Genesis Evangelion" 一定包含它 ——
                       每次补空都先撞一次 EVA 本体（76%），整条链路被一个残缺名带偏。
                       短于对方一半的查询串只给半个分。 */
                    best = Math.Max(best, t.Length * 2 < s.Length ? 0.38 : 0.76);
                }
                else best = Math.Max(best, Math.Max(Dice(t, s) * 0.9, AbbrevSame(t, s) ? 1.0 : 0));
            }
            return Math.Round(best, 3);
        }

        /// <summary>
        /// 「缩写前缀 + 同一核心书名」当成同一本。
        ///
        /// 真实场景：Bangumi 上叫「新世纪福音战士 碇真嗣侦探日记」，Kxx.Moe 上叫「EVA:碇真嗣偵探日記」——
        /// 系列名被缩成三个字母，核心书名一字不差。二元组相似度只有 54%，100% 的闸门永远过不了，
        /// 于是自动匹配直接报「Kxx.Moe 未匹配到」，用户只能手填 id。
        ///
        /// 限定得很死，避免变成「包含就算同一本」：
        /// 1. 公共**后缀**（核心书名）至少 6 个字 —— 太短的后缀（「使徒来袭」）不认；
        /// 2. 短的一方去掉这段后缀后，剩下的前缀必须非空且不超过 3 个字母数字（EVA / NG / SF 这类缩写）；
        /// 3. 后缀要占短的一方一半以上。
        /// 这样「新世纪福音战士」对「新世纪福音战士 碇真嗣侦探日记」这种前缀关系不会被误判
        /// （那两者的公共部分在**开头**，后缀是「战士」对「日记」，根本对不上）。
        /// </summary>
        static bool AbbrevSame(string a, string b)
        {
            if (a.Length < 7 || b.Length < 7) return false;
            int n = 0;
            while (n < a.Length && n < b.Length && a[a.Length - 1 - n] == b[b.Length - 1 - n]) n++;
            if (n < 6) return false;

            var shortSide = a.Length <= b.Length ? a : b;
            var prefix = shortSide.Substring(0, shortSide.Length - n);
            if (prefix.Length == 0 || prefix.Length > 3) return false;
            foreach (var c in prefix)
                if (c > 127 || !char.IsLetterOrDigit(c)) return false;
            return n * 10 >= shortSide.Length * 5;
        }

        static string Norm(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            /* 繁简先归一：Kxx.Moe 全站繁体（「老師的星期五」），Bangumi 是简体（「老师的星期五」），
               不归一的话二元组只重合一半，同一部作品算出来才 54%，Kxx 永远补不进来。
               作者名、出版社名同理（「ダヨオ」不受影响，繁体社名才受益）。 */
            s = Chinese.ToSimplified(s, true);
            var sb = new StringBuilder(s.Length);
            foreach (var c in s.ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            }
            return sb.ToString();
        }

        static double Dice(string a, string b)
        {
            if (a.Length < 2 || b.Length < 2) return 0;
            var map = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < a.Length - 1; i++)
            {
                var g = a.Substring(i, 2);
                map[g] = map.ContainsKey(g) ? map[g] + 1 : 1;
            }
            int hit = 0, total = 0;
            for (int i = 0; i < b.Length - 1; i++)
            {
                var g = b.Substring(i, 2);
                total++;
                if (map.ContainsKey(g) && map[g] > 0) { hit++; map[g]--; }
            }
            return total == 0 ? 0 : 2.0 * hit / (a.Length - 1 + b.Length - 1);
        }

        // ------------------------------------------------------------ 详情
        public static Metadata Fetch(string source, string id, Action<string> log)
        {
            var m = FetchDetails(source, id, log);
            if (m != null && source != Bangumi) m.Year = m.Month = m.Day = "";
            return m;
        }

        // 其他库的年份可供匹配校验，但不作为发布给表单的出版日期。
        static Metadata FetchDetails(string source, string id, Action<string> log)
        {
            try
            {
                Metadata m = null;
                if (source == Bangumi) m = FetchBangumi(id);
                else if (source == MangaUpdates) m = FetchMangaUpdates(id);
                else if (source == MangaDex) m = FetchMangaDex(id);
                else if (source == MangaBaka) m = FetchMangaBaka(id);
                else if (source == AniList) m = FetchAniList(id);
                else if (source == Mal) m = FetchMal(id);
                else if (source == Kxx) m = FetchKxx(id);
                if (m != null) Finalize(m);
                return m;
            }
            catch (Exception ex)
            {
                if (log != null) log("拉取详情失败：" + ex.Message);
            }
            return null;
        }

        /// <summary>
        /// 拉详情，并可选地让其他已勾选的来源「补空」：
        /// 某个条目在 Bangumi 上没有作者、MangaDex 没有出版社，这是数据源本身的缺口，
        /// 不该让用户手填。只在字段为空时补，已有值一律不动（标签/类型做并集）。
        /// strict=false 是用户明确确认过的宽松模式：忽略年份/卷号/ISBN 冲突，但仍要求身份有关联。
        /// </summary>
        /// <summary>这条详情里有哪些关键项（日志用）。</summary>
        public static string BriefFields(Metadata m)
        {
            if (m == null) return "";
            var got = new List<string>();
            foreach (var kv in new[]
            {
                new[] { "原名", m.SeriesOriginal }, new[] { "中文名", m.SeriesChinese },
                new[] { "英文名", m.SeriesEnglish }, new[] { "罗马名", m.SeriesRomaji },
                new[] { "作者", m.Writer }, new[] { "出版社", m.Publisher },
                new[] { "年份", m.Year }, new[] { "卷数", m.Count },
                new[] { "简介", m.Summary }, new[] { "类型", m.Genre }
            })
                if (!string.IsNullOrEmpty((kv[1] ?? "").Trim())) got.Add(kv[0]);
            return string.Join("、", got);
        }

        internal static void LogScrapeSource(Action<string> log, string source, string id, Metadata m, string how)
        {
            if (log == null) return;
            var label = LabelOf(source);
            log("命中\t" + label + " #" + id + "《" + m.Series + "》（" + how + "）");
            var fields = BriefFields(m);
            if (fields.Length > 0) log("获取\t" + label + "：" + fields);
        }

        public static Metadata FetchMerged(string source, string id, string term,
                                           List<string> sources, Action<string> log, bool strict = true,
                                           int minScore = -1, Dictionary<string, string> known = null,
                                           string kmoeName = null)
        {
            if (minScore < 0) minScore = MatchScore;   // 调用方没传就跟着设置走
            var m = FetchDetails(source, id, log);
            if (m == null) return null;
            var matchYear = m.Year;
            if (source != Bangumi) m.Year = m.Month = m.Day = "";
            /* 页面上那格「KMOE 站名」是用户从 KMOE 抄下来的原名（繁体、带 `:`），
               而主库给的中文名往往对不上站内标题 —— 补空时拿中文名去搜 KMOE 基本搜不到。
               主库自己没给站名时，用用户填的那份去搜（SearchNames 里 KMOE 站名排第一）。 */
            var kmoeKey = Norm(kmoeName);
            if (string.IsNullOrEmpty(m.KmoeName) && !string.IsNullOrEmpty(kmoeName))
                m.KmoeName = kmoeName.Trim();
            LogScrapeSource(log, source, id, m, "主库");
            if (sources == null || sources.Count == 0) return m;

            // 补空队列按「语言优先级」排，而不是按用户勾选顺序：
            // 主库（Bangumi）已经给过的字段不会被覆盖，这里决定的是「谁先补空」。
            // 不在优先级列表里的源，只有允许其他语言补全时才参与，且排在最后。
            var queue = new List<string>();
            foreach (var s in sources.Where(x => !string.IsNullOrEmpty(x)).Distinct())
            {
                if (s == source) continue;
                if (!LangAllowed(s))
                {
                    if (log != null) log("跳过\t" + LabelOf(s) + "：语言（" + LangLabel(LangOf(s))
                                       + "）不在优先级列表内，且未允许其他语言补全");
                    continue;
                }
                queue.Add(s);
            }
            // OrderBy 是稳定排序：同语言的源保持原来的勾选顺序
            queue = queue.OrderBy(LangRank).ToList();
            if (queue.Count == 0) return m;

            // 搜索词先给用户输入的那个，再按设置里的「名字顺序」（默认 中文名 → 英文名 → 原名）：
            // 中文译名在 MangaUpdates / MangaDex 上常常搜不到，反倒是日文原名一搜一个准。
            // 搜索框里贴的是链接时，那个链接不能当关键词用，直接从详情里的各种名字起步。
            var terms = new List<string>();
            var anchor = LooksLikeUrl(term) ? "" : (term ?? "").Trim();
            if (anchor.Length > 0) terms.Add(anchor);
            foreach (var t in SearchNames(m))
                if (!terms.Contains(t)) terms.Add(t);
            foreach (var t in NamesOf(m).Take(2))
                if (!terms.Contains(t)) terms.Add(t);
            if (terms.Count == 0) return m;
            /* 用户没敲词（从系列里存的名字直接进）时，锚点跟着取名顺序走：
               默认中文名 —— 它才是「这本书在中文库里叫什么」，比原名更能认出台版条目。 */
            if (anchor.Length == 0 && terms.Count > 0) anchor = terms[0];

            /* 先核一件事：主库这条到底是不是用户想刮的那本。
               搜索词是用户自己敲的目录名/系列名，主库是他从结果里点的一条 ——
               一旦点错（实测把 2009 年的商品目录当成了「EVANGELION四格新世紀」），
               后面所有源都会围着这个错条目转，日志只写「补了 N 项」，看不出根子在哪。
               所以名字对不上时先明说，并且不再拿这个词去给候选放行：
               否则正确的 Kxx 数据会被补到一本毫不相干的画集上。

               判据只认「名字真的像」（Score ≥ 50%），不认「共同的拉丁词」——
               EVANGELION 这种系列名在这几十本书里都有，拿它当证据等于没证据：
               实测「CR新世紀エヴァンゲリオン パーフェクトグッズカタログ」就是这么混进来的。 */
            bool anchorOk = anchor.Length == 0 || LooksSameTitle(anchor, m);
            if (!anchorOk && log != null)
                log("主库《" + m.Series + "》与搜索词「" + anchor + "」不同（"
                    + Math.Round(Score(anchor, m.Series, "", "") * 100) + "%）：不会用这个词给其他库的候选放行。"
                    + (kmoeKey.Length >= 4 ? "KMOE 单独核对完整站名。" : "请确认主库条目。"));
            var bookAnchor = anchorOk ? anchor : "";

            var tagPicks = new List<TagPick>();
            /* 一条来源被接受后的全部动作（补空 + 留痕）。锁定的源和自动搜到的源都走这里 ——
               同一条链路写成两份，迟早会有一份漏掉「名字留痕」这类保护。 */
            Action<string, Candidate, Metadata, string, string> apply = delegate(string s, Candidate best,
                                                                                Metadata other, string t, string pinned)
            {
                // 标签/类型单独处理，不跟 FillFrom 一起填：
                // 主库（Bangumi）已经给了中文标签时，其他库的英文标签只会把输入框撑长、把
                // 中文挤到看不见 —— 所以「有就不补，没有才补，补优先中文」。
                // 候选先攒起来，等所有来源都核对完再统一挑，避免先勾的英文库抢先占位。
                var g0 = m.Genre; var t0 = m.Tags;
                tagPicks.Add(new TagPick { Source = s, Genre = other.Genre ?? "", Tags = other.Tags ?? "" });

                if (s == Kxx && !string.IsNullOrEmpty(other.KmoeName)) m.KmoeName = other.KmoeName;
                var gaps = GapFields(m);
                /* 这里能换掉的只有一种情况：已有值不是中文、新值含中文，且不是原名/英文名这两项
                   （见 Metadata.FillFrom 的说明）。除此以外一律「有值就不动」——
                   用户明确要求：其他库是对 Bangumi 的补充，不是覆盖。 */
                var upgraded = new List<string>();
                m.FillFrom(other, true, upgraded);
                if (s == Bangumi) { m.Year = other.Year; m.Month = other.Month; m.Day = other.Day; }
                m.Genre = g0; m.Tags = t0;    // 标签/类型不在这里落，回到统一择优
                var done = new List<string>();
                foreach (var g in gaps)
                    if (g.Value(m) != null && g.Value(m).Trim().Length > 0) done.Add(g.Key);
                if (log == null) return;
                var how = pinned.Length > 0 ? pinned : s == Kxx && kmoeKey.Length >= 4 ? "站名完整匹配"
                    : "搜索「" + t + "」，匹配 " + Math.Round(best.Score * 100) + "%";
                log("命中\t" + LabelOf(s) + " #" + best.Id + "《" + best.Title + "》（" + how + "）");
                if (done.Count > 0)
                    log("补充\t" + LabelOf(s) + "：" + string.Join("、", done.Select(k => {
                        var value = NameByKey(m, k);
                        return value.Length > 0 ? k + "=" + value : k;
                    })));
                if (upgraded.Count > 0)
                    log("替换\t" + LabelOf(s) + "：" + string.Join("、", upgraded) + "（中文优先）");
            };

            /* 有系列里记下的 id 的源先落地：直接按 id 取，不再搜索。
               「按源锁定」那一套已经撤掉（页面上换成「外部数据库 id」框，同一个用途、
               而且写进 XML / series.json 能跨次生效），所以这里只剩 series.json 里那份 id。 */
            var free = new List<string>();
            var answered = new HashSet<string>();   // 已经认下条目的源，后面不再搜第二遍
            foreach (var s in queue)
            {
                var pin = "";
                var fromSeries = false;
                /* 系列里记过这个源的 id（上次抓过的条目）→ 直接取它。
                   标题搜索在这个库本来就常常搜不到（中文名对它没意义），
                   有 id 还去搜，等于把上次的结论扔掉重猜一遍。 */
                if (known != null)
                {
                    string kv;
                    if (known.TryGetValue(s, out kv) && !string.IsNullOrEmpty(kv))
                    {
                        pin = kv.Trim();
                        fromSeries = true;
                    }
                }
                if (pin.Length == 0) { free.Add(s); continue; }
                var locked = Fetch(s, pin, log);
                if (locked == null)
                {
                    if (log != null)
                        log("系列里记下的 " + LabelOf(s) + " 条目 #" + pin + " 取不到，改回按名字搜索");
                    free.Add(s);
                    continue;
                }
                var fixedCand = new Candidate
                {
                    Source = s,
                    Id = pin,
                    Title = string.IsNullOrEmpty(locked.Series) ? pin : locked.Series,
                    Score = 1
                };
                /* 记下的 id 是上一轮的结论，程序不再复核 —— 这正是它的用途，
                   但也意味着一旦存错（上次匹配错还写进了 XML / series.json），之后每次都错，
                   而日志里只写「补了 N 项」，看不出错在哪。名字和搜索词对不上时提一句。 */
                if (log != null && anchor.Length > 0 && !LooksSameTitle(anchor, locked))
                    log("注意：" + LabelOf(s) + " #" + pin + "《" + fixedCand.Title + "》与搜索词「"
                        + anchor + "」不是同一个名字；若这不是要的那本，把「外部数据库 id」里这一行的 id 清掉。");
                apply(s, fixedCand, locked, null, fromSeries ? "系列里记下的 id" : "你指定的条目");
                answered.Add(s);
            }
            queue = free;
            if (queue.Count == 0)
            {
                ApplyTagPicks(m, tagPicks, log);
                Finalize(m);
                return m;
            }

            /* 最后仍然没匹配上的源：日志里要明说「这个库没找到」，
               否则一次抓取只看到「补了 N 项」，另几个库到底搜没搜、搜到没搜到完全是黑盒。 */
            /* 一个源一旦认下了条目，后面的搜索词就别再拿它去搜第二遍 ——
               否则换个词又搜到同系列另一条（或别的书），日志里冒出一句
               「跳过 KMOE 候选 …」，看起来像「明明选对了还跳过」。 */
            var rejected = new Dictionary<string, string>();
            var checkStation = kmoeKey.Length >= 4;
            foreach (var t in terms)
            {
                var first = t == terms[0];
                bool StationOnly(string src) => src == Kxx && checkStation;
                string QueryFor(string src) => StationOnly(src) ? kmoeName.Trim() : t;
                var todo = queue.Where(x => !answered.Contains(x) && (first || !StationOnly(x))).ToList();
                if (todo.Count == 0) break;
                // 各源的搜索与详情互不依赖，并发拉取；合并按 queue（= 语言优先级）同步做。
                var found = new System.Collections.Concurrent.ConcurrentDictionary<string, Tuple<Candidate, Metadata>>();
                var threads = new List<Thread>();
                foreach (var s in todo)
                {
                    var src = s;
                    var th = new Thread(delegate()
                    {
                        try
                        {
                            var cands = StationOnly(src) ? CachedSearch(src, QueryFor(src), null)
                                                        : Search(t, new List<string> { src }, null);
                            if (cands == null || cands.Count == 0) return;

                            /* 取分最高的那条。以前是 FirstOrDefault —— 站内排序和我们的评分不一定
                               一致，第一条分低就整个源放弃，而真正对的那条可能排在第二、第三。 */
                            Candidate best = null;
                            if (StationOnly(src))
                            {
                                // 完整站名有多条同名结果时，交给用户用 ID 区分版本。
                                var exact = cands.Where(c => Norm(c.Title) == kmoeKey).Take(2).ToList();
                                if (exact.Count != 1) return;
                                best = exact[0];
                                best.Score = 1;
                            }
                            else
                            {
                                foreach (var c in cands)
                                    if (best == null || c.Score > best.Score) best = c;
                            }

                            Metadata other = null;
                            if (best != null && best.Score >= 0.75) other = FetchDetails(src, best.Id, null);

                            /* MangaUpdates 的主标题是罗马字 / 英文，拿中文名或日文原名去搜，
                               站内第一条往往就是它（用户手动搜也是这个结果），但标题分是 0 ——
                               于是每次都被「标题相似度不够」挡掉。
                               它的详情里带 associated（中文译名、日文原名都在里面），
                               所以按**站内排名第一条**取一次详情，用别名再认一次，认出来才算。
                               注意不能用 cands[0]：Search 会按分数/名字重排，站内顺序已经丢了。 */
                            if (src == MangaUpdates && other == null)
                            {
                                var raw = SearchMangaUpdates(t, null);
                                var tops = (raw == null) ? new List<Candidate>() : raw.Take(3).ToList();
                                foreach (var top in tops)
                                {
                                    var alt = FetchDetails(MangaUpdates, top.Id, null);
                                    if (alt == null) continue;
                                    double hit = 0; string hitName = "";
                                    foreach (var n in NamesOf(alt))
                                    {
                                        if (string.IsNullOrEmpty(n)) continue;
                                        var sc = Score(t, n, "");
                                        if (sc > hit) { hit = sc; hitName = n; }
                                    }
                                    if (hit < 0.75) continue;
                                    top.Title = hitName;
                                    top.Score = hit;
                                    best = top;
                                    other = alt;
                                    break;
                                }
                            }

                            if (best == null || other == null) return;
                            // 完整站名只用 KMOE 详情页核实：搜索回退到短词命中本传不算。
                            if (StationOnly(src) && Norm(other.KmoeName) != kmoeKey) return;
                            found[src] = Tuple.Create(best, other);
                        }
                        catch { }
                    });
                    th.IsBackground = true;
                    threads.Add(th);
                    th.Start();
                }
                foreach (var th in threads) th.Join();

                foreach (var s in todo)
                {
                    Tuple<Candidate, Metadata> pair;
                    if (!found.TryGetValue(s, out pair))
                    {
                        if (!rejected.ContainsKey(s)) rejected[s] = StationOnly(s)
                            ? "站名「" + QueryFor(s) + "」没有唯一可核实的完整命中"
                            : "没有可核实的条目";
                        continue;
                    }
                    var best = pair.Item1; var other = pair.Item2;

                    // 同名不同作、同作不同卷是补空最常见的错源。先核对身份再填，
                    // 宁可这一项空着让用户手填，也别把别的书的信息写进来。
                    string why;
                    var match = m.Clone();
                    if (string.IsNullOrEmpty(match.Year)) match.Year = matchYear;
                    if (!SameWork(match, best, other, strict, minScore, s == Kxx,
                                  StationOnly(s) ? kmoeName : bookAnchor, out why))
                    {
                        rejected[s] = "候选《" + best.Title + "》未采用：" + why;
                        continue;
                    }

                    apply(s, best, other, QueryFor(s), "");
                    answered.Add(s);
                }
                // 关键字段齐了就不再换词重搜。
                if (!HasGaps(m)) break;
            }
            if (log != null)
                foreach (var s in queue.Where(x => !answered.Contains(x)))
                    log(rejected.TryGetValue(s, out var reason)
                        ? "未命中\t" + LabelOf(s) + "：" + reason
                        : "跳过\t" + LabelOf(s) + "：未继续搜索（关键字段已齐）");

            ApplyTagPicks(m, tagPicks, log);
            Finalize(m);   // 合并后语言可能才补上，这时才能正确推阅读方向
            return m;
        }

        sealed class TagPick
        {
            public string Source = "";
            public string Genre = "";
            public string Tags = "";
        }

        /// <summary>
        /// 类型 / 标签的补空规则：
        /// 1. 主库已经有值（Bangumi 的中文标签）→ 一个字都不动，别的库的英文标签不并进来；
        /// 2. 主库没有 → 在其他库里挑一条来补，优先挑含中日文的（中文库 / MangaDex 的中文标签）；
        /// 3. 都只有英文时按勾选顺序取第一条非空的。
        /// 类型和标签分别判断：主库只有类型没有标签时，标签仍然可以补。
        /// </summary>
        static void ApplyTagPicks(Metadata m, List<TagPick> picks, Action<string> log)
        {
            if (m == null || picks == null || picks.Count == 0) return;

            string from;
            var genre = PickTagValue(m.Genre, picks, true, out from);
            if (genre.Length > 0)
            {
                if (log != null && m.Genre != genre) log((string.IsNullOrWhiteSpace(m.Genre) ? "补充" : "替换") + "\t" + LabelOf(from) + "：类型（中文优先）");
                m.Genre = genre;
            }

            var tags = PickTagValue(m.Tags, picks, false, out from);
            if (tags.Length > 0)
            {
                if (log != null && m.Tags != tags) log((string.IsNullOrWhiteSpace(m.Tags) ? "补充" : "替换") + "\t" + LabelOf(from) + "：标签（中文优先）");
                m.Tags = tags;
            }
        }

        /// <summary>
        /// 已有值就返回空串（表示不要动）；唯一例外是「已有值不是中文、候选是中文」——
        /// 那种情况必须换，否则英文库先占位后，中文库再也没机会。
        /// 否则按语言优先级挑第一条非空的，只有允许其他语言补全时才会落到优先级之外的源。
        /// </summary>
        static string PickTagValue(string current, List<TagPick> picks, bool genre, out string from)
        {
            from = "";
            var cur = (current ?? "").Trim();
            Func<TagPick, string> get = delegate(TagPick p)
            {
                return ((genre ? p.Genre : p.Tags) ?? "").Trim();
            };

            var cands = picks.Where(delegate(TagPick p) { return get(p).Length > 0; }).ToList();
            /* 中文优先，与设置里的语言顺序无关：设置里把英文排到繁体前面时，
               「类型」不该因此变成 Mystery / Sci-fi —— 那正是实测踩过的坑。 */
            var zh = cands.Where(delegate(TagPick p) { return IsChineseValue(get(p)); })
                          .OrderBy(delegate(TagPick p) { return LangRank(p.Source); }).ToList();
            var rest = cands.Where(delegate(TagPick p) { return !IsChineseValue(get(p)); })
                            .Where(delegate(TagPick p)
                            {
                                return AllowOtherLang
                                    || Array.IndexOf(LangPriority, LangOf(p.Source)) >= 0;
                            })
                            .OrderBy(delegate(TagPick p) { return LangRank(p.Source); }).ToList();

            if (zh.Count > 0) { from = zh[0].Source; return get(zh[0]); }
            if (cur.Length > 0) return "";        // 已有值且不是中文：没中文可换就不动
            if (rest.Count > 0) { from = rest[0].Source; return get(rest[0]); }
            return "";
        }

        /// <summary>这一项算不算中文内容（日文汉字不算 —— 判据见 IsCjkNonChinese）。</summary>
        static bool IsChineseValue(string v)
        {
            var s = (v ?? "").Trim();
            return s.Length > 0 && Metadata.HasChinese(s) && !Metadata.IsCjkNonChinese(s);
        }

        // ------------------------------------------------------------ 跨库身份校验
        /// <summary>同一作品的各种名字：中文译名 / 原名 / 英文名都要拿来比对。</summary>
        /// <summary>
        /// 「这个名字和这份元数据是不是同一本书」——只比名字，取所有语言名里的最高分。
        /// 外部 id 那一栏的「抓取」用它做最后一道检查：id 打错一位，取回来的书名
        /// 一眼就能看出来不是这本（实测把 EVA 本体的 MangaDex id 填进了四格新世纪）。
        /// </summary>
        public static double BestTitleScore(string name, Metadata m)
        {
            if (string.IsNullOrEmpty(name) || m == null) return 0;
            double best = 0;
            foreach (var n in NamesOf(m))
                if (!string.IsNullOrEmpty(n)) best = Math.Max(best, Score(name, n, ""));
            return best;
        }

        static List<string> NamesOf(Metadata m)
        {
            var list = new List<string>();
            if (m == null) return list;
            foreach (var s in new[] { m.Series, m.SeriesChinese, m.SeriesOriginal,
                                      m.SeriesEnglish, m.SeriesRomaji, m.LocalizedSeries, m.AlternateSeries })
                if (!string.IsNullOrEmpty(s) && !list.Contains(s)) list.Add(s);
            return list;
        }

        /// <summary>
        /// 补空前的同一作品判定：标题分 + 作者 / 出版社 / 年份至少两项能对上。
        /// 不同语言的名字往往一字不重合，所以不单靠标题；年份差过大或卷号不同一律否掉。
        /// anchor 是用户自己敲进搜索框的那个词（目录名 / 系列名），见下面的说明。
        /// </summary>
        static bool SameWork(Metadata a, Candidate cand, Metadata b, bool strict, int minScore,
                             bool editionYear, string anchor, out string reason)
        {
            var bn = new List<string>();
            if (cand != null)
            {
                AddName(bn, cand.Title); AddName(bn, cand.TitleAlt);
                foreach (var s in (cand.Aliases ?? "").Split('|')) AddName(bn, s);
            }
            foreach (var s in NamesOf(b)) AddName(bn, s);
            if (editionYear) AddName(bn, b.KmoeName);

            /* ts 只能是「像不像」，不能证明「是不是同一部」。
               真实事故：某本书的英文名被上一版从别名里抓成了残缺的 "Evangelion"，
               拿它去搜 MangaDex，EVA 的别名 "Evangelion (manga)" 让前缀分拿到 0.86，
               于是英文名/作者/分级/阅读方向整组补了进来。
               所以「强标题」必须是**两个名字完全相同**（繁简归一后），不是分高就行。 */
            bool exactName = false;
            double ts = 0;
            foreach (var x in NamesOf(a))
            {
                var nx = Norm(x);
                if (nx.Length == 0) continue;
                foreach (var y in bn)
                {
                    var ny = Norm(y);
                    if (ny.Length == 0) continue;
                    if (nx == ny) exactName = true;
                    ts = Math.Max(ts, Score(x, y, "", ""));
                }
            }

            /* 用户输的那个词本身是一条证据，而且是这套流程里唯一不带猜测性质的证据：
               目录名写的往往就是**这个版本的书名**，而主库里只有原作名。
               实例：「EVANGELION四格新世紀」在 Bangumi 上叫「エヴァンゲリオン 四コマ新世紀」，
               Kxx.Moe 站内搜索返回的第一条恰恰也叫「EVANGELION四格新世紀」，
               只拿主库名字去比只有 28%，于是正确的那条被 100% 闸门挡掉，
               最后只能退而求其次手动锁到「新世紀福音戰士」。
               全等（繁简归一后）才算，前缀/包含一律不认 —— 残缺名正好是靠前缀混进来的。 */
            bool anchorHit = false;
            var na = Norm(anchor);
            if (na.Length >= 4)
            {
                foreach (var y in bn)
                    if (Norm(y) == na) { anchorHit = true; break; }
            }
            if (anchorHit)
            {
                exactName = true;
                ts = 1.0;
            }

            /* 硬阈值：先按设置里的「同一本认定分」砍一刀，再做后面的证据累加。
               这是用户唯一能一眼看懂的一道闸 —— 默认 100%，只有名字（繁简归一后）
               完全一致才补；76% 那种「包含关系」不管作者年份多像，都不再放行。
               想放宽到 86%（互为前缀），在设置里把分数调下来即可。 */
            int pct = (int)Math.Round(ts * 100);
            if (pct < minScore)
            {
                reason = "标题相似度 " + pct + "% 低于阈值 " + minScore + "%";
                return false;
            }

            /* 标题分分两档：
               - 完全同名：强证据，算两项；
               - 只是相似（前缀 / 包含 / 二元组重合）：算一项，必须再有作者/出版社/年份兜底。
               76% 这种分只能当「一半证据」——候选标题里含某个残缺名字，说明不了任何事。 */
            bool strongTitle = exactName;
            int hits = 0;
            if (strongTitle) hits += 2;
            else if (ts >= 0.55) hits += 1;

            bool author = SharesToken(a.Writer + " / " + a.Penciller, b.Writer + " / " + b.Penciller);
            bool pub = SharesToken(a.Publisher + " / " + a.Imprint, b.Publisher + " / " + b.Imprint);
            bool year = YearClose(a.Year, b.Year);
            if (author) hits++;
            if (pub) hits++;
            if (year) hits++;

            /* 光靠标题相似度过关是不够的：数据源没给年份、作者写法跨语言对不上时，
               「疑似标题」会独占两项。所以除了凑够 2 分，还要求至少有一项实质佐证
               —— 标题完全一致、作者重合、出版社重合、年份相近，四者必居其一。 */
            bool corroborated = strongTitle || author || pub || year;

            var av = VolMark(a.Series); var bv = VolMark(b.Series);
            bool volConflict = strict && av.Length > 0 && bv.Length > 0 && av != bv;
            bool gtinConflict = strict && !string.IsNullOrEmpty(a.GTIN) && !string.IsNullOrEmpty(b.GTIN)
                              && a.GTIN != b.GTIN;
            /* 年份差得远超「同一部作品在不同库」的正常误差（连载开始 vs 首卷出版一般就差一两年），
               就判定是另一部作品。原来这里留了个 ts < 0.9 的口子——标题一模一样时不算冲突，
               可「同名不同作」恰恰是标题一字不差的重灾区（Kingdom / Monster / 各种 Rebirth），
               于是标题一项就够 2 分，年份差十年也照样放行，英文名和简介就跟着错源走了。
               阈值取 3 年：既挡住同名不同作，又不误伤跨库起始年写法不同的同一部作品。
               真碰到差得更多的同一作品，设置里打开「宽松校验」即可恢复旧行为。

               例外：Kxx.Moe 的「最後出版」是**那个版本**的出版年（台版/港版往往比日版晚好几年），
               拿它跟 Bangumi 的原作起始年比必然对不上 —— 实测「EVANGELION四格新世纪」
               Bangumi 1996 / Kxx 2001，于是唯一的地区来源被年份挡在门外。
               这类源只在「书名完全一致」时才放过年份冲突，别的一概照旧。 */
            bool yearConflict = strict && !(editionYear && exactName) && YearsApart(a.Year, b.Year) > 3;

            if (hits >= 2 && corroborated && !volConflict && !gtinConflict && !yearConflict)
            {
                reason = "";
                return true;
            }

            var why = new List<string> { "标题 " + Math.Round(ts * 100) + "%" };
            if (volConflict) why.Add("卷号 " + av + "/" + bv);
            if (gtinConflict) why.Add("ISBN 不同");
            if (!string.IsNullOrEmpty(a.Year) && !string.IsNullOrEmpty(b.Year) && !year
                && !(editionYear && exactName))
                why.Add("年份 " + a.Year + "/" + b.Year);
            if (!corroborated) why.Add("作者/出版社/年份都对不上，标题只是近似");
            reason = string.Join("，", why.ToArray());
            return false;
        }

        static void AddName(List<string> list, string s)
        {
            var v = (s ?? "").Trim();
            if (v.Length > 0 && !list.Contains(v)) list.Add(v);
        }

        /// <summary>
        /// 名字看起来是不是同一个：只是为了在「按记下的 id 直接取」时提醒一句，
        /// 所以门槛放得很低（半个分就算），宁可少报也别让人被无关的警告淹没。
        /// </summary>
        static bool LooksSameTitle(string anchor, Metadata m)
        {
            if (string.IsNullOrEmpty(anchor) || m == null) return true;
            foreach (var n in NamesOf(m))
                if (Score(anchor, n, "", "") >= 0.5) return true;
            return false;
        }

        /// <summary>类型/标签合并：保留已有词，只追加没出现过的，避免来源语言不同就整组覆盖。</summary>
        static void MergeList(ref string target, string more)
        {
            if (string.IsNullOrEmpty(more)) return;
            var parts = (target ?? "").Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            int before = parts.Count;
            foreach (var raw in more.Split(','))
            {
                var v = raw.Trim();
                if (v.Length == 0) continue;
                if (parts.Any(x => string.Equals(x, v, StringComparison.OrdinalIgnoreCase))) continue;
                parts.Add(v);
                if (parts.Count >= 60) break;
            }
            if (parts.Count != before) target = string.Join(", ", parts.ToArray());
        }

        /// <summary>作者 / 出版社按常见分隔符拆开，有一项同名就算对上。</summary>
        static bool SharesToken(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            var nb = Norm(b);
            foreach (var part in Regex.Split(a, @"[,、/／;；|]+"))
            {
                var t = Norm(part);
                if (t.Length >= 2 && nb.IndexOf(t, StringComparison.Ordinal) >= 0) return true;
            }
            return false;
        }

        static bool YearClose(string a, string b)
        {
            int ya, yb;
            if (!int.TryParse(YearOf(a ?? ""), out ya) || !int.TryParse(YearOf(b ?? ""), out yb)) return false;
            return Math.Abs(ya - yb) <= 2;
        }

        /// <summary>两个年份差几年；任一边没有年份就返回 -1（表示「判断不了」，不算冲突）。</summary>
        static int YearsApart(string a, string b)
        {
            int ya, yb;
            if (!int.TryParse(YearOf(a ?? ""), out ya) || !int.TryParse(YearOf(b ?? ""), out yb)) return -1;
            return Math.Abs(ya - yb);
        }

        /// <summary>标题里显式写出的单行本卷号，用来挡住「同一系列的第 N 卷」被当成同一本。</summary>
        static string VolMark(string title)
        {
            if (string.IsNullOrEmpty(title)) return "";
            var m = Regex.Match(title, @"(?:第\s*)?(\d{1,3})\s*(?:卷|册)|[（(]\s*(\d{1,3})\s*[）)]|\bvol\.?\s*(\d{1,3})",
                                RegexOptions.IgnoreCase);
            if (!m.Success) return "";
            for (int i = 1; i < m.Groups.Count; i++)
                if (m.Groups[i].Success && m.Groups[i].Value.Length > 0) return m.Groups[i].Value;
            return "";
        }

        // ------------------------------------------------------------ 每卷 ISBN
        static readonly System.Collections.Concurrent.ConcurrentDictionary<string, List<VolumeIsbn>> VolIsbnCache =
            new System.Collections.Concurrent.ConcurrentDictionary<string, List<VolumeIsbn>>();

        /// <summary>API 的关联条目里挑「单行本」：卷号取标题里的 (01)，没有卷号的先跳过。</summary>
        static List<(string Volume, string Id, string Name)> VolumesFromApi(string id, out string parentId)
        {
            parentId = "";
            var parents = new HashSet<string>();
            var vols = new List<(string Volume, string Id, string Name)>();
            var txt = BangumiJson(ApiUrl("/v0/subjects/" + id + "/subjects"));
            if (string.IsNullOrEmpty(txt)) return vols;

            foreach (var it in Objs(MiniJson.Parse(txt)))
            {
                var relation = S(it, "relation");
                if (S(it, "type") != "1") continue;
                var sid = S(it, "id");
                if (relation == "系列" && sid.Length > 0 && sid != id) parents.Add(sid);
                if (relation.IndexOf("单行本", StringComparison.Ordinal) < 0) continue;

                var name = S(it, "name");
                var v = VolumeFromName(name);
                if (v.Length == 0 || sid.Length == 0) continue;
                var translated = S(it, "name_cn").Trim();
                if (!vols.Any(x => x.Volume == v)) vols.Add((v, sid, translated.Length > 0 ? translated : name));
            }
            if (parents.Count == 1) parentId = parents.First();
            return vols;
        }

        /// <summary>
        /// 网页的「单行本」页。条目名可能每卷都一模一样（没有 (01) 这种号），这时按页面
        /// 顺序当卷号 —— 页面就是按卷排的，只要数量对得上（expect）就用顺序号。
        /// </summary>
        static List<(string Volume, string Id, string Name)> VolumesFromWeb(string id, int expect)
        {
            var vols = new List<(string Volume, string Id, string Name)>();
            var html = Net.GetText(WebUrl("/subject/" + id + "/offprints"), 15000);
            if (string.IsNullOrEmpty(html)) return vols;

            var raw = new List<(string Volume, string Id, string Name)>();
            foreach (Match m in Regex.Matches(html, "<li id=\"item_(\\d+)\"[^>]*>(.*?)</li>", RegexOptions.Singleline))
            {
                var sid = m.Groups[1].Value;
                var body = m.Groups[2].Value;
                var nm = Regex.Match(body, "<a href=\"/subject/" + sid + "\" class=\"l\">(.*?)</a>", RegexOptions.Singleline);
                var name = WebText(nm.Success ? nm.Groups[1].Value : "");
                raw.Add((VolumeFromName(name), sid, name));
            }
            if (raw.Count == 0) return vols;

            bool useIndex = raw.Any(x => x.Volume.Length == 0)
                         && (expect <= 0 || expect == raw.Count);
            for (int i = 0; i < raw.Count; i++)
            {
                var row = raw[i];
                var v = row.Volume;
                if (v.Length == 0 && useIndex) v = (i + 1).ToString(CultureInfo.InvariantCulture);
                if (v.Length == 0) continue;
                if (!vols.Any(x => x.Volume == v)) vols.Add((v, row.Id, row.Name));
            }
            return vols;
        }

        /// <summary>
        /// 取一个系列里每卷的 ISBN。
        /// Bangumi 的系列条目（书籍、册数 N）下面挂着 N 个「单行本」子条目，每个子条目的
        /// infobox 里有自己的 ISBN —— 这是唯一能拿到「每卷一条书号」的地方；
        /// 系列条目本身通常连 ISBN 字段都没有（多卷本本来就没有系列级 ISBN）。
        /// </summary>
        public static List<VolumeIsbn> FetchVolumeIsbns(string source, string id, Action<string> log, string expectCount = "")
        {
            var res = new List<VolumeIsbn>();
            if (string.IsNullOrEmpty(id)) return res;
            if (source != Bangumi) return res;      // 只有 Bangumi 给单行本级 ISBN

            List<VolumeIsbn> cached;
            if (VolIsbnCache.TryGetValue(id, out cached))
            {
                LogVolumeFields(cached, log);
                return cached;
            }

            var vols = VolumesFromApi(id, out var parentId);
            var seriesId = id;
            if (vols.Count == 0 && parentId.Length > 0)
            {
                // 单行本锚点只沿唯一的「系列」关系查卷表。
                seriesId = parentId;
                vols = VolumesFromApi(seriesId, out _);
            }

            // API 的那条关联接口对部分老条目整段 502（比如 EVANGELION 四格新世纪），
            // 或者只回了部分单行本 —— 这时去网页的「单行本」页补，链接和 ISBN 都在那里。
            int want;
            int.TryParse(expectCount ?? "", out want);
            if (vols.Count == 0 || want > vols.Count)
            {
                var web = VolumesFromWeb(seriesId, want);
                foreach (var w in web)
                    if (!vols.Any(x => x.Volume == w.Volume || x.Id == w.Id)) vols.Add(w);
            }
            if (vols.Count == 0)
            {
                if (log != null) log("单册\tBangumi：未找到系列的单行本条目");
                return res;      // 不缓存空结果：网络恢复后还应该能补上
            }

            var got = new Dictionary<string, VolumeIsbn>();
            int idx = -1;
            var threads = new List<Thread>();
            // 并发别开太大：bgm.tv 对同时抓十几个页面会直接降速/超时，结果就是「18 卷只抓到 11 条」。
            for (int t = 0; t < Math.Min(5, vols.Count); t++)
            {
                var th = new Thread(delegate()
                {
                    while (true)
                    {
                        int i = Interlocked.Increment(ref idx);
                        if (i >= vols.Count) break;
                        var row = vols[i];
                        var gtin = FetchOneIsbn(row.Id, out var vdate, out var summary, out var complete);
                        var one = new VolumeIsbn
                        {
                            Volume = row.Volume,
                            Title = row.Name,
                            Gtin = gtin,
                            Url = WebUrl("/subject/" + row.Id),
                            Date = vdate,
                            Summary = summary,
                            DetailsComplete = complete
                        };
                        lock (got) got[row.Volume] = one;
                    }
                });
                th.IsBackground = true;
                threads.Add(th);
                th.Start();
            }
            foreach (var th in threads) th.Join();

            foreach (var kv in got) res.Add(kv.Value);
            res.Sort(delegate(VolumeIsbn a, VolumeIsbn b)
            {
                int x, y;
                int.TryParse(a.Volume, out x); int.TryParse(b.Volume, out y);
                return x.CompareTo(y);
            });

            // 请求失败的详情不作为完整结果缓存，重试时还有机会补回简介。
            LogVolumeFields(res, log);
            if (res.Count > 0 && res.All(x => x.DetailsComplete) && (want <= 0 || res.Count >= want))
                VolIsbnCache[id] = res;
            return res;
        }

        /// <summary>
        /// 「KMOE 一个系列 N 卷、Bangumi 上却是 N 个独立条目」用的逐卷表：
        /// 拿一条 Bangumi 条目的「关联条目」里所有书籍（不限 relation —— 这类书在站上
        /// 写的是「系列 / 续集」而不是「单行本」），连同它自己，排好编成 1..N 卷。
        /// 普通系列不用这个（那边只认 relation=单行本 且名字里带卷号的，见 VolumesFromApi）。
        /// 排序：每条名字里都带卷号时按卷号；否则按关联顺序，日志会写明，单册页可改。
        /// </summary>
        public static List<VolumeIsbn> RelatedVolumes(string bangumiId, string selfName, int take, Action<string> log,
                                                     string seriesName = "")
        {
            var res = new List<VolumeIsbn>();
            if (string.IsNullOrEmpty(bangumiId)) return res;

            /* 从这一条出发，沿「前传 / 续集（以及系列 / 单行本）」把整串走一遍：
               实测 6157 只挂了「续集 6153」，6158 只挂了「前传 6153」—— 只看直接关联会漏卷，
               必须 6157 → 6153 → 6158 这样一条条串下去。最多 16 跳，防关联环把请求拖死。 */
            var rows = new List<KeyValuePair<string, VolumeIsbn>>();
            var dates = new Dictionary<string, string>();
            var originalNames = new Dictionary<string, string>();
            var seen = new HashSet<string>();
            var queue = new Queue<string>();
            queue.Enqueue(bangumiId);
            seen.Add(bangumiId);
            var parents = new HashSet<string>();

            int guard = 0;
            while (queue.Count > 0 && guard++ < 16)
            {
                var sid0 = queue.Dequeue();

                var title = "";
                var date = "";
                var oneTxt = BangumiJson(ApiUrl("/v0/subjects/" + sid0));
                if (!string.IsNullOrEmpty(oneTxt))
                {
                    var d = MiniJson.Parse(oneTxt) as Dictionary<string, object>;
                    if (d != null)
                    {
                        date = VolumeDate(S(d, "date"));
                        var original = S(d, "name");
                        originalNames[sid0] = original;
                        var cn = S(d, "name_cn");
                        title = (cn.Length > 0 ? cn : original).Trim();
                    }
                }
                if (sid0 == bangumiId && title.Length == 0) title = (selfName ?? "").Trim();
                dates[sid0] = date;
                rows.Add(new KeyValuePair<string, VolumeIsbn>(sid0, new VolumeIsbn
                {
                    Title = title,
                    Volume = VolumeFromName(title),
                    Url = WebUrl("/subject/" + sid0)
                }));

                var relTxt = BangumiJson(ApiUrl("/v0/subjects/" + sid0 + "/subjects"));
                if (string.IsNullOrEmpty(relTxt)) continue;
                foreach (var it in Objs(MiniJson.Parse(relTxt)))
                {
                    if (S(it, "type") != "1") continue;        // 只要书籍：动画 / 角色 / 现实人物都别混进来
                    var sid = S(it, "id");
                    if (sid.Length == 0) continue;
                    var rel = S(it, "relation");
                    if (rel.IndexOf("单行本", StringComparison.Ordinal) >= 0) parents.Add(sid0);
                    /* 只沿「同一套书」的关联走：前传 / 续集 / 系列 / 单行本。
                       别的（同一世界观、动画、画集…）不进来，否则几十条关联会把卷表撑爆。 */
                    if (rel.IndexOf("前传", StringComparison.Ordinal) < 0
                        && rel.IndexOf("续集", StringComparison.Ordinal) < 0
                        && rel.IndexOf("系列", StringComparison.Ordinal) < 0
                        && rel.IndexOf("单行本", StringComparison.Ordinal) < 0) continue;
                    if (seen.Add(sid)) queue.Enqueue(sid);
                }
            }

            // 父系列名用来识别占位标题，但父条目本身不参与逐卷配对。
            var names = rows.Where(x => parents.Contains(x.Key)).Select(x => x.Value.Title)
                            .Concat(originalNames.Where(x => parents.Contains(x.Key)).Select(x => x.Value))
                            .Concat(new[] { selfName, seriesName }).ToArray();
            rows.RemoveAll(x => parents.Contains(x.Key));

            if (rows.Count == 0)
            {
                if (log != null) log("Bangumi #" + bangumiId + " 没有可用的关联书籍条目");
                return res;
            }

            bool numbered = rows.All(x => x.Value.Volume.Length > 0)
                         && rows.Select(x => x.Value.Volume).Distinct().Count() == rows.Count;
            /* 排序：名字里的卷号（最可信）→ 发售日（每条都有且互不相同，同年同月会排成随机序）→ 关联顺序 */
            var allDates = rows.Select(x => dates[x.Key]).ToList();
            bool byDate = !numbered
                       && rows.All(x => !string.IsNullOrEmpty(dates[x.Key]) && dates[x.Key] != "0000-00-00")
                       && allDates.Distinct().Count() == allDates.Count;

            if (numbered)
                rows = rows.OrderBy(x => int.Parse(x.Value.Volume, CultureInfo.InvariantCulture)).ToList();
            else if (byDate)
                rows = rows.OrderBy(x => dates[x.Key], StringComparer.Ordinal).ToList();

            if (!numbered)
                for (int i = 0; i < rows.Count; i++)
                    rows[i].Value.Volume = (i + 1).ToString(CultureInfo.InvariantCulture);

            int n = take > 0 ? Math.Min(take, rows.Count) : rows.Count;
            for (int i = 0; i < n; i++)
            {
                var one = rows[i].Value;
                one.Gtin = FetchOneIsbn(rows[i].Key, out var date, out var summary, out _, dates[rows[i].Key]);
                one.Date = date;
                one.Summary = summary;
                one.Title = Scrape.CleanRelatedTitle(one.Title, one.Volume, names);
                res.Add(one);
            }

            LogVolumeFields(res, log);
            if (log != null)
                log("单册\tBangumi 关联条目按" + (numbered ? "名字里的卷号" : (byDate ? "发售日" : "关联顺序"))
                    + "排成 " + n + " 卷：" + string.Join(" / ", res.Select(x => x.Volume + "." + x.Title).ToArray())
                    + (take > 0 && rows.Count != n ? "（共 " + rows.Count + " 条，只取前 " + n + "）" : "")
                    + (numbered || byDate ? "" : "　顺序不对可在「单册」页改"));
            return res;
        }

        static void LogVolumeFields(List<VolumeIsbn> rows, Action<string> log)
        {
            if (log == null || rows.Count == 0) return;
            log("单册\tBangumi：" + rows.Count + " 条单册链接；ISBN " + rows.Count(x => x.Gtin.Length > 0)
                + "、出版日期 " + rows.Count(x => x.Date.Length > 0) + "、简介 " + rows.Count(x => x.Summary.Length > 0)
                + "（各项均按来源条目统计）");
        }

        static string VolumeDate(string value)
        {
            SplitDate(value, out var y, out var m, out var d);
            return y + (m.Length == 0 ? "" : "-" + m) + (d.Length == 0 ? "" : "-" + d);
        }

        /// <summary>
        /// 取一个单行本条目的 ISBN，顺带把发售日带回来（同一个页面就有，不多发请求）。
        /// 日期用于单册页的「出版时间」；拿不到就留空，不编造。
        /// </summary>
        public static VolumeIsbn FetchBangumiVolumeLink(string link)
        {
            /* 单册链接框里可能同时放了多条链接（例如 Bangumi 条目页 + 出版社商店页），
               逐条挑出 Bangumi 的 /subject/数字 那条来抓，其余链接原样留在草稿里。 */
            var tokens = Regex.Split(link ?? "", @"[\s,，;；、]+")
                .Select(x => x.Trim().Trim('<', '>', '(', ')', '[', ']', '"', '\'', '。', '、'))
                .Where(x => x.Length > 0).ToList();
            string id = null;
            foreach (var token in tokens)
            {
                Uri u;
                if (!Uri.TryCreate(token, UriKind.Absolute, out u)) continue;
                if ((u.Scheme != "https" && u.Scheme != "http") || !u.IsDefaultPort || u.UserInfo.Length > 0) continue;
                if (u.Host != "bgm.tv" && u.Host != "bangumi.tv" && u.Host != "chii.in") continue;
                var m = Regex.Match(u.AbsolutePath, @"^/subject/([1-9][0-9]{0,11})/?$");
                if (m.Success) { id = m.Groups[1].Value; break; }
            }
            if (id == null)
            {
                if (tokens.Count == 1)
                {
                    Uri only;
                    if (Uri.TryCreate(tokens[0], UriKind.Absolute, out only) &&
                        (only.Scheme == "https" || only.Scheme == "http") && only.IsDefaultPort && only.UserInfo.Length == 0 &&
                        (only.Host == "bgm.tv" || only.Host == "bangumi.tv" || only.Host == "chii.in"))
                        throw new ArgumentException("请输入 Bangumi 单册条目链接（/subject/数字）");
                }
                throw new ArgumentException("请输入 Bangumi 单册条目链接");
            }
            var txt = BangumiJson(ApiUrl("/v0/subjects/" + id));
            var d = string.IsNullOrEmpty(txt) ? null : MiniJson.Parse(txt) as Dictionary<string, object>;
            if (d == null || !string.Equals(S(d, "id"), id, StringComparison.Ordinal) || S(d, "type") != "1")
                throw new InvalidOperationException("未找到 Bangumi 书籍条目");

            var name = Clean(S(d, "name"));
            var localized = Clean(S(d, "name_cn"));
            var gtin = FetchOneIsbn(id, out var date, out var summary, out _, subject: d);
            /* 单册刮削只取标题 / ISBN / 简介 / 出版日期；卷号与话号是本地事实，不从条目里读、也不校验。 */
            return new VolumeIsbn { Volume = "", Title = localized.Length > 0 ? localized : name,
                Gtin = gtin, Date = date, Summary = summary };
        }

        static string FetchOneIsbn(string subjectId, out string date, out string summary, out bool complete, string knownDate = "", Dictionary<string, object> subject = null)
        {
            date = knownDate;
            summary = "";
            complete = false;
            // 网页条目页 0.3 秒就能拿到 ISBN，v0 API 同一请求要 5 秒以上；
            // 18 卷逐本查时这个差距会放大到半分钟。网页没有时才退回 API。
            var page = Net.GetText(WebUrl("/subject/" + subjectId), 12000);
            string isbn = "";
            if (!string.IsNullOrEmpty(page))
            {
                // 日期与 ISBN 是独立信息；不能在读发售日之前因找到书号而返回。
                var dm = Regex.Match(page,
                    "<span class=\"tip\">\\s*(?:发[售行]日|發[售行]日|発売日|出版日|上市日)\\s*[:：]?\\s*</span>\\s*([^<]+)",
                    RegexOptions.IgnoreCase);
                var webDate = dm.Success ? VolumeDate(WebText(dm.Groups[1].Value)) : "";
                if (webDate.Length > date.Length) date = webDate;
                var isbn10v = "";
                // 页面结构是 <span class="tip">ISBN: </span>9784...，冒号写法不一定统一，
                // 而且可能同时列 ISBN-13 与 ISBN-10，两种都要认。
                foreach (Match m in Regex.Matches(page,
                    "<span class=\"tip\">\\s*(ISBN[-‑]?(?:13|10)?)\\s*[:：]?\\s*</span>\\s*([0-9Xx][0-9Xx\\-]{8,16})",
                    RegexOptions.IgnoreCase))
                {
                    var label = m.Groups[1].Value.ToLowerInvariant();
                    var digits = FirstDigits(m.Groups[2].Value);
                    if (digits.Length == 13) { isbn = digits; break; }
                    if (digits.Length == 10)
                    {
                        if (label.IndexOf("10") >= 0) { if (isbn10v.Length == 0) isbn10v = digits; }
                        else { isbn = Isbn10To13(digits); break; }
                    }
                }
                if (isbn.Length == 0 && isbn10v.Length == 10) isbn = Isbn10To13(isbn10v);
                var synopsis = Regex.Match(page, "<div\\b[^>]*\\bid=[\"']subject_summary[\"'][^>]*>(.*?)</div>",
                    RegexOptions.IgnoreCase | RegexOptions.Singleline);
                if (synopsis.Success) summary = Clean(synopsis.Groups[1].Value);
                if (isbn.Length > 0 && date.Length == 10 && summary.Length > 0)
                {
                    complete = true;
                    return isbn;
                }
            }

            var d = subject;
            if (d == null)
            {
                var txt = BangumiJson(ApiUrl("/v0/subjects/" + subjectId));
                if (string.IsNullOrEmpty(txt)) return isbn;
                d = MiniJson.Parse(txt) as Dictionary<string, object>;
                if (d == null) return isbn;
            }

            complete = true;
            if (summary.Length == 0) summary = Clean(S(d, "summary"));
            var boxes = Objs(Get(d, "infobox"));
            var dt = VolumeDate(S(d, "date"));
            if (dt.Length > date.Length) date = dt;
            foreach (var box in boxes)
            {
                if (S(box, "key").TrimEnd(':', '：', ' ') != "发售日") continue;
                dt = VolumeDate(InfoboxValue(Get(box, "value")));
                if (dt.Length > date.Length) date = dt;
            }
            if (isbn.Length > 0) return isbn;

            string isbn10 = "";
            foreach (var box in boxes)
            {
                var key = S(box, "key");
                var val = InfoboxValue(Get(box, "value"));
                if (IndexOfIgnore(key, "isbn-10") >= 0) { isbn10 = FirstDigits(val); continue; }
                if (IndexOfIgnore(key, "isbn") >= 0)
                {
                    var d13 = FirstDigits(val);
                    if (d13.Length == 13) return d13;
                    if (d13.Length == 10) return Isbn10To13(d13);
                }
            }
            return isbn10.Length == 10 ? Isbn10To13(isbn10) : "";
        }

        /// <summary>ISBN-10 → ISBN-13（978 + 前 9 位 + 重算校验位）。ComicInfo 的 GTIN 按 13 位存。</summary>
        static string Isbn10To13(string isbn10)
        {
            var d = Regex.Replace(isbn10 ?? "", "[^0-9Xx]", "");
            if (d.Length != 10) return isbn10 ?? "";
            var core = "978" + d.Substring(0, 9);
            int sum = 0;
            for (int i = 0; i < 12; i++) sum += (core[i] - '0') * (i % 2 == 0 ? 1 : 3);
            return core + ((10 - sum % 10) % 10);
        }

        /// <summary>单行本条目名里的卷号：「… (03)」「… 3巻」「… 第3巻」。</summary>
        static string VolumeFromName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            var m = Regex.Match(name, @"[\(（]\s*0*(\d{1,3})\s*[\)）]\s*$");
            if (!m.Success) m = Regex.Match(name, @"第?\s*0*(\d{1,3})\s*[巻卷册冊]\s*$");
            if (!m.Success) m = Regex.Match(name, @"(\d{1,3})\s*$");
            if (!m.Success) return "";
            int v;
            if (!int.TryParse(m.Groups[1].Value, out v) || v <= 0) return "";
            return v.ToString(CultureInfo.InvariantCulture);
        }

        // ------------------------------------------------------------ 额外数据库 id
        /// <summary>
        /// 外部数据库 id：AniList / MAL / MangaBaka 能直接查（公开接口，不要 key），
        /// Hardcover / ComicVine / Metron / Comic Book Roundup 要注册 key，这里查不了。
        ///
        /// 为什么要单独一步：Kavita 的「外部元数据」显示的是 AniList / MAL / ComicVine 这些库的 id，
        /// 而 Bangumi / MangaUpdates / MangaDex 三个源里根本没有这些数字 ——
        /// 只能拿已经刮到的「原名 / 英文名」去对应的库里反查。
        /// </summary>
        public static ExternalIdResult FindExternalIds(List<string> terms, Action<string> log)
        {
            var res = new ExternalIdResult();
            var list = new List<string>();
            foreach (var t in terms)
            {
                var s = (t ?? "").Trim();
                if (s.Length > 0 && !list.Contains(s)) list.Add(s);
            }
            if (list.Count == 0) return res;

            LookupAniList(list, res, log);
            LookupMangaBaka(list, res, log);

            res.Missed.Add("Hardcover（要 API key）");
            res.Missed.Add("ComicVine（要 API key）");
            res.Missed.Add("Metron（要账号）");
            res.Missed.Add("Comic Book Roundup（无公开接口）");

            if (log != null)
                log(res.Any ? "外部 id：" + res.Describe() : "外部 id：没找到");
            return res;
        }

        const string AniListQuery =
            "query($s:String){Page(perPage:6){media(search:$s,type:MANGA){id idMal format "
            + "title{romaji english native}}}}";

        /// <summary>AniList 公开 GraphQL，不用 key；顺带把 idMal 带回来，MAL 那条也就有了。</summary>
        static void LookupAniList(List<string> terms, ExternalIdResult res, Action<string> log)
        {
            foreach (var term in terms)
            {
                if (!string.IsNullOrEmpty(res.AniListId)) break;
                try
                {
                    var body = "{\"query\":" + MiniJson.Serialize(AniListQuery)
                             + ",\"variables\":{\"s\":" + MiniJson.Serialize(term) + "}}";
                    var txt = Net.PostJson(AniListBase, body, 20000);
                    if (string.IsNullOrEmpty(txt)) continue;

                    var root = MiniJson.Parse(txt) as Dictionary<string, object>;
                    var page = Get(Get(root, "data"), "Page");
                    double best = 0; Dictionary<string, object> pick = null;
                    foreach (var it in Objs(Get(page, "media")))
                    {
                        if (IsNovelWork(S(it, "format"))) continue;
                        var t = Get(it, "title");
                        var score = Score(term, S(t, "romaji"), S(t, "english"), S(t, "native"));
                        if (score > best) { best = score; pick = it; }
                    }
                    if (pick == null || best < 0.72) continue;

                    res.AniListId = S(pick, "id");
                    res.MalId = S(pick, "idMal");
                    var title = Get(pick, "title");
                    res.Titles.Add(S(title, "romaji"));
                    res.Titles.Add(S(title, "english"));
                    res.Titles.Add(S(title, "native"));
                    if (res.Matched.Length == 0) res.Matched = S(title, "english");
                    if (best > res.Score) res.Score = best;
                    if (log != null)
                        log("AniList 命中：" + S(title, "romaji") + "（" + Math.Round(best * 100) + "%）");
                }
                catch (Exception ex) { if (log != null) log("查 AniList 失败：" + ex.Message); }
            }
        }

        /// <summary>MangaBaka 公开 REST（旧域名 api.mangabaka.dev 已停用，走 .org）。</summary>
        static void LookupMangaBaka(List<string> terms, ExternalIdResult res, Action<string> log)
        {
            foreach (var term in terms)
            {
                if (!string.IsNullOrEmpty(res.MangaBakaId)) break;
                try
                {
                    var url = MangaBakaBase + "/v1/series/search?limit=6&q=" + Uri.EscapeDataString(term);
                    var txt = Net.GetText(url, 20000);
                    if (string.IsNullOrEmpty(txt)) continue;

                    var root = MiniJson.Parse(txt) as Dictionary<string, object>;
                    double best = 0; Dictionary<string, object> pick = null;
                    foreach (var it in Objs(Get(root, "data")))
                    {
                        if (IsNovelWork(S(it, "type"))) continue;
                        var alts = new List<string>();
                        alts.Add(S(it, "native_title"));
                        var sec = Get(it, "secondary_titles") as Dictionary<string, object>;
                        if (sec != null)
                            foreach (var kv in sec)
                                foreach (var one in Objs(kv.Value))
                                    alts.Add(S(one, "title"));
                        var score = Score(term, S(it, "title"), S(it, "romanized_title"),
                                          string.Join("|", alts.ToArray()));
                        if (score > best) { best = score; pick = it; }
                    }
                    if (pick == null || best < 0.72) continue;

                    res.MangaBakaId = S(pick, "id");
                    res.Titles.Add(S(pick, "title"));
                    res.Titles.Add(S(pick, "native_title"));
                    if (res.Matched.Length == 0) res.Matched = S(pick, "title");
                    if (best > res.Score) res.Score = best;
                    if (log != null)
                        log("MangaBaka 命中：" + S(pick, "title") + "（" + Math.Round(best * 100) + "%）");
                }
                catch (Exception ex) { if (log != null) log("查 MangaBaka 失败：" + ex.Message); }
            }
        }

        /// <summary>
        /// 当前还空着的字段（带中文名和取值器），用来做两件事：
        /// 判断要不要换词再搜、以及补完之后告诉用户具体补了什么。
        /// </summary>
        static List<KeyValuePair<string, Func<Metadata, string>>> GapFields(Metadata m)
        {
            var all = new List<KeyValuePair<string, Func<Metadata, string>>>
            {
                // 名字也算缺项：以前不在这里，于是「16 项都齐了、只有英文名空着」时
                // FillFrom 根本不跑，英文名永远补不上；反过来补到了也一条日志都没有，
                // 出了错源完全无从追。四个名字都单独列出来，补到哪个就记哪个。
                Pair("中文名", x => x.SeriesChinese), Pair("原名", x => x.SeriesOriginal),
                Pair("英文名", x => x.SeriesEnglish), Pair("系列名", x => x.Series),
                Pair("作者", x => x.Writer), Pair("画师", x => x.Penciller),
                Pair("出版社", x => x.Publisher), Pair("品牌/书系", x => x.Imprint),
                Pair("简介", x => x.Summary), Pair("年份", x => x.Year),
                Pair("类型", x => x.Genre), Pair("标签", x => x.Tags),
                // 地区 / 更新状态只有 Kxx.Moe 这种站点给，之前漏在补空清单外，
                // 于是 Kxx 明明解析出了「地區：日本」也写不进来 —— 用户看到的「地区没补到」就是这。
                Pair("地区", x => x.Region), Pair("更新状态", x => x.Status),
                Pair("分级", x => x.AgeRating), Pair("阅读方向", x => x.Manga),
                Pair("总卷数", x => x.Count), Pair("语言", x => x.LanguageISO),
                Pair("合集", x => x.SeriesGroup), Pair("译者", x => x.Translator),
                Pair("ISBN", x => x.GTIN), Pair("链接", x => x.Web)
            };

            var gaps = new List<KeyValuePair<string, Func<Metadata, string>>>();
            foreach (var p in all)
            {
                var v = p.Value(m);
                if (string.IsNullOrEmpty(v) || v.Trim().Length == 0) gaps.Add(p);
            }
            return gaps;
        }

        /// <summary>按中文键名取回名字，给「名字取自 …」那条日志用。</summary>
        static string NameByKey(Metadata m, string key)
        {
            switch (key)
            {
                case "中文名": return m.SeriesChinese ?? "";
                case "原名": return m.SeriesOriginal ?? "";
                case "英文名": return m.SeriesEnglish ?? "";
                case "系列名": return m.Series ?? "";
            }
            return "";
        }

        static KeyValuePair<string, Func<Metadata, string>> Pair(string key, Func<Metadata, string> f)
        {
            return new KeyValuePair<string, Func<Metadata, string>>(key, f);
        }

        /// <summary>作者/出版社/简介/年份/分类还缺着吗 —— 决定要不要再换一个搜索词试。</summary>
        static bool HasGaps(Metadata m)
        {
            // 分级也算缺项：Bangumi 从不给分级，只有 MangaDex 的 contentRating 靠谱，
            // 提前 break 就永远补不到（用户看到的「年龄分级没了」就是这么来的）。
            return string.IsNullOrEmpty(m.Writer) || string.IsNullOrEmpty(m.Publisher)
                || string.IsNullOrEmpty(m.Summary) || string.IsNullOrEmpty(m.Year)
                || string.IsNullOrEmpty(m.Genre) || string.IsNullOrEmpty(m.AgeRating);
        }

        /// <summary>数一下关键字段填了几个，用来判断「补齐」有没有真的补到东西。</summary>
        static int Filled(Metadata m)
        {
            int n = 0;
            foreach (var v in new[] { m.Series, m.LocalizedSeries, m.Summary, m.Year, m.Publisher,
                                      m.Imprint, m.Writer, m.Penciller, m.Genre, m.Tags, m.Count,
                                      m.LanguageISO, m.Web })
                if (!string.IsNullOrEmpty(v)) n++;
            return n;
        }

        /// <summary>
        /// 三种名字各留一份：中文译名 / 原名 / 英文名。
        /// 显示名取中文优先 —— 这是你自己看的名字；另外两个库里查不到中文名时还要靠它们反查，
        /// 所以不能只留一个。
        /// </summary>
        /// <summary>
        /// 这串拉丁字母是**日文读音转写**（罗马字），还是真正的英文名？
        ///
        /// 只看拼写、不查词典：罗马字里有英文几乎不出现的连续元音 uu/ii/aa、
        /// 日文音节 sh/ch/tsu/ji，以及助词「 no 」；一旦出现英文虚词就按英文算。
        /// 「Neon Genesis Evangelion」没有这些特征 → 英文；
        /// 「Evangelion Yonkoma Zenshuu」「Shingeki no Kyojin」→ 罗马字。
        ///
        /// 宁可把个别英文名误判成罗马字（用户能在表单里改），也不要把罗马字当英文名
        /// 写进 SeriesEnglish —— 后者等于把「这本书的英文名」彻底写错，而且再也补不回来。
        /// </summary>
        public static bool LooksRomaji(string s)
        {
            var t = (s ?? "").Trim().ToLowerInvariant();
            if (t.Length == 0) return false;

            var padded = " " + t + " ";
            foreach (var w in new[] { " the ", " of ", " and ", " to ", " in ", " an ", " is ", " are ",
                                      " my ", " your ", " his ", " her ", " this ", " that ", " with ",
                                      " for ", " from ", " project ", " school ", " story ", " days " })
                if (padded.IndexOf(w, StringComparison.Ordinal) >= 0) return false;

            if (padded.IndexOf(" no ", StringComparison.Ordinal) >= 0) return true;   // 日文助词
            if (Regex.IsMatch(t, "uu|ii|aa")) return true;                            // 长音
            if (Regex.IsMatch(t, "sh[aeiou]|ch[aeiou]|tsu|j[aeiou]")) return true;    // 日文音节
            return false;
        }

        /// <summary>拉丁字母的名字按「英文 / 罗马字」归位，已有的值不覆盖。</summary>
        public static void SetLatinName(Metadata m, string name)
        {
            if (m == null) return;
            var v = (name ?? "").Trim();
            if (v.Length == 0 || !IsLatinTitle(v)) return;
            if (LooksRomaji(v))
            {
                if (string.IsNullOrEmpty(m.SeriesRomaji)) m.SeriesRomaji = v;
                return;
            }
            if (string.IsNullOrEmpty(m.SeriesEnglish)) m.SeriesEnglish = v;
        }

        static void SetNames(Metadata m, string zh, string original, string english, string fallback)
        {
            m.SeriesChinese = (zh ?? "").Trim();
            m.SeriesOriginal = (original ?? "").Trim();
            /* 拉丁名要分「英文名」和「罗马字」：以前一律塞 SeriesEnglish，
               MU 那种只有罗马字的库就把英文名写成了 Yonkoma Zenshuu。 */
            m.SeriesEnglish = "";
            SetLatinName(m, (english ?? "").Trim());

            // 显示名按「语言优先级」挑：用户把英文排第一时，Series 就该是英文名。
            // 默认顺序（简中 → 繁中 → 英文）与原来的「中文优先」完全一致。
            var order = new List<string>();
            foreach (var lang in LangPriority)
            {
                var key = lang == "ja" ? "orig" : (lang == "en" ? "en" : "zh");
                if (!order.Contains(key)) order.Add(key);
            }
            foreach (var key in new[] { "zh", "orig", "en" })
                if (!order.Contains(key)) order.Add(key);

            var display = "";
            foreach (var key in order)
            {
                display = key == "zh" ? m.SeriesChinese
                        : (key == "orig" ? m.SeriesOriginal : m.SeriesEnglish);
                if (display.Length > 0) break;
                display = "";
            }
            if (display.Length == 0) display = fallback ?? "";

            m.Series = display;
            // Kavita 的本地化名：显示的不是中文时把中文名放这里；两者相同就留空
            m.LocalizedSeries = (m.SeriesChinese.Length > 0 && m.SeriesChinese != display) ? m.SeriesChinese : "";
            m.SeriesSort = display;
        }

        /// <summary>纯拉丁字母（英文 / 罗马字），用来把「英文名」从别名堆里挑出来。</summary>
        static bool IsLatinTitle(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            bool any = false;
            foreach (var c in s)
            {
                if (c >= '\u0250') return false;      // 假名、汉字、谚文都不算
                if (char.IsLetter(c)) any = true;
            }
            return any;
        }

        /// <summary>
        /// 只用 ASCII 字符的标题。IsLatinTitle 太宽 —— 越南语（Đảo Hải Tặc）、
        /// 各种带变音符的转写都算「拉丁」，但它们绝不是英文名。
        /// 别名里没有「英文名」字段时用它兜底，宁可空着也别写进一门外语。
        /// </summary>
        static bool IsAsciiTitle(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            bool any = false;
            foreach (var c in s)
            {
                if (c > '\u007e') return false;
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')) any = true;
            }
            return any;
        }

        static bool HasCjk(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (var c in s)
                if (c >= '\u3041' && c <= '\u9fff') return true;
            return false;
        }

        // ------------------------------------------------------------ Bangumi 认证
        static DateTime _tokenRefreshFailAt = DateTime.MinValue;

        /// <summary>
        /// 取可用的 Bearer token。Bangumi 只支持 authorization code 授权，
        /// 配置里存的是授权后拿到的 access/refresh token（App ID/Secret 仅用于换 token）。
        /// 过期就静默刷新；连续失败 10 分钟内不再重试，避免拖慢每次查询。
        /// </summary>
        static string BangumiAuthToken(bool allowRefresh = true)
        {
            var token = Api.BangumiAccessToken ?? "";
            if (token.Length == 0) return "";
            if (Api.BangumiTokenExpire > DateTime.Now.AddMinutes(2)) return token;
            if (!allowRefresh || DateTime.Now < _tokenRefreshFailAt
                || string.IsNullOrEmpty(Api.BangumiRefreshToken)
                || string.IsNullOrEmpty(Api.BangumiAppId)
                || string.IsNullOrEmpty(Api.BangumiAppSecret)) return token;

            try
            {
                var body = "grant_type=refresh_token"
                         + "&client_id=" + Uri.EscapeDataString(Api.BangumiAppId)
                         + "&client_secret=" + Uri.EscapeDataString(Api.BangumiAppSecret)
                         + "&refresh_token=" + Uri.EscapeDataString(Api.BangumiRefreshToken)
                         + "&redirect_uri=" + Uri.EscapeDataString(Api.BangumiRedirectUri);
                var txt = Net.PostForm(WebUrl("/oauth/access_token"), body, 15000);
                var d = string.IsNullOrEmpty(txt) ? null : MiniJson.Parse(txt) as Dictionary<string, object>;
                var fresh = d == null ? "" : S(d, "access_token");
                if (fresh.Length > 0)
                {
                    var seconds = d.ContainsKey("expires_in") ? Convert.ToDouble(d["expires_in"]) : 604800;
                    Api.UpdateBangumiTokens(fresh, S(d, "refresh_token"), DateTime.Now.AddSeconds(seconds));
                    _tokenRefreshFailAt = DateTime.MinValue;
                    ClearBangumiCache();
                    return fresh;
                }
            }
            catch { }
            _tokenRefreshFailAt = DateTime.Now.AddMinutes(10);
            return token;
        }

        /// <summary>地址或凭据变化时作废 Bangumi 请求和逐卷缓存。</summary>
        public static void ClearBangumiCache()
        {
            BgmJsonCache.Clear();
            VolIsbnCache.Clear();
            _bangumiApiRetryAt = DateTime.MinValue;
        }

        static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Tuple<DateTime, string>> BgmJsonCache =
            new System.Collections.Concurrent.ConcurrentDictionary<string, Tuple<DateTime, string>>();

        /// <summary>条目详情在补空、ISBN、合集名三步里会被反复请求，缓存 10 分钟。</summary>
        static string BangumiJson(string url)
        {
            var token = BangumiAuthToken();
            var key = url + "\u0001" + token;
            Tuple<DateTime, string> hit;
            if (BgmJsonCache.TryGetValue(key, out hit) && DateTime.Now < hit.Item1) return hit.Item2;
            var txt = Net.GetText(url, 15000, token);
            if (!string.IsNullOrEmpty(txt))
                BgmJsonCache[key] = Tuple.Create(DateTime.Now.AddMinutes(10), txt);
            return txt;
        }

        // ------------------------------------------------------------ Bangumi
        // API 搜索接口会整段 502（详情接口正常），失败后先走站内搜索，
        // 5 分钟内不再反复打这个接口 —— 否则每个搜索词变体都要等一次超时。
        static DateTime _bangumiApiRetryAt = DateTime.MinValue;

        static List<Candidate> SearchBangumi(string term, Action<string> log)
        {
            var rows = new List<Dictionary<string, object>>();
            var token = BangumiAuthToken();
            if (DateTime.Now >= _bangumiApiRetryAt)
            {
                var body = "{\"keyword\":" + MiniJson.Serialize(term) + ",\"filter\":{\"type\":[1]},\"limit\":30}";
                var txt = Net.PostJson(ApiUrl("/v0/search/subjects"), body, 3000, token);
                if (string.IsNullOrEmpty(txt))
                {
                    _bangumiApiRetryAt = DateTime.Now.AddMinutes(5);
                    if (log != null)
                        log("Bangumi 搜索接口 " + (string.IsNullOrEmpty(Net.LastError) ? "没有响应" : Net.LastError)
                            + "，改用旧版接口");
                }
                else
                {
                    var root = MiniJson.Parse(txt) as Dictionary<string, object>;
                    rows = Objs(Get(root, "data")).ToList();

                    // 站点搜索并不总是把书打到 type=1：偶尔只有限制类型时反而零命中。
                    if (rows.Count == 0)
                    {
                        var loose = Net.PostJson(ApiUrl("/v0/search/subjects"),
                            "{\"keyword\":" + MiniJson.Serialize(term) + ",\"limit\":30}", 3000, token);
                        var looseRoot = string.IsNullOrEmpty(loose) ? null : MiniJson.Parse(loose) as Dictionary<string, object>;
                        if (looseRoot != null) rows = Objs(Get(looseRoot, "data")).ToList();
                    }
                }
            }

            // 旧版 /search/subject/{关键词} 搜索质量比 v0 好，而且目前仍可用；
            // 它偶尔对某些词返回 404，那时再退到站内 HTML。
            if (rows.Count == 0)
            {
                var legacy = SearchBangumiLegacy(term, token, log);
                if (legacy != null && legacy.Count > 0) return legacy;
                return SearchBangumiWeb(term, log);
            }

            var list = new List<Candidate>();
            foreach (var it in rows)
            {
                var platform = S(it, "platform");
                if (IsBangumiNovelPlatform(platform)) continue;   // 小说 / 轻小说不是漫画
                var nameCn = S(it, "name_cn");
                var name = S(it, "name");
                list.Add(new Candidate
                {
                    Source = Bangumi,
                    Id = S(it, "id"),
                    Title = string.IsNullOrEmpty(nameCn) || nameCn == name ? name : nameCn,
                    TitleAlt = string.IsNullOrEmpty(nameCn) || nameCn == name ? "" : name,
                    Aliases = BangumiAliases(it, nameCn, name),
                    Year = YearOf(S(it, "date")),
                    Type = platform,
                    CoverUrl = S(Get(it, "images"), "large"),
                    Summary = S(it, "summary")
                });
            }
            return list;
        }

        /// <summary>旧版搜索 API：搜索质量优于 v0，且不依赖那个正在 502 的端点。</summary>
        static List<Candidate> SearchBangumiLegacy(string term, string token, Action<string> log)
        {
            var url = ApiUrl("/search/subject/" + Uri.EscapeDataString(term ?? ""))
                    + "?type=1&responseGroup=large";
            var txt = Net.GetText(url, 12000, token);
            if (string.IsNullOrEmpty(txt)) return null;

            var root = MiniJson.Parse(txt) as Dictionary<string, object>;
            if (root == null || !root.ContainsKey("list")) return null;

            var list = new List<Candidate>();
            foreach (var it in Objs(Get(root, "list")))
            {
                var nameCn = S(it, "name_cn");
                var name = S(it, "name");
                if (nameCn.Length == 0 && name.Length == 0) continue;
                list.Add(new Candidate
                {
                    Source = Bangumi,
                    Id = S(it, "id"),
                    Title = nameCn.Length > 0 ? nameCn : name,
                    TitleAlt = nameCn.Length > 0 && nameCn != name ? name : "",
                    Aliases = string.Join("|", new[] { nameCn, name }.Where(x => !string.IsNullOrEmpty(x))
                                                                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray()),
                    Year = YearOf(S(it, "air_date")),
                    Type = "漫画",
                    CoverUrl = S(Get(it, "images"), "large"),
                    Summary = Clean(S(it, "summary"))
                });
            }
            if (log != null && list.Count > 0) log("Bangumi 旧版搜索接口：" + list.Count + " 条");
            return list;
        }

        /// <summary>
        /// 最后一档备用路线：Bangumi 站内 POST /subject_search 会 302 到结果页。
        /// 只取条目 id / 双语标题 / 日期 / 封面，详情仍走 GET /v0/subjects/{id}。
        /// </summary>
        static List<Candidate> SearchBangumiWeb(string term, Action<string> log)
        {
            var html = Net.PostForm(WebUrl("/subject_search"),
                "cat=1&search_text=" + Uri.EscapeDataString(term ?? ""), 20000);
            if (string.IsNullOrEmpty(html))
            {
                if (log != null) log("Bangumi 站内搜索也没有响应"
                    + (string.IsNullOrEmpty(Net.LastError) ? "" : "（" + Net.LastError + "）"));
                return null;
            }

            var list = new List<Candidate>();
            foreach (Match m in Regex.Matches(html, "<li id=\"item_(\\d+)\"[^>]*>(.*?)</li>", RegexOptions.Singleline))
            {
                var id = m.Groups[1].Value;
                var block = m.Groups[2].Value;
                var t = Regex.Match(block, "<a href=\"/subject/" + id + "\" class=\"l\">(.*?)</a>", RegexOptions.Singleline);
                var alt = Regex.Match(block, "<small class=\"grey\">(.*?)</small>", RegexOptions.Singleline);
                var info = Regex.Match(block, "<p class=\"info tip\">(.*?)</p>", RegexOptions.Singleline);
                var img = Regex.Match(block, "<img src=\"(//lain\\.bgm\\.tv/[^\"]+)\" class=\"cover\"");

                var zh = WebText(t.Success ? t.Groups[1].Value : "");
                var orig = WebText(alt.Success ? alt.Groups[1].Value : "");
                if (zh.Length == 0) zh = orig;
                if (zh.Length == 0) continue;

                var names = new List<string>();
                AddName(names, zh); AddName(names, orig);
                var cover = img.Success ? "https:" + img.Groups[1].Value : "";
                list.Add(new Candidate
                {
                    Source = Bangumi,
                    Id = id,
                    Title = zh,
                    TitleAlt = orig == zh ? "" : orig,
                    Aliases = string.Join("|", names.ToArray()),
                    Year = YearOf(WebText(info.Success ? info.Groups[1].Value : "")),
                    Type = "漫画",
                    CoverUrl = cover
                });
                if (list.Count >= 30) break;
            }

            if (log != null && list.Count > 0) log("Bangumi 站内搜索回退：" + list.Count + " 条");
            return list;
        }

        static string WebText(string s)
        {
            var noTags = Regex.Replace(s ?? "", "<[^>]+>", " ", RegexOptions.Singleline);
            return System.Net.WebUtility.HtmlDecode(noTags).Trim();
        }

        /// <summary>品牌 / 书系的字段名（Bangumi 各条目写法不统一，按包含判断）。</summary>
        static bool IsImprintKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            foreach (var w in new[] { "书系", "書系", "文库", "文庫", "丛书", "叢書",
                                      "品牌", "レーベル", "レーベル名", "ブランド", "label", "imprint" })
                if (IndexOfIgnore(key, w) >= 0) return true;
            return false;
        }

        /// <summary>合集 / 书单的字段名。注意不能把「系列序号」当成系列名。</summary>
        static bool IsSeriesKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            if (IndexOfIgnore(key, "序号") >= 0 || IndexOfIgnore(key, "番号") >= 0) return false;
            foreach (var w in new[] { "系列", "シリーズ", "所属系列" })
                if (IndexOfIgnore(key, w) >= 0) return true;
            return false;
        }

        static string DemographicLabel(string v)
        {
            switch ((v ?? "").ToLowerInvariant())
            {
                case "shounen": return "少年向";
                case "shoujo": return "少女向";
                case "seinen": return "青年向";
                case "josei": return "女性向";
                case "kodomo": return "儿童向";
            }
            return "";
        }

        static string StatusLabel(string v)
        {
            switch ((v ?? "").ToLowerInvariant())
            {
                case "ongoing": return "连载中";
                case "completed": return "已完结";
                case "hiatus": return "休刊中";
                case "cancelled": return "已取消";
            }
            return "";
        }

        /// <summary>
        /// Bangumi 搜索结果里带 infobox，但以前只有主标题参与匹配：
        /// 用户按别名/罗马字搜到的条目常因此排到很后面。把别名一并收进候选。
        /// </summary>
        static string BangumiAliases(Dictionary<string, object> it, string nameCn, string name)
        {
            var names = new List<string>();
            foreach (var box in Objs(Get(it, "infobox")))
            {
                var key = S(box, "key");
                if (key != "别名" && key != "中文名" && key != "原版名称" && key != "英文名") continue;
                var val = InfoboxValue(Get(box, "value"));
                if (!string.IsNullOrEmpty(val)) names.AddRange(SplitWords(val));
            }
            AddName(names, nameCn); AddName(names, name);
            return string.Join("|", names.Where(x => !string.IsNullOrEmpty(x.Trim()))
                                         .Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        }

        static Metadata FetchBangumi(string id)
        {
            var txt = BangumiJson(ApiUrl("/v0/subjects/" + id));
            if (string.IsNullOrEmpty(txt)) return null;
            var d = MiniJson.Parse(txt) as Dictionary<string, object>;
            if (d == null) return null;
            var platform = S(d, "platform");
            if (IsBangumiNovelPlatform(platform))
                throw new InvalidOperationException("Bangumi #" + id + " 是小说（" + platform + "），不是漫画");

            var m = new Metadata { SourceName = LabelOf(Bangumi), SourceId = id, BangumiId = id };
            var nameCn = S(d, "name_cn");
            var name = S(d, "name");
            SetNames(m, nameCn, name, "", name);
            m.Summary = Clean(S(d, "summary"));
            /* Bangumi 的 date 本来就是完整日期（2010-06-26），以前只取年份，
               月和日直接丢掉 —— 单册页的「出版时间」永远只剩一个年。
               用户的硬要求是「年份以 Bangumi 为准」，这里连月日一起拿。 */
            SetDate(m, S(d, "date"));
            m.CoverUrl = S(Get(d, "images"), "large");
            m.Web = WebUrl("/subject/" + id);
            m.SourceUrl = m.Web;

            // 先解析 infobox：作者、出版社、别名都要先拿到，后面过滤标签时才知道该剔掉哪些词
            var noise = new List<string>();
            /* 别名里猜出来的英文名先存着，等整张 infobox 走完再决定要不要用 ——
               infobox 的顺序是条目编辑者随手排的，别名常排在「英文名」前面，
               边扫边写会出现「拼音先占位、真正的英文名字段反而写不进去」。 */
            var aliasEn = "";
            foreach (var box in Objs(Get(d, "infobox")))
            {
                var key = S(box, "key");
                var val = InfoboxValue(Get(box, "value"));
                if (string.IsNullOrEmpty(val)) continue;

                if (key == "作者" || key == "漫画家" || key == "漫画" || key == "作画"
                    || key == "イラスト" || key == "画")
                {
                    /* ComicInfo 里 Writer 是「主要创作者」，Penciller 是「作画」。
                       以前这两栏都填同一个值 —— 对单作者漫画没错，但画集的「作者」往往是
                       制作公司（实测 6157：作者=出版社=ガイナックス），于是「画师」栏
                       凭空出现一个出版社名。现在只把明确表示「画」的字段写进 Penciller。 */
                    var isArtist = key == "作画" || key == "イラスト" || key == "画";
                    if (isArtist) m.Penciller = Join(m.Penciller, val);
                    else m.Writer = Join(m.Writer, val);
                    noise.AddRange(SplitWords(val));
                }
                else if (key == "原作" || key == "脚本" || key == "原作・脚本" || key == "シナリオ")
                {
                    // 原作不是作者：ComicInfo 没有这个字段，塞进 Writer 会让「作者」栏变成两个人。
                    // 写进备注留痕，界面上可以在「更多 → 备注」里看到和修改。
                    m.Notes = Join(m.Notes, "原作：" + val);
                    noise.AddRange(SplitWords(val));
                }
                else if (key == "出版社")
                {
                    // Bangumi 常把多家出版社塞进一个值（用「、」分隔），统一成 "A / B"
                    m.Publisher = JoinDelimited(m.Publisher, val);
                    noise.AddRange(SplitWords(val));
                }
                else if (IsImprintKey(key))
                {
                    // 品牌/书系：角川的「電撃コミックス」、集英社的「ジャンプ・コミックス」都在这。
                    // 字段名各条目写法不统一（书系 / レーベル / ブランド / 出版社系列 …），
                    // 所以按关键词包含判断，别只认死几个整名。
                    // 偶尔有人把「網絡 / 台版」这类版次写进レーベル，那跟书系不是一回事，挡掉。
                    if (!IsEditionWord(val)) m.Imprint = Join(m.Imprint, val);
                }
                else if (IsSeriesKey(key))
                {
                    // 合集/书单：Komga 的 SeriesGroup、Kavita 的 Collection 都用它归类
                    m.SeriesGroup = Join(m.SeriesGroup, val);
                }
                else if (key == "ISBN" || key == "isbn")
                {
                    m.GTIN = FirstDigits(val);
                }
                /* 发售日 / 连载开始：只有 date 为空时才用它兜底（date 是条目级的权威日期）。
                   这两个字段常写完整日期（2000年10月14日），以前只取年份，月日丢了。 */
                else if (key == "发售日" || key == "连载开始")
                {
                    if (string.IsNullOrEmpty(m.Year)) SetDate(m, val);
                }
                else if (key == "英文名" || key == "英文" || key == "English")
                {
                    // Bangumi 的 infobox 里本来就有专门的「英文名」字段，而且它是唯一有明确语义的英文名来源。
                    // 以前没认这个键，反而在「别名」里抓第一个拉丁词当英文名 —— 中文/韩国作品的别名
                    // 常是拼音或罗马字（Doupo Cangqiong / Hayeolgi），于是 SeriesEnglish 被写成拼音，
                    // 后面 MangaBaka / AniList 的真空英文名因为「字段已填」再也补不上。
                    var en = InfoboxValue(Get(box, "value")).Trim();
                    if (en.Length > 0) SetLatinName(m, en);
                }
                else if (key == "别名")
                {
                    // 别名里往往藏着英文名（有的作品 Bangumi 只在别名里写英文），
                    // 那是去 AniList / MangaBaka 反查时命中率最高的一个词，全部留下来当搜索词。
                    // 但只在没有任何明确英文名时才把它当 SeriesEnglish，且要求是全 ASCII
                    // （Đảo Hải Tặc 这类带变音符的越南语 / 各种转写不算英文）。
                    noise.AddRange(SplitWords(val));
                    foreach (var a in SplitWords(val))
                    {
                        var s = a.Trim();
                        if (s.Length < 2) continue;
                        if (HasKana(s)) { if (string.IsNullOrEmpty(m.SeriesOriginal)) m.SeriesOriginal = s; }
                        else if (IsAsciiTitle(s) && aliasEn.Length == 0) aliasEn = s;
                    }
                }
                else if (key == "册数" || key == "卷数") { m.Count = FirstInt(val); }
                else if (key == "话数") { if (string.IsNullOrEmpty(m.Count)) m.Count = FirstInt(val); }
            }

            /* 整张 infobox 走完再补：明确写了「英文名」的字段优先，别名里猜出来的只是兜底。
               两条都没命中就让英文名空着 —— 交给 MangaBaka / AniList / MAL / MangaDex 这些
               真正的英文库去补（补到了会在日志里写「名字取自 谁 #id《它自己的标题》」）。 */
            if (aliasEn.Length > 0) SetLatinName(m, aliasEn);

            // 标签：全量保留，但要分「类型」和「标签」两批 —— 两边同值就不是分类了。
            // Bangumi 的标签没有类别信息，只能靠词表分：命中类型词表的进 Genre，
            // 其余（作品名、梗、状态、卷数、出版社…）进 Tags。词表宁全勿缺：
            // 漏一个只是掉进 Tags，不会丢，也不会像以前「前 6 个算类型」那样把无关词硬塞进分类。
            var tags = new List<string>();
            foreach (var t in Objs(Get(d, "tags")))
            {
                var tn = S(t, "name");
                if (!string.IsNullOrEmpty(tn) && !IsNoiseTag(tn, m, noise)) tags.Add(tn);
            }
            if (tags.Count > 0)
            {
                var genre = new List<string>();
                var rest = new List<string>();
                foreach (var t in tags)
                    (GenreWords.Contains(t.Trim()) ? genre : rest).Add(t);
                m.Genre = string.Join(", ", genre.ToArray());
                m.Tags = string.Join(", ", rest.ToArray());
            }

            var volumes = S(d, "volumes");
            if (string.IsNullOrEmpty(m.Count) && volumes != "0") m.Count = volumes;

            // 合集/书单：infobox 的「系列」只有一部分条目填过。
            // 没填就按关联条目推：单行本取「系列」关系，主条目取同 IP 的动画/游戏名。
            if (string.IsNullOrEmpty(m.SeriesGroup)) m.SeriesGroup = BangumiSeriesGroup(id, m);

            // 语言不猜：LanguageISO 表示「你收藏的这一本是什么语言」，
            // 而 Bangumi 记的是原作的语言。中文版漫画被标成 ja，Komga 里筛选就全乱了。
            // 语言来源只有两个：包内已有的值、用户在下拉里选的。
            Finalize(m);
            return m;
        }

        /// <summary>
        /// 合集 / 书单的名字。两级判断：
        /// 1. 关联里有 relation=系列 的（单行本 → 主系列），直接拿来用；
        /// 2. 否则在关联的**动画 / 游戏**条目里挑「IP 主名」：必须是当前系列名的前缀，
        ///    且不能跟当前作品同名（改编游戏的标题常和漫画一模一样，那不叫合集）。
        ///    多个候选取最短的 —— 「新世纪福音战士」比「新世纪福音战士 钢铁的女朋友」更像合集名。
        /// 都不满足就留空，不硬凑一个错合集。
        /// </summary>
        static string BangumiSeriesGroup(string id, Metadata m)
        {
            var list = BangumiRelations(id);

            // 1. 明确的「系列」关系
            foreach (var d in list)
            {
                if (IndexOfIgnore(S(d, "relation"), "系列") < 0) continue;
                var n = S(d, "name_cn");
                if (n.Length == 0) n = S(d, "name");
                if (n.Length > 0) return n;
            }

            // 2. IP 主名。只认动画(2) / 游戏(4)：书籍类多半是单行本或公式书，拿来当合集必错。
            var selves = new List<string>();
            foreach (var s in new[] { m.Series, m.SeriesChinese, m.SeriesOriginal })
            {
                var v = (s ?? "").Trim();
                if (v.Length > 0 && !selves.Contains(v)) selves.Add(v);
            }

            string best = "";
            var anime = new List<string>();
            foreach (var d in list)
            {
                var type = S(d, "type");
                if (type != "2" && type != "4") continue;

                var n = S(d, "name_cn");
                if (n.Length == 0) n = S(d, "name");
                if (n.Length == 0) continue;

                // 作品自己的改编动画常和漫画同名 —— 那不是合集，别把书名填回合集栏
                if (selfNorm(selves).Contains(Norm(n))) continue;
                if (type == "2") anime.Add(n);

                if (!IsIpHolder(n, selves)) continue;
                if (best.Length == 0 || n.Length < best.Length) best = n;
            }
            if (best.Length > 0) return best;

            // 3. 兜底：标题跟 IP 主名完全不像、但条目只关联了一部动画时，那部动画就是合集。
            //    典型是「EVANGELION四格新世紀」→ 动画「新世纪福音战士」这种跨语言写法，
            //    前缀比较必然失败。宁可给出这个明显属于同一 IP 的名字，也不要合集空着。
            if (anime.Count == 1) return anime[0];
            return "";
        }

        static List<string> selfNorm(List<string> selves)
        {
            var r = new List<string>();
            foreach (var s in selves) r.Add(Norm(s));
            return r;
        }

        /// <summary>
        /// 关联条目：先走 API（快、字段全）；API 对没有关联的老条目会 502，
        /// 这时解析条目网页的「关联条目」区块 —— 网页里一直有，而且带中文名。
        /// </summary>
        static List<Dictionary<string, object>> BangumiRelations(string id)
        {
            var list = new List<Dictionary<string, object>>();
            var txt = BangumiJson(ApiUrl("/v0/subjects/" + id + "/subjects"));
            if (!string.IsNullOrEmpty(txt))
            {
                var arr = MiniJson.Parse(txt) as object[];
                if (arr != null)
                {
                    foreach (var o in arr)
                    {
                        var d = o as Dictionary<string, object>;
                        if (d == null) continue;
                        list.Add(d);
                    }
                    if (list.Count > 0) return list;
                }
            }
            return WebRelations(id);
        }

        static List<Dictionary<string, object>> WebRelations(string id)
        {
            var res = new List<Dictionary<string, object>>();
            var html = Net.GetText(WebUrl("/subject/" + id), 12000);
            if (string.IsNullOrEmpty(html)) return res;

            int i = html.IndexOf("关联条目", StringComparison.Ordinal);
            if (i < 0) return res;
            int end = html.IndexOf("subject_section", i + 4, StringComparison.Ordinal);
            var block = end > i ? html.Substring(i, end - i) : html.Substring(i);

            foreach (Match li in Regex.Matches(block, "<li class=\"sep\">(.*?)</li>", RegexOptions.Singleline))
            {
                var body = li.Groups[1].Value;
                var rel = Regex.Match(body, "<span class=\"sub\">(.*?)</span>", RegexOptions.Singleline);
                var sid = Regex.Match(body, "href=\"/subject/(\\d+)\"[^>]*class=\"title\"");
                if (!sid.Success) sid = Regex.Match(body, "href=\"/subject/(\\d+)\"");
                var nm = Regex.Match(body, "<a href=\"/subject/\\d+\" class=\"title\">(.*?)</a>", RegexOptions.Singleline);
                var cn = Regex.Match(body, "title=\"([^\"]+)\"[^>]*class=\"avatar");
                if (!sid.Success) continue;

                var relation = WebText(rel.Success ? rel.Groups[1].Value : "");
                var name = WebText(nm.Success ? nm.Groups[1].Value : "");
                var nameCn = System.Net.WebUtility.HtmlDecode(cn.Success ? cn.Groups[1].Value : "");
                res.Add(new Dictionary<string, object>
                {
                    {"relation", relation},
                    {"type", TypeOfRelation(relation)},
                    {"name", name},
                    {"name_cn", nameCn}
                });
            }
            return res;
        }

        static string TypeOfRelation(string relation)
        {
            if (IndexOfIgnore(relation, "动画") >= 0) return "2";
            if (IndexOfIgnore(relation, "游戏") >= 0) return "4";
            if (IndexOfIgnore(relation, "系列") >= 0) return "0";
            return "1";
        }

        /// <summary>
        /// 候选名是不是「当前作品的上级 IP」：当前系列名以它开头，且比它长。
        /// 「新世纪福音战士」是「新世纪福音战士 碇真嗣育成计划」的前缀 → 可以当合集；
        /// 同名条目（改编游戏）归一化后与当前名等长 → 不算。
        /// </summary>
        static bool IsIpHolder(string candidate, List<string> selves)
        {
            var c = Norm(candidate);
            if (c.Length < 2) return false;
            foreach (var s in selves)
            {
                var v = Norm(s);
                if (v.Length <= c.Length) continue;
                if (v.StartsWith(c, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        /// <summary>从「ISBN 978-4-04-…」这类值里抠出数字（ComicInfo 的 GTIN 只认纯数字）。</summary>
        static string FirstDigits(string s)
        {
            var m = Regex.Match(s ?? "", @"\d[\d\-\s]{8,20}\d");
            if (!m.Success) return "";
            var d = Regex.Replace(m.Value, @"[^0-9]", "");
            return (d.Length == 10 || d.Length == 13) ? d : "";
        }

        static int IndexOfIgnore(string hay, string needle)
        {
            return (hay ?? "").IndexOf(needle, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>有没有假名 —— 有就基本能断定是日文原版。</summary>
        static bool HasKana(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (var c in s)
                if ((c >= '\u3041' && c <= '\u309f') || (c >= '\u30a1' && c <= '\u30fa')) return true;
            return false;
        }

        /// <summary>
        /// 收尾归一：把来源没给、但能从别的线索推出来的字段补上。
        /// 只在为空时填 —— 来源明确给了值就以来源为准。
        /// </summary>
        static void Finalize(Metadata m)
        {
            // 阅读方向：日文原版右开（YesAndRightToLeft），中/韩/英左开（No）。
            // 留空在 Komga 里等于 Unknown，某些阅读器会按左开处理，日漫就整本倒着翻。
            // 只在语言已知时推：Bangumi 没有语言字段，早推会把日漫错标成左开，
            // 而且非空之后别的来源就补不进来了（FillFrom 只补空）。
            if (string.IsNullOrEmpty(m.Manga) && !string.IsNullOrEmpty(m.LanguageISO))
                m.Manga = (m.LanguageISO == "ja") ? "YesAndRightToLeft" : "No";

            // 分级：来源没给就从标签里找最重的那一档
            if (string.IsNullOrEmpty(m.AgeRating))
            {
                var pool = ((m.Genre ?? "") + "," + (m.Tags ?? "")).ToLowerInvariant();
                if (pool.IndexOf("r-18") >= 0 || pool.IndexOf("成人") >= 0
                    || pool.IndexOf("18禁") >= 0 || pool.IndexOf("成人向") >= 0)
                    m.AgeRating = "Adults Only";
                else if (pool.IndexOf("青年") >= 0 || pool.IndexOf("mature") >= 0)
                    m.AgeRating = "Mature";
            }
        }

        static string[] SplitWords(string s)
        {
            return (s ?? "").Split(new[] { ',', '/', '、', '，', '|' }, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>
        /// 类型词表：命中这里的标签算「类型」进 Genre，其余算「标签」进 Tags。
        /// Bangumi 的标签没有类别字段，只能靠词表分。宁全勿缺：漏掉的只是掉进 Tags，
        /// 不会丢，也不会像旧版「前 6 个算类型」那样把「全18卷」「补标」硬塞进分类。
        /// 简繁都收，日文常用写法也收 —— 同一个条目不同人打的字不一样。
        /// </summary>
        static readonly HashSet<string> GenreWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // 大方向
            "剧情", "故事", "叙事", "群像", "热血", "黑暗", "虐心", "黑深残", "励志", "燃",
            // 恋爱
            "恋爱", "戀愛", "恋愛", "爱情", "愛情", "純愛", "纯爱", "青梅竹马", "三角恋", "后宫", "ハーレム", "逆后宫",
            // 喜剧
            "喜剧", "喜劇", "搞笑", "幽默", "コメディ", "恶搞", "惡搞", "吐槽", "四格",
            // 校园 / 青春
            "校园", "校園", "學園", "学園", "学校", "青春", "社团", "社團",
            // 日常 / 治愈
            "日常", "治愈", "治癒", "空氣系", "空气系", "温馨", "溫馨",
            // 奇幻
            "奇幻", "ファンタジー", "魔法", "魔法少女", "异世界", "異世界", "转生", "轉生", "妖怪", "怪物",
            "神话", "神話", "恶魔", "惡魔", "吸血鬼", "僵尸", "喪屍", "丧尸", "龙", "龍",
            // 科幻
            "科幻", "SF", "赛博朋克", "賽博龐克", "废土", "廢土", "末日", "末世", "未来", "未來", "时空", "時空",
            // 机甲 / 战斗
            "机战", "機戰", "机器人", "機器人", "机甲", "機甲", "メカ", "战斗", "戰鬥", "バトル", "动作", "動作",
            "アクション", "格斗", "格鬥", "武斗", "武侠", "武俠",
            // 冒险
            "冒险", "冒險", "冒険", "探险", "探險",
            // 悬疑 / 恐怖
            "悬疑", "懸疑", "推理", "ミステリ", "侦探", "偵探", "惊悚", "驚悚", "サスペンス", "恐怖", "horror", "猎奇", "獵奇", "グロ",
            // 运动 / 音乐 / 美食
            "运动", "運動", "スポーツ", "体育", "體育", "竞技", "競技", "音乐", "音樂", "音楽", "乐队", "樂隊",
            "美食", "グルメ", "料理", "烹饪",
            "篮球", "足球", "棒球", "网球", "排球", "游泳", "拳击", "剑道", "柔道", "空手道", "相扑", "田径",
            "登山", "钓鱼", "赛车", "自行车", "围棋", "将棋", "麻将", "电竞", "舞蹈", "摄影", "美术",
            // 社会向
            "职场", "職場", "仕事", "社畜", "历史", "歷史", "歴史", "军事", "軍事", "战争", "戰爭", "戦争",
            "政治", "犯罪", "黑帮", "黑幫", "黑道", "不良", "极道", "極道", "悬疑推理",
            // 情感向
            "情感", "催泪", "催淚", "感动", "感動", "致郁", "鬱",
            // 百合 / BL
            "百合", "GL", "耽美", "BL", "Yaoi", "Yuri",
            // 设定 / 属性
            "超能力", "能力", "异能", "異能", "变身", "變身", "变装", "變裝", "女装", "女裝", "偽娘", "伪娘",
            "猫娘", "獸耳", "兽耳", "时间循环", "平行世界", "轮回", "灵异", "靈異", "超自然", "幽灵", "咒术",
            "忍者", "武士", "骑士", "海盗", "宫廷", "王族", "贵族", "宿舍", "社团", "打工", "克苏鲁", "蒸汽朋克",
            // 行业 / 职业
            "偶像", "演艺", "娱乐圈", "声优", "动画制作", "游戏制作", "漫画业界", "编辑", "医疗", "医生",
            "律师", "警察", "教师", "厨师", "旅行", "文学", "心理", "社会", "经济", "商业", "金融",
            // 受众 / 分级
            "少年", "少女", "青年", "成人", "成人向", "R-18", "エロ", "18禁", "一般向", "全年龄", "全年齡"
        };

        /// <summary>标签里混进来的非分类词：纯数字、系列名/别名、作者名、出版社名。</summary>
        static bool IsNoiseTag(string tag, Metadata m, List<string> extra)
        {
            var t = (tag ?? "").Trim();
            if (t.Length == 0) return true;
            if (Regex.IsMatch(t, "^\\d+$")) return true;

            var pool = new List<string>();
            foreach (var v in new[] { m.Series, m.LocalizedSeries, m.Writer, m.Publisher })
                if (!string.IsNullOrEmpty(v)) pool.AddRange(SplitWords(v));
            if (extra != null) pool.AddRange(extra);

            foreach (var p in pool)
            {
                var word = (p ?? "").Trim();
                if (word.Length < 2) continue;
                if (t.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                if (word.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        /// <summary>Bangumi infobox 的 value 有三种形态：字符串、{v:...} 列表、{k:..,v:..} 列表。</summary>
        static string InfoboxValue(object o)
        {
            if (o == null) return "";
            if (o is string) return ((string)o).Trim();

            var parts = new List<string>();
            foreach (var it in Objs(o))
            {
                var v = S(it, "v");
                if (!string.IsNullOrEmpty(v)) parts.Add(v.Trim());
            }
            if (parts.Count == 0 && o is object[])
            {
                foreach (var it in (object[])o)
                    if (it is string && ((string)it).Trim().Length > 0) parts.Add(((string)it).Trim());
            }
            return string.Join(" / ", parts.ToArray());
        }

        // ------------------------------------------------------------ MangaUpdates
        static List<Candidate> SearchMangaUpdates(string term, Action<string> log)
        {
            var body = "{\"search\":" + MiniJson.Serialize(term) + ",\"perpage\":15}";
            var txt = Net.PostJson("https://api.mangaupdates.com/v1/series/search", body, 15000);
            if (string.IsNullOrEmpty(txt)) { if (log != null) log("MangaUpdates 没有响应"); return null; }

            var root = MiniJson.Parse(txt) as Dictionary<string, object>;
            var list = new List<Candidate>();
            foreach (var wrap in Objs(Get(root, "results")))
            {
                var r = Get(wrap, "record");
                if (r == null) continue;
                list.Add(new Candidate
                {
                    Source = MangaUpdates,
                    Id = S(r, "series_id"),
                    Title = S(r, "title"),
                    Year = S(r, "year"),
                    Type = S(r, "type"),
                    CoverUrl = S(Get(r, "image"), "url") != ""
                        ? S(Get(Get(r, "image"), "url"), "original")
                        : "",
                    Summary = Clean(S(r, "description"))
                });
            }
            return list;
        }

        /// <summary>
        /// MangaUpdates 有两个 id：站上的短码（anfwmqg）和 API 的数字 id。
        /// 页面/系列链接用短码，API 只认数字 —— 以前把数字当 id 存进系列链接，
        /// 拼出来是 series/12345 这种打不开的地址，预览也因为拿短码去问 API 而失败。
        /// </summary>
        static string MangaUpdatesApiId(string id, out string shortId)
        {
            shortId = (id ?? "").Trim();
            var cut = shortId.IndexOfAny(new[] { '/', '?', '#' });
            if (cut >= 0) shortId = shortId.Substring(0, cut);
            if (Regex.IsMatch(shortId, @"^\d+$")) return shortId;

            var page = Net.GetText("https://www.mangaupdates.com/series/" + Uri.EscapeDataString(shortId), 15000);
            var im = string.IsNullOrEmpty(page) ? null : Regex.Match(page, "\"identifier\"\\s*:\\s*(\\d+)");
            return (im != null && im.Success) ? im.Groups[1].Value : "";
        }

        static Metadata FetchMangaUpdates(string id)
        {
            string shortId;
            var apiId = MangaUpdatesApiId(id, out shortId);
            if (apiId.Length == 0) return null;

            var txt = Net.GetText("https://api.mangaupdates.com/v1/series/" + apiId, 15000);
            if (string.IsNullOrEmpty(txt)) return null;
            var d = MiniJson.Parse(txt) as Dictionary<string, object>;
            if (d == null) return null;

            var m = new Metadata { SourceName = LabelOf(MangaUpdates), SourceId = shortId, MangaUpdatesId = shortId };

            /* 规范地址是 series/<短码>/<slug>。API 回的 url 就是它 —— 拆开分别存，
               id 字段只放短码（填在界面上也认得），slug 只用来拼链接。 */
            var muUrl = S(d, "url");
            var um = Regex.Match(muUrl ?? "", @"/series/([^/?#\s]+)(?:/([^/?#\s]+))?");
            if (um.Success)
            {
                m.MangaUpdatesId = um.Groups[1].Value;
                if (um.Groups[2].Success) m.MangaUpdatesSlug = um.Groups[2].Value;
            }
            m.Series = S(d, "title");
            m.SeriesSort = m.Series;
            m.Summary = Clean(S(d, "description"));
            m.Year = S(d, "year");
            m.Web = S(d, "url");
            m.SourceUrl = m.Web;

            var img = Get(d, "image");
            m.CoverUrl = S(Get(img, "url"), "original");

            var authors = new List<string>();
            foreach (var a in Objs(Get(d, "authors")))
            {
                var n = S(a, "name");
                if (!string.IsNullOrEmpty(n) && !authors.Contains(n)) authors.Add(n);
            }
            m.Writer = string.Join(", ", authors.ToArray());

            var pubs = new List<string>();
            foreach (var p in Objs(Get(d, "publishers")))
            {
                var n = S(p, "publisher_name");
                if (!string.IsNullOrEmpty(n) && !pubs.Contains(n)) pubs.Add(n);
            }
            m.Publisher = string.Join(" / ", pubs.Take(2).ToArray());

            var genres = new List<string>();
            foreach (var g in Objs(Get(d, "genres")))
            {
                var n = S(g, "genre");
                if (!string.IsNullOrEmpty(n)) genres.Add(n);
            }
            m.Genre = string.Join(", ", genres.ToArray());

            // type 决定阅读方向：Manga 是日式右开，Manhwa/Manhua 是左开
            var stype = S(d, "type");
            if (stype == "Manga") m.Manga = "YesAndRightToLeft";
            else if (stype == "Manhwa" || stype == "Manhua") m.Manga = "No";

            // 分级：MU 把成人向作品标 Adult / Mature / Smut
            foreach (var g in genres)
            {
                if (IndexOfIgnore(g, "adult") >= 0) { m.AgeRating = "Adults Only"; break; }
                if (IndexOfIgnore(g, "mature") >= 0 || IndexOfIgnore(g, "smut") >= 0) m.AgeRating = "Mature";
            }

            var alts = new List<string>();
            // MU 的主标题一般是罗马字或英文，交给判定分派（罗马字别写成英文名）
            SetLatinName(m, m.Series);
            foreach (var a in Objs(Get(d, "associated")))
            {
                var n = S(a, "title");
                if (!string.IsNullOrEmpty(n) && !alts.Contains(n)) alts.Add(n);
            }
            // 关联作品名里挑：带假名的当日文原名、纯汉字的当中文名。
            // MU 主标题是罗马字/英文，中文名和原名都只可能出现在这里。
            string zh = "", ja = "";
            foreach (var a in alts)
            {
                if (a == m.Series) continue;
                if (HasKana(a)) { if (ja.Length == 0) ja = a; }
                else if (HasCjk(a)) { if (zh.Length == 0) zh = a; }
                else if (IsLatinTitle(a) && string.IsNullOrEmpty(m.SeriesEnglish) && SharesToken(m.Series, a))
                {
                    // 拉丁文不等于英文名：实测 MU 的 associated 里塞着越南语（Đảo Hải Tặc）、
                    // 印尼语和各种转写，以前「第一个拉丁文就当英文名」会把越南语译名写进
                    // SeriesEnglish。现在只认和主标题能对上词的；对不上就空着交给别的库。
                    SetLatinName(m, a);
                }
            }
            SetNames(m, zh, ja, m.SeriesEnglish, m.Series);

            Finalize(m);
            return m;
        }

        // ------------------------------------------------------------ MangaDex
        static List<Candidate> SearchMangaDex(string term, Action<string> log)
        {
            var url = "https://api.mangadex.org/manga?limit=24"
                    + "&title=" + Uri.EscapeDataString(term)
                    + "&includes[]=cover_art&includes[]=author"
                    + "&contentRating[]=safe&contentRating[]=suggestive"
                    + "&contentRating[]=erotica&contentRating[]=pornographic"
                    + "&order[relevance]=desc";
            var txt = Net.GetText(url, 15000);
            if (string.IsNullOrEmpty(txt)) { if (log != null) log("MangaDex 没有响应"); return null; }

            var root = MiniJson.Parse(txt) as Dictionary<string, object>;
            var list = new List<Candidate>();
            foreach (var it in Objs(Get(root, "data")))
            {
                var attr = Get(it, "attributes");
                var titles = Get(attr, "title");
                var zhTitle = FirstStr(titles, "zh", "zh-hk");
                list.Add(new Candidate
                {
                    Source = MangaDex,
                    Id = S(it, "id"),
                    Title = zhTitle.Length > 0 ? zhTitle : BestTitle(titles),
                    TitleAlt = AltTitle(attr),
                    Aliases = AllTitles(attr),
                    Year = S(attr, "year"),
                    Type = S(attr, "originalLanguage"),
                    CoverUrl = CoverOf(it),
                    Summary = Clean(FirstStr(Get(attr, "description"), "zh", "zh-hk", "en", "ja"))
                });
            }
            return list;
        }

        static Metadata FetchMangaDex(string id)
        {
            var url = "https://api.mangadex.org/manga/" + id
                    + "?includes[]=cover_art&includes[]=author&includes[]=artist";
            var txt = Net.GetText(url, 15000);
            if (string.IsNullOrEmpty(txt)) return null;
            var root = MiniJson.Parse(txt) as Dictionary<string, object>;
            var it = Get(root, "data");
            if (it == null) return null;

            var attr = Get(it, "attributes");
            var m = new Metadata { SourceName = LabelOf(MangaDex), SourceId = id, MangaDexId = id };
            var titles = Get(attr, "title");
            SetNames(m, FirstStr(titles, "zh", "zh-hk"), FirstStr(titles, "ja", "ko"),
                     FirstStr(titles, "en"), BestTitle(titles));

            var desc = Get(attr, "description");
            m.Summary = Clean(FirstStr(desc, "zh", "zh-hk", "en", "ja"));
            m.Year = S(attr, "year");
            FillCovers(m, it);
            m.Web = "https://mangadex.org/title/" + id;
            m.SourceUrl = m.Web;

            // originalLanguage 只用来推阅读方向（日式右开 / 韩式左开），不写进 LanguageISO：
            // 那是原作语言，不是用户收藏的这一版的语言。
            var lang = S(attr, "originalLanguage");
            if (lang == "ja") m.Manga = "YesAndRightToLeft";
            else if (lang == "ko" || lang == "zh" || lang == "zh-hk") m.Manga = "No";

            // 分级：contentRating 是 MangaDex 明确给的，比猜标签可靠
            var cr = S(attr, "contentRating");
            if (cr == "safe") m.AgeRating = "Everyone";
            else if (cr == "suggestive") m.AgeRating = "Teen";
            else if (cr == "erotica") m.AgeRating = "Mature";
            else if (cr == "pornographic") m.AgeRating = "Adults Only";

            // 标签：MangaDex 自带分组（genre / theme / format / content），
            // 优先取中文名（网站中文界面显示的就是它），没有再退英文/日文，一个都不截断。
            var genres = new List<string>();
            var extras = new List<string>();
            foreach (var t in Objs(Get(attr, "tags")))
            {
                var ta = Get(t, "attributes");
                var name = FirstStr(Get(ta, "name"), "zh", "zh-hk", "en", "ja-ro", "ja");
                if (string.IsNullOrEmpty(name)) continue;
                if (string.Equals(S(ta, "group"), "genre", StringComparison.OrdinalIgnoreCase)) genres.Add(name);
                else extras.Add(name);
            }
            // 网站条目页还显示读者向与连载状态，ComicInfo 没有对应字段，放进标签留痕。
            var demo = DemographicLabel(S(attr, "publicationDemographic"));
            if (demo.Length > 0 && !extras.Contains(demo)) extras.Add(demo);
            var status = StatusLabel(S(attr, "status"));
            if (status.Length > 0 && !extras.Contains(status)) extras.Add(status);
            if (genres.Count == 0 && extras.Count > 0) { genres.AddRange(extras); extras.Clear(); }
            if (genres.Count > 0) m.Genre = string.Join(", ", genres.ToArray());
            if (extras.Count > 0) m.Tags = string.Join(", ", extras.ToArray());
            if (string.IsNullOrEmpty(m.Count))
            {
                var lastVolume = FirstInt(S(attr, "lastVolume"));
                if (lastVolume.Length > 0) m.Count = lastVolume;
            }

            var writers = new List<string>();
            var artists = new List<string>();
            foreach (var rel in Objs(Get(it, "relationships")))
            {
                var type = S(rel, "type");
                var name = S(Get(rel, "attributes"), "name");
                if (string.IsNullOrEmpty(name)) continue;
                if (type == "author" && !writers.Contains(name)) writers.Add(name);
                else if (type == "artist" && !artists.Contains(name)) artists.Add(name);
            }
            m.Writer = string.Join(", ", writers.ToArray());
            m.Penciller = string.Join(", ", artists.ToArray());
            Finalize(m);
            return m;
        }

        // ------------------------------------------------------------ MangaBaka
        // 2026 年起旧域名 api.mangabaka.dev 已停用（直接回 500 并提示换 .org），
        // 默认地址必须用 api.mangabaka.org；地址可在设置里改。
        static List<Candidate> SearchMangaBaka(string term, Action<string> log)
        {
            var url = MangaBakaBase + "/v1/series/search?limit=12&q=" + Uri.EscapeDataString(term);
            var txt = Net.GetText(url, 15000);
            if (string.IsNullOrEmpty(txt)) { if (log != null) log("MangaBaka 没有响应：" + Net.LastError); return null; }

            var root = MiniJson.Parse(txt) as Dictionary<string, object>;
            var list = new List<Candidate>();
            foreach (var it in Objs(Get(root, "data")))
            {
                var workType = S(it, "type");
                if (IsNovelWork(workType)) continue;
                var names = MangaBakaNames(it);
                list.Add(new Candidate
                {
                    Source = MangaBaka,
                    Id = S(it, "id"),
                    Title = names.Count > 0 ? names[0] : S(it, "title"),
                    TitleAlt = names.Count > 1 ? names[1] : "",
                    Aliases = string.Join("|", names.ToArray()),
                    Year = S(it, "year"),
                    Type = workType,
                    CoverUrl = MangaBakaCover(it),
                    Summary = Clean(S(it, "description"))
                });
            }
            return list;
        }

        static Metadata FetchMangaBaka(string id)
        {
            var txt = Net.GetText(MangaBakaBase + "/v1/series/" + Uri.EscapeDataString(id), 15000);
            if (string.IsNullOrEmpty(txt)) return null;
            var root = MiniJson.Parse(txt) as Dictionary<string, object>;
            var it = Get(root, "data") as Dictionary<string, object> ?? root;
            if (it == null) return null;
            var workType = S(it, "type");
            if (IsNovelWork(workType))
                throw new InvalidOperationException("MangaBaka #" + id + " 是小说（" + workType + "），不是漫画");

            var m = new Metadata { SourceName = LabelOf(MangaBaka), SourceId = id, MangaBakaId = id };
            var zh = MangaBakaSecondary(it, "zh", "zh-hans", "zh-hant", "zh-cn", "zh-tw");
            SetNames(m, zh, S(it, "native_title"), S(it, "title"), S(it, "romanized_title"));
            // 这个库本来就单列了 romanized_title：英文名为空时把它落到罗马名字段
            if (string.IsNullOrEmpty(m.SeriesRomaji)) SetLatinName(m, S(it, "romanized_title"));

            m.Summary = Clean(S(it, "description"));
            m.Year = S(it, "year");
            m.Status = MangaBakaStatus(S(it, "status"));
            m.Count = S(it, "total_volumes");
            if (m.Count.Length == 0) m.Count = S(it, "final_volume");
            m.CoverUrl = MangaBakaCover(it);
            m.CoverUrlOriginal = m.CoverUrl;
            m.Web = "https://mangabaka.org/manga/" + id;
            m.SourceUrl = m.Web;

            var rating = S(it, "content_rating");
            if (rating == "safe") m.AgeRating = "Everyone";
            else if (rating == "suggestive") m.AgeRating = "Teen";
            else if (rating == "explicit") m.AgeRating = "Adults Only";

            var genres = new List<string>();
            foreach (var g in Objs(Get(it, "genres_v2")))
            {
                var name = S(g, "name");
                if (name.Length > 0 && !genres.Contains(name)) genres.Add(name);
            }
            if (genres.Count == 0)
                foreach (var o in Get(it, "genres") as object[] ?? new object[0])
                {
                    var name = (o as string ?? "").Trim();
                    if (name.Length > 0 && !genres.Contains(name)) genres.Add(name);
                }
            if (genres.Count > 0) m.Genre = string.Join(", ", genres.ToArray());

            var tags = new List<string>();
            foreach (var t in Objs(Get(it, "tags_v2")))
            {
                var name = S(t, "name");
                if (name.Length > 0 && !tags.Contains(name)) tags.Add(name);
                if (tags.Count >= 30) break;
            }
            if (tags.Count > 0) m.Tags = string.Join(", ", tags.ToArray());

            var authors = new List<string>();
            foreach (var o in Get(it, "authors") as object[] ?? new object[0])
            {
                var name = (o as string ?? "").Trim();
                if (name.Length > 0 && !authors.Contains(name)) authors.Add(name);
            }
            m.Writer = string.Join(", ", authors.ToArray());

            var artists = new List<string>();
            foreach (var o in Get(it, "artists") as object[] ?? new object[0])
            {
                var name = (o as string ?? "").Trim();
                if (name.Length > 0 && !artists.Contains(name)) artists.Add(name);
            }
            m.Penciller = string.Join(", ", artists.ToArray());

            // MangaBaka 的 publishers 是「各语言版本的出版社」列表，不是「出版社 + 书系」。
            // 只取第一个当出版社；不要把第二个塞进 Imprint —— 那会把英文社名写进中文书系。
            foreach (var p in Objs(Get(it, "publishers")))
            {
                var name = S(p, "name");
                if (name.Length == 0) continue;
                m.Publisher = name;
                break;
            }

            // 顺手带回 AniList / MAL 的 id：Kavita 的外部元数据面板认这两个
            var src = Get(it, "source");
            var anilist = S(Get(src, "anilist"), "id");
            if (anilist.Length > 0) m.AniListId = anilist;
            var mal = S(Get(src, "myanimelist"), "id");
            if (mal.Length == 0) mal = S(Get(src, "mal"), "id");
            if (mal.Length > 0) m.MalId = mal;

            Finalize(m);
            return m;
        }

        static List<string> MangaBakaNames(Dictionary<string, object> it)
        {
            var names = new List<string>();
            void Add(string s)
            {
                var v = (s ?? "").Trim();
                if (v.Length > 0 && !names.Contains(v)) names.Add(v);
            }
            // 有中文名就排最前（这是用户最想看到的显示名）
            Add(MangaBakaSecondary(it, "zh", "zh-hans", "zh-hant"));
            Add(S(it, "title"));
            Add(S(it, "native_title"));
            Add(S(it, "romanized_title"));
            return names;
        }

        /// <summary>secondary_titles 是 { 语言: [ { title } ] }，语言键不固定，只能模糊匹配。</summary>
        static string MangaBakaSecondary(Dictionary<string, object> it, params string[] langs)
        {
            var sec = Get(it, "secondary_titles") as Dictionary<string, object>;
            if (sec == null) return "";
            foreach (var want in langs)
            {
                foreach (var kv in sec)
                {
                    var key = (kv.Key ?? "").ToLowerInvariant();
                    if (!key.StartsWith(want)) continue;
                    foreach (var e in Objs(kv.Value))
                    {
                        var t = S(e, "title");
                        if (t.Length > 0) return t;
                    }
                }
            }
            return "";
        }

        static string MangaBakaCover(Dictionary<string, object> it)
        {
            var cover = Get(it, "cover");
            var raw = Get(cover, "raw");
            var u = S(raw, "url");
            if (u.Length > 0) return u;
            return S(cover, "url");
        }

        static string MangaBakaStatus(string s)
        {
            switch ((s ?? "").ToLowerInvariant())
            {
                case "ongoing": return "连载中";
                case "completed": return "已完结";
                case "hiatus": return "休载中";
                case "cancelled": return "已取消";
                case "upcoming": return "未出版";
            }
            return "";
        }

        // ------------------------------------------------------------ AniList
        const string AniListSearchQuery =
            "query($s:String,$p:Int){Page(page:$p,perPage:12){media(search:$s,type:MANGA,sort:SEARCH_MATCH){" +
            "id format title{romaji english native} description(asHtml:false) startDate{year} status genres " +
            "coverImage{large} staff(perPage:3){edges{role node{name{full}}}}}}}";

        static List<Candidate> SearchAniList(string term, Action<string> log)
        {
            var body = "{\"query\":" + MiniJson.Serialize(AniListSearchQuery)
                     + ",\"variables\":{\"s\":" + MiniJson.Serialize(term) + ",\"p\":1}}";
            var txt = Net.PostJson(AniListBase, body, 15000);
            if (string.IsNullOrEmpty(txt)) { if (log != null) log("AniList 没有响应：" + Net.LastError); return null; }

            var root = MiniJson.Parse(txt) as Dictionary<string, object>;
            var list = new List<Candidate>();
            foreach (var it in Objs(Get(Get(Get(root, "data"), "Page"), "media")))
            {
                if (IsNovelWork(S(it, "format"))) continue;
                var title = Get(it, "title");
                list.Add(new Candidate
                {
                    Source = AniList,
                    Id = S(it, "id"),
                    Title = FirstStr(title, "english", "romaji", "native"),
                    TitleAlt = FirstStr(title, "native", "romaji"),
                    Aliases = AliasesOf(title),
                    Year = S(Get(it, "startDate"), "year"),
                    Type = S(it, "status"),
                    CoverUrl = S(Get(it, "coverImage"), "large"),
                    Summary = Clean(S(it, "description"))
                });
            }
            return list;
        }

        static Metadata FetchAniList(string id)
        {
            const string q =
                "query($id:Int){Media(id:$id,type:MANGA){id format title{romaji english native} description(asHtml:false) " +
                "startDate{year} status genres coverImage{extraLarge large medium} staff(perPage:4){edges{role node{name{full}}}} " +
                "volumes chapters}}";
            var body = "{\"query\":" + MiniJson.Serialize(q)
                     + ",\"variables\":{\"id\":" + (Regex.IsMatch(id ?? "", @"^\d+$") ? id : "0") + "}}";
            var txt = Net.PostJson(AniListBase, body, 15000);
            if (string.IsNullOrEmpty(txt)) return null;

            var root = MiniJson.Parse(txt) as Dictionary<string, object>;
            var it = Get(root, "data") as Dictionary<string, object>;
            it = Get(it, "Media") as Dictionary<string, object>;
            if (it == null) return null;
            var fmt = S(it, "format");
            if (IsNovelWork(fmt))
                throw new InvalidOperationException("AniList #" + id + " 是小说（" + fmt + "），不是漫画");

            var m = new Metadata { SourceName = LabelOf(AniList), SourceId = id, AniListId = id };
            var title = Get(it, "title");
            SetNames(m, "", S(title, "native"), S(title, "english"), S(title, "romaji"));
            if (string.IsNullOrEmpty(m.SeriesRomaji)) SetLatinName(m, S(title, "romaji"));

            m.Summary = Clean(S(it, "description"));
            /* AniList 的 startDate 是 {year,month,day} 三段，以前只取 year。 */
            {
                var sd = Get(it, "startDate");
                var ay = S(sd, "year");
                if (ay.Length > 0)
                {
                    m.Year = ay;
                    string amo = FirstInt(S(sd, "month")), ady = FirstInt(S(sd, "day"));
                    if (amo.Length > 0 && int.Parse(amo) >= 1 && int.Parse(amo) <= 12) m.Month = amo.PadLeft(2, '0');
                    if (ady.Length > 0 && int.Parse(ady) >= 1 && int.Parse(ady) <= 31) m.Day = ady.PadLeft(2, '0');
                }
            }
            m.Status = AniListStatus(S(it, "status"));
            m.Count = S(it, "volumes");
            var cover = Get(it, "coverImage");
            m.CoverUrl = S(cover, "extraLarge");
            if (m.CoverUrl.Length == 0) m.CoverUrl = S(cover, "large");
            if (m.CoverUrl.Length == 0) m.CoverUrl = S(cover, "medium");
            m.CoverUrlOriginal = m.CoverUrl;
            m.Web = "https://anilist.co/manga/" + id;
            m.SourceUrl = m.Web;

            var genres = new List<string>();
            foreach (var o in Get(it, "genres") as object[] ?? new object[0])
            {
                var g = (o as string ?? "").Trim();
                if (g.Length > 0 && !genres.Contains(g)) genres.Add(g);
            }
            if (genres.Count > 0) m.Genre = string.Join(", ", genres.ToArray());

            var staff = new List<string>();
            foreach (var e in Objs(Get(Get(it, "staff"), "edges")))
            {
                var name = S(Get(Get(e, "node"), "name"), "full");
                if (name.Length > 0 && !staff.Contains(name)) staff.Add(name);
            }
            m.Writer = string.Join(", ", staff.ToArray());

            Finalize(m);
            return m;
        }

        static string AniListStatus(string s)
        {
            switch ((s ?? "").ToUpperInvariant())
            {
                case "RELEASING": return "连载中";
                case "FINISHED": return "已完结";
                case "HIATUS": return "休载中";
                case "CANCELLED": return "已取消";
                case "NOT_YET_RELEASED": return "未出版";
            }
            return "";
        }

        static string AliasesOf(object titleDict)
        {
            var d = titleDict as Dictionary<string, object>;
            if (d == null) return "";
            var parts = new List<string>();
            foreach (var k in new[] { "romaji", "english", "native" })
            {
                var v = S(d, k);
                if (v.Length > 0 && !parts.Contains(v)) parts.Add(v);
            }
            return string.Join("|", parts.ToArray());
        }

        // ------------------------------------------------------------ MAL（官方 API，需要 Client ID）
        static List<Candidate> SearchMal(string term, Action<string> log)
        {
            if (string.IsNullOrEmpty(MalClientId))
            {
                if (log != null) log("MAL 需要在设置里填 Client ID（myanimelist.net/apiconfig 创建应用后可见）");
                return null;
            }
            var url = MalBase + "/manga?limit=12&nsfw=true&q=" + Uri.EscapeDataString(term)
                    + "&fields=id,title,main_picture,alternative_titles,start_date,synopsis,status,num_volumes,media_type";
            var txt = Net.GetJson(url, 15000, MalHeaders());
            if (string.IsNullOrEmpty(txt)) { if (log != null) log("MAL 没有响应：" + Net.LastError); return null; }

            var root = MiniJson.Parse(txt) as Dictionary<string, object>;
            var list = new List<Candidate>();
            foreach (var it in Objs(Get(root, "data")))
            {
                var node = Get(it, "node") as Dictionary<string, object> ?? it;
                if (IsNovelWork(S(node, "media_type"))) continue;
                var alt = Get(node, "alternative_titles");
                list.Add(new Candidate
                {
                    Source = Mal,
                    Id = S(node, "id"),
                    Title = S(node, "title"),
                    TitleAlt = FirstStr(alt, "ja", "en"),
                    Aliases = AliasesOf(alt),
                    Year = YearOf(S(node, "start_date")),
                    Type = S(node, "status"),
                    CoverUrl = S(Get(node, "main_picture"), "large"),
                    Summary = Clean(S(node, "synopsis"))
                });
            }
            return list;
        }

        static Metadata FetchMal(string id)
        {
            if (string.IsNullOrEmpty(MalClientId)) return null;
            var url = MalBase + "/manga/" + Uri.EscapeDataString(id)
                    + "?fields=id,title,main_picture,alternative_titles,start_date,synopsis,status,"
                    + "num_volumes,genres,authors{first_name,last_name},media_type";
            var txt = Net.GetJson(url, 15000, MalHeaders());
            if (string.IsNullOrEmpty(txt)) return null;
            var it = MiniJson.Parse(txt) as Dictionary<string, object>;
            if (it == null) return null;
            var mediaType = S(it, "media_type");
            if (IsNovelWork(mediaType))
                throw new InvalidOperationException("MAL #" + id + " 是小说（" + mediaType + "），不是漫画");

            var m = new Metadata { SourceName = LabelOf(Mal), SourceId = id, MalId = id };
            var alt = Get(it, "alternative_titles");
            SetNames(m, "", FirstStr(alt, "ja"), FirstStr(alt, "en"), S(it, "title"));

            m.Summary = Clean(S(it, "synopsis"));
            /* MAL 的 start_date 是 "2000-10-14"，以前只取年份。 */
            SetDate(m, S(it, "start_date"));
            m.Status = MalStatus(S(it, "status"));
            m.Count = S(it, "num_volumes");
            m.CoverUrl = S(Get(it, "main_picture"), "large");
            m.CoverUrlOriginal = m.CoverUrl;
            m.Web = "https://myanimelist.net/manga/" + id;
            m.SourceUrl = m.Web;

            var genres = new List<string>();
            foreach (var g in Objs(Get(it, "genres")))
            {
                var name = S(g, "name");
                if (name.Length > 0 && !genres.Contains(name)) genres.Add(name);
            }
            if (genres.Count > 0) m.Genre = string.Join(", ", genres.ToArray());

            var people = new List<string>();
            foreach (var a in Objs(Get(it, "authors")))
            {
                var node = Get(a, "node") as Dictionary<string, object> ?? a;
                var name = (S(node, "first_name") + " " + S(node, "last_name")).Trim();
                if (name.Length > 0 && !people.Contains(name)) people.Add(name);
            }
            m.Writer = string.Join(", ", people.ToArray());

            Finalize(m);
            return m;
        }

        static Dictionary<string, string> MalHeaders()
        {
            return new Dictionary<string, string> { { "X-MAL-CLIENT-ID", MalClientId } };
        }

        static string MalStatus(string s)
        {
            switch ((s ?? "").ToLowerInvariant())
            {
                case "currently_publishing": return "连载中";
                case "finished": return "已完结";
                case "on_hiatus": return "休载中";
                case "discontinued": return "已腰斩";
                case "not_yet_published": return "未出版";
            }
            return "";
        }

        // ------------------------------------------------------------ Kxx.Moe（兜底源，需 Cookie）
        // 站点未登录时搜索 / 列表 / 详情全部 302 到 login.php，所以必须带 Cookie。
        // 解析走「标签文字 + 后面的值」的通用规则，而不是绑死某个 class 名 ——
        // 这类站点换模板是常事，绑 class 一定隔三差五失效。
        static List<Candidate> SearchKxx(string term, Action<string> log)
        {
            if (string.IsNullOrEmpty(KxxCookie))
            {
                if (log != null) log("KMOE 需要在设置里粘贴浏览器 Cookie 才能搜索（站内搜索必须登录）");
                return null;
            }
            /* 复制来的书名里常夹着不换行空格（&nbsp; / U+00A0）：屏幕上和空格一样，
               站内搜索却当成另一个字符，一条都搜不到。统一成普通空格。 */
            term = (term ?? "").Replace('\u00A0', ' ').Replace('\u3000', ' ').Trim();
            /* 站内搜索认 `+` 不认 `%20`：实测同一个书名，`%20` 返回的是一个「没有结果」的
               空壳页（disp_divinfo 里连一条都没有），换成 `+` 才出结果。
               以前用 EscapeDataString 把空格编成 %20，只要站名里有空格就搜不到 ——
               而 KMOE 的书名恰恰全是空格分隔的。 */
            var url = KxxBase + "/list.php?s=" + Uri.EscapeDataString(term).Replace("%20", "+");
            var html = Net.GetHtml(url, 20000, KxxCookie, KxxBase + "/");
            if (string.IsNullOrEmpty(html))
            {
                if (log != null) log("KMOE 搜索失败：" + Net.LastError);
                return null;
            }

            var list = new List<Candidate>();
            var seen = new HashSet<string>();

            /* 列表页没有一条结果是用 <a href> 拼的 —— 每条都是动态写进表格的 JS 调用：
                 disp_divinfo("div_info_"+"1", "https://kzo.moe/c/10165.htm", "封面图", "#C8C8CD",
                              "none","none","","none", "9.6", "新世紀<b>福音</b>戰士", "貞本義行", "", "" );

               之前按 href="/comic/N.htm" 抓，唯一命中的是 HTML 注释里那句
               「<a href="/comic/50001.htm">Volmoe期刊</a>」—— 于是搜索结果永远只有一条假条目，
               详情页 404，整条兜底链路静默失效（测试连接显示「解析：取不到」就是这个）。
               按实参位置取：第 2 个是条目链接，倒数第 4 个是书名、倒数第 3 个是作者。 */
            foreach (Match m in Regex.Matches(html, "disp_divinfo\\s*\\(([^;]*?)\\)\\s*;",
                                              RegexOptions.Singleline))
            {
                var args = SplitJsArgs(m.Groups[1].Value);
                if (args.Count < 11) continue;                 // 函数定义本身，不是调用
                var link = args[1].Trim().Trim('\'', '"');
                /* 条目 id 不一定是纯数字：实测 /c/6179bf.htm（十六进制）就有；
                   只认 \d+ 会把这条结果整条丢掉，于是「搜到了却匹配到别的书」。
                   同一批数据里数字 id 也照样用，两种都收。 */
                var mm = Regex.Match(link, "/c/([0-9A-Za-z]+)\\.htm", RegexOptions.IgnoreCase);
                if (!mm.Success) continue;
                var id = mm.Groups[1].Value;
                if (!seen.Add(id)) continue;

                var title = CleanName(args[args.Count - 4]);
                if (title.Length == 0) continue;
                var author = CleanName(args[args.Count - 3]);

                list.Add(new Candidate
                {
                    Source = Kxx,
                    Id = id,
                    Title = title,
                    Aliases = title,
                    Type = "",
                    CoverUrl = args[2].Trim().Trim('\'', '"'),
                    Summary = author
                });
                if (list.Count >= 20) break;
            }
            /* 一条都没有时不再逐个搜索词喊一句「没有匹配的条目」：
               Search 会拿好几个变体挨个来问，前面几次空手很正常，
               日志里刷出来的只会是「明明最后搜到了，却先说没找到」。真正的结论由
               FetchMerged 统一写一行「没有匹配到：…」。 */
            if (list.Count == 0)
            {
                /* 站内搜索是「按词命中」，空格是分隔符。站名一旦**缺空格**就会死死搜不到：
                   实测 `…劇場版 破 Evangelion 2.0 分鏡集`（带空格）→ 1 条精准命中；
                   同一个书名去掉空格 → 0 条。而转换来的 KMOEName 常常是 OPF 那版
                   （OPF 里空格已丢），早期写下的也可能是目录名合法化后的样子。
                   所以空手时退一步：按「最长的一段」重搜 —— 截到最后一个拉丁词之前，
                   或者按空格切段取最长那块。命中后再靠标题分筛，不会乱认。 */
                var alt = ShortenForSearch(term);
                if (alt.Length > 0 && alt != term)
                {
                    var html2 = Net.GetHtml(KxxBase + "/list.php?s="
                                            + Uri.EscapeDataString(alt).Replace("%20", "+"),
                                            20000, KxxCookie, KxxBase + "/");
                    if (!string.IsNullOrEmpty(html2))
                    {
                        foreach (Match m in Regex.Matches(html2, "disp_divinfo\\s*\\(([^;]*?)\\)\\s*;",
                                                          RegexOptions.Singleline))
                        {
                            var args = SplitJsArgs(m.Groups[1].Value);
                            if (args.Count < 11) continue;
                            var link = args[1].Trim().Trim('\'', '"');
                            var mm = Regex.Match(link, "/c/([0-9A-Za-z]+)\\.htm", RegexOptions.IgnoreCase);
                            if (!mm.Success) continue;
                            var id2 = mm.Groups[1].Value;
                            if (!seen.Add(id2)) continue;
                            var title2 = CleanName(args[args.Count - 4]);
                            if (title2.Length == 0) continue;
                            list.Add(new Candidate
                            {
                                Source = Kxx, Id = id2, Title = title2, Aliases = title2, Type = "",
                                CoverUrl = args[2].Trim().Trim('\'', '"'),
                                Summary = CleanName(args[args.Count - 3])
                            });
                            if (list.Count >= 20) break;
                        }
                        if (list.Count > 0 && log != null)
                            log("KMOE：按「" + term + "」没命中，退一步用「" + alt + "」搜到 "
                                + list.Count + " 条");
                    }
                }
            }
            return list;
        }

        /// <summary>
        /// 给 KMOE 的退一步搜索算一个更短的关键词。
        /// 站内按词命中、空格是分隔符，所以**缺空格的长书名**必死：
        /// 唯一能搜到的是「截到最后一个拉丁词之前」的那一段（实测
        /// `EVA新世紀福音戰士劇場版破` → 1 条命中，而 `…破Evangelion` → 0 条）。
        /// 有空格时取最长的一段；一段都不够长就返回空（宁可不搜，也不乱认）。
        /// </summary>
        static string ShortenForSearch(string term)
        {
            var t = (term ?? "").Trim();
            if (t.Length == 0) return "";
            /* 1) 拉丁词之前的部分：`…分鏡集 Evangelion 2.0 …` 这类全名，
                  截到第一个「紧贴汉字」的拉丁字母之前 */
            var m = Regex.Match(t, @"^(?<head>.*?[\u3000-\u9fff\uff00-\uffef])[A-Za-z]");
            if (m.Success)
            {
                var head = m.Groups["head"].Value.Trim();
                if (head.Length >= 4) return head;
            }
            /* 2) 有空格：取最长的一段（站内是分词匹配，长词比整串更宽松也更准） */
            var parts = t.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 1)
            {
                var best = parts.OrderByDescending(x => x.Length).FirstOrDefault() ?? "";
                if (best.Length >= 4) return best;
            }
            return "";
        }

        /// <summary>
        /// 解析出来的书名 / 人名的收尾：解实体 → 去引号 → 转简。
        ///
        /// 顺序不能反。站点把书名写成 `&quot;EVANGELION四格新世纪&quot;` 时，
        /// 先 Trim('"') 什么都剥不掉（那时还是实体），解完实体才冒出引号 ——
        /// 结果书名一直带着引号和空格参与比对，「完全同名」永远不成立，
        /// Kxx 靠「书名一致」才放行的版本年例外也跟着失效，地区就补不进来了。
        /// </summary>
        static string CleanName(string raw)
        {
            /* 站内搜索命中片段带 <b></b> 高亮（`新世紀<b>福音</b>戰士`）。
               通用去标签会把每个标签换成空格，于是书名里凭空多出空格，
               之后拿它去比对、去搜索全对不上；高亮标签要**原样删掉**再加空格规则。 */
            var pre = Regex.Replace(raw ?? "", "</?b>|</?em>|</?strong>", "",
                                    RegexOptions.IgnoreCase);
            var s = WebText(pre.Trim().Trim('\'', '"'));
            s = s.Replace('\u00A0', ' ');      /* 不换行空格 = 普通空格，别让它跟着书名走 */
            s = s.Trim().Trim('"', '\'', '「', '」', '《', '》', '\u201c', '\u201d', '\u3000', ' ');
            return Chinese.ToSimplified(s, true);
        }

        /// <summary>
        /// 把 JS 实参表按逗号切开，引号里的逗号不算分隔符。
        /// 第一项是 `"div_info_"+"1"` 这种拼接表达式，切开后照样是一整段，正好不占位错乱。
        /// </summary>
        static List<string> SplitJsArgs(string s)
        {
            var list = new List<string>();
            var sb = new StringBuilder();
            char quote = '\0';
            for (int i = 0; i < (s ?? "").Length; i++)
            {
                var c = s[i];
                if (quote != '\0')
                {
                    sb.Append(c);
                    if (c == quote && (i == 0 || s[i - 1] != '\\')) quote = '\0';
                    continue;
                }
                if (c == '"' || c == '\'') { quote = c; sb.Append(c); continue; }
                if (c == ',') { list.Add(sb.ToString().Trim()); sb.Length = 0; continue; }
                sb.Append(c);
            }
            if (sb.ToString().Trim().Length > 0) list.Add(sb.ToString().Trim());
            return list;
        }

        static Metadata FetchKxx(string id)
        {
            if (string.IsNullOrEmpty(KxxCookie)) return null;
            // 详情页是 /c/<id>.htm；/comic/<id>.htm 只在页面注释里出现过，请求它是 404
            var url = KxxBase + "/c/" + Uri.EscapeDataString(id) + ".htm";
            var html = Net.GetHtml(url, 20000, KxxCookie, KxxBase + "/");
            if (string.IsNullOrEmpty(html))
            {
                App.Dump("Kxx 详情页取不到：" + Net.LastError + " " + url);
                return null;
            }

            var m = new Metadata { SourceName = LabelOf(Kxx), SourceId = id, KxxId = id };
            m.Web = url;
            m.SourceUrl = url;

            // 书名：书封旁的 <font class="text_bglight_big">书名</font>
            // 没有 h1；<title> 是「书名 : 作者 [Kindle漫畫|epub漫畫] [kzo.moe]」，只能兜底
            var big = Regex.Match(html,
                "<font[^>]*class=\"text_bglight_big\"[^>]*>(.*?)</font>",
                RegexOptions.Singleline | RegexOptions.IgnoreCase);
            var name = big.Success ? WebText(big.Groups[1].Value) : "";
            if (name.Length == 0)
            {
                var img = Regex.Match(html, "<img[^>]*class=\"img_book\"[^>]*alt=\"([^\"]*)\"",
                                      RegexOptions.IgnoreCase);
                if (img.Success) name = WebText(img.Groups[1].Value);
            }
            if (name.Length == 0)
            {
                var t = Regex.Match(html, "<title>(.*?)</title>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
                if (t.Success)
                    name = Regex.Split(WebText(t.Groups[1].Value), @"\s+[:：]\s+|\s*[|｜]\s*")[0].Trim();
            }

            /* 站名里的空格是真空格，别把 &nbsp; 那个「看不见的空格」写进元数据 ——
               抄进搜索框后站内搜索认不出来，表现就是「明明照着站名填的却搜不到」。 */
            name = Regex.Replace(name.Replace('\u00A0', ' '), @"[ \t]{2,}", " ").Trim();
            /* 站点原名（繁体、原样冒号与空格）单独留一份：**它才是站内搜索的关键词**。
               以前这里直接拿转简体后的 name 当 KMOEName，于是「EVA:碇真嗣偵探日記」
               变成「EVA：碇真嗣侦探日记」，拿去搜零命中。 */
            var kmoeName = name;

            // 站点全繁体，元数据统一写简体（需求就是这么定的）
            name = Chinese.ToSimplified(name, true);

            m.Region = KxxRegion(KxxField(html, "地區", "地区"));
            m.Status = KxxStatus(KxxField(html, "狀態", "状态"));
            m.Genre = KxxTags(html);
            m.Summary = Chinese.ToSimplified(KxxSummary(html), true);

            // 作者、版本：以前完全没读，于是「只有 Kxx 有的字段」永远补不进来
            var author = KxxField(html, "作者");
            if (author.Length > 0) m.Writer = Chinese.ToSimplified(author, true);

            /* 年份：**KMOE 一律不给**，这个字段整个不读。
               站上的「最後出版」是台/港代理版日期（实测 2023 vs 日版 2017、
               KMOE 2023 vs Bangumi 2010），而且这格经常空着，空着时正则会把
               紧跟的「更新：2023-09」当成出版年抓进来（那是记录更新时间，更没关系）。
               用户的硬要求：年份只认 Bangumi 的 date，不管单册还是多卷合一。
               所以这里不是「有条件地用」，而是根本不用 —— 宁可 Year 空着，
               让刮削阶段去 Bangumi 取。 */

            /* 站点的「版本」是版次 / 版本说明，不是品牌书系 —— 实测值只有三种写法：
               「網絡」（网络版）、「臺灣角川」（这一版的版权方）、「未知」。
               以前直接写进 Imprint，于是「品牌/书系」栏出现「网络」「台湾角川」这种明显错的抓取。
               KMOE 压根没有书系字段，书系只认 Bangumi 的レーベル；这里顶多把「台湾角川」
               这类版权方当出版社兜底，出版社已经有值时不动。 */
            var edition = KxxField(html, "版本");
            if (edition.Length > 0 && !Metadata.IsPlaceholderValue(edition))
            {
                var ed = Chinese.ToSimplified(edition, true);
                if (string.IsNullOrEmpty(m.Publisher) && !IsEditionWord(ed)) m.Publisher = ed;
            }
            var lang = KxxField(html, "語言", "语言");
            if (lang.Length > 0) m.LanguageISO = KxxLang(lang);

            m.Series = name;
            /* KMOE 站名单独留一份：站上是繁体、带 `:` 这类字符，转换后的目录名里已经没有它了。
               搜索时优先拿它去搜（见 SearchNames）—— 用简体名搜，站内根本对不上。 */
            m.KmoeName = kmoeName;
            if (Chinese.IsJapanese(name)) m.SeriesOriginal = name;
            else m.SeriesChinese = name;
            m.SeriesSort = name;
            m.LocalizedSeries = "";

            // 一个字段都没解析出来，多半是站点换了模板：把片段落到日志，方便照着调规则
            if (m.Region.Length == 0 && m.Status.Length == 0
                && m.Genre.Length == 0 && m.Summary.Length == 0)
            {
                App.WriteLog("kxx", "详情页没解析出字段（" + html.Length + " 字节）："
                    + html.Substring(0, Math.Min(1500, html.Length)).Replace("\r", " ").Replace("\n", " "));
            }

            Finalize(m);
            return m;
        }

        /// <summary>更新状态统一成「连载中 / 已完结 / 休载中 / 已腰斩」，站点写的是繁体「連載」。</summary>
        static string KxxStatus(string raw)
        {
            var s = Chinese.ToSimplified((raw ?? "").Trim(), true);
            if (s.Length == 0) return "";
            if (s.IndexOf("完结", StringComparison.Ordinal) >= 0) return "已完结";
            if (s.IndexOf("连载", StringComparison.Ordinal) >= 0) return "连载中";
            if (s.IndexOf("休载", StringComparison.Ordinal) >= 0) return "休载中";
            if (s.IndexOf("腰斩", StringComparison.Ordinal) >= 0) return "已腰斩";
            return s;
        }

        /// <summary>
        /// 地区统一成国家／地区的中文名：站点用繁体，偶尔混英文，直接写进 ComicInfo 不好看。
        /// 港澳台一律按「中国香港／中国澳门／中国台湾」的规范写法。
        /// </summary>
        static string KxxRegion(string raw)
        {
            var s = Chinese.ToSimplified((raw ?? "").Trim(), true);
            if (s.Length == 0) return "";
            if (s.IndexOf("日本", StringComparison.Ordinal) >= 0) return "日本";
            if (s.IndexOf("韩国", StringComparison.Ordinal) >= 0) return "韩国";
            if (s.IndexOf("朝鲜", StringComparison.Ordinal) >= 0) return "朝鲜";
            if (s.IndexOf("台湾", StringComparison.Ordinal) >= 0) return "中国台湾";
            if (s.IndexOf("香港", StringComparison.Ordinal) >= 0) return "中国香港";
            if (s.IndexOf("澳门", StringComparison.Ordinal) >= 0) return "中国澳门";
            if (s.IndexOf("美国", StringComparison.Ordinal) >= 0) return "美国";
            if (s.IndexOf("英国", StringComparison.Ordinal) >= 0) return "英国";
            if (s.IndexOf("法国", StringComparison.Ordinal) >= 0) return "法国";
            if (s.IndexOf("中国", StringComparison.Ordinal) >= 0) return "中国";
            return s;
        }

        /// <summary>
        /// 分类。详情页里它不是「标签：值」，而是一串
        /// `<font …>科幻<font class="filesize"> (16)</font></font>`（名字后面跟着投票数）。
        /// KxxField("分類") 会连投票数和后面的下拉菜单一起抓进来，所以只取第一个「分類：」
        /// 到下一个 &lt;br&gt; 之间的「名字 + filesize」这一对。
        /// </summary>
        static string KxxTags(string html)
        {
            if (string.IsNullOrEmpty(html)) return "";

            /* 页面里「分類：」出现两次以上：更新日期那行后面跟着一句注释
               `<!-- 預設分類：{BOOK_CATEGORY} -->`，它也在 `分類：` 里 —— 从它往后找
               只能找到占位符，分类就永远是空的（实测就是这）。所以逐个候选位置往后看：
               前面 6 个字里有「預設 / 预设 / 默认」的直接跳过。 */
            var i = -1;
            var at = 0;
            while (true)
            {
                var a = html.IndexOf("分類：", at, StringComparison.Ordinal);
                var b = html.IndexOf("分类：", at, StringComparison.Ordinal);
                if (a < 0) i = b; else if (b < 0) i = a; else i = Math.Min(a, b);
                if (i < 0) break;
                var from = Math.Max(0, i - 6);
                var before = html.Substring(from, i - from);
                if (before.IndexOf("预设", StringComparison.Ordinal) < 0
                    && before.IndexOf("預設", StringComparison.Ordinal) < 0) break;
                at = i + 3;
            }
            if (i < 0) return "";

            var tail = html.Substring(i, Math.Min(1600, html.Length - i));
            var br = Regex.Match(tail, "<br\\s*/?>", RegexOptions.IgnoreCase);
            if (br.Success) tail = tail.Substring(0, br.Index);

            var names = new List<string>();
            foreach (Match m in Regex.Matches(tail,
                "<font[^>]*>\\s*([^<]{1,20}?)\\s*<font[^>]*class=\"filesize\"",
                RegexOptions.IgnoreCase))
            {
                var v = Chinese.ToSimplified(WebText(m.Groups[1].Value).Trim(), true);
                if (v.Length > 0 && !names.Contains(v)) names.Add(v);
            }
            // 站点的分类是「科幻 / 機戰 / 少年」这种，写进 ComicInfo 的 Genre 用逗号分隔
            return string.Join(", ", names.ToArray());
        }

        /// <summary>「語言：繁體」→ ComicInfo 的 LanguageISO（BCP-47 粗粒度）。</summary>
        static string KxxLang(string raw)
        {
            var s = Chinese.ToSimplified((raw ?? "").Trim(), true);
            if (s.Length == 0) return "";
            if (s.IndexOf("繁体", StringComparison.Ordinal) >= 0) return "zh-Hant";
            if (s.IndexOf("简体", StringComparison.Ordinal) >= 0) return "zh-Hans";
            if (s.IndexOf("日", StringComparison.Ordinal) >= 0) return "ja";
            if (s.IndexOf("英", StringComparison.Ordinal) >= 0) return "en";
            if (s.IndexOf("韩", StringComparison.Ordinal) >= 0) return "ko";
            return "";
        }

        /// <summary>
        /// KMOE 的「版本」写的是「版次 / 载体」，不是出版社也不是书系：
        /// 「網絡」（网络版）、「台版」、「電子版」、「單行本」、「完全版」都出现过。
        /// 这些词塞进 Publisher 一样是错的，所以兜底前先挡一道。
        /// </summary>
        static readonly HashSet<string> EditionWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "網絡", "网络", "網路", "網絡版", "网络版", "網路版",
            "web", "web版", "電子版", "电子版", "紙版", "纸版", "實體版", "实体版",
            "台版", "臺版", "台灣版", "台湾版", "港版", "日版", "陸版", "陆版",
            "簡體", "简体", "繁體", "繁体", "簡體版", "简体版", "繁體版", "繁体版",
            "漢化", "汉化", "掃圖", "扫图", "自掃", "自扫", "掃描版", "扫描版", "raw",
            "單行本", "单行本", "完全版", "新裝版", "新装版", "愛藏版", "爱藏版",
            "文庫版", "文库版", "雜誌", "杂志", "連載", "连载"
        };

        public static bool IsEditionWord(string v)
        {
            var t = (v ?? "").Trim();
            if (t.Length == 0) return true;
            if (EditionWords.Contains(t)) return true;
            // 「網絡 / 台版 + 其它说明」这种组合也按版次处理
            foreach (var w in EditionWords)
                if (w.Length >= 3 && IndexOfIgnore(t, w) == 0) return true;
            return false;
        }

        /// <summary>
        /// 在 HTML 里找「标签：值」。
        /// 不能直接在 HTML 上写正则：详情页把多个字段塞在同一行（「狀態：連載　地區：日本　語言：繁體」），
        /// 用「标签后紧跟的文本」去捕获，`[^<]{0,8}` 会一路贪到后面的字段上，
        /// 「地區」能抓成「體」（实测）。所以先把标签剥成空格、空白压平，再在纯文本里找。
        /// </summary>
        static string KxxField(string html, params string[] labels)
        {
            if (string.IsNullOrEmpty(html)) return "";
            var text = WebText(html);
            foreach (var label in labels)
            {
                var m = Regex.Match(text, Regex.Escape(label) + @"\s*[:：]?\s*([^\s:：][^\r\n]{0,39})");
                if (!m.Success) continue;
                /* 字段空着时，`\s*` 会吃掉「：」后面那串全角空格，直接从下一个标签开始捕获 ——
                   实测 `最後出版：  　更新：2023-09` 抓出来是「更新：2023-09」。
                   这种「值其实是个标签」的一律当空，别拿去当值用。 */
                if (LooksLikeLabel(m.Groups[1].Value)) continue;
                var v = KxxValue(m.Groups[1].Value);
                if (v.Length > 0 && !v.StartsWith("：") && v != "全部") return v;
            }
            return "";
        }

        /// <summary>
        /// 这个字段是不是**空着**、抓到的其实是下一个字段的标签。
        ///
        /// 站点上一行塞好几个字段，空着的那个后面直接接下一个标签：
        /// 实测 `最後出版：  　更新：2023-09　版本：東販`，`\s*` 把全角空格吃掉以后，
        /// 捕获组正好从「更新」开始 —— 于是 Year 变成「更新：2023-09」，
        /// 界面上就成了「KMOE 给的年份是 2023」（其实是更新日期，不是出版年）。
        /// 判据：值本身以「不超过 8 个字 + 冒号」开头，就是别人的标签，不是值。
        /// </summary>
        static bool LooksLikeLabel(string v)
        {
            return Regex.IsMatch(v ?? "", @"^[^\s\u00a0：:]{1,8}\s*[：:]");
        }

        /// <summary>
        /// 取值收尾。详情页把好几个字段塞在同一行文本里（「連載　地區：日本　語言：繁體」），
        /// 正则按「标签后面那段文本」抓的时候会把后面几个字段一起吃进来 ——
        /// 于是 Status 变成「連載　地區：日本　語言…」、Region 也带着尾巴。
        /// 遇到下一个「xxx：」就截断，只留这一段。
        /// </summary>
        static string KxxValue(string raw)
        {
            var v = WebText(raw).Trim().Trim(':', '：', ' ', '\u00a0');
            if (v.Length == 0) return "";
            var m = Regex.Match(v, @"[\s\u00a0]+[^\s\u00a0：:]{1,8}\s*[：:]");
            if (m.Success && m.Index > 0) v = v.Substring(0, m.Index).Trim();
            return v;
        }

        /// <summary>
        /// 简介。详情页把它放在两处之一：
        /// 1) 页面里的 <div id="div_desc_content">…</div>（旧模板）；
        /// 2) 页尾脚本 `document.getElementById("div_desc_content").innerHTML = "…"`（现在的模板，
        ///    那个 div 本身只是个空壳）。以前只找「簡介」这个标签，于是简介永远是空的 ——
        ///    KMOE 的中文简介一次都没补进来过。
        /// </summary>
        static string KxxSummary(string html)
        {
            var fromJs = KxxDescJs(html);
            if (fromJs.Length > 20) return fromJs;

            foreach (var label in new[] { "內容簡介", "内容简介", "簡介", "简介", "故事簡介" })
            {
                var i = html.IndexOf(label, StringComparison.OrdinalIgnoreCase);
                if (i < 0) continue;
                var tail = html.Substring(Math.Min(html.Length, i + label.Length), Math.Min(4000, html.Length - i - label.Length));
                var m = Regex.Match(tail, "<div[^>]*>(.*?)</div>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
                var text = Clean(WebText(m.Success ? m.Groups[1].Value : tail));
                if (text.Length > 20) return text;
            }
            return "";
        }


        /// <summary>
        /// 从 `…div_desc_content").innerHTML = "…";` 里读简介。字符串里有 \" \n 和 &lt;br /&gt;，
        /// 按转义规则逐字符走一遍，比正则贪到下一行安全。
        /// </summary>
        static string KxxDescJs(string html)
        {
            if (string.IsNullOrEmpty(html)) return "";
            var at = html.IndexOf("div_desc_content", StringComparison.Ordinal);
            if (at < 0) return "";
            var eq = html.IndexOf("innerHTML", at, StringComparison.Ordinal);
            if (eq < 0) return "";
            var q = html.IndexOf('"', eq);
            if (q < 0) return "";

            var sb = new StringBuilder();
            for (var i = q + 1; i < html.Length; i++)
            {
                var c = html[i];
                if (c == '\\' && i + 1 < html.Length)
                {
                    var n = html[i + 1];
                    if (n == 'n') sb.Append('\n');
                    else if (n == 'r') { }
                    else if (n == 't') sb.Append(' ');
                    else sb.Append(n);
                    i++;
                    continue;
                }
                if (c == '"' || c == '\n') break;
                sb.Append(c);
                if (sb.Length > 6000) break;
            }

            var raw = sb.ToString()
                .Replace("<br />", "\n").Replace("<br/>", "\n").Replace("<br>", "\n");
            return Clean(WebText(raw));
        }

        static string BestTitle(object titleDict)
        {
            var d = titleDict as Dictionary<string, object>;
            if (d == null) return "";
            foreach (var key in new[] { "zh", "zh-hk", "ja-ro", "en", "ja", "ko" })
            {
                var v = S(d, key);
                if (!string.IsNullOrEmpty(v)) return v;
            }
            foreach (var kv in d)
            {
                var v = kv.Value as string;
                if (!string.IsNullOrEmpty(v)) return v;
            }
            return "";
        }

        /// <summary>把 title 各语言值 + 全部 altTitles 拼成一行，供匹配打分用。</summary>
        static string AllTitles(object attr)
        {
            var parts = new List<string>();
            var main = Get(attr, "title") as Dictionary<string, object>;
            if (main != null)
                foreach (var kv in main)
                {
                    var v = kv.Value as string;
                    if (!string.IsNullOrEmpty(v) && !parts.Contains(v)) parts.Add(v);
                }

            foreach (var a in Objs(Get(attr, "altTitles")))
            {
                var d = a as Dictionary<string, object>;
                if (d == null) continue;
                foreach (var kv in d)
                {
                    var v = kv.Value as string;
                    if (!string.IsNullOrEmpty(v) && !parts.Contains(v)) parts.Add(v);
                }
            }
            return string.Join(" | ", parts.ToArray());
        }

        /// <summary>候选列表里显示的第二标题：取第一个异于主标题的 altTitle。</summary>
        static string AltTitle(object attr)
        {
            var main = BestTitle(Get(attr, "title"));
            foreach (var a in Objs(Get(attr, "altTitles")))
            {
                var d = a as Dictionary<string, object>;
                if (d == null) continue;
                foreach (var kv in d)
                {
                    var v = kv.Value as string;
                    if (!string.IsNullOrEmpty(v) && v != main) return v;
                }
            }
            return "";
        }

        static string CoverOf(object manga)
        {
            var id = S(manga, "id");
            string first = "", zh = "";
            foreach (var rel in Objs(Get(manga, "relationships")))
            {
                if (S(rel, "type") != "cover_art") continue;
                var attrs = Get(rel, "attributes");
                var file = S(attrs, "fileName");
                if (string.IsNullOrEmpty(file)) continue;
                var url = "https://uploads.mangadex.org/covers/" + id + "/" + file + ".512.jpg";
                if (first.Length == 0) first = url;
                var loc = S(attrs, "locale");
                if ((loc == "zh" || loc == "zh-hk") && zh.Length == 0) zh = url;
            }
            return zh.Length > 0 ? zh : first;
        }

        /// <summary>
        /// MangaDex 的封面是按语言分开的：locale=zh 是中文版、ja 是原版。
        /// 这里把两种都存下来（全分辨率，不带 .512 后缀），写入时按用户选的版本取。
        /// </summary>
        static void FillCovers(Metadata m, object manga)
        {
            var id = S(manga, "id");
            string first = "", zh = "", ja = "";
            // 每种语言的封面都记一份（zh-Hans / zh-Hant / ja / en …），
            // 设置里的「封面图片语言」才能真的按语言挑，而不是只有中文/原版两档。
            var perLang = new List<KeyValuePair<string, string>>();

            foreach (var rel in Objs(Get(manga, "relationships")))
            {
                if (S(rel, "type") != "cover_art") continue;
                var attrs = Get(rel, "attributes");
                var file = S(attrs, "fileName");
                if (string.IsNullOrEmpty(file)) continue;

                var url = "https://uploads.mangadex.org/covers/" + id + "/" + file;
                if (first.Length == 0) first = url;
                var loc = S(attrs, "locale");
                if ((loc == "zh" || loc == "zh-hk") && zh.Length == 0) zh = url;
                if (loc == "ja" && ja.Length == 0) ja = url;

                var lang = NormalizeLang(loc);
                if (lang.Length > 0 && !perLang.Any(x => x.Key == lang))
                    perLang.Add(new KeyValuePair<string, string>(lang, url));
            }
            m.CoverUrls = string.Join("|", perLang.Select(x => x.Key + "=" + x.Value).ToArray());
            m.CoverUrlZh = zh;
            m.CoverUrlOriginal = ja.Length > 0 ? ja : first;
            m.CoverUrl = zh.Length > 0 ? zh : m.CoverUrlOriginal;
        }

        // ------------------------------------------------------------ JSON 小工具
        static object Get(object dict, string key)
        {
            var d = dict as Dictionary<string, object>;
            if (d == null) return null;
            object v;
            return d.TryGetValue(key, out v) ? v : null;
        }

        static string S(object dict, string key)
        {
            var v = Get(dict, key);
            if (v == null) return "";
            if (v is string) return ((string)v).Trim();
            if (v is long || v is double) return Convert.ToString(v, CultureInfo.InvariantCulture);
            return "";
        }

        /// <summary>多语言字典里按顺序取第一个非空值（MangaDex 的 title / description 都是这种结构）。</summary>
        static string FirstStr(object dict, params string[] keys)
        {
            foreach (var k in keys)
            {
                var v = S(dict, k);
                if (!string.IsNullOrEmpty(v)) return v;
            }
            return "";
        }

        static IEnumerable<Dictionary<string, object>> Objs(object arr)        {
            var res = new List<Dictionary<string, object>>();
            var a = arr as object[];
            if (a == null) return res;
            foreach (var o in a)
            {
                var d = o as Dictionary<string, object>;
                if (d != null) res.Add(d);
            }
            return res;
        }

        static string YearOf(string date)
        {
            if (string.IsNullOrEmpty(date)) return "";
            var m = Regex.Match(date, "(19|20)\\d{2}");
            return m.Success ? m.Value : "";
        }

        /// <summary>
        /// 把 "2010-06-26" / "2010/6/26" / "2010年6月26日" 拆成 年、月、日 三段。
        /// 缺失的段给空串；月和日统一补成两位（ComicInfo 的 Moon/Day 就是两位）。
        /// 遇到 "0000-00-00" 这种占位日期，缺的段自然落空。
        /// </summary>
        static void SplitDate(string date, out string year, out string month, out string day)
        {
            year = month = day = "";
            if (string.IsNullOrEmpty(date)) return;
            var m = Regex.Match(date, @"(?<!\d)((?:1[89]|20)\d{2})(?!\d)(?:\s*[-/.年]\s*(\d{1,2})(?!\d)(?:\s*[-/.月]\s*(\d{1,2})(?!\d))?)?");
            if (!m.Success) return;
            year = m.Groups[1].Value;
            if (m.Groups[2].Success)
            {
                var mo = int.Parse(m.Groups[2].Value);
                if (mo >= 1 && mo <= 12) month = mo.ToString("00");
            }
            if (month.Length > 0 && m.Groups[3].Success)
            {
                var dy = int.Parse(m.Groups[3].Value);
                if (dy >= 1 && dy <= DateTime.DaysInMonth(int.Parse(year), int.Parse(month))) day = dy.ToString("00");
            }
        }

        /// <summary>把完整日期写进 Metadata 的年/月/日三段（年为空时三段都不写）。</summary>
        static void SetDate(Metadata m, string date)
        {
            if (m == null) return;
            string y, mo, dy;
            SplitDate(date, out y, out mo, out dy);
            if (y.Length == 0) return;
            m.Year = y; m.Month = mo; m.Day = dy;
        }

        static string FirstInt(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var m = Regex.Match(s, "\\d+");
            return m.Success ? m.Value : "";
        }

        /// <summary>把「A、B」拆开再用 " / " 合并，避免同一个字段里两种分隔符混着。</summary>
        static string JoinDelimited(string a, string b)
        {
            foreach (var part in SplitWords(b))
            {
                var p = part.Trim();
                if (p.Length == 0) continue;
                if (string.IsNullOrEmpty(a)) a = p;
                else if (a.IndexOf(p, StringComparison.Ordinal) < 0) a += " / " + p;
            }
            return a;
        }

        static string Join(string a, string b)
        {
            if (string.IsNullOrEmpty(a)) return b;
            if (string.IsNullOrEmpty(b) || a.IndexOf(b, StringComparison.Ordinal) >= 0) return a;
            return a + ", " + b;
        }

        /// <summary>
        /// 简介里的 HTML 与换行去掉：ComicInfo 是纯文本字段，塞标签进去只会在阅读器里露出来。
        ///
        /// 换行先统一成 \n：源站（Bangumi 尤其）给的是 \r\n，而 XML 解析器读回来时
        /// 会把 CRLF 折成 LF —— 不统一的话，同一段简介写进去再读出来就"变"了，
        /// 「对比」每次都报一排假差异。
        /// </summary>
        static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var t = s.Replace("\r\n", "\n").Replace('\r', '\n');
            t = Regex.Replace(t, "<br\\s*/?>", "\n", RegexOptions.IgnoreCase);
            t = Regex.Replace(t, "</p>", "\n", RegexOptions.IgnoreCase);
            t = Regex.Replace(t, "<[^>]+>", "");
            t = t.Replace("&nbsp;", " ").Replace("&amp;", "&").Replace("&quot;", "\"")
                 .Replace("&#39;", "'").Replace("&lt;", "<").Replace("&gt;", ">");
            t = Regex.Replace(t, "[ \\t]+", " ");
            t = Regex.Replace(t, "\\n{3,}", "\n\n");
            return t.Trim();
        }
    }
}

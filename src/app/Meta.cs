using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ComicManager
{
    /// <summary>
    /// 元数据的统一模型：ComicInfo.xml 的超集。
    /// 所有网络源、本地源都先落到这里，再按「目标格式」渲染成对 Komga / Kavita 友好的 XML。
    ///
    /// 为什么不直接拼 XML：两个服务器的字段诉求不一样（Komga 按 Number 排、Kavita 按 Volume 排，
    /// 番外的表示法也不同），先有中间模型，才能做到「同一份数据、两种档位输出、互相转换」。
    /// </summary>
    public sealed class Metadata
    {
        // 系列
        public string Series = "";
        public string SeriesSort = "";
        public string LocalizedSeries = "";   // Kavita 专有：中日英混排时用来合并同一系列

        // 同一个作品的三种写法各留一个：有的库只收拉丁字母、有的只收日文，
        // 丢哪一种都没法再还原（拿中文名去 AniList 搜，命中率明显不如英文名）。
        public string SeriesChinese = "";     // 中文译名
        public string SeriesOriginal = "";    // 原名（日文 / 韩文）
        public string SeriesEnglish = "";     // 英文名
        /// <summary>
        /// 罗马字名（日文读音转写）。很多库只有罗马字，没有真正的英文名 ——
        /// 「Evangelion Yonkoma Zenshuu」这种写进 SeriesEnglish 会把「英文名」彻底写错。
        /// 两者分开存，判定见 MetaSources.LooksRomaji。
        /// </summary>
        public string SeriesRomaji = "";

        // 卷 / 话
        public string Volume = "";
        public string Number = "";
        public string Count = "";             // 总卷（话）数：Komga 用来显示「共 N 卷」，Kavita 用来推完结/缺卷

        // 单册
        public string Title = "";
        public string Summary = "";
        public string Year = "", Month = "", Day = "";
        public string PageCount = "";

        // 出版
        public string Publisher = "";
        public string Imprint = "";

        // 出处与进度（ComicInfo 没有标准字段，写成自定义标签，服务器会忽略未知标签）
        public string Region = "";            // 地区：国家的中文名，如「日本」「中国台湾」
        public string Status = "";            // 更新状态：连载中 / 已完结
        /// <summary>收藏完整度（手动标记，只用于本地统计，不从来源覆盖）：完整 / 缺正卷 / 缺番外 / 正卷和番外都缺。</summary>
        public string Completeness = "";

        // 人物
        public string Writer = "", Penciller = "", Inker = "", Colorist = "",
                      Letterer = "", CoverArtist = "", Editor = "", Translator = "";

        // 分类
        public string Genre = "";             // 逗号分隔，两边都认
        public string Tags = "";              // 逗号分隔，Komga 进标签、Kavita 进 Tag
        public string Characters = "", Teams = "", Locations = "";
        public string Web = "";               // 系列级链接（各册共用）

        /// <summary>
        /// 这一册自己的条目页（Bangumi 单卷 subject、Kxx 单本页那种）。
        ///
        /// 以前它和系列链接挤在同一个 &lt;Web&gt; 里，后果是：写出去的 &lt;Web&gt; = 系列链接 + 本册链接，
        /// 读回来分不清哪条是哪条 —— 扫一遍以后系列链接变成了「第一本的那一串」，
        /// series.json 的 webLinks 也跟着带上某一卷的条目页（实测 183322 就是这么进来的）。
        /// 现在各归各的：&lt;Web&gt; 只写系列级，本册单独的写 &lt;VolumeUrl&gt;。
        /// </summary>
        public string VolumeUrl = "";

        /// <summary>
        /// 这个系列最后一次被本程序刮削写入的时间（本地时间，yyyy-MM-dd HH:mm:ss）。
        /// 界面上「已刮削」这个判断就靠它 —— 转换出来的包也有元数据（系列名、出版社），
        /// 那是格式转换写的，不代表刮过；只有真正跑过一次刮削写入才会打上这个戳。
        /// 老文件（这个字段还没加之前刮的）没有这个标签，回退看「有没有外部库 id / 刮削来源」。
        /// </summary>
        public string ScrapedAt = "";

        // 其它
        /// <summary>
        /// 这一本的语言（不是原作语言）。默认留空 —— 来源站只会告诉你原作是什么语言，
        /// 你收藏的可能是中文版；写死 zh 会把日文原版扫成中文。空值由界面负责补。
        /// </summary>
        public string LanguageISO = "";
        public string AgeRating = "";         // ComicInfo 标准枚举
        public string Format = "";            // Special / TPB / Annual…：Kavita 用它判特刊
        public string Manga = "";             // Unknown / No / Yes / YesAndRightToLeft
        public string GTIN = "";              // ISBN

        // 外部数据库 id：Kavita 的「外部元数据」面板就是这几项。
        // 它们不是 ComicInfo 标准字段，写成独立标签（服务器会忽略未知标签）；
        // 同时 Notes 里再写一份 URL —— Kavita 是从备注里的链接解析这些 id 的。
        /// <summary>
        /// 站点自己的条目 id。存下来是为了「按 id 直接抓」——
        /// 标题搜索在这个库搜不到（中文名对它没有意义）、或者撞到同名作品时，
        /// 有 id 就不用再猜。分系列跟走，重扫自动带出来。
        /// </summary>
        public string BangumiId = "";
        public string MangaUpdatesId = "";
        /// <summary>
        /// MangaUpdates 的规范地址是 /series/&lt;短码&gt;/&lt;slug&gt;，只带短码也能跳（301 到带 slug 的），
        /// 但写进系列链接里的应当是那条最终地址 —— 用户点开时地址栏不该再跳一次。
        /// 短码仍然是 id，slug 单独存，不混进 id 字段。
        /// </summary>
        public string MangaUpdatesSlug = "";
        public string MangaDexId = "";
        public string KxxId = "";

        /// <summary>
        /// 这套书在 KMOE 上的名字（站名，含 `:`、`・` 这类文件名不接受的字符）。
        ///
        /// 为什么要单独存：转换时目录名必须合法化（`EVA:碇真嗣侦探日记` → `EVA_碇真嗣侦探日记`），
        /// 原名就丢了；而 KMOE 站内搜索按原名才搜得准。所以原名单独留一份，
        /// 搜索时优先用它（见 MetaSources.SearchNames）。
        /// </summary>
        public string KmoeName = "";

        /// <summary>
        /// 多卷合一：KMOE 把一个系列算成 N 卷，Bangumi 却是 N 个互相关联的独立条目。
        ///
        /// 它是**这套书自己的属性**，不是一次刮削动作的开关 —— 所以写在元数据里
        /// （ComicInfo 的 &lt;MultiVolume&gt;、series.json 的 multiVolume），
        /// 换系列、重启程序、重扫以后都还在；以前放在搜索框上面，
        /// 换一次系列就丢一次，逐卷信息也就跟着停摆。
        /// 空串 = 关，"true" = 开（字符串存，跟 KmoeName 一样直接进 JSON）。
        /// </summary>
        public string MultiVolume = "";

        /// <summary>
        /// 锁定：这套书只能手动改，「自动刮削」跳过它。
        ///
        /// 和 MultiVolume 一样写在元数据里（ComicInfo 的 &lt;Locked&gt;、series.json 的 locked），
        /// 不再往系列目录里丢 `.locked` 标记文件 —— 用户的书目录里该只有书。
        /// 空串 = 没锁，"true" = 锁了。
        /// </summary>
        public string Locked = "";

        public string AniListId = "";
        public string MalId = "";
        public string MangaBakaId = "";
        public string HardcoverId = "";
        public string ComicVineId = "";
        public string MetronId = "";
        public string ComicBookRoundupId = "";

        public string Notes = "";
        public string ScanInformation = "";

        // 合集 / 书单（Komga 与 Kavita 都读，只是叫法不同：Collection / Reading List）
        public string SeriesGroup = "";
        public string StoryArc = "";
        public string StoryArcNumber = "";
        public string AlternateSeries = "";
        public string AlternateNumber = "";

        // 来源留痕：不进 ComicInfo 标准字段，写进 Notes 末尾，方便回溯是哪条刮削结果
        public string SourceName = "";
        public string SourceId = "";
        public string SourceUrl = "";
        public string CoverUrl = "";          // 默认封面（中文版优先，没有就是原版）
        public string CoverUrlZh = "";        // 中文版封面（MangaDex 按 locale 给）
        public string CoverUrlOriginal = "";  // 原始版（日文/原版）
        /// <summary>按语言记的全部封面："zh-Hans=url|ja=url|en=url"。设置里的「图片语言」靠它挑。</summary>
        public string CoverUrls = "";

        public Metadata Clone()
        {
            return (Metadata)MemberwiseClone();
        }

        /// <summary>把一份数据里「空着的」字段用另一份补上（已有值不覆盖）。</summary>
        public void FillFrom(Metadata other)
        {
            FillFrom(other, false, null);
        }

        /// <summary>
        /// 补空 + 可选的「中文覆盖非中文」。
        ///
        /// 为什么需要后一条：Bangumi 是主库，其他库只该补空。但实测有两种情况它是空的或者错的：
        /// 主库把系列名填成了拉丁字母（「Evangelion」），或者主库压根没有简介 / 类型，
        /// 而另一个中文库有。这时候「有值就不动」等于把唯一的正确内容挡在门外。
        /// 所以只在**已有值不是中文、新值含中文**时替换，且绝不动原名（日文原名本来就该是日文）
        /// 与英文名（那个字段的定义就是英文名）。
        /// </summary>
        public void FillFrom(Metadata other, bool upgradeNonChinese, List<string> upgraded)
        {
            if (other == null) return;
            Zh(ref Series, other.Series, "系列名", upgradeNonChinese, upgraded);
            Fill(ref SeriesSort, other.SeriesSort);
            Zh(ref LocalizedSeries, other.LocalizedSeries, "系列名（本地化）", upgradeNonChinese, upgraded);
            Zh(ref SeriesChinese, other.SeriesChinese, "中文名", upgradeNonChinese, upgraded);
            Fill(ref SeriesOriginal, other.SeriesOriginal);      // 原名必须保持原语言
            Fill(ref SeriesEnglish, other.SeriesEnglish);        // 英文名字段定义就是英文
            Fill(ref SeriesRomaji, other.SeriesRomaji);
            Fill(ref Volume, other.Volume); Fill(ref Number, other.Number); Fill(ref Count, other.Count);
            Zh(ref Title, other.Title, "单册标题", upgradeNonChinese, upgraded);
            Zh(ref Summary, other.Summary, "简介", upgradeNonChinese, upgraded);
            // 出版日期是一个整体，不能从不同来源拼出年月日。
            Zh(ref Publisher, other.Publisher, "出版社", upgradeNonChinese, upgraded);
            Zh(ref Imprint, other.Imprint, "品牌", upgradeNonChinese, upgraded);
            Zh(ref Region, other.Region, "地区", upgradeNonChinese, upgraded);
            Zh(ref Status, other.Status, "更新状态", upgradeNonChinese, upgraded);
            Fill(ref Writer, other.Writer); Fill(ref Penciller, other.Penciller); Fill(ref Inker, other.Inker);
            Fill(ref Colorist, other.Colorist); Fill(ref Letterer, other.Letterer);
            Fill(ref CoverArtist, other.CoverArtist); Fill(ref Editor, other.Editor); Fill(ref Translator, other.Translator);
            Zh(ref Genre, other.Genre, "类型", upgradeNonChinese, upgraded);
            Zh(ref Tags, other.Tags, "标签", upgradeNonChinese, upgraded);
            Zh(ref Characters, other.Characters, "人物", upgradeNonChinese, upgraded);
            Fill(ref Teams, other.Teams); Zh(ref Locations, other.Locations, "地点", upgradeNonChinese, upgraded);
            Fill(ref Web, other.Web);
            /* 链接取并集：主库只给条目页，补充库还有各自的条目页。只留第一条的话，
               刮削完表单里只剩 Bangumi 那一条，写出去却有四五条 —— 之后重新选中系列看
               「对比」，会莫名其妙显示链接要变（其实什么都没动）。 */
            if (!string.IsNullOrEmpty(other.Web))
            {
                var have = ComicInfo.SplitWebLinks(Web);
                var added = false;
                foreach (var one in ComicInfo.SplitWebLinks(other.Web))
                {
                    var dup = false;
                    foreach (var h in have)
                        if (string.Equals(h, one, StringComparison.OrdinalIgnoreCase)) { dup = true; break; }
                    if (!dup) { have.Add(one); added = true; }
                }
                if (added) Web = string.Join(", ", have.ToArray());
            }
            Fill(ref VolumeUrl, other.VolumeUrl);
            Fill(ref LanguageISO, other.LanguageISO); Fill(ref AgeRating, other.AgeRating);
            Fill(ref Format, other.Format); Fill(ref Manga, other.Manga); Fill(ref GTIN, other.GTIN);
            Fill(ref AniListId, other.AniListId); Fill(ref MalId, other.MalId);
            Fill(ref BangumiId, other.BangumiId); Fill(ref MangaUpdatesId, other.MangaUpdatesId);
            Fill(ref MangaUpdatesSlug, other.MangaUpdatesSlug);
            Fill(ref MangaDexId, other.MangaDexId); Fill(ref KxxId, other.KxxId);
            Fill(ref KmoeName, other.KmoeName);
            Fill(ref MangaBakaId, other.MangaBakaId); Fill(ref HardcoverId, other.HardcoverId);
            Fill(ref ComicVineId, other.ComicVineId); Fill(ref MetronId, other.MetronId);
            Fill(ref ComicBookRoundupId, other.ComicBookRoundupId);
            Fill(ref ScanInformation, other.ScanInformation); Fill(ref Notes, other.Notes);
            Fill(ref SeriesGroup, other.SeriesGroup);
            Fill(ref StoryArc, other.StoryArc); Fill(ref StoryArcNumber, other.StoryArcNumber);
            Fill(ref AlternateSeries, other.AlternateSeries); Fill(ref AlternateNumber, other.AlternateNumber);
            Fill(ref CoverUrl, other.CoverUrl);
            Fill(ref CoverUrlZh, other.CoverUrlZh);
            Fill(ref CoverUrlOriginal, other.CoverUrlOriginal);
            Fill(ref CoverUrls, other.CoverUrls);
            Fill(ref SourceName, other.SourceName); Fill(ref SourceId, other.SourceId); Fill(ref SourceUrl, other.SourceUrl);
            Fill(ref ScrapedAt, other.ScrapedAt);

            /* 品牌与出版社完全相同时只留一份：Bangumi 有些条目把社名填进「レーベル」，
               两个字段都写进去，界面上就是同一个名字出现两遍，看着像抓错了。 */
            if (!string.IsNullOrEmpty(Imprint) && !string.IsNullOrEmpty(Publisher)
                && string.Equals(Imprint.Trim(), Publisher.Trim(), StringComparison.OrdinalIgnoreCase))
                Imprint = "";
        }

        // 收藏完整度的标准值（手动标记，不从来源覆盖）。
        public const string CompletenessFull = "完整";
        public const string CompletenessMissingMain = "缺正卷";
        public const string CompletenessMissingExtras = "缺番外";
        public const string CompletenessMissingBoth = "正卷和番外都缺";

        /// <summary>收藏完整度的标准值：空值与旧称呼归一为「完整」，未知写法原样保留。</summary>
        public static string NormalizeCompleteness(string v)
        {
            var t = (v ?? "").Trim();
            if (t.Length == 0) return CompletenessFull;
            switch (t)
            {
                case "完整": case "不缺少": case "不缺": case "齐全": case "已收齐": case "无缺失":
                    return CompletenessFull;
                case "缺正卷": case "缺正卷（缺册）": return CompletenessMissingMain;
                case "缺番外": return CompletenessMissingExtras;
                case "正卷和番外都缺": case "正卷番外都缺": case "正卷、番外都缺": case "都缺":
                    return CompletenessMissingBoth;
            }
            return t;
        }

        /// <summary>布尔型标记的读法：true / 1 / yes / on / 是 都算开，其余（含空串）算关。</summary>
        public static bool IsOn(string v)
        {
            var t = (v ?? "").Trim().ToLowerInvariant();
            return t == "true" || t == "1" || t == "yes" || t == "on" || t == "是";
        }

        /// <summary>
        /// 「未知 / 不明 / N/A」这类占位词。来源站缺这一项时常直接这么写，
        /// 写进文件在服务器上显示的也是「未知」，跟留空一样没用 —— 还会把下次真抓到的值挡住。
        /// </summary>
        public static bool IsPlaceholderValue(string v)
        {
            var t = (v ?? "").Trim();
            if (t.Length == 0) return false;
            switch (t.ToLowerInvariant())
            {
                case "未知": case "不明": case "不详": case "不詳": case "未詳": case "待定": case "未定":
                case "n/a": case "na": case "unknown": case "none": case "null":
                case "-": case "--": case "—": case "?": case "??":
                    return true;
            }
            return false;
        }

        static void Fill(ref string field, string value)
        {
            if (IsPlaceholderValue(value)) return;
            if (string.IsNullOrEmpty(field) && !string.IsNullOrEmpty(value)) field = value;
        }

        /// <summary>
        /// 空着就补；打开 upgrade 时，已有值不是中文而新值含中文，也换掉（记进 upgraded 供日志用）。
        /// 换的前提是两边不同 —— 「繁体 vs 简体」这种差异不在这里处理（那是 Norm 的事）。
        /// </summary>
        static void Zh(ref string field, string value, string label, bool upgrade, List<string> upgraded)
        {
            if (string.IsNullOrEmpty(value) || IsPlaceholderValue(value)) return;
            if (string.IsNullOrEmpty(field)) { field = value; return; }
            if (!upgrade) return;
            if (string.Equals(field.Trim(), value.Trim(), StringComparison.Ordinal)) return;
            /* 「中文」不能只看有没有汉字：日文简介「…友達なんて、しょせんは…」里全是汉字，
               以前会被当成中文，于是 Bangumi 的日文简介永远换不掉、还会反过来覆盖别家给的中文。
               现在按假名/谚文比例判。 */
            if (!HasChinese(value) || IsCjkNonChinese(value)) return;   // 新值本身不是中文
            if (HasChinese(field) && !IsCjkNonChinese(field)) return;   // 已有值是真中文，不动
            field = value;
            if (upgraded != null) upgraded.Add(label);
        }

        /// <summary>含汉字。用来判「这一项算不算中文」——日文汉字也会命中，所以只在「非中→中」时用。</summary>
        public static bool HasChinese(string s)
        {
            return !string.IsNullOrEmpty(s) && Regex.IsMatch(s, "[\u4e00-\u9fa5]");
        }

        /// <summary>
        /// 是不是「有汉字但其实不是中文」——日文或韩文。
        ///
        /// 不能只看假名数量：中文书名里夹片假名很常见（「福音战士的エヴァ机体设定集」），
        /// 那种只有两三个片假名，按比例算容易被误判成日文。
        /// 所以主判据是**平假名**：中文里几乎不会出现平假名，出现两个以上基本就是日文。
        /// 只有片假名时门槛抬到 6 个，并要求占到汉字的一半。
        /// </summary>
        public static bool IsCjkNonChinese(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            int han = 0, hira = 0, kata = 0, hangeul = 0;
            foreach (var ch in s)
            {
                int c = ch;
                if (c >= 0x4E00 && c <= 0x9FFF) han++;
                else if (c >= 0x3040 && c <= 0x309F) hira++;
                else if (c >= 0x30A0 && c <= 0x30FF) kata++;
                else if (c >= 0xAC00 && c <= 0xD7A3) hangeul++;
            }
            if (hangeul > 0 && hangeul * 3 >= han + hangeul) return true;
            if (hira >= 2 && hira * 3 >= han) return true;
            return kata >= 6 && kata * 2 >= han;
        }
    }

    /// <summary>渲染 XML 时的档位与开关。</summary>
    public sealed class MetaOptions
    {
        /// <summary>
        /// 刮削页：kavitacustom = Kavita Custom / kavita = Kavita 原版 / komga；
        /// 转换页仍保留 both。Custom 与原版的 ComicInfo 写法一致，差别在 series.json 格式。
        /// </summary>
        public string Target = "both";

        /// <summary>
        /// Kavita 系档位的「不写 Number」规则（界面开关，切到 Kavita 档默认开）：
        /// 只作用于普通类型（Format 为空）的正传 —— 有卷 → 只写 Volume，Number 清空
        /// （Kavita 排卷只看 Volume，双写没有意义）；话（没有卷）→ 只写 Number，不再把话抄成卷号。
        /// 番外 / OneShot / TPB 等其他类型不受这条开关影响。
        /// 写入时的明确开关：单册表单里手动填的 Number 同样不落盘（2.1.1 起）；
        /// WriteCbz 的跳过判定按关闭渲染，磁盘残留的 Number 照样修得掉。
        /// </summary>
        public bool SkipNumber;

        /// <summary>Kavita 系（原版 / Custom）档位判定。</summary>
        public static bool IsKavitaFamily(string target)
        {
            return target == "kavita" || target == "kavitacustom";
        }

        /// <summary>系列名末尾的「(3)」拆成 Volume=3。Kavita 按 Volume 归类，必须拆。</summary>
        public bool SplitSeriesVolume;

        /// <summary>
        /// 番外（Format=Special）在 Komga 档里写成 x.5，插进正传中间。
        /// 只在 Komga 档用：Kavita 会把 x.5 当成「第 x.5 话」照排，它本来就靠 Format=Special 判特刊。
        /// </summary>
        public bool SpecialAsNumber;

        /// <summary>
        /// 写 SeriesGroup。Kavita 只认这一个字段来建「收藏」（Collections）：
        /// 关掉就等于告诉 Kavita 别给这个系列自动归组，包内也不留这个标签。
        /// </summary>
        public bool WriteSeriesGroup = true;

        /// <summary>
        /// 缺号互补：只有 Volume 没 Number（或反过来）时，把有的那个抄给空的。
        ///
        /// 刮削填表时这么做是对的（两个服务器各认一个字段，缺一个就排不对）。
        /// 但**写入用户手动改过的文件时必须关掉** —— 用户在界面上把「话」清空、
        /// 留着「卷」，互补又会把话抄回来，渲染结果和磁盘上的一模一样，
        /// 于是判定「元数据未变化」直接跳过：界面看着改了，文件一个字节没动。
        /// </summary>
        public bool FillMissingNumbers = true;

        /// <summary>
        /// 用户在界面上手动编辑过的写入（前端发满 7 段协议）。
        /// 打开后 Normalize 只做格式收拾，不再替用户改任何值：
        /// 缺号互补、番外小数号、番外清卷号全都跳过 —— 用户留着的卷号不能被规则吃掉，
        /// 否则改完永远和盘上一致，第二次写入就是「跳过：元数据没有变化」。
        /// </summary>
        public bool ManualEdit;
        public bool PreserveValues;

        public MetaOptions Clone()
        {
            return (MetaOptions)MemberwiseClone();
        }

        /// <summary>
        /// &lt;Web&gt; 里多个链接用什么拼 —— 两家服务器的切法**相反**，只能按档位分：
        ///
        /// Kavita 的 ExternalIdParser.ExtractId 只用 `Split(',')` 切，再拿
        /// `StartsWith("https://anilist.co/manga/")` 逐个比对。空格分隔时整串是一个 token，
        /// 一个 id 都认不出来（章节页那一排「外部元数据」就全是 Not set）。
        /// 它自己的 ComicInfo 模型注释也写着 “This can be comma-separated”，
        /// wiki 的转换表里 `Web → Web Links`。
        ///
        /// Komga 反过来只按空格切（ComicInfoProvider：`comicInfo.web?.split(" ")`），
        /// 逗号会让它把整串当成一条链接。所以：Kavita 写逗号，Komga 写空格。
        /// （Kavita Custom 补丁版逗号、空格都认 —— 读侧兼容 —— 逗号对官方版也有效，仍写逗号最稳。）
        /// </summary>
        public string WebSep = ",";

        public static MetaOptions ForTarget(string target)
        {
            return Preset(target);
        }

        /// <summary>
        /// 预设值：这几个开关不再让用户选，按目标服务器定 ——
        /// Kavita 认 Volume，系列名里的「(3)」要拆出来；Komga 认 Number，番外写 x.5 才能插队。
        /// 链接分隔符同理：Kavita 只认逗号，Komga 只认空格。
        /// </summary>
        public static MetaOptions Preset(string target)
        {
            if (string.IsNullOrEmpty(target)) target = "both";
            return new MetaOptions
            {
                Target = target,
                SplitSeriesVolume = IsKavitaFamily(target),
                SpecialAsNumber = target == "komga",
                WebSep = target == "komga" ? " " : ","
            };
        }
    }

    /// <summary>ComicInfo.xml 的读写。字段清单按 Anansi v2.1 草案，只覆盖两个服务器真正会读的部分。</summary>
    public static class ComicInfo
    {
        public const string EntryName = "ComicInfo.xml";

        static readonly Regex TrailingVolume = new Regex(@"[\(（]\s*(\d{1,3})\s*[\)）]\s*$", RegexOptions.Compiled);
        static readonly Regex InvalidXmlChar = new Regex("[\\x00-\\x08\\x0B\\x0C\\x0E-\\x1F]", RegexOptions.Compiled);

        /// <summary>
        /// 按档位把统一模型收拾成「这个服务器能正确理解的一组值」。
        /// 只改会被服务器用来排序 / 归类的字段，不动标题、简介这类纯展示文本。
        /// </summary>
        public static void Normalize(Metadata m, MetaOptions opt)
        {
            if (m == null) return;

            // 0. LocalizedSeries 是 Kavita 的「本地化名」：显示名不是中文时，把中文名放这儿。
            //    上一版把「原名」塞在这个字段里，Kavita 的别名就会指成日文原名；
            //    现在原名有独立的 SeriesOriginal，这个字段只放中文名。
            if (!string.IsNullOrEmpty(m.SeriesChinese))
                m.LocalizedSeries = (m.SeriesChinese != m.Series) ? m.SeriesChinese : "";

            // 1. 系列名里的卷号后缀。Komga 默认会把 Series + Volume 显示成「系列名 (卷号)」，
            //    用户可能把那个显示名直接抄进了 Series 字段，于是卷号在名字里出现两次。
            bool oneShot = IsOneShot(m);
            bool tpb = IsTpb(m);
            bool normal = IsNormalFormat(m);
            bool skipNumber = opt.SkipNumber && MetaOptions.IsKavitaFamily(opt.Target) && normal;

            if (opt.SplitSeriesVolume && !tpb && !oneShot)
            {
                var hit = TrailingVolume.Match(m.Series ?? "");
                if (hit.Success)
                {
                    var name = m.Series.Substring(0, hit.Index).Trim();
                    if (name.Length > 0)
                    {
                        m.Series = name;
                        if (string.IsNullOrEmpty(m.Volume)) m.Volume = hit.Groups[1].Value;
                    }
                }
            }

            // 2. 两边排序依据不同，缺哪个补哪个。
            //    仅限「程序自己凑数据」的场合（刮削填表、预览）；用户手动逐册写入时
            //    由 WriteOne 把 FillMissingNumbers 关掉，否则清空一个号会被另一个抄回来。
            bool hasVol = !string.IsNullOrEmpty(m.Volume);
            bool hasNum = !string.IsNullOrEmpty(m.Number);

            // TPB 的卷 / 话必须手填，不替用户补号；OneShot 固定为空。
            if (!tpb && !oneShot)
            {
                if (MetaOptions.IsKavitaFamily(opt.Target))
                {
                    // 「不写 Number」开着（仅普通类型）时不抄：话就该留在 Number（进 Kavita 的章节区按号排），
                    // 抄成卷号反而把话伪装成了卷。
                    if (!skipNumber && !hasVol && hasNum && opt.FillMissingNumbers)
                    {
                        int v;
                        if (TryFirstInt(m.Number, out v)) m.Volume = v.ToString(CultureInfo.InvariantCulture);
                    }
                    // Kavita 认 Format=Special 判特刊，不靠小数号
                    if (string.IsNullOrEmpty(m.Format) && IsSpecial(m)) m.Format = "Special";
                }
                else if (opt.Target == "komga")
                {
                    if (!hasNum && hasVol && opt.FillMissingNumbers) m.Number = m.Volume;
                }
                else
                {
                    if (!hasNum && hasVol && opt.FillMissingNumbers) m.Number = m.Volume;
                    if (!hasVol && hasNum && opt.FillMissingNumbers)
                    {
                        int v;
                        if (TryFirstInt(m.Number, out v)) m.Volume = v.ToString(CultureInfo.InvariantCulture);
                    }
                }
            }

            // 3. 番外的小数号只在 Komga 档用：Kavita 会把 x.5 当成「第 x.5 话」照排，
            //    但它本来就有 Format=Special，不需要靠号位插队。
            //    （手动编辑时跳过：用户填的号就是最终值，不能被程序改成 x.5）
            if (!opt.ManualEdit && opt.SpecialAsNumber && IsSpecial(m))
            {
                int n;
                if (TryFirstInt(m.Number, out n) && n > 0)
                    m.Number = (n - 0.5).ToString("0.0", CultureInfo.InvariantCulture);
                else if (string.IsNullOrEmpty(m.Number))
                    m.Number = "0.5";
            }
            // 4. 反向修复：上一版默认开过「番外写小数号」，把番外写成了 Number = 卷号-0.5。
            //    关掉开关以后这些号不会自己回来，重写一百遍还是 0.5。
            //    只在「恰好等于 卷号-0.5」时还原 —— 用户自己填成 0.5 的（比如真·序章）不动。
            else if (!opt.ManualEdit && IsSpecial(m))
            {
                decimal n, v;
                if (decimal.TryParse(m.Number, NumberStyles.Float, CultureInfo.InvariantCulture, out n)
                    && decimal.TryParse(m.Volume, NumberStyles.Float, CultureInfo.InvariantCulture, out v)
                    && v > 0 && Math.Abs(n - (v - 0.5m)) < 0.0001m)
                    m.Number = m.Volume;
            }

            // 5. 番外（SP）在 Kavita 系固定占 0 卷：不跟正传挤进同一张卷卡片，
            //    但 Specials 区仍靠 Number 排序，所以 Number 原样保留。
            //    以前这是可关的界面开关；现在只要单册类型是 Special 就固定为 0（Komga 档除外，
            //    它靠 Number 的 x.5 插队，保留卷号）。
            //    手动编辑也按这条走：表单里选择 SP 时卷号就实时显示 0，后端也统一落 0。
            if (opt.Target != "komga" && IsSpecial(m))
            {
                m.Volume = "0";
                if (string.IsNullOrEmpty(m.Format)) m.Format = "Special";
            }

            // 5b. Kavita 系 + 「不写 Number」：只作用于普通类型；卷 / 话各写各的，不双写。
            //     正传有卷 → Number 清空（排卷只看 Volume）；正传无卷有话 → Number 原样写。
            //     番外 / OneShot / TPB / Annual / Omnibus 等其他类型不适用这条开关。
            if (skipNumber && IsNormalFormat(m) && !string.IsNullOrEmpty(m.Volume))
                m.Number = "";

            // 5c. OneShot：卷号与话号都为空；TPB：保持用户手填的卷 / 话，不参与任何自动规则。
            if (oneShot)
            {
                m.Volume = "";
                m.Number = "";
            }

            // 6. 关掉「生成收藏」时不写 SeriesGroup。
            //    Kavita 的 ProcessSeries 只凭这个字段建 Collections/收藏，
            //    清空以后重新 Scan 一次，那个只有一本书的收藏就不会再被补回去
            //    （已存在的收藏要自己去 Kavita 里删，扫描不会删用户建的收藏）。
            if (!opt.WriteSeriesGroup) m.SeriesGroup = "";
        }

        /// <summary>普通类型：Format 为空（或写成 Normal）。「不写 Number」等规则只作用于这一类。</summary>
        public static bool IsNormalFormat(Metadata m)
        {
            var f = (m == null ? "" : (m.Format ?? "")).Trim();
            return f.Length == 0 || f.Equals("Normal", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>OneShot 单本完结：卷号与话号都为空。</summary>
        public static bool IsOneShot(Metadata m)
        {
            var f = (m == null ? "" : (m.Format ?? "")).Trim();
            return f.Equals("One-Shot", StringComparison.OrdinalIgnoreCase)
                || f.Equals("OneShot", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>TPB：卷号与话号必须手动填写，不依赖自动生成。</summary>
        public static bool IsTpb(Metadata m)
        {
            var f = (m == null ? "" : (m.Format ?? "")).Trim();
            return f.Equals("TPB", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>特刊判定：Format 已标明，或标签里写了番外/特别篇。</summary>
        public static bool IsSpecial(Metadata m)
        {
            if (m == null) return false;
            if (!string.IsNullOrEmpty(m.Format) &&
                m.Format.IndexOf("special", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            var t = (m.Tags ?? "") + "," + (m.Genre ?? "");
            return t.IndexOf("番外", StringComparison.Ordinal) >= 0 ||
                   t.IndexOf("特別篇", StringComparison.Ordinal) >= 0 ||
                   t.IndexOf("特别篇", StringComparison.Ordinal) >= 0;
        }

        public static bool TryFirstInt(string s, out int value)
        {
            value = 0;
            if (string.IsNullOrEmpty(s)) return false;
            var m = Regex.Match(s, "-?\\d+");
            if (!m.Success) return false;
            return int.TryParse(m.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        // ------------------------------------------------------------ 写
        /// <summary>渲染 ComicInfo.xml。字段顺序照 Anansi 的表排，人读也顺。</summary>
        public static string Render(Metadata m, MetaOptions opt)
        {
            var data = m.Clone();
            if (!opt.PreserveValues) Normalize(data, opt);

            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n");
            sb.Append("<ComicInfo xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" ");
            sb.Append("xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\">\n");

            Tag(sb, "Series", data.Series);
            Tag(sb, "SeriesSort", data.SeriesSort);
            Tag(sb, "LocalizedSeries", data.LocalizedSeries);
            Tag(sb, "SeriesChinese", data.SeriesChinese);
            Tag(sb, "SeriesOriginal", data.SeriesOriginal);
            Tag(sb, "SeriesEnglish", data.SeriesEnglish);
            Tag(sb, "SeriesRomaji", data.SeriesRomaji);
            Tag(sb, "Title", data.Title);
            Tag(sb, "Number", data.Number);
            Tag(sb, "Count", data.Count);
            Tag(sb, "Volume", data.Volume);
            Tag(sb, "AlternateSeries", data.AlternateSeries);
            Tag(sb, "AlternateNumber", data.AlternateNumber);
            Tag(sb, "Summary", data.Summary);
            Tag(sb, "Year", data.Year);
            Tag(sb, "Month", data.Month);
            Tag(sb, "Day", data.Day);
            Tag(sb, "Writer", data.Writer);
            Tag(sb, "Penciller", data.Penciller);
            Tag(sb, "Inker", data.Inker);
            Tag(sb, "Colorist", data.Colorist);
            Tag(sb, "Letterer", data.Letterer);
            Tag(sb, "CoverArtist", data.CoverArtist);
            Tag(sb, "Editor", data.Editor);
            Tag(sb, "Translator", data.Translator);
            Tag(sb, "Publisher", data.Publisher);
            Tag(sb, "Imprint", data.Imprint);
            // 地区 / 更新状态：非 ComicInfo 标准字段，自建标签。Kavita / Komga 读 XML 会忽略
            // 不认识的标签，所以写出去不影响入库；本程序回读时能拿回来。
            Tag(sb, "Region", data.Region);
            Tag(sb, "Status", data.Status);
            // 收藏完整度只存在 series.json（系列级手动事实），不写进包内 ComicInfo.xml
            Tag(sb, "Genre", data.Genre);
            Tag(sb, "Tags", data.Tags);
            Tag(sb, "Web", BuildWeb(data, opt.WebSep));
            Tag(sb, "PageCount", data.PageCount);
            Tag(sb, "LanguageISO", data.LanguageISO);
            Tag(sb, "Characters", data.Characters);
            Tag(sb, "Teams", data.Teams);
            Tag(sb, "Locations", data.Locations);
            Tag(sb, "ScanInformation", data.ScanInformation);
            Tag(sb, "StoryArc", data.StoryArc);
            Tag(sb, "StoryArcNumber", data.StoryArcNumber);
            Tag(sb, "SeriesGroup", data.SeriesGroup);
            // Manga 只认三个字面值：Yes / No / YesAndRightToLeft（Unknown 时不写，免得覆盖服务器判断）
            if (!string.IsNullOrEmpty(data.Manga) && data.Manga != "Unknown") Tag(sb, "Manga", data.Manga);
            Tag(sb, "AgeRating", data.AgeRating);
            Tag(sb, "Format", data.Format);
            Tag(sb, "GTIN", data.GTIN);
            Tag(sb, "AniListId", data.AniListId);
            Tag(sb, "BangumiId", data.BangumiId);
            Tag(sb, "MangaUpdatesId", data.MangaUpdatesId);
            Tag(sb, "MangaUpdatesSlug", data.MangaUpdatesSlug);
            Tag(sb, "MangaDexId", data.MangaDexId);
            Tag(sb, "KxxId", data.KxxId);
            Tag(sb, "KMOEName", data.KmoeName);
            Tag(sb, "VolumeUrl", data.VolumeUrl);
            Tag(sb, "MalId", data.MalId);
            Tag(sb, "MangaBakaId", data.MangaBakaId);
            Tag(sb, "HardcoverId", data.HardcoverId);
            Tag(sb, "ComicVineId", data.ComicVineId);
            Tag(sb, "MetronId", data.MetronId);
            Tag(sb, "ComicBookRoundupId", data.ComicBookRoundupId);
            /* 刮削时间戳：只由本程序在写入时打，用来判断「这个系列到底刮过没有」。
               为什么不看「有没有元数据」——转换出来的包也有 Series / Publisher，
               那是转换时写的，不代表刮过。这个标签只在真写入元数据时才会出现。
               没有外部 id 的系列（比如只刮到简介）也照样打，所以它比「有没有 id」更可靠。 */
            /* 多卷合一：这套书的属性，不是刮削结果。只在打开时写，免得每本标准书都多一行。
               服务器会忽略不认识的标签；本程序回读时靠它恢复开关（换系列/重启都还在）。 */
            if (Metadata.IsOn(data.MultiVolume)) Tag(sb, "MultiVolume", "true");
            /* 锁定同理：这套书的属性，只在锁着时写一行 */
            if (Metadata.IsOn(data.Locked)) Tag(sb, "Locked", "true");
            Tag(sb, "ScrapedAt", data.ScrapedAt);
            Tag(sb, "Notes", BuildNotes(data));

            sb.Append("</ComicInfo>");
            return sb.ToString();
        }

        /// <summary>
        /// Web 字段：主链接 + 各个外部库链接，用 opt.WebSep 拼（Kavita 要逗号、Komga 要空格，
        /// 见 MetaOptions.WebSep）。
        ///
        /// Kavita 的「外部元数据」不是从 Notes 读的 —— 它把 ComicInfo 的 &lt;Web&gt; 拆成
        /// WebLinks（有逗号按逗号拆、否则按空格拆），再用 ExternalIdParser 按
        /// `https://anilist.co/manga/` 这类前缀逐个提取 id。**但提 id 那一步只按逗号切**，
        /// 所以空格分隔时链接能显示、id 全空。写在备注里的链接它完全看不见。
        /// 系列级那几个 id 还要求库设置里开了「Inherit Web Links from first chapter」。
        /// </summary>
        static string BuildWeb(Metadata m, string sep)
        {
            var parts = new List<string>();
            // 外部库条目页在前（Bangumi 第一），再是各册自带的链接；
            // m.Web 里可能本来是好几条（读回来时用空格拼的），先摊平再按目标分隔符重拼，
            // 否则「a b,id1」这种混合格式在 Kavita 里会把 "a b" 当成一条链接
            foreach (var kv in ExternalLinks(m))
                if (!parts.Contains(kv.Value)) parts.Add(kv.Value);
            /* 库条目页只由 id 决定：用户把某个库的 id 删了，那条链接就该跟着消失。
               这里把「没有 id 支撑的库链接」丢掉 —— 否则删了 id 之后旧链接还赖在 <Web> 里，
               看上去像没删干净；而手动贴的站外链接（豆瓣、出版社页面…）照样保留。

               **但「没有 id 字段」不等于「用户删了 id」**：手填一条 bgm.tv 链接、
               或者老包里只写了链接没写 <BangumiId>，id 字段本来就是空的。
               以前一律按「删了」处理，写完打开对比就是「链接少了一条」。
               所以丢弃之前先从链接本身把 id 认回来（ScanExternalLinks）：
               认得出 = id 只是「没解析出来」，不是「被删掉」。 */
            var webLinks = SplitWebLinks(m.Web);
            var backfill = new Metadata();
            ScanExternalLinks(string.Join(" ", webLinks.ToArray()), backfill);
            var backfillLinks = ExternalLinks(backfill);
            foreach (var one in webLinks)
            {
                if (IsDbEntryLink(one) && !parts.Contains(one))
                {
                    bool known = false;
                    foreach (var kv in backfillLinks)
                        if (SameDbLink(kv.Value, one)) { known = true; break; }
                    if (!known) continue;      // 真的是没有 id 也没有对应链接可复原：老规矩，丢掉
                }
                if (!parts.Contains(one)) parts.Add(one);
            }
            return string.Join(string.IsNullOrEmpty(sep) ? " " : sep, parts.ToArray());
        }

        /// <summary>
        /// 两条链接是不是「同一个库的同一个条目」。
        /// 不能逐字比：KMOE 的域名是可配置的（用户配 kzo.moe，默认 kxx.moe），
        /// 同一条目写出来就是两个不同字符串 —— 逐字比会判成「不相干」再删掉。
        /// </summary>
        static bool SameDbLink(string a, string b)
        {
            var x = (a ?? "").Trim();
            var y = (b ?? "").Trim();
            if (x.Length == 0 || y.Length == 0) return false;
            if (string.Equals(x, y, StringComparison.OrdinalIgnoreCase)) return true;
            var ex = EntryKeyOf(x);
            return ex.Length > 0 && ex == EntryKeyOf(y);
        }

        /// <summary>「库 + 条目号」组成的键；认不出就返回空串。</summary>
        static string EntryKeyOf(string url)
        {
            if (string.IsNullOrEmpty(url)) return "";
            var m = Regex.Match(url, @"(?:bgm|bangumi)\.tv/subject/(\d+)", RegexOptions.IgnoreCase);
            if (m.Success) return "bangumi:" + m.Groups[1].Value;
            m = Regex.Match(url, @"mangadex\.org/title/([0-9a-fA-F\-]{36})", RegexOptions.IgnoreCase);
            if (m.Success) return "mangadex:" + m.Groups[1].Value.ToLowerInvariant();
            m = Regex.Match(url, @"mangaupdates\.com/series/([^/\s,?#]+)", RegexOptions.IgnoreCase);
            if (m.Success) return "mangaupdates:" + m.Groups[1].Value.ToLowerInvariant();
            m = Regex.Match(url, @"anilist\.co/manga/(\d+)", RegexOptions.IgnoreCase);
            if (m.Success) return "anilist:" + m.Groups[1].Value;
            m = Regex.Match(url, @"myanimelist\.net/manga/(\d+)", RegexOptions.IgnoreCase);
            if (m.Success) return "mal:" + m.Groups[1].Value;
            m = Regex.Match(url, @"mangabaka\.(?:org|dev)/manga/(\d+)", RegexOptions.IgnoreCase);
            if (m.Success) return "mangabaka:" + m.Groups[1].Value;
            m = Regex.Match(url, @"\.moe/c/([0-9A-Za-z]+)\.htm", RegexOptions.IgnoreCase);
            if (m.Success) return "kxx:" + m.Groups[1].Value.ToLowerInvariant();
            return "";
        }

        /// <summary>这条链接是不是某个外部库的条目页（由 id 生成，id 删了就不该留在 Web 里）。</summary>
        public static bool IsDbEntryLink(string url)
        {
            if (string.IsNullOrEmpty(url)) return false;
            if (IsExternalLink(url)) return true;
            foreach (var p in new[]
            {
                "bgm.tv/subject/", "bangumi.tv/subject/", "mangaupdates.com/series/",
                "mangadex.org/title/"
            })
                if (url.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            /* KMOE 的域名换过好几个（kzo / kxx / kzz / koz / kox.moe，用户配置里是哪个都有可能），
               按「*.moe/c/<id>.htm」认，不写死域名 —— 写死 kzo/kxx 时，用户配的是 kzz.moe，
               旧那条就认不出来，换了 id 也只会多一条、删不掉。 */
            return Regex.IsMatch(url, @"\.moe/c/[^/\s]+\.htm", RegexOptions.IgnoreCase);
        }

        /// <summary>
        /// 拆 &lt;Web&gt; 里的链接：逗号和空格都认（Kavita 写逗号、Komga 写空格，读的时候不挑）。
        /// </summary>
        public static List<string> SplitWebLinks(string text)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(text)) return list;
            foreach (var one in text.Split(new[] { ' ', ',', '，', ';', '；', '\t', '\r', '\n' },
                                           StringSplitOptions.RemoveEmptyEntries))
            {
                var link = one.Trim();
                if (link.Length > 0 && !list.Contains(link)) list.Add(link);
            }
            return list;
        }

        /// <summary>
        /// 磁盘上原文的 &lt;Web&gt; 和这次要写的 &lt;Web&gt; 是不是一模一样。
        ///
        /// 为什么单看「渲染结果」不够：链接分隔符改成逗号这类**格式**变化，
        /// 用同一个渲染器比新旧元数据是看不出来的（两边都渲染成逗号），
        /// 文件会被判成「没变化」直接跳过 —— 于是 Kavita 永远读不到外部 id。
        /// </summary>
        public static bool SameWebText(string rawXml, string newXml)
        {
            return string.Equals(WebValue(rawXml), WebValue(newXml), StringComparison.Ordinal);
        }

        static string WebValue(string xml)
        {
            if (string.IsNullOrEmpty(xml)) return "";
            var m = Regex.Match(xml, "<Web>(.*?)</Web>", RegexOptions.Singleline);
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }

        /// <summary>
        /// Notes 里带上刮削来源与外部库链接：
        /// 一来日后对不上时能一眼看出数据是哪来的，二来别的工具（以及我们自己回读）能认。
        /// 注意：Kavita 不看这里，它只看 &lt;Web&gt;（见 BuildWeb）。
        /// </summary>
        static string BuildNotes(Metadata m)
        {
            var parts = new List<string>();
            var body = string.IsNullOrEmpty(m.Notes) ? "" : StripProgramTail(m.Notes, out _, out _, out _);
            if (body.Length > 0) parts.Add(body);
            if (!string.IsNullOrEmpty(m.SourceName) && !string.IsNullOrEmpty(m.SourceId))
                parts.Add("Source: " + m.SourceName + " #" + m.SourceId);
            else if (!string.IsNullOrEmpty(m.SourceName))
                parts.Add("Source: " + m.SourceName);

            var links = ExternalLinks(m);
            /* 来源页地址如果就是下面那条外部库链接，就不要再单独列一遍 ——
               以前写完是「Source: Bangumi | https://bgm.tv/subject/1 | Bangumi: https://bgm.tv/subject/1」，
               同一串地址在备注里出现两次。 */
            var src = (m.SourceUrl ?? "").Trim();
            if (src.Length > 0)
            {
                bool dup = false;
                foreach (var kv in links)
                    if (string.Equals(kv.Value, src, StringComparison.OrdinalIgnoreCase)) { dup = true; break; }
                if (!dup) parts.Add(src);
            }

            foreach (var kv in links)
            {
                var line = kv.Key + ": " + kv.Value;
                if (parts.Contains(line)) continue;
                /* 同一个库已经有了一条（可能是用户自己写的、也可能上一轮留下的写法不同），
                   就不再追加 —— 否则同一份备注里会出现两行 Bangumi。 */
                bool dup = false;
                foreach (var one in parts)
                {
                    if (one.StartsWith(kv.Key + ":", StringComparison.OrdinalIgnoreCase)) { dup = true; break; }
                    /* KMOE 以前写作 Kxx.Moe：老包里那行还在（又没落在末尾、没被剥掉）时
                       别再补一条新的，否则同一份备注里同一个库出现两次 */
                    if (kv.Key == "KMOE" && one.StartsWith("Kxx.Moe:", StringComparison.OrdinalIgnoreCase))
                    { dup = true; break; }
                }
                if (!dup) parts.Add(line);
            }
            return string.Join(" | ", parts.ToArray());
        }

        /// <summary>
        /// 外部数据库 id → 链接。Notes 的尾巴、以及「补 id」都靠这一份映射，
        /// 免得链接格式在两处各写一遍、以后改了一处漏一处。
        /// </summary>
        public static List<KeyValuePair<string, string>> ExternalLinks(Metadata m)
        {
            var list = new List<KeyValuePair<string, string>>();
            if (m == null) return list;
            /* Bangumi 排第一：它是主库，系列链接里第一条就该是它 ——
               Kavita 的「External Metadata」和界面上点开系列看到的第一条都吃这个顺序。 */
            AddLink(list, "Bangumi", m.BangumiId, MetaSources.WebBase + "/subject/");
            /* 带 slug 才是站上的规范地址；没抓到 slug 时退回只有短码的形式（会 301 过去） */
            if (!string.IsNullOrEmpty((m.MangaUpdatesId ?? "").Trim()))
            {
                var mu = "https://www.mangaupdates.com/series/" + m.MangaUpdatesId.Trim();
                var slug = (m.MangaUpdatesSlug ?? "").Trim().Trim('/');
                if (slug.Length > 0) mu += "/" + slug;
                list.Add(new KeyValuePair<string, string>("MangaUpdates", mu));
            }
            AddLink(list, "MangaDex", m.MangaDexId, "https://mangadex.org/title/");
            if (!string.IsNullOrEmpty((m.KxxId ?? "").Trim()))
                list.Add(new KeyValuePair<string, string>("KMOE",
                          MetaSources.KxxBase + "/c/" + m.KxxId.Trim() + ".htm"));
            AddLink(list, "AniList", m.AniListId, "https://anilist.co/manga/");
            AddLink(list, "MAL", m.MalId, "https://myanimelist.net/manga/");
            AddLink(list, "MangaBaka", m.MangaBakaId, "https://mangabaka.org/manga/");
            AddLink(list, "Hardcover", m.HardcoverId, "https://hardcover.app/books/");
            // ComicVine 的链接格式是 .../volume/4050-<id>，有人会把 4050- 一起填进来，去掉再说
            AddLink(list, "ComicVine", DigitsOf(m.ComicVineId), "https://comicvine.gamespot.com/volume/4050-");
            AddLink(list, "Metron", m.MetronId, "https://metron.cloud/series/");
            AddLink(list, "Comic Book Roundup", m.ComicBookRoundupId, "https://comicbookroundup.com/");
            return list;
        }

        /// <summary>取 id 里最后一段数字（"4050-123" → "123"）。</summary>
        static string DigitsOf(string raw)
        {
            var s = (raw ?? "").Trim();
            if (s.Length == 0) return "";
            int dash = s.LastIndexOf('-');
            if (dash >= 0) s = s.Substring(dash + 1);
            return Regex.Replace(s, "[^0-9]", "");
        }

        static void AddLink(List<KeyValuePair<string, string>> list, string name, string id, string prefix)
        {
            if (string.IsNullOrEmpty(id)) return;
            list.Add(new KeyValuePair<string, string>(name, prefix + id));
        }

        /// <summary>这个 URL 是不是我们写进 Web 的外部库链接（读回时要挑出来，别当主链接）。</summary>
        static bool IsExternalLink(string url)
        {
            if (string.IsNullOrEmpty(url)) return false;
            foreach (var p in new[]
            {
                "https://anilist.co/manga/", "https://myanimelist.net/manga/",
                "https://mangabaka.org/", "https://hardcover.app/",
                "https://comicvine.gamespot.com/", "https://metron.cloud/",
                "https://comicbookroundup.com/"
            })
                if (url.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>外部 id 的字段名 → 取值器：解析、补写、回读三处共用。</summary>
        public static readonly string[] ExternalIdFields =
        {
            "BangumiId", "MangaUpdatesId", "MangaDexId", "KxxId",
            "AniListId", "MalId", "MangaBakaId", "HardcoverId",
            "ComicVineId", "MetronId", "ComicBookRoundupId"
        };

        /// <summary>从一段自由文本（旧版只写在 Notes 里的链接）里认出外部 id。</summary>
        public static void ScanExternalLinks(string text, Metadata m)
        {
            if (string.IsNullOrEmpty(text) || m == null) return;
            Grab(text, @"bgm\.tv/subject/(\d+)", ref m.BangumiId);
            Grab(text, @"mangaupdates\.com/series/([^/\s""'<>,]+)", ref m.MangaUpdatesId);
            Grab(text, @"mangaupdates\.com/series/[^/\s""'<>,]+/([^/\s""'<>,?#]+)", ref m.MangaUpdatesSlug);
            Grab(text, @"mangadex\.org/title/([0-9a-fA-F\-]{36})", ref m.MangaDexId);
            /* 条目 id 不一定是纯数字：实测 `/c/6179bf.htm`（十六进制短码）就有。
               这里原来只认 `\d+`，于是这类链接读回来 KxxId 永远是空 ——
               接着 BuildWeb 的「库链接只由 id 决定」把它当成没有 id 支撑的残链删掉，
               表现就是「写入之后这条链接丢了」。域名同理不能写死 kzo|kxx：
               用户配的可能是 kzz.moe / koz.moe。 */
            Grab(text, @"[a-z0-9-]+\.moe/c/([0-9A-Za-z]+)\.htm", ref m.KxxId);
            Grab(text, @"anilist\.co/manga/(\d+)", ref m.AniListId);
            Grab(text, @"myanimelist\.net/manga/(\d+)", ref m.MalId);
            Grab(text, @"mangabaka\.(?:org|dev)/manga/(\d+)", ref m.MangaBakaId);
            Grab(text, @"hardcover\.app/books/([A-Za-z0-9\-_]+)", ref m.HardcoverId);
            Grab(text, @"comicvine\.gamespot\.com/(?:volume|series)/4050-(\d+)", ref m.ComicVineId);
            Grab(text, @"metron\.cloud/series/(\d+)", ref m.MetronId);
            Grab(text, @"comicbookroundup\.com/([A-Za-z0-9\-_/]+)", ref m.ComicBookRoundupId);
        }

        static void Grab(string text, string pattern, ref string field)
        {
            if (!string.IsNullOrEmpty(field)) return;
            var hit = Regex.Match(text, pattern, RegexOptions.IgnoreCase);
            if (hit.Success) field = hit.Groups[1].Value.Trim('/');
        }

        /// <summary>
        /// 把「备注」拆成「用户写的部分」和「程序追加的来源尾巴」。
        ///
        /// 为什么必须有这一步：Notes 是个纯文本字段，写出去是
        /// `原作：xxx | Source: Bangumi #6151 | https://bgm.tv/subject/6151`，
        /// 读回来如果整串当成 Notes，下次再写就会在后面再接一遍 Source —— 于是
        /// 「重新刮削同一个条目，备注却变了」。拆开以后，重复写入是幂等的。
        /// </summary>
        public static void SplitNotes(string notes, out string body, out string sourceName,
                                      out string sourceId, out string sourceUrl)
        {
            body = StripProgramTail(notes, out sourceName, out sourceId, out sourceUrl);
        }

        /// <summary>程序写进备注里的外部库链接行，形如 `Bangumi: https://bgm.tv/subject/1`。</summary>
        static readonly string[] LinkLabels =
        {
            "Bangumi", "MangaUpdates", "MangaDex", "KMOE", "Kxx.Moe", "AniList", "MAL",
            "MangaBaka", "Hardcover", "ComicVine", "Metron", "Comic Book Roundup"
        };

        static bool IsLinkLine(string seg)
        {
            foreach (var name in LinkLabels)
            {
                if (!seg.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase)) continue;
                var rest = seg.Substring(name.Length + 1).Trim();
                if (rest.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>一条裸 URL，且指向我们写的那几个外部库（用户自己贴的别的网址不动）。</summary>
        static bool IsBareDbUrl(string seg)
        {
            if (!seg.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return false;
            if (seg.IndexOf(' ') > 0) return false;
            foreach (var host in new[]
            {
                "bgm.tv/", "mangaupdates.com/", "mangadex.org/", "kzo.moe/", "kxx.moe/",
                "anilist.co/", "myanimelist.net/", "mangabaka.org/", "mangabaka.dev/",
                "hardcover.app/", "comicvine.gamespot.com/", "metron.cloud/", "comicbookroundup.com/"
            })
                if (seg.IndexOf(host, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        /// <summary>
        /// 从备注末尾剥掉程序追加的那几段，返回用户自己写的内容。
        ///
        /// 以前只认 `Source:` 这个标记，可「来源名」为空时 BuildNotes 根本不写那一行 ——
        /// 于是整串被当成用户备注，下次写入再接一遍，实测备注长成
        /// `Bangumi: … | Kxx.Moe: … | Bangumi: … | Kxx.Moe: …`，刮一次多一行。
        /// 现在按「尾巴的形状」认：外部库链接行、指向外部库的裸链接、Source 行，
        /// 从末尾连续剥，碰到用户自己的文字就停。
        /// </summary>
        static string StripProgramTail(string notes, out string sourceName,
                                       out string sourceId, out string sourceUrl)
        {
            sourceName = ""; sourceId = ""; sourceUrl = "";
            var parts = (notes ?? "").Split(new[] { " | " }, StringSplitOptions.None);

            int end = parts.Length;
            while (end > 0)
            {
                var seg = parts[end - 1].Trim();
                if (seg.Length == 0) { end--; continue; }                      // 「 | 」留下空段
                if (seg.StartsWith("Source:", StringComparison.OrdinalIgnoreCase)) break;
                if (IsLinkLine(seg) || IsBareDbUrl(seg)) { end--; continue; }
                break;
            }

            if (end > 0)
            {
                var seg = parts[end - 1].Trim();
                if (seg.StartsWith("Source:", StringComparison.OrdinalIgnoreCase))
                {
                    var rest = seg.Substring("Source:".Length).Trim();
                    int hash = rest.LastIndexOf('#');
                    if (hash > 0)
                    {
                        sourceName = rest.Substring(0, hash).Trim();
                        sourceId = rest.Substring(hash + 1).Trim();
                    }
                    else sourceName = rest;
                    end--;
                }
            }

            /* sourceUrl 取被剥掉那一段里的第一条链接（BuildNotes 里 Source 后面紧跟的就是它） */
            for (int i = end; i < parts.Length; i++)
            {
                var seg = parts[i].Trim();
                if (seg.StartsWith("http", StringComparison.OrdinalIgnoreCase)) { sourceUrl = seg; break; }
            }

            var keep = new List<string>();
            for (int i = 0; i < end; i++) keep.Add(parts[i]);
            return string.Join(" | ", keep.ToArray()).Trim();
        }

        static void Tag(StringBuilder sb, string name, string value)
        {
            if (string.IsNullOrEmpty(value) || Metadata.IsPlaceholderValue(value)) return;
            var v = Clean(value);
            if (v.Length == 0) return;
            sb.Append("  <").Append(name).Append(">").Append(v)
              .Append("</").Append(name).Append(">\n");
        }

        static string Clean(string s)
        {
            s = InvalidXmlChar.Replace(s, "");
            // XML 解析器读回来时会把 CRLF 折成 LF：写的时候不折，同一段文本
            // 写进去再读出来就少一个字符，「对比」会把它当成改过（简介最常撞上）。
            s = s.Replace("\r\n", "\n").Replace('\r', '\n');
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Trim();
        }

        // ------------------------------------------------------------ 读
        /// <summary>读压缩包里的 ComicInfo.xml；没有就返回 null。任何解析错误都当「没有」，不阻断转换。</summary>
        public static Metadata ReadFromArchive(ZipArchive zip)
        {
            if (zip == null) return null;
            ZipArchiveEntry entry = null;
            foreach (var e in zip.Entries)
            {
                // 必须在根目录：两个服务器都只认根目录下的 ComicInfo.xml
                if (e.FullName.IndexOf('/') >= 0) continue;
                if (string.Equals(e.FullName, EntryName, StringComparison.OrdinalIgnoreCase)) { entry = e; break; }
            }
            if (entry == null) return null;

            try
            {
                string text;
                using (var s = entry.Open())
                using (var r = new StreamReader(s, Encoding.UTF8, true))
                    text = r.ReadToEnd();
                return Parse(text);
            }
            catch { return null; }
        }

        /// <summary>
        /// 只补外部数据库 id（以及 Notes 里的链接），其余字段一个都不动。
        /// 「获取额外数据库 id」走这里：整份重写会把用户手改过的字段一起盖掉。
        /// </summary>
        public static bool PatchExternalIds(string path, Metadata ids, string webSep,
                                            out bool changed, out string err)
        {
            changed = false; err = "";
            try
            {
                string raw;
                using (var fs = File.OpenRead(path))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
                    raw = ReadRawFromArchive(zip);
                if (string.IsNullOrEmpty(raw)) { err = "包内没有 ComicInfo.xml"; return false; }

                XDocument doc;
                // PreserveWhitespace：只补几个标签，不想把整份 XML 重排一遍，
                // 那样 diff 起来满屏都是白的
                try { doc = XDocument.Parse(raw, LoadOptions.PreserveWhitespace); }
                catch (Exception ex) { err = "现有 XML 解析不了：" + ex.Message; return false; }
                var root = doc.Root;
                if (root == null) { err = "现有 XML 没有根元素"; return false; }

                var pairs = new[]
                {
                    new KeyValuePair<string, string>("AniListId", ids.AniListId),
                    new KeyValuePair<string, string>("MalId", ids.MalId),
                    new KeyValuePair<string, string>("MangaBakaId", ids.MangaBakaId),
                    new KeyValuePair<string, string>("HardcoverId", ids.HardcoverId),
                    new KeyValuePair<string, string>("ComicVineId", ids.ComicVineId),
                    new KeyValuePair<string, string>("MetronId", ids.MetronId),
                    new KeyValuePair<string, string>("ComicBookRoundupId", ids.ComicBookRoundupId)
                };
                foreach (var kv in pairs)
                {
                    if (string.IsNullOrEmpty(kv.Value)) continue;
                    var e = root.Element(kv.Key);
                    if (e == null) { root.Add(new XElement(kv.Key, kv.Value)); changed = true; }
                    else if ((e.Value ?? "").Trim() != kv.Value) { e.Value = kv.Value; changed = true; }
                }

                // 链接也补进备注：Kavita 的「外部元数据」是从链接里认 id 的
                var links = ExternalLinks(ids);
                if (links.Count > 0)
                {
                    // 1) Web —— Kavita 真正读的地方。整条按目标服务器的分隔符重排：
                    //    旧文件可能是空格分隔的（那种 Kavita 的 ExtractId 认不出 id），
                    //    这次修补顺手规范成逗号，不用等下一次整组重写。
                    var web = root.Element("Web");
                    var webText = web == null ? "" : (web.Value ?? "");
                    var have = SplitWebLinks(webText);
                    foreach (var kv in links)
                        if (!have.Exists(x => string.Equals(x, kv.Value, StringComparison.OrdinalIgnoreCase)))
                            have.Add(kv.Value);
                    var mergedWeb = string.Join(string.IsNullOrEmpty(webSep) ? " " : webSep, have.ToArray());
                    if (mergedWeb.Length > 0 && !string.Equals(mergedWeb, webText.Trim(), StringComparison.Ordinal))
                    {
                        if (web == null) root.Add(new XElement("Web", mergedWeb));
                        else web.Value = mergedWeb;
                        changed = true;
                    }

                    // 2) Notes —— 给人看、给别的工具看的留痕
                    var notes = root.Element("Notes");
                    var text = notes == null ? "" : (notes.Value ?? "");
                    var add = new List<string>();
                    foreach (var kv in links)
                        if (text.IndexOf(kv.Value, StringComparison.OrdinalIgnoreCase) < 0)
                            add.Add(kv.Key + ": " + kv.Value);
                    if (add.Count > 0)
                    {
                        var merged = (text.Trim().Length == 0 ? "" : text.TrimEnd() + " | ")
                                   + string.Join(" | ", add.ToArray());
                        if (notes == null) root.Add(new XElement("Notes", merged));
                        else notes.Value = merged;
                        changed = true;
                    }
                }

                if (!changed) return true;          // 已经是这个值，别去动文件的 mtime
                ReplaceXml(path, Serialize(doc));
                return true;
            }
            catch (Exception ex) { err = ex.Message; return false; }
        }

        static byte[] Serialize(XDocument doc)
        {
            var ms = new MemoryStream();
            var settings = new XmlWriterSettings
            {
                Encoding = new UTF8Encoding(false),
                OmitXmlDeclaration = false,
                Indent = false
            };
            using (var w = XmlWriter.Create(ms, settings)) doc.Save(w);
            return ms.ToArray();
        }

        /// <summary>换掉包内的 ComicInfo.xml，其余条目按原压缩方式原样搬运。</summary>
        static void ReplaceXml(string path, byte[] xmlBytes)
        {
            var tmp = path + ".tmp";
            if (File.Exists(tmp)) File.Delete(tmp);
            try
            {
                using (var srcFs = File.OpenRead(path))
                using (var src = new ZipArchive(srcFs, ZipArchiveMode.Read))
                using (var dstFs = File.Create(tmp))
                using (var dst = new ZipArchive(dstFs, ZipArchiveMode.Create))
                {
                    foreach (var e in src.Entries)
                    {
                        if (e.FullName.IndexOf('/') < 0 &&
                            string.Equals(e.FullName, EntryName, StringComparison.OrdinalIgnoreCase)) continue;
                        var level = e.CompressedLength < e.Length
                            ? CompressionLevel.Optimal : CompressionLevel.NoCompression;
                        var ne = dst.CreateEntry(e.FullName, level);
                        try { ne.LastWriteTime = e.LastWriteTime; } catch { }
                        using (var os = ne.Open())
                        using (var ins = e.Open())
                            ins.CopyTo(os);
                    }
                    var ci = dst.CreateEntry(EntryName, CompressionLevel.Optimal);
                    using (var os = ci.Open()) os.Write(xmlBytes, 0, xmlBytes.Length);
                }
                Core.CommitArchive(tmp, path);
            }
            finally { Core.RemoveTemp(tmp); }
        }

        /// <summary>原样读出包内 XML 的文本（不解析），用于写入前的留档。</summary>
        public static string ReadRawFromArchive(ZipArchive zip)
        {
            if (zip == null) return "";
            foreach (var e in zip.Entries)
            {
                if (e.FullName.IndexOf('/') >= 0) continue;
                if (!string.Equals(e.FullName, EntryName, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    using (var s = e.Open())
                    using (var r = new StreamReader(s, Encoding.UTF8, true))
                        return r.ReadToEnd();
                }
                catch { return ""; }
            }
            return "";
        }

        /// <summary>
        /// 把旧 XML 全文以注释附在新 XML 后面。
        /// 重复写入不会累积：先剥掉上一次的留档块（标记固定），再追加本次的。
        /// XML 注释里不允许出现「--」，逐行把双横线拆开，避免整份 XML 变成非法。
        /// </summary>
        public static string KeepOriginal(string xml, string oldRaw, bool retainsOldComments = false)
        {
            if (string.IsNullOrEmpty(xml)) return xml;
            if (string.IsNullOrEmpty(oldRaw) || oldRaw.Trim().Length == 0) return xml;

            // 旧文件里已经有留档块（上一次写入留下的）——原样带过来。
            // 这样反复写入始终保留「最初那一版」，而不是滚雪球一样一层层叠注释；
            // 「上一次」的完整文件另有 .bak 兜着。
            var old = ExistingBlock(oldRaw);
            if (old != null) return retainsOldComments ? xml : xml.TrimEnd() + "\r\n" + old + "\r\n";

            var body = oldRaw.Trim().Replace("--", "- -");

            var sb = new StringBuilder();
            sb.Append(xml.TrimEnd());
            sb.Append("\r\n<!-- ===== 写入前留档（ComicManager ").Append(Brand.Version)
              .Append(" / ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm")).Append("）=====\r\n");
            sb.Append("     以下为本次覆盖前的完整 ComicInfo，仅作留档用，解析时会忽略：\r\n");
            foreach (var line in body.Replace("\r\n", "\n").Split('\n'))
                sb.Append("     ").Append(line).Append("\r\n");
            sb.Append("===== 留档结束 ===== -->\r\n");
            return sb.ToString();
        }

        static readonly Regex BlockRe =
            new Regex(@"<!--\s*=+\s*写入前留档[\s\S]*?留档结束\s*=+\s*-->", RegexOptions.Compiled);

        /// <summary>
        /// 从留档注释里把原始 XML 抠出来（「回归原始」用）。
        /// 留档时把 "--" 写成了 "- -"，这里换回去，否则还原出来的注释会缺字符。
        /// </summary>
        public static string ExtractOriginal(string archiveXml)
        {
            var blk = ExistingBlock(archiveXml);
            if (blk == null) return "";

            // 留档正文在两行标记之间，原始 XML 不一定有声明。
            var start = blk.IndexOf('\n');
            if (start >= 0) start = blk.IndexOf('\n', start + 1);
            var end = blk.LastIndexOf("===== 留档结束", StringComparison.Ordinal);
            if (start < 0 || end <= start) return "";
            var body = blk.Substring(start + 1, end - start - 1);
            var lines = body.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                // 去掉留档时加的 5 个空格缩进
                int k = 0;
                while (k < lines[i].Length && k < 5 && lines[i][k] == ' ') k++;
                lines[i] = lines[i].Substring(k);
            }
            return string.Join("\n", lines).Replace("- -", "--").Trim();
        }

        static string ExistingBlock(string raw)
        {
            var m = BlockRe.Match(raw ?? "");
            return m.Success ? m.Value : null;
        }

        public static Metadata ReadFromCbz(string path)
        {
            try
            {
                using (var fs = File.OpenRead(path))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
                    return ReadFromArchive(zip);
            }
            catch { return null; }
        }

        public static Metadata Parse(string xml)
        {
            if (string.IsNullOrEmpty(xml)) return null;
            XDocument doc;
            try { doc = XDocument.Parse(xml); }
            catch { return null; }

            var root = doc.Root;
            if (root == null) return null;

            var m = new Metadata();
            foreach (var e in root.Elements())
            {
                var v = (e.Value ?? "").Trim();
                if (v.Length == 0) continue;
                switch (e.Name.LocalName)
                {
                    case "Series": m.Series = v; break;
                    case "SeriesSort": m.SeriesSort = v; break;
                    case "LocalizedSeries": m.LocalizedSeries = v; break;
                    case "SeriesChinese": case "ChineseSeries": m.SeriesChinese = v; break;
                    case "SeriesOriginal": case "OriginalSeries": m.SeriesOriginal = v; break;
                    case "SeriesEnglish": case "EnglishSeries": m.SeriesEnglish = v; break;
                    case "SeriesRomaji": m.SeriesRomaji = v; break;
                    case "Volume": m.Volume = v; break;
                    case "Number": m.Number = v; break;
                    case "Count": m.Count = v; break;
                    case "Title": m.Title = v; break;
                    case "Summary": m.Summary = v; break;
                    case "Year": m.Year = v; break;
                    case "Month": m.Month = v; break;
                    case "Day": m.Day = v; break;
                    case "PageCount": m.PageCount = v; break;
                    case "Publisher": m.Publisher = v; break;
                    case "Imprint": m.Imprint = Metadata.IsPlaceholderValue(v) ? "" : v; break;
                    case "Region": m.Region = v; break;
                    case "Status": m.Status = v; break;
                    case "Writer": m.Writer = v; break;
                    case "Penciller": m.Penciller = v; break;
                    case "Inker": m.Inker = v; break;
                    case "Colorist": m.Colorist = v; break;
                    case "Letterer": m.Letterer = v; break;
                    case "CoverArtist": m.CoverArtist = v; break;
                    case "Editor": m.Editor = v; break;
                    case "Translator": m.Translator = v; break;
                    case "Genre": m.Genre = v; break;
                    case "Tags": m.Tags = v; break;
                    case "Web":
                        {
                            // Web 里混着主链接和外部库链接（空格 / 逗号分隔）。外部链接还原成 id 字段，
                            // m.Web 只留主链接 —— 否则下次渲染会把外部链接再拼一遍，越接越长。
                            var keep = new List<string>();
                            foreach (var link in SplitWebLinks(v))
                            {
                                ScanExternalLinks(link, m);
                                if (!IsExternalLink(link)) keep.Add(link);
                            }
                            m.Web = string.Join(" ", keep.ToArray());
                            break;
                        }
                    case "LanguageISO": m.LanguageISO = v; break;
                    case "Characters": m.Characters = v; break;
                    case "Teams": m.Teams = v; break;
                    case "Locations": m.Locations = v; break;
                    case "ScanInformation": m.ScanInformation = v; break;
                    case "StoryArc": m.StoryArc = v; break;
                    case "StoryArcNumber": m.StoryArcNumber = v; break;
                    case "SeriesGroup": m.SeriesGroup = v; break;
                    // 标准字段名是 AlternateSeries / AlternateNumber（Anansi v2.1）。
                    // Kavita 的文档表格里写成了 AlternativeSeries / AlternativeCount，
                    // 有些工具照着那个表写，所以两种拼写都认。
                    case "AlternateSeries": case "AlternativeSeries": m.AlternateSeries = v; break;
                    case "AlternateNumber": case "AlternativeNumber": case "AlternativeCount":
                        m.AlternateNumber = v; break;
                    case "Manga": m.Manga = v; break;
                    case "AgeRating": m.AgeRating = v; break;
                    case "Format": m.Format = v; break;
                    case "GTIN": m.GTIN = v; break;
                    case "AniListId": m.AniListId = v; break;
                    case "BangumiId": m.BangumiId = v; break;
                    case "MangaUpdatesId": m.MangaUpdatesId = v; break;
                    case "MangaUpdatesSlug": m.MangaUpdatesSlug = v; break;
                    case "MangaDexId": m.MangaDexId = v; break;
                    case "KxxId": m.KxxId = v; break;
                    case "KMOEName": case "KmoéName": case "KmoeName": m.KmoeName = v; break;
                    case "VolumeUrl": m.VolumeUrl = v; break;
                    case "MultiVolume": m.MultiVolume = Metadata.IsOn(v) ? "true" : ""; break;
                    case "Locked": m.Locked = Metadata.IsOn(v) ? "true" : ""; break;
                    case "ScrapedAt": m.ScrapedAt = v; break;
                    case "MalId": case "MALId": m.MalId = v; break;
                    case "MangaBakaId": m.MangaBakaId = v; break;
                    case "HardcoverId": m.HardcoverId = v; break;
                    case "ComicVineId": m.ComicVineId = v; break;
                    case "MetronId": m.MetronId = v; break;
                    case "ComicBookRoundupId": m.ComicBookRoundupId = v; break;
                    case "Notes":
                        {
                            // 备注里混着程序追加的「Source: 来源 #id | URL」与外部库链接，
                            // 拆出来还原成结构化字段，这样再写一遍时不会把尾巴越堆越长
                            string body, sn, sid, url;
                            SplitNotes(v, out body, out sn, out sid, out url);
                            m.Notes = body;
                            if (sn.Length > 0) m.SourceName = sn;
                            if (sid.Length > 0) m.SourceId = sid;
                            if (url.Length > 0) m.SourceUrl = url;
                            // 旧版只把 AniList / MAL 链接写在备注里，没有独立标签：
                            // 从原文里再认一遍，才不会因为「拆尾巴」把它们丢掉
                            ScanExternalLinks(v, m);
                            break;
                        }
                }
            }

            // 老文件只有 LocalizedSeries（当时存的是原名），没有三个新标签：
            // 带假名的当原名、不带的当中文名，免得重写一次就把另一个名字弄丢。
            if (!string.IsNullOrEmpty(m.LocalizedSeries) && m.LocalizedSeries != m.Series)
            {
                if (HasKana(m.LocalizedSeries))
                {
                    if (m.SeriesOriginal.Length == 0) m.SeriesOriginal = m.LocalizedSeries;
                }
                else if (m.SeriesChinese.Length == 0) m.SeriesChinese = m.LocalizedSeries;
            }
            return m;
        }

        static bool HasKana(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (var c in s)
                if ((c >= '\u3041' && c <= '\u309f') || (c >= '\u30a1' && c <= '\u30fa')) return true;
            return false;
        }
    }

    /// <summary>
    /// 系列级侧车文件，放系列目录根部。
    /// Kavita Custom（kavita 档）写 Custom 侧车格式：简介 / 状态 / 年份 / 语言 / 分级 /
    /// 出版社 / 链接 / 总卷数 / 类型 / 标签 / 人物 12 类字段，Kavita 侧优先级高于 ComicInfo；
    /// 其余档位（Komga 等）写 Mylar 的 series.json 老格式。
    /// </summary>
    public static class SeriesJson
    {
        public const string FileName = "series.json";

        public static string Build(Metadata m, int totalIssues)
        {
            return Build(m, totalIssues, "both");
        }

        /// <param name="target">kavitacustom = Kavita Custom（Custom 侧车格式）；其余写 Komga 的 Mylar 格式（原版 Kavita 不读它，无害）。</param>
        public static string Build(Metadata m, int totalIssues, string target)
        {
            if (target == "kavitacustom") return BuildCustom(m, totalIssues);

            var o = new Dictionary<string, object>
            {
                // volume 固定写 1：Komga 在 volume != 1 时会把年份拼进系列名（「航海王 (1997)」）
                {"volume", 1},
                {"name", m.Series ?? ""},
                {"publisher", m.Publisher ?? ""},
                {"status", Status(m)},
                {"description_text", StripHtml(m.Summary)},
                {"description_formatted", ""},
                {"age_rating", m.AgeRating ?? ""},
                {"total_issues", totalIssues},
                {"year", ParseYear(m.Year)}
            };
            if (!string.IsNullOrEmpty(m.SeriesSort)) o["name_sort"] = m.SeriesSort;
            // Komga 会忽略不认识的键；留着只为我们自己下次读取（按 id 直接抓）
            var ids = ExternalIdsObject(m);
            if (ids.Count > 0) o["externalIds"] = ids;
            // KMOE 站名：Komga 不认这个键，留着只给我们自己读回（搜索时优先用它）
            Put(o, "kmoeName", m.KmoeName);
            if (Metadata.IsOn(m.MultiVolume)) Put(o, "multiVolume", "true");
            if (Metadata.IsOn(m.Locked)) Put(o, "locked", "true");
            Put(o, "completeness", Metadata.NormalizeCompleteness(m.Completeness));
            WriteCoverInfo(o, m);
            return MiniJson.Serialize(o);
        }

        // ------------------------------------------------------ Kavita Custom 侧车格式
        //
        // 键名与 Kavita.Services.Scanner.SeriesJsonSidecar 一一对应（大小写不敏感、
        // 允许注释和尾逗号）。空字段直接不写：侧车的优先级高于 ComicInfo，
        // 写一堆空串反而会把 Kavita 自己从文件名 / ComicInfo 推出来的值顶掉。

        static string BuildCustom(Metadata m, int totalIssues)
        {
            var o = new Dictionary<string, object>();

            // name 故意不写：改名会让 Kavita 在重扫时把同一系列拆成两个（见侧车解析端注释）
            Put(o, "sortName", m.SeriesSort);
            // 本地化名 = 中文译名；显示名本来就是中文时写同值也无害
            var localized = FirstNonEmpty(m.SeriesChinese, m.LocalizedSeries);
            Put(o, "localizedName", localized);
            Put(o, "summary", StripHtml(m.Summary));
            Put(o, "status", StatusCustom(m, totalIssues));
            var year = ParseYear(m.Year);
            if (year > 0) o["releaseYear"] = year;
            Put(o, "language", m.LanguageISO);
            Put(o, "ageRating", m.AgeRating);
            Put(o, "publisher", m.Publisher);

            var links = WebLinks(m);
            if (links.Count > 0) o["webLinks"] = links;

            // 外部 id 单独留一份：ComicInfo 里的标签只在包内，系列一旦被移动/重打包就丢；
            // 而「按 id 直接抓」恰恰是最需要跨次生效的东西（标题搜不到时只能靠它）。
            var ids = ExternalIdsObject(m);
            if (ids.Count > 0) o["externalIds"] = ids;

            // KMOE 站名（原名）：目录名为了合法会被改成下划线，原名只在这里还留着；
            // 刮削时会优先拿它去搜 KMOE
            Put(o, "kmoeName", m.KmoeName);

            // 多卷合一：Kavita 不认这个键，留着只给我们自己读回（换系列/重扫以后开关还在）
            if (Metadata.IsOn(m.MultiVolume)) Put(o, "multiVolume", "true");
            if (Metadata.IsOn(m.Locked)) Put(o, "locked", "true");
            // 收藏完整度：Kavita 不认这个键，留给本程序回读并在系列列表显示缺失标签
            Put(o, "completeness", Metadata.NormalizeCompleteness(m.Completeness));

            // 封面下载链接：Kavita 不认这些键，留着给「重新下载封面」按当前语言/尺寸设置取用
            WriteCoverInfo(o, m);

            var total = TotalBooks(m, totalIssues);
            if (total > 0) o["totalBookCount"] = total;

            var genres = SplitList(m.Genre);
            if (genres.Count > 0) o["genres"] = genres;
            var tags = SplitList(m.Tags);
            if (tags.Count > 0) o["tags"] = tags;

            // 合集 / 书单：沿用 ComicInfo 的字段名 SeriesGroup，逗号 / 顿号拆成数组
            //（与 genres / tags 同风格；空值不写）
            var groups = SplitList(m.SeriesGroup);
            if (groups.Count > 0) o["seriesGroup"] = groups;

            var people = People(m);
            if (people.Count > 0) o["people"] = people;

            return MiniJson.Serialize(o);
        }

        /// <summary>非空才写：Custom 侧车优先级高于 ComicInfo，空值不写免得顶掉 Kavita 自己推的值。</summary>
        static void Put(Dictionary<string, object> o, string key, string value)
        {
            if (!string.IsNullOrWhiteSpace(value)) o[key] = value.Trim();
        }

        /// <summary>把封面的下载链接（当前选中的那条 + 各语言候选）写进系列元数据。</summary>
        static void WriteCoverInfo(Dictionary<string, object> o, Metadata m)
        {
            if (m == null) return;
            Put(o, "coverUrl", m.CoverUrl);
            Put(o, "coverUrlZh", m.CoverUrlZh);
            Put(o, "coverUrlOriginal", m.CoverUrlOriginal);
            Put(o, "coverUrls", m.CoverUrls);
        }

        /// <summary>
        /// 只更新 series.json 里的封面链接（封面按钮换链接时用），其余键原样保留。
        /// </summary>
        public static void SaveCoverUrl(string seriesDir, string url, Metadata meta = null)
        {
            if (string.IsNullOrEmpty(seriesDir)) return;
            var path = Path.Combine(seriesDir, FileName);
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
            var before = MiniJson.Serialize(o);
            if (meta != null)
            {
                foreach (var k in new[] { "coverUrl", "coverUrlZh", "coverUrlOriginal", "coverUrls" }) o.Remove(k);
                foreach (var kv in CoverInfo(meta)) o[kv.Key] = kv.Value;
            }
            if (!string.IsNullOrWhiteSpace(url)) o["coverUrl"] = url.Trim();
            else o.Remove("coverUrl");
            var after = MiniJson.Serialize(o);
            if (after == before) return;
            var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, after, new UTF8Encoding(false));
                Core.CommitArchive(tmp, path);
            }
            finally { Core.RemoveTemp(tmp); }
        }

        static Dictionary<string, string> CoverInfo(Metadata m)
        {
            var d = new Dictionary<string, string>();
            if (m == null) return d;
            if (!string.IsNullOrWhiteSpace(m.CoverUrl)) d["coverUrl"] = m.CoverUrl.Trim();
            if (!string.IsNullOrWhiteSpace(m.CoverUrlZh)) d["coverUrlZh"] = m.CoverUrlZh.Trim();
            if (!string.IsNullOrWhiteSpace(m.CoverUrlOriginal)) d["coverUrlOriginal"] = m.CoverUrlOriginal.Trim();
            if (!string.IsNullOrWhiteSpace(m.CoverUrls)) d["coverUrls"] = m.CoverUrls.Trim();
            return d;
        }

        // ------------------------------------------------------ 外部 id
        //
        // 键名与 Metadata 里的字段一一对应（bangumiId / mangaDexId …），
        // 页面直接拿它填「外部 id」那组输入框，不用再写一遍映射表。

        static readonly string[][] IdPairs =
        {
            new[] { "bangumiId", "BangumiId" },
            new[] { "mangaUpdatesId", "MangaUpdatesId" },
            new[] { "mangaUpdatesSlug", "MangaUpdatesSlug" },
            new[] { "mangaDexId", "MangaDexId" },
            new[] { "kxxId", "KxxId" },
            new[] { "aniListId", "AniListId" },
            new[] { "malId", "MalId" },
            new[] { "mangaBakaId", "MangaBakaId" },
            new[] { "hardcoverId", "HardcoverId" },
            new[] { "comicVineId", "ComicVineId" },
            new[] { "metronId", "MetronId" },
            new[] { "comicBookRoundupId", "ComicBookRoundupId" }
        };

        public static Dictionary<string, object> ExternalIdsObject(Metadata m)
        {
            var o = new Dictionary<string, object>();
            if (m == null) return o;
            foreach (var p in IdPairs)
            {
                var v = (string)typeof(Metadata).GetField(p[1]).GetValue(m);
                if (!string.IsNullOrEmpty(v)) o[p[0]] = v.Trim();
            }
            return o;
        }

        /// <summary>把 from 的外部 id 抄到 to 上（overwrite=true 时覆盖已有值）。</summary>
        public static void CopyIds(Metadata from, Metadata to, bool overwrite = false)
        {
            if (from == null || to == null) return;
            foreach (var p in IdPairs)
            {
                var fld = typeof(Metadata).GetField(p[1]);
                if (fld == null) continue;
                var v = ((string)fld.GetValue(from) ?? "").Trim();
                if (v.Length == 0) continue;
                if (!overwrite && !string.IsNullOrEmpty((string)fld.GetValue(to))) continue;
                fld.SetValue(to, v);
            }
        }

        /// <summary>
        /// 从系列目录的 series.json 里读外部 id。overwrite=true 时以侧车为准（侧车比包内 XML 新）。
        /// 返回读到的条数，方便日志判断这条链路到底有没有生效。
        /// </summary>
        public static int ReadExternalIds(string seriesDir, Metadata m, bool overwrite = true)
        {
            if (string.IsNullOrEmpty(seriesDir) || m == null) return 0;
            var path = Path.Combine(seriesDir, FileName);
            if (!File.Exists(path)) return 0;

            int n = 0;
            try
            {
                var root = MiniJson.Parse(File.ReadAllText(path, Encoding.UTF8)) as Dictionary<string, object>;
                if (root == null) return 0;
                object raw;
                // 包内 Summary 是逐册简介；系列侧车才是系列简介的来源。
                if (root.TryGetValue("summary", out var synopsis) || root.TryGetValue("description_text", out synopsis))
                    m.Summary = synopsis as string ?? "";
                else if (root.ContainsKey("totalBookCount") || root.ContainsKey("sortName") || root.ContainsKey("releaseYear"))
                    m.Summary = ""; // Custom 档位省略空简介

                /* KMOE 站名不是 id，但同样只留在系列元数据里（目录名被合法化以后，原名只剩这一份）。
                   先读它，再读到没读到 externalIds 都不影响。 */
                if (root.TryGetValue("kmoeName", out raw))
                {
                    var kn = (raw as string ?? "").Trim();
                    if (kn.Length > 0 && (overwrite || string.IsNullOrEmpty(m.KmoeName)))
                        m.KmoeName = kn;
                }

                /* 多卷合一是这套书的属性，存在侧车里（ComicInfo 里也有一份）。
                   侧车比包内 XML 新：**有这个文件就以它为准**，键不在 = 关。
                   否则关掉开关后，某本包的旧 XML 还会把开关顶回来。 */
                var mvRaw = root.ContainsKey("multiVolume") ? Convert.ToString(root["multiVolume"]) : "";
                if (overwrite) m.MultiVolume = Metadata.IsOn(mvRaw) ? "true" : "";
                else if (Metadata.IsOn(mvRaw)) m.MultiVolume = "true";

                /* 锁定：同样以侧车为准（删掉这个键 = 解锁，哪怕某本包的旧 XML 还写着 true） */
                var lkRaw = root.ContainsKey("locked") ? Convert.ToString(root["locked"]) : "";
                if (overwrite) m.Locked = Metadata.IsOn(lkRaw) ? "true" : "";
                else if (Metadata.IsOn(lkRaw)) m.Locked = "true";

                /* 收藏完整度：只存 series.json（ComicInfo.xml 不写），缺键由 NormalizeCompleteness 兜底为「完整」。 */
                if (root.ContainsKey("completeness"))
                {
                    var cv = Convert.ToString(root["completeness"]) ?? "";
                    if (overwrite || string.IsNullOrEmpty(m.Completeness))
                        m.Completeness = Metadata.NormalizeCompleteness(cv);
                }

                /* 封面下载链接：侧车比包内 XML 新，没有对应的独立开关，读到就以侧车为准。 */
                ReadCoverField(root, "coverUrl", ref m.CoverUrl, overwrite);
                ReadCoverField(root, "coverUrlZh", ref m.CoverUrlZh, overwrite);
                ReadCoverField(root, "coverUrlOriginal", ref m.CoverUrlOriginal, overwrite);
                ReadCoverField(root, "coverUrls", ref m.CoverUrls, overwrite);

                if (!root.TryGetValue("externalIds", out raw)) return 0;
                var ids = raw as Dictionary<string, object>;
                if (ids == null) return 0;

                foreach (var p in IdPairs)
                {
                    object v;
                    if (!ids.TryGetValue(p[0], out v)) continue;
                    var s = (v as string ?? "").Trim();
                    if (s.Length == 0) continue;
                    var field = typeof(Metadata).GetField(p[1]);
                    if (field == null) continue;
                    if (!overwrite && !string.IsNullOrEmpty((string)field.GetValue(m))) continue;
                    field.SetValue(m, s);
                    n++;
                }
            }
            catch { }
            return n;
        }

        static void ReadCoverField(Dictionary<string, object> root, string key, ref string field, bool overwrite)
        {
            object raw;
            if (!root.TryGetValue(key, out raw)) return;
            var v = (raw as string ?? Convert.ToString(raw) ?? "").Trim();
            if (v.Length == 0) return;
            if (!overwrite && field.Length > 0) return;
            field = v;
        }

        static string FirstNonEmpty(string a, string b)
        {
            if (!string.IsNullOrWhiteSpace(a)) return a;
            return b ?? "";
        }

        /// <summary>
        /// Kavita Custom 认 Ongoing / Hiatus / Completed / Cancelled / Ended（Continuing 它不认）。
        /// 来源站不给出版状态，只能按现有信息推：番外单卷当已完结；
        /// 报了总卷数且盘上已收齐 → Completed；其余 → Ongoing。
        /// </summary>
        static string StatusCustom(Metadata m, int totalIssues)
        {
            if (!string.IsNullOrEmpty(m.Format) &&
                m.Format.IndexOf("special", StringComparison.OrdinalIgnoreCase) >= 0) return "Ended";
            int count;
            if (int.TryParse(m.Count, out count) && count > 0 && totalIssues >= count) return "Completed";
            return "Ongoing";
        }

        /// <summary>总卷数：报了 Count 用 Count（是「应出总卷数」，Kavita 拿它算缺卷），否则退回盘上本数。</summary>
        static int TotalBooks(Metadata m, int totalIssues)
        {
            int count;
            if (int.TryParse(m.Count, out count) && count > 0) return count;
            return totalIssues;
        }

        /// <summary>主链接 + 外部库链接 + 刮削来源页：webLinks 进 Kavita 的 WebLinks，id 解析也认这些前缀。</summary>
        static List<string> WebLinks(Metadata m)
        {
            var list = new List<string>();
            /* 外部库的条目页排在前面，Bangumi 又在最前（ExternalLinks 里已经是这个顺序）：
               这些是「能追到源头」的链接，比各册自带的杂链接有用。 */
            foreach (var kv in ComicInfo.ExternalLinks(m))
                if (!list.Contains(kv.Value)) list.Add(kv.Value);
            foreach (var one in ComicInfo.SplitWebLinks(m.Web))
            {
                /* 和 <Web> 同一条规矩：库条目页只由 id 决定。
                   换了 id 之后旧那条既不是新 id 生成的、又认得出是库链接 → 丢掉，
                   否则 series.json 的 webLinks 会一直留着上一个条目的地址。 */
                if (ComicInfo.IsDbEntryLink(one) && !list.Contains(one)) continue;
                if (!list.Contains(one)) list.Add(one);
            }
            var src = (m.SourceUrl ?? "").Trim();
            if (src.Length > 0 && !list.Contains(src)) list.Add(src);
            return list;
        }

        /// <summary>逗号 / 顿号分隔的一组值：去空白、去重、保序。</summary>
        static List<string> SplitList(string csv)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(csv)) return list;
            foreach (var one in csv.Split(new[] { ',', '，', '、', '\t', '\r', '\n' },
                                          StringSplitOptions.RemoveEmptyEntries))
            {
                var v = one.Trim();
                if (v.Length > 0 && !list.Contains(v)) list.Add(v);
            }
            return list;
        }

        /// <summary>人物：键名按侧车约定的角色（artist 别名解析端自动归到 penciller）。</summary>
        static Dictionary<string, object> People(Metadata m)
        {
            var p = new Dictionary<string, object>();
            AddPeople(p, "writer", m.Writer);
            AddPeople(p, "artist", m.Penciller);
            AddPeople(p, "inker", m.Inker);
            AddPeople(p, "colorist", m.Colorist);
            AddPeople(p, "letterer", m.Letterer);
            AddPeople(p, "coverArtist", m.CoverArtist);
            AddPeople(p, "editor", m.Editor);
            AddPeople(p, "translator", m.Translator);
            AddPeople(p, "character", m.Characters);
            AddPeople(p, "team", m.Teams);
            AddPeople(p, "location", m.Locations);
            return p;
        }

        static void AddPeople(Dictionary<string, object> p, string role, string csv)
        {
            var names = SplitList(csv);
            if (names.Count > 0) p[role] = names;
        }

        static string Status(Metadata m)
        {
            if (!string.IsNullOrEmpty(m.Format) &&
                m.Format.IndexOf("special", StringComparison.OrdinalIgnoreCase) >= 0) return "Ended";
            return "Continuing";
        }

        /// <summary>
        /// 把「获取额外数据库 id」新拿到的链接并进已有侧车的 webLinks：只动 webLinks 一个键，
        /// 其余字段原样保留（简介 / 人物 / 标签都是界面刮出来的，不能在这里丢）。
        /// 返回新增链接数；文件不存在 / 解析失败 / 没有新链接返回 -1 / 0，调用方只记日志。
        /// </summary>
        public static int MergeWebLinks(string path, Metadata ids)
        {
            try
            {
                if (ids == null || !File.Exists(path)) return -1;
                var urls = WebLinks(ids);        // ids 里只有 id → 全是外部库 URL
                if (urls.Count == 0) return -1;

                var json = File.ReadAllText(path, Encoding.UTF8);
                var root = MiniJson.Parse(json) as Dictionary<string, object>;
                if (root == null) return -1;

                var merged = new List<string>();
                var cur = root.ContainsKey("webLinks") ? root["webLinks"] as object[] : null;
                if (cur != null)
                    foreach (var x in cur)
                    {
                        var s = (x == null ? "" : x.ToString()).Trim();
                        if (s.Length > 0 && !merged.Contains(s)) merged.Add(s);
                    }

                int added = 0;
                foreach (var u in urls)
                    if (!merged.Contains(u)) { merged.Add(u); added++; }

                if (added > 0)
                {
                    root["webLinks"] = merged;
                    File.WriteAllText(path, MiniJson.Serialize(root), new UTF8Encoding(false));
                }
                return added;
            }
            catch (Exception ex)
            {
                App.Dump("series.json 链接更新失败 " + path + "：" + ex.Message);
                return -1;
            }
        }

        static int ParseYear(string y)
        {
            int v;
            return int.TryParse(y, out v) ? v : 0;
        }

        static string StripHtml(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var t = Regex.Replace(s, "<br\\s*/?>", "\n", RegexOptions.IgnoreCase);
            t = Regex.Replace(t, "<[^>]+>", "");
            return t.Replace("&nbsp;", " ").Trim();
        }
    }

    /// <summary>写入结果：写没写、跳到哪一步、为什么失败。</summary>
    public sealed class WriteResult
    {
        public string File;
        public bool Skipped;
        public bool Changed;
        public string Err;
        public string Note;
    }

    /// <summary>
    /// 把元数据写回文件：只替换包内的 ComicInfo.xml，图片字节原样搬运。
    /// 先在同一个目录写 .tmp，写完再替换原文件；开启备份时原文件先留一份 .bak。
    /// </summary>
    public static class MetaWriter
    {
        public sealed class Options
        {
            public bool Backup = true;
            public bool WriteSeriesJson = true;
            public bool WriteCover = true;
            public bool OverwriteCover;

            /// <summary>
            /// 把覆盖前的完整 ComicInfo 以注释形式附在新 XML 后面。
            /// 固定开启、不由界面控制：一旦关过一轮，那个文件里「最初的样子」就永久丢了。
            /// 字段留着只是为了老配置还能反序列化。
            /// </summary>
            public bool KeepOriginal = true;

        /// <summary>封面挑哪一版：auto（中文优先，没有就原版）/ zh / original。</summary>
        public string CoverPick = "auto";

        /// <summary>封面宽度上限，0 = 原图尺寸（只重编码成 JPEG）。</summary>
        public int CoverMaxWidth = 800;

            /// <summary>
            /// 写入时顺手反查外部数据库 id（AniList / MangaBaka，MAL 由 AniList 的 idMal 带回）。
            /// 2.1.3 起默认开着：原来要手动点「获取额外数据库 id」，现在刮削写入时自动补。
            /// 只在这个系列还缺 id 时查，一个系列一次，不是每本一次。
            /// </summary>
            public bool WriteExternalIds = true;
            public MetaOptions Meta = new MetaOptions();

            /// <summary>按册写入时要单独改 Meta 里的开关（不能动共享那份，多线程会串）。</summary>
            public Options Clone()
            {
                var c = (Options)MemberwiseClone();
                c.Meta = Meta == null ? new MetaOptions() : Meta.Clone();
                return c;
            }
        }

        // Summary 和年月日属于单册；系列简介、首发年由 series.json 承载。
        static readonly string[] SeriesFields = {
            "Series", "SeriesSort", "LocalizedSeries", "SeriesChinese", "SeriesOriginal", "SeriesEnglish", "SeriesRomaji",
            "Count", "AlternateSeries", "Writer", "Penciller", "Inker", "Colorist", "Letterer", "CoverArtist", "Editor",
            "Translator", "Publisher", "Imprint", "Region", "Status", "Genre", "Tags", "Web", "SeriesGroup",
            "StoryArc", "StoryArcNumber", "Manga", "Notes",
            "Characters", "Teams", "Locations", "LanguageISO", "AgeRating", "MultiVolume", "Locked",
            "AniListId", "BangumiId", "MangaUpdatesId", "MangaUpdatesSlug", "MangaDexId", "KxxId", "KMOEName", "MalId",
            "MangaBakaId", "HardcoverId", "ComicVineId", "MetronId", "ComicBookRoundupId"
        };

        public static string MergeSeriesXml(string raw, string rendered)
        {
            var desired = XDocument.Parse(rendered).Root;
            var doc = string.IsNullOrEmpty(raw)
                ? new XDocument(new XElement(desired.Name, desired.Attributes()))
                : XDocument.Parse(raw, LoadOptions.PreserveWhitespace);
            var root = doc.Root;
            if (root == null || root.Name.LocalName != "ComicInfo") throw new InvalidDataException("包内 ComicInfo.xml 根节点无效");
            bool changed = string.IsNullOrEmpty(raw);
            foreach (var name in SeriesFields)
            {
                var node = root.Element(root.Name.Namespace + name);
                var next = desired.Element(name);
                if (next == null && node == null || next != null && node != null && next.Value == node.Value) continue;
                changed = true;
                if (next == null) node.Remove();
                else if (node != null) node.Value = next.Value;
                else root.Add(new XText("\n  "), new XElement(root.Name.Namespace + name, next.Value));
            }
            // 收藏完整度只存 series.json：老包内若残留这个自定义标签，写入系列元数据时一并清掉
            var legacy = root.Element(root.Name.Namespace + "SeriesCompleteness");
            if (legacy != null) { legacy.Remove(); changed = true; }
            if (!changed) return raw;
            return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + doc.ToString(SaveOptions.DisableFormatting);
        }

        public static string PreviewSeriesXml(string path, string rendered)
        {
            using (var zip = ZipFile.OpenRead(path))
                return MergeSeriesXml(ComicInfo.ReadRawFromArchive(zip), rendered);
        }

        /// <summary>改一个 CBZ：替换/新增 ComicInfo.xml。</summary>
        public static WriteResult WriteCbz(string path, Metadata meta, Options opt, int pageCount, bool seriesOnly = false)
        {
            var res = new WriteResult { File = path };
            if (opt == null) opt = new Options();
            if (opt.Meta == null) opt.Meta = new MetaOptions();

            var data = meta.Clone();
            if (string.IsNullOrEmpty(data.PageCount) && pageCount > 0)
                data.PageCount = pageCount.ToString(CultureInfo.InvariantCulture);

            var xml = ComicInfo.Render(data, opt.Meta);

            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var src = ZipFile.OpenRead(path))
                {
                    // 旧 XML 原文先读出来：判断要不要跳过、以及留档，都要用
                    var oldRaw = ComicInfo.ReadRawFromArchive(src);

                    // 内容没变就不重打包：大文件重打包一次几十秒，白跑。
                    // 但「渲染结果一样」还不够：磁盘上的 <Web> 可能还是空格分隔的老格式，
                    // Kavita 的 id 解析只按逗号切 —— 这种文件必须重写一次，否则永远修不好。
                    //
                    // 旧文件用「严格渲染」对比（关掉缺号互补 / 番外清卷号这些改值规则）：
                    // 若按归一化渲染旧值，规则对旧值和定值各做一遍会互相抵消 ——
                    // 磁盘上番外带着 Volume=1，刮削规则要把它清掉，两边的渲染结果却一样，
                    // 于是永远「跳过：元数据没有变化」，规则永远落不了盘。
                    // 严格渲染暴露的是「磁盘原值 vs 这次要写的值」的真实差异。
                    if (seriesOnly)
                    {
                        xml = MergeSeriesXml(oldRaw, xml);
                        if (string.Equals(oldRaw?.Trim(), xml.Trim(), StringComparison.Ordinal))
                        {
                            res.Skipped = true; res.Note = "系列元数据未变化"; return res;
                        }
                    }
                    var old = seriesOnly ? null : ComicInfo.ReadFromArchive(src);
                    if (old != null)
                    {
                        var strict = opt.Meta.Clone();
                        strict.PreserveValues = true;
                        var oldXml = ComicInfo.Render(old, strict);
                        if (oldXml == xml && ComicInfo.SameWebText(oldRaw, xml))
                        {
                            res.Skipped = true; res.Note = "元数据未变化"; return res;
                        }
                    }

                    // 无条件保留「最初那一版」：旧文件里已有留档块就原样搬回来，
                    // 没有才把这次覆盖前的内容记成原始。开关关过也不丢（见 KeepOriginal）。
                    var finalXml = ComicInfo.KeepOriginal(xml, oldRaw, seriesOnly);
                    var xmlBytes = new UTF8Encoding(false).GetBytes(finalXml);

                    using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
                    using (var dst = new ZipArchive(fs, ZipArchiveMode.Create))
                    {
                        foreach (var e in src.Entries)
                        {
                            if (e.FullName.IndexOf('/') < 0 &&
                                string.Equals(e.FullName, ComicInfo.EntryName, StringComparison.OrdinalIgnoreCase))
                                continue;   // 旧的 XML 丢掉，最后统一写新的

                            // 压缩方式跟着原条目走：图本来就压过（CompressedLength < Length）才重压，
                            // 否则不压缩搬运 —— 既不让包无谓变大，也不白烧 CPU。
                            var level = e.CompressedLength < e.Length
                                ? CompressionLevel.Optimal : CompressionLevel.NoCompression;
                            var ne = dst.CreateEntry(e.FullName, level);
                            try { ne.LastWriteTime = e.LastWriteTime; } catch { }
                            using (var os = ne.Open())
                            using (var ins = e.Open())
                                ins.CopyTo(os);
                        }

                        var ci = dst.CreateEntry(ComicInfo.EntryName, CompressionLevel.Optimal);
                        using (var os = ci.Open())
                            os.Write(xmlBytes, 0, xmlBytes.Length);
                    }
                }

                if (opt.Backup)
                {
                    var bak = path + ".bak";
                    try
                    {
                        // 只留最先那一份：.bak 是「刮削前的原件」，不能被后续每一轮覆盖成
                        // 「上一轮刮削的结果」—— 那样想退回最原始的样子就没得退了。
                        if (!File.Exists(bak)) File.Copy(path, bak, true);
                    }
                    catch (Exception ex) { App.Dump("备份失败 " + path + "：" + ex.Message); }
                }

                Core.CommitArchive(tmp, path);
                res.Changed = true;
            }
            catch (Exception ex)
            {
                res.Err = ex.Message;
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
            return res;
        }

        /// <summary>
        /// 系列元数据写入失败须报错；封面是可选资源。返回这次是否真的改了系列资产
        /// （series.json 内容变化 / 写入了 cover.jpg），日志据此判断「跳过」还是「写入」。
        /// coverCache 非空时用界面上「下载封面」放进缓存的那张图，不再重新联网下载。
        /// </summary>
        public static bool WriteSeriesAssets(string seriesDir, Metadata meta, int totalIssues, Options opt,
                                             string coverCache = "")
        {
            bool changed = false;
            /* 先按当前设置挑出这次要写入封面链接：它既是下载地址，也要写进系列元数据，
               供之后「下载封面」不再依赖界面表单内存里的那点数据。 */
            var pickedUrl = PickCover(meta, opt.CoverPick);
            var assetMeta = meta;
            if (!string.IsNullOrEmpty(pickedUrl))
            {
                assetMeta = meta.Clone();
                assetMeta.CoverUrl = pickedUrl;
            }

            if (opt.WriteSeriesJson)
            {
                try
                {
                    var path = Path.Combine(seriesDir, SeriesJson.FileName);
                    var json = SeriesJson.Build(assetMeta, totalIssues,
                        opt.Meta == null ? "both" : opt.Meta.Target);
                    // 内容相同就不落盘，避免每次都刷新 mtime 触发服务器重扫
                    if (!File.Exists(path) || File.ReadAllText(path, Encoding.UTF8) != json)
                    {
                        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        try
                        {
                            File.WriteAllText(tmp, json, new UTF8Encoding(false));
                            Core.CommitArchive(tmp, path);
                            changed = true;
                        }
                        finally { Core.RemoveTemp(tmp); }
                    }
                }
                catch (Exception ex) { throw new IOException("series.json 写入失败：" + ex.Message, ex); }
            }

            /* 用户点过「下载封面」：图片已经按当前语言 / 尺寸下好并放进缓存，
               这里只在真正写入时落到系列目录（创建或替换 cover.jpg），不再联网。
               这是明确的封面选择，不受「下载系列封面 / 覆盖已有封面」开关拦。 */
            byte[] cached = string.IsNullOrEmpty(coverCache) ? null : Cover.ReadCache(coverCache);
            if (cached != null && cached.Length > 0)
            {
                try
                {
                    File.WriteAllBytes(Path.Combine(seriesDir, "cover.jpg"), cached);
                    Cover.RemoveCache(coverCache);
                    changed = true;
                }
                catch (Exception ex) { App.Dump("封面写入失败 " + seriesDir + "：" + ex.Message); }
                return changed;
            }

            if (opt.WriteCover)
            {
                try
                {
                    if (string.IsNullOrEmpty(pickedUrl)) return changed;

                    var path = Path.Combine(seriesDir, "cover.jpg");
                    if (File.Exists(path) && !opt.OverwriteCover) return changed;
                    var bytes = Cover.Fetch(pickedUrl, opt.CoverMaxWidth);
                    if (bytes != null && bytes.Length > 0) { File.WriteAllBytes(path, bytes); changed = true; }
                }
                catch (Exception ex) { App.Dump("封面写入失败 " + seriesDir + "：" + ex.Message); }
            }
            return changed;
        }

        /// <summary>按偏好挑封面 URL；要的那版没有就按语言优先级退，最后退默认。</summary>
        public static string PickCover(Metadata m, string pick)
        {
            if (m == null) return "";
            var want = MetaSources.NormalizeLang(pick);

            if (pick == "original" && !string.IsNullOrEmpty(m.CoverUrlOriginal)) return m.CoverUrlOriginal;

            // 指定了具体语言：先找该语言的封面
            if (want.Length > 0 && want != "auto" && !string.IsNullOrEmpty(m.CoverUrls))
            {
                foreach (var one in m.CoverUrls.Split('|'))
                {
                    int eq = one.IndexOf('=');
                    if (eq <= 0) continue;
                    if (MetaSources.NormalizeLang(one.Substring(0, eq)) != want) continue;
                    var u = one.Substring(eq + 1).Trim();
                    if (u.Length > 0) return u;
                }
                // 要中文但只有中文总图时也认
                if ((want == "zh-Hans" || want == "zh-Hant") && !string.IsNullOrEmpty(m.CoverUrlZh))
                    return m.CoverUrlZh;
            }

            // 自动 / 要的那版没有：按语言优先级找
            if (!string.IsNullOrEmpty(m.CoverUrls))
            {
                foreach (var lang in MetaSources.LangPriority)
                {
                    foreach (var one in m.CoverUrls.Split('|'))
                    {
                        int eq = one.IndexOf('=');
                        if (eq <= 0) continue;
                        if (MetaSources.NormalizeLang(one.Substring(0, eq)) != lang) continue;
                        var u = one.Substring(eq + 1).Trim();
                        if (u.Length > 0) return u;
                    }
                }
            }

            if (!string.IsNullOrEmpty(m.CoverUrl)) return m.CoverUrl;
            if (!string.IsNullOrEmpty(m.CoverUrlZh)) return m.CoverUrlZh;
            return m.CoverUrlOriginal;
        }
    }

    /// <summary>
    /// 封面：下载 → 统一重编码成 JPEG。
    /// 宽度上限由界面上选（原图 = 0，只重编码不缩放；默认 800）。原图动辄几 MB，当封面没必要。
    /// </summary>
    public static class Cover
    {
        static string CacheRoot
        {
            get
            {
                var d = Path.Combine(Path.GetTempPath(), "ComicManager", "CoverCache");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        /// <summary>把下载好的封面图放进缓存，返回令牌（不写系列目录）。</summary>
        public static string SaveCache(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return "";
            var dir = CacheRoot;
            try
            {
                // 顺手清掉两天前的旧缓存，别让它一直堆着
                foreach (var old in Directory.GetFiles(dir, "*.jpg"))
                {
                    try { if (File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddDays(-2)) File.Delete(old); }
                    catch { }
                }
            }
            catch { }
            var token = Guid.NewGuid().ToString("N");
            File.WriteAllBytes(Path.Combine(dir, token + ".jpg"), bytes);
            return token;
        }

        public static byte[] ReadCache(string token)
        {
            if (string.IsNullOrEmpty(token) || !Regex.IsMatch(token, "^[0-9a-f]{32}$")) return null;
            try
            {
                var path = Path.Combine(CacheRoot, token + ".jpg");
                return File.Exists(path) ? File.ReadAllBytes(path) : null;
            }
            catch { return null; }
        }

        public static void RemoveCache(string token)
        {
            if (string.IsNullOrEmpty(token) || !Regex.IsMatch(token, "^[0-9a-f]{32}$")) return;
            try
            {
                var path = Path.Combine(CacheRoot, token + ".jpg");
                if (File.Exists(path)) File.Delete(path);
            }
            catch { }
        }

        public static byte[] Fetch(string url, int maxWidth)
        {
            if (string.IsNullOrEmpty(url)) return null;
            byte[] raw = Net.GetBytes(url, 20000);
            if (raw == null || raw.Length == 0) return null;
            return Shrink(raw, maxWidth);
        }

        static byte[] Shrink(byte[] raw, int maxWidth)
        {
            try
            {
                using (var ms = new MemoryStream(raw))
                using (var img = Image.FromStream(ms))
                {
                    int w = img.Width, h = img.Height;
                    if (w <= 0 || h <= 0) return raw;
                    if (maxWidth <= 0 || w <= maxWidth) return Encode(img, w, h, maxWidth <= 0 ? 92L : 88L);

                    int nw = maxWidth, nh = (int)Math.Round(h * (double)maxWidth / w);
                    using (var bmp = new Bitmap(nw, nh))
                    {
                        using (var g = Graphics.FromImage(bmp))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawImage(img, 0, 0, nw, nh);
                        }
                        return Encode(bmp, nw, nh, 88L);
                    }
                }
            }
            catch
            {
                return raw;   // 解不开就原样写，至少比没有强
            }
        }

        static byte[] Encode(Image img, int w, int h, long quality)
        {
            using (var bmp = new Bitmap(w, h))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.White);   // 带 alpha 的 PNG 转 JPEG 会黑底，先铺白
                    g.DrawImage(img, 0, 0, w, h);
                }
                using (var ms = new MemoryStream())
                {
                    var codec = ImageCodecInfo.GetImageEncoders();
                    ImageCodecInfo jpg = null;
                    foreach (var c in codec)
                        if (c.FormatID == ImageFormat.Jpeg.Guid) { jpg = c; break; }

                    if (jpg == null) { bmp.Save(ms, ImageFormat.Jpeg); return ms.ToArray(); }

                    using (var ps = new EncoderParameters(1))
                    {
                        // 这里的 Encoder 指 System.Drawing.Imaging.Encoder（不是 System.Text.Encoder）
                        ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                        bmp.Save(ms, jpg, ps);
                    }
                    return ms.ToArray();
                }
            }
        }
    }

    /// <summary>HTTP 收口：统一 UA、超时、错误处理。所有网络源都走这里，别各写一套。</summary>
    public static class Net
    {
        // .NET Framework 默认同一主机只允许 2 条并发连接；18 卷 ISBN 开了 8 个线程
        // 实际还是每批只跑 2 个，整段刮削会被拖到半分钟。这里统一放宽到 16。
        static Net()
        {
            ServicePointManager.DefaultConnectionLimit = 16;
            ServicePointManager.Expect100Continue = false;
        }

        /// <summary>最近一次网络失败的原因（含 HTTP 状态码），给界面日志用。</summary>
        public static string LastError { get; private set; }

        public static string UserAgent
        {
            get { return Brand.Name + "/" + Brand.Version + " (+https://github.com/rexlee/" + Brand.Name + ")"; }
        }

        /// <summary>站内搜索这类 application/x-www-form-urlencoded 请求；跟随 302 拿最终 HTML。</summary>
        public static string PostForm(string url, string body, int timeoutMs)
        {
            LastError = "";
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "POST";
                req.ContentType = "application/x-www-form-urlencoded";
                req.UserAgent = "Mozilla/5.0 (compatible; " + Brand.Name + "/" + Brand.Version + ")";
                req.Accept = "text/html,application/xhtml+xml";
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.AllowAutoRedirect = true;
                req.MaximumAutomaticRedirections = 4;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;

                var bytes = new UTF8Encoding(false).GetBytes(body ?? "");
                req.ContentLength = bytes.Length;
                using (var s = req.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var st = resp.GetResponseStream())
                using (var r = new StreamReader(st, Encoding.UTF8))
                    return r.ReadToEnd();
            }
            catch (WebException ex)
            {
                var resp = ex.Response as HttpWebResponse;
                LastError = resp == null ? ex.Message : "HTTP " + (int)resp.StatusCode + " " + resp.StatusDescription;
                App.Dump("HTTP POST " + url + "：" + LastError);
                return null;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                App.Dump("HTTP POST " + url + "：" + ex.Message);
                return null;
            }
        }

        public static string PostJson(string url, string body, int timeoutMs, string bearer = null)
        {
            LastError = "";
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "POST";
                req.ContentType = "application/json";
                req.UserAgent = UserAgent;
                req.Accept = "application/json";
                if (!string.IsNullOrEmpty(bearer))
                    req.Headers.Add(HttpRequestHeader.Authorization, "Bearer " + bearer);
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;

                var bytes = new UTF8Encoding(false).GetBytes(body ?? "{}");
                req.ContentLength = bytes.Length;
                using (var s = req.GetRequestStream()) s.Write(bytes, 0, bytes.Length);

                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var s = resp.GetResponseStream())
                using (var r = new StreamReader(s, Encoding.UTF8))
                    return r.ReadToEnd();
            }
            catch (WebException ex)
            {
                var resp = ex.Response as HttpWebResponse;
                LastError = resp == null ? ex.Message : "HTTP " + (int)resp.StatusCode + " " + resp.StatusDescription;
                App.Dump("HTTP POST " + url + "：" + LastError);
                return null;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                App.Dump("HTTP POST " + url + "：" + ex.Message);
                return null;
            }
        }

        public static string GetText(string url, int timeoutMs, string bearer = null)
        {
            LastError = "";
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.UserAgent = UserAgent;
                req.Accept = "application/json";
                if (!string.IsNullOrEmpty(bearer))
                    req.Headers.Add(HttpRequestHeader.Authorization, "Bearer " + bearer);
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;

                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var s = resp.GetResponseStream())
                using (var r = new StreamReader(s, Encoding.UTF8))
                    return r.ReadToEnd();
            }
            catch (WebException ex)
            {
                var resp = ex.Response as HttpWebResponse;
                LastError = resp == null ? ex.Message : "HTTP " + (int)resp.StatusCode + " " + resp.StatusDescription;
                App.Dump("HTTP GET " + url + "：" + LastError);
                return null;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                App.Dump("HTTP GET " + url + "：" + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// 带 Cookie 的 HTML 抓取：给需要登录的站点用（Kxx.Moe 未登录时全站跳 login.php）。
        /// 关掉自动跳转 —— 被重定向到 login.php 时直接返回 null，由调用方提示「Cookie 失效」，
        /// 而不是把登录页当成书籍页去解析、得到一堆空字段。
        /// </summary>
        public static string GetHtml(string url, int timeoutMs, string cookie, string referer)
        {
            LastError = "";
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
                                "(KHTML, like Gecko) Chrome/120.0 Safari/537.36";
                req.Accept = "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8";
                req.Headers.Add("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
                if (!string.IsNullOrEmpty(cookie)) req.Headers.Add("Cookie", cookie);
                if (!string.IsNullOrEmpty(referer)) req.Referer = referer;
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.AllowAutoRedirect = false;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;

                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    var code = (int)resp.StatusCode;
                    if (code >= 300 && code < 400)
                    {
                        LastError = "被重定向到 " + (resp.Headers["Location"] ?? "?") + "（多半是 Cookie 失效或没登录）";
                        return null;
                    }
                    using (var s = resp.GetResponseStream())
                    using (var r = new StreamReader(s, Encoding.UTF8, true))
                        return r.ReadToEnd();
                }
            }
            catch (WebException ex)
            {
                var resp = ex.Response as HttpWebResponse;
                LastError = resp == null ? ex.Message : "HTTP " + (int)resp.StatusCode + " " + resp.StatusDescription;
                App.Dump("HTTP GET(html) " + url + "：" + LastError);
                return null;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                App.Dump("HTTP GET(html) " + url + "：" + ex.Message);
                return null;
            }
        }

        /// <summary>带自定义请求头的 JSON 抓取（MAL 的 X-MAL-CLIENT-ID 这类）。</summary>
        public static string GetJson(string url, int timeoutMs, Dictionary<string, string> headers)
        {
            LastError = "";
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.UserAgent = UserAgent;
                req.Accept = "application/json";
                if (headers != null)
                    foreach (var kv in headers)
                        if (!string.IsNullOrEmpty(kv.Value)) req.Headers.Add(kv.Key, kv.Value);
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;

                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var s = resp.GetResponseStream())
                using (var r = new StreamReader(s, Encoding.UTF8))
                    return r.ReadToEnd();
            }
            catch (WebException ex)
            {
                var resp = ex.Response as HttpWebResponse;
                LastError = resp == null ? ex.Message : "HTTP " + (int)resp.StatusCode + " " + resp.StatusDescription;
                App.Dump("HTTP GET " + url + "：" + LastError);
                return null;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                App.Dump("HTTP GET " + url + "：" + ex.Message);
                return null;
            }
        }

        public static byte[] GetBytes(string url, int timeoutMs)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.UserAgent = UserAgent;
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;

                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var s = resp.GetResponseStream())
                using (var ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    return ms.ToArray();
                }
            }
            catch (Exception ex)
            {
                App.Dump("HTTP 下载 " + url + "：" + ex.Message);
                return null;
            }
        }
    }
}

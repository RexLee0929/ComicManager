using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ComicManager
{
    public class Item
    {
        public string Src;
        public string Series = "";
        /* 系列名原样（不做繁转简）：只给 <KMOEName> 用。
           KMOE 站上是繁体、带全角/半角冒号和空格，拿简体名去站内搜是搜不到的
           （实测「EVA:碇真嗣偵探日記」被写成简体后，搜索零命中）。 */
        public string RawSeries = "";
        public int? Vol;
        public string Label = "";
        public bool IsSpecial;
        public int Pages;
        public string Title = "";
        /// <summary>手动指定的输出系列文件夹名 / 文件名（转换页改写结果时用）；空串走模板。</summary>
        public string OutFolder = "";
        public string OutFile = "";
        public Dictionary<string, string> Meta = new Dictionary<string, string>();
    }

    public class ConvertResult
    {
        public string Dst;
        public string Series;
        public int Vol;
        public int Pages;
        public double Mb;
        public bool Skip;
        public string Err;
    }

    public static class Core
    {
        static readonly string[] ImgExt = { ".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp" };
        static readonly HashSet<string> Junk = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "createby.png", "createby.jpg", "createby.jpeg", "logo.png" };

        static readonly Regex HalfBad = new Regex("[<>:\"/\\\\|?*\\x00-\\x1f]", RegexOptions.Compiled);
        static readonly Regex SpecialRe = new Regex("番外|外傳|外传|特別篇|特别篇|短篇", RegexOptions.Compiled);
        static readonly Regex Spaces = new Regex("\\s+", RegexOptions.Compiled);

        static readonly string[] VolPatterns =
        {
            @"第\s*0*(\d{1,4})\s*[卷话話集]",
            @"[卷]\s*0*(\d{1,4})",
            @"\bv(?:ol)?\.?\s*0*(\d{1,4})\b",
            @"#\s*0*(\d{1,4})"
        };

        static readonly Dictionary<char, char> FullBad = new Dictionary<char, char>
        {
            {'：','_'},{'？','_'},{'＊','_'},{'／','_'},{'＼','_'},
            {'＜','_'},{'＞','_'},{'｜','_'},{'＂','_'},{'﹡','_'},
            {'　',' '}
        };

        // ---------------------------------------------------------- 文本
        public static string SafeName(string s, int maxLen)
        {
            if (string.IsNullOrEmpty(s)) return "Unknown";
            var sb = new StringBuilder(s.Length);
            foreach (var c in s) sb.Append(FullBad.ContainsKey(c) ? FullBad[c] : c);
            var t = HalfBad.Replace(sb.ToString(), "_");
            t = Spaces.Replace(t, " ").Trim(' ', '.', '-', '_');
            if (t.Length == 0) return "Unknown";
            return t.Length > maxLen ? t.Substring(0, maxLen) : t;
        }

        static readonly Regex JapanKana = new Regex("[\u3041-\u3096\u30a1-\u30fa\u30fc-\u30ff]", RegexOptions.Compiled);

        // ---------------------------------------------------------- 命名解析
        public static int? FindVolume(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            foreach (var p in VolPatterns)
            {
                var m = Regex.Match(text, p, RegexOptions.IgnoreCase);
                if (m.Success) return int.Parse(m.Groups[1].Value);
            }
            var m2 = Regex.Match(text, @"^\s*0*(\d{1,4})");
            if (m2.Success) return int.Parse(m2.Groups[1].Value);
            return null;
        }

        static string StripVol(string seg)
        {
            var t = Regex.Replace(seg, @"第\s*0*\d{1,4}\s*[卷话話集]", "");
            t = Regex.Replace(t, @"[卷]\s*0*\d{1,4}", "");
            t = Regex.Replace(t, @"\bv(?:ol)?\.?\s*0*\d{1,4}\b", "", RegexOptions.IgnoreCase);
            t = Regex.Replace(t, @"#\s*0*\d{1,4}", "");
            t = Regex.Replace(t, @"^\s*0*\d{1,4}", "");
            return t.Trim(' ', '-', '_', '·', '~', '～');
        }

        public static void SplitStem(string stem, out string series, out int? vol, out string label, out bool special)
        {
            var s = Regex.Replace(stem, @"\.(kepub|epub|cbz)$", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\.kepub$", "", RegexOptions.IgnoreCase);
            special = SpecialRe.IsMatch(s);
            series = ""; label = ""; vol = null;

            var m = Regex.Match(s, @"^\[[^\]]+\]\[([^\]]+)\](.*)$");
            if (m.Success)
            {
                series = m.Groups[1].Value.Trim();
                var rest = m.Groups[2].Value.Trim();
                vol = FindVolume(rest);
                label = StripVol(rest);
                return;
            }

            var parts = s.Split(new[] { " - " }, StringSplitOptions.RemoveEmptyEntries)
                         .Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            if (parts.Count >= 2)
            {
                series = Regex.Replace(parts[0], @"^\[[^\]]+\]", "").Trim();
                if (series.Length == 0) series = parts[0];

                List<string> body;
                if (parts.Count == 2 && FindVolume(parts[1]).HasValue) body = new List<string> { parts[1] };
                else body = parts.Skip(1).Take(parts.Count - 2).ToList();
                if (body.Count == 0) body = new List<string> { parts[1] };

                foreach (var seg in body)
                {
                    var v = FindVolume(seg);
                    if (v.HasValue && !vol.HasValue) { vol = v; label = StripVol(seg); }
                    else if (label.Length == 0) { label = StripVol(seg); if (label.Length == 0) label = seg.Trim(); }
                }
                return;
            }

            vol = FindVolume(s);
            var head = Regex.Split(s, @"[卷]\s*0*\d+|第\s*0*\d+\s*[卷话話]")[0];
            series = (head.Length > 0 ? head : s).Trim(' ', '-', '_');
        }

        /// <summary>
        /// 系列名比对用的键：转简体、去空白与标点、小写。
        /// 只用来判断「两个写法是不是同一个系列名的长短版本」，不参与任何命名。
        /// </summary>
        internal static string SeriesKey(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (var c in Chinese.ToSimplified(s, true).ToLowerInvariant())
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            return sb.ToString();
        }

        public static List<int> NaturalKey(string s)
        {
            var res = new List<int>();
            var sb = new StringBuilder();
            foreach (var c in s)
            {
                if (char.IsDigit(c)) sb.Append(c);
                else { if (sb.Length > 0) { res.Add(int.Parse(sb.ToString())); sb.Clear(); } res.Add(c); }
            }
            if (sb.Length > 0) res.Add(int.Parse(sb.ToString()));
            return res;
        }

        static int CompareNatural(string a, string b)
        {
            var ka = NaturalKey(a); var kb = NaturalKey(b);
            for (int i = 0; i < Math.Min(ka.Count, kb.Count); i++)
                if (ka[i] != kb[i]) return ka[i].CompareTo(kb[i]);
            return ka.Count.CompareTo(kb.Count);
        }

        public static void AssignVolumes(List<Item> items)
        {
            var groups = new Dictionary<string, List<Item>>();
            foreach (var it in items)
            {
                var key = it.Series + "\u0001" + (it.IsSpecial ? "1" : "0");
                if (!groups.ContainsKey(key)) groups[key] = new List<Item>();
                groups[key].Add(it);
            }

            foreach (var g in groups.Values)
            {
                var known = g.Where(x => x.Vol.HasValue).Select(x => x.Vol.Value).ToList();
                bool allKnown = known.Count == g.Count;
                bool unique = known.Distinct().Count() == known.Count;
                if (allKnown && unique) continue;

                if (known.Count == 0 || !unique)
                {
                    g.Sort((a, b) => CompareNatural(Path.GetFileNameWithoutExtension(a.Src),
                                                    Path.GetFileNameWithoutExtension(b.Src)));
                    for (int i = 0; i < g.Count; i++) g[i].Vol = i + 1;
                }
                else
                {
                    int max = known.Max();
                    var rest = g.Where(x => !x.Vol.HasValue)
                                .OrderBy(x => Path.GetFileNameWithoutExtension(x.Src), Comparer<string>.Create(CompareNatural))
                                .ToList();
                    foreach (var it in rest) it.Vol = ++max;
                }
            }
        }

        // ---------------------------------------------------------- OPF
        public static void ParseOpf(string xml, Dictionary<string, string> meta,
                                    Dictionary<string, string> manifest, List<string> spine)
        {
            var doc = XDocument.Parse(xml);
            var md = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "metadata");
            if (md != null)
            {
                foreach (var e in md.Elements())
                {
                    var ln = e.Name.LocalName;
                    var v = e.Value.Trim();
                    if (ln == "title" && !meta.ContainsKey("title") && v.Length > 0) meta["title"] = v;
                    else if (ln == "creator" && !meta.ContainsKey("writer") && v.Length > 0) meta["writer"] = v;
                    else if (ln == "publisher" && !meta.ContainsKey("publisher") && v.Length > 0) meta["publisher"] = v;
                    else if (ln == "date" && !meta.ContainsKey("date") && v.Length > 0) meta["date"] = v;
                    else if (ln == "language" && !meta.ContainsKey("language") && v.Length > 0) meta["language"] = v;
                    else if (ln == "description" && v.Length > 0) meta["summary"] = v;
                    else if (ln == "subject" && v.Length > 0)
                        meta["subject"] = meta.ContainsKey("subject") ? meta["subject"] + ", " + v : v;
                    /* dc:series：Mox/Kox 的电子书里这就是「这一套在站上的名字」。
                       文件名里的方括号经常是截短版（实测
                       `[Kox][EVA新世紀福音戰士劇場版破]Vol.01` 比 dc:series 少了
                       后半截 `Evangelion2.0分鏡集`），只认文件名就会把系列名截断。 */
                    else if (ln == "series" && v.Length > 0 && !meta.ContainsKey("series"))
                        meta["series"] = v;
                    else if (ln == "rights" && v.Length > 0) meta["rights"] = v;
                    else if (ln == "identifier")
                    {
                        var scheme = (string)e.Attribute(XName.Get("scheme", "http://www.idpf.org/2007/opf"));
                        if (scheme != null && !meta.ContainsKey("source_id") &&
                            (scheme.Equals("ISBN", StringComparison.OrdinalIgnoreCase) ||
                             scheme.Equals("MOXBID", StringComparison.OrdinalIgnoreCase)))
                            meta["source_id"] = scheme + ":" + v;
                    }
                    else if (ln == "meta")
                    {
                        var name = (string)e.Attribute("name");
                        var content = (string)e.Attribute("content");
                        if (name == "calibre:series" && content != null) meta["calibre_series"] = content.Trim();
                        else if (content != null &&
                                 (name == "comicconverter:origin" || name == "cc:origin"))
                            meta["origin"] = content.Trim();
                    }
                }
            }

            foreach (var e in doc.Descendants().Where(x => x.Name.LocalName == "item"))
            {
                var id = (string)e.Attribute("id");
                var href = (string)e.Attribute("href");
                if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(href) && !manifest.ContainsKey(id))
                    manifest[id] = href;
            }

            foreach (var e in doc.Descendants().Where(x => x.Name.LocalName == "itemref"))
            {
                var idref = (string)e.Attribute("idref");
                if (!string.IsNullOrEmpty(idref)) spine.Add(idref);
            }
        }

        static string NormZipPath(string baseDir, string href)
        {
            var combined = string.IsNullOrEmpty(baseDir) ? href : baseDir + "/" + href;
            var parts = new List<string>();
            foreach (var seg in combined.Split('/'))
            {
                if (seg == "." || seg.Length == 0) continue;
                if (seg == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
                else parts.Add(seg);
            }
            return string.Join("/", parts);
        }

        public static List<string> LoadPages(ZipArchive zip, Dictionary<string, string> manifest,
                                             List<string> spine, string opfPath, bool dropJunk)
        {
            var names = new HashSet<string>(zip.Entries.Select(e => e.FullName), StringComparer.Ordinal);
            var baseDir = opfPath.Contains("/") ? opfPath.Substring(0, opfPath.LastIndexOf('/')) : "";
            var pages = new List<string>();
            var imgRe = new Regex("<(?:img|image)\\b[^>]*?(?:src|xlink:href)\\s*=\\s*\"([^\"]+)\"", RegexOptions.Compiled);

            foreach (var idref in spine)
            {
                string href;
                if (!manifest.TryGetValue(idref, out href)) continue;
                var page = NormZipPath(baseDir, href);
                if (!names.Contains(page)) continue;

                string doc;
                try { doc = ReadText(zip.GetEntry(page)); }
                catch { continue; }

                var m = imgRe.Match(doc);
                if (!m.Success) continue;
                var src = m.Groups[1].Value.Trim();
                if (src.StartsWith("data:") || src.Contains("://")) continue;

                var dir = page.Contains("/") ? page.Substring(0, page.LastIndexOf('/')) : "";
                var img = NormZipPath(dir, src);
                if (!names.Contains(img)) continue;
                if (!ImgExt.Contains(Path.GetExtension(img).ToLowerInvariant())) continue;
                if (dropJunk && Junk.Contains(Path.GetFileName(img))) continue;
                pages.Add(img);
            }
            return pages;
        }

        public static string ReadText(ZipArchiveEntry e)
        {
            using (var s = e.Open())
            using (var r = new StreamReader(s, Encoding.UTF8, true))
                return r.ReadToEnd();
        }

        // ---------------------------------------------------------- 输出命名
        public static string SeriesFolder(Item it, Dictionary<string, object> cfg)
        {
            if (!string.IsNullOrWhiteSpace(it.OutFolder)) return SafeName(it.OutFolder.Trim(), 120);
            var name = it.Series;
            if (it.IsSpecial && GetStr(cfg, "special", "series") == "series")
                name = name + " " + GetStr(cfg, "special_suffix", "番外");
            return SafeName(name, 120);
        }

        public static string BuildFileName(Item it, Dictionary<string, object> cfg)
        {
            if (!string.IsNullOrWhiteSpace(it.OutFile))
            {
                var custom = Path.GetFileName(it.OutFile.Trim());
                var stem = custom.EndsWith(".cbz", StringComparison.OrdinalIgnoreCase)
                    ? custom.Substring(0, custom.Length - 4) : custom;
                if (stem.Length > 0) return SafeName(stem, 110) + ".cbz";
            }
            var tpl = GetStr(cfg, "name_template", "{series} v{vol:02d}");
            int vol = it.Vol ?? 1;
            var core = tpl.Replace("{series}", it.Series)
                          .Replace("{vol:02d}", vol.ToString("D2"))
                          .Replace("{vol3}", vol.ToString("D3"))
                          .Replace("{vol}", vol.ToString())
                          .Replace("{num}", vol.ToString());
            core = SafeName(core, 110);
            var label = GetBool(cfg, "keep_label", true) ? it.Label : "";
            if (!string.IsNullOrEmpty(label)) core = core + " (" + SafeName(label, 40) + ")";
            return core + ".cbz";
        }

        public static string BuildComicInfo(Item it, Dictionary<string, object> cfg, int pageCount)
        {
            int vol = it.Vol ?? 1;
            object number = vol;
            if (it.IsSpecial && GetStr(cfg, "special", "series") == "number" && GetStr(cfg, "target", "both") != "kavita")
                number = vol > 1 ? (object)(vol - 0.5) : 0.5;

            var lang = "zh";
            string l;
            if (it.Meta.TryGetValue("language", out l) && !string.IsNullOrEmpty(l))
                lang = (l == "zh-CN" || l == "zh-TW" || l == "zh-HK") ? "zh" : l;

            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n");
            sb.Append("<ComicInfo xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\">\n");
            var title = it.Title;
            if (title.Length == 0 && vol > 0 && !it.IsSpecial && GetBool(cfg, "volume_title_fallback", false))
                title = "卷 " + vol.ToString("D2", System.Globalization.CultureInfo.InvariantCulture);
            if (title.Length > 0) sb.Append("  <Title>").Append(Esc(title)).Append("</Title>\n");
            sb.Append("  <Series>").Append(Esc(it.Series)).Append("</Series>\n");
            /* KMOE Name：这一套书在 KMOE（原 Kxx.Moe）站上的名字。
               转换时先把「原名」存进来 —— 目录名为了合法会变成 `EVA_…`，原名只在这里还留着。
               注意用 RawSeries（未转简体）：站内搜索只认站上的繁体写法，
               写简体等于把这条线索废掉。刮削时若拿到站点书名，会用站点名覆盖。 */
            var kmoeName = string.IsNullOrEmpty(it.RawSeries) ? it.Series : it.RawSeries;
            if (!string.IsNullOrEmpty(kmoeName))
                sb.Append("  <KMOEName>").Append(Esc(kmoeName)).Append("</KMOEName>\n");
            sb.Append("  <Number>").Append(number).Append("</Number>\n");
            sb.Append("  <Volume>").Append(vol).Append("</Volume>\n");
            sb.Append("  <PageCount>").Append(pageCount).Append("</PageCount>\n");
            sb.Append("  <LanguageISO>").Append(Esc(lang)).Append("</LanguageISO>\n");
            // 阅读方向（Manga）不在这里判定：转换只看文件名与 OPF，猜出来的「右开/左开」
            // 十有八九是错的（中文版日漫会被判成左开）。方向统一由刮削页按来源资料写。

            AppendTag(sb, "Writer", it.Meta, "writer");
            AppendTag(sb, "Publisher", it.Meta, "publisher");
            AppendTag(sb, "Summary", it.Meta, "summary");
            AppendTag(sb, "Genre", it.Meta, "subject");

            /* 出版年份**不在转换时写**。
               EPUB 里的 dc:date 是压制站（Mox.moe）的**制作日期**，不是这本书的出版年：
               实测 EVA 原画集 OPF 写 2022，而它 2000 年就出了 —— 差 22 年。
               写进去以后，刮削端「每册日期优先」的规则会拿这个假年把 Bangumi 的真年份顶回去，
               于是写完再看还是 2022。用户的要求是「年份一律以 Bangumi 为准」，
               所以这里宁可不写：让刮削阶段用来源的日期填。
               有 `<Year>` 的书才叫「有日期」，转换产出的包一律算「还没日期」。 */

            if (it.IsSpecial) sb.Append("  <Format>Special</Format>\n");

            var notes = new List<string>();
            string sid, rights;
            if (it.Meta.TryGetValue("source_id", out sid) && !string.IsNullOrEmpty(sid)) notes.Add(sid);
            if (it.Meta.TryGetValue("rights", out rights) && !string.IsNullOrEmpty(rights)) notes.Add(rights);
            if (notes.Count > 0) sb.Append("  <Notes>").Append(Esc(string.Join(" | ", notes))).Append("</Notes>\n");

            sb.Append("</ComicInfo>");
            return sb.ToString();
        }

        static void AppendTag(StringBuilder sb, string tag, Dictionary<string, string> meta, string key)
        {
            string v;
            if (meta.TryGetValue(key, out v) && !string.IsNullOrEmpty(v))
                sb.Append("  <").Append(tag).Append(">").Append(Esc(v))
                  .Append("</").Append(tag).Append(">\n");
        }

        static string Esc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        }

        // ---------------------------------------------------------- 扫描
        public static List<Item> ScanSources(Dictionary<string, object> cfg, List<string> errors, Action<string> log)
        {
            var items = new List<Item>();
            var files = new List<string>();
            foreach (var s in GetList(cfg, "sources"))
            {
                if (!Directory.Exists(s)) continue;
                files.AddRange(Directory.GetFiles(s, "*.epub", SearchOption.AllDirectories)
                                        .OrderBy(x => x, StringComparer.Ordinal));
            }
            int limit = GetInt(cfg, "limit", 0);
            if (limit > 0 && files.Count > limit) files = files.Take(limit).ToList();

            bool useT2s = GetStr(cfg, "t2s", "tw2s").Length > 0;
            bool t2sLabel = GetBool(cfg, "t2s_label", true);
            bool dropJunk = GetBool(cfg, "drop_junk", true);

            foreach (var f in files)
            {
                try
                {
                    using (var fs = File.OpenRead(f))
                    using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
                    {
                        var opfEntry = zip.Entries.Where(e => e.FullName.ToLowerInvariant().EndsWith(".opf"))
                                                  .OrderBy(e => e.FullName.Length).FirstOrDefault();
                        if (opfEntry == null) throw new Exception("无 OPF");

                        var meta = new Dictionary<string, string>();
                        var manifest = new Dictionary<string, string>();
                        var spine = new List<string>();
                        ParseOpf(ReadText(opfEntry), meta, manifest, spine);
                        var pages = LoadPages(zip, manifest, spine, opfEntry.FullName, dropJunk);
                        if (pages.Count < 3) throw new Exception("页数异常(" + pages.Count + ")");

                        var stem = Regex.Replace(Path.GetFileName(f), @"\.(kepub\.)?epub$", "", RegexOptions.IgnoreCase);
                        string series, label; int? vol; bool special;
                        SplitStem(stem, out series, out vol, out label, out special);
                        var fileSeries = series;
                        /* 文件名里的方括号常是站上截短的版本：`[Kox][EVA新世紀福音戰士劇場版破]Vol.01`
                           比 OPF 的 dc:series 少了后半截 `Evangelion2.0分鏡集`。截短版是完整版的
                           前缀时改用完整版 —— 只认前缀，别的来源（dc:series 跟文件名没关系）不动，
                           否则会凭空改写本来正确的系列名。 */
                        string opfSeries;
                        if (meta.TryGetValue("series", out opfSeries))
                        {
                            var full = (opfSeries ?? "").Trim();
                            var shortKey = SeriesKey(series);
                            var fullKey = SeriesKey(full);
                            if (full.Length > 0 && fullKey.Length > shortKey.Length &&
                                fullKey.StartsWith(shortKey, StringComparison.Ordinal))
                                series = full;
                        }
                        if (string.IsNullOrEmpty(series))
                        {
                            string cs;
                            series = meta.TryGetValue("calibre_series", out cs) && cs.Length > 0 ? cs :
                                     meta.TryGetValue("title", out cs) ? cs : stem;
                        }

                        /* 站名（KMOEName）的候选：文件名里的方括号常是**站上截短版**，
                           空格还被压掉了 —— 实测 `[Kox][EVA新世紀福音戰士劇場版破]Vol.01`
                           搜 KMOE 只出 2 条、一条都不对；带空格的全名才精确命中。
                           所以按「opf 的 dc:series → 目录名（同一系列但更完整 / 带空格）→ 文件名」取。

                           注意「更完整」有两种：**长出来的**（截短版 → 全名）和**等长但带空格的**
                           （OPF 把空格全吃掉：`…劇場版破Evangelion2.0分鏡集`，而目录名是
                           `…劇場版 破 Evangelion 2.0 分鏡集`）。以前只认前者，
                           于是这类书写出去的 KMOEName 中间缺空格，站内搜索一条都搜不到
                           （实测缺空格 0 条、带空格 1 条精准命中）。 */
                        string rawSeries = (series ?? "").Trim();
                        string opfName;
                        if (meta.TryGetValue("series", out opfName) && !string.IsNullOrEmpty(opfName))
                            rawSeries = opfName.Trim();
                        var dirName = Path.GetFileName(Path.GetDirectoryName(f));
                        if (!string.IsNullOrEmpty(dirName))
                        {
                            var dn = Regex.Replace(dirName.Trim(), @"[\s\-_]*[vV](?:ol)?\.?\s*\d+$", "").Trim();
                            var sk = SeriesKey(rawSeries);
                            var dk = SeriesKey(dn);
                            /* 不该拿目录名覆盖的情况只有一个：两者根本不是同一个系列。
                               key 相同 = 同一串字，只差空格/冒号这类合法化字符 —— 这时
                               **谁带空格就留谁**（带空格的那份才是站上的写法）。 */
                            var sameKey = sk.Length > 0 && sk == dk;
                            var grows = sk.Length > 0 && dk.Length > sk.Length
                                        && dk.StartsWith(sk, StringComparison.Ordinal);
                            if (dn.Length > 0 && ((sameKey && dn.Length > rawSeries.Length) || grows))
                            {
                                rawSeries = dn;
                                /* 系列名（显示/写入 <Series> 的那个）也一起用站上写法：
                                   它是 OPF/文件名那版，空格同样被吃掉
                                   （`EVA新世纪福音战士剧场版破Evangelion2.0分镜集`）。
                                   两个 key 相同 = 同一串字，换成带空格的不改变「是哪本书」，
                                   只是把显示和侧车写得好读、也好再拿去搜。 */
                                if (sameKey) series = dn;
                            }
                        }
                        /* 全角冒号转半角：KMOE 站名是 `EVA:碇真嗣偵探日記`，全角那版搜出来是别的条目 */
                        rawSeries = rawSeries.Replace('：', ':').Trim();

                        string title;
                        var it = new Item
                        {
                            Src = f,
                            IsSpecial = special,
                            Pages = pages.Count,
                            Vol = vol
                        };
                        /* 系列名保留**原名**，不做合法化：`EVA:碇真嗣侦探日记` 里的冒号只是文件名不允许，
                           元数据里没有这个限制。以前这里也过了一遍 SafeName，于是 `:` 变成 `_`，
                           「EVA_碇真嗣侦探日记」被当成真名写进 ComicInfo，之后再也无法还原。
                           目录名与文件名该合法化，那里各自还有一次 SafeName。 */
                        it.Series = useT2s ? Chinese.ToSimplified(series ?? "", true).Trim()
                                           : (series ?? "").Trim();
                        /* 全角冒号同样要转半角：`EVA：碇真嗣侦探日记` 的「：」是文件名合法化
                           留下的痕迹（当年 `:` 在文件名里不合法），元数据里没这个限制。
                           RawSeries 上面已经转过，这里漏掉的话就变成「站名是半角、
                           系列名是全角」，同一个系列在库里两个写法。 */
                        it.Series = it.Series.Replace('：', ':').Trim();
                        /* 站名留原样（繁体 + 原有空格/冒号）：KMOE 只认自己站上的写法，
                           简体名或截短名搜不到。刮削时拿到站点书名会覆盖它。 */
                        it.RawSeries = rawSeries;
                        if (it.Series.Length == 0) it.Series = "Unknown";
                        it.Label = (useT2s && t2sLabel) ? Chinese.ToSimplified(label, true) : label;
                        meta.TryGetValue("title", out title);
                        it.Title = Scrape.CleanTitle(title, it.Series, rawSeries, opfSeries, fileSeries);
                        if (useT2s) it.Title = Chinese.ToSimplified(it.Title, true);

                        foreach (var k in new[] { "writer", "publisher", "summary", "subject" })
                        {
                            string v;
                            if (meta.TryGetValue(k, out v))
                                it.Meta[k] = useT2s ? Chinese.ToSimplified(v, true) : v;
                        }
                        foreach (var k in new[] { "date", "language", "source_id", "rights", "origin" })
                        {
                            string v;
                            if (meta.TryGetValue(k, out v)) it.Meta[k] = v;
                        }

                        items.Add(it);
                    }
                }
                catch (Exception ex)
                {
                    errors.Add(Path.GetFileName(f) + "：" + ex.Message);
                }
            }

            AssignVolumes(items);
            return items;
        }

        // ---------------------------------------------------------- 配置取值
        public static string GetStr(Dictionary<string, object> c, string k, string def)
        {
            object v;
            if (c != null && c.TryGetValue(k, out v) && v != null)
            {
                var s = v.ToString();
                return s.Length > 0 ? s : def;
            }
            return def;
        }

        public static bool GetBool(Dictionary<string, object> c, string k, bool def)
        {
            object v;
            if (c == null || !c.TryGetValue(k, out v) || v == null) return def;
            if (v is bool) return (bool)v;
            bool r;
            return bool.TryParse(v.ToString(), out r) ? r : def;
        }

        public static int GetInt(Dictionary<string, object> c, string k, int def)
        {
            object v;
            if (c == null || !c.TryGetValue(k, out v) || v == null) return def;
            try { return Convert.ToInt32(v); } catch { return def; }
        }

        public static List<string> GetList(Dictionary<string, object> c, string k)
        {
            var res = new List<string>();
            object v;
            if (c == null || !c.TryGetValue(k, out v) || v == null) return res;
            var arr = v as object[];
            if (arr != null) { foreach (var o in arr) if (o != null) res.Add(o.ToString()); return res; }
            var arr2 = v as System.Collections.ArrayList;
            if (arr2 != null) { foreach (var o in arr2) if (o != null) res.Add(o.ToString()); return res; }
            var s = v.ToString();
            if (s.Length > 0) res.Add(s);
            return res;
        }

        /// <summary>把 JSON 里的 items 数组转成字典列表（兼容 object[] / ArrayList）。</summary>
        public static List<Dictionary<string, object>> ItemList(object raw)
        {
            var res = new List<Dictionary<string, object>>();
            if (raw == null) return res;
            var arr = raw as object[];
            if (arr == null)
            {
                var al = raw as System.Collections.ArrayList;
                if (al != null) arr = al.Cast<object>().ToArray();
            }
            if (arr == null) return res;
            foreach (var o in arr)
            {
                var d = o as Dictionary<string, object>;
                if (d != null) res.Add(d);
            }
            return res;
        }

        /// <summary>
        /// 按路径筛选源条目，并把转换页手动改过的结果（系列名 / 卷 / 番外 / 标题 / 标签 / 输出文件夹与文件名）盖上去。
        /// 返回只包含 items 列表里出现过的文件；rawItems 为 null 表示没有筛选（旧接口走全量）。
        /// </summary>
        public static List<Item> ApplyOverrides(List<Item> items, object rawItems)
        {
            var overrides = ItemList(rawItems);
            if (overrides.Count == 0) return new List<Item>();
            var map = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
            foreach (var o in overrides)
            {
                var path = GetStr(o, "path", "").Trim();
                if (path.Length == 0) continue;
                try { path = Path.GetFullPath(path); } catch { }
                map[path] = o;
            }
            var res = new List<Item>();
            foreach (var it in items)
            {
                string key;
                try { key = Path.GetFullPath(it.Src); } catch { key = it.Src; }
                Dictionary<string, object> ov;
                if (!map.TryGetValue(key, out ov)) continue;

                if (ov.ContainsKey("series"))
                {
                    var series = GetStr(ov, "series", "").Trim();
                    if (series.Length > 0) { it.Series = series; it.RawSeries = series; }
                }
                if (ov.ContainsKey("vol"))
                {
                    var vs = ov["vol"] == null ? "" : ov["vol"].ToString().Trim();
                    int n;
                    if (int.TryParse(vs, out n) && n >= 0) it.Vol = n;
                    else if (vs.Length == 0) it.Vol = null;
                }
                if (ov.ContainsKey("special")) it.IsSpecial = GetBool(ov, "special", it.IsSpecial);
                if (ov.ContainsKey("title")) it.Title = GetStr(ov, "title", "").Trim();
                if (ov.ContainsKey("label")) it.Label = GetStr(ov, "label", "").Trim();
                it.OutFolder = GetBool(ov, "folderEdited", false) ? GetStr(ov, "folder", "").Trim() : "";
                it.OutFile = GetBool(ov, "fileEdited", false) ? GetStr(ov, "file", "").Trim() : "";
                res.Add(it);
            }
            return res;
        }

        static int CountZipImages(ZipArchive zip)
        {
            int n = 0;
            foreach (var e in zip.Entries)
            {
                if (e.FullName.EndsWith("/")) continue;
                var ext = Path.GetExtension(e.FullName).ToLowerInvariant();
                if (ext == ".jpg" || ext == ".jpeg" || ext == ".png" || ext == ".webp"
                    || ext == ".gif" || ext == ".bmp" || ext == ".avif") n++;
            }
            return n;
        }

        /// <summary>格式互转模式的扫描：列出源目录里的 CBZ 及其现有元数据，供转换页按系列多选。</summary>
        public static List<Item> ScanRepack(Dictionary<string, object> cfg, List<string> errors, Action<string> log)
        {
            var files = new List<string>();
            foreach (var s in GetList(cfg, "sources"))
            {
                if (string.IsNullOrEmpty(s) || !Directory.Exists(s)) continue;
                files.AddRange(Directory.GetFiles(s, "*.cbz", SearchOption.AllDirectories));
            }
            files = files.OrderBy(x => x, StringComparer.Ordinal).ToList();
            int limit = GetInt(cfg, "limit", 0);
            if (limit > 0 && files.Count > limit) files = files.Take(limit).ToList();
            if (log != null) log("找到 " + files.Count + " 个 CBZ");

            var items = new List<Item>();
            foreach (var f in files)
            {
                try
                {
                    Metadata meta = null;
                    int pages = 0;
                    using (var fs = File.OpenRead(f))
                    using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
                    {
                        meta = ComicInfo.ReadFromArchive(zip);
                        pages = CountZipImages(zip);
                    }
                    var series = meta != null && !string.IsNullOrWhiteSpace(meta.Series)
                        ? meta.Series.Trim() : Path.GetFileName(Path.GetDirectoryName(f) ?? "");
                    int vol = 1;
                    if (meta != null)
                    {
                        double d;
                        if (double.TryParse(meta.Volume, System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture, out d)) vol = (int)d;
                    }
                    var fmt = meta == null ? "" : (meta.Format ?? "");
                    bool special = !string.IsNullOrEmpty(fmt)
                        && fmt.IndexOf("special", StringComparison.OrdinalIgnoreCase) >= 0;
                    items.Add(new Item
                    {
                        Src = f,
                        Series = series,
                        RawSeries = series,
                        Vol = vol,
                        IsSpecial = special,
                        Pages = pages,
                        Label = special ? "SP" : "V" + vol.ToString("D2"),
                        Title = meta == null ? "" : (meta.Title ?? "")
                    });
                }
                catch (Exception ex)
                {
                    errors.Add(Path.GetFileName(f) + "：" + ex.Message);
                }
            }
            return items;
        }

        /// <summary>格式互转的目标文件夹 / 文件名（与 Repack.RepackOne 保持一致，供扫描结果展示）。</summary>
        public static string RepackFolder(Item it)
        {
            return SafeName(it.Series, 120);
        }

        public static string RepackFileName(Item it, Dictionary<string, object> cfg)
        {
            var tpl = GetStr(cfg, "target", "both") == "komga"
                ? GetStr(cfg, "name_template_komga", "{series} #{vol3}")
                : GetStr(cfg, "name_template", "{series} v{vol:02d}");
            int vol = it.Vol ?? 1;
            var core = tpl.Replace("{series}", it.Series)
                          .Replace("{vol:02d}", vol.ToString("D2"))
                          .Replace("{vol3}", vol.ToString("D3"))
                          .Replace("{vol}", vol.ToString())
                          .Replace("{num}", vol.ToString());
            core = SafeName(core, 110);
            return core + ".cbz";
        }

        // ---------------------------------------------------------- 转换
        public static ConvertResult ConvertOne(Item it, Dictionary<string, object> cfg, Action<string> log)
        {
            var res = new ConvertResult { Series = it.Series, Vol = it.Vol ?? 1 };
            var outRoot = GetStr(cfg, "out", "");
            var folder = Path.Combine(outRoot, SeriesFolder(it, cfg));
            var dst = Path.Combine(folder, BuildFileName(it, cfg));
            res.Dst = dst;

            if (File.Exists(dst) && !GetBool(cfg, "overwrite", false)) { res.Skip = true; return res; }

            var tmp = dst + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(folder);
                using (var src = ZipFile.OpenRead(it.Src))
                {
                    var opfEntry = src.Entries.Where(e => e.FullName.ToLowerInvariant().EndsWith(".opf"))
                                              .OrderBy(e => e.FullName.Length).FirstOrDefault();
                    var meta = new Dictionary<string, string>();
                    var manifest = new Dictionary<string, string>();
                    var spine = new List<string>();
                    ParseOpf(ReadText(opfEntry), meta, manifest, spine);
                    var pages = LoadPages(src, manifest, spine, opfEntry.FullName, GetBool(cfg, "drop_junk", true));
                    if (pages.Count == 0) throw new InvalidDataException("没有找到可转换的图片");
                    res.Pages = pages.Count;

                    var level = GetStr(cfg, "compress", "store") == "deflate"
                                ? CompressionLevel.Optimal : CompressionLevel.NoCompression;

                    using (var fs = File.Create(tmp))
                    using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                    {
                        for (int i = 0; i < pages.Count; i++)
                        {
                            var entry = zip.CreateEntry((i + 1).ToString("D4") + Path.GetExtension(pages[i]).ToLowerInvariant(), level);
                            using (var es = entry.Open())
                            using (var ss = src.GetEntry(pages[i]).Open())
                                ss.CopyTo(es);
                        }
                        var ci = zip.CreateEntry("ComicInfo.xml", CompressionLevel.Optimal);
                        using (var es = ci.Open())
                        {
                            var bytes = new UTF8Encoding(false).GetBytes(BuildComicInfo(it, cfg, pages.Count));
                            es.Write(bytes, 0, bytes.Length);
                        }
                    }
                }
                if (!CommitArchive(tmp, dst, GetBool(cfg, "overwrite", false))) { res.Skip = true; return res; }
                res.Mb = Math.Round(new FileInfo(dst).Length / 1048576.0, 1);
            }
            catch (Exception ex)
            {
                res.Err = ex.Message;
            }
            finally { RemoveTemp(tmp); }
            return res;
        }

        internal static bool CommitArchive(string tmp, string path, bool overwrite = true)
        {
            if (!overwrite)
            {
                try { File.Move(tmp, path); }
                catch (IOException) when (File.Exists(path)) { return false; }
            }
            else if (File.Exists(path)) File.Replace(tmp, path, null, true);
            else File.Move(tmp, path);
            return true;
        }

        internal static void RemoveTemp(string path)
        {
            try { File.Delete(path); } catch { }
        }
    }
}

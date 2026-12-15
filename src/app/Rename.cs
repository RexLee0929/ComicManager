using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace ComicManager
{
    /// <summary>
    /// 按模板重命名：**原地改**现有系列文件夹的名字 + 每一本的文件名。
    /// 文件夹名和文件名各有独立模板（v2.1.2 起拆开），互不影响；
    /// 另外可以按规则把空格 / 冒号换成别的字符——漫画标题里这两样最容易让播放器、
    /// 网盘、脚本犯难，但中文明明又需要空格，所以做成开关，谁需要谁开。
    ///
    /// 文件永远不出原来的那个系列目录：模板只决定「文件夹叫什么」「每本文件叫什么」，
    /// 不是「把书搬到哪去」。
    /// </summary>
    public static class Renamer
    {
        /// <summary>文件夹名模板默认值：就叫系列名。</summary>
        public const string DefaultDirTemplate = "{series}";

        /// <summary>文件名模板默认值：V01 / SP01。</summary>
        public const string DefaultFileTemplate = "{prefix}{id}";

        /// <summary>模板里能用的变量，界面上直接列给用户看（变量名不分大小写）。</summary>
        public static readonly string[] Vars =
        {
            "{series}", "{zh}", "{orig}", "{en}", "{prefix}", "{seq}", "{id}", "{id3}",
            "{vol}", "{num}", "{title}", "{year}"
        };

        /// <summary>`{xxx}` 或 `{xxx:3}`：变量名 + 可选的补零位数。</summary>
        static readonly Regex VarRe = new Regex(@"\{([A-Za-z0-9_]+)(?::(\d{1,2}))?\}", RegexOptions.Compiled);

        /// <summary>一次重命名用到的系列级信息。</summary>
        public sealed class Ctx
        {
            public string Series = "";
            public string Chinese = "";     // 中文名
            public string Original = "";    // 原名（日 / 韩）
            public string English = "";     // 英文名
            public string Year = "";
        }

        /// <summary>两个模板 + 三条字符替换规则（空字符串 = 这条不生效）。</summary>
        public sealed class Opts
        {
            public string DirTemplate = DefaultDirTemplate;
            public string FileTemplate = DefaultFileTemplate;

            /// <summary>文件夹名里的空格换成什么；空 = 保留空格。</summary>
            public string DirSpace = "";

            /// <summary>文件名里的空格换成什么；空 = 保留空格。</summary>
            public string FileSpace = "";

            /// <summary>冒号（半角 / 全角）换成什么；空 = 保留冒号（最后会被清成下划线）。</summary>
            public string Colon = "";
        }

        /// <summary>
        /// 渲染**一段**名字（不分路径）。变量值只给「数字本身」：{id} = 01、{id3} = 001、
        /// {prefix} = V / SP；{seq} 按类型选取正传卷号或番外编号。
        /// </summary>
        public static string Render(string template, Ctx ctx, string label, string volume,
                                    string number, string title)
        {
            var c = ctx ?? new Ctx();
            var t = template ?? "";
            if (t.Trim().Length == 0) return "";     // 空模板 = 这一段不写东西（保留原名）

            var s = string.IsNullOrEmpty(c.Series) ? "未命名系列" : c.Series;

            var prefix = (label ?? "").Trim().StartsWith("SP", StringComparison.OrdinalIgnoreCase)
                ? "SP" : "V";
            var digits = Digits(volume, number, label);

            var r = VarRe.Replace(t, delegate(Match m)
            {
                var key = m.Groups[1].Value.ToLowerInvariant();
                int pad = 0;
                if (m.Groups[2].Success) int.TryParse(m.Groups[2].Value, out pad);

                switch (key)
                {
                    case "series": return s;
                    case "zh": case "cn": case "chinese": return c.Chinese ?? "";
                    case "orig": case "original": case "jp": case "ja": return c.Original ?? "";
                    case "en": case "eng": case "english": return c.English ?? "";
                    case "year": return c.Year ?? "";
                    case "title": return title ?? "";
                    case "label": return label ?? "";              // 旧变量：V01 / SP01
                    case "prefix": case "type": return prefix;
                    case "volume": case "vol": return Pad(volume, pad);
                    case "number": case "num": case "issue": return Pad(number, pad);
                    case "seq": return Pad(Sequence(prefix, label, volume, number), pad > 0 ? pad : 2);
                    case "id": return Pad(digits, pad > 0 ? pad : 2);   // 默认两位：01
                    case "id3": return Pad(digits, 3);                 // 三位：001
                    case "id2": return Pad(digits, 2);
                }
                return m.Value;   // 不认识的变量原样留着，用户一眼能看出自己写错了
            });

            return r;
        }

        /// <summary>取这一本的「号」：优先卷号，其次话号；都没有就从册号 V01/SP01 里抠数字。</summary>
        static string Digits(string volume, string number, string label)
        {
            if (!string.IsNullOrEmpty(volume)) return volume.Trim();
            if (!string.IsNullOrEmpty(number)) return number.Trim();
            return LabelDigits(label);
        }

        static string Sequence(string prefix, string label, string volume, string number)
        {
            // 番外卷号可能是 0，不能拿它顶替番外自身的编号。
            var value = prefix == "SP" ? number : volume;
            return string.IsNullOrWhiteSpace(value) ? LabelDigits(label) : value.Trim();
        }

        static string LabelDigits(string label)
        {
            var m = Regex.Match(label ?? "", @"\d{1,4}");
            return m.Success ? m.Value : "";
        }

        /// <summary>按位数补零；pad = 0 表示保持原样。</summary>
        static string Pad(string v, int pad)
        {
            var s = (v ?? "").Trim();
            if (pad <= 0 || s.Length == 0) return s;
            if (s.Length >= pad) return s;
            return s.PadLeft(pad, '0');
        }

        /// <summary>
        /// 把渲染结果变成一段**合法名字**：先按用户的规则换掉冒号和空格，
        /// 再把 Windows 不认的字符换成下划线，最后收掉悬空的分隔符。
        /// 冒号连同两侧空格一起换，否则「A: B」会变成「A_ B」这种半截货。
        /// </summary>
        public static string Name(string raw, string spaceRepl, string colonRepl)
        {
            var t = raw ?? "";

            // 冒号（半角 / 全角）连同两侧空格一起换。没开规则时也得换 ——
            // Windows 不允许名字里带冒号，留给后面「非法字符→下划线」会留下「序章_ 开始」这种半截空格。
            var colonTo = string.IsNullOrEmpty(colonRepl) ? "_" : colonRepl;
            t = Regex.Replace(t, @"[ \t\u00A0]*[:：][ \t\u00A0]*", colonTo.Replace("$", "$$"));

            if (!string.IsNullOrEmpty(spaceRepl))
                t = Regex.Replace(t, @"[ \t\u00A0]+", spaceRepl.Replace("$", "$$"));

            var sb = new StringBuilder(t.Length);
            foreach (var ch in t)
            {
                // 名字里不该再出现任何路径分隔符或非法字符
                if (ch < 32 || "\\/:*?\"<>|".IndexOf(ch) >= 0) sb.Append('_');
                else sb.Append(ch);
            }

            return Tidy(sb.ToString());
        }

        /// <summary>
        /// 名字里某个变量为空时会留下悬空的分隔符（`V02 -`、`系列 ()`），这里收干净。
        /// 不处理的话，{title} 为空的系列会得到一堆以「 -」结尾的文件名。
        /// </summary>
        static string Tidy(string seg)
        {
            var t = seg;
            for (int i = 0; i < 3; i++)
            {
                t = Regex.Replace(t, @"\s+", " ").Trim();
                t = Regex.Replace(t, @"\(\s*\)|（\s*）|\[\s*\]", "");
                t = t.Trim(' ', '-', '_', '.', '·', '—');
            }
            return t;
        }

        public sealed class Item
        {
            public string Src = "";
            public string Dst = "";
            public string Note = "";
            public bool Same { get { return string.Equals(Src, Dst, StringComparison.OrdinalIgnoreCase); } }
        }

        /// <summary>一次重命名的计划：文件夹名（可选）和每一本的新文件名。</summary>
        public sealed class Plan
        {
            /// <summary>现在的系列目录。</summary>
            public string DirSrc = "";

            /// <summary>要改成的新目录；空 = 文件夹名不用动。</summary>
            public string DirDst = "";

            /// <summary>文件夹层面的说明（目标已存在之类），不为空时只改文件名。</summary>
            public string Note = "";

            public readonly List<Item> Items = new List<Item>();
        }

        /// <summary>
        /// 算目标路径。文件夹名用 DirTemplate 渲染一次，文件名用 FileTemplate 逐本渲染；
        /// 文件始终留在系列目录里，不会因为模板被搬到别的地方。
        /// </summary>
        public static Plan Build(Opts o, Ctx ctx, string seriesDir, List<KeyValuePair<string, string>> files)
        {
            if (o == null) o = new Opts();
            ctx = ctx ?? new Ctx();
            var plan = new Plan { DirSrc = seriesDir };
            if (files == null || files.Count == 0) return plan;

            seriesDir = Full(seriesDir);
            plan.DirSrc = seriesDir;

            var root = Path.GetDirectoryName(seriesDir.TrimEnd('\\'));
            if (string.IsNullOrEmpty(root)) root = seriesDir;

            // ---- 文件夹名 ----
            var dirName = Name(Render(o.DirTemplate, ctx, "", "", "", ""), o.DirSpace, o.Colon);
            var workDir = seriesDir;
            if (dirName.Length == 0) dirName = Path.GetFileName(seriesDir.TrimEnd('\\'));

            var target = Path.Combine(root, dirName).TrimEnd('\\');
            var current = seriesDir.TrimEnd('\\');

            if (string.Equals(target, current, StringComparison.Ordinal))
            {
                plan.DirDst = "";                       // 名字一样，不用动
            }
            else if (string.Equals(target, current, StringComparison.OrdinalIgnoreCase))
            {
                plan.DirDst = target;                   // 只差大小写：仍要改（走临时名）
                workDir = target;
            }
            else if (Directory.Exists(target))
            {
                // 目标文件夹已经存在：不动文件夹，改成「在当前文件夹里改文件名」，
                // 免得把两批书混在一起
                plan.Note = "目标文件夹「" + Path.GetFileName(target) + "」已存在，本次只改文件名";
            }
            else
            {
                plan.DirDst = target;
                workDir = target;
            }

            // ---- 文件名 ----
            foreach (var f in files)
            {
                if (string.IsNullOrEmpty(f.Key)) continue;

                var parts = (f.Value ?? "").Split('|');
                var label = parts.Length > 0 ? parts[0] : "";
                var vol = parts.Length > 1 ? parts[1] : "";
                var num = parts.Length > 2 ? parts[2] : "";
                var title = parts.Length > 3 ? parts[3] : "";

                var src = Full(f.Key);
                // 模板留空 = 保持原名（照样过一遍空格 / 冒号规则）
                var rawName = Render(o.FileTemplate, ctx, label, vol, num, title);
                if (rawName.Trim().Length == 0) rawName = Path.GetFileNameWithoutExtension(src);
                var name = Name(rawName, o.FileSpace, o.Colon);
                if (name.Length == 0) name = "未命名";

                plan.Items.Add(new Item
                {
                    Src = src,
                    Dst = Path.Combine(workDir, name + Path.GetExtension(src))
                });
            }

            return plan;
        }

        /// <summary>统一成完整路径：E:/lib 与 E:\lib 混着写时，字符串比较会把「没变」当成「变了」。</summary>
        static string Full(string p)
        {
            if (string.IsNullOrEmpty(p)) return p;
            try { return Path.GetFullPath(p); } catch { return p; }
        }

        /// <summary>
        /// 执行：先改文件夹，再逐本改名。只在目标不存在时才动手，冲突一律跳过并报出来，不覆盖任何已有文件。
        /// 文件夹改名失败就整组停下 —— 文件路径都是按新文件夹算的，硬改会把书搬到不存在的位置。
        /// </summary>
        public static Dictionary<string, object> Apply(Plan plan, Action<string, string> log)
        {
            int moved = 0, skipped = 0, failed = 0;
            string err = "";
            string curDir = plan.DirSrc;

            if (plan != null && !string.IsNullOrEmpty(plan.DirDst) && !string.IsNullOrEmpty(plan.DirSrc))
            {
                try
                {
                    var dst = plan.DirDst;
                    if (Directory.Exists(dst))
                    {
                        // 只差大小写：Windows 不允许「改成同名但不同大小写」，借一个临时名走两步
                        if (!string.Equals(dst, plan.DirSrc, StringComparison.OrdinalIgnoreCase))
                            throw new IOException("目标文件夹已存在");
                        var tmp = dst + ".renaming";
                        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                        Directory.Move(plan.DirSrc, tmp);
                        Directory.Move(tmp, dst);
                    }
                    else Directory.Move(plan.DirSrc, dst);

                    curDir = dst;
                    if (log != null)
                        log("文件夹 " + Path.GetFileName(plan.DirSrc) + " → " + Path.GetFileName(dst), "i");
                }
                catch (Exception ex)
                {
                    err = "文件夹改名失败：" + ex.Message;
                    if (log != null) log(err + "（这一组没有动）", "e");
                    return new Dictionary<string, object>
                    {
                        {"ok", false}, {"moved", 0}, {"skipped", 0}, {"failed", plan.Items.Count},
                        {"folder", ""}, {"err", err}
                    };
                }
            }

            if (plan != null)
            foreach (var it in plan.Items)
            {
                try
                {
                    // 文件夹改过名以后，源文件也跟着换了目录
                    var src = Path.Combine(curDir, Path.GetFileName(it.Src));
                    if (string.Equals(src, it.Dst, StringComparison.Ordinal)) { skipped++; continue; }
                    if (string.Equals(src, it.Dst, StringComparison.OrdinalIgnoreCase))
                    {
                        // 只差大小写：借临时名走两步，否则 Windows 认为「目标已存在」
                        var tmp = it.Dst + ".renaming";
                        File.Move(src, tmp);
                        File.Move(tmp, it.Dst);
                        moved++;
                        if (log != null) log("改名 " + Path.GetFileName(src) + " → " + Path.GetFileName(it.Dst), "i");
                        continue;
                    }

                    if (!File.Exists(src)) { failed++; it.Note = "源文件不存在"; continue; }
                    if (File.Exists(it.Dst))
                    {
                        failed++; it.Note = "目标已存在，跳过";
                        if (log != null) log("跳过 " + Path.GetFileName(it.Dst) + "：同名文件已存在", "w");
                        continue;
                    }

                    var dir = Path.GetDirectoryName(it.Dst);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                    File.Move(src, it.Dst);
                    moved++;
                    if (log != null) log("改名 " + Path.GetFileName(src) + " → " + Path.GetFileName(it.Dst), "i");
                }
                catch (Exception ex)
                {
                    failed++;
                    it.Note = ex.Message;
                    if (log != null) log("改名失败 " + Path.GetFileName(it.Src) + "：" + ex.Message, "e");
                }
            }

            if (log != null) log("重命名完成：改了 " + moved + " 个，未变 " + skipped + "，失败 " + failed,
                                 failed > 0 ? "w" : "s");

            return new Dictionary<string, object>
            {
                {"ok", true}, {"moved", moved}, {"skipped", skipped}, {"failed", failed},
                {"folder", plan == null ? "" : plan.DirDst}, {"err", err}
            };
        }
    }
}

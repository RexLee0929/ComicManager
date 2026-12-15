using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace ComicManager
{
    /// <summary>已有 CBZ 在 Kavita / Komga 命名规则间互转，图片字节不动。</summary>
    public static class Repack
    {
        public static string RepackOne(string path, Dictionary<string, object> cfg)
        {
            string infoXml = null;
            using (var src = ZipFile.OpenRead(path))
            {
                var ci = src.Entries.FirstOrDefault(e =>
                    Path.GetFileName(e.FullName).Equals("ComicInfo.xml", StringComparison.OrdinalIgnoreCase));
                if (ci == null) return "无 ComicInfo.xml";
                infoXml = Core.ReadText(ci);
            }

            var doc = XDocument.Parse(infoXml, LoadOptions.PreserveWhitespace);
            var root = doc.Root;
            if (root == null || root.Name.LocalName != "ComicInfo") return "ComicInfo.xml 格式无效";
            var ns = root.Name.Namespace;
            var series = ((string)root.Element(ns + "Series") ?? "").Trim();
            if (series.Length == 0) series = Path.GetFileName(Path.GetDirectoryName(path));
            double d;
            var vol = double.TryParse((string)root.Element(ns + "Volume"), out d) ? (int)d : 1;

            var tpl = Core.GetStr(cfg, "target", "both") == "komga"
                ? Core.GetStr(cfg, "name_template_komga", "{series} #{vol3}")
                : Core.GetStr(cfg, "name_template", "{series} v{vol:02d}");

            var core = tpl.Replace("{series}", series)
                          .Replace("{vol:02d}", vol.ToString("D2"))
                          .Replace("{vol3}", vol.ToString("D3"))
                          .Replace("{vol}", vol.ToString())
                          .Replace("{num}", vol.ToString());
            core = Core.SafeName(core, 110);

            var outRoot = Core.GetStr(cfg, "out", "");
            if (outRoot.Length == 0) outRoot = Path.GetDirectoryName(path);
            var dst = Path.Combine(outRoot, Core.SafeName(series, 120), core + ".cbz");

            if (string.Equals(Path.GetFullPath(dst), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                return "same";

            Directory.CreateDirectory(Path.GetDirectoryName(dst));

            root.SetElementValue(ns + "Number", vol);

            var level = Core.GetStr(cfg, "compress", "store") == "deflate"
                ? CompressionLevel.Optimal : CompressionLevel.NoCompression;

            var tmp = dst + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                if (File.Exists(dst) && !Core.GetBool(cfg, "overwrite", false)) return "skip";
                using (var src = ZipFile.OpenRead(path))
                using (var fs = File.Create(tmp))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    foreach (var e in src.Entries)
                    {
                        if (e.FullName.EndsWith("/")) continue;
                        if (Path.GetFileName(e.FullName).Equals("ComicInfo.xml", StringComparison.OrdinalIgnoreCase)) continue;
                        var ne = zip.CreateEntry(e.FullName, level);
                        using (var os = ne.Open())
                        using (var ss = e.Open()) ss.CopyTo(os);
                    }
                    using (var os = zip.CreateEntry("ComicInfo.xml", CompressionLevel.Optimal).Open())
                    using (var writer = new StreamWriter(os, new UTF8Encoding(false)))
                        doc.Save(writer, SaveOptions.DisableFormatting);
                }
                return Core.CommitArchive(tmp, dst, Core.GetBool(cfg, "overwrite", false)) ? null : "skip";
            }
            finally { Core.RemoveTemp(tmp); }
        }
    }
}

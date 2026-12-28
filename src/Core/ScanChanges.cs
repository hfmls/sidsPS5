using System;
using System.Collections.Generic;
using System.Linq;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Core
{
    // Guardar apenas as diferenças da última leitura, sem duplicar o inventário.
    class ScanChanges
    {
        public List<string> Added { get; set; } = new List<string>();
        public List<string> Missing { get; set; } = new List<string>();
        public List<string> Changed { get; set; } = new List<string>();
        public int Count => Added.Count + Missing.Count + Changed.Count;

        public static ScanChanges Compare(Scan previous, Scan current)
        {
            if (previous == null || string.IsNullOrEmpty(current.Host) || previous.Host != current.Host ||
                previous.Demo || current.Demo || previous.Warnings.Count != 0 || current.Warnings.Count != 0) return null;
            var before = Items(previous);
            var after = Items(current);
            var result = new ScanChanges();
            foreach (var pair in after)
            {
                var item = pair.Value;
                if (!before.TryGetValue(pair.Key, out var old)) result.Added.Add(item.name);
                else if (!string.IsNullOrWhiteSpace(old.version) && !string.IsNullOrWhiteSpace(item.version) && item.version != old.version)
                    result.Changed.Add($"{item.name}  ·  {old.version} → {item.version}");
            }
            foreach (var pair in before)
                if (!after.ContainsKey(pair.Key)) result.Missing.Add(pair.Value.name);
            return result;
        }

        static Dictionary<string, (string name, string version)> Items(Scan scan)
        {
            var items = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
            foreach (var app in scan.Apps.Where(a => !string.IsNullOrEmpty(a.Tid)))
                items["app:" + app.Tid] = (app.Name ?? app.Tid, app.Version);
            foreach (var home in scan.Homebrew)
                items["folder:" + home.Path] = (home.AppName ?? home.Name, home.Version);
            foreach (var file in scan.HomebrewFiles)
                items["file:" + file.Path] = (file.Path, file.Size > 0 ? file.Size + " B" : null);
            foreach (var file in scan.Data.PayloadFiles.Where(f => !string.IsNullOrEmpty(f.Path)))
                items["file:" + file.Path] = (file.Path, file.Size > 0 ? file.Size + " B" : null);
            if (scan.Nexhen.Present) items["nexhen"] = ("nexHEN", scan.Nexhen.VersionHint);
            if (scan.Etahen.Present) items["etahen"] = ("etaHEN", scan.Etahen.VersionHint);
            items["firmware"] = ("Firmware", scan.FirmwareAuto);
            return items;
        }

        public string Summary()
        {
            if (Count == 0) return T("Sem alterações desde a análise anterior.");
            var groups = new List<string>();
            void Group(string title, List<string> lines)
            {
                if (lines.Count > 0) groups.Add(title + "\n" + string.Join("\n", lines.OrderBy(s => s).Select(s => "• " + s)));
            }
            Group(T("Novos"), Added);
            Group(T("Alterados"), Changed);
            Group(T("Já não aparecem"), Missing);
            return string.Join("\n\n", groups);
        }
    }
}

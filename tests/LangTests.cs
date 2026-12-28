using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using SidsPS5.Core;

namespace SidsPS5.Tests
{
    /// <summary>Todos os textos da app têm de estar traduzidos em todos os idiomas.</summary>
    class LangTests
    {
        const string Literal = @"""((?:[^""\\]|\\.)*)""";

        public void EveryTextIsTranslated()
        {
            var texts = Texts();
            var problems = new List<string>();
            foreach (var language in Lang.All.Where(l => l.Code != "pt"))
            {
                var translations = Json.Read<Dictionary<string, string>>(Store.Resource($"lang.{language.Code}.json"));
                problems.AddRange(texts.Where(t => !translations.TryGetValue(t, out var translated) || translated.Trim() == "").Select(t => $"{language.Code}: falta «{t}»"));
                problems.AddRange(translations.Keys.Except(texts).Select(t => $"{language.Code}: a app já não usa «{t}»"));
                problems.AddRange(translations.Where(t => Placeholders(t.Key) != Placeholders(t.Value)).Select(t => $"{language.Code}: valores trocados em «{t.Value}»"));
            }
            Check.True(problems.Count == 0, $"{problems.Count} problemas nas traduções:\n" + string.Join("\n", problems.Take(40)));
        }

        public void NoTextIsLeftOutsideTheTranslations()
        {
            var loose = new List<string>();
            foreach (var file in Sources("*.xaml"))
                loose.AddRange(Regex.Matches(File.ReadAllText(file), @"\b(?:Text|Content|Header|ToolTip|Tag|Title|AutomationProperties\.Name)=""([^""{&][^""]*\p{L}[^""]*)""").Cast<Match>()
                    .Select(m => m.Groups[1].Value).Where(t => t != "sidsPS5" && t != "IP" && !t.StartsWith("/")).Select(t => $"{Path.GetFileName(file)}: «{t}»"));
            foreach (var file in Sources("*.cs").Where(f => Path.GetFileName(f) != "Lang.cs"))
            {
                var code = Regex.Replace(File.ReadAllText(file), @"//.*", "");
                code = Regex.Replace(code, @"\bT\(" + Literal, "T(");
                loose.AddRange(Regex.Matches(code, Literal).Cast<Match>().Select(m => m.Groups[1].Value)
                    .Where(t => Regex.IsMatch(t, "[ãõçáéíóúâêôà…«]", RegexOptions.IgnoreCase)).Select(t => $"{Path.GetFileName(file)}: «{t}»"));
            }
            Check.True(loose.Count == 0, $"{loose.Count} textos sem T(…):\n" + string.Join("\n", loose.Take(60)));
        }

        public void AnUnknownLanguageFallsBackToWindows()
        {
            try
            {
                Lang.Use("xx");
                Check.Equal("pt", Lang.Current.Code);
                foreach (var language in Lang.All)
                {
                    Lang.Use(language.Code);
                    Check.Equal(language.Code, Lang.Current.Code);
                }
            }
            finally { Lang.Use("pt"); }
        }

        /// <summary>Todos os textos usados: T("…") no código, {local:T '…'} no XAML e os textos do catálogo.</summary>
        internal static List<string> Texts()
        {
            var code = Sources("*.cs").SelectMany(f => Regex.Matches(File.ReadAllText(f), @"\bT\(" + Literal).Cast<Match>()).Select(m => Regex.Unescape(m.Groups[1].Value));
            var xaml = Sources("*.xaml").SelectMany(f => Regex.Matches(File.ReadAllText(f), @"\{local:T (?:'([^']*)'|([^'}]*))\}").Cast<Match>())
                .Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value + m.Groups[2].Value));
            var catalog = Json.Read<Catalog>(Store.Resource("catalog.json"));
            var firmware = catalog.Tools.Select(t => t.Fw).Where(f => f != null && Regex.IsMatch(f, @"\p{L}{3}"));
            var linux = Path.Combine(Path.GetDirectoryName(SourceFolder()), "linux");
            var desktop = Regex.Matches(File.ReadAllText(Path.Combine(linux, "Desktop.tcl")), @"\[tr \{([^}]+)\}\]").Cast<Match>().Select(m => m.Groups[1].Value);
            return code.Concat(xaml).Concat(desktop).Concat(firmware).Concat(catalog.Categories.Select(c => c.Name)).Concat(catalog.Tools.SelectMany(t => new[] { t.Desc, t.Install, t.Notes, t.VersionNote }))
                .Where(t => !string.IsNullOrEmpty(t)).Distinct().ToList();
        }

        static string Placeholders(string text) => string.Join(" ", Regex.Matches(text, @"\{\d+[^}]*\}").Cast<Match>().Select(m => m.Value).OrderBy(p => p).Distinct());

        static IEnumerable<string> Sources(string pattern) => Directory.GetFiles(SourceFolder(), pattern, SearchOption.AllDirectories)
            .Concat(Directory.GetFiles(Path.Combine(Path.GetDirectoryName(SourceFolder()), "linux"), pattern));

        static string SourceFolder([CallerFilePath] string here = null)
        {
            var folder = new FileInfo(here).Directory;
            while (!File.Exists(Path.Combine(folder.FullName, "src", "sidsPS5.csproj"))) folder = folder.Parent;
            return Path.Combine(folder.FullName, "src");
        }
    }
}

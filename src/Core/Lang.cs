using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SidsPS5.Core
{
    class Language
    {
        public Language(string code, string name, string culture) { Code = code; Name = name; Culture = CultureInfo.GetCultureInfo(culture); }
        public string Code { get; }
        /// <summary>O nome no próprio idioma.</summary>
        public string Name { get; }
        /// <summary>Formato das datas e dos números.</summary>
        public CultureInfo Culture { get; }
    }

    /// <summary>
    /// Idioma da app. Os textos estão no código em português, dentro de T(…), e servem de chave:
    /// cada ficheiro de Assets/lang traduz esses textos para outro idioma.
    /// </summary>
    static class Lang
    {
        const string Source = "pt", Fallback = "en";

        public static readonly IReadOnlyList<Language> All = new[]
        {
            new Language("en", "English", "en-US"),
            new Language("pt", "Português", "pt-PT"),
            new Language("es", "Español", "es-ES"),
            new Language("fr", "Français", "fr-FR"),
            new Language("de", "Deutsch", "de-DE"),
            new Language("it", "Italiano", "it-IT"),
        };

        static Dictionary<string, string> _texts = new Dictionary<string, string>();

        public static Language Current { get; private set; } = Find(Source);

        /// <summary>Passa a usar este idioma. Vazio segue o Windows; se a app não tiver o idioma dele, fica em inglês.</summary>
        public static void Use(string code)
        {
            var language = Find(code) ?? Find(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName) ?? Find(Fallback);
            if (language == Current) return;
            _texts = language.Code == Source ? new Dictionary<string, string>()
                : Json.Read<Dictionary<string, string>>(Store.Resource($"lang.{language.Code}.json"));
            Current = language;
        }

        static Language Find(string code) => All.FirstOrDefault(l => l.Code == code);

        /// <summary>O texto no idioma atual. Um texto sem tradução aparece em português.</summary>
        public static string T(string text) => text != null && _texts.TryGetValue(text, out var translated) ? translated : text;

        /// <summary>Com valores no lugar de {0}, {1}…</summary>
        public static string T(string text, params object[] values) => string.Format(Current.Culture, T(text), values);
    }
}

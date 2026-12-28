using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using SidsPS5.Core;

namespace SidsPS5.Tests
{
    class JsonTests
    {
        class Sample
        {
            public string Name { get; set; } = "predefinido";
            public int Count { get; set; } = 7;
            public long? Size { get; set; }
            public double? FwMax { get; set; }
            public bool Ready { get; set; }
            public List<string> Items { get; set; } = new List<string>();
            public Dictionary<string, string> Config { get; set; } = new Dictionary<string, string>();
            public Sample Inner { get; set; }
            public string ReadOnly => "não se grava";
        }

        static readonly Sample Full = new Sample
        {
            Name = "Consola do João «PS5» 😀",
            Count = -2121,
            Size = 3000000000,
            FwMax = 13.6,
            Ready = true,
            Items = { "um", "", "três\nlinhas\r\n" },
            Config = { ["Chave Com Espaços"] = "1", ["ção"] = "\"aspas\" e \\barras\\" },
            Inner = new Sample { Name = "interior" },
        };

        // ---- texto ----------------------------------------------------------------

        public void KeepsEveryCharacter()
        {
            var every = new string(Enumerable.Range(0, 0x10000).Select(c => (char)c).ToArray());
            Check.Equal(every, (string)Json.Parse(Json.Write(every)), "todos os caracteres;");
            foreach (var text in new[] { "", "ção «é» — €", "😀👨‍👩‍👧🇵🇹", "meio emoji \ud83d", "\0\u001f\u007f", "\uFEFF", "a\"b\\c/d", "\u2028\u2029" })
                Check.Equal(text, Json.Read<Dictionary<string, string>>(Json.Write(new Dictionary<string, string> { [text] = text }))[text], "texto e chave;");
        }

        public void ReadsEscapesNumbersAndSpaces()
        {
            Check.Equal("é 😀 \"x\" \\ / \b\f\n\r\t", (string)Json.Parse(@"""\u00e9 \ud83d\ude00 \""x\"" \\ \/ \b\f\n\r\t"""), "sequências de escape;");
            var map = Json.AsObject(Json.Parse("{\r\n\t\"a\": 1e-07, \"b\": -0.0, \"c\": 1.5E+3, \"d\": [ ], \"e\": { }, \"f\": null, \"g\": true, \"h\": false }\r\n"));
            Check.Equal(1e-7, (double)map["a"]);
            Check.Equal(1500.0, (double)map["c"]);
            Check.Equal(0, ((List<object>)map["d"]).Count);
            Check.Equal(0, Json.AsObject(map["e"]).Count);
            Check.True(map["f"] == null && true.Equals(map["g"]) && false.Equals(map["h"]), "null, true e false");
        }

        public void RefusesBrokenDocuments()
        {
            var text = Json.Write(Full);
            for (var length = 0; length < text.Length; length++) Broken(text.Substring(0, length));
            foreach (var bad in new[] { "   ", "\0\0\0\0", "[1,]", "[1 2]", "{\"a\":1,}", "{a:1}", "{\"a\" 1}", "[1]]", "{} lixo", "nul", "[NaN]", "[-]", "[1e999]", "\"\\u12\"", "\"\\u12G4\"", "// nota\n{}", "<html>" })
                Broken(bad);
            // Tem de ser um erro normal: um StackOverflow fecharia a app.
            Broken(new string('[', 200000));
            Broken(string.Concat(Enumerable.Repeat("{\"a\":", 200000)));
        }

        static void Broken(string text)
        {
            try { Json.Parse(text); }
            catch (FormatException) { return; }
            throw new Exception($"Devia ter recusado «{text.Substring(0, Math.Min(60, text.Length))}» ({text.Length} caracteres).");
        }

        // ---- números ----------------------------------------------------------------

        public void KeepsNumbersExactly() => InEveryCulture(culture =>
        {
            foreach (var number in new object[] { 0L, -1L, long.MinValue, long.MaxValue, 0.1, -1234.5678, 123456789.123456789, 5e-324, double.MaxValue, 1e22 })
                Check.Equal(number, Json.Parse(Json.Write(number)), culture);
            Check.Equal(Json.Write(Full), Json.Write(Json.Read<Sample>(Json.Write(Full))), culture);
            Check.True(Json.Write(Full).Contains("\"fw_max\": 13.6"), "decimais com ponto em " + culture);
        });

        public void ConvertsNumbersAndTexts() => InEveryCulture(culture =>
        {
            var sample = Json.Read<Sample>("{\"name\": 1.5, \"count\": \"12\", \"size\": 3.0, \"fw_max\": \"13.6\", \"config\": {\"inteiro\": 1, \"decimal\": 0.5, \"texto\": \"x\"}}");
            Check.Equal("1.5", sample.Name, culture);
            Check.Equal(12, sample.Count, culture);
            Check.Equal(3L, sample.Size, culture);
            Check.Equal(13.6, sample.FwMax, culture);
            Check.Equal("1 0.5 x", string.Join(" ", sample.Config["inteiro"], sample.Config["decimal"], sample.Config["texto"]), culture);
        });

        /// <summary>O ficheiro tem de ser igual em qualquer Windows: vírgula decimal, «i» turco, sinal menos e algarismos próprios.</summary>
        static void InEveryCulture(Action<string> test)
        {
            var before = Thread.CurrentThread.CurrentCulture;
            try
            {
                foreach (var culture in new[] { "", "pt-PT", "tr-TR", "ar-SA", "fa-IR", "sv-SE" })
                {
                    Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                    test($"cultura «{culture}»;");
                }
            }
            finally { Thread.CurrentThread.CurrentCulture = before; }
        }

        // ---- objetos ------------------------------------------------------------------

        public void KeepsTheDefaultWhenTheKeyIsMissingOrNull()
        {
            foreach (var text in new[] { "{}", "\uFEFF{\"desconhecido\": {\"a\": [1, 2]}}", "{\"name\": null, \"count\": null, \"size\": null, \"ready\": null, \"items\": null, \"config\": null, \"inner\": null}" })
                Check.Equal(Json.Write(new Sample()), Json.Write(Json.Read<Sample>(text)), text);
        }

        public void AWrongTypeNeverThrowsNorLeavesListsNull()
        {
            var wrong = Json.Read<Sample>("{\"name\": [1], \"count\": {}, \"size\": \"muito\", \"fw_max\": [], \"ready\": \"sim\", \"items\": \"x\", \"config\": [1], \"inner\": 5}");
            Check.Equal("predefinido 7", $"{wrong.Name} {wrong.Count}", "fica o valor predefinido;");
            Check.Equal(0, wrong.Items.Count, "lista;");
            Check.Equal(0, wrong.Config.Count, "dicionário;");
            var mixed = Json.Read<Sample>("{\"items\": [\"a\", null, [1], 2], \"config\": {\"a\": {}, \"b\": \"x\"}}");
            Check.Equal("a 2 | b", string.Join(" ", mixed.Items) + " | " + string.Join(" ", mixed.Config.Keys), "só se salta o que não serve;");
            Check.True(!wrong.Ready && wrong.Size == null && wrong.FwMax == null, "o que não se percebe fica por preencher");
            foreach (var root in new[] { "null", "5", "\"x\"", "[]", "true" }) Check.Equal(null, Json.Read<Sample>(root), root);
        }

        public void WritesSnakeCaseWithoutNullsNorComputedValues()
        {
            var map = Json.AsObject(Json.Parse(Json.Write(new Config { Ps5Ip = "10.0.0.5", GithubToken = null })));
            Check.Equal("10.0.0.5", (string)map["ps5_ip"]);
            Check.Equal(2121L, map["ps5_ftp_port"]);
            Check.True(!map.ContainsKey("github_token"), "um null não se grava");
            Check.True(!Json.Write(Full).Contains("read_only"), "um valor calculado não se grava");
        }

        public void TextReturnsTheFirstUsableKey()
        {
            var map = Json.Parse("{\"vazio\": \" \", \"nulo\": null, \"lista\": [1], \"numero\": 1.5, \"texto\": \" olá \"}");
            Check.Equal("1.5", Json.Text(map, "falta", "vazio", "nulo", "lista", "numero", "texto"));
            Check.Equal("olá", Json.Text(map, "texto", "numero"));
            Check.Equal(null, Json.Text(map, "falta"));
            Check.Equal(null, Json.Text("não é um objeto", "texto"));
        }
    }
}

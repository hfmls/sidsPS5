using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace SidsPS5.Core
{
    /// <summary>Leitura e comparação de versões e de firmware.</summary>
    static class Versions
    {
        // O sufixo vem colado («2.5B», «1.17beta13») ou, se for uma palavra conhecida, separado («0.9.1-pre», «0.0.10-release.2»).
        const string Suffix = @"([-_.+]?(?:alpha|beta|rc|pre|release)[0-9a-z.-]*|[a-z][0-9a-z]*)?";
        // Prefere «1.2.3» a um número solto: em «PS5X360 v1.2» a versão é 1.2, não 5.
        // [0-9] e não \d, que aceita algarismos de outros alfabetos.
        static readonly Regex Dotted = new Regex(@"(?<![0-9])([0-9]+(?:\.[0-9]+)+)" + Suffix, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex Single = new Regex(@"(?<!PS|[0-9])([0-9]+)" + Suffix, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // Palavra, número, letra de revisão e o que sobrar: «beta13b», «release.2», «B».
        static readonly Regex SuffixParts = new Regex(@"^(?:([a-z]{2,}|[a-z](?=[0-9]))[-.]?([0-9]{0,9}))?([a-z]?)(.*)$");

        /// <summary>-1 se a instalada for mais antiga, 0 se igual, 1 se mais recente, null se não forem comparáveis.</summary>
        public static int? Compare(string installed, string latest)
        {
            if (!TryParse(installed, out var a, out var suffixA) || !TryParse(latest, out var b, out var suffixB)) return null;
            for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
            {
                var cmp = (i < a.Length ? a[i] : 0).CompareTo(i < b.Length ? b[i] : 0);
                if (cmp != 0) return cmp;
            }
            return CompareSuffix(suffixA, suffixB);
        }

        public static bool HasVersion(string text) => text != null && Dotted.IsMatch(text);

        static bool TryParse(string text, out long[] numbers, out string suffix)
        {
            numbers = null;
            suffix = "";
            if (string.IsNullOrWhiteSpace(text)) return false;
            var match = Dotted.Match(text);
            if (!match.Success) match = Single.Match(text);
            if (!match.Success) return false;
            var parts = match.Groups[1].Value.Split('.');
            if (parts.Any(p => p.Length > 18)) return false;
            numbers = parts.Select(p => long.Parse(p, CultureInfo.InvariantCulture)).ToArray();
            suffix = match.Groups[2].Value.TrimStart('-', '_', '.', '+').ToLowerInvariant();
            return true;
        }

        static int? CompareSuffix(string a, string b)
        {
            if (a == b) return 0;
            GroupCollection x = SuffixParts.Match(a).Groups, y = SuffixParts.Match(b).Groups;
            if (x[1].Value != y[1].Value)
            {
                if (!(Stage(x[1].Value) is int stageA && Stage(y[1].Value) is int stageB)) return null;
                if (stageA != stageB) return stageA.CompareTo(stageB);
            }
            if (x[4].Value != "" || y[4].Value != "") return null;
            var number = int.Parse("0" + x[2].Value).CompareTo(int.Parse("0" + y[2].Value));
            // «2.5» < «2.5A» < «2.5B»
            return number != 0 ? number : Math.Sign(string.CompareOrdinal(x[3].Value, y[3].Value));
        }

        /// <summary>Fase de desenvolvimento, da primeira à final; null se a palavra for outra.</summary>
        static int? Stage(string word)
        {
            switch (word)
            {
                case "a": case "alpha": return 0;
                case "b": case "beta": return 1;
                case "pre": case "rc": return 2;
                case "": return 3;
                default: return null;
            }
        }

        /// <summary>Normaliza o firmware para NN.NN («13.6» ou «FW 13,60» → «13.60»); null se não for válido.</summary>
        public static string NormalizeFirmware(string text)
        {
            var match = Regex.Match((text ?? "").Trim(), @"^(?:FW *|v)?([0-9]{1,2})[.,]([0-9]{1,2})(?:[.,][0-9.,-]*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return match.Success ? $"{int.Parse(match.Groups[1].Value)}.{match.Groups[2].Value.PadRight(2, '0')}" : null;
        }

        /// <summary>true/false se a ferramenta declara suporte para o firmware; null se não se sabe.</summary>
        public static bool? SupportsFirmware(Tool tool, string firmware)
        {
            var normalized = NormalizeFirmware(firmware);
            if (normalized == null || tool.FwMin == null || tool.FwMax == null) return null;
            var value = double.Parse(normalized, CultureInfo.InvariantCulture);
            return value >= tool.FwMin - 1e-9 && value <= tool.FwMax + 1e-9;
        }
    }
}

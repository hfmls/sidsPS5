using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Core
{
    /// <summary>Relatório em Markdown para copiar ou guardar. Cada ferramenta aparece numa só tabela.</summary>
    static class TextReport
    {
        public static string Build(Overview overview, Catalog catalog, bool anonymous = false)
        {
            if (anonymous) return Anonymous(overview);
            var text = new StringBuilder($"# {T("sidsPS5: relatório")}\n\n");
            text.Append(T("Criado em {0:g} · catálogo de {1}", DateTime.Now, catalog.Updated)).Append('\n');
            AddSummary(text, overview);

            var others = overview.Tools.Where(t => !t.Tool.IsPc && !t.Tool.IsCore && t.Installed).ToList();
            if (overview.Scan != null)
            {
                AddTools(text, T("Essenciais"), overview.Essentials);
                AddTools(text, T("Outras ferramentas desatualizadas"), others.Where(t => t.Status == ToolStatus.Outdated));
                AddTools(text, T("Outras ferramentas instaladas"), others.Where(t => t.Status != ToolStatus.Outdated));
                var apps = overview.Scan.Apps.Where(a => !overview.Tools.Any(t => t.Installed && Status.IsApp(t.Tool, a)));
                AddTable(text, T("Outras apps na PS5"), new[] { T("App"), "ID", T("Versão") }, apps.Select(a => new[] { a.Name, a.Tid, a.Version }));
            }
            AddTools(text, T("Ferramentas de PC"), overview.Tools.Where(t => t.Tool.IsPc && t.Installed));
            return text.ToString();
        }

        // Incluir apenas dados do catálogo e versões numéricas. Sem caminhos, IPs, avisos ou nomes de apps do utilizador.
        static string Anonymous(Overview overview)
        {
            var text = new StringBuilder($"# sidsPS5 {AppUpdates.Current.ToString(3)} · {T("Relatório anónimo")}\n\n");
            string Numeric(string value) => value != null && value.Length <= 24 &&
                System.Text.RegularExpressions.Regex.IsMatch(value, @"\A[vV]?[0-9]{1,5}(?:\.[0-9]{1,5}){0,2}\z") ? value : "—";
            text.AppendLine(T("Firmware") + " " + Numeric(overview.Firmware));
            AddTable(text, T("Ferramentas"), new[] { T("Ferramenta"), T("Tens"), T("Última"), T("Estado") },
                overview.Tools.Where(t => !t.Tool.IsPc && (t.Tool.IsCore || t.Installed))
                    .Select(t => new[] { t.Tool.Name, Numeric(t.Version), Numeric(t.Latest?.Tag), Status.StatusText(t) }));
            return text.ToString();
        }

        static void AddSummary(StringBuilder text, Overview overview)
        {
            void Line(string label, string value) => text.Append($"- **{label}:** {value}\n");
            var scan = overview.Scan;
            text.Append($"\n## {T("Resumo")}\n\n");
            Line("PS5", scan == null ? T("ainda não foi analisada") : ScanSummary(scan));
            Line(T("Firmware"), overview.Firmware ?? T("desconhecido"));
            if (scan != null)
            {
                Line(T("Serviços ativos"), scan.ServicesOpen.Count == 0 ? T("nenhum") : string.Join(", ", scan.ServicesOpen.Select(p => $"{p} {Ports.Name(p)}")));
                Line(T("Essenciais"), T("{0} de {1} instalados", overview.Essentials.Count(t => t.Installed), overview.Essentials.Count()));
            }
            // Depois de uma análise do PC, nenhuma ferramenta de PC fica por analisar.
            Line("PC", overview.Tools.Any(t => t.Tool.IsPc && t.Status == ToolStatus.Unknown) ? T("ainda não foi analisado") : T("analisado"));
            Line(T("Desatualizado"), OutdatedSummary(overview));
            foreach (var warning in scan?.Warnings ?? new List<string>()) Line(T("Aviso"), warning);
        }

        static string ScanSummary(Scan scan)
        {
            var host = scan.Demo ? T("{0} (demonstração)", scan.Host) : scan.Host;
            return DateTime.TryParse(scan.ScannedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when)
                ? T("{0}, analisada em {1:g}", host, when) : T("{0}, analisada em data desconhecida", host);
        }

        static string OutdatedSummary(Overview overview)
        {
            if (!overview.Tools.Any(t => t.Latest?.Available == true)) return T("não se sabe, porque as últimas versões ainda não foram verificadas");
            var outdated = overview.Outdated.Count();
            var current = overview.Tools.Count(t => t.Status == ToolStatus.Current);
            var unknown = overview.Tools.Count(t => t.Status == ToolStatus.Installed && !t.Covered);
            if (outdated + current == 0) return T("não se sabe, porque nenhuma versão instalada pôde ser comparada");
            return outdated == 0 ? T("nada ({0} em dia, {1} sem versão comparável)", current, unknown)
                : T("{0} ({1} em dia, {2} sem versão comparável)", outdated, current, unknown);
        }

        static void AddTools(StringBuilder text, string title, IEnumerable<ToolState> tools) =>
            AddTable(text, title, new[] { T("Ferramenta"), T("Tens"), T("Última"), T("Estado"), T("Onde") },
                tools.Select(t => new[] { t.Tool.Name, t.Version, t.Latest?.Tag, Status.StatusText(t), t.Source }));

        /// <summary>Uma tabela sem linhas não aparece.</summary>
        static void AddTable(StringBuilder text, string title, string[] headers, IEnumerable<string[]> rows)
        {
            var lines = rows.Select(Row).ToList();
            if (lines.Count == 0) return;
            text.Append($"\n## {title}\n\n").Append(Row(headers)).Append(Row(headers.Select(_ => "---")));
            lines.ForEach(line => text.Append(line));
        }

        static string Row(IEnumerable<string> cells) => $"| {string.Join(" | ", cells.Select(Cell))} |\n";

        static string Cell(string value) =>
            string.IsNullOrWhiteSpace(value) ? "—" : value.Replace("|", "\\|").Replace("\r", "").Replace("\n", " ").Trim();
    }
}

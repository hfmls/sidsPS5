using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using SidsPS5.Core;

namespace SidsPS5.Tests
{
    class ReportTests
    {
        static readonly Catalog Catalog = Json.Read<Catalog>(Store.Resource("catalog.json"));

        static Scan Demo() => Json.Read<Scan>(Store.Resource("demo-scan.json"));

        /// <summary>latest: última versão conhecida de cada ferramenta.</summary>
        static string Build(Scan scan, State state = null, params (string id, string tag)[] latest)
        {
            var tools = Catalog.Tools.Select(tool =>
            {
                var tag = latest.Where(l => l.id == tool.Id).Select(l => l.tag).FirstOrDefault();
                return Status.Evaluate(tool, tag == null ? null : new Release { Kind = "release", Tag = tag }, scan, state ?? new State(), null);
            }).ToList();
            return TextReport.Build(new Overview(tools, scan, scan?.FirmwareAuto, null, new List<HistoryEntry>()), Catalog);
        }

        static void Has(string text, string report) => Check.True(report.Contains(text), $"o relatório contém «{text}»:\n{report}");

        public void EachToolAppearsInOneTableOnly()
        {
            var report = Build(Demo(), null, ("blackbox", "2.1.9"), ("prosperostore", "v1.000.124"), ("ps5-payload-manager", "v0.6.6"));
            Has("(demonstração)", report);
            Has("**Desatualizado:** 2 (1 em dia, ", report);
            Has("| BlackBox | 2.0.0 | 2.1.9 | Desatualizado | /data/homebrew/BlackBox-2.0.0.exfat |", report);
            Has("Incluído no nexHEN", report);
            Has("| Sample Game | PPSA00001 | 01.004.000 |", report);
            foreach (var tool in Catalog.Tools)
                Check.True(Regex.Matches(report, $@"^\| {Regex.Escape(tool.Name)} \|", RegexOptions.Multiline).Count <= 1, tool.Name + " aparece uma vez");
            Check.True(!report.Contains("PPSA92000 | 03.000.000"), "o RecompStore não se repete na lista de apps");
        }

        public void SaysWhenVersionsWereNotChecked()
        {
            Has("**Desatualizado:** não se sabe, porque as últimas versões ainda não foram verificadas", Build(Demo()));
            Has("nenhuma versão instalada pôde ser comparada", Build(Demo(), null, ("patchdl", "v0.3.19")));
            Has("**Desatualizado:** nada (1 em dia, ", Build(Demo(), null, ("ps5-payload-manager", "v0.6.6")));
        }

        public void WorksWithoutAnyScan()
        {
            var report = Build(null);
            Has("**PS5:** ainda não foi analisada", report);
            Has("**PC:** ainda não foi analisado", report);
            Check.True(!report.Contains("| ---"), "sem tabelas vazias");
        }

        public void EscapesTableCells()
        {
            var scan = Demo();
            scan.Apps.Add(new InstalledApp { Tid = "PPSA00002", Name = "Um | dois\ntrês" });
            var state = new State { PcScanAt = "2026-01-01T00:00:00Z", PcMatches = { ["pcsx2"] = new PcProgram { Name = "PCSX2 | Qt", Version = "2.0.0" } } };
            var report = Build(scan, state);
            Has(@"| Um \| dois três | PPSA00002 | — |", report);
            Has(@"| PCSX2 | 2.0.0 | — | Instalado | PCSX2 \| Qt |", report);
            Has("**PC:** analisado", report);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using SidsPS5.Core;

namespace SidsPS5.Tests
{
    class SessionTests
    {
        static readonly Report Silent = (percent, message) => { };

        static string Folder => Path.Combine(Program.TempFolder, "dados");
        static string ConfigFile => Path.Combine(Folder, "config.json");

        /// <summary>Abre dados já gravados, em português: os erros são comparados pelo texto.</summary>
        static Session OpenSampleData()
        {
            StoreTests.PutSampleFiles(Folder);
            File.WriteAllText(ConfigFile, "{\"language\": \"pt\", " + File.ReadAllText(ConfigFile).TrimStart('{'));
            return new Session(Folder);
        }

        static string Ids(IEnumerable<ToolState> tools) => string.Join(" ", tools.Select(t => t.Tool.Id).OrderBy(id => id));

        // ---- abrir ----------------------------------------------------------------------

        public void OpensWithoutAnyData()
        {
            var session = new Session(Folder);
            Check.True(session.Overview.Tools.Count > 30 && session.Overview.Tools.Count == session.Catalog.Tools.Count, "todas as ferramentas do catálogo");
            Check.True(session.Overview.Tools.All(t => t.Status == ToolStatus.Unknown && !t.IsNew && t.CategoryName != null), "ainda não se sabe nada de nenhuma");
            Check.True(session.Overview.Scan == null && session.Overview.Firmware == null && session.Overview.History.Count == 0, "sem consola nem histórico");
            Check.Equal("", Ids(session.Overview.MissingEssentials), "sem consola não se recomenda nada;");
            Check.True(session.CheckIsDue && !session.Demo, "falta verificar as versões");
        }

        public void OpensSavedData()
        {
            var overview = OpenSampleData().Overview;
            Check.Equal("13.60", overview.Firmware, "firmware escrito com um só decimal;");
            Check.Equal("Overdrive, nexHEN v1.49", string.Join(", ", overview.History.Select(h => h.Label)), "histórico, do mais recente para o mais antigo;");
            Check.Equal("nexhen", Ids(overview.New), "versões por ver;");
            Check.Equal(ToolStatus.Current, overview.Find("nexhen").Status, "nexHEN;");
            Check.Equal(ToolStatus.Current, overview.Find("itemzflow").Status, "Itemzflow;");
            Check.Equal("2026-12-02T09:00:00Z", overview.CheckedAt, "última verificação;");
            Check.Equal(null, overview.Find("não existe"));
        }

        /// <summary>A interface lê a fotografia enquanto uma tarefa altera os dados.</summary>
        public void ThePictureDoesNotChangeByItself()
        {
            var session = OpenSampleData();
            var before = session.Overview;
            session.Store.AddHistory(new HistoryEntry { Label = "novo" });
            session.Store.SaveScan(null);
            Check.True(before.History.Count == 2 && before.Scan != null && session.Overview == before, "a fotografia anterior fica como estava");
            session.Refresh();
            Check.Equal("novo", session.Overview.History[0].Label);
            Check.Equal(null, session.Overview.Scan);
        }

        public void TheFirmwareWrittenByTheUserComesFirst()
        {
            var session = OpenSampleData();
            void Shows(string expected, string written, string detected)
            {
                session.Store.UpdateConfig(c => c.Ps5Firmware = written);
                session.Store.LastScan.FirmwareAuto = detected;
                session.Refresh();
                Check.Equal(expected, session.Overview.Firmware, $"escrito «{written}», detetado «{detected}»;");
            }
            Shows("12.00", "12.00", "13.60");
            Shows("13.60", "", "13.60");
            Shows("13.60", null, "13.6");
            Shows("13.60", "treze", "13.60");
            Shows(null, "", null);
        }

        // ---- versões --------------------------------------------------------------------

        public void ChecksAgainAfterTheChosenHours()
        {
            var session = new Session(Folder);
            string Ago(double hours) => DateTime.UtcNow.AddHours(-hours).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            void Due(bool expected, string checkedAt, int hours = 6)
            {
                session.Store.Releases.CheckedAt = checkedAt;
                session.Store.Config.CheckHours = hours;
                Check.Equal(expected, session.CheckIsDue, $"verificado em «{checkedAt}», de {hours} em {hours} horas, com o Windows em {CultureInfo.CurrentCulture.Name};");
            }
            var before = Thread.CurrentThread.CurrentCulture;
            try
            {
                foreach (var culture in new[] { "pt-PT", "en-US", "th-TH", "ar-SA" })
                {
                    Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                    foreach (var unknown in new[] { null, "", "nunca", "0001-01-01T00:00:00Z" }) Due(true, unknown);
                    Due(false, Store.Now());
                    Due(false, Ago(5.9));
                    Due(true, Ago(6.1));
                    Due(false, Ago(11.9), 12);
                    Due(true, Ago(12.1), 12);
                    // Zero ou menos no ficheiro não pode fazer a app verificar sem parar.
                    Due(false, Ago(0.9), 0);
                    Due(true, Ago(1.1), -3);
                }
            }
            finally { Thread.CurrentThread.CurrentCulture = before; }
        }

        public void SeenVersionsStopBeingNews()
        {
            var session = OpenSampleData();
            session.MarkSeen(session.Overview.New);
            session.Refresh();
            Check.Equal("", Ids(session.Overview.New), "depois de vista;");
            var reopened = new Session(Folder);
            Check.Equal("", Ids(reopened.Overview.New), "depois de reabrir a app;");
            Check.Equal("v1.50 v1.1.10", reopened.Store.State.SeenVersions["nexhen"] + " " + reopened.Store.State.SeenVersions["overdrive"], "versões vistas;");
        }

        /// <summary>A primeira versão que se conhece de uma ferramenta não é novidade: só fica registada.</summary>
        public void TheFirstVersionOfAToolIsNotNews()
        {
            var session = OpenSampleData();
            // Tudo acabado de verificar: não há nenhum pedido à Internet.
            session.Store.UpdateReleases(cache =>
            {
                foreach (var tool in session.Catalog.Tools)
                    cache.Repos[tool.ReleaseKey] = new Release { Kind = tool.Id == "elnino" ? "commit" : "release", Tag = "v9.9", FetchedAt = Store.Now() };
            });
            Check.Equal(0, session.CheckReleases(false, Silent), "fontes que falharam;");
            var seen = session.Store.State.SeenVersions;
            Check.Equal("v9.9", seen["kstuff-ng"], "ferramenta nova;");
            Check.Equal("v1.49", seen["nexhen"], "o que já estava registado não muda;");
            Check.True(!seen.ContainsKey("elnino"), "um commit não é uma versão");
            session.Refresh();
            Check.Equal("nexhen overdrive", Ids(session.Overview.New), "novidades;");
            Check.Equal(seen.Count, new Store(Folder).State.SeenVersions.Count, "versões gravadas;");
        }

        // ---- demonstração ------------------------------------------------------------------

        public void TheDemonstrationChangesNothing()
        {
            var session = OpenSampleData();
            string Files() => string.Join("\n", Directory.GetFiles(Folder).OrderBy(f => f).Select(f => f + File.ReadAllText(f)));
            var before = Files();

            session.StartDemo();
            Check.True(session.Demo && session.Overview.Scan.Demo, "mostra a consola fictícia");
            foreach (var action in new Action[] { session.RequireReal, () => session.ScanPs5(Silent), () => session.OpenFtp().Dispose() })
                Check.Fails("demonstração", action);
            session.RescanAfterChange(Silent);

            session.StopDemo();
            Check.True(!session.Demo, "saiu da demonstração");
            Check.Equal("10.0.0.5", session.Overview.Scan.Host, "volta a consola verdadeira;");
            Check.Equal(before, Files(), "ficheiros de dados;");
        }

        // ---- consola -------------------------------------------------------------------------

        public void WithoutAConsoleAsksToConnectFirst()
        {
            var session = OpenSampleData();
            foreach (var empty in new[] { "", " ", null })
            {
                session.Store.UpdateConfig(c => c.Ps5Ip = empty);
                Check.Fails("Liga primeiro", () => session.ScanPs5(Silent));
                Check.Fails("Liga primeiro", () => session.OpenFtp().Dispose());
            }
        }

        public void AnalysingOnlyReadsAndIsSaved()
        {
            var session = OpenSampleData();
            using (var ps5 = new FakePs5(Path.Combine(Program.TempFolder, "ps5")))
            {
                ps5.Put("/data/nexHEN/config.ini", "ftp=1");
                ps5.Put("/user/app/ITEM00001/app.pkg", "x");
                session.Store.UpdateConfig(c => { c.Ps5Ip = "127.0.0.1"; c.Ps5FtpPort = ps5.FtpPort; });
                session.ScanPs5(Silent);
                session.Refresh();
                Check.Equal(ps5.FtpPort, session.Overview.Scan.Port, "análise nova;");
                Check.Equal(ps5.FtpPort, new Store(Folder).LastScan.Port, "análise gravada;");
                var writes = ps5.Commands.Where(c => Regex.IsMatch(c, "^(STOR|APPE|DELE|RMD|MKD|RNFR|RNTO|SITE)", RegexOptions.IgnoreCase)).ToList();
                Check.Equal("", string.Join(", ", writes), "comandos que alteram a consola;");
            }
        }

        public void ASilentConsoleKeepsTheLastAnalysis()
        {
            var session = OpenSampleData();
            session.Store.UpdateConfig(c => { c.Ps5Ip = "127.0.0.1"; c.Ps5FtpPort = 1; });
            Check.Fails("Não encontrei FTP aberto", () => session.ScanPs5(Silent));
            Check.True(!session.RescanAfterChange(Silent), "diz que não conseguiu voltar a ler");
            Check.True(!session.RescanAfterChange((percent, message) => throw new OperationCanceledException()), "cancelar essa leitura não cancela o que já foi feito");
            Check.Equal("10.0.0.5", session.Store.LastScan.Host, "análise anterior;");
            Check.Equal(1, session.Store.Config.Ps5FtpPort, "porta configurada;");
        }
    }
}

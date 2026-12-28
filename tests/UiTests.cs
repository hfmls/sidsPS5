using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using SidsPS5.Core;
using SidsPS5.Views;

namespace SidsPS5.Tests
{
    /// <summary>
    /// Os percursos de quem usa a app: a janela verdadeira, com cliques e texto, contra uma PS5 simulada em 127.0.0.1.
    /// Aqui nunca se clica no que abre janelas do Windows, o browser ou a Internet; «Procurar na rede» percorre a rede a sério.
    /// </summary>
    class UiTests
    {
        static readonly byte[] Elf = Encoding.ASCII.GetBytes("\u007fELF").Concat(new byte[5000]).ToArray();
        readonly Session _session = NewSession();

        // ---- ligar a PS5 ------------------------------------------------------------------

        public void ConnectsForTheFirstTime()
        {
            using (var ps5 = NewPs5("Jogo de teste"))
            using (var app = new AppWindow(_session))
            {
                app.Click("MainAction");
                // Se a app o aceitasse, o Windows lia-o como 127.0.0.1: nem assim o teste sai deste PC.
                Connect(app, "127.0.1", ps5.FtpPort);
                app.Sees("Este IP não está certo");
                Check.Equal(0, ps5.Connections, "ligações com o IP errado;");

                Connect(app, "127.0.0.1", ps5.FtpPort);
                app.Sees("Jogo de teste");
                Check.Equal($"127.0.0.1:{ps5.FtpPort}", Address, "ligação guardada");
                app.Click("NavHome");
                app.Sees("PS5 vista agora mesmo");
            }
        }

        public void ChangesConsole()
        {
            using (var first = NewPs5("Jogo da primeira"))
            using (var second = NewPs5("Jogo da segunda"))
            {
                ConnectTo(first);
                using (var app = new AppWindow(_session))
                {
                    app.Click("NavPs5");
                    app.Click("ChangeConsole");
                    Connect(app, "127.0.0.1", ClosedPort);
                    app.Answer("DialogOk");
                    Check.Equal($"127.0.0.1:{first.FtpPort}", Address, "a ligação que falhou não estraga a anterior;");
                    app.Click("CancelChange");
                    app.Sees("Jogo da primeira");

                    app.Click("ChangeConsole");
                    Connect(app, "127.0.0.1", second.FtpPort);
                    app.Sees("Jogo da segunda");
                    Check.True(!app.Text.Contains("Jogo da primeira"), "nada da consola anterior fica no ecrã");
                    Check.Equal($"127.0.0.1:{second.FtpPort}", Address, "ligação guardada");
                }
            }
        }

        /// <summary>Quem ainda não ligou a PS5 é levado até lá, em vez de ficar com um erro.</summary>
        public void InstallingWithoutAPs5LeadsToConnectingIt()
        {
            Publish("nexhen", "v1.50", "nexHEN-PS5.elf");
            using (var ps5 = NewPs5("Jogo de teste"))
            using (var app = new AppWindow(_session))
            {
                app.Click("NavTools");
                app.Choose("List", (ToolRow row) => row.Name == "nexHEN");
                app.Click("Instalar: nexHEN");
                app.Wait(() => app.DialogOpen, "a pergunta");
                Check.True(app.Dialog.StartsWith("Liga primeiro a tua PS5"), app.Dialog);
                app.Answer("DialogOk");
                Connect(app, "127.0.0.1", ps5.FtpPort);
                app.Sees("Jogo de teste");
            }
        }

        // ---- ferramentas ------------------------------------------------------------------

        public void SkipsOnlyTheSelectedRelease()
        {
            using (var ps5 = NewPs5())
            {
                Publish("nexhen", "v1.50", "nexHEN-PS5.elf");
                ConnectTo(ps5);
                using (var app = new AppWindow(_session))
                {
                    app.Click("NavTools");
                    app.Choose("List", (ToolRow row) => row.Name == "nexHEN");
                    app.Click("Ignorar esta versão");
                    app.Sees("Voltar a avisar");
                    Check.True(!_session.Overview.Outdated.Any(t => t.Tool.Id == "nexhen"), "sem aviso");
                    Check.True(new Session(_session.Store.Folder).Overview.Find("nexhen").Ignored, "guardada");
                    app.Click("Voltar a avisar");
                    app.Sees("Ignorar esta versão");
                    Check.True(!_session.Overview.Find("nexhen").Ignored, "aviso retomado");
                }
                _session.ToggleIgnored(_session.Overview.Find("nexhen"));
                Publish("nexhen", "v1.60", "nexHEN-PS5.elf");
                Check.True(_session.Overview.Outdated.Any(t => t.Tool.Id == "nexhen"), "aviso da versão seguinte");
            }
        }

        public void UpdatesWhatIsOutdated()
        {
            using (var ps5 = NewPs5())
            using (var elfldr = new FakeListener())
                WithElfldr(elfldr.Port, () =>
                {
                    Publish("nexhen", "v1.50", "nexHEN-PS5.elf");
                    ConnectTo(ps5);
                    using (var app = new AppWindow(_session))
                    {
                        app.Sees("1.20 → 1.50");
                        app.Click("Atualizar: nexHEN");
                        app.Answer("DialogCancel");
                        Check.Equal(0, _session.Overview.History.Count, "cancelar não envia nada; envios");

                        app.Click("Atualizar: nexHEN");
                        app.Answer("DialogOk");
                        Check.True(elfldr.Received.SequenceEqual(Elf), "o elfldr recebeu o ficheiro inteiro");
                        app.Sees("nexHEN v1.50");
                        Check.True(_session.Overview.History.Single().Ok, "fica nos últimos envios");
                        // A consola ainda mostra os ficheiros da versão anterior: não se pede para a atualizar outra vez.
                        Check.True(!app.Text.Contains("1.20 → 1.50"), "deixa de estar por tratar");
                    }
                });
        }

        /// <summary>Quando a app volta a ler a consola, o envio já acabou: cancelar essa leitura não pode esconder o resultado dele.</summary>
        public void CancellingTheRescanKeepsTheResult()
        {
            using (var ps5 = NewPs5())
            using (var elfldr = new FakeListener())
            using (var gate = new ManualResetEventSlim())
                WithElfldr(elfldr.Port, () =>
                {
                    Publish("nexhen", "v1.50", "nexHEN-PS5.elf");
                    ConnectTo(ps5);
                    ps5.ReplyInstead = line => { if (line.StartsWith("MLSD /user")) gate.Wait(20000); return null; };
                    using (var app = new AppWindow(_session))
                    {
                        app.Click("Atualizar: nexHEN");
                        app.Wait(() => app.DialogOpen, "a pergunta");
                        app.Click("DialogOk");
                        app.Sees("A atualizar o estado…");
                        app.Click("CancelJob");
                        gate.Set();
                        app.Done();
                        Check.True(app.DialogOpen && app.Dialog.Contains("nexHEN v1.50 enviado para a PS5."), "diz que o envio correu bem. No ecrã:\n" + app.Text);
                    }
                });
        }

        public void FindsTheExploitForItsFirmware()
        {
            using (var ps5 = NewPs5())
            {
                ConnectTo(ps5);
                using (var app = new AppWindow(_session))
                {
                    app.Click("NavPs5");
                    app.Click("EditFirmware");
                    app.Type("FirmwareInput", "12.00");
                    app.Press("FirmwareInput", Key.Enter);
                    app.Done();
                    app.Click("NavTools");
                    app.Choose("CategoryBox", (Category c) => c.Id == "jailbreak");
                    var fits = app.Items("List", (ToolRow row) => $"{row.Name}: {row.Compatible}");
                    Check.True(fits.Contains("Slopkit: True") && fits.Contains("UMTX2: False"), "só alguns servem para o 12.00: " + string.Join(", ", fits));
                    app.Choose("List", (ToolRow row) => row.Name == "Slopkit");
                    app.Sees("Compatível com a tua PS5 (12.00)");
                }
            }
        }

        /// <summary>Escrever o que a consola já diz é o mesmo que deixar o campo vazio: a app continua a segui-la.</summary>
        public void TheDetectedFirmwareIsNotSavedAsManual()
        {
            using (var ps5 = NewPs5())
            {
                ps5.Put("/system_data/priv/mms/version.txt", "Firmware 12.00 (release)\n");
                ConnectTo(ps5);
                using (var app = new AppWindow(_session))
                {
                    app.Click("NavSettings");
                    app.Type("Firmware", "12.00");
                    app.Press("Firmware", Key.Enter);
                    Check.Equal("", _session.Store.Config.Ps5Firmware, "firmware gravado;");
                }
            }
        }

        /// <summary>Um proxy fechado em 127.0.0.1 faz de falta de Internet: nenhum pedido sai do PC.</summary>
        public void KeepsWhatItKnowsWithoutInternet()
        {
            var proxy = WebRequest.DefaultWebProxy;
            WebRequest.DefaultWebProxy = new WebProxy("127.0.0.1", ClosedPort);
            try
            {
                using (var ps5 = NewPs5())
                {
                    Publish("nexhen", "v1.50", "nexHEN-PS5.elf");
                    ConnectTo(ps5);
                    using (var app = new AppWindow(_session))
                    {
                        app.Click("MainAction");
                        app.Done();
                        app.Sees("Internet");
                        app.Sees("1.20 → 1.50");
                    }
                }
            }
            finally { WebRequest.DefaultWebProxy = proxy; }
        }

        // ---- ficheiros --------------------------------------------------------------------

        public void HomebrewZipCanBeCopiedOrInstalled() => InFiles((ps5, app) =>
        {
            var zip = FileOnPc("PPSA99062.zip", InstallerTests.AppZip());
            app.Drop(zip);
            app.Sees("/data/homebrew/PPSA99062");
            app.Answer("DialogCancel");
            Check.True(!ps5.HasFolder("/data/homebrew/PPSA99062"), "cancelar não envia");
            app.Drop(zip);
            app.Answer("Só enviar o ZIP");
            app.Answer("DialogOk");
            app.Select("PPSA99062.zip");
            app.Click("RunButton");
            app.Sees("/data/homebrew/PPSA99062");
            app.Answer("DialogOk");
            app.Sees("ShadowMount+");
            app.Answer("Percebi");
            Check.Equal("SELF", ps5.Text("/data/homebrew/PPSA99062/eboot.bin"));
            Check.True(ps5.Get("/data/PPSA99062.zip").SequenceEqual(File.ReadAllBytes(zip)), "ficheiro original intacto");
        });

        public void PutsAFileOnTheConsole()
        {
            using (var ps5 = NewPs5())
            {
                ConnectTo(ps5);
                using (var app = new AppWindow(_session))
                {
                    app.Click("NavFiles");
                    app.Sees("nexHEN");
                    app.Drop(FileOnPc("notas.txt", "primeira"));
                    app.Answer("DialogCancel");
                    Check.True(ps5.Get("/data/notas.txt") == null, "cancelar não envia nada");

                    app.Drop(FileOnPc("notas.txt", "primeira"));
                    app.Answer("DialogOk");
                    Check.Equal("primeira", Encoding.UTF8.GetString(ps5.Get("/data/notas.txt")));
                    app.Sees("notas.txt");

                    app.Drop(FileOnPc("notas.txt", "segunda"));
                    app.Wait(() => app.DialogOpen, "a pergunta");
                    Check.True(app.Dialog.Contains("substitu"), "avisa que vai substituir: " + app.Dialog);
                    app.Answer("DialogOk");
                    Check.Equal("segunda", Encoding.UTF8.GetString(ps5.Get("/data/notas.txt")));
                }
            }
        }

        public void CreatesRenamesMovesAndDeletes() => InFiles((ps5, app) =>
        {
            ps5.Put("/data/velho.txt", "v");
            ps5.Put("/data/pasta/dentro.txt", "d");
            app.Click("NavHome");
            app.Click("NavFiles");
            app.Sees("velho.txt");

            app.Click("Nova pasta");
            app.Type("DialogInput", "pasta");
            app.Answer("DialogOk");
            app.Sees("Já existe «pasta» em /data");
            app.Answer("Fechar");
            app.Click("Nova pasta");
            app.Type("DialogInput", "a/b");
            Check.True(app.Text.Contains("nenhum destes caracteres"), "diz o que está mal no nome");
            app.Type("DialogInput", "nova");
            app.Answer("DialogOk");
            Check.True(ps5.HasFolder("/data/nova"), "pasta criada");

            app.Select("velho.txt");
            app.Click("Mudar o nome…");
            app.Type("DialogInput", "novo.txt");
            app.Answer("DialogOk");
            Check.Equal("v", ps5.Text("/data/novo.txt"));

            app.Select("novo.txt", "pasta");
            app.Click("Mover…");
            app.Open("nova");
            app.Click("Mover para aqui");
            app.Answer("DialogOk");
            Check.Equal("v d", ps5.Text("/data/nova/novo.txt") + " " + ps5.Text("/data/nova/pasta/dentro.txt"));

            app.Select("pasta");
            app.Click("Apagar…");
            app.Wait(() => app.DialogOpen, "a pergunta");
            Check.True(app.Dialog.Contains("1 pasta, 1 ficheiro"), "diz o que vai apagar: " + app.Dialog);
            app.Answer("DialogCancel");
            Check.Equal("d", ps5.Text("/data/nova/pasta/dentro.txt"), "cancelar não apaga;");
            app.Click("Apagar…");
            app.Answer("DialogOk");
            Check.True(!ps5.HasFolder("/data/nova/pasta") && ps5.Text("/data/nova/novo.txt") == "v", "só sai o que foi escolhido");
        });

        public void SendsAndReceivesAWholeFolder() => InFiles((ps5, app) =>
        {
            var folder = Path.GetDirectoryName(FileOnPc(@"pc\jogo\a.txt", "a"));
            FileOnPc(@"pc\jogo\sub\b.txt", "bb");
            app.Drop(folder);
            app.Wait(() => app.DialogOpen, "a pergunta");
            Check.True(app.Dialog.Contains("2 pastas, 2 ficheiros"), "diz o que vai enviar: " + app.Dialog);
            app.Answer("DialogOk");
            Check.Equal("a bb", ps5.Text("/data/jogo/a.txt") + " " + ps5.Text("/data/jogo/sub/b.txt"));

            // Outra vez, com um ficheiro mudado: pode ir só o que falta.
            FileOnPc(@"pc\jogo\sub\b.txt", "bbb");
            app.Drop(folder);
            app.Answer("Só o que falta");
            Check.Equal("bbb", ps5.Text("/data/jogo/sub/b.txt"));
            Check.Equal(1, ps5.Commands.Count(c => c == "STOR /data/jogo/a.txt.sids.part"), "o que já lá estava igual não volta a ir;");

            var target = Path.Combine(Program.TempFolder, "destino");
            Directory.CreateDirectory(target);
            FilesView.PickFolder = (_, __) => target;
            app.Select("jogo");
            app.Click("DownloadButton");
            app.Sees("2 ficheiros descarregados");
            Check.Equal("bbb", File.ReadAllText(Path.Combine(target, @"jogo\sub\b.txt")));
        });

        /// <summary>A pasta que estava a abrir aparece enquanto a pessoa ainda escolhe onde guardar: descarrega-se na mesma o que foi escolhido.</summary>
        public void DownloadsWhatWasChosenEvenIfAnotherFolderOpens() => InFiles((ps5, app) =>
        {
            ps5.Put("/data/A/save.dat", "o que escolhi");
            ps5.Put("/data/A/outro.dat", "o");
            ps5.Put("/data/A/B/save.dat", "outro jogo");
            ps5.Put("/data/A/B/outro.dat", "x");
            app.Click("NavHome");
            app.Click("NavFiles");
            app.Open("A");
            app.Select("save.dat", "outro.dat");
            var target = Path.Combine(Program.TempFolder, "destino");
            Directory.CreateDirectory(target);
            FilesView.PickFolder = (_, __) =>
            {
                app.OpenWhileAsking("B");
                return target;
            };
            app.Click("DownloadButton");
            app.Wait(() => File.Exists(Path.Combine(target, "outro.dat")), "os ficheiros descarregados");
            app.Done();
            Check.Equal("o que escolhi", File.ReadAllText(Path.Combine(target, "save.dat")));
        });

        /// <summary>Sem isto, quem largou os ficheiros fica a pensar que foram movidos e pode apagar os originais.</summary>
        public void DroppedFilesAreCopiedNotMoved() => InFiles((ps5, app) =>
        {
            Check.Equal(DragDropEffects.Copy, app.Drop(DragDropEffects.All, FileOnPc("notas.txt", "x")));
            app.Answer("DialogCancel");
        });

        /// <summary>Atualizar uma pasta grande com tudo escolhido parava a app; e abrir ou apagar deixava escolhido o que ninguém escolheu.</summary>
        public void OnlyWhatWasChosenStaysSelected() => InFiles((ps5, app) =>
        {
            for (var i = 0; i < 1000; i++) ps5.Put($"/data/muitos/{i:000}.txt", "x");
            app.Click("NavHome");
            app.Click("NavFiles");
            app.Open("muitos");
            Check.True(app.Text.Contains("Escolhe um ou mais itens"), "abrir uma pasta não escolhe nada");
            app.SelectAll();
            app.Sees("1000 itens escolhidos");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            app.Click("BySize");
            app.Sees("1000 itens escolhidos");
            Check.True(clock.ElapsedMilliseconds < 3000, $"ordenar com tudo escolhido demorou {clock.ElapsedMilliseconds} ms");
            app.Select("500.txt");
            app.Click("Apagar…");
            app.Answer("DialogOk");
            app.Sees("999 ficheiros");
            app.Sees("Escolhe um ou mais itens");
        });

        /// <summary>As pastas principais e os discos não se apagam, não se movem nem mudam de nome.</summary>
        public void ProtectsTheMainFolders() => InFiles((ps5, app) =>
        {
            ps5.Put("/system/x", "x");
            app.Click("PS5");
            app.Sees("system");
            app.Select("data");
            Check.True(!app.Text.Contains("Apagar…") && !app.Text.Contains("Mover…") && !app.Text.Contains("Mudar o nome…"), "sem ações sobre /data: " + app.Text);
            app.Open("system");
            app.Select("x");
            app.Click("Apagar…");
            app.Wait(() => app.DialogOpen, "a pergunta");
            Check.True(app.Dialog.Contains("pasta do sistema"), "avisa: " + app.Dialog);
            app.Answer("DialogCancel");
        });

        public void FiltersFolderLocally() => InFiles((ps5, app) =>
        {
            app.Done();
            var connections = ps5.Connections;
            app.Type("FileSearch", "SEM-FICHEIROS");
            app.Sees("Sem resultados.");
            Check.Equal(0, app.Items("Files", (object row) => row.ToString()).Count);
            app.Type("FileSearch", "NEXhen");
            Check.Equal("nexHEN", app.Items("Files", (object row) => row.ToString()).Single());
            Check.Equal(connections, ps5.Connections);
        });

        void InFiles(Action<FakePs5, AppWindow> test)
        {
            using (var ps5 = NewPs5())
            {
                ConnectTo(ps5);
                using (var app = new AppWindow(_session))
                {
                    app.Click("NavFiles");
                    app.Sees("nexHEN");
                    test(ps5, app);
                }
            }
        }

        // ---- enviar payload ---------------------------------------------------------------

        public void SendsAPayload()
        {
            using (var elfldr = new FakeListener())
                WithElfldr(elfldr.Port, () =>
                {
                    _session.Store.UpdateConfig(c => c.Ps5Ip = "127.0.0.1");
                    using (var app = new AppWindow(_session))
                    {
                        ChoosePayload(app, FileOnPc("meu.elf", Elf));
                        app.Click("Enviar");
                        app.Answer("DialogOk");
                        Check.True(elfldr.Received.SequenceEqual(Elf), "o elfldr recebeu o ficheiro inteiro");
                        app.Sees("meu.elf");
                        Check.True(_session.Overview.History.Single().Ok, "fica nos últimos envios");
                    }
                });
        }

        public void ShowsWhyASendFailed() => WithElfldr(ClosedPort, () =>
        {
            const string Reason = "A PS5 não está a receber na porta 9021";
            _session.Store.UpdateConfig(c => c.Ps5Ip = "127.0.0.1");
            using (var app = new AppWindow(_session))
            {
                ChoosePayload(app, FileOnPc("meu.elf", Elf));
                app.Click("Enviar");
                app.Answer("DialogOk");
                Check.True(app.Dialog.Contains(Reason), "o motivo aparece logo: " + app.Dialog);
                app.Answer("DialogOk");
                app.Sees("meu.elf — falhou");
                Check.True(app.Text.Contains(Reason), "o motivo fica nos últimos envios");
            }
        });

        // ---- tarefas e perguntas ------------------------------------------------------------

        public void CancelsATask()
        {
            using (var app = new AppWindow(_session))
            {
                app.Start(report => { while (true) { report(50, "A trabalhar"); Thread.Sleep(5); } });
                app.Sees("A trabalhar");
                app.Click("CancelJob");
                app.Done();
                app.Sees("Cancelado.");
                Check.True(!app.DialogOpen, "cancelar não é um erro");
                app.Start(_ => { });
                app.Done();
            }
        }

        /// <summary>Um clique que já ia a caminho nunca pode responder a outra pergunta.</summary>
        public void OneQuestionAtATime()
        {
            using (var app = new AppWindow(_session))
            {
                app.Ask("Primeira?");
                app.Ask("Segunda?");
                Check.True(app.Dialog.StartsWith("Primeira?"), app.Dialog);
                app.Answer("DialogOk");
                app.Wait(() => app.DialogOpen, "a segunda pergunta");
                Check.True(app.Dialog.StartsWith("Segunda?"), app.Dialog);
                app.Answer("DialogCancel");
                Check.True(!app.DialogOpen, "não sobra nenhuma");
            }
        }

        // ---- idiomas ------------------------------------------------------------------------

        public void ChangesTheLanguageInTheSameSession()
        {
            try
            {
                using (var ps5 = NewPs5("Jogo de teste"))
                {
                    ConnectTo(ps5);
                    using (var app = new AppWindow(_session))
                    {
                        app.Click("NavSettings");
                        app.Choose("Languages", (object item) => item.ToString().Contains("English"));
                        Check.Equal("en", Lang.Current.Code);
                        Check.Equal("en", new Store(_session.Store.Folder).Config.Language, "idioma gravado;");
                        app.Click("NavPs5");
                        app.Sees("Jogo de teste");
                    }
                }
            }
            finally { Lang.Use("pt"); }
        }

        // ---- sem PS5 ------------------------------------------------------------------------

        public void TheDemoNeverTouchesTheConsole()
        {
            using (var ps5 = NewPs5())
            using (var elfldr = new FakeListener())
                WithElfldr(elfldr.Port, () =>
                {
                    Publish("nexhen", "v99", "nexHEN-PS5.elf");
                    _session.Store.UpdateConfig(c => { c.Ps5Ip = "127.0.0.1"; c.Ps5FtpPort = ps5.FtpPort; });
                    using (var app = new AppWindow(_session))
                    {
                        app.Click("TryDemo");
                        app.Click("Atualizar: nexHEN");
                        app.Answer("DialogOk");
                        ChoosePayload(app, FileOnPc("meu.elf", Elf));
                        app.Click("Enviar");
                        app.Answer("DialogOk");
                        app.Click("NavFiles");
                        app.Drop(FileOnPc("notas.txt", "x"));
                        Check.Equal(0, ps5.Connections + elfldr.Connections, "ligações à consola durante a demonstração;");

                        app.Click("LeaveDemo");
                        app.Sees("nexHEN");
                    }
                });
        }

        /// <summary>Um ecrã com um texto mal traduzido ou grande demais só se nota nesse idioma.</summary>
        public void HomeShowsOnlyTheNewScanChanges()
        {
            _session.Store.SaveScan(new Scan { Host = "one" });
            _session.Store.SaveScan(new Scan { Host = "one", Apps = { new InstalledApp { Tid = "test", Name = "Example" } } });
            _session.Refresh();
            using (var app = new AppWindow(_session))
            {
                app.Click("Changes");
                app.Wait(() => app.DialogOpen, "abrir alterações");
                Check.True(app.Dialog.Contains("Novos") && app.Dialog.Contains("Example"), "mostra a aplicação nova");
                app.Answer("DialogOk");
            }
        }

        public void OldDownloadsRequireConfirmation()
        {
            var store = _session.Store;
            var tool = _session.Overview.Find("orion").Tool;
            var folder = Path.Combine(store.Downloads, tool.Id);
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "old.zip");
            File.WriteAllText(path, "old");
            File.WriteAllText(Downloads.VersionsFile(folder), "{\"old.zip\":\"v1.0\"}");
            store.UpdateReleases(cache => cache.Repos[tool.ReleaseKey] = new Release { Tag = "v2.0" });
            using (var app = new AppWindow(_session))
            {
                app.Click("NavSettings");
                app.Click("Limpar downloads antigos…");
                app.Wait(() => app.DialogOpen, "rever downloads");
                Check.True(app.Dialog.Contains("old.zip") && app.Dialog.Contains("3 B"), "mostra nome e tamanho");
                app.Answer("DialogCancel");
                Check.True(File.Exists(path), "cancelar mantém o ficheiro");
                app.Click("Limpar downloads antigos…");
                app.Answer("DialogOk");
                app.Wait(() => !File.Exists(path), "limpar após confirmar");
            }
        }

        public void FavoriteMovesToTopAndKeepsSelection()
        {
            using (var app = new AppWindow(_session))
            {
                app.Click("NavTools");
                app.Choose("List", (ToolRow row) => row.State.Tool.Id == "orion");
                app.Click("Favorite");
                Check.Equal("orion", app.Items("List", (ToolRow row) => row.State.Tool.Id).First());
                Check.True(new Session(_session.Store.Folder).IsFavorite("orion"), "favorito guardado");
                app.Click("Favorite");
                Check.True(!_session.IsFavorite("orion"), "retirar a mesma ferramenta");
            }
        }

        public void EveryPageFitsInEveryLanguage()
        {
            try
            {
                using (var ps5 = NewPs5())
                {
                    ps5.Put("/data/ftpsrv-ps5.elf", "x");
                    foreach (var language in Lang.All)
                    {
                        var session = NewSession(language.Code);
                        using (var app = new AppWindow(session))
                        {
                            app.Shrink();
                            void Fits(string where) => Check.Equal("", string.Join(", ", app.CutButtons), $"botões cortados em {where} ({language.Name});");
                            foreach (Page page in Enum.GetValues(typeof(Page)))
                            {
                                app.Click("Nav" + page);
                                Fits(page.ToString());
                            }
                            // Só com uma consola e um ficheiro escolhido é que aparecem todos os botões dos ficheiros.
                            session.Store.UpdateConfig(c => { c.Ps5Ip = "127.0.0.1"; c.Ps5FtpPort = ps5.FtpPort; });
                            app.Click("NavFiles");
                            app.Select("ftpsrv-ps5.elf");
                            Fits("Files, com um ficheiro escolhido");
                        }
                    }
                }
            }
            finally { Lang.Use("pt"); }
        }

        // ---- apoio --------------------------------------------------------------------------

        const int ClosedPort = 1;

        string Address => $"{_session.Store.Config.Ps5Ip}:{_session.Store.Config.Ps5FtpPort}";

        /// <summary>Com as versões dadas como verificadas: senão, a janela ia à Internet ao abrir.</summary>
        static Session NewSession(string language = "pt")
        {
            var folder = Path.Combine(Program.TempFolder, "dados-" + language);
            var store = new Store(folder);
            store.UpdateConfig(c => c.Language = language);
            store.UpdateReleases(c => c.CheckedAt = Store.Now());
            return new Session(folder);
        }

        static FakePs5 NewPs5(string game = "Jogo")
        {
            var ps5 = new FakePs5(Path.Combine(Program.TempFolder, game));
            ps5.Put("/user/appmeta/PPSA00001/param.json", $"{{\"titleId\":\"PPSA00001\",\"titleName\":\"{game}\",\"contentVersion\":\"01.004.000\"}}");
            ps5.Put("/data/nexHEN/logs/1.log", "nexHEN v1.20\n");
            return ps5;
        }

        void ConnectTo(FakePs5 ps5)
        {
            _session.Store.UpdateConfig(c => { c.Ps5Ip = "127.0.0.1"; c.Ps5FtpPort = ps5.FtpPort; });
            _session.ScanPs5((_, __) => { });
            _session.Refresh();
        }

        static void Connect(AppWindow app, string ip, int port)
        {
            app.Type("Ip", ip);
            app.Click("Options");
            app.Type("Port", port.ToString());
            app.Click("Ligar");
            app.Done();
        }

        /// <summary>Uma versão publicada e já descarregada para o PC: nada vai à Internet.</summary>
        void Publish(string toolId, string tag, string file)
        {
            var tool = _session.Catalog.Tools.Find(t => t.Id == toolId);
            var folder = Path.Combine(_session.Store.Downloads, toolId);
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, file), Elf);
            File.WriteAllText(Path.Combine(folder, ".versions.json"), $"{{\"{file}\": \"{tag}\"}}");
            _session.Store.UpdateReleases(c => c.Repos[tool.ReleaseKey] = new Release { Tag = tag, Assets = { new Asset { Name = file, Size = Elf.Length } } });
            _session.Refresh();
        }

        /// <summary>Com a porta do elfldr escolhida: em «Automático», a app via as portas verdadeiras deste PC.</summary>
        static void ChoosePayload(AppWindow app, string file)
        {
            app.Click("NavSend");
            app.Drop(file);
            app.Click("Detalhes");
            app.Click("PortElfldr");
        }

        static string FileOnPc(string name, string content) => FileOnPc(name, Encoding.UTF8.GetBytes(content));

        static string FileOnPc(string name, byte[] content)
        {
            var path = Path.Combine(Program.TempFolder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, content);
            return path;
        }

        static void WithElfldr(int port, Action test)
        {
            var map = Installer.MapPort;
            Installer.MapPort = service => service == Ports.Elfldr ? port : ClosedPort;
            try { test(); }
            finally { Installer.MapPort = map; }
        }
    }

    /// <summary>
    /// A janela da app, usada como uma pessoa a usa: só se clica e escreve no que está à vista e disponível.
    /// Cada controlo procura-se pelo x:Name, pelo texto ou pelo nome para leitores de ecrã.
    /// </summary>
    sealed class AppWindow : IDisposable
    {
        const int PatienceMs = 30000;
        public AppWindow(Session session)
        {
            Do(() => { Application.Current.MainWindow = new Shell(session); Shell.Show(); });
        }

        /// <summary>Mudar de idioma cria outra janela: a que conta é sempre a principal.</summary>
        static Shell Shell => (Shell)Application.Current.MainWindow;

        public void Dispose() => Do(() => Shell.Close());

        // ---- ver ----------------------------------------------------------------------------

        /// <summary>Todos os textos à vista.</summary>
        public string Text => Read(() => string.Join("\n", Visible<TextBlock>().Select(t => t.Text).Where(t => t != "")));

        public bool DialogOpen => Read(() => Shell.DialogLayer.IsVisible);

        public string Dialog => Read(() => $"{Shell.DialogTitle.Text}\n{Shell.DialogText.Text}\n{Shell.DialogDetailText.Text}");

        public void Sees(string text) => Wait(() => Text.Contains(text), $"ver «{text}»");

        /// <summary>Espera que a tarefa em curso acabe.</summary>
        public void Done() => Wait(() => Read(() => Shell.Idle), "a tarefa acabar");

        public void Wait(Func<bool> condition, string what)
        {
            var clock = Stopwatch.StartNew();
            while (!condition())
            {
                if (clock.ElapsedMilliseconds > PatienceMs) throw new Exception($"Esperei demais por: {what}. No ecrã:\n{Text}");
                Thread.Sleep(5);
            }
        }

        /// <summary>Todas as linhas de uma lista, mesmo as que só se veem ao deslizar.</summary>
        public List<string> Items<T>(string list, Func<T, string> text) => Read(() => Find<Selector>(list).Items.Cast<T>().Select(text).ToList());

        /// <summary>Botões que não cabem no espaço que têm ou que saem da janela pela direita.</summary>
        public List<string> CutButtons => Read(() => Visible<ButtonBase>()
            .Where(b => LayoutInformation.GetLayoutClip(b) != null || b.TranslatePoint(new Point(b.ActualWidth, 0), Shell).X > Shell.ActualWidth)
            .Select(b => b.Content as string ?? b.Name).ToList());

        // ---- fazer --------------------------------------------------------------------------

        public void Click(string label) => Do(() =>
        {
            var target = Find<Control>(label, c => c is ButtonBase || c is Expander);
            Check.True(target.IsEnabled, $"«{label}» disponível");
            var peer = UIElementAutomationPeer.CreatePeerForElement(target);
            if (peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider button) button.Invoke();
            else if (peer.GetPattern(PatternInterface.SelectionItem) is ISelectionItemProvider choice) choice.Select();
            else ((IExpandCollapseProvider)peer.GetPattern(PatternInterface.ExpandCollapse)).Expand();
        });

        /// <summary>Escolhe linhas na lista de ficheiros.</summary>
        public void Select(params string[] names)
        {
            Wait(() => Read(() => names.All(n => Row(n) != null)), "ver " + string.Join(" e ", names));
            Do(() =>
            {
                var list = Find<ListBox>("Files");
                list.UnselectAll();
                foreach (var name in names) list.SelectedItems.Add(Row(name));
            });
        }

        public void SelectAll() => Do(() => Find<ListBox>("Files").SelectAll());

        /// <summary>Abre uma pasta da lista, como um duplo clique.</summary>
        public void Open(string name)
        {
            Select(name);
            Do(() => ((ListBoxItem)Find<ListBox>("Files").ItemContainerGenerator.ContainerFromItem(Row(name))).RaiseEvent(
                new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Control.MouseDoubleClickEvent }));
            Wait(() => Read(() => Visible<TextBlock>().Any(t => t.FontWeight == FontWeights.SemiBold && t.Text == name)), "a pasta " + name);
        }

        object Row(string name) => Visible<ListBox>().FirstOrDefault(l => l.Name == "Files")?.Items.Cast<object>().FirstOrDefault(i => i.ToString() == name);

        /// <summary>Espera pela pergunta ou pelo aviso, carrega no botão e espera pelo que daí resultar.</summary>
        public void Answer(string button)
        {
            Wait(() => DialogOpen, "a pergunta");
            Click(button);
            Done();
        }

        public void Type(string field, string text) => Do(() =>
        {
            var peer = UIElementAutomationPeer.CreatePeerForElement(Find<TextBox>(field));
            ((IValueProvider)peer.GetPattern(PatternInterface.Value)).SetValue(text);
        });

        public void Press(string field, Key key) => Do(() => Find<Control>(field).RaiseEvent(
            new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(Shell), 0, key) { RoutedEvent = Keyboard.KeyDownEvent }));

        public void Choose<T>(string list, Func<T, bool> which) => Do(() =>
        {
            var box = Find<Selector>(list);
            if (box is ComboBox closed) closed.IsDropDownOpen = true;
            box.SelectedItem = box.Items.Cast<T>().First(which);
            if (box is ComboBox open) open.IsDropDownOpen = false;
        });

        /// <summary>Larga ficheiros do Explorador no ecrã aberto. O WPF não tem outra forma de criar este evento.</summary>
        public void Drop(params string[] files) => Drop(DragDropEffects.Copy, files);

        /// <summary>Devolve o que a app respondeu a quem largou os ficheiros.</summary>
        public DragDropEffects Drop(DragDropEffects allowed, params string[] files) => Read(() =>
        {
            var view = (UIElement)Shell.Content1.Content;
            var constructor = typeof(DragEventArgs).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single();
            foreach (var step in new[] { DragDrop.PreviewDropEvent, DragDrop.DropEvent })
            {
                var drop = (DragEventArgs)constructor.Invoke(new object[] { new DataObject(DataFormats.FileDrop, files), DragDropKeyStates.None, allowed, view, new Point() });
                drop.RoutedEvent = step;
                view.RaiseEvent(drop);
                if (drop.Handled) return drop.Effects;
            }
            return DragDropEffects.None;
        });

        /// <summary>Com uma janela do Windows aberta por cima, a app continua a trabalhar: a pasta pedida antes acaba por abrir.</summary>
        public void OpenWhileAsking(string name)
        {
            ((ListBoxItem)Find<ListBox>("Files").ItemContainerGenerator.ContainerFromItem(Row(name))).RaiseEvent(
                new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Control.MouseDoubleClickEvent });
            var clock = Stopwatch.StartNew();
            while (!Visible<TextBlock>().Any(t => t.FontWeight == FontWeights.SemiBold && t.Text == name) && clock.ElapsedMilliseconds < PatienceMs)
            {
                var frame = new System.Windows.Threading.DispatcherFrame();
                Shell.Dispatcher.BeginInvoke(new Action(() => frame.Continue = false), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                System.Windows.Threading.Dispatcher.PushFrame(frame);
            }
        }

        public void Start(Action<Report> task) => Do(() => { _ = Shell.Run("Tarefa", task); });

        public void Ask(string question) => Do(() => { _ = Shell.Confirm(question, "", "Sim"); });

        /// <summary>A janela mais pequena que a app deixa ter.</summary>
        public void Shrink() => Do(() => { Shell.Width = Shell.MinWidth; Shell.Height = Shell.MinHeight; });

        // ---- procurar -------------------------------------------------------------------------

        T Find<T>(string label, Func<T, bool> where = null) where T : Control
        {
            var found = Visible<T>().Where(c => (where == null || where(c)) && IsCalled(c, label)).ToList();
            if (found.Count == 1) return found[0];
            throw new Exception($"Há {found.Count} «{label}» à vista. No ecrã:\n" + string.Join("\n", Visible<TextBlock>().Select(t => t.Text)));
        }

        static bool IsCalled(Control control, string label) => control.Name == label || AutomationProperties.GetName(control) == label
            || (control is HeaderedContentControl section ? section.Header : (control as ContentControl)?.Content) as string == label;

        IEnumerable<T> Visible<T>() => Visible(Shell).OfType<T>();

        static IEnumerable<DependencyObject> Visible(DependencyObject root)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is UIElement element && !element.IsVisible) continue;
                yield return child;
                foreach (var inside in Visible(child)) yield return inside;
            }
        }

        // ---- thread da interface ----------------------------------------------------------------

        static T Read<T>(Func<T> read)
        {
            var result = default(T);
            Do(() => result = read());
            return result;
        }

        static void Do(Action action) => UiThread.Run(action);
    }
}

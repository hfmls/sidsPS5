using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SidsPS5.Core;

namespace SidsPS5.Tests
{
    /// <summary>Ficheiros e pastas inteiras contra a PS5 simulada.</summary>
    class RemoteFilesTests
    {
        static readonly Action<string> Quiet = _ => { };

        // ---- nomes e caminhos -------------------------------------------------------------

        public void KnowsWhatIsSafeToTouch()
        {
            foreach (var path in new[] { "/", "/data", "/system", "/user", "/user/data", "/user/home", "/mnt", "/mnt/usb0", "/mnt/ext1" })
                Check.True(RemotePath.IsFixed(path), path + " não se apaga");
            foreach (var path in new[] { "/data/x", "/mnt/usb0/x", "/user/data/x", "/user/home/1000" })
                Check.True(!RemotePath.IsFixed(path), path + " pode mudar");
            foreach (var path in new[] { "/data", "/data/homebrew/x", "/user/data/x", "/mnt/usb0", "/mnt/usb7/x", "/mnt/ext0/x" })
                Check.True(!RemotePath.IsSystem(path), path + " é do utilizador");
            foreach (var path in new[] { "/", "/system/x", "/user/home/1000", "/database/x", "/mnt/sandbox/x", "/system_data/priv" })
                Check.True(RemotePath.IsSystem(path), path + " é do sistema");
            Check.Equal("/mnt/usb0", RemotePath.Disk("/mnt/usb0/a/b"));
            Check.Equal("/data", RemotePath.Disk("/data/a/b"));
        }

        public void RefusesBadNames()
        {
            foreach (var name in new[] { "", "  ", ".", "..", "a/b", "a\\b", "a:b", "a\nb", "a*", new string('é', 126) })
                Check.True(RemotePath.NameProblem(name) != null, $"«{name}» não serve");
            foreach (var name in new[] { "a", ".config", "Ação 2.pkg", "jogo [v1.0] (pt)", new string('a', 250) })
                Check.Equal(null, RemotePath.NameProblem(name), name);
        }

        // ---- criar, mudar o nome e mover -----------------------------------------------------

        public void CreatesAFolderOnlyIfTheNameIsFree()
        {
            With((ps5, ftp) =>
            {
                ps5.Put("/data/jogos/a.txt", "a");
                ftp.CreateFolder("/data/novos jogos");
                Check.True(ps5.HasFolder("/data/novos jogos"), "pasta criada");
                Check.Fails("Já existe «jogos» em /data", () => ftp.CreateFolder("/data/jogos"));
                Check.Fails("Já existe «a.txt»", () => ftp.CreateFolder("/data/jogos/a.txt"));
                Check.Fails("não existe na PS5", () => ftp.CreateFolder("/data/nada/x"));
            });
        }

        /// <summary>A consola substitui sem avisar: é a app que tem de o impedir.</summary>
        public void RenamingNeverReplaces()
        {
            With((ps5, ftp) =>
            {
                ps5.Put("/data/a.txt", "a");
                ps5.Put("/data/b.txt", "b");
                ps5.Put("/data/pasta/c.txt", "c");
                Check.Fails("Já existe «b.txt» em /data", () => ftp.Move("/data/a.txt", "/data/b.txt"));
                Check.Fails("Já existe «pasta» em /data", () => ftp.Move("/data/a.txt", "/data/pasta"));
                Check.Equal("a b c", string.Join(" ", ftp.ReadText("/data/a.txt", 9), ftp.ReadText("/data/b.txt", 9), ftp.ReadText("/data/pasta/c.txt", 9)));
                Check.True(!ps5.Commands.Any(c => c.StartsWith("RN") || c.StartsWith("DELE")), "nada foi mudado nem apagado");

                ftp.Move("/data/a.txt", "/data/pasta/a.txt");
                ftp.Move("/data/pasta", "/data/outra");
                ftp.Move("/data/b.txt", "/data/B.txt");
                Check.Equal("outra B.txt | a.txt c.txt", Names(ftp, "/data") + " | " + Names(ftp, "/data/outra"));
                Check.Fails("não existe na PS5", () => ftp.Move("/data/nada", "/data/x"));
                foreach (var path in new[] { "/data", "/mnt/usb0", "/system" }) Check.Fails("pasta principal", () => ftp.Move(path, path + "2"));
            });
        }

        public void MovingToAnotherDiskIsExplained()
        {
            With((ps5, ftp) =>
            {
                ps5.Put("/data/a.txt", "a");
                ps5.Put("/mnt/usb0/b.txt", "b");
                ps5.ReplyInstead = line => line.StartsWith("RNTO") ? "550 Cross-device link" : null;
                Check.Fails("mover «a.txt» para outro disco", () => ftp.Move("/data/a.txt", "/mnt/usb0/a.txt"));
                Check.Fails("550 Cross-device link", () => ftp.Move("/data/a.txt", "/data/c.txt"));
            });
        }

        // ---- enviar ------------------------------------------------------------------------------

        public void UploadsAWholeFolder()
        {
            With((ps5, ftp) =>
            {
                ps5.Put("/data/jogos/leia.txt", "antigo");
                var plan = RemoteFiles.PlanUpload(ftp, new[] { LocalFolder("jogos", "leia.txt=novo", "sub/um.bin=1", "sub/fundo/dois.bin=22", "vazia/"), LocalFile("solto.txt", "s") }, "/data", Quiet);
                Check.Equal("/data/jogos/sub /data/jogos/sub/fundo /data/jogos/vazia", string.Join(" ", plan.Folders.OrderBy(f => f)));
                Check.Equal(4, plan.Files.Count);
                Check.Equal(8L, plan.Bytes);
                Check.Equal("/data/jogos/leia.txt", plan.Replaced.Single().Remote);
                Check.True(!ps5.Commands.Any(IsWrite), "preparar não escreve");

                var seen = new List<string>();
                RemoteFiles.Upload(ftp, plan, (index, done) => seen.Add($"{index}:{done}"));
                Check.Equal("novo", ftp.ReadText("/data/jogos/leia.txt", 9));
                Check.Equal("22", ftp.ReadText("/data/jogos/sub/fundo/dois.bin", 9));
                Check.Equal("s", ftp.ReadText("/data/solto.txt", 9));
                Check.True(ps5.HasFolder("/data/jogos/vazia"), "uma pasta vazia também vai");
                Check.Equal("3:8", seen.Last(), "progresso no fim;");
            });
        }

        /// <summary>Depois de um envio interrompido, passa só o que falta.</summary>
        public void ContinuesWhereItStopped()
        {
            With((ps5, ftp) =>
            {
                ps5.Put("/data/x", "x");
                var folder = LocalFolder("p", "1.txt=um", "2.txt=dois", "3.txt=tres");
                ps5.ReplyInstead = line => line.StartsWith("STOR /data/p/2") ? "552 Disk full" : null;
                Check.Fails("Ficheiros prontos: 1 de 3", () => RemoteFiles.Upload(ftp, RemoteFiles.PlanUpload(ftp, new[] { folder }, "/data", Quiet), (_, __) => { }));
                ps5.ReplyInstead = null;
                var plan = RemoteFiles.PlanUpload(ftp, new[] { folder }, "/data", Quiet);
                Check.Equal(1, plan.Replaced.Count);
                Check.Equal("2.txt 3.txt", string.Join(" ", plan.OnlyMissing().Files.Select(f => Path.GetFileName(f.Local))));
                RemoteFiles.Upload(ftp, plan.OnlyMissing(), (_, __) => { });
                Check.Equal("1.txt 2.txt 3.txt", Names(ftp, "/data/p"));
            });
        }

        public void RefusesConflictsBeforeSending()
        {
            With((ps5, ftp) =>
            {
                ps5.Put("/data/a/b.txt", "b");
                ps5.Put("/data/c", "c");
                Check.Fails("Já existe uma pasta chamada «a»", () => RemoteFiles.PlanUpload(ftp, new[] { LocalFile("a", "x") }, "/data", Quiet));
                Check.Fails("Já existe um ficheiro chamado «c»", () => RemoteFiles.PlanUpload(ftp, new[] { LocalFolder("c", "x=1") }, "/data", Quiet));
                Check.Fails("Não encontrei «nada»", () => RemoteFiles.PlanUpload(ftp, new[] { Path.Combine(Program.TempFolder, "nada") }, "/data", Quiet));
                Check.Fails("disco inteiro", () => RemoteFiles.PlanUpload(ftp, new[] { Path.GetPathRoot(Program.TempFolder) }, "/data", Quiet));
                Check.Fails("dois itens com o mesmo nome", () => RemoteFiles.PlanUpload(ftp, new[] { LocalFile("a", "x"), LocalFolder("b/A", "x=1") }, "/data", Quiet));
            });
        }

        // ---- descarregar -----------------------------------------------------------------------------

        public void DownloadsAWholeFolder()
        {
            With((ps5, ftp) =>
            {
                ps5.Put("/data/p/.config", "c");
                ps5.Put("/data/p/sub/a.txt", "a");
                ps5.Put("/data/solto.txt", "s");
                Directory.CreateDirectory(Path.Combine(ps5.Root, "data", "p", "vazia"));
                var folder = Path.Combine(Program.TempFolder, "destino");
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "solto.txt"), "antigo");

                var plan = RemoteFiles.PlanDownload(RemoteFiles.Read(ftp, "/data", ftp.List("/data"), Quiet), folder);
                Check.Equal("solto.txt", Path.GetFileName(plan.Replaced.Single().Local));
                Check.Equal(3, plan.Folders.Count, "pastas a criar;");
                RemoteFiles.Download(ftp, plan, (_, __) => { });
                Check.Equal("c a s", string.Join(" ", new[] { @"p\.config", @"p\sub\a.txt", "solto.txt" }.Select(f => File.ReadAllText(Path.Combine(folder, f)))));
                Check.True(Directory.Exists(Path.Combine(folder, "p", "vazia")), "uma pasta vazia também vem");
            });
        }

        /// <summary>O nome vem da consola: nunca pode sair da pasta escolhida nem apagar outro ficheiro.</summary>
        public void NamesFromTheConsoleStayInsideTheFolder()
        {
            var nodes = new[] { @"..\fora.txt", "a:b.txt", "CON", "Aa.txt", "aA.txt", "fim. " }.Select(n => new RemoteNode { Path = "/data/" + n }).ToList();
            var plan = RemoteFiles.PlanDownload(nodes, @"C:\base");
            foreach (var file in plan.Files) Check.Equal(@"C:\base", Path.GetDirectoryName(Path.GetFullPath(file.Local)), file.Remote);
            Check.Equal(nodes.Count, plan.Files.Select(f => f.Local.ToLowerInvariant()).Distinct().Count(), "nomes diferentes;");
        }

        // ---- apagar --------------------------------------------------------------------------------------

        public void DeletesAWholeFolder()
        {
            With((ps5, ftp) =>
            {
                ps5.Put("/data/p/a.txt", "a");
                ps5.Put("/data/p/sub/fundo/b.txt", "bb");
                ps5.Put("/data/fica.txt", "f");
                var nodes = RemoteFiles.Read(ftp, "/data", ftp.List("/data").Where(i => i.Name == "p"), Quiet);
                Check.Equal(5, nodes.SelectMany(n => n.All).Count(), "itens;");
                Check.True(!ps5.Commands.Any(IsWrite), "ler não apaga");
                RemoteFiles.Delete(ftp, nodes, Quiet);
                Check.Equal("fica.txt", Names(ftp, "/data"));
                foreach (var path in new[] { "/", "/data", "/mnt/usb0" })
                    Check.Fails("pasta principal", () => RemoteFiles.Delete(ftp, new[] { new RemoteNode { Path = path, IsFolder = true } }, Quiet));
            });
        }

        /// <summary>A ligação aparece como uma pasta normal: apagá-la não pode apagar o que está no destino.</summary>
        public void DeletingALinkKeepsItsTarget()
        {
            With((ps5, ftp) =>
            {
                ps5.Put("/data/jogo/importante.bin", "i");
                ps5.Put("/data/p/a.txt", "a");
                ps5.Links["/data/p/atalho"] = "/data/jogo";
                var nodes = RemoteFiles.Read(ftp, "/data", ftp.List("/data").Where(i => i.Name == "p"), Quiet);
                Check.True(nodes[0].All.Any(n => n.Path == "/data/p/atalho/importante.bin"), "a ligação parece uma pasta");
                RemoteFiles.Delete(ftp, nodes, Quiet);
                Check.Equal("jogo", Names(ftp, "/data"));
                Check.Equal("i", ftp.ReadText("/data/jogo/importante.bin", 9));
            });
        }

        public void WhatAppearsMeanwhileIsNotDeleted()
        {
            With((ps5, ftp) =>
            {
                ps5.Put("/data/p/a.txt", "a");
                var nodes = RemoteFiles.Read(ftp, "/data", ftp.List("/data"), Quiet);
                ps5.Put("/data/p/novo.txt", "n");
                Check.Fails("/data/p (550 Directory not empty)", () => RemoteFiles.Delete(ftp, nodes, Quiet));
                Check.Equal("novo.txt", Names(ftp, "/data/p"));
            });
        }

        public void AFolderInsideItselfIsNotFollowedForever()
        {
            With((ps5, ftp) =>
            {
                ps5.Put("/data/p/a.txt", "a");
                ps5.Links["/data/p/volta"] = "/data/p";
                Check.Fails("pastas a mais", () => RemoteFiles.Read(ftp, "/data", ftp.List("/data"), Quiet));
            });
        }

        // ---- o que não se pode perder ------------------------------------------------------------------------

        /// <summary>Um USB não deixa pôr um ficheiro por cima de outro: a troca tem dois passos e a ligação pode cair em qualquer um.</summary>
        public void ACutInTheMiddleOfTheSwapKeepsTheOldFileInItsPlace()
        {
            var wrong = new List<string>();
            foreach (var executed in new[] { false, true })
            foreach (var back in new[] { true, false })
                foreach (var step in new[] { "RNFR /mnt/usb0/a.bin", "RNTO /mnt/usb0/a.bin.*old", "RNFR /mnt/usb0/a.bin.*part$", "RNTO /mnt/usb0/a.bin$", "DELE /mnt/usb0/a.bin.*old" })
                    With((ps5, ftp) =>
                    {
                        foreach (var file in ftp.ListOrEmpty("/mnt/usb0")) ftp.Delete("/mnt/usb0/" + file.Name);
                        ps5.Put("/mnt/usb0/a.bin", "antigo");
                        var swapping = false;
                        var cut = false;
                        ps5.ReplyInstead = line =>
                        {
                            if (line != "RNTO /mnt/usb0/a.bin" || ps5.Get("/mnt/usb0/a.bin") == null) return null;
                            swapping = true;
                            return "550 File exists";
                        };
                        ps5.FailCommand = line => cut ? !back : swapping && System.Text.RegularExpressions.Regex.IsMatch(line, "^" + step + (step.EndsWith("a.bin") ? "$" : "")) && (cut = true);
                        ps5.CutAfter = executed;
                        var message = "";
                        try { ftp.Upload(LocalFile("a.bin", "novo"), "/mnt/usb0/a.bin"); }
                        catch (Ps5Exception e) { message = e.Message; }
                        ps5.FailCommand = null;
                        ps5.ReplyInstead = null;
                        var text = ps5.Text("/mnt/usb0/a.bin");
                        var names = Names(ftp, "/mnt/usb0");
                        var others = names.Split(' ').Where(n => n != "a.bin").ToList();
                        Check.True(cut, "a ligação caiu em " + step);
                        // Sem ligação não há como repor o antigo: a mensagem tem de dizer com que nome ficou.
                        var hidden = others.Where(o => !message.Contains(o) && (back || o.EndsWith(".old")));
                        if (hidden.Any() || text == null && (back || !others.Any(o => o.EndsWith(".old")))) wrong.Add($"{step} ({(executed ? "já feito" : "por fazer")}, {(back ? "volta a ligar" : "não volta a ligar")}): a.bin=«{text}», na consola: {names}. Mensagem: {message}");
                    });
            Check.Equal("", string.Join("\n", wrong));
        }

        /// <summary>«jogo.pkg.part» pode ser de outro programa, a meio de uma transferência: ninguém disse que ia ser apagado.</summary>
        public void OtherPartFilesAreNotTouched()
        {
            With((ps5, ftp) =>
            {
                ps5.Put("/data/jogo.pkg.part", "de outro programa");
                ftp.Upload(LocalFile("jogo.pkg", "novo"), "/data/jogo.pkg");
                Check.Equal("de outro programa", ps5.Text("/data/jogo.pkg.part"), "na consola, depois de enviar;");
                Check.Fails("Não consegui abrir", () => ftp.Upload(Path.Combine(Program.TempFolder, "nada"), "/data/jogo.pkg"));
                Check.Equal("de outro programa", ps5.Text("/data/jogo.pkg.part"), "na consola, depois de falhar;");
            });
        }

        public void OtherPartFilesOnThePcAreNotTouched()
        {
            With((ps5, ftp) =>
            {
                ps5.Put("/data/jogo.pkg", "novo");
                var part = LocalFile("jogo.pkg.part", "de outro programa");
                ftp.Download("/data/jogo.pkg", Path.Combine(Program.TempFolder, "jogo.pkg"));
                Check.True(File.Exists(part), "o ficheiro do outro programa continua no PC");
                Check.Equal("de outro programa", File.ReadAllText(part));
            });
        }

        /// <summary>Um antivírus ou a sincronização de uma pasta abre o ficheiro mal ele aparece: a troca falha, mas o antigo fica.</summary>
        public void AFailedSwapOnThePcKeepsTheOldFile()
        {
            With((ps5, ftp) =>
            {
                ps5.Put("/data/a.bin", "novo");
                var folder = Path.Combine(Program.TempFolder, "pc");
                Directory.CreateDirectory(folder);
                var local = Path.Combine(folder, "a.bin");
                File.WriteAllText(local, "antigo");
                var user = System.Security.Principal.WindowsIdentity.GetCurrent().User;
                var rule = new System.Security.AccessControl.FileSystemAccessRule(user, System.Security.AccessControl.FileSystemRights.CreateFiles, System.Security.AccessControl.AccessControlType.Deny);
                void Protect(bool on)
                {
                    var access = Directory.GetAccessControl(folder);
                    if (on) access.AddAccessRule(rule); else access.RemoveAccessRule(rule);
                    Directory.SetAccessControl(folder, access);
                }
                Exception error = null;
                try { ftp.Download("/data/a.bin", local, _ => Protect(true)); }
                catch (Exception e) { error = e; }
                finally { Protect(false); }
                Check.True(File.Exists(local), $"o ficheiro antigo ou o novo continua no PC; ficou: «{string.Join(" ", Directory.GetFiles(folder).Select(Path.GetFileName))}» ({error?.Message})");
            });
        }

        /// <summary>Se a consola não deixar apagar a ligação (disco só de leitura, montagem), o que está no destino não se toca.</summary>
        public void ALinkThatCannotBeDeletedKeepsItsTarget()
        {
            With((ps5, ftp) =>
            {
                ps5.Put("/data/jogo/importante.bin", "i");
                ps5.Put("/data/p/a.txt", "a");
                ps5.Links["/data/p/atalho"] = "/data/jogo";
                ps5.ReplyInstead = line => line == "DELE /data/p/atalho" ? "550 Read-only file system" : line == "RMD /data/p/atalho" ? "550 Not a directory" : null;
                var nodes = RemoteFiles.Read(ftp, "/data", ftp.List("/data").Where(i => i.Name == "p"), Quiet);
                Check.Fails("Read-only file system", () => RemoteFiles.Delete(ftp, nodes, Quiet));
                Check.Equal("i", ps5.Text("/data/jogo/importante.bin"), "o destino da ligação;");
            });
        }

        /// <summary>O FTP do nexHEN e o ftpsrv convertem os SELF (eboot.bin): a cópia tem de ser igual ao original, nos dois sentidos.</summary>
        public void GameExecutablesAreCopiedAsTheyAre()
        {
            GameCopy("SELF do nexHEN", converts: true, onlyToggles: false);
            GameCopy("SELF do ftpsrv, a converter", converts: true, onlyToggles: true);
            GameCopy("SELF do ftpsrv, sem converter", converts: false, onlyToggles: true);
        }

        static void GameCopy(string content, bool converts, bool onlyToggles) => With((ps5, ftp) =>
        {
            ps5.ConvertsSelf = converts;
            ps5.SelfOnlyToggles = onlyToggles;
            ps5.Put("/data/x.txt", "x");
            var target = Path.Combine(Program.TempFolder, "volta");
            Directory.CreateDirectory(target);
            LocalFile(@"jogo\eboot.bin", content);
            using (ftp)
            {
                RemoteFiles.Upload(ftp, RemoteFiles.PlanUpload(ftp, new[] { Path.Combine(Program.TempFolder, "jogo") }, "/data", Quiet), (_, __) => { });
                Check.Equal(content, ps5.Text("/data/jogo/eboot.bin"), "enviado;");
                RemoteFiles.Download(ftp, RemoteFiles.PlanDownload(RemoteFiles.Read(ftp, "/data", ftp.List("/data").Where(n => n.Name == "jogo"), Quiet), target), (_, __) => { });
                Check.Equal(content, File.ReadAllText(Path.Combine(target, @"jogo\eboot.bin")), "descarregado;");
            }
            if (!onlyToggles) Check.Equal(true, ps5.ConvertsSelf, "a consola fica como estava;");
        });

        // ---- apoio -------------------------------------------------------------------------------------------

        static void With(Action<FakePs5, FtpClient> test)
        {
            using (var ps5 = new FakePs5(Path.Combine(Program.TempFolder, "ps5")))
            using (var ftp = new FtpClient("127.0.0.1", ps5.FtpPort, timeout: 2000))
                test(ps5, ftp);
        }

        static string Names(FtpClient ftp, string folder) => string.Join(" ", ftp.List(folder).Select(i => i.Name));

        static bool IsWrite(string command) => new[] { "STOR", "MKD", "RMD", "DELE", "RNFR", "RNTO" }.Contains(command.Split(' ')[0]);

        static string LocalFile(string name, string content)
        {
            var path = Path.Combine(Program.TempFolder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, content);
            return path;
        }

        /// <summary>Cria uma pasta no PC com ficheiros «caminho=conteúdo»; um caminho que acaba em / é uma pasta vazia.</summary>
        static string LocalFolder(string name, params string[] files)
        {
            var folder = Path.Combine(Program.TempFolder, "pc", name);
            foreach (var file in files)
            {
                var parts = file.Split('=');
                var path = Path.Combine(folder, parts[0].Replace('/', '\\'));
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                if (parts.Length > 1) File.WriteAllText(path, parts[1]);
            }
            return folder;
        }
    }
}

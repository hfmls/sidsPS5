using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Core
{
    /// <summary>O que vai acontecer se o utilizador confirmar. Criar um plano não escreve nada na consola.</summary>
    class InstallPlan
    {
        public Tool Tool { get; set; }
        public Release Release { get; set; }
        public Asset Asset { get; set; }
        public string Host { get; set; }
        /// <summary>Porta que o utilizador confirma: a do payload ou a do FTP. O envio nunca usa outra.</summary>
        public int Port { get; set; }
        /// <summary>Pacotes: o caminho do ficheiro na consola.</summary>
        public string RemotePath { get; set; }
        /// <summary>App em pasta. LocalZip só é preenchido quando o ZIP vem do gestor de ficheiros.</summary>
        public string ZipId { get; set; }
        public string LocalZip { get; set; }
        public bool ExistingFolder { get; set; }
        /// <summary>Pacotes: outras versões da mesma ferramenta que já estão na consola. Saem quando a nova lá estiver inteira.</summary>
        public List<string> Replaces { get; } = new List<string>();
        /// <summary>PKG: o ShadowMount+ está ativo e instala-o sozinho.</summary>
        public bool Automatic { get; set; }
        /// <summary>Texto simples para a confirmação: o que se faz, onde e com que riscos.</summary>
        public string Summary { get; set; }
        /// <summary>Detalhe técnico: porta, serviço, caminho na consola.</summary>
        public string Details { get; set; }
    }

    class InstallResult
    {
        /// <summary>false: o ficheiro chegou à PS5, mas a instalação ficou por confirmar.</summary>
        public bool Confirmed { get; set; }
        public string Message { get; set; }
        /// <summary>O que o utilizador tem de fazer a seguir; null se não houver nada.</summary>
        public string NextStep { get; set; }
    }

    /// <summary>Instala ferramentas na PS5: payloads por TCP, pacotes por FTP e ShadowMount+.</summary>
    static class Installer
    {
        static string HomebrewFolder => Scanner.HomebrewFolders[0];

        /// <summary>Porta real de cada serviço: só os testes a desviam, para servidores em portas livres.</summary>
        internal static Func<int, int> MapPort = port => port;
        /// <summary>Duração de um segundo nas esperas pelo ShadowMount+; os testes encurtam-na.</summary>
        internal static int SecondMs = 1000;

        // ---- plano ------------------------------------------------------------

        /// <summary>Verifica primeiro se a PS5 está pronta a receber (antes de descarregar). asset null = ficheiro principal.</summary>
        public static InstallPlan Plan(Session session, Tool tool, Asset asset = null)
        {
            session.RequireReal();
            if (tool.InstallKind == InstallKind.None)
                throw new Ps5Exception(T("{0} não se instala diretamente na PS5. Descarrega o ficheiro e segue as instruções do projeto.", tool.Name));
            var release = Releases.Ensure(tool, session.Store);
            asset = asset ?? Releases.PickAsset(tool, release)
                ?? throw new Ps5Exception(T("A versão mais recente de {0} não traz um ficheiro para instalar na PS5. Vê a página do projeto.", tool.Name));

            var plan = new InstallPlan { Tool = tool, Release = release, Asset = asset, Host = session.Host };
            string destination, warning;
            if (tool.InstallKind == InstallKind.Payload)
            {
                plan.Port = Payload.ChoosePort(asset.Name, null, OpenPorts(plan.Host, Ports.Payload));
                var state = session.Overview.Find(tool.Id);
                warning = T("Fica a correr até reiniciares a consola.") + FirmwareWarning(tool, session.Overview.Firmware) + (state.OldCopy != null ? "\n\n" + state.Note : "");
                destination = T("Destino: porta {0} ({1})", plan.Port, Ports.Name(plan.Port));
            }
            else if (tool.InstallKind == InstallKind.HomebrewZip)
            {
                if (!asset.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) throw HomebrewZip.Invalid();
                warning = PrepareZip(session, plan, tool.ZipTitleId);
                destination = T("Destino: {0}, por FTP (porta {1})", plan.RemotePath, plan.Port);
            }
            else
            {
                if (!asset.Name.EndsWith(tool.InstallKind == InstallKind.Pkg ? ".pkg" : ".exfat", StringComparison.OrdinalIgnoreCase))
                    throw new Ps5Exception(T("{0} não é um pacote válido para esta ferramenta.", asset.Name));
                plan.Port = session.FindFtpPort();
                var isPkg = tool.InstallKind == InstallKind.Pkg;
                plan.Automatic = isPkg && ShadowMountInstallsPackages(plan.Host);
                // O nome vem da Internet: na consola usa-se o mesmo nome seguro que no PC.
                plan.RemotePath = (isPkg && !plan.Automatic ? Scanner.PackageFolder : HomebrewFolder) + "/" + Downloads.SafeName(asset.Name);
                warning = (isPkg && !plan.Automatic ? T("O ShadowMount+ não está ativo: depois de copiado, tens de o instalar na PS5.") : "") + ReplaceWarning(session, plan);
                destination = T("Destino: {0}, por FTP (porta {1})", plan.RemotePath, plan.Port);
                if (isPkg) destination += "\n" + (plan.Automatic ? T("Instalação: pelo ShadowMount+") : T("Instalação: na PS5, no Package Installer"));
            }
            var source = Downloads.Find(session.Store, tool, release, asset) != null ? T("O ficheiro já está no PC e vai ser enviado para a tua PS5 ({0}).", plan.Host)
                : tool.Official ? T("Vai ser descarregado da página oficial e enviado para a tua PS5 ({0}).", plan.Host)
                : T("Vai ser descarregado da página do projeto e enviado para a tua PS5 ({0}).", plan.Host);
            plan.Summary = $"{source} {warning}".TrimEnd();
            plan.Details = string.Join("\n", T("Ficheiro: {0}", asset.Name), T("Versão: {0}", VersionOf(release)), destination);
            return plan;
        }

        /// <summary>null para um ZIP comum. O gestor de ficheiros ainda pode enviá-lo sem o extrair.</summary>
        public static InstallPlan PlanZip(Session session, string path, string name, string expected = null)
        {
            session.RequireReal();
            var app = HomebrewZip.Inspect(path);
            if (expected != null && app?.Tid != expected) throw HomebrewZip.Invalid();
            if (app == null) return null;
            var plan = new InstallPlan { Host = session.Host, LocalZip = path, Asset = new Asset { Name = name } };
            plan.Summary = T("O ficheiro já está no PC e vai ser enviado para a tua PS5 ({0}).", plan.Host) + " " + PrepareZip(session, plan, app.Tid);
            plan.Details = T("Ficheiro: {0}", name) + "\n" + T("Destino: {0}, por FTP (porta {1})", plan.RemotePath, plan.Port);
            if (app.Version != null && Regex.IsMatch(app.Version, @"\A[0-9A-Za-z._-]{1,40}\z"))
                plan.Summary += "\n\n" + T("Versão: {0}", app.Version);
            return plan;
        }

        static string PrepareZip(Session session, InstallPlan plan, string tid)
        {
            if (!Regex.IsMatch(tid, @"\APPSA[0-9]{5}\z")) throw HomebrewZip.Invalid();
            plan.ZipId = tid;
            plan.Port = session.FindFtpPort();
            plan.RemotePath = RemotePath.Join(HomebrewFolder, tid);
            using (var ftp = OpenFtp(session, plan)) plan.ExistingFolder = CheckDestination(ftp, plan);
            return T("O ZIP vai ser extraído para {0}.", plan.RemotePath) + (plan.ExistingFolder
                ? "\n\n" + T("Fecha a app na PS5. Os ficheiros com o mesmo nome vão ser substituídos. Os outros ficam como estão.") : "");
        }

        // Nunca remover imagens ou criar uma segunda cópia do mesmo título noutro disco.
        static bool CheckDestination(FtpClient ftp, InstallPlan plan)
        {
            var existing = false;
            foreach (var folder in Scanner.HomebrewFolders)
                foreach (var item in ftp.ListOrEmpty(folder))
                {
                    var path = RemotePath.Join(folder, item.Name);
                    if (item.IsFolder && path == plan.RemotePath) { existing = true; continue; }
                    if (Regex.IsMatch(item.Name, "^" + plan.ZipId + @"(\.(ffpkg|ffpfsc|exfat)|-.*\.zip-app)?$", RegexOptions.IgnoreCase))
                        throw new Ps5Exception(T("Já existe uma cópia em {0}. Move-a para fora da pasta homebrew antes de instalar.", path));
                }
            return existing;
        }

        /// <summary>Vazio quando se sabe que a ferramenta serve para o firmware desta consola.</summary>
        static string FirmwareWarning(Tool tool, string firmware)
        {
            var fits = Versions.SupportsFirmware(tool, firmware);
            return fits == true ? ""
                : "\n\n" + (fits == false ? T("Atenção: é para o firmware {0} e a tua PS5 tem o {1}. Pode bloqueá-la.", tool.Fw, firmware)
                : string.IsNullOrEmpty(tool.Fw) ? T("Confirma que serve para o firmware da tua consola: um payload errado pode bloqueá-la.")
                : T("O projeto indica o firmware {0}. Confirma que serve para a tua consola: um payload errado pode bloqueá-la.", tool.Fw));
        }

        /// <summary>Diz o que já está na consola e vai ser substituído; vazio se não houver nada.</summary>
        static string ReplaceWarning(Session session, InstallPlan plan)
        {
            using (var ftp = OpenFtp(session, plan))
            {
                var exists = ftp.Size(plan.RemotePath) != null;
                if (plan.Tool.InstallKind == InstallKind.Pkg)
                    return exists ? "\n\n" + T("Esse pacote já lá está: só volta a ser enviado se estiver incompleto.") : "";
                // O nome pode trazer a versão, e o ShadowMount+ não aceita duas versões da mesma app.
                // Só sai o que tem o nome da ferramenta, com ou sem versão: «Burnout Overdrive.exfat» é um jogo.
                var own = $@"^({string.Join("|", plan.Tool.Aliases.Append(plan.Tool.Name).Select(Regex.Escape))})([-_ ]?v?[0-9]+(\.[0-9]+)+)?{Regex.Escape(Path.GetExtension(plan.RemotePath))}$";
                plan.Replaces.AddRange(Scanner.HomebrewFolders.SelectMany(folder => ftp.ListOrEmpty(folder)
                    .Where(i => !i.IsFolder && Regex.IsMatch(i.Name, own, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                    .Select(i => $"{folder}/{i.Name}")).Where(path => path != plan.RemotePath));
                var names = plan.Replaces.Concat(exists ? new[] { plan.RemotePath } : new string[0]).ToList();
                return names.Count == 0 ? "" : "\n\n" + T("O que lá está vai ser substituído: {0}", string.Join(", ", names));
            }
        }

        static FtpClient OpenFtp(Session session, InstallPlan plan) =>
            new FtpClient(plan.Host, plan.Port, session.Store.Config.Ps5User, session.Store.Config.Ps5Pass);

        // ---- execução -----------------------------------------------------------

        /// <summary>Executa um plano já confirmado pelo utilizador e regista o resultado no histórico.</summary>
        public static InstallResult Run(Session session, InstallPlan plan, Report report)
        {
            session.RequireReal();
            if (plan.Host != session.Host) throw new Ps5Exception(T("Entretanto mudaste de PS5. Abre a pasta outra vez."));
            var isPayload = plan.Tool?.InstallKind == InstallKind.Payload;
            var entry = new HistoryEntry
            {
                Label = plan.LocalZip != null ? plan.Asset.Name : $"{plan.Tool.Name} {VersionOf(plan.Release)}".Trim(),
                Target = isPayload ? $"{plan.Host}:{plan.Port}" : $"{plan.Host} (FTP)",
            };
            return Record(session, entry, () =>
            {
                var path = plan.LocalZip ?? Downloads.Get(session.Store, plan.Tool, plan.Release, plan.Asset,
                    (done, total) => report(Percent(0, 55, done, total), T("A descarregar {0}…", plan.Tool.Name)));
                var result = isPayload ? SendPayload(plan, path, entry, report)
                    : plan.ZipId != null ? InstallZip(session, plan, path, report) : InstallPackage(session, plan, path, report);
                if (isPayload) session.MarkSent(plan.Tool);
                if (result.Confirmed && plan.Tool != null) session.Store.UpdateState(s => s.SeenVersions[plan.Tool.Id] = plan.Release.Tag);
                return result;
            });
        }

        static InstallResult SendPayload(InstallPlan plan, string path, HistoryEntry entry, Report report)
        {
            // Já com o ficheiro no PC, confirma que serve para a porta aprovada: um .bin só vai para o elfldr se for mesmo um ELF.
            Payload.ChoosePort(plan.Asset.Name, Payload.IsElf(path), new[] { plan.Port });
            report(56, T("A enviar {0} para a PS5…", plan.Tool.Name));
            Payload.Send(plan.Host, MapPort(plan.Port), path);
            var page = Regex.Match(plan.Tool.Install ?? "", @"http://\{0\}:\d+").Value;
            return new InstallResult
            {
                Confirmed = true,
                Message = T("{0} enviado para a PS5.", entry.Label),
                NextStep = page == "" ? null : T("Abre {0} no browser do PC.", page.Replace("{0}", plan.Host)),
            };
        }

        static InstallResult InstallZip(Session session, InstallPlan plan, string path, Report report)
        {
            using (var temp = new ZipWorkspace())
            {
                var folder = HomebrewZip.Extract(path, plan.ZipId, temp.Folder, report);
                using (var ftp = OpenFtp(session, plan))
                {
                    if (CheckDestination(ftp, plan) && !plan.ExistingFolder)
                        throw new Ps5Exception(T("Já existe «{0}» em {1}.", plan.ZipId, HomebrewFolder));
                    ftp.EnsureFolder(HomebrewFolder);
                    var upload = RemoteFiles.PlanUpload(ftp, new[] { folder }, HomebrewFolder, p => report(65, T("A ver {0}…", p)));
                    if (!plan.ExistingFolder && !upload.Folders.Contains(plan.RemotePath))
                        throw new Ps5Exception(T("Já existe «{0}» em {1}.", plan.ZipId, HomebrewFolder));
                    // A versão só fica visível ao scanner quando a app já chegou inteira.
                    int Order(Transfer f) => f.Remote == plan.RemotePath + "/sce_sys/param.json" ? 2 : f.Remote == plan.RemotePath + "/eboot.bin" ? 1 : 0;
                    upload.Files.Sort((a, b) => Order(a).CompareTo(Order(b)));
                    RequireSpace(ftp, HomebrewFolder, upload.RequiredSpace());
                    var total = upload.Bytes;
                    RemoteFiles.Upload(ftp, upload, (i, done) => report(Percent(65, 98, done, total),
                        T("A enviar {0}… ({1} de {2})", RemotePath.Name(upload.Files[i].Remote), i + 1, upload.Files.Count)));
                }
            }
            return new InstallResult
            {
                Confirmed = true,
                Message = T("{0} copiado para a PS5.", plan.Tool?.Name ?? plan.ZipId),
                NextStep = T("Aguarda uns segundos. Se a app não aparecer no menu da PS5, volta a correr o ShadowMount+."),
            };
        }

        static InstallResult InstallPackage(Session session, InstallPlan plan, string path, Report report)
        {
            var tool = plan.Tool;
            var left = Upload(session, plan, path, report);
            if (tool.InstallKind == InstallKind.Pkg) return ConfirmPackage(plan, report);
            var next = T("Reinicia a PS5 ou o ShadowMount+ para o {0} aparecer.", tool.Name);
            if (tool.Id == "blackbox") next += " " + T("Não uses o Payload Manager para o abrir.");
            if (left.Count > 0) next = T("Apaga primeiro a versão antiga, que a PS5 não deixou apagar: {0}", string.Join(", ", left)) + "\n\n" + next;
            return new InstallResult { Confirmed = true, Message = T("{0} copiado para a PS5.", tool.Name), NextStep = next };
        }

        static void RequireSpace(FtpClient ftp, string folder, long required)
        {
            if (ftp.FreeBytes(folder) is long free && required > free)
                throw new Ps5Exception(T("O disco {0} não tem espaço suficiente: são precisos {1} e só há {2} livres.", folder, required + " B", free + " B"));
        }

        /// <summary>Envia o pacote e apaga as versões que ele substitui. Devolve as que a consola não deixou apagar.</summary>
        static List<string> Upload(Session session, InstallPlan plan, string path, Report report)
        {
            var left = new List<string>();
            using (var ftp = OpenFtp(session, plan))
            {
                // O nome de um PKG traz a versão. Nos outros pacotes, o mesmo nome e tamanho não provam que é o mesmo ficheiro.
                if (plan.Tool.InstallKind == InstallKind.Pkg && ftp.Size(plan.RemotePath) == new FileInfo(path).Length) return left;
                ftp.EnsureFolder(plan.RemotePath.Substring(0, plan.RemotePath.LastIndexOf('/')));
                RequireSpace(ftp, RemotePath.Parent(plan.RemotePath), new FileInfo(path).Length);
                ftp.Upload(path, plan.RemotePath, (done, total) => report(Percent(56, 90, done, total), T("A enviar {0} para a PS5…", plan.Tool.Name)), resume: true);
                foreach (var old in plan.Replaces)
                    try { ftp.Delete(old); }
                    catch (Ps5Exception) { left.Add(old); }
            }
            return left;
        }

        // ---- ShadowMount+ ---------------------------------------------------------

        /// <summary>Pede a instalação ao ShadowMount+. Só fica confirmada quando ele próprio diz que o pacote está instalado.</summary>
        static InstallResult ConfirmPackage(InstallPlan plan, Report report)
        {
            var name = plan.Tool.Name;
            InstallResult Pending(string message, string next) => new InstallResult { Message = message, NextStep = next };

            if (!plan.Automatic)
                return Pending(T("O {0} já está na PS5. Falta instalá-lo.", name), T("Na PS5, abre o Package Installer, nas Definições, e instala {0}.", plan.RemotePath));
            bool wasInstalled;
            try
            {
                report(91, T("A pedir a instalação ao ShadowMount+…"));
                RequestInstall(plan.Host, plan.RemotePath, out wasInstalled);
            }
            catch (Exception e) when (IsBadAnswer(e))
            {
                // O ShadowMount+ não troca uma app instalada por outra versão: insistir dava sempre o mesmo.
                return Pending(T("O {0} já está na PS5, mas o ShadowMount+ não o instalou ({1}).", name, Http.Explain(e)), e.Message.Contains("already installed")
                    ? T("Na PS5, abre o Package Installer, nas Definições, e instala {0}.", plan.RemotePath)
                    : T("Tenta de novo daqui a pouco: o ficheiro já não volta a ser enviado."));
            }

            var installed = WaitForInstall(plan.Host, plan.RemotePath, name, wasInstalled, report, out var active);
            if (installed) return new InstallResult { Confirmed = true, Message = T("{0} {1} instalado na PS5.", name, VersionOf(plan.Release)) };
            return active
                ? Pending(T("O {0} já está na PS5, mas a instalação ainda não acabou.", name), T("Confirma daqui a pouco, na PS5, se o {0} aparece.", name))
                : Pending(T("O {0} já está na PS5, mas o ShadowMount+ não confirmou a instalação.", name),
                    T("Vê se o {0} aparece na PS5. Se não aparecer, instala-o de novo: o ficheiro já não volta a ser enviado.", name));
        }

        /// <summary>Devolve o número do trabalho; null se o ShadowMount+ não o disser. wasInstalled: já constava como instalado antes do pedido.</summary>
        static string RequestInstall(string host, string path, out bool wasInstalled)
        {
            wasInstalled = IsInstalled(host, path);
            // Sem resposta não se sabe se o pedido foi aceite (pode já estar a instalar): é a espera que se segue que o diz.
            try { return Json.Text(CallShadowMount(host, "/packages/install", new Dictionary<string, object> { ["path"] = path }, 20000), "job_id"); }
            catch (Exception e) when (e is FormatException || e is WebException web && web.Response == null) { return null; }
        }

        /// <summary>
        /// Espera enquanto houver trabalho em curso. active: no fim, a instalação ainda decorria.
        /// job: o trabalho a seguir até ao fim; se falhar, o motivo sai como exceção (IsBadAnswer).
        /// </summary>
        static bool WaitForInstall(string host, string path, string name, bool wasInstalled, Report report, out bool active, string job = null)
        {
            const int Longest = 15 * 60, WithoutAnswer = 45, Idle = 5;
            var clock = Stopwatch.StartNew();
            double lastActive = 0;
            while (true)
            {
                var status = StorageStatus(host);
                active = status != null && status.TryGetValue("active", out var value) && value is true;
                // A lista só dá como instalado um jogo base: de uma atualização ou de um DLC, é o trabalho que diz como acabou.
                var ours = job != null && Json.Text(status, "job_id") == job;
                if (ours && !active) return Json.Text(status, "state") == "completed" ? true : throw new IOException(Json.Text(status, "result_error", "state"));
                var installed = !ours && IsInstalled(host, path);
                // Se já constava como instalado antes do pedido, isso só prova alguma coisa depois de o trabalho acabar.
                if (installed && !wasInstalled) return true;
                var seconds = clock.ElapsedMilliseconds / (double)SecondMs;
                if (active) lastActive = seconds;
                if (seconds > Longest || seconds - lastActive > (status == null ? WithoutAnswer : Idle)) return installed && !active;
                double.TryParse(Json.Text(status, "progress_percent"), NumberStyles.Float, CultureInfo.InvariantCulture, out var done);
                try { report(ours ? Percent(1, 99, (long)done, 100) : 95, T("A PS5 está a instalar {0}…", name)); }
                catch (OperationCanceledException) { return false; } // Só se desiste de esperar: a PS5 continua a instalar.
                Thread.Sleep(3 * SecondMs / 2);
            }
        }

        /// <summary>null quando o ShadowMount+ não respondeu (pode estar ocupado com a instalação).</summary>
        static Dictionary<string, object> StorageStatus(string host)
        {
            try { return Json.AsObject(CallShadowMount(host, "/games/storage/status")); }
            catch (Exception e) when (IsBadAnswer(e)) { return null; }
        }

        static bool IsInstalled(string host, string path)
        {
            var slash = path.LastIndexOf('/');
            // Sem a pasta no pedido, a lista vem vazia.
            var request = new Dictionary<string, object> { ["path"] = path.Substring(0, slash) };
            try { return IsListedAsInstalled(CallShadowMount(host, "/packages", request), path.Substring(slash + 1)); }
            catch (Exception e) when (IsBadAnswer(e)) { return false; }
        }

        static bool IsListedAsInstalled(object answer, string fileName)
        {
            var items = answer as List<object> ?? Json.AsObject(answer)?.Values.OfType<List<object>>().SelectMany(list => list) ?? new List<object>();
            return items.Select(Json.AsObject).Any(item => item != null
                && string.Equals(Json.Text(item, "path", "name", "file", "filename")?.Split('/').Last(), fileName, StringComparison.OrdinalIgnoreCase)
                && item.TryGetValue("installed", out var installed) && installed is true);
        }

        static bool ShadowMountInstallsPackages(string host)
        {
            if (!IsOpen(host, Ports.ShadowMount)) return false;
            object capabilities = null;
            try { Json.AsObject(CallShadowMount(host, "/version"))?.TryGetValue("capabilities", out capabilities); }
            catch (Exception e) when (IsBadAnswer(e)) { return false; }
            return capabilities is List<object> list ? list.Contains("pkg_install")
                : Json.AsObject(capabilities)?.TryGetValue("pkg_install", out var allowed) == true && allowed is true;
        }

        static object CallShadowMount(string host, string path, Dictionary<string, object> body = null, int timeout = 8000) =>
            Json.Parse(Http.PostJson($"http://{host}:{MapPort(Ports.ShadowMount)}/api/v1{path}", Json.Write(body ?? new Dictionary<string, object>()), timeout));

        static bool IsBadAnswer(Exception e) => Http.IsNetworkError(e) || e is FormatException;

        // ---- envio manual -----------------------------------------------------------

        /// <summary>Envia um ficheiro .elf/.bin escolhido no PC e regista no histórico.</summary>
        public static void SendFile(Session session, string path, int port, Report report)
        {
            session.RequireReal();
            if (!File.Exists(path)) throw new Ps5Exception(T("O ficheiro já não existe. Escolhe outro ficheiro .elf ou .bin."));
            var name = Path.GetFileName(path);
            Record(session, new HistoryEntry { Label = name, Target = $"{session.Host}:{port}" }, () =>
            {
                // Recusa um ficheiro que não seja ELF antes de tocar na consola.
                if (port == Ports.Elfldr) Payload.ChoosePort(name, Payload.IsElf(path), new[] { port });
                RequireOpen(session.Host, port);
                report(0, T("A enviar {0}…", name));
                Payload.Send(session.Host, MapPort(port), path);
                return new InstallResult { Confirmed = true, Message = T("{0} enviado para a PS5.", name) };
            });
        }

        /// <summary>Pede ao elfldr que carregue um endereço e regista no histórico.</summary>
        public static void SendUri(Session session, string uri, Report report)
        {
            session.RequireReal();
            Record(session, new HistoryEntry { Label = uri?.Trim(), Target = $"{session.Host}:{Ports.Elfldr}" }, () =>
            {
                report(20, T("A enviar o endereço para a PS5…"));
                RequireOpen(session.Host, Ports.Elfldr);
                Payload.SendUri(session.Host, MapPort(Ports.Elfldr), uri);
                return new InstallResult { Confirmed = true, Message = T("Endereço enviado para a PS5.") };
            });
        }

        // ---- ficheiros que já estão na consola --------------------------------------------

        /// <summary>Corre um .elf que já está na consola: o elfldr abre-o de lá. Regista no histórico.</summary>
        public static void RunOnConsole(Session session, string path, Report report)
        {
            session.RequireReal();
            var name = path.Split('/').Last();
            Record(session, new HistoryEntry { Label = name, Target = $"{session.Host}:{Ports.Elfldr}" }, () =>
            {
                report(20, T("A pedir à PS5 que corra {0}…", name));
                RequireOpen(session.Host, Ports.Elfldr);
                // O elfldr só pode receber um ELF: é o conteúdo que o diz, não o nome.
                using (var ftp = session.OpenFtp())
                {
                    var head = ftp.ReadHead(path, 4) ?? throw new Ps5Exception(T("Não consegui abrir {0} na PS5. Atualiza a pasta para veres se o ficheiro ainda lá está.", path));
                    if (!Payload.IsElf(head)) throw Payload.NotElf(name, false);
                }
                Payload.SendUri(session.Host, MapPort(Ports.Elfldr), Payload.FileAddress(path));
                return new InstallResult { Confirmed = true, Message = T("A PS5 recebeu o pedido para correr {0}.", name) };
            });
        }

        /// <summary>Pede ao ShadowMount+ que instale um .pkg que já está na consola e espera pela confirmação. Regista no histórico.</summary>
        public static InstallResult InstallOnConsole(Session session, string path, Report report)
        {
            session.RequireReal();
            var name = path.Split('/').Last();
            return Record(session, new HistoryEntry { Label = name, Target = $"{session.Host}:{Ports.ShadowMount}" }, () =>
            {
                if (!ShadowMountInstallsPackages(session.Host))
                    throw new Ps5Exception(T("O ShadowMount+ não está ativo, ou é uma versão que não instala pacotes.") + " " + T("Na PS5, abre o Package Installer, nas Definições, e instala {0}.", path));
                bool installed, active;
                try
                {
                    report(1, T("A pedir a instalação ao ShadowMount+…"));
                    var job = RequestInstall(session.Host, path, out var wasInstalled);
                    installed = WaitForInstall(session.Host, path, name, wasInstalled, report, out active, job);
                }
                catch (WebException e) when ((e.Response as HttpWebResponse)?.StatusCode == HttpStatusCode.Forbidden)
                {
                    throw new Ps5Exception(T("O ShadowMount+ não instala pacotes desta pasta. Põe o ficheiro em {0} e tenta de novo.", Scanner.PackageFolder), e);
                }
                catch (Exception e) when (IsBadAnswer(e))
                {
                    throw new Ps5Exception(T("O ShadowMount+ não instalou {0} ({1}). Resolve primeiro o que ele indica e tenta de novo.", name, Http.Explain(e)), e);
                }
                if (installed) return new InstallResult { Confirmed = true, Message = T("{0} instalado na PS5.", name) };
                return new InstallResult
                {
                    Message = active ? T("O {0} já está na PS5, mas a instalação ainda não acabou.", name) : T("O {0} já está na PS5, mas o ShadowMount+ não confirmou a instalação.", name),
                    NextStep = T("Confirma daqui a pouco, na PS5, se ficou instalado. Se não ficou, tenta de novo."),
                };
            });
        }

        // ---- comum --------------------------------------------------------------------

        /// <summary>Uma entrada no histórico por tentativa, corra bem ou mal.</summary>
        static InstallResult Record(Session session, HistoryEntry entry, Func<InstallResult> attempt)
        {
            try
            {
                var result = attempt();
                entry.Ok = true;
                entry.Pending = !result.Confirmed;
                entry.Detail = result.Message;
                return result;
            }
            catch (Exception e)
            {
                entry.Detail = e.Message;
                throw;
            }
            finally { session.Store.AddHistory(entry); }
        }

        static void RequireOpen(string host, int port)
        {
            if (port < 1 || port > 65535 || !IsOpen(host, port))
                throw new Ps5Exception(T("A PS5 não está a receber na porta {0} ({1}). Confirma que está ligada, com o jailbreak feito e o loader ativo.", port, Ports.Name(port)));
        }

        static bool IsOpen(string host, int port) => OpenPorts(host, port).Count == 1;

        static List<int> OpenPorts(string host, params int[] ports)
        {
            var open = Network.OpenPorts(host, ports.Select(MapPort));
            return ports.Where(p => open.Contains(MapPort(p))).ToList();
        }

        static string VersionOf(Release release) => release.Version ?? release.Tag;

        static int Percent(int from, int to, long done, long total) => total > 0 ? from + (int)((to - from) * done / total) : from;
    }
}

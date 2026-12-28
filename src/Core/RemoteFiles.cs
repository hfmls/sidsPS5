using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Core
{
    /// <summary>Caminhos da consola.</summary>
    static class RemotePath
    {
        public static string Join(string folder, string name) => folder.TrimEnd('/') + "/" + name;

        public static string Parent(string path)
        {
            var slash = path.LastIndexOf('/');
            return slash <= 0 ? "/" : path.Substring(0, slash);
        }

        public static string Name(string path) => path.Substring(path.LastIndexOf('/') + 1);

        public static bool IsInside(string path, string folder) => path.StartsWith(Join(folder, ""), StringComparison.Ordinal);

        /// <summary>Cada disco externo tem a sua pasta em /mnt; o resto distingue-se pela pasta principal.</summary>
        public static string Disk(string path) => Regex.Match(path, "^(/mnt)?/[^/]*").Value;

        /// <summary>A raiz, as pastas principais e os discos (/mnt/usb0): sem eles a consola não funciona.</summary>
        public static bool IsFixed(string path) => Regex.IsMatch(path, "^(/mnt|/user)?/[^/]*$");

        /// <summary>Fora de /data e dos discos externos, o que lá está é do sistema da consola.</summary>
        public static bool IsSystem(string path) => !Regex.IsMatch(path, "^((/user)?/data|/mnt/(usb|ext)[0-9]+)(/|$)");

        /// <summary>Falha se for uma pasta que não se apaga, não se move nem muda de nome.</summary>
        public static void RequireFree(string path)
        {
            if (IsFixed(path)) throw new Ps5Exception(T("{0} é uma pasta principal da consola: não se pode mover, mudar de nome nem apagar.", path));
        }

        /// <summary>O que está mal num nome novo; null se servir. Os caracteres recusados são os que um USB também não aceita.</summary>
        public static string NameProblem(string name) =>
            name.Trim() == "" ? T("Escreve um nome.")
            : Regex.IsMatch(name, @"[\\/:*?""<>|\x00-\x1F]") ? T("O nome não pode ter nenhum destes caracteres: {0}", "\\ / : * ? \" < > |")
            : name.Trim('.', ' ') == "" || Encoding.UTF8.GetByteCount(name) > 250 ? T("Esse nome não serve. Escolhe outro.")
            : null;
    }

    /// <summary>Um ficheiro a passar entre o PC e a consola.</summary>
    class Transfer
    {
        public string Local { get; set; }
        public string Remote { get; set; }
        public long Size { get; set; }
        /// <summary>Tamanho do que já está no destino com o mesmo nome; null se não houver nada.</summary>
        public long? Existing { get; set; }
    }

    /// <summary>Tudo o que uma transferência vai fazer.</summary>
    class TransferPlan
    {
        /// <summary>Pastas que faltam no destino, as de fora primeiro.</summary>
        public List<string> Folders { get; } = new List<string>();
        public List<Transfer> Files { get; } = new List<Transfer>();
        public long Bytes => Files.Sum(f => f.Size);
        /// <summary>Durante uma troca, a versão antiga e o temporário ocupam espaço ao mesmo tempo.</summary>
        public long RequiredSpace()
        {
            long peak = 0, used = 0;
            foreach (var file in Files)
            {
                peak = Math.Max(peak, used + file.Size);
                used += file.Size - (file.Existing ?? 0);
            }
            return peak;
        }
        public List<Transfer> Replaced => Files.Where(f => f.Existing != null).ToList();

        /// <summary>Deixa de fora os ficheiros que já estão no destino com o mesmo tamanho.</summary>
        public TransferPlan OnlyMissing()
        {
            var plan = new TransferPlan();
            plan.Folders.AddRange(Folders);
            plan.Files.AddRange(Files.Where(f => f.Existing != f.Size));
            return plan;
        }
    }

    /// <summary>Um ficheiro ou uma pasta da consola, com tudo o que tem dentro.</summary>
    class RemoteNode
    {
        public string Path { get; set; }
        public bool IsFolder { get; set; }
        public long Size { get; set; }
        public List<RemoteNode> Children { get; } = new List<RemoteNode>();
        public IEnumerable<RemoteNode> All => new[] { this }.Concat(Children.SelectMany(c => c.All));
    }

    /// <summary>
    /// Ficheiros e pastas inteiras, nos dois sentidos. Preparar só lê; quem chama confirma com o utilizador antes de executar.
    /// </summary>
    static class RemoteFiles
    {
        /// <summary>Só uma pasta que contém uma ligação para si própria passa daqui.</summary>
        const int MaxDepth = 40;

        // ---- preparar -------------------------------------------------------------

        /// <summary>Lê os itens de uma pasta e tudo o que têm dentro. visiting recebe cada pasta antes de ser lida.</summary>
        public static List<RemoteNode> Read(FtpClient ftp, string folder, IEnumerable<RemoteItem> items, Action<string> visiting, int depth = 0)
        {
            RequireDepth(depth, folder);
            ftp.KeepOriginals();
            return items.Select(item =>
            {
                var node = new RemoteNode { Path = RemotePath.Join(folder, item.Name), IsFolder = item.IsFolder, Size = item.IsFolder ? 0 : item.Size };
                if (!item.IsFolder) return node;
                visiting(node.Path);
                node.Children.AddRange(Read(ftp, node.Path, ftp.List(node.Path), visiting, depth + 1));
                return node;
            }).ToList();
        }

        public static TransferPlan PlanUpload(FtpClient ftp, ICollection<string> locals, string folder, Action<string> visiting)
        {
            // Um disco inteiro (D:\) não tem nome que se possa dar à pasta.
            if (locals.FirstOrDefault(l => Path.GetFileName(l) == "") is string drive) throw new Ps5Exception(T("{0} é um disco inteiro. Escolhe uma pasta dentro dele.", drive));
            var repeated = locals.GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
            if (repeated != null) throw new Ps5Exception(T("Escolheste dois itens com o mesmo nome («{0}»). Envia um de cada vez.", repeated.Key));
            ftp.KeepOriginals();
            var plan = new TransferPlan();
            AddLocal(ftp, plan, locals, folder, ftp.List(folder), visiting, 0);
            return plan;
        }

        /// <summary>there: o que já está nessa pasta da consola; null se ela ainda não existir.</summary>
        static void AddLocal(FtpClient ftp, TransferPlan plan, IEnumerable<string> locals, string folder, List<RemoteItem> there, Action<string> visiting, int depth)
        {
            RequireDepth(depth, folder);
            foreach (var local in locals)
            {
                var name = Path.GetFileName(local);
                var target = RemotePath.Join(folder, name);
                var isFolder = Directory.Exists(local);
                if (!isFolder && !File.Exists(local)) throw new Ps5Exception(T("Não encontrei «{0}» no PC.", name));
                // Num USB, «A.pkg» e «a.pkg» são o mesmo ficheiro: só a consola sabe responder.
                var same = there?.Find(i => i.Name == name) ?? there?.Find(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && ftp.Exists(target));
                if (same != null) RequireSameKind(isFolder, same.IsFolder, name, folder);
                if (!isFolder) { plan.Files.Add(new Transfer { Local = local, Remote = target, Size = new FileInfo(local).Length, Existing = same?.Size }); continue; }
                visiting(local);
                if (same == null) plan.Folders.Add(target);
                AddLocal(ftp, plan, Directory.GetFileSystemEntries(local), target, same == null ? null : ftp.List(target), visiting, depth + 1);
            }
        }

        public static TransferPlan PlanDownload(IEnumerable<RemoteNode> nodes, string folder)
        {
            var plan = new TransferPlan();
            AddRemote(plan, nodes, folder);
            return plan;
        }

        static void AddRemote(TransferPlan plan, IEnumerable<RemoteNode> nodes, string folder)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var node in nodes)
            {
                var name = LocalName(RemotePath.Name(node.Path));
                // Para o Windows, «A.txt» e «a.txt» são o mesmo ficheiro; para a consola, não.
                for (var i = 2; !used.Add(name); i++) name = $"{i} {LocalName(RemotePath.Name(node.Path))}";
                var local = Path.Combine(folder, name);
                var file = new FileInfo(local);
                var folderExists = Directory.Exists(local);
                if (file.Exists || folderExists) RequireSameKind(node.IsFolder, folderExists, name, folder);
                if (!node.IsFolder) { plan.Files.Add(new Transfer { Local = local, Remote = node.Path, Size = node.Size, Existing = file.Exists ? file.Length : (long?)null }); continue; }
                if (!folderExists) plan.Folders.Add(local);
                AddRemote(plan, node.Children, local);
            }
        }

        /// <summary>Nome válido no Windows, sem perder o ponto inicial de ficheiros como «.config».</summary>
        internal static string LocalName(string name) => Regex.Match(name, @"^\.*").Value + Downloads.SafeName(name);

        static void RequireSameKind(bool isFolder, bool existingIsFolder, string name, string folder)
        {
            if (isFolder == existingIsFolder) return;
            throw new Ps5Exception(existingIsFolder ? T("Já existe uma pasta chamada «{0}» em {1}. Muda o nome do ficheiro.", name, folder) : T("Já existe um ficheiro chamado «{0}» em {1}. Muda o nome da pasta.", name, folder));
        }

        static void RequireDepth(int depth, string folder)
        {
            if (depth > MaxDepth) throw new Ps5Exception(T("Há pastas a mais dentro umas das outras: {0}", folder));
        }

        // ---- executar -------------------------------------------------------------

        /// <summary>progress recebe a posição do ficheiro em curso e os bytes já passados, ao todo.</summary>
        public static void Upload(FtpClient ftp, TransferPlan plan, Action<int, long> progress)
        {
            ftp.KeepOriginals();
            foreach (var folder in plan.Folders) { progress(0, 0); ftp.MakeFolder(folder); }
            ForEach(plan, progress, (file, report) => ftp.Upload(file.Local, file.Remote, (done, _) => report(done), resume: true));
        }

        public static void Download(FtpClient ftp, TransferPlan plan, Action<int, long> progress)
        {
            ftp.KeepOriginals();
            foreach (var folder in plan.Folders) Directory.CreateDirectory(folder);
            ForEach(plan, progress, (file, report) => ftp.Download(file.Remote, file.Local, report));
        }

        static void ForEach(TransferPlan plan, Action<int, long> progress, Action<Transfer, Action<long>> pass)
        {
            long before = 0;
            for (var i = 0; i < plan.Files.Count; i++)
            {
                var (index, start) = (i, before);
                progress(index, start);
                try { pass(plan.Files[index], done => progress(index, start + done)); }
                catch (Ps5Exception e) when (index > 0)
                {
                    throw new Ps5Exception(e.Message + "\n\n" + T("Ficheiros prontos: {0} de {1}. Se tentares de novo, podes passar só o que falta.", index, plan.Files.Count), e);
                }
                before += plan.Files[index].Size;
            }
        }

        /// <summary>Apaga só o que foi lido antes e o utilizador confirmou.</summary>
        public static void Delete(FtpClient ftp, IEnumerable<RemoteNode> nodes, Action<string> visiting)
        {
            foreach (var node in nodes)
            {
                visiting(node.Path);
                RemotePath.RequireFree(node.Path);
                if (!node.IsFolder) { ftp.Delete(node.Path); continue; }
                if (ftp.TryDeleteFolder(node.Path)) continue;
                Delete(ftp, node.Children, visiting);
                ftp.DeleteFolder(node.Path);
            }
        }
    }
}

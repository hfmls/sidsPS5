using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Core
{
    enum ToolStatus { Unknown, NotInstalled, Installed, Outdated, Current }

    /// <summary>Uma ferramenta do catálogo com tudo o que se sabe dela agora.</summary>
    class ToolState
    {
        public Tool Tool { get; set; }
        public string CategoryName { get; set; }
        /// <summary>Última release conhecida; null se ainda não foi verificada.</summary>
        public Release Latest { get; set; }
        /// <summary>Ficheiro principal da release; null se não houver.</summary>
        public Asset Asset { get; set; }

        public ToolStatus Status { get; set; }
        /// <summary>Versão instalada; null se não for legível.</summary>
        public string Version { get; set; }
        /// <summary>De onde vem a prova de instalação (caminho, porta, programa).</summary>
        public string Source { get; set; }
        /// <summary>Explicação curta quando a versão não é comparável ou quando «Atualizar» não chega para a mudar.</summary>
        public string Note { get; set; }
        /// <summary>Payload guardado na consola numa versão antiga: enviar o novo não lhe toca. null se não houver.</summary>
        public string OldCopy { get; set; }
        public bool Running { get; set; }
        /// <summary>Não é precisa: outra ferramenta ativa já a inclui.</summary>
        public bool Covered { get; set; }
        /// <summary>Saiu uma release depois da última que o utilizador viu.</summary>
        public bool IsNew { get; set; }
        public bool Ignored { get; set; }
        /// <summary>Ficheiro desta versão já descarregado no PC.</summary>
        public string ReadyFile { get; set; }
        /// <summary>Payload enviado desde a última análise: corre em memória, onde a análise pode não o ver.</summary>
        public bool Sent { get; set; }
        /// <summary>Pacote já copiado para a PS5, mas ainda por instalar.</summary>
        public string PendingPackage { get; set; }

        public bool Installed => Status == ToolStatus.Installed || Status == ToolStatus.Outdated || Status == ToolStatus.Current;
        public bool CanInstall => Tool.InstallKind != InstallKind.None && Asset != null;
    }

    /// <summary>
    /// Cruza o catálogo com a análise da PS5 e do PC para decidir o estado de cada ferramenta.
    /// Junta todas as provas de instalação: a de maior prioridade prova a presença e a de maior
    /// prioridade com versão dá a versão.
    /// </summary>
    static class Status
    {
        public static string StatusText(ToolState t)
        {
            if (t.Covered) return T("Incluído no nexHEN");
            if (t.Sent) return T("Enviado");
            if (t.Ignored) return T("Versão ignorada");
            switch (t.Status)
            {
                case ToolStatus.Current: return T("Atualizado");
                case ToolStatus.Outdated: return T("Desatualizado");
                case ToolStatus.Installed: return T("Instalado");
                case ToolStatus.NotInstalled: return t.PendingPackage != null ? T("Copiado, por instalar") : T("Não instalado");
                default: return T("Por analisar");
            }
        }

        const string NexhenId = "nexhen", EtahenId = "etahen", AutoloaderId = "webkit-autoloader";
        const int VersionMarker = 90, StoredPayload = 45;
        /// <summary>Cópias antigas e envios por acabar: nunca provam uma instalação.</summary>
        static readonly Regex Backup = new Regex(@"\.(bak|old|prev|part)$", RegexOptions.IgnoreCase);
        static readonly Regex FolderVersion = new Regex(@"-(\d+(?:\.\d+)+)(?:\.zip-app)?$", RegexOptions.IgnoreCase);
        /// <summary>O Payload Manager guarda cada payload numa pasta com o nome dele: «etahen» ou «elfldr@e8cce5d1».</summary>
        static readonly Regex PayloadFolder = new Regex(@"/pldmgr/.+/([^/@]+)(?:@[^/]*)?/[^/]+$", RegexOptions.IgnoreCase);

        /// <summary>readyFile: caminho do ficheiro já descarregado (Downloads.Find), ou null.</summary>
        public static ToolState Evaluate(Tool tool, Release latest, Scan scan, State state, string readyFile)
        {
            var proofs = (tool.IsPc ? PcProofs(tool, state) : Enumerable.Empty<Proof>())
                .Concat(scan != null ? Ps5Proofs(tool, scan) : Enumerable.Empty<Proof>()).ToList();
            var result = new ToolState
            {
                Tool = tool,
                Latest = latest,
                Asset = Releases.PickAsset(tool, latest),
                ReadyFile = readyFile,
                Source = Best(proofs)?.Source,
                Version = Best(proofs.Where(p => p.Version != null && (!tool.VersionIgnore || p.Rank == VersionMarker)))?.Version,
                Running = scan != null && ServiceActive(tool, scan),
                Covered = scan != null && Covers(tool.IncludedIn, scan),
                IsNew = latest != null && latest.Available && !latest.IsCommit
                    && state.SeenVersions.TryGetValue(tool.Id, out var seen) && seen != latest.Tag,
            };
            if (proofs.Count > 0)
            {
                SetInstalledStatus(result, scan);
                // Mesmo quando a versão vem do serviço que está a correr, é a cópia guardada que pode voltar depois de reiniciar.
                var stored = tool.VersionIgnore ? null : Best(proofs.Where(p => p.Rank == StoredPayload));
                if (stored != null && result.Status == ToolStatus.Outdated && tool.InstallKind == InstallKind.Payload
                    && IsNewer(Releases.ComparableVersion(latest), stored.Version)) ExplainOldCopy(result, stored);
            }
            else
            {
                result.Status = (tool.IsPc ? state.PcScanAt != null : scan != null) ? ToolStatus.NotInstalled : ToolStatus.Unknown;
                if (scan != null) result.PendingPackage = PendingPackage(tool, scan);
            }
            return result;
        }

        static void SetInstalledStatus(ToolState t, Scan scan)
        {
            t.Status = ToolStatus.Installed;
            if (t.Covered) { t.Note = T("O nexHEN já inclui FTP."); return; }
            if (t.Version == null) t.Note = t.Tool.VersionNote;
            // Um commit não tem versão: nunca torna nada desatualizado.
            if (t.Latest?.Available != true || t.Latest.IsCommit) return;

            if (t.Version != null)
            {
                var order = Versions.Compare(t.Version, Releases.ComparableVersion(t.Latest));
                if (order != null) t.Status = order < 0 ? ToolStatus.Outdated : ToolStatus.Current;
            }
            else if (t.Tool.VerifySize && IsLatestFile(t, scan) is bool same)
            {
                t.Status = same ? ToolStatus.Current : ToolStatus.Outdated;
                if (same) t.Note = T("Mesmo ficheiro da última versão.");
            }
        }

        /// <summary>Um payload enviado corre em memória. O ficheiro guardado na consola fica como estava, e a análise seguinte volta a encontrá-lo.</summary>
        static void ExplainOldCopy(ToolState t, Proof stored)
        {
            t.OldCopy = stored.Source;
            t.Note = stored.Source.IndexOf("/pldmgr/", StringComparison.OrdinalIgnoreCase) >= 0
                ? T("O Payload Manager tem guardada a versão {0}. Enviar a nova não muda essa cópia: atualiza-a também lá, ou volta a aparecer como desatualizada.", stored.Version)
                : T("A versão {0} está guardada na PS5, em {1}. Enviar a nova não muda esse ficheiro: troca-o em «Ficheiros», ou volta a aparecer como desatualizada.", stored.Version, stored.Source);
        }

        /// <summary>Compara o tamanho do ficheiro na consola com o da release; null se não houver com que comparar.</summary>
        static bool? IsLatestFile(ToolState t, Scan scan)
        {
            if (t.Asset == null) return null;
            var expected = t.Latest.AssetSizes.TryGetValue(t.Asset.Name, out var size) ? size : t.Asset.Size ?? 0;
            var extension = t.Asset.Name.Substring(t.Asset.Name.LastIndexOf('.') + 1);
            var file = HomebrewFiles(t.Tool, scan).Where(f => HasExtension(f.Name, extension))
                .OrderByDescending(f => f.Name.Equals(t.Asset.Name, StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
            return file == null || file.Size == 0 || expected == 0 ? (bool?)null : file.Size == expected;
        }

        // ---- provas -------------------------------------------------------------

        class Proof
        {
            public int Rank { get; }
            public string Version { get; }
            public string Source { get; }
            public Proof(int rank, string version, string source) { Rank = rank; Version = version; Source = source; }
        }

        /// <summary>A de maior prioridade; em caso de empate, a versão mais recente.</summary>
        static Proof Best(IEnumerable<Proof> proofs) => proofs.Aggregate((Proof)null, (best, p) =>
            best == null || p.Rank > best.Rank || p.Rank == best.Rank && IsNewer(p.Version, best.Version) ? p : best);

        static bool IsNewer(string version, string than) => version != null && (than == null || Versions.Compare(than, version) < 0);

        static IEnumerable<Proof> PcProofs(Tool tool, State state)
        {
            if (state.PcMatches.TryGetValue(tool.Id, out var program)) yield return new Proof(100, program.Version, program.Name);
        }

        static IEnumerable<Proof> Ps5Proofs(Tool tool, Scan scan)
        {
            if (scan.VersionHints.TryGetValue(tool.Id, out var hint))
                yield return new Proof(VersionMarker, hint, MarkerSource(scan.VersionHintPaths.TryGetValue(tool.Id, out var path) ? path : null));

            foreach (var folder in scan.Homebrew.Where(f => !Backup.IsMatch(f.Name) && Matches(tool, f.Name, f.Tid, f.AppName)))
            {
                var inName = FolderVersion.Match(folder.Name);
                yield return folder.Version != null ? new Proof(80, folder.Version, folder.Path)
                    : inName.Success ? new Proof(68, inName.Groups[1].Value, folder.Path)
                    : new Proof(50, null, folder.Path);
            }
            foreach (var file in HomebrewFiles(tool, scan).Where(f => !HasExtension(f.Name, "pkg") && !HasExtension(f.Name, "zip")))
                yield return new Proof(75, VersionInName(tool, file.Name), file.Path);

            foreach (var app in scan.Apps.Where(a => IsApp(tool, a)))
            {
                var version = app.Version ?? VersionInName(tool, app.PkgName);
                yield return new Proof(version != null ? 70 : 40, version, T("Aplicação {0}", app.Tid));
            }

            if (tool.Id == AutoloaderId && scan.Autoloader.Present) yield return new Proof(60, null, "/data/ps5_autoloader");
            if (tool.Id == NexhenId && scan.Nexhen.Present) yield return new Proof(55, scan.Nexhen.VersionHint, "/data/nexHEN");
            if (tool.Id == EtahenId && scan.Etahen.Present) yield return new Proof(55, scan.Etahen.VersionHint, "/data/etaHEN");

            foreach (var file in scan.Data.PayloadFiles.Where(f => tool.ZipTitleId == null && IsPayload(tool, f)))
            {
                var version = VersionInName(tool, file.Name);
                yield return new Proof(version != null ? StoredPayload : 20, version, file.Path);
            }
            if (ServiceActive(tool, scan)) yield return new Proof(30, null, T("Serviço na porta {0}", tool.ServicePort));
            if (Covers(tool.IncludedIn, scan)) yield return new Proof(10, null, "/data/nexHEN");
        }

        /// <summary>Um serviço que diz a sua versão fica indicado pela porta, não pelo endereço completo.</summary>
        static string MarkerSource(string path) =>
            Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttp ? T("Serviço na porta {0}", uri.Port) : path;

        static bool ServiceActive(Tool tool, Scan scan) =>
            tool.ServicePort is int port && scan.ServicesOpen.Contains(port)
            // O nexHEN e o ftpsrv usam a mesma porta: com o nexHEN na consola, é dele.
            && (port != Ports.NexhenFtp || scan.Nexhen.Present == (tool.Id == NexhenId));

        static bool Covers(string includedIn, Scan scan) => includedIn == NexhenId && scan.Nexhen.Present;

        static string PendingPackage(Tool tool, Scan scan) => tool.Pkgzone == null ? null :
            Best(HomebrewFiles(tool, scan).Where(f => HasExtension(f.Name, "pkg")).Select(f => new Proof(0, VersionInName(tool, f.Name), f.Path)))?.Source;

        // ---- correspondência de nomes -------------------------------------------

        internal static bool IsApp(Tool tool, InstalledApp app) => Matches(tool, app.Name, app.Tid);

        static IEnumerable<RemoteFile> HomebrewFiles(Tool tool, Scan scan) => scan.HomebrewFiles.Where(f => !Backup.IsMatch(f.Name) && Matches(tool, f.Name));

        static bool IsPayload(Tool tool, PayloadFile file) =>
            Matches(tool, file.Name) || Names(tool).Contains(PayloadFolder.Match(file.Path).Groups[1].Value, StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Os programas de PC só têm nome na PS5 quando o catálogo o indica: um RetroArch instalado
        /// na consola não prova que o do PC existe.
        /// </summary>
        static IEnumerable<string> Names(Tool tool)
        {
            foreach (var alias in tool.Aliases) yield return alias;
            if (!tool.IsPc) yield return tool.Id;
            if (tool.Pkgzone != null) yield return tool.Pkgzone.TitleId;
            if (tool.ZipTitleId != null) yield return tool.ZipTitleId;
        }

        static bool Matches(Tool tool, params string[] texts) =>
            Names(tool).Any(name => texts.Any(text => text != null && ContainsName(text, name)));

        /// <summary>O nome não pode começar a meio de uma palavra: «Heroes-Deluxe» não é o ES-DE.</summary>
        static bool ContainsName(string text, string name)
        {
            for (var i = text.IndexOf(name, StringComparison.OrdinalIgnoreCase); i >= 0; i = text.IndexOf(name, i + 1, StringComparison.OrdinalIgnoreCase))
                if (i == 0 || !char.IsLetter(text[i - 1])) return true;
            return false;
        }

        static bool HasExtension(string name, string extension) => name.EndsWith("." + extension, StringComparison.OrdinalIgnoreCase);

        static string VersionInName(Tool tool, string name)
        {
            if (tool.FileVersion == null || name == null) return null;
            var match = Regex.Match(name, tool.FileVersion, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return match.Success ? match.Groups[1].Value : null;
        }
    }
}

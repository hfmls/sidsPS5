using System;
using System.Collections.Generic;

namespace SidsPS5.Core
{
    /// <summary>Erro com mensagem pronta a mostrar ao utilizador.</summary>
    class Ps5Exception : Exception
    {
        public Ps5Exception(string message, Exception inner = null) : base(message, inner) { }
    }

    /// <summary>A consola recebe payloads, mas ainda não tem FTP: só lhe falta o nexHEN.</summary>
    class NoFtpException : Ps5Exception
    {
        public NoFtpException(string message) : base(message) { }
    }

    /// <summary>Progresso de um trabalho: percentagem (0–100) e mensagem.</summary>
    delegate void Report(int percent, string message);

    // ---- Catálogo (Assets/catalog.json) -----------------------------------

    class Catalog
    {
        public string Updated { get; set; }
        public List<Category> Categories { get; set; } = new List<Category>();
        public List<Tool> Tools { get; set; } = new List<Tool>();
    }

    class Category
    {
        public string Id { get; set; }
        public string Name { get; set; }
    }

    class Tool
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Platform { get; set; }
        public string Category { get; set; }
        public string Repo { get; set; }
        public string Home { get; set; }
        public bool Official { get; set; }
        public string Tier { get; set; }
        public string Desc { get; set; }
        public string Install { get; set; }
        public string Notes { get; set; }

        public string Fw { get; set; }
        public double? FwMin { get; set; }
        public double? FwMax { get; set; }

        /// <summary>Função do ficheiro (payload, pkg, win) → expressão regular do nome.</summary>
        public Dictionary<string, string> Asset { get; set; } = new Dictionary<string, string>();
        public List<string> Aliases { get; set; } = new List<string>();
        public List<string> PcMatch { get; set; } = new List<string>();
        public SendRule Send { get; set; }
        public PkgZoneRef Pkgzone { get; set; }
        /// <summary>"homebrew" quando o pacote é copiado para /data/homebrew.</summary>
        public string Ps5Install { get; set; }
        /// <summary>Para apps em ZIP, o ID esperado no param.json e o nome da pasta a instalar.</summary>
        public string ZipTitleId { get; set; }

        /// <summary>Porta que prova que o payload está ativo na consola.</summary>
        public int? ServicePort { get; set; }
        /// <summary>Ferramenta que já inclui esta (ex.: o nexHEN inclui FTP).</summary>
        public string IncludedIn { get; set; }
        /// <summary>Expressão que extrai a versão do nome de um ficheiro deste projeto.</summary>
        public string FileVersion { get; set; }
        public List<VersionProbe> VersionProbes { get; set; } = new List<VersionProbe>();
        /// <summary>Só os marcadores de versão contam: o param.json não é comparável com a release.</summary>
        public bool VersionIgnore { get; set; }
        /// <summary>A versão só se confirma pelo tamanho do ficheiro.</summary>
        public bool VerifySize { get; set; }
        public string VersionNote { get; set; }

        public bool IsPc => Platform == "PC";
        public bool IsCore => !IsPc && Tier == "core";

        public InstallKind InstallKind =>
            Send != null ? InstallKind.Payload :
            Pkgzone != null ? InstallKind.Pkg :
            ZipTitleId != null ? InstallKind.HomebrewZip :
            Ps5Install == "homebrew" ? InstallKind.Homebrew : InstallKind.None;

        /// <summary>Função do ficheiro principal da ferramenta.</summary>
        public string MainRole => IsPc ? "win" : Pkgzone != null ? "pkg" : Send?.Role ?? "payload";

        public string ReleaseKey => Pkgzone != null ? $"pkgzone:{Pkgzone.Console}:{Pkgzone.TitleId}" : Repo;
    }

    enum InstallKind { None, Payload, Pkg, Homebrew, HomebrewZip }

    class SendRule
    {
        public string Role { get; set; }
    }

    class PkgZoneRef
    {
        public string Console { get; set; } = "ps5";
        public string TitleId { get; set; }
    }

    class VersionProbe
    {
        public string Path { get; set; }
        public string Regex { get; set; }
    }

    // ---- Dados guardados em userdata --------------------------------------

    class ConsoleProfile
    {
        public string Name { get; set; }
        public string Ps5Ip { get; set; } = "";
        public int Ps5FtpPort { get; set; } = 2121;
        public string Ps5User { get; set; } = "anonymous";
        public string Ps5Pass { get; set; } = "";
        public string Ps5Firmware { get; set; } = "";

        public void CopyTo(ConsoleProfile target)
        {
            target.Ps5Ip = Ps5Ip;
            target.Ps5FtpPort = Ps5FtpPort;
            target.Ps5User = Ps5User;
            target.Ps5Pass = Ps5Pass;
            target.Ps5Firmware = Ps5Firmware;
        }
    }

    class Config : ConsoleProfile
    {
        public bool OfflineMode { get; set; }
        public bool NotifyTransfers { get; set; } = true;
        public bool AnonymousReport { get; set; } = true;
        public Dictionary<string, string> IgnoredVersions { get; set; } = new Dictionary<string, string>();
        public void RequireOnline()
        {
            if (OfflineMode) throw new Ps5Exception(Lang.T("Desliga o modo offline nas Definições para usar a rede."));
        }
        public List<string> FavoriteTools { get; set; } = new List<string>();
        public Dictionary<string, List<string>> FavoriteFolders { get; set; } = new Dictionary<string, List<string>>();
        public List<ConsoleProfile> Profiles { get; set; } = new List<ConsoleProfile>();
        public string GithubToken { get; set; } = "";
        public int CheckHours { get; set; } = 6;
        public bool AutoUpdateApp { get; set; } = true;
        /// <summary>Código do idioma (Lang.All); vazio segue o Windows.</summary>
        public string Language { get; set; } = "";
    }

    class State
    {
        public string AppVersion { get; set; }
        public Dictionary<string, List<string>> RecentFolders { get; set; } = new Dictionary<string, List<string>>();
        public Dictionary<string, string> SeenVersions { get; set; } = new Dictionary<string, string>();
        public Dictionary<string, PcProgram> PcMatches { get; set; } = new Dictionary<string, PcProgram>();
        public List<HistoryEntry> SendHistory { get; set; } = new List<HistoryEntry>();
        public string PcScanAt { get; set; }
    }

    class HistoryEntry
    {
        public string At { get; set; }
        public string Label { get; set; }
        public string Target { get; set; }
        public bool Ok { get; set; }
        /// <summary>Enviado, mas a instalação ficou por confirmar na consola.</summary>
        public bool Pending { get; set; }
        public string Detail { get; set; }
    }

    class PcProgram
    {
        public string Name { get; set; }
        public string Version { get; set; }
    }

    class ReleaseCache
    {
        public Dictionary<string, Release> Repos { get; set; } = new Dictionary<string, Release>();
        public string CheckedAt { get; set; }
        public string AppCheckedAt { get; set; }
    }

    class Release
    {
        public string Kind { get; set; }
        public string Tag { get; set; }
        public string Version { get; set; }
        public string Title { get; set; }
        public string Date { get; set; }
        public string Url { get; set; }
        public string Notes { get; set; }
        public List<Asset> Assets { get; set; } = new List<Asset>();
        public Dictionary<string, long> AssetSizes { get; set; } = new Dictionary<string, long>();
        public string FetchedAt { get; set; }
        /// <summary>Último erro ao verificar; a versão anterior conhecida mantém-se.</summary>
        public string Error { get; set; }

        public bool Available => !string.IsNullOrEmpty(Tag);
        public bool IsCommit => Kind == "commit";
    }

    class Asset
    {
        public string Name { get; set; } = "";
        public string Url { get; set; }
        public long? Size { get; set; }
    }

    // ---- Análise da PS5 ----------------------------------------------------

    class Scan
    {
        public ScanChanges Changes { get; set; }
        public bool Demo { get; set; }
        public string Host { get; set; }
        public int Port { get; set; }
        public string ScannedAt { get; set; }
        public string FirmwareAuto { get; set; }
        public List<int> ServicesOpen { get; set; } = new List<int>();
        public List<InstalledApp> Apps { get; set; } = new List<InstalledApp>();
        public List<HomebrewFolder> Homebrew { get; set; } = new List<HomebrewFolder>();
        public List<RemoteFile> HomebrewFiles { get; set; } = new List<RemoteFile>();
        public Dictionary<string, string> VersionHints { get; set; } = new Dictionary<string, string>();
        public Dictionary<string, string> VersionHintPaths { get; set; } = new Dictionary<string, string>();
        public Enabler Etahen { get; set; } = new Enabler();
        public Enabler Nexhen { get; set; } = new Enabler();
        public Autoloader Autoloader { get; set; } = new Autoloader();
        public ScanData Data { get; set; } = new ScanData();
        public List<string> Warnings { get; set; } = new List<string>();
    }

    class InstalledApp
    {
        public string Tid { get; set; }
        public string Name { get; set; }
        public string Version { get; set; }
        /// <summary>Pacote de origem indicado no app.json (ex.: PS5_ITEM00001_v1.14.pkg).</summary>
        public string PkgName { get; set; }
    }

    class HomebrewFolder
    {
        public string Name { get; set; } = "";
        public string Location { get; set; }
        public string Tid { get; set; }
        public string AppName { get; set; }
        public string Version { get; set; }
        public string Path => $"{Location}/{Name}";
    }

    class RemoteFile
    {
        public string Name { get; set; } = "";
        public string Location { get; set; }
        public long Size { get; set; }
        public string Path => $"{Location}/{Name}";
    }

    class PayloadFile
    {
        public string Name { get; set; } = "";
        public string Path { get; set; } = "";
        public long Size { get; set; }
    }

    /// <summary>nexHEN ou etaHEN encontrado em /data.</summary>
    class Enabler
    {
        public bool Present { get; set; }
        public string VersionHint { get; set; }
        public string ConfigFile { get; set; }
        public Dictionary<string, string> Config { get; set; } = new Dictionary<string, string>();
        public List<string> Plugins { get; set; } = new List<string>();
        public List<string> Payloads { get; set; } = new List<string>();
        public List<string> Files { get; set; } = new List<string>();
        public bool CrashLog { get; set; }
    }

    class Autoloader
    {
        public bool Present { get; set; }
        public List<string> Files { get; set; } = new List<string>();
    }

    class ScanData
    {
        public List<PayloadFile> PayloadFiles { get; set; } = new List<PayloadFile>();
    }
}

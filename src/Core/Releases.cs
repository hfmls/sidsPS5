using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Core
{
    /// <summary>Versões mais recentes: GitHub (feeds públicos) e PKG-Zone.</summary>
    static class Releases
    {
        const int MaxParallel = 6;
        const int MaxNotes = 4000;
        const string GitHub = "https://github.com/";
        const string PkgZone = "https://pkg-zone.com/";

        /// <summary>Por omissão o .NET só abre 2 ligações por servidor, e quase tudo vem do github.com.</summary>
        static Releases() { ServicePointManager.DefaultConnectionLimit = MaxParallel; }

        /// <summary>Verifica todas as fontes do catálogo e guarda o resultado na cache. Devolve quantas falharam.</summary>
        public static int CheckAll(Catalog catalog, Store store, bool force, Report report) =>
            CheckAll(catalog, store, force, report, Online(store.Config.GithubToken));

        internal static int CheckAll(Catalog catalog, Store store, bool force, Report report, Func<Tool, Release> fetch)
        {
            store.Config.RequireOnline();
            var due = catalog.Tools.GroupBy(t => t.ReleaseKey).Select(g => g.First())
                .Where(t => force || !IsFresh(t, store.Release(t), store.Config.CheckHours)).ToList();
            if (due.Count == 0) return 0;

            var results = new Dictionary<string, Release>();
            string givingUp = null;
            Parallel.ForEach(due, new ParallelOptions { MaxDegreeOfParallelism = MaxParallel }, tool =>
            {
                if (store.Config.OfflineMode) return;
                string reason;
                lock (results) reason = givingUp;
                var result = reason == null ? TryFetch(fetch, tool) : new Release { Error = reason };
                lock (results)
                {
                    results[tool.ReleaseKey] = result;
                    // Sem rede cada pedido pode demorar 20 s a falhar: se os primeiros falharem todos, não insiste.
                    if (results.Count == MaxParallel && results.Values.All(r => r.Error != null)) givingUp = result.Error;
                    report(100 * results.Count / due.Count, T("A verificar versões… {0} de {1}", results.Count, due.Count));
                }
            });

            if (store.Config.OfflineMode) return 0;
            var errors = results.Values.Where(r => r.Error != null).Select(r => r.Error).ToList();
            // Se mais de metade falhou, volta a tentar em breve em vez de esperar pela próxima verificação.
            var answered = errors.Count * 2 <= results.Count;
            store.UpdateReleases(cache =>
            {
                foreach (var pair in results) Merge(cache, pair.Key, pair.Value);
                if (answered) cache.CheckedAt = Store.Now();
            });
            if (!answered) throw new Ps5Exception(T("Não consegui verificar as versões: {0}. Tenta de novo daqui a pouco; se continuar, confirma a ligação à Internet.", errors[0]));
            return errors.Count;
        }

        /// <summary>Release conhecida da ferramenta, com ficheiros; consulta a fonte se faltar. Lança Ps5Exception se não conseguir.</summary>
        public static Release Ensure(Tool tool, Store store) => Ensure(tool, store, Online(store.Config.GithubToken));

        internal static Release Ensure(Tool tool, Store store, Func<Tool, Release> fetch)
        {
            var known = store.Release(tool);
            if (known?.Assets.Count > 0) return known;
            var result = TryFetch(fetch, tool);
            store.UpdateReleases(cache => Merge(cache, tool.ReleaseKey, result));
            if (result.Error != null)
                throw new Ps5Exception(T("Não consegui ver a última versão de {0}: {1}. Tenta de novo daqui a pouco; se continuar, confirma a ligação à Internet.", tool.Name, result.Error));
            if (result.Assets.Count == 0)
                throw new Ps5Exception(T("{0} não tem ficheiros para descarregar. Abre a página do projeto para ver como se instala.", tool.Name));
            return result;
        }

        /// <summary>Ficheiro principal da release; null se não houver.</summary>
        public static Asset PickAsset(Tool tool, Release release) =>
            release != null && tool.Asset.TryGetValue(tool.MainRole, out var pattern)
                ? release.Assets.FirstOrDefault(a => Regex.IsMatch(a.Name, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                : null;

        /// <summary>Texto de versão a comparar com o que está instalado; null se a release não tiver versão.</summary>
        public static string ComparableVersion(Release release)
        {
            if (release == null || release.IsCommit) return null;
            if (!string.IsNullOrEmpty(release.Version)) return release.Version;
            // A tag vem antes do título, que pode ter outros números («PS5X360 v1.2»); uma tag com a data não é uma versão.
            var tag = release.Tag ?? "";
            if (Regex.IsMatch(tag, @"\d") && !Regex.IsMatch(tag, @"20\d\d-?[01]\d-?[0-3]\d")) return tag;
            return Versions.HasVersion(release.Title) ? release.Title : null;
        }

        // ---- cache --------------------------------------------------------------

        static bool IsFresh(Tool tool, Release release, int hours)
        {
            if (release?.Available != true || release.Error != null) return false;
            if (tool.VerifySize && PickAsset(tool, release) is Asset asset && !release.AssetSizes.ContainsKey(asset.Name)) return false;
            if (!DateTimeOffset.TryParse(release.FetchedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)) return false;
            var age = (DateTimeOffset.UtcNow - at).TotalHours;
            return age >= 0 && age < Math.Max(1, hours);
        }

        /// <summary>Uma falha nunca apaga o que já se sabia: só deixa o motivo em Error.</summary>
        static void Merge(ReleaseCache cache, string key, Release result)
        {
            if (cache.Repos.TryGetValue(key, out var previous) && previous != null)
            {
                if (result.Error != null) { previous.Error = result.Error; return; }
                if (previous.Tag == result.Tag && result.AssetSizes.Count == 0) result.AssetSizes = previous.AssetSizes;
            }
            cache.Repos[key] = result;
        }

        static Release TryFetch(Func<Tool, Release> fetch, Tool tool)
        {
            try
            {
                var release = fetch(tool);
                release.FetchedAt = Store.Now();
                return release;
            }
            catch (Ps5Exception e) { return new Release { Error = e.Message }; }
        }

        // ---- pedidos --------------------------------------------------------------

        /// <summary>Consulta a fonte de cada ferramenta; o catálogo do PKG-Zone só é pedido uma vez.</summary>
        static Func<Tool, Release> Online(string token)
        {
            var pkgZone = new Lazy<object>(() => Guard(() => Json.Parse(Http.GetText(PkgZone + "api/v1/catalog", "application/json"))));
            return tool => Guard(() => tool.Pkgzone != null ? FromPkgZone(pkgZone.Value, tool.Pkgzone) : FromGitHub(tool, token));
        }

        static T Guard<T>(Func<T> request)
        {
            try { return request(); }
            catch (Exception e) when (IsBadAnswer(e))
            {
                throw new Ps5Exception(Http.IsNetworkError(e) ? Http.Explain(e) : Lang.T("o servidor deu uma resposta inesperada"), e);
            }
        }

        static bool IsBadAnswer(Exception e) => Http.IsNetworkError(e) || e is XmlException || e is FormatException;

        static Release FromGitHub(Tool tool, string token)
        {
            Release release;
            try { release = FromFeed(tool.Repo); }
            catch (Exception e) when (IsBadAnswer(e) && !string.IsNullOrEmpty(token))
            {
                release = ParseApi(Http.GetText($"https://api.github.com/repos/{tool.Repo}/releases?per_page=1", "application/vnd.github.html+json", token));
            }
            if (tool.VerifySize && PickAsset(tool, release) is Asset asset)
            {
                Http.Head(asset.Url, out _, out var size);
                if (size != null) release.AssetSizes[asset.Name] = size.Value;
            }
            return release;
        }

        static Release FromFeed(string repo)
        {
            var release = ParseFeed(Http.GetText($"{GitHub}{repo}/releases.atom"));
            if (release == null)
                return ParseFeed(Http.GetText($"{GitHub}{repo}/commits.atom")) ?? throw new Ps5Exception(T("o projeto ainda não publicou nada"));
            release.Assets = ParseAssets(Http.GetText($"{GitHub}{repo}/releases/expanded_assets/{Uri.EscapeDataString(release.Tag)}", "text/html"));
            return release;
        }

        static Release FromPkgZone(object catalog, PkgZoneRef item)
        {
            var release = ParsePkgZone(catalog, item);
            var asset = release.Assets[0];
            Http.Head(asset.Url, out var name, out var size);
            if (name != null) asset.Name = Downloads.SafeName(name);
            asset.Size = size ?? asset.Size;
            return release;
        }

        // ---- leitura das respostas -------------------------------------------------

        // Uma resposta fora do esperado lança FormatException sem texto: o que o utilizador lê vem do Guard.

        /// <summary>Primeira entrada de um feed de releases ou de commits, sem os ficheiros; null se estiver vazio.</summary>
        internal static Release ParseFeed(string xml)
        {
            XNamespace atom = "http://www.w3.org/2005/Atom";
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            XElement feed;
            using (var reader = XmlReader.Create(new StringReader(xml), settings)) feed = XDocument.Load(reader).Root;
            if (feed.Name != atom + "feed") throw new FormatException();
            var entry = feed.Element(atom + "entry");
            if (entry == null) return null;

            var url = (string)entry.Elements(atom + "link").FirstOrDefault(l => (string)l.Attribute("rel") == "alternate")?.Attribute("href") ?? "";
            var match = Regex.Match(url, @"/releases/tag/(?<tag>.+)$|/commit/(?<sha>[0-9a-f]{7})");
            if (!match.Success) throw new FormatException();
            var isCommit = match.Groups["sha"].Success;
            var tag = isCommit ? match.Groups["sha"].Value : Uri.UnescapeDataString(match.Groups["tag"].Value);
            return new Release
            {
                Kind = isCommit ? "commit" : "release",
                Tag = tag,
                Title = Title((string)entry.Element(atom + "title"), tag),
                Date = Day((string)entry.Element(atom + "updated")),
                Url = url,
                Notes = isCommit ? T("Este projeto não publica releases: a versão mostrada é a última alteração do código.") : ToText((string)entry.Element(atom + "content")),
            };
        }

        /// <summary>Ficheiros anexados a uma release, a partir do HTML público do GitHub.</summary>
        internal static List<Asset> ParseAssets(string html)
        {
            var assets = Regex.Matches(html, "href=\"(/[^\"\\s]+)\"").Cast<Match>().Select(m => m.Groups[1].Value)
                .Where(path => path.Contains("/releases/download/")).Select(WebUtility.HtmlDecode).Distinct()
                .Select(path => new Asset
                {
                    Name = Downloads.SafeName(Uri.UnescapeDataString(path.Split('/').Last())),
                    Url = "https://github.com" + path,
                }).ToList();
            // O código-fonte está sempre na lista; sem ele, a página não é a que se esperava.
            if (assets.Count == 0 && !html.Contains("/archive/refs/tags/")) throw new FormatException();
            return assets;
        }

        internal static Release ParseApi(string json)
        {
            var item = (Json.Parse(json) as List<object>)?.FirstOrDefault() ?? throw new FormatException();
            var tag = Json.Text(item, "tag_name") ?? throw new FormatException();
            return new Release
            {
                Kind = "release",
                Tag = tag,
                Title = Title(Json.Text(item, "name"), tag),
                Date = Day(Json.Text(item, "published_at", "created_at")),
                Url = Json.Text(item, "html_url"),
                Notes = ToText(Json.Text(item, "body_html")),
                Assets = Items(item, "assets").Select(a => new Asset
                {
                    Name = Downloads.SafeName(Json.Text(a, "name")),
                    Url = Json.Text(a, "browser_download_url"),
                    Size = Number(a, "size"),
                }).ToList(),
            };
        }

        /// <summary>Versão mais recente de um pacote no catálogo do PKG-Zone.</summary>
        internal static Release ParsePkgZone(object catalog, PkgZoneRef wanted)
        {
            var item = Items(catalog, "items").FirstOrDefault(i => Json.Text(i, "titleId") == wanted.TitleId)
                ?? throw new Ps5Exception(T("o PKG-Zone já não tem {0}", wanted.TitleId));
            var releases = Items(item, "releases").Where(r => Json.Text(r, "console") == wanted.Console).ToList();
            var version = Json.Text(Value(Value(item, "latest"), wanted.Console), "version") ?? Json.Text(releases.FirstOrDefault(), "version")
                ?? throw new Ps5Exception(T("o PKG-Zone não tem {0} para {1}", wanted.TitleId, wanted.Console.ToUpperInvariant()));
            var latest = releases.FirstOrDefault(r => Json.Text(r, "version") == version);
            return new Release
            {
                Kind = "release",
                Tag = "v" + version,
                Version = version,
                Title = $"{Json.Text(item, "name")} v{version}",
                Date = Day(Json.Text(latest, "date") ?? Json.Text(item, "updatedAt")),
                Url = $"{PkgZone}details/{wanted.TitleId}",
                Notes = ToText(Json.Text(item, "description")?.Replace("\n", "<br>")),
                Assets =
                {
                    new Asset
                    {
                        Name = $"{wanted.Console.ToUpperInvariant()}_{wanted.TitleId}_v{version}.pkg",
                        Url = $"{PkgZone}download/{wanted.Console}/{wanted.TitleId}/latest",
                        Size = Number(latest, "size"),
                    },
                },
            };
        }

        static object Value(object obj, string key) => Json.AsObject(obj) is Dictionary<string, object> map && map.TryGetValue(key, out var value) ? value : null;

        static List<object> Items(object obj, string key) => Value(obj, key) as List<object> ?? new List<object>();

        static long? Number(object obj, string key) => long.TryParse(Json.Text(obj, key), out var number) ? number : (long?)null;

        static string Day(string date) =>
            DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
                ? parsed.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;

        static string Title(string html, string fallback)
        {
            var title = Regex.Replace(WebUtility.HtmlDecode(html ?? ""), @"\s+", " ").Trim();
            return title == "" ? fallback : Shorten(title, 140);
        }

        /// <summary>HTML das notas → texto simples com parágrafos e listas.</summary>
        internal static string ToText(string html)
        {
            if (html == "No content.") return ""; // Texto do GitHub para uma release sem notas.
            // Cada expressão avança sempre: uma marca por fechar vai até ao fim (\z) e (?<!…) não relê a mesma sequência.
            // Sem isso, umas notas com milhares de <br> ou &nbsp; prendiam a verificação durante minutos.
            var text = Regex.Replace(html ?? "", @"<!--.*?(?:-->|\z)|<(script|style)\b.*?(?:</\1>|\z)", "", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            // Fora dos blocos de código, as quebras de linha do HTML não têm significado.
            text = Regex.Replace(text, @"<pre\b.*?(?:</pre>|\z)", m => m.Value.Replace("\n", "<br>"), RegexOptions.Singleline | RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"\s+", " ");
            text = Regex.Replace(text, @"<(/?\w+)[^<>]*>", m => Break(m.Groups[1].Value.ToLowerInvariant()));
            text = WebUtility.HtmlDecode(text).Replace('\u00A0', ' ');
            text = Regex.Replace(text, @"(?<! ) *\n *", "\n");
            text = Regex.Replace(text, @"(?<!\n)\n+•\s*", "\n• ");
            text = Regex.Replace(text, @"\n{3,}", "\n\n");
            return Shorten(text.Trim(), MaxNotes);
        }

        static string Break(string tag)
        {
            switch (tag)
            {
                case "br": case "/tr": return "\n";
                case "li": return "\n• ";
                case "/td": case "/th": return "   ";
                case "/p": case "/div": case "/ul": case "/ol": case "/pre": case "/table": case "/blockquote": case "hr":
                case "/h1": case "/h2": case "/h3": case "/h4": case "/h5": case "/h6": return "\n\n";
                default: return "";
            }
        }

        static string Shorten(string text, int limit)
        {
            if (text.Length <= limit) return text;
            var cut = text.LastIndexOfAny(new[] { ' ', '\n' }, limit - 2);
            return text.Substring(0, cut > 0 ? cut : limit - 2).TrimEnd() + '…';
        }
    }
}

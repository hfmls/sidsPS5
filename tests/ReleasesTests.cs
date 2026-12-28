using System;
using System.Linq;
using SidsPS5.Core;

namespace SidsPS5.Tests
{
    class ReleasesTests
    {
        const string Feed = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<feed xmlns=""http://www.w3.org/2005/Atom""><title>Release notes</title>{0}</feed>";

        const string ReleaseEntry = @"<entry><id>x</id><updated>2026-12-26T23:30:00-03:00</updated>
<link rel=""alternate"" type=""text/html"" href=""https://github.com/dono/projeto/releases/tag/rel%2Fv1.2""/>
<title>Projeto &amp;amp; amigos v1.2</title>
<content type=""html"">&lt;h2&gt;Novidades&lt;/h2&gt;
&lt;p&gt;Primeira linha
do par&#225;grafo.&lt;/p&gt;&lt;ul&gt;&lt;li&gt;Um&lt;/li&gt;&lt;li&gt;&lt;p&gt;Dois &amp;lt;x&amp;gt;&lt;/p&gt;&lt;/li&gt;&lt;/ul&gt;&lt;p&gt;Fim.&lt;/p&gt;</content></entry>
<entry><id>y</id><link rel=""alternate"" href=""https://github.com/dono/projeto/releases/tag/v1.1""/><title>v1.1</title></entry>";

        public void ReadsTheFirstReleaseOfAFeed()
        {
            var release = Releases.ParseFeed(Feed.Replace("{0}", ReleaseEntry));
            Check.Equal("release", release.Kind);
            Check.Equal("rel/v1.2", release.Tag);
            Check.Equal("Projeto & amigos v1.2", release.Title);
            Check.Equal("2026-12-27", release.Date);
            Check.Equal("Novidades\n\nPrimeira linha do parágrafo.\n• Um\n• Dois <x>\n\nFim.", release.Notes);
        }

        public void ReadsTheLastCommit()
        {
            var release = Releases.ParseFeed(Feed.Replace("{0}", @"<entry><updated>2026-11-15T20:27:17Z</updated>
<link type=""text/html"" rel=""alternate"" href=""https://github.com/a/b/commit/740b692bab91f4453f15ca35851da92b2e0f7171""/><title>
        Corrige   o loader v0.27
    </title></entry>"));
            Check.True(release.IsCommit, "é um commit");
            Check.Equal("740b692", release.Tag);
            Check.Equal("Corrige o loader v0.27", release.Title);
            Check.Equal(null, Releases.ComparableVersion(release));
        }

        public void EmptyFeedIsNotAnError()
        {
            Check.Equal(null, Releases.ParseFeed(Feed.Replace("{0}", "")));
        }

        public void RejectsPagesThatAreNotWhatWasAsked()
        {
            Throws<FormatException>(() => Releases.ParseFeed("<html><body>Inicia sessão no Wi-Fi</body></html>"));
            Throws<System.Xml.XmlException>(() => Releases.ParseFeed("<!DOCTYPE feed [<!ENTITY a \"b\">]><feed>&a;</feed>"));
            Throws<FormatException>(() => Releases.ParseAssets("<html>página nova</html>"));
        }

        public void ReadsTheAttachedFiles()
        {
            var assets = Releases.ParseAssets(@"<a href=""/a/b/releases/download/v1%2B2/app%2Bdados.zip"">x</a>
<a href=""/a/b/releases/download/v1%2B2/app%2Bdados.zip"">repetido</a><a href=""/a/b/releases/download/v1%2B2/kstuff.elf"">x</a>
<a href=""/a/b/archive/refs/tags/v1.zip"">Source code</a>");
            Check.Equal("app+dados.zip, kstuff.elf", string.Join(", ", assets.Select(a => a.Name)));
            Check.Equal("https://github.com/a/b/releases/download/v1%2B2/kstuff.elf", assets[1].Url);
            Check.Equal(0, Releases.ParseAssets(@"<a href=""/a/b/archive/refs/tags/v1.zip"">Source code</a>").Count);
        }

        public void ReadsTheApi()
        {
            var release = Releases.ParseApi(@"[{""tag_name"":""v2.0"",""name"":null,""published_at"":""2026-12-01T10:00:00Z"",""html_url"":""https://github.com/a/b/releases/tag/v2.0"",
""body_html"":""<p>Olá</p>"",""assets"":[{""name"":""a.elf"",""browser_download_url"":""https://github.com/a/b/releases/download/v2.0/a.elf"",""size"":123}]}]");
            Check.Equal("v2.0", release.Title);
            Check.Equal("Olá", release.Notes);
            Check.Equal(123L, release.Assets[0].Size);
        }

        public void ReadsPkgZone()
        {
            var catalog = Json.Parse(@"{""items"":[{""titleId"":""ITEM00001"",""name"":""Itemzflow"",""description"":""Uma\r\nDuas"",
""latest"":{""ps4"":{""version"":""1.20""},""ps5"":{""version"":""1.14""}},
""releases"":[{""console"":""ps4"",""version"":""1.14"",""size"":1},{""console"":""ps5"",""version"":""1.14"",""size"":62849024,""date"":""2025-12-22T07:41:54.000Z""}]}]}");
            var release = Releases.ParsePkgZone(catalog, new PkgZoneRef { TitleId = "ITEM00001" });
            Check.Equal("v1.14", release.Tag);
            Check.Equal("1.14", Releases.ComparableVersion(release));
            Check.Equal("2025-12-22", release.Date);
            Check.Equal("Uma\nDuas", release.Notes);
            Check.Equal("PS5_ITEM00001_v1.14.pkg", release.Assets[0].Name);
            Check.Equal("https://pkg-zone.com/download/ps5/ITEM00001/latest", release.Assets[0].Url);
            Check.Equal(62849024L, release.Assets[0].Size);
            Check.Fails("já não tem", () => Releases.ParsePkgZone(catalog, new PkgZoneRef { TitleId = "OUTRO0001" }));
        }

        public void LongNotesAreCutAtAWord()
        {
            var notes = Releases.ToText("<p>" + string.Join(" ", Enumerable.Repeat("palavra", 2000)) + "</p>");
            Check.True(notes.Length <= 4000 && notes.EndsWith("palavra…"), "cortadas numa palavra inteira");
        }

        public void CodeBlocksKeepTheirLines()
        {
            Check.Equal("Antes\n\num\ndois\n\nDepois", Releases.ToText("<p>Antes</p>\n<pre><code>um\ndois</code></pre>\n<p>Depois</p><script>alert(1)</script>"));
        }

        public void PicksOnlyTheMainFile()
        {
            var tool = new Tool { Id = "loja", Platform = "PS5", Asset = { ["payload"] = @"\.elf$", ["win"] = @"installer.*\.exe$" } };
            var release = Release("v1", "Loja-Installer.exe", "Loja.ELF");
            Check.Equal("Loja.ELF", Releases.PickAsset(tool, release).Name);
            Check.Equal(null, Releases.PickAsset(tool, Release("v1", "Loja-Installer.exe")));
            Check.Equal(null, Releases.PickAsset(tool, null));
            Check.Equal(null, Releases.PickAsset(new Tool(), release));

            var store = CatalogTool("recompstore");
            Check.Equal("RecompStore-Installer.elf", Releases.PickAsset(store, Release("v1", "PPSA92000.zip", "RecompStore-Installer.elf")).Name);
            Check.Equal(null, Releases.PickAsset(store, Release("v1", "PPSA92000.zip")));
        }

        public void ChoosesTheVersionToCompare()
        {
            Check.Equal("v1.000.004", Releases.ComparableVersion(new Release { Tag = "v1.000.004", Title = "EglantinePS5 v1.000.004" }));
            Check.Equal("PS5X360 v1.2", Releases.ComparableVersion(new Release { Tag = "latest", Title = "PS5X360 v1.2" }));
            Check.Equal(null, Releases.ComparableVersion(new Release { Tag = "preview", Title = "Preview PS5" }));
            Check.Equal(null, Releases.ComparableVersion(new Release { Tag = "shadPS4-2026-12-26-cc8e058", Title = "shadPS4-2026-12-26" }));
            Check.Equal(null, Releases.ComparableVersion(null));
        }

        public void AFailureKeepsTheKnownVersion()
        {
            var store = NewStore();
            var catalog = NewCatalog("a/um", "a/dois");
            Releases.CheckAll(catalog, store, true, NoReport, _ => Release("v1", "x.elf"));

            var result = Releases.CheckAll(catalog, store, true, NoReport, t => t.Repo == "a/um" ? throw new Ps5Exception("HTTP 500") : Release("v2", "x.elf"));
            Check.Equal(1, result, "fontes que falharam;");
            var failed = new Store(Program.TempFolder).Release(catalog.Tools[0]);
            Check.Equal("v1", failed.Tag);
            Check.Equal(1, failed.Assets.Count);
            Check.Equal("HTTP 500", failed.Error);
            Check.Equal("v2", store.Release(catalog.Tools[1]).Tag);

            Releases.CheckAll(catalog, store, false, NoReport, t => t.Repo == "a/um" ? Release("v2", "x.elf") : throw new Exception("esta ainda estava válida"));
            Check.Equal(null, store.Release(catalog.Tools[0]).Error);
        }

        public void WithoutInternetNothingIsLostAndTheCheckDoesNotCount()
        {
            var store = NewStore();
            var catalog = NewCatalog(Enumerable.Range(1, 40).Select(n => "a/" + n).ToArray());
            store.UpdateReleases(c => { c.Repos["a/1"] = Release("v1", "x.elf"); c.CheckedAt = "2026-01-01T00:00:00Z"; });
            var requests = 0;
            Check.Fails("sem ligação à Internet", () => Releases.CheckAll(catalog, store, true, NoReport, _ =>
            {
                System.Threading.Interlocked.Increment(ref requests);
                throw new Ps5Exception("sem ligação à Internet");
            }));
            Check.Equal("2026-01-01T00:00:00Z", store.Releases.CheckedAt);
            Check.Equal("v1", store.Release(catalog.Tools[0]).Tag);
            Check.True(!store.Release(catalog.Tools[39]).Available, "sem versão inventada");
            Check.True(requests < 20, $"desiste depressa ({requests} pedidos)");
        }

        public void RespectsTheCheckInterval()
        {
            var store = NewStore();
            var catalog = NewCatalog("a/um");
            var requests = 0;
            Release Fetch(Tool _) { requests++; return Release("v1", "x.elf"); }
            void Run(bool force) => Releases.CheckAll(catalog, store, force, NoReport, Fetch);
            Run(false);
            Run(false);
            Check.Equal(1, requests);
            Run(true);
            Check.Equal(2, requests);
            store.UpdateReleases(c => c.Repos["a/um"].FetchedAt = DateTime.UtcNow.AddHours(-7).ToString("yyyy-MM-ddTHH:mm:ssZ"));
            Run(false);
            Check.Equal(3, requests);
        }

        public void AsksAgainWhileTheFileSizeIsMissing()
        {
            var store = NewStore();
            var catalog = NewCatalog("a/um");
            var tool = catalog.Tools[0];
            tool.VerifySize = true;
            tool.Asset["payload"] = @"\.elf$";
            Releases.CheckAll(catalog, store, false, NoReport, _ => Release("v1", "x.elf"));
            Releases.CheckAll(catalog, store, false, NoReport, _ => { var r = Release("v1", "x.elf"); r.AssetSizes["x.elf"] = 10; return r; });
            Check.Equal(10L, store.Release(tool).AssetSizes["x.elf"]);
            Releases.CheckAll(catalog, store, true, NoReport, _ => Release("v1", "x.elf"));
            Check.Equal(10L, store.Release(tool).AssetSizes["x.elf"], "o tamanho conhecido mantém-se");
        }

        public void EnsureUsesTheKnownReleaseOrAsksForIt()
        {
            var store = NewStore();
            var tool = NewCatalog("a/um").Tools[0];
            Check.Fails("sem ligação", () => Releases.Ensure(tool, store, _ => throw new Ps5Exception("sem ligação à Internet")));
            Check.Fails("não tem ficheiros", () => Releases.Ensure(tool, store, _ => Release("v1")));
            Check.Equal("v2", Releases.Ensure(tool, store, _ => Release("v2", "x.elf")).Tag);
            Check.Equal("v2", Releases.Ensure(tool, store, _ => throw new Exception("não devia pedir")).Tag);
        }

        static readonly Report NoReport = (_, __) => { };

        static Store NewStore() => new Store(Program.TempFolder);

        static Tool CatalogTool(string id) => Json.Read<Catalog>(Store.Resource("catalog.json")).Tools.Single(t => t.Id == id);

        static Catalog NewCatalog(params string[] repos) =>
            new Catalog { Tools = repos.Select(r => new Tool { Id = r.Replace('/', '-'), Name = r, Repo = r, Platform = "PS5" }).ToList() };

        static Release Release(string tag, params string[] files) =>
            new Release { Kind = "release", Tag = tag, Assets = files.Select(f => new Asset { Name = f, Url = "https://example.invalid/" + f }).ToList() };

        static void Throws<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new Exception("Devia ter falhado com " + typeof(T).Name);
        }
    }
}

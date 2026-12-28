using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using SidsPS5.Core;
using static SidsPS5.Core.Lang;

namespace SidsPS5
{
    /// <summary>Ações comuns a vários ecrãs, sempre com a mesma confirmação e o mesmo resultado.</summary>
    static class Actions
    {
        /// <summary>Verifica versões, programas do PC e, se já houver uma PS5 configurada, a consola. O que falhar não impede o resto.</summary>
        public static async Task<bool> UpdateEverything(Shell shell)
        {
            var session = shell.Session;
            if (session.Store.Config.OfflineMode) { shell.Go(Page.Settings); return false; }
            var problems = new List<string>();
            if (!await shell.Run(T("A verificar…"), report =>
            {
                session.ScanPc();
                try
                {
                    var failed = session.CheckReleases(true, (p, m) => report(p / 2, m));
                    if (failed > 0) problems.Add(failed == 1 ? T("1 ferramenta ficou por verificar.") : T("{0} ferramentas ficaram por verificar.", failed));
                }
                catch (Ps5Exception e) { problems.Add(e.Message); }
                if (session.Demo || session.Store.LastScan == null) return;
                try { session.ScanPs5((p, m) => report(50 + p / 2, m)); }
                catch (Ps5Exception) { problems.Add(T("Não consegui ler a PS5: o que vês dela é da última leitura.")); }
            })) return false;
            if (problems.Count == 0) shell.Toast(T("Verificação concluída."), Tone.Ok);
            else shell.Toast(string.Join(" ", problems), Tone.Warn);
            return true;
        }

        /// <summary>Texto do botão principal de uma ferramenta; null se não houver nada a fazer com ela.</summary>
        public static string Label(ToolState t)
        {
            if (t.Covered) return null;
            // Sem saber a versão instalada, o que se envia é a última: não é uma repetição.
            if (t.CanInstall) return !t.Installed ? T("Instalar") : t.Status == ToolStatus.Current ? T("Reinstalar") : T("Atualizar");
            return t.Asset != null ? t.ReadyFile != null ? T("Abrir pasta") : T("Descarregar") : null;
        }

        /// <summary>Executa a ação principal: instalar na PS5 (com confirmação) ou descarregar para o PC.</summary>
        public static Task RunMain(Shell shell, ToolState t) => t.CanInstall ? Install(shell, t) : Download(shell, t, t.Asset);

        public static async Task Install(Shell shell, ToolState t, Asset asset = null)
        {
            if (!await shell.RequirePs5()) return;
            var name = t.Tool.Name;
            InstallPlan plan = null;
            if (!await shell.Run(T("A preparar {0}…", name), _ => plan = Installer.Plan(shell.Session, t.Tool, asset))) return;
            var (question, action) = asset != null || !t.Installed ? (T("Instalar {0}?", name), T("Instalar"))
                : t.Status == ToolStatus.Current ? (T("Reinstalar {0}?", name), T("Reinstalar")) : (T("Atualizar {0}?", name), T("Atualizar"));
            if (!await shell.Confirm(question, plan.Summary, action, plan.Details)) return;
            await RunPlan(shell, plan);
        }

        public static async Task RunPlan(Shell shell, InstallPlan plan)
        {
            var name = plan.Tool?.Name ?? plan.Asset.Name;
            InstallResult result = null;
            var updated = true;
            if (!await shell.Run(T("A instalar {0}…", name), report =>
            {
                result = Installer.Run(shell.Session, plan, report);
                updated = shell.Session.RescanAfterChange(report);
            }, transfer: true)) return;
            await Tell(shell, result, updated);
        }

        /// <summary>Diz como acabou uma instalação e o que falta fazer. updated: a consola voltou a ser lida.</summary>
        public static async Task Tell(Shell shell, InstallResult result, bool updated)
        {
            var next = new List<string>();
            if (result.NextStep != null) next.Add(result.NextStep);
            if (!updated) next.Add(T("Não consegui voltar a ler a PS5. Quando ela responder, carrega em «Verificar agora», no Início."));
            if (result.Confirmed && next.Count == 0) shell.Toast(result.Message, Tone.Ok);
            else await shell.Show(result.Confirmed ? T("Enviado") : T("Falta confirmar na PS5"), result.Message + "\n\n" + string.Join("\n\n", next), T("Percebi"));
        }

        public static async Task Download(Shell shell, ToolState t, Asset asset)
        {
            var path = Downloads.Find(shell.Session.Store, t.Tool, t.Latest, asset);
            if (path == null && !await shell.Run(T("A descarregar {0}…", asset.Name), report =>
                path = Downloads.Get(shell.Session.Store, t.Tool, t.Latest, asset, (done, total) =>
                    report(total > 0 ? (int)(100 * done / total) : 0, T("A descarregar {0}… {1}", asset.Name, Ui.Size(done)))), T("Descarregado."), true)) return;
            Ui.OpenExternal(Path.GetDirectoryName(path));
        }
    }
}

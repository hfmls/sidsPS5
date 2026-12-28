using System;
using System.Collections.Generic;
using System.Linq;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Core
{
    /// <summary>A fila fica fechada antes da confirmação: uma nova versão não entra a meio.</summary>
    sealed class UpdateQueue
    {
        readonly List<InstallPlan> _plans = new List<InstallPlan>();

        public static IEnumerable<ToolState> Candidates(Session session) =>
            session.Overview.Outdated.Where(t => t.CanInstall && !t.Covered && !t.Tool.IsPc);

        public static UpdateQueue Prepare(Session session, Report report)
        {
            session.RequireReal();
            var queue = new UpdateQueue();
            foreach (var t in Candidates(session))
            {
                report(0, T("A preparar {0}…", t.Tool.Name));
                queue._plans.Add(Installer.Plan(session, t.Tool));
            }
            return queue;
        }

        public string Title => T("Atualizar {0} ferramentas?", _plans.Count);
        public string Summary => string.Join("\n\n", _plans.Select(p => $"{p.Tool.Name} · {p.Release.Tag}\n{p.Summary}\n{p.Details}"));

        public string Run(Session session, Report report)
        {
            var messages = new List<string>();
            try
            {
                foreach (var plan in _plans)
                {
                    var i = messages.Count;
                    report(100 * i / _plans.Count, T("A instalar {0}…", plan.Tool.Name));
                    try
                    {
                        var result = Installer.Run(session, plan, (p, m) => report((100 * i + p) / _plans.Count, $"{i + 1}/{_plans.Count} · {m}"));
                        messages.Add(result.Message + (result.NextStep == null ? "" : "\n" + result.NextStep));
                    }
                    catch (Ps5Exception e) { messages.Add(T("{0} — falhou", plan.Tool.Name) + "\n" + e.Message); }
                }
            }
            finally
            {
                if (messages.Count > 0 && !session.RescanAfterChange(report))
                    messages.Add(T("Não consegui voltar a ler a PS5. Quando ela responder, carrega em «Verificar agora», no Início."));
            }
            return string.Join("\n\n", messages);
        }
    }
}

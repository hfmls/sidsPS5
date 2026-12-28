using System.Collections.Generic;
using System.Linq;

namespace SidsPS5.Core
{
    /// <summary>Fotografia do estado atual, pronta a mostrar. Não muda depois de criada.</summary>
    class Overview
    {
        public List<ToolState> Tools { get; }
        public Scan Scan { get; }
        /// <summary>Firmware indicado pelo utilizador ou, na falta dele, o detetado; null se desconhecido.</summary>
        public string Firmware { get; }
        public string CheckedAt { get; }
        public List<HistoryEntry> History { get; }

        public Overview(List<ToolState> tools, Scan scan, string firmware, string checkedAt, List<HistoryEntry> history)
        {
            Tools = tools;
            Scan = scan;
            Firmware = firmware;
            CheckedAt = checkedAt;
            History = history;
        }

        /// <summary>O essencial na PS5: nexHEN, kstuff, elfldr…</summary>
        public IEnumerable<ToolState> Essentials => Tools.Where(t => t.Tool.IsCore);
        public IEnumerable<ToolState> Outdated => Tools.Where(t => t.Status == ToolStatus.Outdated && !t.Sent && !t.Ignored);
        public IEnumerable<ToolState> New => Tools.Where(t => t.IsNew && !t.Ignored);
        public IEnumerable<ToolState> MissingEssentials => Scan == null ? Enumerable.Empty<ToolState>() : Essentials.Where(t => !t.Installed && !t.Sent);

        public ToolState Find(string id) => Tools.FirstOrDefault(t => t.Tool.Id == id);
    }
}

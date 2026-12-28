using System;
using System.Collections.Generic;
using System.Linq;
using System.Security;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SidsPS5.Core
{
    /// <summary>Programas instalados no Windows (Registo) que correspondem a ferramentas do catálogo.</summary>
    static class PcPrograms
    {
        const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

        public static Dictionary<string, PcProgram> Find(IEnumerable<Tool> tools) => Match(tools, Installed());

        /// <summary>Prefere o programa com o nome exato e, depois, o que indica a versão.</summary>
        internal static Dictionary<string, PcProgram> Match(IEnumerable<Tool> tools, List<PcProgram> programs)
        {
            var found = new Dictionary<string, PcProgram>();
            foreach (var tool in tools.Where(t => t.PcMatch.Count > 0))
            {
                var pattern = string.Join("|", tool.PcMatch.Select(p => Regex.Escape(p).Replace(@"\ ", @"[\s_-]*")));
                var program = programs.Where(p => Regex.IsMatch(p.Name, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                    .OrderByDescending(p => tool.PcMatch.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
                    .ThenByDescending(p => p.Version != "").FirstOrDefault();
                if (program != null) found[tool.Id] = program;
            }
            return found;
        }

        /// <summary>Os programas que o Windows mostra em Aplicações instaladas.</summary>
        static List<PcProgram> Installed() =>
            Read(RegistryHive.LocalMachine, RegistryView.Registry64)
                .Concat(Read(RegistryHive.LocalMachine, RegistryView.Registry32))
                .Concat(Read(RegistryHive.CurrentUser, RegistryView.Default)).ToList();

        static IEnumerable<PcProgram> Read(RegistryHive hive, RegistryView view)
        {
            using (var root = RegistryKey.OpenBaseKey(hive, view))
            using (var list = root.OpenSubKey(Uninstall))
                foreach (var name in list?.GetSubKeyNames() ?? new string[0])
                {
                    var program = ReadProgram(list, name);
                    if (program != null) yield return program;
                }
        }

        static PcProgram ReadProgram(RegistryKey list, string key)
        {
            try
            {
                using (var entry = list.OpenSubKey(key))
                {
                    string Text(string value) => entry?.GetValue(value)?.ToString().Trim() ?? "";
                    var name = Text("DisplayName");
                    var hidden = Text("SystemComponent") == "1" || Text("ParentKeyName") != "";
                    return name == "" || hidden ? null : new PcProgram { Name = name, Version = Text("DisplayVersion") };
                }
            }
            catch (SecurityException) { return null; } // Entrada protegida de outro utilizador: não é de uma ferramenta nossa.
        }
    }
}

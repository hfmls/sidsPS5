using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;

namespace SidsPS5.Tests
{
    /// <summary>Corre todos os métodos públicos sem parâmetros das classes terminadas em «Tests».</summary>
    static class Program
    {
        /// <summary>Pasta vazia só para este teste, apagada no fim.</summary>
        public static string TempFolder { get; private set; }

        static int Main(string[] args)
        {
            var filter = args.FirstOrDefault() ?? "";
            // Os testes conferem os textos em português, seja qual for o idioma do Windows.
            CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("pt-PT");
            if (filter == "--screens")
            {
                Screens.Save(Path.GetFullPath(args[1]), args.ElementAtOrDefault(2) ?? "", args.ElementAtOrDefault(3));
                return 0;
            }
            var failed = 0;
            var passed = 0;
            foreach (var type in Assembly.GetExecutingAssembly().GetTypes().Where(t => t.Name.EndsWith("Tests")).OrderBy(t => t.Name))
                foreach (var test in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => m.GetParameters().Length == 0))
                {
                    var name = $"{type.Name}.{test.Name}";
                    if (name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    TempFolder = Path.Combine(Path.GetTempPath(), "sidsps5-tests", Path.GetRandomFileName());
                    Directory.CreateDirectory(TempFolder);
                    var clock = Stopwatch.StartNew();
                    try
                    {
                        test.Invoke(Activator.CreateInstance(type), null);
                        passed++;
                        Console.WriteLine($"ok     {name} ({clock.ElapsedMilliseconds} ms)");
                    }
                    catch (TargetInvocationException e)
                    {
                        failed++;
                        Console.WriteLine($"FALHOU {name}\n{e.InnerException}\n");
                    }
                    finally { try { Directory.Delete(TempFolder, true); } catch (IOException) { } }
                }
            Console.WriteLine($"\n{passed} passaram, {failed} falharam.");
            return failed == 0 && passed > 0 ? 0 : 1;
        }
    }

    static class Check
    {
        public static void Equal<T>(T expected, T actual, string what = "")
        {
            if (!Equals(expected, actual)) throw new Exception($"{what} esperado: «{expected}», obtido: «{actual}»");
        }

        public static void True(bool condition, string what) { if (!condition) throw new Exception("Devia ser verdade: " + what); }

        /// <summary>A ação tem de falhar com Ps5Exception cuja mensagem contém o texto.</summary>
        public static void Fails(string expectedText, Action action)
        {
            try { action(); }
            catch (Core.Ps5Exception e) when (e.Message.IndexOf(expectedText, StringComparison.OrdinalIgnoreCase) >= 0) { return; }
            catch (Core.Ps5Exception e) { throw new Exception($"Mensagem inesperada: «{e.Message}» (esperava «{expectedText}»)"); }
            throw new Exception($"Devia ter falhado com «{expectedText}».");
        }
    }
}

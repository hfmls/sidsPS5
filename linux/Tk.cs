using System;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using SidsPS5.Core;

namespace SidsPS5.Linux
{
    /// <summary>Apenas o código incorporado é avaliado. Os dados entram em variáveis, inclusive nomes vindos do FTP.</summary>
    sealed class Tk : IDisposable
    {
        const string Tcl = "libtcl8.6.so";
        const int Global = 1;
        readonly IntPtr _interpreter;

        [DllImport(Tcl)] static extern void Tcl_FindExecutable(string file);
        [DllImport(Tcl)] static extern IntPtr Tcl_CreateInterp();
        [DllImport(Tcl)] static extern void Tcl_DeleteInterp(IntPtr interpreter);
        [DllImport(Tcl)] static extern int Tcl_Init(IntPtr interpreter);
        [DllImport(Tcl)] static extern int Tcl_EvalEx(IntPtr interpreter, string code, int length, int flags);
        [DllImport(Tcl)] static extern IntPtr Tcl_GetStringResult(IntPtr interpreter);
        [DllImport(Tcl)] static extern IntPtr Tcl_SetVar2(IntPtr interpreter, string key, string index, string value, int flags);
        [DllImport(Tcl)] static extern IntPtr Tcl_GetVar2(IntPtr interpreter, string key, string index, int flags);

        public Tk()
        {
            Tcl_FindExecutable(Environment.ProcessPath);
            _interpreter = Tcl_CreateInterp();
            if (Tcl_Init(_interpreter) != 0) throw new InvalidOperationException(Result);
        }

        string Result => Marshal.PtrToStringUTF8(Tcl_GetStringResult(_interpreter));

        public void Set(string key, string value, string index = null)
        {
            if (Tcl_SetVar2(_interpreter, key, index, value ?? "", Global) == IntPtr.Zero)
                throw new InvalidOperationException(key);
        }

        public string Get(string key) => Marshal.PtrToStringUTF8(Tcl_GetVar2(_interpreter, key, null, Global)) ?? "";

        public string Eval(string code)
        {
            if (Tcl_EvalEx(_interpreter, code, -1, 0) != 0)
                throw new InvalidOperationException(Get("errorInfo") is string info && info != "" ? info : Result);
            return Result;
        }

        public void Load()
        {
            var source = Store.Resource("Desktop.tcl");
            foreach (Match m in Regex.Matches(source, @"\[tr \{([^}]+)\}\]"))
            {
                var key = m.Groups[1].Value;
                Set("lang", Lang.T(key), key);
            }
            Set("languages", "");
            foreach (var language in Lang.All)
            {
                Set("item", language.Name);
                Eval("lappend languages $item");
            }
            Set("language", System.Linq.Enumerable.ToList(Lang.All).IndexOf(Lang.Current).ToString());
            Set("listed", "0");
            Eval(source);
        }

        public void Dispose() => Tcl_DeleteInterp(_interpreter);
    }
}

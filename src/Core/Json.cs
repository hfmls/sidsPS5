using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Core
{
    /// <summary>JSON mínimo: texto ↔ objetos simples, com propriedades C# em snake_case no ficheiro.</summary>
    static class Json
    {
        public static T Read<T>(string text) => (T)Convert(Parse(text), typeof(T));

        public static object Parse(string text)
        {
            var parser = new Parser(text.TrimStart('\uFEFF'));
            return parser.ParseDocument();
        }

        public static string Write(object value)
        {
            var sb = new StringBuilder();
            WriteValue(sb, value, 0);
            return sb.ToString();
        }

        // ---- leitura tolerante de JSON de terceiros ----------------------

        public static Dictionary<string, object> AsObject(object value) => value as Dictionary<string, object>;

        public static string Text(object obj, params string[] keys)
        {
            if (!(obj is Dictionary<string, object> map)) return null;
            foreach (var key in keys)
            {
                if (!map.TryGetValue(key, out var value) || value == null || value is IList || value is IDictionary) continue;
                var text = System.Convert.ToString(value, CultureInfo.InvariantCulture).Trim();
                if (text.Length > 0) return text;
            }
            return null;
        }

        // ---- conversão para tipos ----------------------------------------

        /// <summary>null se o valor não servir: quem chama fica com a predefinição, ou salta esse elemento da lista.</summary>
        static object Convert(object value, Type type)
        {
            var target = Nullable.GetUnderlyingType(type) ?? type;
            if (value == null) return null;
            if (target == typeof(object)) return value;
            if (target == typeof(string))
                return value is IList || value is IDictionary ? null : System.Convert.ToString(value, CultureInfo.InvariantCulture);
            if (target == typeof(bool)) return value is bool ? value : null;
            if (target.IsPrimitive)
            {
                try { return System.Convert.ChangeType(value, target, CultureInfo.InvariantCulture); }
                catch (Exception e) when (e is FormatException || e is InvalidCastException || e is OverflowException) { return null; }
            }
            if (typeof(IList).IsAssignableFrom(target))
            {
                var list = (IList)Activator.CreateInstance(target);
                foreach (var item in value as List<object> ?? new List<object>())
                    if (Convert(item, target.GetGenericArguments()[0]) is object converted) list.Add(converted);
                return list;
            }
            var map = AsObject(value);
            if (typeof(IDictionary).IsAssignableFrom(target))
            {
                var dict = (IDictionary)Activator.CreateInstance(target);
                foreach (var pair in map ?? new Dictionary<string, object>())
                    if (Convert(pair.Value, target.GetGenericArguments()[1]) is object converted) dict[pair.Key] = converted;
                return dict;
            }
            if (map == null) return null;
            var result = Activator.CreateInstance(target);
            foreach (var p in Properties(target))
                if (map.TryGetValue(SnakeCase(p.Name), out var raw) && Convert(raw, p.PropertyType) is object converted)
                    p.SetValue(result, converted);
            return result;
        }

        static IEnumerable<PropertyInfo> Properties(Type type) =>
            type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetSetMethod() != null);

        internal static string SnakeCase(string name)
        {
            var sb = new StringBuilder();
            foreach (var c in name)
            {
                if (char.IsUpper(c) && sb.Length > 0) sb.Append('_');
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        // ---- escrita ------------------------------------------------------

        static void WriteValue(StringBuilder sb, object value, int depth)
        {
            switch (value)
            {
                case null: sb.Append("null"); break;
                case string s: WriteString(sb, s); break;
                case bool b: sb.Append(b ? "true" : "false"); break;
                case IDictionary map:
                    WriteBlock(sb, '{', '}', depth, map.Keys.Cast<string>(),
                        key => { WriteString(sb, key); sb.Append(": "); WriteValue(sb, map[key], depth + 1); });
                    break;
                case IEnumerable items:
                    WriteBlock(sb, '[', ']', depth, items.Cast<object>(), item => WriteValue(sb, item, depth + 1));
                    break;
                case IFormattable number when value.GetType().IsPrimitive:
                    sb.Append(number.ToString(value is double || value is float ? "R" : null, CultureInfo.InvariantCulture));
                    break;
                default:
                    WriteBlock(sb, '{', '}', depth, Properties(value.GetType()).Where(p => p.GetValue(value) != null),
                        p => { WriteString(sb, SnakeCase(p.Name)); sb.Append(": "); WriteValue(sb, p.GetValue(value), depth + 1); });
                    break;
            }
        }

        static void WriteBlock<T>(StringBuilder sb, char open, char close, int depth, IEnumerable<T> items, Action<T> write)
        {
            sb.Append(open);
            var any = false;
            foreach (var item in items)
            {
                sb.Append(any ? ",\n" : "\n").Append(' ', (depth + 1) * 2);
                write(item);
                any = true;
            }
            if (any) sb.Append('\n').Append(' ', depth * 2);
            sb.Append(close);
        }

        static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (var c in s)
            {
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\r') sb.Append("\\r");
                else if (c == '\t') sb.Append("\\t");
                else if (c < ' ' || char.IsSurrogate(c)) sb.Append("\\u").Append(((int)c).ToString("x4"));
                else sb.Append(c);
            }
            sb.Append('"');
        }

        // ---- análise ------------------------------------------------------

        sealed class Parser
        {
            const int MaxDepth = 64;
            readonly string _text;
            int _pos;

            public Parser(string text) { _text = text; }

            public object ParseDocument()
            {
                var value = ParseValue(0);
                SkipSpace();
                if (_pos != _text.Length) throw Error();
                return value;
            }

            object ParseValue(int depth)
            {
                if (depth > MaxDepth) throw Error();
                SkipSpace();
                if (_pos >= _text.Length) throw Error();
                switch (_text[_pos])
                {
                    case '{': return ParseObject(depth);
                    case '[': return ParseArray(depth);
                    case '"': return ParseString();
                    case 't': return Literal("true", true);
                    case 'f': return Literal("false", false);
                    case 'n': return Literal("null", null);
                    default: return ParseNumber();
                }
            }

            object ParseObject(int depth)
            {
                var map = new Dictionary<string, object>();
                _pos++;
                if (TryTake('}')) return map;
                do
                {
                    SkipSpace();
                    var key = ParseString();
                    Take(':');
                    map[key] = ParseValue(depth + 1);
                } while (TryTake(','));
                Take('}');
                return map;
            }

            object ParseArray(int depth)
            {
                var list = new List<object>();
                _pos++;
                if (TryTake(']')) return list;
                do list.Add(ParseValue(depth + 1)); while (TryTake(','));
                Take(']');
                return list;
            }

            string ParseString()
            {
                if (_pos >= _text.Length || _text[_pos] != '"') throw Error();
                var sb = new StringBuilder();
                for (_pos++; _pos < _text.Length; _pos++)
                {
                    var c = _text[_pos];
                    if (c == '"') { _pos++; return sb.ToString(); }
                    if (c != '\\') { sb.Append(c); continue; }
                    if (++_pos >= _text.Length) break;
                    switch (_text[_pos])
                    {
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'u':
                            if (_pos + 4 >= _text.Length || !ushort.TryParse(_text.Substring(_pos + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code)) throw Error();
                            sb.Append((char)code);
                            _pos += 4;
                            break;
                        default: sb.Append(_text[_pos]); break;
                    }
                }
                throw Error();
            }

            object ParseNumber()
            {
                var start = _pos;
                while (_pos < _text.Length && "+-0123456789.eE".IndexOf(_text[_pos]) >= 0) _pos++;
                var token = _text.Substring(start, _pos - start);
                if (long.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer)) return integer;
                if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return number;
                throw Error();
            }

            object Literal(string word, object value)
            {
                if (string.CompareOrdinal(_text, _pos, word, 0, word.Length) != 0) throw Error();
                _pos += word.Length;
                return value;
            }

            void SkipSpace() { while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos])) _pos++; }

            bool TryTake(char c)
            {
                SkipSpace();
                if (_pos >= _text.Length || _text[_pos] != c) return false;
                _pos++;
                return true;
            }

            void Take(char c) { if (!TryTake(c)) throw Error(); }

            FormatException Error() => new FormatException(T("JSON inválido na posição {0}.", _pos));
        }
    }
}

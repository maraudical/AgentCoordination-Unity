using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AgentCoordination
{
    /// <summary>
    /// Reads and writes plain JSON as dictionaries (key order kept), lists, strings, numbers, bools and null, for editing
    /// other tools' settings files (JsonUtility only maps to fixed classes). Comments are skipped when read, as some
    /// tools allow them; they aren't written back.
    /// </summary>
    static class MiniJson
    {
        /// <summary>An object, keeping its keys in the order they came.</summary>
        public sealed class Object : List<KeyValuePair<string, object>>
        {
            public object this[string key]
            {
                get
                {
                    int i = FindIndex(p => p.Key == key);
                    return i < 0 ? null : base[i].Value;
                }
                set
                {
                    int i = FindIndex(p => p.Key == key);
                    if (i < 0)
                        Add(new KeyValuePair<string, object>(key, value));
                    else
                        base[i] = new KeyValuePair<string, object>(key, value);
                }
            }

            public bool Remove(string key)
            {
                int i = FindIndex(p => p.Key == key);
                if (i < 0)
                    return false;
                RemoveAt(i);
                return true;
            }
        }

        /// <summary>The value <paramref name="text"/> holds. Throws <see cref="FormatException"/> on text that isn't JSON.</summary>
        public static object Parse(string text)
        {
            int i = 0;
            var value = ReadValue(text, ref i);
            SkipSpace(text, ref i);
            if (i < text.Length)
                throw new FormatException($"Unexpected '{text[i]}' at {i}.");
            return value;
        }

        /// <summary>The value as indented JSON (two spaces), ending in a newline.</summary>
        public static string Write(object value)
        {
            var sb = new StringBuilder();
            WriteValue(sb, value, 0);
            return sb.Append('\n').ToString();
        }

        static object ReadValue(string s, ref int i)
        {
            SkipSpace(s, ref i);
            if (i >= s.Length)
                throw new FormatException("Unexpected end.");
            char c = s[i];
            if (c == '{')
            {
                var obj = new Object();
                i++;
                SkipSpace(s, ref i);
                if (i < s.Length && s[i] == '}')
                {
                    i++;
                    return obj;
                }
                while (true)
                {
                    SkipSpace(s, ref i);
                    string key = ReadString(s, ref i);
                    SkipSpace(s, ref i);
                    Expect(s, ref i, ':');
                    obj[key] = ReadValue(s, ref i);
                    SkipSpace(s, ref i);
                    if (i < s.Length && s[i] == ',')
                    {
                        i++;
                        SkipSpace(s, ref i);
                        // A trailing comma, which some tools allow.
                        if (i < s.Length && s[i] == '}')
                        {
                            i++;
                            return obj;
                        }
                        continue;
                    }
                    Expect(s, ref i, '}');
                    return obj;
                }
            }
            if (c == '[')
            {
                var list = new List<object>();
                i++;
                SkipSpace(s, ref i);
                if (i < s.Length && s[i] == ']')
                {
                    i++;
                    return list;
                }
                while (true)
                {
                    list.Add(ReadValue(s, ref i));
                    SkipSpace(s, ref i);
                    if (i < s.Length && s[i] == ',')
                    {
                        i++;
                        SkipSpace(s, ref i);
                        if (i < s.Length && s[i] == ']')
                        {
                            i++;
                            return list;
                        }
                        continue;
                    }
                    Expect(s, ref i, ']');
                    return list;
                }
            }
            if (c == '"')
                return ReadString(s, ref i);
            if (Matches(s, i, "true"))
            {
                i += 4;
                return true;
            }
            if (Matches(s, i, "false"))
            {
                i += 5;
                return false;
            }
            if (Matches(s, i, "null"))
            {
                i += 4;
                return null;
            }
            int start = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0)
                i++;
            if (start == i)
                throw new FormatException($"Unexpected '{c}' at {i}.");
            return double.Parse(s.Substring(start, i - start), CultureInfo.InvariantCulture);
        }

        static string ReadString(string s, ref int i)
        {
            Expect(s, ref i, '"');
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"')
                    return sb.ToString();
                if (c != '\\')
                {
                    sb.Append(c);
                    continue;
                }
                if (i >= s.Length)
                    break;
                char e = s[i++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        sb.Append((char)Convert.ToInt32(s.Substring(i, 4), 16));
                        i += 4;
                        break;
                    default: sb.Append(e); break;
                }
            }
            throw new FormatException("Unterminated string.");
        }

        static void SkipSpace(string s, ref int i)
        {
            while (i < s.Length)
            {
                if (char.IsWhiteSpace(s[i]))
                    i++;
                else if (Matches(s, i, "//"))
                {
                    while (i < s.Length && s[i] != '\n')
                        i++;
                }
                else if (Matches(s, i, "/*"))
                {
                    int end = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = end < 0 ? s.Length : end + 2;
                }
                else
                    break;
            }
        }

        static bool Matches(string s, int i, string word) => string.CompareOrdinal(s, i, word, 0, word.Length) == 0;

        static void Expect(string s, ref int i, char c)
        {
            if (i >= s.Length || s[i] != c)
                throw new FormatException($"Expected '{c}' at {i}.");
            i++;
        }

        static void WriteValue(StringBuilder sb, object value, int depth)
        {
            switch (value)
            {
                case null:
                    sb.Append("null");
                    break;
                case bool b:
                    sb.Append(b ? "true" : "false");
                    break;
                case string str:
                    WriteString(sb, str);
                    break;
                case double d:
                    sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                    break;
                case int n:
                    sb.Append(n.ToString(CultureInfo.InvariantCulture));
                    break;
                case Object obj:
                    if (obj.Count == 0)
                    {
                        sb.Append("{}");
                        break;
                    }
                    sb.Append("{\n");
                    for (int k = 0; k < obj.Count; k++)
                    {
                        Indent(sb, depth + 1);
                        WriteString(sb, obj[k].Key);
                        sb.Append(": ");
                        WriteValue(sb, obj[k].Value, depth + 1);
                        sb.Append(k < obj.Count - 1 ? ",\n" : "\n");
                    }
                    Indent(sb, depth);
                    sb.Append('}');
                    break;
                case List<object> list:
                    if (list.Count == 0)
                    {
                        sb.Append("[]");
                        break;
                    }
                    sb.Append("[\n");
                    for (int k = 0; k < list.Count; k++)
                    {
                        Indent(sb, depth + 1);
                        WriteValue(sb, list[k], depth + 1);
                        sb.Append(k < list.Count - 1 ? ",\n" : "\n");
                    }
                    Indent(sb, depth);
                    sb.Append(']');
                    break;
                default:
                    WriteString(sb, Convert.ToString(value, CultureInfo.InvariantCulture));
                    break;
            }
        }

        static void Indent(StringBuilder sb, int depth) => sb.Append(' ', depth * 2);

        static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                            sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else
                            sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}

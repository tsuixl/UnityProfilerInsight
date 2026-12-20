using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Tsui.ProfilerInsight.AI
{
    // JsonUtility 忽略未知字段，且无法保留信封内嵌对象的原始 JSON。
    internal static class JsonFields
    {
        private static readonly Regex Token = new Regex(
            @"\G[ \t\r\n]*(?:""(?<string>(?:[^""\\\x00-\x1f]|\\(?:[""\\/bfnrt]|u[0-9a-fA-F]{4}))*)""|(?<atom>true|false|null|-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?)|(?<punct>[{}\[\],:]))");
        private static readonly Regex Escape = new Regex(@"\\(?:u[0-9a-fA-F]{4}|[""\\/bfnrt])");

        internal static string DecodeEscapes(string text)
        {
            return Escape.Replace(text, match =>
            {
                var escape = match.Value;
                return escape[1] switch
                {
                    'u' => ((char)int.Parse(escape.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString(),
                    'b' => "\b",
                    'f' => "\f",
                    'n' => "\n",
                    'r' => "\r",
                    't' => "\t",
                    _ => escape.Substring(1)
                };
            });
        }

        public static string ReadString(string value)
        {
            if (value == null || value.Length < 2 || value[0] != '"' || value[value.Length - 1] != '"')
                throw new FormatException();
            return DecodeEscapes(value.Substring(1, value.Length - 2));
        }

        public static string WriteString(string value)
        {
            var result = new StringBuilder().Append('"');
            foreach (var character in value)
            {
                switch (character)
                {
                    case '"': result.Append("\\\""); break;
                    case '\\': result.Append("\\\\"); break;
                    case '\b': result.Append("\\b"); break;
                    case '\f': result.Append("\\f"); break;
                    case '\n': result.Append("\\n"); break;
                    case '\r': result.Append("\\r"); break;
                    case '\t': result.Append("\\t"); break;
                    default:
                        if (character < ' ')
                            result.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            result.Append(character);
                        break;
                }
            }
            return result.Append('"').ToString();
        }

        public static Dictionary<string, string> ReadObject(string json)
        {
            var reader = new Reader(json);
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            reader.ReadValue(0, fields);
            reader.RequireEnd();
            return fields;
        }

        public static List<string> ReadArray(string json)
        {
            var reader = new Reader(json);
            var items = new List<string>();
            reader.Expect("[");
            if (!reader.Accept("]"))
            {
                do
                    items.Add(reader.ReadRawValue(1));
                while (reader.Accept(","));
                reader.Expect("]");
            }

            reader.RequireEnd();
            return items;
        }

        private sealed class Reader
        {
            private readonly string text;
            private int offset;
            private Match next;

            public Reader(string text)
            {
                this.text = text;
                next = Token.Match(text);
            }

            public void RequireEnd()
            {
                for (var index = offset; index < text.Length; index++)
                    if (" \t\r\n".IndexOf(text[index]) < 0)
                        throw new FormatException();
            }

            public bool Accept(string punctuation)
            {
                if (next.Groups["punct"].Value != punctuation)
                    return false;
                Advance();
                return true;
            }

            public void Expect(string punctuation)
            {
                if (!Accept(punctuation))
                    throw new FormatException();
            }

            public string ReadRawValue(int depth)
            {
                if (!next.Success)
                    throw new FormatException();
                var start = next.Index;
                ReadValue(depth);
                return text.Substring(start, offset - start).TrimStart();
            }

            public void ReadValue(int depth, Dictionary<string, string> fields = null)
            {
                if (depth > 48)
                    throw new FormatException();

                if (Accept("{"))
                {
                    if (Accept("}"))
                        return;
                    do
                    {
                        if (!next.Groups["string"].Success)
                            throw new FormatException();
                        var name = next.Groups["string"].Value;
                        Advance();
                        Expect(":");
                        if (fields == null)
                            ReadValue(depth + 1);
                        else
                        {
                            var value = ReadRawValue(depth + 1);
                            name = DecodeEscapes(name);
                            if (fields.ContainsKey(name))
                                throw new FormatException();
                            fields.Add(name, value);
                        }
                    }
                    while (Accept(","));
                    Expect("}");
                }
                else if (fields != null)
                    throw new FormatException();
                else if (Accept("["))
                {
                    if (Accept("]"))
                        return;
                    do
                        ReadValue(depth + 1);
                    while (Accept(","));
                    Expect("]");
                }
                else if (next.Groups["string"].Success || next.Groups["atom"].Success)
                    Advance();
                else
                    throw new FormatException();
            }

            private void Advance()
            {
                offset = next.Index + next.Length;
                next = Token.Match(text, offset);
            }
        }
    }
}

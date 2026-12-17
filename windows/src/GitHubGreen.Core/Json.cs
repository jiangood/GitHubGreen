using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace GitHubGreen.Core;

public sealed class JsonParseException : Exception
{
    public JsonParseException(string message) : base(message) { }
}

public enum JsonKind { Null, Bool, Number, String, Array, Object }

/// <summary>Minimal immutable JSON tree used to keep the Windows client free of extra runtime dependencies.</summary>
public sealed class JsonValue
{
    private readonly JsonKind _kind;
    private readonly bool _bool;
    private readonly double _number;
    private readonly string? _string;
    private readonly List<JsonValue>? _array;
    private readonly Dictionary<string, JsonValue>? _object;

    private JsonValue(JsonKind kind, bool b = false, double number = 0, string? str = null,
        List<JsonValue>? array = null, Dictionary<string, JsonValue>? obj = null)
    {
        _kind = kind; _bool = b; _number = number; _string = str; _array = array; _object = obj;
    }

    public static JsonValue Null { get; } = new(JsonKind.Null);
    public static JsonValue FromBool(bool value) => new(JsonKind.Bool, b: value);
    public static JsonValue FromNumber(double value) => new(JsonKind.Number, number: value);
    public static JsonValue FromString(string? value) => value == null ? Null : new(JsonKind.String, str: value);
    public static JsonValue FromArray(List<JsonValue> items) => new(JsonKind.Array, array: items);
    public static JsonValue FromObject(Dictionary<string, JsonValue> props) => new(JsonKind.Object, obj: props);

    public JsonKind Kind => _kind;
    public bool IsNull => _kind == JsonKind.Null;
    public bool IsArray => _kind == JsonKind.Array;
    public bool IsObject => _kind == JsonKind.Object;
    public IReadOnlyList<JsonValue> Items => _array ?? (IReadOnlyList<JsonValue>)Array.Empty<JsonValue>();
    internal IReadOnlyDictionary<string, JsonValue>? Properties => _object;

    public string? AsString() => _kind == JsonKind.String ? _string : null;
    public bool AsBool() => _kind == JsonKind.Bool && _bool;
    public double AsDouble() => _kind == JsonKind.Number ? _number : 0;
    public long AsLong() => _kind == JsonKind.Number ? (long)_number : 0;
    public int AsInt() => _kind == JsonKind.Number ? (int)_number : 0;

    public bool TryGetProperty(string name, out JsonValue value)
    {
        if (_object != null)
        {
            if (_object.TryGetValue(name, out value!)) return true;
            foreach (var pair in _object)
            {
                if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = pair.Value;
                    return true;
                }
            }
        }
        value = Null;
        return false;
    }

    public static JsonValue Parse(string text) => Json.Parse(text);
}

public static class Json
{
    public static JsonValue Parse(string text) => new JsonParser(text).ParseDocument();

    public static string Serialize(object? value)
    {
        var sb = new StringBuilder();
        WriteValue(sb, value);
        return sb.ToString();
    }

    public static string EncodeString(string? value)
    {
        var sb = new StringBuilder();
        WriteString(sb, value);
        return sb.ToString();
    }

    public static T? Deserialize<T>(string json)
    {
        var value = JsonValue.Parse(json);
        return (T?)ConvertTo(value, typeof(T));
    }

    private static object? ConvertTo(JsonValue value, Type target)
    {
        var nullable = Nullable.GetUnderlyingType(target);
        if (nullable != null)
        {
            if (value.IsNull) return null;
            target = nullable;
        }
        if (target == typeof(JsonValue)) return value;
        if (value.IsNull)
            return target.IsValueType ? Activator.CreateInstance(target) : null;
        if (target == typeof(string)) return value.AsString();
        if (target == typeof(bool)) return value.AsBool();
        if (target == typeof(int)) return value.AsInt();
        if (target == typeof(long)) return value.AsLong();
        if (target == typeof(short)) return (short)value.AsLong();
        if (target == typeof(byte)) return (byte)value.AsLong();
        if (target == typeof(double)) return value.AsDouble();
        if (target == typeof(float)) return (float)value.AsDouble();
        if (target == typeof(decimal)) return (decimal)value.AsDouble();
        if (target.IsEnum)
        {
            var s = value.AsString();
            if (s != null)
            {
                try { return Enum.Parse(target, s, true); } catch { }
            }
            return Enum.ToObject(target, value.AsLong());
        }
        if (target.IsArray)
        {
            var elem = target.GetElementType()!;
            var arr = Array.CreateInstance(elem, value.Items.Count);
            for (int i = 0; i < value.Items.Count; i++) arr.SetValue(ConvertTo(value.Items[i], elem), i);
            return arr;
        }
        if (typeof(IDictionary).IsAssignableFrom(target) && target.IsGenericType)
        {
            var args = target.GetGenericArguments();
            var valType = args[1];
            var dict = (IDictionary)Activator.CreateInstance(target, true)!;
            if (value.Properties != null)
            {
                foreach (var pair in value.Properties)
                    dict[pair.Key] = ConvertTo(pair.Value, valType);
            }
            return dict;
        }
        if (typeof(IList).IsAssignableFrom(target))
        {
            var elem = target.IsGenericType ? target.GetGenericArguments()[0] : typeof(object);
            var list = (IList)(target.IsInterface ? Activator.CreateInstance(typeof(List<>).MakeGenericType(elem))! : Activator.CreateInstance(target, true)!);
            if (value.IsArray)
            {
                foreach (var item in value.Items) list.Add(ConvertTo(item, elem));
            }
            return list;
        }
        if (value.IsObject)
        {
            var obj = Activator.CreateInstance(target, true)
                ?? throw new JsonParseException("无法创建类型: " + target.Name);
            foreach (var prop in target.GetProperties(BindingFlags.Instance | BindingFlags.Public))
            {
                if (!prop.CanWrite || prop.GetIndexParameters().Length > 0) continue;
                var name = ToCamelCase(prop.Name);
                if (!value.TryGetProperty(name, out var pv))
                {
                    var found = false;
                    if (value.Properties != null)
                    {
                        foreach (var pair in value.Properties)
                        {
                            if (!string.Equals(pair.Key, prop.Name, StringComparison.OrdinalIgnoreCase) &&
                                !string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)) continue;
                            prop.SetValue(obj, ConvertTo(pair.Value, prop.PropertyType), null);
                            found = true;
                            break;
                        }
                    }
                    if (!found) continue;
                }
                else
                {
                    prop.SetValue(obj, ConvertTo(pv, prop.PropertyType), null);
                }
            }
            return obj;
        }
        return value.AsString();
    }

    private static void WriteValue(StringBuilder sb, object? value)
    {
        if (value == null) { sb.Append("null"); return; }
        if (value is JsonValue jv) { WriteJsonValue(sb, jv); return; }
        if (value is string s) { WriteString(sb, s); return; }
        if (value is bool b) { sb.Append(b ? "true" : "false"); return; }
        if (value is int i) { sb.Append(i.ToString(CultureInfo.InvariantCulture)); return; }
        if (value is long l) { sb.Append(l.ToString(CultureInfo.InvariantCulture)); return; }
        if (value is short sh) { sb.Append(sh.ToString(CultureInfo.InvariantCulture)); return; }
        if (value is byte by) { sb.Append(by.ToString(CultureInfo.InvariantCulture)); return; }
        if (value is uint ui) { sb.Append(ui.ToString(CultureInfo.InvariantCulture)); return; }
        if (value is ulong ul) { sb.Append(ul.ToString(CultureInfo.InvariantCulture)); return; }
        if (value is double d) { sb.Append(double.IsNaN(d) || double.IsInfinity(d) ? "null" : d.ToString("R", CultureInfo.InvariantCulture)); return; }
        if (value is float f) { sb.Append(float.IsNaN(f) || float.IsInfinity(f) ? "null" : f.ToString("R", CultureInfo.InvariantCulture)); return; }
        if (value is decimal dec) { sb.Append(dec.ToString(CultureInfo.InvariantCulture)); return; }
        if (value is Enum) { WriteString(sb, value.ToString()); return; }
        if (value is IDictionary dict)
        {
            sb.Append('{');
            var first = true;
            foreach (DictionaryEntry entry in dict)
            {
                if (!first) sb.Append(',');
                first = false;
                WriteString(sb, Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? "");
                sb.Append(':');
                WriteValue(sb, entry.Value);
            }
            sb.Append('}');
            return;
        }
        if (value is IEnumerable enumerable)
        {
            sb.Append('[');
            var first = true;
            foreach (var item in enumerable)
            {
                if (!first) sb.Append(',');
                first = false;
                WriteValue(sb, item);
            }
            sb.Append(']');
            return;
        }
        sb.Append('{');
        var pFirst = true;
        foreach (var prop in value.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            if (!prop.CanRead || prop.GetIndexParameters().Length > 0) continue;
            object? pv;
            try { pv = prop.GetValue(value, null); } catch { continue; }
            if (pv == null) continue;
            if (!pFirst) sb.Append(',');
            pFirst = false;
            WriteString(sb, ToCamelCase(prop.Name));
            sb.Append(':');
            WriteValue(sb, pv);
        }
        sb.Append('}');
    }

    private static void WriteJsonValue(StringBuilder sb, JsonValue value)
    {
        switch (value.Kind)
        {
            case JsonKind.Null: sb.Append("null"); break;
            case JsonKind.Bool: sb.Append(value.AsBool() ? "true" : "false"); break;
            case JsonKind.Number:
                var d = value.AsDouble();
                sb.Append(double.IsNaN(d) || double.IsInfinity(d) ? "null" : d.ToString("R", CultureInfo.InvariantCulture));
                break;
            case JsonKind.String: WriteString(sb, value.AsString()); break;
            case JsonKind.Array:
                sb.Append('[');
                for (int i = 0; i < value.Items.Count; i++) { if (i > 0) sb.Append(','); WriteJsonValue(sb, value.Items[i]); }
                sb.Append(']');
                break;
            case JsonKind.Object:
                sb.Append('{');
                var first = true;
                if (value.Properties != null)
                {
                    foreach (var pair in value.Properties)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        WriteString(sb, pair.Key);
                        sb.Append(':');
                        WriteJsonValue(sb, pair.Value);
                    }
                }
                sb.Append('}');
                break;
        }
    }

    private static void WriteString(StringBuilder sb, string? value)
    {
        if (value == null) { sb.Append("null"); return; }
        sb.Append('"');
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (ch < 0x20)
                        sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                    else
                        sb.Append(ch);
                    break;
            }
        }
        sb.Append('"');
    }

    private static string ToCamelCase(string name)
    {
        if (string.IsNullOrEmpty(name)) return name;
        if (char.IsLower(name[0])) return name;
        return char.ToLowerInvariant(name[0]) + name.Substring(1);
    }

    private sealed class JsonParser
    {
        private readonly string _text;
        private int _pos;

        public JsonParser(string text) { _text = text ?? ""; }

        public JsonValue ParseDocument()
        {
            SkipWs();
            var value = ParseValue();
            SkipWs();
            if (_pos != _text.Length) throw new JsonParseException("JSON 末尾存在多余内容");
            return value;
        }

        private void SkipWs()
        {
            while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos])) _pos++;
        }

        private char Peek() => _pos < _text.Length ? _text[_pos] : '\0';

        private JsonValue ParseValue()
        {
            SkipWs();
            if (_pos >= _text.Length) throw new JsonParseException("JSON 内容不完整");
            var c = _text[_pos];
            switch (c)
            {
                case '{': return ParseObject();
                case '[': return ParseArray();
                case '"': return JsonValue.FromString(ParseString());
                case 't': Expect("true"); return JsonValue.FromBool(true);
                case 'f': Expect("false"); return JsonValue.FromBool(false);
                case 'n': Expect("null"); return JsonValue.Null;
                default:
                    if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber();
                    throw new JsonParseException("JSON 非法字符");
            }
        }

        private void Expect(string word)
        {
            if (_pos + word.Length > _text.Length || string.CompareOrdinal(_text, _pos, word, 0, word.Length) != 0)
                throw new JsonParseException("JSON 无效字面量");
            _pos += word.Length;
        }

        private JsonValue ParseObject()
        {
            _pos++;
            var props = new Dictionary<string, JsonValue>(StringComparer.Ordinal);
            SkipWs();
            if (Peek() == '}') { _pos++; return JsonValue.FromObject(props); }
            while (true)
            {
                SkipWs();
                if (Peek() != '"') throw new JsonParseException("JSON 对象缺少属性名");
                var key = ParseString();
                SkipWs();
                if (Peek() != ':') throw new JsonParseException("JSON 对象缺少冒号");
                _pos++;
                props[key] = ParseValue();
                SkipWs();
                var c = Peek();
                if (c == ',') { _pos++; continue; }
                if (c == '}') { _pos++; return JsonValue.FromObject(props); }
                throw new JsonParseException("JSON 对象未结束");
            }
        }

        private JsonValue ParseArray()
        {
            _pos++;
            var items = new List<JsonValue>();
            SkipWs();
            if (Peek() == ']') { _pos++; return JsonValue.FromArray(items); }
            while (true)
            {
                items.Add(ParseValue());
                SkipWs();
                var c = Peek();
                if (c == ',') { _pos++; continue; }
                if (c == ']') { _pos++; return JsonValue.FromArray(items); }
                throw new JsonParseException("JSON 数组未结束");
            }
        }

        private string ParseString()
        {
            _pos++;
            var sb = new StringBuilder();
            while (_pos < _text.Length)
            {
                var c = _text[_pos++];
                if (c == '"') return sb.ToString();
                if (c == '\\')
                {
                    if (_pos >= _text.Length) throw new JsonParseException("JSON 转义不完整");
                    var esc = _text[_pos++];
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (_pos + 4 > _text.Length) throw new JsonParseException("JSON Unicode 转义不完整");
                            var hex = _text.Substring(_pos, 4);
                            if (!int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
                                throw new JsonParseException("JSON Unicode 转义无效");
                            sb.Append((char)code);
                            _pos += 4;
                            break;
                        default: throw new JsonParseException("JSON 未知转义");
                    }
                }
                else if (c < 0x20) throw new JsonParseException("JSON 字符串包含控制字符");
                else sb.Append(c);
            }
            throw new JsonParseException("JSON 字符串未结束");
        }

        private JsonValue ParseNumber()
        {
            var start = _pos;
            if (Peek() == '-') _pos++;
            while (char.IsDigit(Peek())) _pos++;
            if (Peek() == '.')
            {
                _pos++;
                while (char.IsDigit(Peek())) _pos++;
            }
            if (Peek() == 'e' || Peek() == 'E')
            {
                _pos++;
                if (Peek() == '+' || Peek() == '-') _pos++;
                while (char.IsDigit(Peek())) _pos++;
            }
            var token = _text.Substring(start, _pos - start);
            if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var num))
                throw new JsonParseException("JSON 数字格式无效");
            return JsonValue.FromNumber(num);
        }
    }
}

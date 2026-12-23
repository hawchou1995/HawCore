using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace HawChow.EquipmentTimers.Audio;

// What one JSON value is. The player config is read with this instead of a serializer so the parser
// is dependency-free, works identically in the head-less tests and cannot load anything by reflection.
public enum JsonKind
{
    Null = 0,
    Bool,
    Number,
    String,
    Array,
    Object
}

// Minimal JSON DOM. Every member is read-only from the outside; the parser is the only producer.
public sealed class JsonValue
{
    private JsonValue(JsonKind kind)
    {
        Kind = kind;
    }

    public JsonKind Kind { get; }

    public bool BoolValue { get; private set; }

    public double NumberValue { get; private set; }

    public string TextValue { get; private set; }

    public List<JsonValue> Items { get; private set; }

    public Dictionary<string, JsonValue> Members { get; private set; }

    public static JsonValue Null()
    {
        return new JsonValue(JsonKind.Null);
    }

    public static JsonValue FromBool(bool value)
    {
        return new JsonValue(JsonKind.Bool) { BoolValue = value };
    }

    public static JsonValue FromNumber(double value)
    {
        return new JsonValue(JsonKind.Number) { NumberValue = value };
    }

    public static JsonValue FromString(string value)
    {
        return new JsonValue(JsonKind.String) { TextValue = value };
    }

    public static JsonValue NewArray()
    {
        return new JsonValue(JsonKind.Array) { Items = new List<JsonValue>() };
    }

    public static JsonValue NewObject()
    {
        return new JsonValue(JsonKind.Object) { Members = new Dictionary<string, JsonValue>(StringComparer.OrdinalIgnoreCase) };
    }

    // Case-insensitive member lookup: a hand-edited config must not break on "Cues" vs "cues".
    public bool TryGet(string name, out JsonValue value)
    {
        value = null;
        if (Members == null || name == null)
            return false;
        return Members.TryGetValue(name, out value) && value != null;
    }

    public string AsString()
    {
        return Kind == JsonKind.String ? TextValue : null;
    }

    public bool TryAsDouble(out double value)
    {
        value = 0d;
        if (Kind != JsonKind.Number)
            return false;
        value = NumberValue;
        return true;
    }
}

// Recursive-descent parser for the subset a sound config needs: objects, arrays, strings (with the
// standard escapes), numbers, booleans and null. Anything else - a BOM, a comment, trailing data,
// more than MaxDepth nesting, more than MaxLength characters - is rejected instead of guessed at.
public static class MiniJson
{
    public const int MaxDepth = 24;
    public const int MaxLength = 256 * 1024;

    public static bool TryParse(string text, out JsonValue value, out string error)
    {
        value = null;
        error = null;
        if (text == null)
        {
            error = "empty document";
            return false;
        }
        if (text.Length == 0)
        {
            error = "empty document";
            return false;
        }
        if (text.Length > MaxLength)
        {
            error = "document is " + text.Length + " characters; the limit is " + MaxLength + ".";
            return false;
        }

        int index = 0;
        // A UTF-8 BOM decodes to U+FEFF; Notepad likes to write one.
        if (text[0] == '\uFEFF')
            index = 1;
        if (!SkipWhitespace(text, ref index))
        {
            error = "document is whitespace only";
            return false;
        }

        try
        {
            JsonValue parsed = ParseValue(text, ref index, 0);
            if (parsed == null)
            {
                error = "unexpected token at offset " + index + ".";
                return false;
            }
            SkipWhitespace(text, ref index);
            if (index != text.Length)
            {
                error = "trailing data at offset " + index + ".";
                return false;
            }
            value = parsed;
            return true;
        }
        catch (FormatException failure)
        {
            error = failure.Message;
            return false;
        }
    }

    private static JsonValue ParseValue(string text, ref int index, int depth)
    {
        if (depth > MaxDepth)
            throw new FormatException("nesting deeper than " + MaxDepth + " levels.");

        SkipWhitespace(text, ref index);
        if (index >= text.Length)
            throw new FormatException("unexpected end of document.");

        char current = text[index];
        switch (current)
        {
            case '{':
                return ParseObject(text, ref index, depth);
            case '[':
                return ParseArray(text, ref index, depth);
            case '"':
                return JsonValue.FromString(ParseString(text, ref index));
            case 't':
                Expect(text, ref index, "true");
                return JsonValue.FromBool(true);
            case 'f':
                Expect(text, ref index, "false");
                return JsonValue.FromBool(false);
            case 'n':
                Expect(text, ref index, "null");
                return JsonValue.Null();
            default:
                return JsonValue.FromNumber(ParseNumber(text, ref index));
        }
    }

    private static JsonValue ParseObject(string text, ref int index, int depth)
    {
        JsonValue result = JsonValue.NewObject();
        index++; // '{'
        SkipWhitespace(text, ref index);
        if (index < text.Length && text[index] == '}')
        {
            index++;
            return result;
        }

        while (true)
        {
            SkipWhitespace(text, ref index);
            if (index >= text.Length || text[index] != '"')
                throw new FormatException("expected a member name at offset " + index + ".");
            string name = ParseString(text, ref index);
            SkipWhitespace(text, ref index);
            if (index >= text.Length || text[index] != ':')
                throw new FormatException("expected ':' after '" + name + "'.");
            index++;
            JsonValue member = ParseValue(text, ref index, depth + 1);
            // A repeated key keeps the last one: editing a config by hand must not fail on that.
            result.Members[name] = member;
            SkipWhitespace(text, ref index);
            if (index >= text.Length)
                throw new FormatException("unterminated object.");
            if (text[index] == ',')
            {
                index++;
                continue;
            }
            if (text[index] == '}')
            {
                index++;
                return result;
            }
            throw new FormatException("expected ',' or '}' at offset " + index + ".");
        }
    }

    private static JsonValue ParseArray(string text, ref int index, int depth)
    {
        JsonValue result = JsonValue.NewArray();
        index++; // '['
        SkipWhitespace(text, ref index);
        if (index < text.Length && text[index] == ']')
        {
            index++;
            return result;
        }

        while (true)
        {
            result.Items.Add(ParseValue(text, ref index, depth + 1));
            SkipWhitespace(text, ref index);
            if (index >= text.Length)
                throw new FormatException("unterminated array.");
            if (text[index] == ',')
            {
                index++;
                continue;
            }
            if (text[index] == ']')
            {
                index++;
                return result;
            }
            throw new FormatException("expected ',' or ']' at offset " + index + ".");
        }
    }

    private static string ParseString(string text, ref int index)
    {
        index++; // opening quote
        var builder = new StringBuilder(32);
        while (true)
        {
            if (index >= text.Length)
                throw new FormatException("unterminated string.");
            char current = text[index++];
            if (current == '"')
                return builder.ToString();
            if (current != '\\')
            {
                builder.Append(current);
                continue;
            }
            if (index >= text.Length)
                throw new FormatException("unterminated escape.");
            char escape = text[index++];
            switch (escape)
            {
                case '"': builder.Append('"'); break;
                case '\\': builder.Append('\\'); break;
                case '/': builder.Append('/'); break;
                case 'b': builder.Append('\b'); break;
                case 'f': builder.Append('\f'); break;
                case 'n': builder.Append('\n'); break;
                case 'r': builder.Append('\r'); break;
                case 't': builder.Append('\t'); break;
                case 'u':
                    if (index + 4 > text.Length)
                        throw new FormatException("truncated \\u escape.");
                    string hex = text.Substring(index, 4);
                    if (!ushort.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort code))
                        throw new FormatException("invalid \\u escape '" + hex + "'.");
                    builder.Append((char)code);
                    index += 4;
                    break;
                default:
                    throw new FormatException("unsupported escape '\\" + escape + "'.");
            }
        }
    }

    private static double ParseNumber(string text, ref int index)
    {
        int start = index;
        if (index < text.Length && (text[index] == '-' || text[index] == '+'))
            index++;
        while (index < text.Length && char.IsDigit(text[index]))
            index++;
        if (index < text.Length && text[index] == '.')
        {
            index++;
            while (index < text.Length && char.IsDigit(text[index]))
                index++;
        }
        if (index < text.Length && (text[index] == 'e' || text[index] == 'E'))
        {
            index++;
            if (index < text.Length && (text[index] == '-' || text[index] == '+'))
                index++;
            while (index < text.Length && char.IsDigit(text[index]))
                index++;
        }

        string slice = text.Substring(start, index - start);
        if (slice.Length == 0 || slice == "-" || slice == "+")
            throw new FormatException("expected a value at offset " + start + ".");
        if (!double.TryParse(slice, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
            throw new FormatException("invalid number '" + slice + "'.");
        return parsed;
    }

    private static void Expect(string text, ref int index, string literal)
    {
        if (index + literal.Length > text.Length || string.CompareOrdinal(text, index, literal, 0, literal.Length) != 0)
            throw new FormatException("expected '" + literal + "' at offset " + index + ".");
        index += literal.Length;
    }

    private static bool SkipWhitespace(string text, ref int index)
    {
        while (index < text.Length)
        {
            char current = text[index];
            if (current != ' ' && current != '\t' && current != '\r' && current != '\n')
                return true;
            index++;
        }
        return false;
    }
}

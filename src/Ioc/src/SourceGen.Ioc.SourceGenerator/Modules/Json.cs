namespace SourceGen.Ioc.Modules;

/// <summary>
/// A value of a JSON document after parsing. The reader of the module info binds it to the model. The parser rejects a
/// property that appears two times in one object.
/// </summary>
internal abstract class JsonNode;

/// <summary>A JSON object.</summary>
/// <param name="properties">The properties, by name. No name appears two times.</param>
internal sealed class JsonObject(Dictionary<string, JsonNode> properties) : JsonNode
{
    /// <summary>Gets the properties, by name.</summary>
    public Dictionary<string, JsonNode> Properties { get; } = properties;
}

/// <summary>A JSON array.</summary>
/// <param name="items">The items.</param>
internal sealed class JsonArray(List<JsonNode> items) : JsonNode
{
    /// <summary>Gets the items.</summary>
    public List<JsonNode> Items { get; } = items;
}

/// <summary>A JSON string.</summary>
/// <param name="value">The value, with the escapes resolved. It can contain unpaired surrogates.</param>
internal sealed class JsonString(string value) : JsonNode
{
    /// <summary>Gets the value.</summary>
    public string Value { get; } = value;
}

/// <summary>A JSON number, as its text.</summary>
/// <param name="text">The text of the number.</param>
internal sealed class JsonNumber(string text) : JsonNode
{
    /// <summary>Gets the value as an <see cref="int"/>, or <see langword="null"/> when it has a fraction or an exponent or is out of range.</summary>
    public int? Integer => text.IndexOfAny(['.', 'e', 'E']) < 0 && int.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out int value) ? value : null;
}

/// <summary>A JSON <c>true</c> or <c>false</c>.</summary>
/// <param name="value">The value.</param>
internal sealed class JsonBoolean(bool value) : JsonNode
{
    /// <summary>Gets the value.</summary>
    public bool Value { get; } = value;
}

/// <summary>A JSON <c>null</c>.</summary>
internal sealed class JsonNull : JsonNode
{
    /// <summary>Gets the instance.</summary>
    public static JsonNull Instance { get; } = new();
}

/// <summary>A problem that makes the module info unreadable: a format error (Module.Json.spec, "Read rules").</summary>
/// <param name="reason">The reason, for the message of <c>SGIOC206</c>.</param>
internal sealed class ModuleInfoFormatException(string reason) : Exception(reason);

/// <summary>
/// Parses JSON (RFC 8259) into <see cref="JsonNode"/> values. It throws only <see cref="ModuleInfoFormatException"/>.
/// The nesting depth is limited, so a deep document cannot exhaust the stack (Module.Json.spec, "Read rules").
/// </summary>
/// <param name="text">The JSON text.</param>
internal sealed class JsonParser(string text)
{
    /// <summary>The largest nesting depth. The root object is level 1.</summary>
    public const int MaxDepth = 64;

    private int position;

    /// <summary>
    /// Parses the root object up to the first <c>version</c> property and decides the version. When
    /// <paramref name="isKnown"/> refuses it, the parser stops there and does not read the remaining content.
    /// </summary>
    /// <param name="isKnown">Whether the reader knows a version.</param>
    /// <param name="version">The version.</param>
    /// <returns>The root object, or <see langword="null"/> for an unknown version.</returns>
    public JsonObject? ParseRoot(Func<int, bool> isKnown, out int version)
    {
        version = 0;
        SkipWhitespace();
        if(Peek() != '{')
        {
            if(position < text.Length && Peek() is '[' or '"' or 't' or 'f' or 'n' or '-' or (>= '0' and <= '9'))
            {
                throw new ModuleInfoFormatException("the root is not an object");
            }

            throw Invalid();
        }

        position++;
        Dictionary<string, JsonNode> properties = new(StringComparer.Ordinal);
        bool hasVersion = false;
        SkipWhitespace();
        if(Peek() == '}')
        {
            position++;
        }
        else
        {
            while(true)
            {
                string name = ParseName();
                if(properties.ContainsKey(name))
                {
                    throw new ModuleInfoFormatException($"'{name}' appears more than once");
                }

                JsonNode value = ParseValue(2, name);
                properties.Add(name, value);

                // The value must end where the JSON allows it, so that "01" is not read as 0
                bool more = NextMember('}');
                if(name == "version" && !hasVersion)
                {
                    hasVersion = true;
                    version = value is JsonNumber { Integer: { } number } ? number : throw new ModuleInfoFormatException("'version' is not an integer");
                    if(!isKnown(version))
                    {
                        return null;
                    }
                }

                if(!more)
                {
                    break;
                }
            }
        }

        SkipWhitespace();
        if(position != text.Length)
        {
            throw Invalid();
        }

        return hasVersion ? new JsonObject(properties) : throw new ModuleInfoFormatException("'version' is missing");
    }

    private JsonNode ParseValue(int depth, string path)
    {
        SkipWhitespace();
        switch(Peek())
        {
            case '{':
                return ParseObject(depth, path);
            case '[':
                return ParseArray(depth, path);
            case '"':
                return new JsonString(ParseString());
            case 't':
                Expect("true");
                return new JsonBoolean(true);
            case 'f':
                Expect("false");
                return new JsonBoolean(false);
            case 'n':
                Expect("null");
                return JsonNull.Instance;
            default:
                return ParseNumber();
        }
    }

    private JsonObject ParseObject(int depth, string path)
    {
        CheckDepth(depth);
        position++;
        Dictionary<string, JsonNode> properties = new(StringComparer.Ordinal);
        SkipWhitespace();
        if(Peek() == '}')
        {
            position++;
            return new JsonObject(properties);
        }

        do
        {
            string name = ParseName();
            string inner = $"{path}.{name}";
            if(properties.ContainsKey(name))
            {
                throw new ModuleInfoFormatException($"'{inner}' appears more than once");
            }

            properties.Add(name, ParseValue(depth + 1, inner));
        }
        while(NextMember('}'));

        return new JsonObject(properties);
    }

    private JsonArray ParseArray(int depth, string path)
    {
        CheckDepth(depth);
        position++;
        List<JsonNode> items = [];
        SkipWhitespace();
        if(Peek() == ']')
        {
            position++;
            return new JsonArray(items);
        }

        do
        {
            items.Add(ParseValue(depth + 1, $"{path}[{items.Count}]"));
        }
        while(NextMember(']'));

        return new JsonArray(items);
    }

    private static void CheckDepth(int depth)
    {
        if(depth > MaxDepth)
        {
            throw new ModuleInfoFormatException($"the nesting depth is more than {MaxDepth} levels");
        }
    }

    // After a member or an item: a comma gives true, the closing character gives false
    private bool NextMember(char close)
    {
        SkipWhitespace();
        char c = Peek();
        position++;
        return c == ',' || (c == close ? false : throw Invalid(position - 1));
    }

    private string ParseName()
    {
        SkipWhitespace();
        if(Peek() != '"')
        {
            throw Invalid();
        }

        string name = ParseString();
        SkipWhitespace();
        if(Peek() != ':')
        {
            throw Invalid();
        }

        position++;
        return name;
    }

    private string ParseString()
    {
        position++;
        StringBuilder builder = new();
        while(true)
        {
            if(position >= text.Length)
            {
                throw Invalid();
            }

            char c = text[position++];
            if(c == '"')
            {
                return builder.ToString();
            }

            if(c < ' ')
            {
                throw Invalid(position - 1);
            }

            if(c != '\\')
            {
                builder.Append(c);
                continue;
            }

            char escape = position < text.Length ? text[position++] : throw Invalid();
            switch(escape)
            {
                case '"' or '\\' or '/':
                    builder.Append(escape);
                    break;
                case 'b':
                    builder.Append('\b');
                    break;
                case 'f':
                    builder.Append('\f');
                    break;
                case 'n':
                    builder.Append('\n');
                    break;
                case 'r':
                    builder.Append('\r');
                    break;
                case 't':
                    builder.Append('\t');
                    break;
                case 'u':
                    builder.Append((char)ParseHex());
                    break;
                default:
                    throw Invalid(position - 1);
            }
        }
    }

    private int ParseHex()
    {
        if(position + 4 > text.Length)
        {
            throw Invalid();
        }

        int value = 0;
        for(int i = 0; i < 4; i++)
        {
            char c = text[position++];
            int digit = c switch
            {
                >= '0' and <= '9' => c - '0',
                >= 'a' and <= 'f' => c - 'a' + 10,
                >= 'A' and <= 'F' => c - 'A' + 10,
                _ => throw Invalid(position - 1),
            };
            value = (value * 16) + digit;
        }

        return value;
    }

    // number = [ minus ] int [ frac ] [ exp ]; int = zero / ( digit1-9 *DIGIT )
    private JsonNumber ParseNumber()
    {
        int start = position;
        if(Peek() == '-')
        {
            position++;
        }

        if(Peek() == '0')
        {
            position++;
        }
        else if(Peek() is >= '1' and <= '9')
        {
            SkipDigits();
        }
        else
        {
            throw Invalid();
        }

        if(Peek() == '.')
        {
            position++;
            RequireDigits();
        }

        if(Peek() is 'e' or 'E')
        {
            position++;
            if(Peek() is '+' or '-')
            {
                position++;
            }

            RequireDigits();
        }

        return new JsonNumber(text[start..position]);
    }

    private void RequireDigits()
    {
        if(Peek() is not (>= '0' and <= '9'))
        {
            throw Invalid();
        }

        SkipDigits();
    }

    private void SkipDigits()
    {
        while(Peek() is >= '0' and <= '9')
        {
            position++;
        }
    }

    private void Expect(string literal)
    {
        if(string.CompareOrdinal(text, position, literal, 0, literal.Length) != 0)
        {
            throw Invalid();
        }

        position += literal.Length;
    }

    private void SkipWhitespace()
    {
        while(position < text.Length && text[position] is ' ' or '\t' or '\n' or '\r')
        {
            position++;
        }
    }

    // The character at the position, or '\0' at the end. A real '\0' is never valid where this is checked
    private char Peek() => position < text.Length ? text[position] : '\0';

    private ModuleInfoFormatException Invalid() => Invalid(position);

    private static ModuleInfoFormatException Invalid(int at) => new($"the JSON is not valid at position {at}");
}

/// <summary>
/// Writes JSON without whitespace (Module.Json.spec, "Write rules"). A string escapes only the characters of the
/// table of the write rules.
/// </summary>
internal sealed class JsonWriter
{
    private readonly StringBuilder builder = new();

    // For each open object or array: whether it already has a member, so the next one needs a comma
    private readonly Stack<bool> hasMember = new();

    /// <summary>Starts an object, as a value or as the value of the property that <see cref="Name"/> started.</summary>
    public void StartObject() => Start('{');

    /// <summary>Ends the object.</summary>
    public void EndObject() => End('}');

    /// <summary>Starts an array.</summary>
    public void StartArray() => Start('[');

    /// <summary>Ends the array.</summary>
    public void EndArray() => End(']');

    /// <summary>Writes the name of a property. The value follows.</summary>
    /// <param name="name">The name.</param>
    public void Name(string name)
    {
        Separate();
        WriteString(name);
        builder.Append(':');
        pendingValue = true;
    }

    /// <summary>Writes a string value.</summary>
    /// <param name="value">The value.</param>
    public void String(string value)
    {
        Separate();
        WriteString(value);
    }

    /// <summary>Writes a number value.</summary>
    /// <param name="value">The value.</param>
    public void Number(int value)
    {
        Separate();
        builder.Append(value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Writes a boolean value.</summary>
    /// <param name="value">The value.</param>
    public void Boolean(bool value)
    {
        Separate();
        builder.Append(value ? "true" : "false");
    }

    /// <inheritdoc/>
    public override string ToString() => builder.ToString();

    // A value that follows a name needs no comma
    private bool pendingValue;

    private void Start(char open)
    {
        Separate();
        builder.Append(open);
        hasMember.Push(false);
    }

    private void End(char close)
    {
        hasMember.Pop();
        builder.Append(close);
    }

    private void Separate()
    {
        if(pendingValue)
        {
            pendingValue = false;
            return;
        }

        if(hasMember.Count > 0)
        {
            if(hasMember.Pop())
            {
                builder.Append(',');
            }

            hasMember.Push(true);
        }
    }

    private void WriteString(string value)
    {
        builder.Append('"');
        for(int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            switch(c)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\b':
                    builder.Append("\\b");
                    break;
                case '\f':
                    builder.Append("\\f");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                case < ' ':
                    AppendEscape(c);
                    break;

                // A paired surrogate is written as it is. An unpaired one is escaped: metadata damages it
                case >= (char)0xD800 and <= (char)0xDBFF when i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]):
                    builder.Append(c).Append(value[++i]);
                    break;
                case >= (char)0xD800 and <= (char)0xDFFF:
                    AppendEscape(c);
                    break;
                default:
                    builder.Append(c);
                    break;
            }
        }

        builder.Append('"');
    }

    private void AppendEscape(char c) => builder.Append("\\u").Append(((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture));
}

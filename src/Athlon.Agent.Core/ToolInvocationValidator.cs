using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Athlon.Agent.Core;

public sealed record ToolInvocationError(
    string Code,
    string Path,
    string Expected,
    string Actual,
    string Remediation);

public static class ToolInvocationErrors
{
    public static ToolResult Failure(string summary, ToolInvocationError error) =>
        ToolResult.Failure(summary, JsonElementFormatter.SerializeForDisplay(error, indented: false));
}

public static class ToolInvocationValidator
{
    public static ToolCallArguments Normalize(ToolJsonSchema schema, ToolCallArguments arguments)
    {
        if (arguments.Count == 0)
        {
            return arguments;
        }

        var value = JsonSerializer.SerializeToElement(arguments);
        var normalized = NormalizeNode(schema.ToJsonElement(), value, out var changed);
        return changed && normalized.ValueKind == JsonValueKind.Object
            ? ToolCallArguments.FromJsonElement(normalized)
            : arguments;
    }

    public static ToolInvocationError? Validate(ToolJsonSchema schema, ToolCallArguments arguments)
    {
        var value = JsonSerializer.SerializeToElement(arguments);
        return ValidateNode(schema.ToJsonElement(), value, "$");
    }

    private static JsonElement NormalizeNode(JsonElement schema, JsonElement value, out bool changed)
    {
        changed = false;

        if (value.ValueKind == JsonValueKind.Object)
        {
            return NormalizeObject(schema, value, out changed);
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
            return NormalizeArray(schema, value, out changed);
        }

        if (value.ValueKind == JsonValueKind.String
            && schema.TryGetProperty("type", out var typeElement)
            && typeElement.ValueKind == JsonValueKind.String)
        {
            var raw = value.GetString();
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var trimmed = raw.Trim();
                switch (typeElement.GetString())
                {
                    case "integer":
                        if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intVal))
                        {
                            changed = true;
                            return JsonSerializer.SerializeToElement(intVal);
                        }
                        break;
                    case "number":
                        if (decimal.TryParse(trimmed, NumberStyles.Number, CultureInfo.InvariantCulture, out var numVal))
                        {
                            changed = true;
                            return JsonSerializer.SerializeToElement(numVal);
                        }
                        break;
                    case "boolean":
                        if (bool.TryParse(trimmed, out var boolVal))
                        {
                            changed = true;
                            return JsonSerializer.SerializeToElement(boolVal);
                        }
                        break;
                }
            }
        }

        return value;
    }

    private static JsonElement NormalizeObject(JsonElement schema, JsonElement value, out bool changed)
    {
        changed = false;
        var required = new HashSet<string>(StringComparer.Ordinal);
        if (schema.TryGetProperty("required", out var reqElement) && reqElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in reqElement.EnumerateArray())
            {
                var name = item.GetString();
                if (!string.IsNullOrWhiteSpace(name))
                {
                    required.Add(name);
                }
            }
        }

        var hasProperties = schema.TryGetProperty("properties", out var properties)
                            && properties.ValueKind == JsonValueKind.Object;

        var entries = new List<KeyValuePair<string, JsonElement>>();
        foreach (var property in value.EnumerateObject())
        {
            if (hasProperties && properties.TryGetProperty(property.Name, out var propertySchema))
            {
                if (property.Value.ValueKind == JsonValueKind.Null
                    && !required.Contains(property.Name)
                    && !DeclaresNullType(propertySchema))
                {
                    changed = true;
                    continue;
                }

                var normalizedProp = NormalizeNode(propertySchema, property.Value, out var propChanged);
                if (propChanged)
                {
                    changed = true;
                }

                entries.Add(new KeyValuePair<string, JsonElement>(property.Name, normalizedProp));
            }
            else
            {
                entries.Add(new KeyValuePair<string, JsonElement>(property.Name, property.Value));
            }
        }

        if (!changed)
        {
            return value;
        }

        var dict = new Dictionary<string, JsonElement>(entries.Count, StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            dict[entry.Key] = entry.Value;
        }

        return JsonSerializer.SerializeToElement(dict);
    }

    private static JsonElement NormalizeArray(JsonElement schema, JsonElement value, out bool changed)
    {
        changed = false;
        if (!schema.TryGetProperty("items", out var itemSchema) || itemSchema.ValueKind != JsonValueKind.Object)
        {
            return value;
        }

        var list = new List<JsonElement>(value.GetArrayLength());
        foreach (var item in value.EnumerateArray())
        {
            var normalizedItem = NormalizeNode(itemSchema, item, out var itemChanged);
            if (itemChanged)
            {
                changed = true;
            }

            list.Add(normalizedItem);
        }

        return changed ? JsonSerializer.SerializeToElement(list) : value;
    }

    private static bool DeclaresNullType(JsonElement propertySchema) =>
        propertySchema.TryGetProperty("type", out var typeElement)
        && typeElement.ValueKind == JsonValueKind.String
        && string.Equals(typeElement.GetString(), "null", StringComparison.Ordinal);

    private static ToolInvocationError? ValidateNode(JsonElement schema, JsonElement value, string path)
    {
        if (schema.TryGetProperty("type", out var type)
            && type.ValueKind == JsonValueKind.String
            && !MatchesType(type.GetString(), value))
        {
            return Error(
                "schema.type_mismatch",
                path,
                type.GetString() ?? "declared JSON type",
                Describe(value),
                TypeMismatchRemediation(path, type.GetString()));
        }

        if (schema.TryGetProperty("enum", out var enumValues)
            && enumValues.ValueKind == JsonValueKind.Array
            && !enumValues.EnumerateArray().Any(candidate => JsonElement.DeepEquals(candidate, value)))
        {
            return Error(
                "schema.enum",
                path,
                enumValues.GetRawText(),
                value.GetRawText(),
                EnumRemediation(path, enumValues));
        }

        if (value.ValueKind == JsonValueKind.Object)
        {
            var objectError = ValidateObject(schema, value, path);
            if (objectError is not null)
            {
                return objectError;
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            var arrayError = ValidateArray(schema, value, path);
            if (arrayError is not null)
            {
                return arrayError;
            }
        }
        else if (value.ValueKind == JsonValueKind.String)
        {
            var stringError = ValidateString(schema, value.GetString() ?? string.Empty, path);
            if (stringError is not null)
            {
                return stringError;
            }
        }
        else if (value.ValueKind == JsonValueKind.Number)
        {
            var numberError = ValidateNumber(schema, value, path);
            if (numberError is not null)
            {
                return numberError;
            }
        }

        return null;
    }

    private static ToolInvocationError? ValidateObject(JsonElement schema, JsonElement value, string path)
    {
        if (schema.TryGetProperty("required", out var required)
            && required.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in required.EnumerateArray())
            {
                var name = item.GetString();
                if (!string.IsNullOrWhiteSpace(name) && !value.TryGetProperty(name, out _))
                {
                    return Error(
                        "schema.required",
                        PropertyPath(path, name),
                        "required property",
                        "missing",
                        $"Add the required `{name}` argument.");
                }
            }
        }

        var hasProperties = schema.TryGetProperty("properties", out var properties)
                            && properties.ValueKind == JsonValueKind.Object;
        var allowsAdditional = !schema.TryGetProperty("additionalProperties", out var additional)
                               || additional.ValueKind != JsonValueKind.False;

        foreach (var property in value.EnumerateObject())
        {
            if (hasProperties && properties.TryGetProperty(property.Name, out var propertySchema))
            {
                var error = ValidateNode(propertySchema, property.Value, PropertyPath(path, property.Name));
                if (error is not null)
                {
                    return error;
                }
            }
            else if (!allowsAdditional)
            {
                var allowedNames = hasProperties
                    ? properties.EnumerateObject().Select(static p => p.Name).ToArray()
                    : Array.Empty<string>();
                return Error(
                    "schema.additional_property",
                    PropertyPath(path, property.Name),
                    allowedNames.Length == 0
                        ? "no additional properties"
                        : $"one of: {string.Join(", ", allowedNames)}",
                    property.Value.GetRawText(),
                    AdditionalPropertyRemediation(property.Name, allowedNames));
            }
        }

        return null;
    }

    private static ToolInvocationError? ValidateArray(JsonElement schema, JsonElement value, string path)
    {
        var length = value.GetArrayLength();
        if (TryGetInt(schema, "minItems", out var minItems) && length < minItems)
        {
            return RangeError("schema.min_items", path, $"at least {minItems} item(s)", length);
        }

        if (TryGetInt(schema, "maxItems", out var maxItems) && length > maxItems)
        {
            return RangeError("schema.max_items", path, $"at most {maxItems} item(s)", length);
        }

        if (schema.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Object)
        {
            var index = 0;
            foreach (var item in value.EnumerateArray())
            {
                var error = ValidateNode(items, item, $"{path}[{index}]");
                if (error is not null)
                {
                    return error;
                }

                index++;
            }
        }

        return null;
    }

    private static ToolInvocationError? ValidateString(JsonElement schema, string value, string path)
    {
        if (TryGetInt(schema, "minLength", out var minLength) && value.Length < minLength)
        {
            return RangeError("schema.min_length", path, $"at least {minLength} character(s)", value.Length);
        }

        if (TryGetInt(schema, "maxLength", out var maxLength) && value.Length > maxLength)
        {
            return RangeError("schema.max_length", path, $"at most {maxLength} character(s)", value.Length);
        }

        if (schema.TryGetProperty("pattern", out var patternElement)
            && patternElement.ValueKind == JsonValueKind.String)
        {
            var pattern = patternElement.GetString() ?? string.Empty;
            try
            {
                if (!Regex.IsMatch(value, pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
                {
                    return Error(
                        "schema.pattern",
                        path,
                        $"string matching /{pattern}/",
                        JsonSerializer.Serialize(value),
                        "Change the value so it matches the required pattern.");
                }
            }
            catch (ArgumentException)
            {
                return Error(
                    "schema.invalid_pattern",
                    path,
                    "valid schema regex",
                    pattern,
                    "Fix the tool schema pattern before invoking the tool.");
            }
        }

        return null;
    }

    private static ToolInvocationError? ValidateNumber(JsonElement schema, JsonElement value, string path)
    {
        if (!value.TryGetDecimal(out var number))
        {
            return null;
        }

        if (TryGetDecimal(schema, "minimum", out var minimum) && number < minimum)
        {
            return RangeError("schema.minimum", path, $">= {minimum}", number);
        }

        if (TryGetDecimal(schema, "maximum", out var maximum) && number > maximum)
        {
            return RangeError("schema.maximum", path, $"<= {maximum}", number);
        }

        return null;
    }

    private static bool MatchesType(string? type, JsonElement value) => type switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "integer" => value.ValueKind == JsonValueKind.Number
                     && value.TryGetDecimal(out var number)
                     && decimal.Truncate(number) == number,
        "number" => value.ValueKind == JsonValueKind.Number,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "null" => value.ValueKind == JsonValueKind.Null,
        _ => true
    };

    private static bool TryGetInt(JsonElement schema, string name, out int value)
    {
        value = default;
        return schema.TryGetProperty(name, out var element) && element.TryGetInt32(out value);
    }

    private static bool TryGetDecimal(JsonElement schema, string name, out decimal value)
    {
        value = default;
        return schema.TryGetProperty(name, out var element) && element.TryGetDecimal(out value);
    }

    private static ToolInvocationError RangeError(string code, string path, string expected, object actual) =>
        Error(code, path, expected, Convert.ToString(actual, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            "Adjust the value to satisfy the documented range.");

    private static ToolInvocationError Error(
        string code,
        string path,
        string expected,
        string actual,
        string remediation) =>
        new(code, path, expected, actual, remediation);

    private static string PropertyPath(string path, string property) =>
        property.All(character => char.IsLetterOrDigit(character) || character == '_')
            ? $"{path}.{property}"
            : $"{path}[{JsonSerializer.Serialize(property)}]";

    private static string TypeMismatchRemediation(string path, string? expectedType)
    {
        var name = PropertyNameFromPath(path);
        return expectedType switch
        {
            "integer" => $"Pass an integer for {name}, e.g. \"{name}\": 1. Got a non-integer value instead.",
            "number" => $"Pass a number for {name}, e.g. \"{name}\": 1.5. Got a non-number value instead.",
            "boolean" => $"Pass a boolean for {name}, e.g. \"{name}\": true. Got a non-boolean value instead.",
            "string" => $"Pass a string for {name}, e.g. \"{name}\": \"src/foo.cs\". Got a non-string value instead.",
            "array" => $"Pass a JSON array for {name}, e.g. \"{name}\": []. Got a non-array value instead.",
            "object" => $"Pass a JSON object for {name}, e.g. \"{name}\": {{}}. Got a non-object value instead.",
            _ => $"Pass a value whose JSON type matches the schema for {name} (expected {expectedType ?? "declared type"})."
        };
    }

    private static string EnumRemediation(string path, JsonElement enumValues)
    {
        var name = PropertyNameFromPath(path);
        var options = enumValues.EnumerateArray()
            .Take(8)
            .Select(static item => item.GetRawText())
            .ToArray();
        var listed = string.Join(", ", options);
        var suffix = enumValues.GetArrayLength() > 8 ? ", ..." : string.Empty;
        return $"Use one of the allowed values for {name}: {listed}{suffix}.";
    }

    private static string PropertyNameFromPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path == "$")
        {
            return "argument";
        }

        var leaf = path;
        var dot = path.LastIndexOf('.');
        if (dot >= 0 && dot < path.Length - 1)
        {
            leaf = path[(dot + 1)..];
        }

        var bracket = leaf.IndexOf('[');
        if (bracket >= 0)
        {
            leaf = bracket == 0 ? "argument" : leaf[..bracket];
        }

        return string.IsNullOrWhiteSpace(leaf) ? "argument" : leaf;
    }

    private static string AdditionalPropertyRemediation(string unknownName, string[] allowedNames)
    {
        if (allowedNames.Length == 0)
        {
            return $"Remove the unsupported `{unknownName}` argument; this tool takes no arguments.";
        }

        var suggestions = SuggestClosestNames(unknownName, allowedNames, maxSuggestions: 1);
        var listed = string.Join(", ", allowedNames);
        return suggestions.Count > 0
            ? $"Remove the unsupported `{unknownName}` argument. Did you mean `{suggestions[0]}`? Allowed arguments: {listed}."
            : $"Remove the unsupported `{unknownName}` argument. Allowed arguments: {listed}.";
    }

    internal static IReadOnlyList<string> SuggestClosestNames(
        string input,
        IEnumerable<string> candidates,
        int maxSuggestions = 3)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return Array.Empty<string>();
        }

        var normalizedInput = NormalizeIdentifier(input);
        var inputTokens = SplitIdentifierTokens(input);
        var scored = new List<(string Candidate, int Score)>();
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            var normalizedCandidate = NormalizeIdentifier(candidate);
            var distance = LevenshteinDistance(normalizedInput, normalizedCandidate);
            var maxAllowed = Math.Max(2, Math.Max(normalizedInput.Length, normalizedCandidate.Length) / 2);
            var candidateTokens = SplitIdentifierTokens(candidate);
            var sharedTokens = inputTokens.Count > 0 && candidateTokens.Count > 0
                ? inputTokens.Intersect(candidateTokens, StringComparer.Ordinal).Count()
                : 0;
            var hasStrongTokenOverlap = sharedTokens > 0
                && sharedTokens * 2 >= Math.Max(inputTokens.Count, candidateTokens.Count);

            if (distance <= maxAllowed
                || normalizedCandidate.Contains(normalizedInput, StringComparison.Ordinal)
                || normalizedInput.Contains(normalizedCandidate, StringComparison.Ordinal)
                || hasStrongTokenOverlap)
            {
                var score = hasStrongTokenOverlap ? Math.Min(distance, Math.Max(inputTokens.Count, candidateTokens.Count) - sharedTokens) : distance;
                scored.Add((candidate, score));
            }
        }

        return scored
            .OrderBy(static item => item.Score)
            .ThenBy(static item => item.Candidate, StringComparer.OrdinalIgnoreCase)
            .Take(maxSuggestions)
            .Select(static item => item.Candidate)
            .ToArray();
    }

    private static HashSet<string> SplitIdentifierTokens(string value)
    {
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        var start = -1;
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (!char.IsLetterOrDigit(ch))
            {
                if (start >= 0)
                {
                    tokens.Add(value[start..i].ToLowerInvariant());
                    start = -1;
                }
                continue;
            }

            if (start < 0)
            {
                start = i;
            }
            else if (char.IsUpper(ch) && i > start && char.IsLower(value[i - 1]))
            {
                tokens.Add(value[start..i].ToLowerInvariant());
                start = i;
            }
        }

        if (start >= 0)
        {
            tokens.Add(value[start..].ToLowerInvariant());
        }

        return tokens;
    }

    private static string NormalizeIdentifier(string value)
    {
        var chars = new char[value.Length];
        var len = 0;
        foreach (var ch in value)
        {
            if (char.IsLetterOrDigit(ch))
            {
                chars[len++] = char.ToLowerInvariant(ch);
            }
        }

        return new string(chars, 0, len);
    }

    private static int LevenshteinDistance(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;

        var prev = new int[b.Length + 1];
        var curr = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;

        for (var i = 1; i <= a.Length; i++)
        {
            curr[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(
                    Math.Min(curr[j - 1] + 1, prev[j] + 1),
                    prev[j - 1] + cost);
            }

            (prev, curr) = (curr, prev);
        }

        return prev[b.Length];
    }

    private static string Describe(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True or JsonValueKind.False => "boolean",
        JsonValueKind.Number => "number",
        JsonValueKind.String => "string",
        JsonValueKind.Object => "object",
        JsonValueKind.Array => "array",
        JsonValueKind.Null => "null",
        _ => value.ValueKind.ToString()
    };
}

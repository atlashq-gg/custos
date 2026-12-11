using System.Text.Encodings.Web;
using System.Text.Json;

namespace Optio.Harness;

/// <summary>The JSON of the output of an internal tool. The output is text for the model, not
/// HTML: a character such as <c>+</c> or <c>&lt;</c> stays as it is.</summary>
internal static class ToolJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static JsonElement Schema(string json) => JsonDocument.Parse(json).RootElement;

    /// <summary>The text value of an argument, or null.</summary>
    public static string? Text(IReadOnlyDictionary<string, JsonElement> arguments, string name) =>
        arguments.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>The boolean value of an argument, or null.</summary>
    public static bool? Boolean(IReadOnlyDictionary<string, JsonElement> arguments, string name) =>
        arguments.TryGetValue(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null,
            }
            : null;

    /// <summary>The whole number of an argument, or null.</summary>
    public static int? Integer(IReadOnlyDictionary<string, JsonElement> arguments, string name) =>
        arguments.TryGetValue(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var number)
            ? number
            : null;
}

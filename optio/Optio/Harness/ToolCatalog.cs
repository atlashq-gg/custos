using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Optio.Harness;

/// <summary>The card and the tools of a service, as the service gave them at
/// <paramref name="Made"/>.</summary>
internal sealed record Catalog(
    string Title,
    string? Card,
    IReadOnlyList<CatalogTool> Tools,
    DateTimeOffset Made
);

internal sealed record CatalogTool(
    string Name,
    string Title,
    string Description,
    JsonElement Schema,
    bool ReadOnly
);

/// <summary>The route of a tool name of the model to its service. A write tool has
/// <paramref name="Shown"/>, its text arguments with no <c>_id</c> at the end, and
/// <paramref name="Confirm"/> when it has the boolean argument <c>confirm</c>.</summary>
internal sealed record ToolRoute(
    string Service,
    CatalogTool Tool,
    string Status,
    bool HasGuild,
    bool Write,
    bool Confirm,
    string[] Shown
);

/// <summary>
/// The tools of a catalog as the model gets them, for the MCP services and for the internal tools
/// of Optio. Each name is <c>{service}_{tool}</c>, without the hidden tools. A tool that is not
/// read-only is a write tool, and only a service that can write gives its write tools. The model
/// does not see the arguments that code sets: <c>guild_id</c>, and <c>confirm</c> of a write tool.
/// A write tool gets the argument <see cref="Questions.TextArgument"/>. The query and the
/// evaluation set use the same tools.
/// </summary>
internal static class ToolCatalog
{
    public const string GuildArgument = "guild_id";
    public const string ConfirmArgument = "confirm";

    public static IEnumerable<(ModelTool Tool, ToolRoute Route)> Tools(
        string service,
        bool canWrite,
        Catalog catalog,
        IReadOnlyCollection<string> hidden
    )
    {
        foreach (var tool in catalog.Tools)
        {
            var name = $"{service}_{tool.Name}";
            var write = !tool.ReadOnly;
            if (hidden.Contains(name) || (write && !canWrite))
                continue;
            var properties = tool.Schema.TryGetProperty("properties", out var p)
                ? p.EnumerateObject().ToList()
                : [];
            var confirm =
                write
                && properties.Any(a => a.Name == ConfirmArgument && HasType(a.Value, "boolean"));
            string[] codeSet = confirm ? [GuildArgument, ConfirmArgument] : [GuildArgument];
            var status = $"{catalog.Title}: {tool.Title}";
            var route = new ToolRoute(
                service,
                tool,
                status,
                properties.Any(a => a.Name == GuildArgument),
                write,
                confirm,
                [
                    .. properties
                        .Where(a =>
                            write
                            && !a.Name.EndsWith("_id", StringComparison.Ordinal)
                            && !codeSet.Contains(a.Name)
                            && HasType(a.Value, "string")
                        )
                        .Select(a => a.Name),
                ]
            );
            var schema = Without(tool.Schema, codeSet);
            yield return (
                new ModelTool(
                    name,
                    status,
                    tool.Description,
                    write ? Questions.WithTextArgument(schema) : schema,
                    write
                ),
                route
            );
        }
    }

    /// <summary>
    /// The write call of a call of the model to the write tool of <paramref name="route"/>: the
    /// name of the tool at its service, and the arguments without the question of the model, with
    /// the guild and <c>confirm</c> true when the tool has them. It also holds the text values for
    /// the question, and the IDs of the arguments at any depth (<see cref="Ids"/>).
    /// </summary>
    public static WriteCall AsWrite(ToolRoute route, ToolCall call, ulong guild)
    {
        var arguments = call.Arguments.ToDictionary();
        arguments.Remove(Questions.TextArgument);
        if (route.HasGuild)
        {
            arguments[GuildArgument] = JsonSerializer.SerializeToElement(
                guild.ToString(CultureInfo.InvariantCulture)
            );
        }
        if (route.Confirm)
            arguments[ConfirmArgument] = JsonSerializer.SerializeToElement(true);
        return new WriteCall(
            route.Service,
            route.Tool.Title,
            route.Status,
            call with
            {
                Name = route.Tool.Name,
                Arguments = arguments,
            },
            [.. route.Shown.Select(name => Value(arguments, name))],
            [.. arguments.Where(a => a.Key != GuildArgument).SelectMany(a => Ids(a.Key, a.Value))]
        );
    }

    /// <summary>The IDs in an argument, at any depth: the text of a property whose name ends in
    /// <c>_id</c>, and each text item of a property whose name ends in <c>_ids</c>.</summary>
    private static IEnumerable<string> Ids(string name, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String when name.EndsWith("_id", StringComparison.Ordinal):
                yield return value.GetString()!;
                break;
            case JsonValueKind.Array:
                var ids = name.EndsWith("_ids", StringComparison.Ordinal);
                foreach (var item in value.EnumerateArray())
                {
                    if (ids && item.ValueKind == JsonValueKind.String)
                        yield return item.GetString()!;
                    else
                        foreach (var id in Ids("", item))
                            yield return id;
                }
                break;
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject())
                foreach (var id in Ids(property.Name, property.Value))
                    yield return id;
                break;
        }
    }

    /// <summary>The names of the tools of <paramref name="next"/> that
    /// <paramref name="earlier"/> did not have.</summary>
    public static IEnumerable<string> NewTools(Catalog earlier, Catalog next) =>
        next.Tools.Select(t => t.Name).Except(earlier.Tools.Select(t => t.Name));

    /// <summary>The value of an argument as text, or null when the call has no value.</summary>
    private static string? Value(Dictionary<string, JsonElement> arguments, string name) =>
        arguments.TryGetValue(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Null => null,
                _ => value.GetRawText(),
            }
            : null;

    /// <summary>The JSON Schema of a tool without the arguments that code sets.</summary>
    private static JsonElement Without(JsonElement schema, IReadOnlyCollection<string> names)
    {
        var node = JsonNode.Parse(schema.GetRawText())!.AsObject();
        if (node["properties"] is JsonObject properties)
        {
            foreach (var name in names)
                properties.Remove(name);
        }
        if (node["required"] is JsonArray required)
        {
            foreach (
                var item in required.Where(r => names.Contains(r?.GetValue<string>())).ToList()
            )
                required.Remove(item);
        }
        return JsonSerializer.SerializeToElement(node);
    }

    /// <summary>True when the JSON Schema of an argument allows the type.</summary>
    private static bool HasType(JsonElement schema, string type) =>
        schema.TryGetProperty("type", out var t)
        && (
            t.ValueKind == JsonValueKind.String
                ? t.GetString() == type
                : t.ValueKind == JsonValueKind.Array
                    && t.EnumerateArray().Any(i => i.GetString() == type)
        );
}

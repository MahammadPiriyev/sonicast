using System.Text.Json;
using System.Text.Json.Serialization;
using Sonicast.Audio.Windows;

namespace Sonicast.Cli;

internal static class Output
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public static void WriteJson<T>(T value) => Console.WriteLine(JsonSerializer.Serialize(value, Json));

    public static string JsonInline<T>(T value) => JsonSerializer.Serialize(value, Inline);

    private static readonly JsonSerializerOptions Inline = new(Json) { WriteIndented = false };

    public static string Flags(WindowsEndpointInfo e)
    {
        var parts = new List<string>(3);
        if (e.IsDefaultConsole)
        {
            parts.Add("C");
        }

        if (e.IsDefaultMultimedia)
        {
            parts.Add("M");
        }

        if (e.IsDefaultCommunications)
        {
            parts.Add("Comm");
        }

        return parts.Count == 0 ? "-" : string.Join('/', parts);
    }

    public static string Truncate(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}

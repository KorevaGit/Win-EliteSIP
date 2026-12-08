using System.Text.Json.Serialization;

namespace EliteSIP.PanelLink;

public sealed record DesktopPolicy(
    [property: JsonPropertyName("audioBackend")] string? AudioBackend,
    [property: JsonPropertyName("wallpaper")] string? Wallpaper,
    [property: JsonPropertyName("audioAssignmentId")] string? AudioAssignmentId = null,
    [property: JsonPropertyName("rendering")] string? Rendering = null,
    [property: JsonPropertyName("renderingAssignmentId")] string? RenderingAssignmentId = null)
{
    public static string? ValidRendering(string? value) => value is "auto" or "hardware" or "software" ? value : null;

    public static string? ValidBackend(string? value) => value is "wasapi" or "wmme" ? value : null;

    public const string RemoveWallpaper = "remove";

    public static string? ValidWallpaper(string? value) => value == RemoveWallpaper ? value :
        value?.Length == 64 && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') ? value : null;
}

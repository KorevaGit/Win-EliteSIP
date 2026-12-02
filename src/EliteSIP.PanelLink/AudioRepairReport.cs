namespace EliteSIP.PanelLink;

public sealed record AudioRepairReport(DateTimeOffset Started, string Status, string[] Devices)
{
    public const string FileName = "audio-repair-result.json";
}

namespace EliteSIP.PanelLink;

public sealed record SleepPolicy(string Mode, TimeOnly? Start = null, TimeOnly? End = null)
{
    public bool IsValid => Mode switch
    {
        "default" or "always" or "registered" => Start is null && End is null,
        "work_hours" => Start is not null && End is not null && Start != End,
        _ => false,
    };

    public bool ShouldHold(bool offlineByChoice, bool registered, TimeOnly localTime) => Mode switch
    {
        "always" => true,
        "registered" => registered && !offlineByChoice,
        "work_hours" when Start is { } start && End is { } end => localTime.IsBetween(start, end),
        _ => !offlineByChoice,
    };
}

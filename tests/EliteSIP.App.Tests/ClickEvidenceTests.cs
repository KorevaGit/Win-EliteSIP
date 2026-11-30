using System.Text.Json;
using EliteSIP.App.Incoming;
using EliteSIP.App.Settings;
using EliteSIP.CallGuard;

namespace EliteSIP.App.Tests;

public sealed class ClickEvidenceTests
{
    // Negative monitor coordinates, long hold and wrapping native tick counter.
    private static readonly ButtonGesture Gesture = new(
        new(uint.MaxValue - 3000, new(-930, 250)), new(7000, new(-928, 255)));

    [Theory]
    [InlineData(false, false, GuardInputSource.Mouse)]
    [InlineData(true, false, GuardInputSource.Synthetic)]
    [InlineData(false, true, GuardInputSource.Synthetic)]
    public void Both_edges_are_required_and_consumed(bool downInjected, bool upInjected, GuardInputSource expected)
    {
        var evidence = new ClickEvidence();
        evidence.Press(Gesture.Down, downInjected);
        evidence.Release(Gesture.Up, upInjected);
        Assert.Equal(expected, evidence.Consume(Gesture));
        Assert.Equal(GuardInputSource.Unavailable, evidence.Consume(Gesture));
    }

    [Fact]
    public void Missing_or_mismatched_button_evidence_never_authorizes_an_attempt()
    {
        var evidence = new ClickEvidence();
        foreach (var candidate in new ButtonGesture?[]
        {
            null,
            Gesture with { Down = Gesture.Down with { Time = 1 } },
            Gesture with { Down = Gesture.Down with { Point = Gesture.Up.Point } },
            Gesture with { Up = Gesture.Up with { Time = 1 } },
            Gesture with { Up = Gesture.Up with { Point = Gesture.Down.Point } },
        })
        {
            evidence.Press(Gesture.Down, false);
            evidence.Release(Gesture.Up, false);
            Assert.Equal(GuardInputSource.Unavailable, evidence.Consume(candidate));
            Assert.Equal(GuardInputSource.Unavailable, evidence.Consume(Gesture));
        }
        evidence.Press(Gesture.Down, false);
        Assert.Equal(GuardInputSource.Unavailable, evidence.Consume(Gesture));
        evidence.Release(Gesture.Up, false);
        Assert.Equal(GuardInputSource.Unavailable, evidence.Consume(Gesture));
    }

    [Fact]
    public void Legacy_settings_cannot_downgrade_source_check()
    {
        var settings = JsonSerializer.Deserialize<IncomingCallSettings>(
            """{"RejectsSyntheticEvents":false,"RequiresCursorMovement":false}""")!;
        var guard = new CallGuardSession(settings.ToPolicy(), TimeSpan.Zero, new(1));
        Assert.Equal(CallGuardRejection.Synthetic,
            guard.Evaluate(new(guard.Challenge.Answer, GuardInputSource.Synthetic, TimeSpan.Zero)).Rejection);
    }
}

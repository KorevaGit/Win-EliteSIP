using EliteSIP.App.Shell;

namespace EliteSIP.App.Tests;

public sealed class CallGuardProcessMonitorTests
{
    [Theory]
    [InlineData("OPAutoClicker", true)]
    [InlineData("gs auto clicker", true)]
    [InlineData("powershell", false)]
    [InlineData("MacroKeyboard", false)]
    [InlineData("TeamViewer", false)]
    [InlineData("AutoClicker Notes", false)]
    public void ProcessRulesUseExactNames(string name, bool expected) =>
        Assert.Equal(expected, CallGuardProcessMonitor.MatchesName(name));
}

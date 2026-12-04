namespace EliteSIP.Audio.Tests;

public sealed class AudioOperationTraceTests
{
    [Fact]
    public async Task SlowOperationReportsStageBeforeWorkerReturns()
    {
        var waiting = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var logs = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var trace = new AudioOperationTrace(message =>
        {
            logs.Enqueue(message);
            if (message.Contains("ожидание", StringComparison.Ordinal)) { waiting.TrySetResult(message); }
        }, "Build", "выбор выхода");
        using (trace)
        {
            trace.Stage = "Initialize выхода";
            string message = await waiting.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Contains("Initialize выхода", message, StringComparison.Ordinal);
        }
        Assert.Contains(logs, message => message.Contains("выход из операции", StringComparison.Ordinal));
    }

    [Fact]
    public void FastOperationDoesNotWriteToCallLog()
    {
        var logs = new List<string>();
        using (var trace = new AudioOperationTrace(logs.Add, "Build", "выбор выхода"))
        {
            trace.Stage = "Start выхода";
        }
        Assert.Empty(logs);
    }
}

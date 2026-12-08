namespace EliteSIP.Audio.Tests;

/// <summary>
/// Сигнал «идёт звонок» для фильтра EliteMic на той же гарнитуре.
/// </summary>
public sealed class EliteMicCallSignalTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "elitemic-calls-" + Guid.NewGuid().ToString("N"));

    public EliteMicCallSignalTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string Prepared()
    {
        // Так файл оставляет EliteMic: «EMCL», версия 1, срок 0.
        string path = Path.Combine(_directory, "calls");
        byte[] bytes = new byte[16];
        "EMCL"u8.CopyTo(bytes);
        BitConverter.GetBytes(1).CopyTo(bytes, 4);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static long Deadline(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        byte[] bytes = new byte[16];
        stream.ReadExactly(bytes);
        return BitConverter.ToInt64(bytes, 8);
    }

    [Fact]
    public void Звонок_продлевает_срок_последняя_линия_его_снимает()
    {
        string path = Prepared();
        var signal = new EliteMicCallSignal(path, TimeProvider.System);
        object first = new();
        object second = new();
        long before = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        signal.Hold(first);
        signal.Hold(second);
        Assert.InRange(Deadline(path), before + EliteMicCallSignal.HoldMilliseconds, before + EliteMicCallSignal.HoldMilliseconds + 5000);

        signal.Release(first);
        Assert.NotEqual(0, Deadline(path));

        signal.Release(second);
        Assert.Equal(0, Deadline(path));
    }

    [Fact]
    public void Без_EliteMic_файл_не_создаётся()
    {
        string path = Path.Combine(_directory, "calls");
        var signal = new EliteMicCallSignal(path, TimeProvider.System);
        object holder = new();

        signal.Hold(holder);
        signal.Release(holder);

        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Чужой_файл_не_трогается()
    {
        string path = Path.Combine(_directory, "calls");
        File.WriteAllBytes(path, new byte[16]);
        var signal = new EliteMicCallSignal(path, TimeProvider.System);
        object holder = new();

        signal.Hold(holder);

        Assert.Equal(0, Deadline(path));
        signal.Release(holder);
    }
}

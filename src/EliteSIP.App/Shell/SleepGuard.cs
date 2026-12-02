using System.Runtime.InteropServices;

namespace EliteSIP.App.Shell;

/// <summary>
/// Не даёт Windows усыпить машину по бездействию, пока оператор на линии.
/// </summary>
///
/// <remarks>
/// После сна USB-гарнитуры у колл-центра просыпаются с немым микрофоном:
/// поток открывается, но ни одного кадра не отдаёт, и лечит только
/// переподключение (RDHM90J, 1 и 2 декабря 2026). Запрет снимает только
/// автоматический сон: ручной из «Пуска», кнопка питания и крышка работают,
/// монитор гаснет как обычно. Держится, пока жив процесс: при выходе или
/// падении Windows снимает его сама.
/// </remarks>
internal sealed class SleepGuard : IDisposable
{
    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;

    private readonly Func<uint, uint> _setState;
    private readonly Action<string> _log;
    private bool _held;

    public SleepGuard(Action<string> log)
        : this(SetThreadExecutionState, log)
    {
    }

    internal SleepGuard(Func<uint, uint> setState, Action<string> log)
    {
        _setState = setState;
        _log = log;
    }

    public bool IsHeld => _held;

    /// <summary>Зовётся с потока интерфейса: запрет привязан к потоку.</summary>
    public void Update(bool hold)
    {
        if (hold == _held)
        {
            return;
        }

        if (_setState(hold ? EsContinuous | EsSystemRequired : EsContinuous) == 0)
        {
            _log(hold ? "сон: запретить автоматический не удалось" : "сон: снять запрет не удалось");
            return;
        }

        _held = hold;
        _log(hold ? "сон: автоматический запрещён, пока оператор на линии" : "сон: автоматический снова разрешён");
    }

    public void Dispose() => Update(false);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
}

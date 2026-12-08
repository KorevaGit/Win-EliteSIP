using System.IO.MemoryMappedFiles;

namespace EliteSIP.Audio;

/// <summary>
/// Сигнал «идёт звонок» для EliteMic — шумодава речевого тренажёра, который
/// стоит фильтром (APO) на той же гарнитуре.
/// </summary>
///
/// <remarks>
/// <para>
/// Зачем: фильтр EliteMic сидит на самом микрофоне, и без сигнала звонок
/// EliteSIP шёл бы через него — двойной шумодав поверх нашего, а гейт
/// EliteMic срезает первые слоги. Пока сигнал включён, EliteMic пропускает
/// микрофон без обработки.
/// </para>
/// <para>
/// Файл <c>%ProgramData%\EliteMic\calls</c> создаёт установщик EliteMic;
/// нет файла — нет EliteMic, и делать ничего не нужно. Формат (16 байт,
/// little endian): «EMCL», версия 1, затем срок в мс Unix, до которого звонок
/// считается идущим. Срок продлевается раз в секунду на три секунды вперёд,
/// поэтому упавший посреди звонка клиент отпускает фильтр сам. Ошибка здесь
/// стоит только обработки EliteMic, а не звонка: исключения не выходят.
/// </para>
/// </remarks>
internal sealed class EliteMicCallSignal
{
    internal const long HoldMilliseconds = 3000;

    private const int Size = 16;
    private const int DeadlineOffset = 8;
    private const int Magic = 0x4C434D45; // "EMCL"
    private const int Version = 1;

    private static readonly TimeSpan Period = TimeSpan.FromSeconds(1);

    internal static EliteMicCallSignal Shared { get; } = new(DefaultPath(), TimeProvider.System);

    private readonly string _path;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private readonly HashSet<object> _holders = [];
    private MemoryMappedFile? _file;
    private MemoryMappedViewAccessor? _view;
    private ITimer? _timer;

    internal EliteMicCallSignal(string path, TimeProvider time)
    {
        _path = path;
        _time = time;
    }

    internal static string DefaultPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "EliteMic", "calls");

    /// <summary>Линия забрала микрофон.</summary>
    internal void Hold(object holder)
    {
        lock (_gate)
        {
            if (!_holders.Add(holder) || _holders.Count > 1)
            {
                return;
            }

            if (Open())
            {
                Beat();
                _timer = _time.CreateTimer(_ => Beat(), null, Period, Period);
            }
        }
    }

    /// <summary>Линия отпустила микрофон; последняя выключает сигнал.</summary>
    internal void Release(object holder)
    {
        lock (_gate)
        {
            if (!_holders.Remove(holder) || _holders.Count > 0)
            {
                return;
            }

            _timer?.Dispose();
            _timer = null;
            Write(0);
            _view?.Dispose();
            _file?.Dispose();
            _view = null;
            _file = null;
        }
    }

    private bool Open()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return false;
            }

            var stream = new FileStream(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length < Size)
            {
                stream.Dispose();
                return false;
            }

            _file = MemoryMappedFile.CreateFromFile(stream, null, 0, MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: false);
            _view = _file.CreateViewAccessor(0, Size);
            if (_view.ReadInt32(0) == Magic && _view.ReadInt32(4) == Version)
            {
                return true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        _view?.Dispose();
        _file?.Dispose();
        _view = null;
        _file = null;
        return false;
    }

    private void Beat()
    {
        lock (_gate)
        {
            if (_holders.Count > 0)
            {
                Write(_time.GetUtcNow().ToUnixTimeMilliseconds() + HoldMilliseconds);
            }
        }
    }

    private void Write(long deadline)
    {
        try
        {
            // Выровненная восьмибайтовая запись на x64 атомарна: фильтр не
            // увидит половину срока.
            _view?.Write(DeadlineOffset, deadline);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
        }
    }
}

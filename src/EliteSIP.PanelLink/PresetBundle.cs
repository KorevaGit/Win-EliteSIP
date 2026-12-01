using System.Text.Json;
using System.Text.Json.Serialization;

namespace EliteSIP.PanelLink;

/// <summary>
/// Файл предустановок: то, чем панель правит уже настроенные рабочие места.
/// </summary>
///
/// <remarks>
/// Отдельная от линии обновлений дорога — для данных, а не для кода. Приложение
/// опрашивает её тем же таймером, что и обновления, проверяет подпись и
/// применяет.
///
/// <b>Подпись проверяется до разбора содержимого.</b> Не после и не «заодно»:
/// проверка идёт по байтам <c>payload</c> как они пришли, поэтому не зависит ни
/// от канонизации JSON, ни от того, как посредник переставит ключи. Разбирать
/// сначала значило бы подписывать своё представление о файле, а не файл.
/// </remarks>
public sealed record PresetBundle
{
    /// <summary>Версия формата, которую понимает эта сборка.</summary>
    public const int SupportedFormat = 1;

    public required int Format { get; init; }

    public required DateTimeOffset GeneratedAt { get; init; }

    public required IReadOnlyList<Entry> Presets { get; init; }

    /// <summary>Одна предустановка в файле.</summary>
    /// <summary>
    /// Подписи раздач — общие для всех предустановок, со своей ревизией.
    /// <c>null</c> — в файле их нет: панель старше или правил ещё не заводили.
    /// </summary>
    public QueueBlock? Queues { get; init; }

    /// <summary>Блок подписей раздач.</summary>
    public sealed record QueueBlock
    {
        public required int Revision { get; init; }

        public required IReadOnlyList<QueueTitle> Titles { get; init; }
    }

    /// <summary>Правило: что искать в имени звонящего и как это показать.</summary>
    public sealed record QueueTitle(string Match, string Title);

    /// <summary>
    /// Общий фильтр входящих со своей ревизией. <c>null</c> — в файле его нет:
    /// панель старше или фильтр ещё не заводили.
    /// </summary>
    public FilterBlock? CallFilter { get; init; }

    /// <summary>
    /// Блок фильтра. Действует только на машинах, чья предустановка есть в
    /// <see cref="Presets"/>; пустой список — фильтр выключен у всех.
    /// </summary>
    public sealed record FilterBlock
    {
        public required int Revision { get; init; }

        public required IReadOnlyList<string> Presets { get; init; }

        public required IReadOnlyList<FilterRule> Rules { get; init; }
    }

    /// <summary>
    /// Правило в том виде, в каком его прислал Spark: <c>match</c> —
    /// <c>category</c>, <c>number</c> или <c>prefix</c>; <c>action</c> —
    /// <c>reject</c>, <c>skip</c> или <c>silent</c>.
    /// </summary>
    public sealed record FilterRule(string Match, string Value, string Action, string Comment, DateTimeOffset? ExpiresAt);

    public sealed record Entry
    {
        /// <summary>
        /// Машина ищет себя по нему, а <b>не по имени</b>: имя переименовывают,
        /// и поиск по нему разорвал бы связь у всех машин разом.
        /// </summary>
        public required string ID { get; init; }

        public required string Name { get; init; }

        public required int Revision { get; init; }

        public required int SchemaVersion { get; init; }

        /// <summary>Управляемые поля как есть — разбирает их приложение.</summary>
        public required string Fields { get; init; }
    }

    /// <summary>Проверяет подпись и разбирает файл.</summary>
    ///
    /// <param name="data">то, что скачали с канала.</param>
    /// <param name="publicKey">открытый ключ линии предустановок.</param>
    public static PresetBundle Verified(byte[] data, PanelPublicKey publicKey)
    {
        // Конверт общий с помашинными объектами — см. SignedEnvelope.
        return Decode(SignedEnvelope.Open(data, publicKey));
    }

    /// <summary>Разбирает уже проверенное содержимое.</summary>
    internal static PresetBundle Decode(byte[] payload)
    {
        Wire? wire;
        try
        {
            wire = JsonSerializer.Deserialize<Wire>(payload, WireJson.Options);
        }
        catch (JsonException)
        {
            throw new PanelLinkException(PanelLinkFailure.MalformedBundle);
        }

        if (wire?.Presets is null)
        {
            throw new PanelLinkException(PanelLinkFailure.MalformedBundle);
        }

        if (wire.Format > SupportedFormat)
        {
            throw new PanelLinkException(PanelLinkFailure.BundleTooNew);
        }

        var entries = new List<Entry>(wire.Presets.Count);
        foreach (var entry in wire.Presets)
        {
            if (entry.ID is null || entry.Name is null)
            {
                // Запись без опознавательных знаков — это не предустановка. Файл
                // целиком из-за неё не теряется: машина ищет в нём себя по
                // идентификатору, и безымянная запись просто никогда не найдётся.
                throw new PanelLinkException(PanelLinkFailure.MalformedBundle);
            }

            entries.Add(new Entry
            {
                ID = entry.ID,
                Name = entry.Name,
                Revision = entry.Revision,
                SchemaVersion = entry.SchemaVersion,
                Fields = WireJson.RawText(entry.Fields),
            });
        }

        return new PresetBundle
        {
            Format = wire.Format,
            GeneratedAt = WireJson.Timestamp(wire.GeneratedAt),
            Presets = entries,
            Queues = ParseQueues(wire.Queues),
            CallFilter = ParseFilter(wire.CallFilter),
        };
    }

    /// <summary>
    /// Разбирает блок подписей, молча теряя непонятное.
    /// </summary>
    ///
    /// <remarks>
    /// Терпимо, как управляемые поля: испорченный блок подписей не должен
    /// уносить с собой предустановки, без которых машина не звонит. Ревизии
    /// нет — блока нет; строка без искомого или подписи пропускается.
    /// </remarks>
    private static QueueBlock? ParseQueues(JsonElement queues)
    {
        if (queues.ValueKind is not JsonValueKind.Object
            || !queues.TryGetProperty("revision", out var revision)
            || !revision.TryGetInt32(out var number))
        {
            return null;
        }

        List<QueueTitle> titles = [];
        if (queues.TryGetProperty("titles", out var list) && list.ValueKind is JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind is JsonValueKind.Object
                    && item.TryGetProperty("match", out var match) && match.ValueKind is JsonValueKind.String
                    && item.TryGetProperty("title", out var title) && title.ValueKind is JsonValueKind.String
                    && match.GetString()!.Trim() is { Length: > 0 } what
                    && title.GetString()!.Trim() is { Length: > 0 } shown)
                {
                    titles.Add(new QueueTitle(what, shown));
                }
            }
        }

        return new QueueBlock { Revision = number, Titles = titles };
    }

    /// <summary>Разбирает блок фильтра так же терпимо, как подписи раздач.</summary>
    private static FilterBlock? ParseFilter(JsonElement filter)
    {
        if (filter.ValueKind is not JsonValueKind.Object
            || !filter.TryGetProperty("revision", out var revision)
            || !revision.TryGetInt32(out var number))
        {
            return null;
        }

        static string Text(JsonElement item, string name)
            => item.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String
                ? value.GetString()!.Trim()
                : string.Empty;

        List<string> presets = [];
        if (filter.TryGetProperty("presets", out var ids) && ids.ValueKind is JsonValueKind.Array)
        {
            presets.AddRange(ids.EnumerateArray()
                .Where(id => id.ValueKind is JsonValueKind.String)
                .Select(id => id.GetString()!.Trim())
                .Where(id => id.Length > 0));
        }

        List<FilterRule> rules = [];
        if (filter.TryGetProperty("rules", out var list) && list.ValueKind is JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind is not JsonValueKind.Object)
                {
                    continue;
                }

                var expires = Text(item, "expiresAt");
                var rule = new FilterRule(
                    Text(item, "match"),
                    Text(item, "value"),
                    Text(item, "action"),
                    Text(item, "comment"),
                    expires.Length > 0 && DateTimeOffset.TryParse(expires, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.RoundtripKind, out var until) ? until : null);
                if (rule.Match.Length > 0 && rule.Value.Length > 0 && rule.Action.Length > 0)
                {
                    rules.Add(rule);
                }
            }
        }

        return new FilterBlock { Revision = number, Presets = presets, Rules = rules };
    }

    /// <summary>
    /// Своя запись в файле.
    /// </summary>
    ///
    /// <remarks>
    /// По <see cref="Entry.ID"/>, а не по имени. Отсутствие себя в файле не
    /// ошибка: предустановку могли заархивировать, и машина продолжает работать
    /// с тем, что применила раньше.
    /// </remarks>
    public Entry? EntryOf(string id)
        => Presets.FirstOrDefault(entry => string.Equals(entry.ID, id, StringComparison.Ordinal));

    private sealed class Wire
    {
        [JsonPropertyName("format")]
        public int Format { get; init; }

        [JsonPropertyName("generated_at")]
        public string? GeneratedAt { get; init; }

        [JsonPropertyName("presets")]
        public IReadOnlyList<WireEntry>? Presets { get; init; }

        [JsonPropertyName("queues")]
        public JsonElement Queues { get; init; }

        [JsonPropertyName("callFilter")]
        public JsonElement CallFilter { get; init; }
    }

    private sealed class WireEntry
    {
        [JsonPropertyName("id")]
        public string? ID { get; init; }

        [JsonPropertyName("name")]
        public string? Name { get; init; }

        [JsonPropertyName("revision")]
        public int Revision { get; init; }

        [JsonPropertyName("schema_version")]
        public int SchemaVersion { get; init; }

        [JsonPropertyName("fields")]
        public JsonElement Fields { get; init; }
    }
}

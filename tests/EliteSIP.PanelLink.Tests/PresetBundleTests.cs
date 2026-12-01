using System.Text;
using System.Text.Json;

namespace EliteSIP.PanelLink.Tests;

/// <summary>Файл предустановок.</summary>
public sealed class PresetBundleTests
{
    [Fact]
    public void Файл_от_панели_проходит_проверку_и_разбирается()
    {
        var bundle = PresetBundle.Verified(Fixture.SignedBundle, Fixture.PublicKey);

        Assert.Equal(1, bundle.Format);
        var entry = Assert.Single(bundle.Presets);

        Assert.Equal(Fixture.PresetID, entry.ID);
        Assert.Equal("Менеджер", entry.Name);
        Assert.Equal(12, entry.Revision);
        Assert.Equal(2, entry.SchemaVersion);
    }

    [Fact]
    public void Файл_без_подписей_раздач_разбирается_как_прежде()
        => Assert.Null(PresetBundle.Verified(Fixture.SignedBundle, Fixture.PublicKey).Queues);

    [Fact]
    public void Подписи_раздач_приезжают_своим_блоком()
    {
        var bundle = PresetBundle.Decode(Encoding.UTF8.GetBytes("""
            {"format":1,"generated_at":"2026-11-24T09:00:00Z","presets":[],
             "queues":{"revision":7,"titles":[
               {"match":" GORACHAYA ","title":"🔥Горячая раздача🔥"},
               {"match":"","title":"без искомого"},
               {"match":"line3dep"},
               "мусор"]}}
            """));

        Assert.NotNull(bundle.Queues);
        Assert.Equal(7, bundle.Queues.Revision);
        Assert.Equal([new PresetBundle.QueueTitle("GORACHAYA", "🔥Горячая раздача🔥")], bundle.Queues.Titles);
    }

    [Fact]
    public void Фильтр_приезжает_своим_блоком_со_списком_предустановок()
    {
        var bundle = PresetBundle.Decode(Encoding.UTF8.GetBytes("""
            {"format":1,"generated_at":"2026-11-24T09:00:00Z","presets":[],
             "callFilter":{"revision":4,"presets":["p-1"," ",7],"rules":[
               {"match":"category","value":"landline","action":"reject"},
               {"match":"number","value":"9061993910","action":"silent","comment":"VIP","expiresAt":"2026-12-31T00:00:00Z"},
               {"match":"prefix","value":"","action":"skip"},
               "мусор"]}}
            """));

        var filter = Assert.IsType<PresetBundle.FilterBlock>(bundle.CallFilter);
        Assert.Equal(4, filter.Revision);
        Assert.Equal(["p-1"], filter.Presets);
        Assert.Equal(2, filter.Rules.Count);
        Assert.Equal(new PresetBundle.FilterRule("category", "landline", "reject", "", null), filter.Rules[0]);
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero), filter.Rules[1].ExpiresAt);
    }

    [Fact]
    public void Файл_без_фильтра_его_не_включает()
        => Assert.Null(PresetBundle.Verified(Fixture.SignedBundle, Fixture.PublicKey).CallFilter);

    /// <summary>Испорченный блок подписей не уносит с собой предустановки.</summary>
    [Theory]
    [InlineData("\"queues\":\"мусор\"")]
    [InlineData("\"queues\":{\"titles\":[]}")]
    [InlineData("\"queues\":null")]
    public void Негодный_блок_подписей_теряется_в_одиночку(string block)
    {
        var bundle = PresetBundle.Decode(Encoding.UTF8.GetBytes(
            "{\"format\":1,\"generated_at\":\"2026-11-24T09:00:00Z\",\"presets\":[]," + block + "}"));

        Assert.Null(bundle.Queues);
    }

    /// <summary>Пустой список — тоже ревизия: правила убраны.</summary>
    [Fact]
    public void Пустой_список_подписей_остаётся_блоком()
    {
        var bundle = PresetBundle.Decode(Encoding.UTF8.GetBytes(
            "{\"format\":1,\"generated_at\":\"2026-11-24T09:00:00Z\",\"presets\":[],\"queues\":{\"revision\":2,\"titles\":null}}"));

        Assert.Equal(2, bundle.Queues?.Revision);
        Assert.Empty(bundle.Queues!.Titles);
    }

    /// <summary>
    /// Ровно то, ради чего линия подписывается: подделанный байт обязан
    /// отвергаться, а не применяться на всех рабочих местах.
    /// </summary>
    [Fact]
    public void Подделанный_байт_ломает_подпись()
    {
        using var envelope = JsonDocument.Parse(Fixture.SignedBundle);
        var payload = envelope.RootElement.GetProperty("payload").GetString()!;
        var signature = envelope.RootElement.GetProperty("signature").GetString()!;

        // Подменяем один знак в полезной нагрузке, оставляя подпись прежней.
        var bytes = payload.ToCharArray();
        bytes[40] = bytes[40] == 'A' ? 'B' : 'A';

        var tampered = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            payload = new string(bytes),
            signature,
        }));

        var error = Assert.Throws<PanelLinkException>(
            () => PresetBundle.Verified(tampered, Fixture.PublicKey));

        Assert.Equal(PanelLinkFailure.SignatureDidNotMatch, error.Failure);
    }

    /// <summary>Файл, подписанный не тем ключом, — это файл не от нашей панели.</summary>
    [Fact]
    public void Чужая_подпись_отвергается()
    {
        var error = Assert.Throws<PanelLinkException>(
            () => PresetBundle.Verified(Fixture.SignedBundle, MachineAccessTests.StrangerKey()));

        Assert.Equal(PanelLinkFailure.SignatureDidNotMatch, error.Failure);
    }

    /// <summary>
    /// Машина ищет себя по идентификатору: имя переименовывают, и поиск по нему
    /// разорвал бы связь у всех машин разом.
    /// </summary>
    [Fact]
    public void Своя_запись_находится_по_идентификатору_а_не_по_имени()
    {
        var bundle = PresetBundle.Verified(Fixture.SignedBundle, Fixture.PublicKey);

        Assert.NotNull(bundle.EntryOf(Fixture.PresetID));
        Assert.Null(bundle.EntryOf("6D1F5A20-0000-4000-8000-000000000002"));
        Assert.Null(bundle.EntryOf("Менеджер"));
    }

    /// <summary>Управляемые поля доносятся неразобранными — их разбирает приложение.</summary>
    [Fact]
    public void Управляемые_поля_доезжают_как_есть()
    {
        var bundle = PresetBundle.Verified(Fixture.SignedBundle, Fixture.PublicKey);
        var entry = Assert.Single(bundle.Presets);

        using var document = JsonDocument.Parse(entry.Fields);
        var addresses = document.RootElement.GetProperty("siteAddresses");

        Assert.Equal("192.168.1.2", addresses.GetProperty("office").GetString());
        Assert.Equal("crm.elitesochi.com", addresses.GetProperty("remote").GetString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("не json")]
    [InlineData("""{"payload":"!!!"}""")]
    public void Мусор_вместо_файла_не_роняет_разбор(string garbage)
    {
        var error = Assert.Throws<PanelLinkException>(
            () => PresetBundle.Verified(Encoding.UTF8.GetBytes(garbage), Fixture.PublicKey));

        Assert.Equal(PanelLinkFailure.MalformedBundle, error.Failure);
    }
}

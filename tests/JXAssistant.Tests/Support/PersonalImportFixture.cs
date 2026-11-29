using System.Security.Cryptography;
using System.Text.Json;
using JXAssistant.Core.AI;
using JXAssistant.Core.Memory;
using JXAssistant.Infrastructure.Memory;
using Microsoft.Data.Sqlite;

namespace JXAssistant.Tests.Support;

internal sealed class PersonalImportClock : TimeProvider
{
    public DateTimeOffset Utc { get; set; } = new(2026, 11, 29, 0, 0, 0, TimeSpan.Zero);
    public long Ticks { get; set; }
    public override DateTimeOffset GetUtcNow() => Utc;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => Ticks;
}
internal sealed class PersonalImportFixture : IDisposable
{
    public TemporaryWorkspace Workspace { get; } = new();
    public PersonalProtector Protector { get; } = new();
    public PersonalImportClock Clock { get; } = new();
    public SqlitePersonalStore Store { get; }
    public string DatabasePath => Path.Combine(Workspace.Paths.Root, "personal.db");
    public PersonalImportFixture() => Store = new(Workspace.Paths, Protector, Clock);
    public async Task Ready(bool history = true, bool memory = true)
    { await Store.InitializeAsync(); await Store.SetOptionsAsync(new(history, memory)); }
    public PersonalItem Item(string title = "import-title", string text = "import-body", PersonalKind kind = PersonalKind.Memory)
        => new(Guid.NewGuid(), kind, title, text, Clock.Utc.AddDays(-1), Clock.Utc.AddHours(-1), 5);
    public byte[] Bytes(int version = 2, params PersonalItem[] items)
    {
        var kind = items.Length == 0 ? PersonalKind.Memory : items[0].Kind;
        var entries = items.Select(item =>
        {
            var fields = new Dictionary<string, object> { ["Id"] = item.Id, ["Kind"] = (int)item.Kind, ["Title"] = item.Title, ["Text"] = item.Text,
                ["CreatedUtc"] = item.CreatedUtc, ["ModifiedUtc"] = item.ModifiedUtc, ["Revision"] = item.Revision };
            if (version == 2) fields["Origin"] = (int)item.Origin;
            return fields;
        }).ToArray();
        return JsonSerializer.SerializeToUtf8Bytes(new { Format = "JXAssistant.Personal", Version = version, ExportedUtc = Clock.Utc, Kind = kind.ToString(), Entries = entries });
    }
    public void Sql(string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DatabasePath, Pooling = false }.ToString());
        connection.Open(); using var command = connection.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery();
    }
    public void Legacy(PersonalItem item, ISecretProtector? protector = null)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(new { item.Id, item.Kind, item.Title, item.Text, item.CreatedUtc, item.ModifiedUtc, item.Revision });
        var encrypted = (protector ?? Protector).Protect(plain, $"JXAssistant.Personal.v1|{item.Id:N}|{item.Kind}|{plain.Length}|1|0");
        try
        {
            using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
            writer.Write(1); writer.Write(plain.Length); writer.Write(1); writer.Write(encrypted.Length); writer.Write(encrypted); writer.Flush();
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DatabasePath, Pooling = false }.ToString()); connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE personal_options(id INTEGER PRIMARY KEY CHECK(id=1),history INTEGER NOT NULL,memory INTEGER NOT NULL,retention INTEGER NOT NULL); INSERT INTO personal_options VALUES(1,1,1,30); CREATE TABLE personal_items(id TEXT PRIMARY KEY,kind INTEGER NOT NULL,created_utc INTEGER NOT NULL,payload BLOB NOT NULL); PRAGMA user_version=1; INSERT INTO personal_items VALUES($id,$kind,$created,$payload);";
            command.Parameters.AddWithValue("$id", item.Id.ToString("N")); command.Parameters.AddWithValue("$kind", (int)item.Kind);
            command.Parameters.AddWithValue("$created", item.CreatedUtc.UtcTicks); command.Parameters.Add("$payload", SqliteType.Blob).Value = stream.ToArray(); command.ExecuteNonQuery();
        }
        finally { CryptographicOperations.ZeroMemory(plain); CryptographicOperations.ZeroMemory(encrypted); }
    }
    public void Dispose() { Store.Dispose(); Protector.Dispose(); Workspace.Dispose(); }
}

using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Sf6Prototype;

public sealed record CfnSnapshot(DateTimeOffset CapturedAt,string Variant,byte[] Content)
{
    public string Json=>Encoding.UTF8.GetString(Content);
}

// Independent of the replaceable caches and the user-exportable battle database.
// Each observation has its own timestamp. Identical content shares a single gzip body.
public sealed class CfnArchive(string directory)
{
    private static readonly Lock WriteGate=new();
    private static readonly Regex ImageFile=new(@"^(?:account_(?<id>[0-9]{10})\.jpg|character_[a-zA-Z0-9_]+\.png)$");
    private SqliteConnection Open()
    {
        Directory.CreateDirectory(directory);
        var db=new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource=Path.Combine(directory,"cfn-archive.sqlite"),ForeignKeys=true,DefaultTimeout=3
        }.ToString());
        try
        {
            db.Open();
            using var cmd=db.CreateCommand();
            cmd.CommandText="""
                CREATE TABLE IF NOT EXISTS bodies (
                    hash BLOB PRIMARY KEY, content_gzip BLOB NOT NULL
                ) WITHOUT ROWID;
                CREATE TABLE IF NOT EXISTS observations (
                    id INTEGER PRIMARY KEY, captured_utc TEXT NOT NULL, source TEXT NOT NULL,
                    owner_id TEXT NOT NULL, variant TEXT NOT NULL, hash BLOB NOT NULL REFERENCES bodies(hash)
                );
                CREATE INDEX IF NOT EXISTS ix_cfn_history ON observations(source,owner_id,variant,captured_utc);
                """;
            cmd.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    // Only explicitly selected CFN data endpoints call this. Never log HTTP envelopes,
    // authentication responses, session state, or the surrounding Next.js page.
    private static readonly Regex Sensitive=new(
        "token|cookie|session|password|secret|credential|authorization|csrf|xsrf|login|capcom.?id|e.?mail|api.?key|^auth$|^user$|^(avatar|image)path$",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.Compiled);

    private static void WriteJson(Utf8JsonWriter writer,JsonElement value)
    {
        switch(value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach(var property in value.EnumerateObject())
                {
                    if(Sensitive.IsMatch(property.Name)) continue;
                    writer.WritePropertyName(property.Name);
                    WriteJson(writer,property.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach(var item in value.EnumerateArray()) WriteJson(writer,item);
                writer.WriteEndArray();
                break;
            default: value.WriteTo(writer); break;
        }
    }

    private static byte[] Prepare(ReadOnlyMemory<byte> json)
    {
        using var document=JsonDocument.Parse(json);
        var data=document.RootElement;
        if(data.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) throw new JsonException();
        if(data.ValueKind==JsonValueKind.Object && data.TryGetProperty("props",out var props) &&
            props.ValueKind==JsonValueKind.Object && props.TryGetProperty("pageProps",out _)) data=props;
        using var buffer=new MemoryStream();
        using(var writer=new Utf8JsonWriter(buffer))
        {
            if(data.ValueKind==JsonValueKind.Object && data.TryGetProperty("pageProps",out var page))
            {
                writer.WriteStartObject();
                writer.WritePropertyName("pageProps");
                WriteJson(writer,page);
                writer.WriteEndObject();
            }
            else WriteJson(writer,data);
        }
        return buffer.ToArray();
    }

    private static void Append(SqliteTransaction tx,string source,string owner,string variant,string timestamp,byte[] content)
    {
        using var cmd=tx.Connection!.CreateCommand();
        cmd.Transaction=tx;
        cmd.Parameters.AddWithValue("$hash",SHA256.HashData(content));
        cmd.CommandText="SELECT 1 FROM bodies WHERE hash=$hash";
        if(cmd.ExecuteScalar()==null)
        {
            using var buffer=new MemoryStream();
            using(var gzip=new GZipStream(buffer,CompressionLevel.Fastest,true)) gzip.Write(content);
            cmd.CommandText="INSERT INTO bodies(hash,content_gzip) VALUES ($hash,$body)";
            cmd.Parameters.AddWithValue("$body",buffer.ToArray());
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText="INSERT INTO observations(captured_utc,source,owner_id,variant,hash) VALUES ($time,$source,$owner,$variant,$hash)";
        cmd.Parameters.AddWithValue("$time",timestamp);
        cmd.Parameters.AddWithValue("$source",source);
        cmd.Parameters.AddWithValue("$owner",owner);
        cmd.Parameters.AddWithValue("$variant",variant);
        cmd.ExecuteNonQuery();
    }

    internal Task RecordAsync(string source,string owner,string variant,string json) =>
        SaveAsync(source,owner,variant,()=>Prepare(Encoding.UTF8.GetBytes(json)));

    internal Task RecordAsync(string source,string owner,string variant,ReadOnlyMemory<byte> json) =>
        SaveAsync(source,owner,variant,()=>Prepare(json));

    internal Task RecordImageAsync(string file,byte[] bytes)
    {
        var name=Path.GetFileName(file);
        var match=ImageFile.Match(name);
        return match.Success ? SaveAsync("image",match.Groups["id"].Value,name,()=>bytes) : Task.CompletedTask;
    }

    private Task SaveAsync(string source,string owner,string variant,Func<byte[]> prepare)
    {
        var timestamp=DateTimeOffset.UtcNow.ToString("O");
        return Task.Run(()=>
        {
            try
            {
                var content=prepare();
                // Portrait downloads run concurrently. Serialize only the short SQLite writes.
                lock(WriteGate)
                {
                    using var db=Open();
                    using var tx=db.BeginTransaction();
                    Append(tx,source,owner,variant,timestamp,content);
                    tx.Commit();
                }
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            { Diagnostics.Write("cfn_archive","record",ex); }
        });
    }

    // Stream newest first so a future parser can try earlier versions without a network request.
    public IEnumerable<CfnSnapshot> History(string source,string owner,string? variant=null)
    {
        using var db=Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="""
            SELECT captured_utc,variant,content_gzip FROM observations JOIN bodies USING(hash)
            WHERE source=$source AND owner_id=$owner AND ($variant IS NULL OR variant=$variant)
            ORDER BY captured_utc DESC,id DESC
            """;
        cmd.Parameters.AddWithValue("$source",source);
        cmd.Parameters.AddWithValue("$owner",owner);
        cmd.Parameters.AddWithValue("$variant",(object?)variant ?? DBNull.Value);
        using var reader=cmd.ExecuteReader();
        while(reader.Read())
        {
            using var gzip=new GZipStream(reader.GetStream(2),CompressionMode.Decompress);
            using var buffer=new MemoryStream();
            gzip.CopyTo(buffer);
            yield return new(DateTimeOffset.Parse(reader.GetString(0)),reader.GetString(1),buffer.ToArray());
        }
    }

    // Seed once, before the first refresh can replace an old payload. Only known data
    // files are eligible. Parsed cache entries are explicitly distinct from CFN responses.
    public void SeedExisting()
    {
        try
        {
            using var db=Open();
            using var cmd=db.CreateCommand();
            cmd.CommandText="PRAGMA user_version";
            if(Convert.ToInt32(cmd.ExecuteScalar())!=0) return;
            using var tx=db.BeginTransaction();
            cmd.Transaction=tx;
            var battles=Path.Combine(directory,"battles.sqlite");
            if(File.Exists(battles))
            {
                using var old=new SqliteConnection(new SqliteConnectionStringBuilder {
                    DataSource=battles,Mode=SqliteOpenMode.ReadOnly,Pooling=false
                }.ToString());
                old.Open();
                using var query=old.CreateCommand();
                query.CommandText="""
                    SELECT owner_id,replay_id,saved_at,json_extract(data_json,'$.RawJson')
                    FROM battles WHERE json_type(data_json,'$.RawJson')='object'
                    """;
                using var reader=query.ExecuteReader();
                while(reader.Read())
                    Append(tx,"legacy-replay",reader.GetString(0),reader.GetString(1),reader.GetString(2),
                        Prepare(Encoding.UTF8.GetBytes(reader.GetString(3))));
            }
            foreach(var (file,owner) in ExistingCaches())
            {
                try
                {
                    var time=new DateTimeOffset(File.GetLastWriteTimeUtc(file)).ToString("O");
                    var name=Path.GetFileName(file);
                    var content=File.ReadAllBytes(file);
                    var image=ImageFile.IsMatch(name);
                    Append(tx,image ? "legacy-image" : "legacy-cache",owner,name,time,image ? content : Prepare(content));
                }
                catch(JsonException ex) { Diagnostics.Write("cfn_archive","invalid_cache",ex); }
            }
            cmd.CommandText="PRAGMA user_version=1";
            cmd.ExecuteNonQuery();
            tx.Commit();
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        { Diagnostics.Write("cfn_archive","seed",ex); }
    }

    private IEnumerable<(string Path,string Owner)> ExistingCaches()
    {
        foreach(var file in Directory.EnumerateFiles(directory,"*.json"))
        {
            var match=Regex.Match(Path.GetFileName(file),
                @"^(?:official-matchups(?:-[0-9]{6})?|character-names|characters|(?:profile|scores|play-stats)-(?<id>[0-9]{10})|matchups-(?<id>[0-9]{10})--?[0-9]+(?:-mode-[0-9]+)?)\.json$");
            if(match.Success) yield return (file,match.Groups["id"].Value);
        }
        var images=Path.Combine(directory,"Images");
        if(Directory.Exists(images))
            foreach(var file in Directory.EnumerateFiles(images))
            {
                var match=ImageFile.Match(Path.GetFileName(file));
                if(match.Success && new FileInfo(file).Length<=5_000_000) yield return (file,match.Groups["id"].Value);
            }
        var ranks=Path.Combine(directory,"RankHistory");
        if(!Directory.Exists(ranks)) yield break;
        foreach(var folder in Directory.EnumerateDirectories(ranks))
        {
            var owner=Path.GetFileName(folder);
            if(!Regex.IsMatch(owner,"^[0-9]{10}$")) continue;
            foreach(var file in Directory.EnumerateFiles(folder,"*.json"))
                if(Regex.IsMatch(Path.GetFileName(file),@"^(profile|highest-lp|act-[0-9]+-(lp|peak-mr))\.json$"))
                    yield return (file,owner);
        }
    }
}

using System.Reflection;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace VetCare.Models.Data;

/// <summary>
/// Where the central VetCare database lives. The connection string comes from <c>appsettings.json</c>
/// (<c>ConnectionStrings:VetCare</c>): the file next to VetCare.exe first, then the copy built into the app,
/// then <see cref="DefaultConnectionString"/>. A missing, empty or broken file never stops the app from starting.
/// </summary>
public static class Database
{
    private const string FileName = "appsettings.json";
    private const string ResourceName = "VetCare.appsettings.json";

    /// <summary>SQL Server Express on this PC, database <c>db_vetcare</c>, signed in with the Windows account.</summary>
    public const string DefaultConnectionString =
        @"Server=.\SQLEXPRESS;Database=db_vetcare;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=8;";

    private static string _connectionString;

    /// <summary>The connection string in use. Can be set in code (e.g. for a test) to override appsettings.json.</summary>
    public static string ConnectionString
    {
        get => _connectionString ??= LoadConnectionString();
        set => _connectionString = value;
    }

    /// <summary>Where the connection string came from: "appsettings.json (next to the app)", "appsettings.json (built in)" or "default".</summary>
    public static string Source { get; private set; } = "default";

    public static async Task<SqlConnection> OpenAsync()
    {
        var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static string LoadConnectionString()
    {
        string path = Path.Combine(AppContext.BaseDirectory, FileName);
        if (File.Exists(path) && Read(File.ReadAllText(path)) is string fromFile)
        {
            Source = FileName + " (next to the app)";
            return fromFile;
        }

        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName);
        if (stream != null)
        {
            using var reader = new StreamReader(stream);
            if (Read(reader.ReadToEnd()) is string builtIn)
            {
                Source = FileName + " (built in)";
                return builtIn;
            }
        }
        return DefaultConnectionString;
    }

    /// <summary>The <c>ConnectionStrings:VetCare</c> value, or null when the JSON is broken or the value is missing or empty.</summary>
    private static string Read(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (document.RootElement.TryGetProperty("ConnectionStrings", out var strings) && strings.TryGetProperty("VetCare", out var value)
                && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()))
                return value.GetString().Trim();
        }
        catch (JsonException) { /* fall back to the next source */ }
        catch (IOException) { }
        return null;
    }
}

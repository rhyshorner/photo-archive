using System.Text.Json;
using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed class OperationLog(string workspace)
{
    private readonly string path = Path.Combine(workspace, "operations.jsonl");

    public void Write(OperationEvent entry)
    {
        try
        {
            if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                return;
            }

            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            using var writer = new StreamWriter(stream);
            writer.WriteLine(JsonSerializer.Serialize(new { At = DateTimeOffset.UtcNow, Event = entry }));
        }
        catch (IOException)
        {
            // Job outcomes remain in the catalogue when diagnostics are unavailable.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

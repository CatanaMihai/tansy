using System.IO;
using System.Text.Json;
using Tansy.Windows.Contracts;
using Tansy.Windows.Models.Memory;

namespace Tansy.Windows.Services.Assistant;

public sealed class MemoryStore : IMemoryStore
{
    private static readonly JsonSerializerOptions JsonSerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string memoryFilePath;

    public MemoryStore(string settingsDirectoryPath)
    {
        Directory.CreateDirectory(settingsDirectoryPath);
        memoryFilePath = Path.Combine(settingsDirectoryPath, "assistant-memory.json");
    }

    public AssistantMemorySnapshot Load()
    {
        if (!File.Exists(memoryFilePath))
        {
            return new AssistantMemorySnapshot();
        }

        try
        {
            string json = File.ReadAllText(memoryFilePath);
            AssistantMemorySnapshot? snapshot = JsonSerializer.Deserialize<AssistantMemorySnapshot>(json, JsonSerializerOptions);
            return snapshot ?? new AssistantMemorySnapshot();
        }
        catch (JsonException)
        {
            // The next save would replace it for good.
            File.Copy(memoryFilePath, memoryFilePath + ".damaged", overwrite: true);
            return new AssistantMemorySnapshot();
        }
    }

    public void Save(AssistantMemorySnapshot assistantMemorySnapshot)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(memoryFilePath)!);
        string json = JsonSerializer.Serialize(assistantMemorySnapshot, JsonSerializerOptions);
        // Closing Tansy halfway through writing would otherwise lose everything it remembers.
        string newFilePath = memoryFilePath + ".new";
        File.WriteAllText(newFilePath, json);
        File.Move(newFilePath, memoryFilePath, overwrite: true);
    }

    public void ClearCurrentTask()
    {
        AssistantMemorySnapshot snapshot = Load();
        Save(new AssistantMemorySnapshot
        {
            CurrentTaskMemory = new TaskMemory(),
            LongTermMemory = snapshot.LongTermMemory,
            SessionTurns = snapshot.SessionTurns,
            RecentConversation = snapshot.RecentConversation,
            LastTalkedAt = snapshot.LastTalkedAt,
            ArchivedTaskSummaries = snapshot.ArchivedTaskSummaries
        });
    }

    public void ClearSession()
    {
        AssistantMemorySnapshot snapshot = Load();
        Save(new AssistantMemorySnapshot
        {
            CurrentTaskMemory = new TaskMemory(),
            LongTermMemory = snapshot.LongTermMemory,
            SessionTurns = [],
            ArchivedTaskSummaries = snapshot.ArchivedTaskSummaries
        });
    }

    public void ClearLongTermMemory()
    {
        AssistantMemorySnapshot snapshot = Load();
        Save(new AssistantMemorySnapshot
        {
            CurrentTaskMemory = snapshot.CurrentTaskMemory,
            LongTermMemory = new LongTermMemory(),
            SessionTurns = snapshot.SessionTurns,
            RecentConversation = snapshot.RecentConversation,
            LastTalkedAt = snapshot.LastTalkedAt,
            ArchivedTaskSummaries = snapshot.ArchivedTaskSummaries
        });
    }

    public void ArchiveTaskSummary(string taskSummary)
    {
        if (string.IsNullOrWhiteSpace(taskSummary))
        {
            return;
        }

        AssistantMemorySnapshot snapshot = Load();
        List<string> archivedTaskSummaries = snapshot.ArchivedTaskSummaries.ToList();
        archivedTaskSummaries.Add(taskSummary.Trim());
        archivedTaskSummaries = archivedTaskSummaries
            .Where(summary => !string.IsNullOrWhiteSpace(summary))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .TakeLast(12)
            .ToList();

        Save(new AssistantMemorySnapshot
        {
            CurrentTaskMemory = snapshot.CurrentTaskMemory,
            LongTermMemory = snapshot.LongTermMemory,
            SessionTurns = snapshot.SessionTurns,
            RecentConversation = snapshot.RecentConversation,
            LastTalkedAt = snapshot.LastTalkedAt,
            ArchivedTaskSummaries = archivedTaskSummaries
        });
    }
}

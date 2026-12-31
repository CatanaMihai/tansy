using Tansy.Windows.Models.Memory;

namespace Tansy.Windows.Contracts;

public interface IMemoryStore
{
    AssistantMemorySnapshot Load();
    void Save(AssistantMemorySnapshot assistantMemorySnapshot);
    void ClearCurrentTask();
    void ClearSession();
    void ClearLongTermMemory();
    void ArchiveTaskSummary(string taskSummary);
}

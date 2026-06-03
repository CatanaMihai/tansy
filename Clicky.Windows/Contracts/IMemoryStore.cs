using Clicky.Windows.Models.Memory;

namespace Clicky.Windows.Contracts;

public interface IMemoryStore
{
    AssistantMemorySnapshot Load();
    void Save(AssistantMemorySnapshot assistantMemorySnapshot);
    void ClearCurrentTask();
    void ClearSession();
    void ClearLongTermMemory();
    void ArchiveTaskSummary(string taskSummary);
}

using Clicky.Windows.Models.Desktop;

namespace Clicky.Windows.Contracts;

public interface IInstalledAppCatalogService
{
    Task<IReadOnlyList<InstalledApp>> GetAllInstalledAppsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<InstalledApp>> FindMatchingAppsAsync(string query, CancellationToken cancellationToken);
}

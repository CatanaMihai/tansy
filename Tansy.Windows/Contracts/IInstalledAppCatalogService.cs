using Tansy.Windows.Models.Desktop;

namespace Tansy.Windows.Contracts;

public interface IInstalledAppCatalogService
{
    Task<IReadOnlyList<InstalledApp>> GetAllInstalledAppsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<InstalledApp>> FindMatchingAppsAsync(string query, CancellationToken cancellationToken);
}

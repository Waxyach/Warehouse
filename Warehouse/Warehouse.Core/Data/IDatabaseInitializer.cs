namespace Warehouse.Core.Data;

public interface IDatabaseInitializer
{
    Task InitializeAsync(bool seedSampleData = true, CancellationToken cancellationToken = default);
}


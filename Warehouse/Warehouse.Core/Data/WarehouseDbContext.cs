using Microsoft.EntityFrameworkCore;
using Warehouse.Core.Domain.Entities;

namespace Warehouse.Core.Data;

public sealed class WarehouseDbContext(DbContextOptions<WarehouseDbContext> options) : DbContext(options)
{
    public DbSet<MeasurementUnit> MeasurementUnits => Set<MeasurementUnit>();

    public DbSet<Category> Categories => Set<Category>();

    public DbSet<Equipment> Equipment => Set<Equipment>();

    public DbSet<Assignee> Assignees => Set<Assignee>();

    public DbSet<Material> Materials => Set<Material>();

    public DbSet<RepairOrder> RepairOrders => Set<RepairOrder>();

    public DbSet<RepairOrderItem> RepairOrderItems => Set<RepairOrderItem>();

    public DbSet<StockTransaction> StockTransactions => Set<StockTransaction>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(WarehouseDbContext).Assembly);
    }
}


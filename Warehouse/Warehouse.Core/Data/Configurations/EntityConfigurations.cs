using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse.Core.Domain.Entities;

namespace Warehouse.Core.Data.Configurations;

internal sealed class MeasurementUnitConfiguration : IEntityTypeConfiguration<MeasurementUnit>
{
    public void Configure(EntityTypeBuilder<MeasurementUnit> builder)
    {
        builder.ToTable("MeasurementUnits", t =>
        {
            t.HasCheckConstraint("CK_MeasurementUnits_DecimalPlaces", "DecimalPlaces >= 0 AND DecimalPlaces <= 4");
            t.HasCheckConstraint("CK_MeasurementUnits_FactorToBase", "CAST(FactorToBase AS REAL) > 0");
        });

        builder.HasKey(u => u.Id);
        builder.Property(u => u.Name).IsRequired().HasMaxLength(100);
        builder.Property(u => u.ShortName).IsRequired().HasMaxLength(20);
        builder.Property(u => u.DecimalPlaces).IsRequired();
        builder.Property(u => u.FactorToBase).IsRequired();

        builder.HasIndex(u => u.Name).IsUnique();
        builder.HasIndex(u => u.ShortName).IsUnique();

        builder.HasOne(u => u.BaseUnit)
            .WithMany(u => u.DerivedUnits)
            .HasForeignKey(u => u.BaseUnitId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CategoryConfiguration : IEntityTypeConfiguration<Category>
{
    public void Configure(EntityTypeBuilder<Category> builder)
    {
        builder.ToTable("Categories");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Name).IsRequired().HasMaxLength(100);
        builder.Property(c => c.ColorHex).IsRequired().HasMaxLength(9);
        builder.Property(c => c.SortOrder).IsRequired();

        builder.HasIndex(c => c.Name).IsUnique();
        builder.HasIndex(c => c.SortOrder);
    }
}

internal sealed class EquipmentConfiguration : IEntityTypeConfiguration<Equipment>
{
    public void Configure(EntityTypeBuilder<Equipment> builder)
    {
        builder.ToTable("Equipment");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Name).IsRequired().HasMaxLength(150);
        builder.Property(e => e.Notes).HasMaxLength(500);
        builder.HasIndex(e => e.Name).IsUnique();
    }
}

internal sealed class AssigneeConfiguration : IEntityTypeConfiguration<Assignee>
{
    public void Configure(EntityTypeBuilder<Assignee> builder)
    {
        builder.ToTable("Assignees");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Name).IsRequired().HasMaxLength(150);
        builder.Property(a => a.Notes).HasMaxLength(500);
        builder.HasIndex(a => a.Name).IsUnique();
    }
}

internal sealed class MaterialConfiguration : IEntityTypeConfiguration<Material>
{
    public void Configure(EntityTypeBuilder<Material> builder)
    {
        builder.ToTable("Materials", t =>
        {
            t.HasCheckConstraint("CK_Materials_Quantity_NonNegative", "CAST(Quantity AS REAL) >= 0");
        });

        builder.HasKey(m => m.Id);
        builder.Property(m => m.Name).IsRequired().HasMaxLength(200);
        builder.Property(m => m.Quantity).IsRequired();

        builder.HasIndex(m => m.Name).IsUnique();
        builder.HasIndex(m => m.CategoryId);

        builder.HasOne(m => m.Category)
            .WithMany(c => c.Materials)
            .HasForeignKey(m => m.CategoryId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(m => m.Unit)
            .WithMany(u => u.Materials)
            .HasForeignKey(m => m.UnitId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class RepairOrderConfiguration : IEntityTypeConfiguration<RepairOrder>
{
    public void Configure(EntityTypeBuilder<RepairOrder> builder)
    {
        builder.ToTable("RepairOrders", t =>
        {
            t.HasCheckConstraint(
                "CK_RepairOrders_AssigneeOrEquipment",
                "AssigneeId IS NOT NULL OR EquipmentId IS NOT NULL");
        });

        builder.HasKey(r => r.Id);
        builder.Property(r => r.OrderNumber).IsRequired().HasMaxLength(50);
        builder.Property(r => r.Status).IsRequired();
        builder.Property(r => r.Description).HasMaxLength(1000);
        builder.Property(r => r.CreatedAt).IsRequired();
        builder.Property(r => r.IsArchived).IsRequired().HasDefaultValue(false);

        builder.HasIndex(r => r.OrderNumber).IsUnique();
        builder.HasIndex(r => new { r.Status, r.IsArchived, r.ClosedAt });

        builder.HasOne(r => r.Assignee)
            .WithMany(a => a.RepairOrders)
            .HasForeignKey(r => r.AssigneeId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(r => r.Equipment)
            .WithMany(e => e.RepairOrders)
            .HasForeignKey(r => r.EquipmentId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class RepairOrderItemConfiguration : IEntityTypeConfiguration<RepairOrderItem>
{
    public void Configure(EntityTypeBuilder<RepairOrderItem> builder)
    {
        builder.ToTable("RepairOrderItems", t =>
        {
            t.HasCheckConstraint("CK_RepairOrderItems_Quantity_Positive", "CAST(Quantity AS REAL) > 0");
        });

        builder.HasKey(i => i.Id);
        builder.Property(i => i.Quantity).IsRequired();

        builder.HasIndex(i => i.RepairOrderId);
        builder.HasIndex(i => i.MaterialId);

        builder.HasOne(i => i.RepairOrder)
            .WithMany(r => r.Items)
            .HasForeignKey(i => i.RepairOrderId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(i => i.Material)
            .WithMany(m => m.RepairOrderItems)
            .HasForeignKey(i => i.MaterialId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(i => i.Unit)
            .WithMany(u => u.RepairOrderItems)
            .HasForeignKey(i => i.UnitId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class StockTransactionConfiguration : IEntityTypeConfiguration<StockTransaction>
{
    public void Configure(EntityTypeBuilder<StockTransaction> builder)
    {
        builder.ToTable("StockTransactions");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.DeltaQuantity).IsRequired();
        builder.Property(s => s.BalanceAfter).IsRequired();
        builder.Property(s => s.UnitShortName).IsRequired().HasMaxLength(20);
        builder.Property(s => s.OperationType).IsRequired();
        builder.Property(s => s.Comment).HasMaxLength(500);
        builder.Property(s => s.CreatedAt).IsRequired();

        builder.HasIndex(s => new { s.MaterialId, s.CreatedAt });

        builder.HasOne(s => s.Material)
            .WithMany(m => m.StockTransactions)
            .HasForeignKey(s => s.MaterialId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(s => s.RepairOrder)
            .WithMany()
            .HasForeignKey(s => s.RepairOrderId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}


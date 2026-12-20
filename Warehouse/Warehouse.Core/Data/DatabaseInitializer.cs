using Microsoft.EntityFrameworkCore;
using Warehouse.Core.Domain.Entities;
using Warehouse.Core.Domain.Enums;

namespace Warehouse.Core.Data;

public sealed class DatabaseInitializer(
    IDbContextFactory<WarehouseDbContext> dbContextFactory,
    WarehouseDatabaseOptions options,
    TimeProvider timeProvider) : IDatabaseInitializer
{
    public async Task InitializeAsync(bool seedSampleData = true, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(options.ConnectionString) && !string.IsNullOrWhiteSpace(options.DatabasePath))
        {
            var directory = Path.GetDirectoryName(options.DatabasePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await db.Database.EnsureCreatedAsync(cancellationToken);
        await EnsureSchemaUpgradesAsync(db, cancellationToken);

        if (!seedSampleData)
        {
            return;
        }

        if (await db.MeasurementUnits.AnyAsync(cancellationToken))
        {
            return;
        }

        await SeedAsync(db, cancellationToken);
    }

    private static async Task EnsureSchemaUpgradesAsync(WarehouseDbContext db, CancellationToken cancellationToken)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
        }

        var hasIsArchived = false;
        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "PRAGMA table_info(RepairOrders);";
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var columnName = reader.GetString(1);
                if (string.Equals(columnName, "IsArchived", StringComparison.OrdinalIgnoreCase))
                {
                    hasIsArchived = true;
                    break;
                }
            }
        }

        if (!hasIsArchived)
        {
            await db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE RepairOrders ADD COLUMN IsArchived INTEGER NOT NULL DEFAULT 0;",
                cancellationToken);
            await db.Database.ExecuteSqlRawAsync(
                "CREATE INDEX IF NOT EXISTS IX_RepairOrders_Status_IsArchived_ClosedAt ON RepairOrders (Status, IsArchived, ClosedAt);",
                cancellationToken);
        }
    }

    private async Task SeedAsync(WarehouseDbContext db, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetLocalNow().DateTime;

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var pcs = new MeasurementUnit { Name = "Штука", ShortName = "шт.", DecimalPlaces = 0, FactorToBase = 1m };
        var pack = new MeasurementUnit { Name = "Упаковка", ShortName = "уп.", DecimalPlaces = 0, FactorToBase = 1m };
        var meter = new MeasurementUnit { Name = "Метр", ShortName = "м", DecimalPlaces = 2, FactorToBase = 1m };
        var kg = new MeasurementUnit { Name = "Кілограм", ShortName = "кг", DecimalPlaces = 3, FactorToBase = 1m };
        var liter = new MeasurementUnit { Name = "Літр", ShortName = "л", DecimalPlaces = 2, FactorToBase = 1m };

        db.MeasurementUnits.AddRange(pcs, pack, meter, kg, liter);
        await db.SaveChangesAsync(cancellationToken);

        var cm = new MeasurementUnit { Name = "Сантиметр", ShortName = "см", DecimalPlaces = 1, BaseUnitId = meter.Id, FactorToBase = 0.01m };
        var mm = new MeasurementUnit { Name = "Міліметр", ShortName = "мм", DecimalPlaces = 0, BaseUnitId = meter.Id, FactorToBase = 0.001m };
        var gram = new MeasurementUnit { Name = "Грам", ShortName = "г", DecimalPlaces = 0, BaseUnitId = kg.Id, FactorToBase = 0.001m };
        var ml = new MeasurementUnit { Name = "Мілілітр", ShortName = "мл", DecimalPlaces = 0, BaseUnitId = liter.Id, FactorToBase = 0.001m };

        db.MeasurementUnits.AddRange(cm, mm, gram, ml);

        var catElectric = new Category { Name = "Електрика та кабелі", ColorHex = "#3B82F6", SortOrder = 0 };
        var catFasteners = new Category { Name = "Кріплення та витратники", ColorHex = "#10B981", SortOrder = 1 };
        var catLubricants = new Category { Name = "Мастильні матеріали та рідини", ColorHex = "#F59E0B", SortOrder = 2 };

        db.Categories.AddRange(catElectric, catFasteners, catLubricants);

        var eqGenerator = new Equipment { Name = "Генератор дизельний Hyundai DHY 8000SE", Notes = "Резервне живлення цеху №1" };
        var eqCompressor = new Equipment { Name = "Компресор гвинтовий Atlas Copco GA 15", Notes = "Пневмолінія основна" };
        var eqForklift = new Equipment { Name = "Навантажувач вилковий Toyota 8FG25", Notes = "Складський майданчик" };

        db.Equipment.AddRange(eqGenerator, eqCompressor, eqForklift);

        var asgBrigade = new Assignee { Name = "Бригада №1 (Електромонтаж)", Notes = "Планові та аварійні роботи" };
        var asgKovalenko = new Assignee { Name = "Коваленко Олександр Петрович", Notes = "Старший механік" };
        var asgMelnyk = new Assignee { Name = "Мельник Сергій Іванович", Notes = "Слюсар-ремонтник" };

        db.Assignees.AddRange(asgBrigade, asgKovalenko, asgMelnyk);
        await db.SaveChangesAsync(cancellationToken);

        var cable = new Material { Name = "Кабель ВВГнг 3×2.5", CategoryId = catElectric.Id, UnitId = meter.Id, Quantity = 125.50m };
        var heatShrink = new Material { Name = "Термоусадочна трубка Ø8 мм", CategoryId = catElectric.Id, UnitId = meter.Id, Quantity = 18.00m };
        var breaker = new Material { Name = "Автоматичний вимикач 16А", CategoryId = catElectric.Id, UnitId = pcs.Id, Quantity = 24m };
        var bolt = new Material { Name = "Болт М8×40 оцинкований", CategoryId = catFasteners.Id, UnitId = pcs.Id, Quantity = 350m };
        var zipTie = new Material { Name = "Хомут кабельний 4.8×200 (100 шт.)", CategoryId = catFasteners.Id, UnitId = pack.Id, Quantity = 12m };
        var electrodes = new Material { Name = "Електроди зварювальні Ø3 мм", CategoryId = catFasteners.Id, UnitId = kg.Id, Quantity = 14.500m };
        var motorOil = new Material { Name = "Моторна олива 10W-40", CategoryId = catLubricants.Id, UnitId = liter.Id, Quantity = 42.50m };
        var grease = new Material { Name = "Мастило літієве Літол-24", CategoryId = catLubricants.Id, UnitId = kg.Id, Quantity = 6.250m };
        var coolant = new Material { Name = "Охолоджувальна рідина G12+", CategoryId = catLubricants.Id, UnitId = liter.Id, Quantity = 19.00m };

        var materials = new[] { cable, heatShrink, breaker, bolt, zipTie, electrodes, motorOil, grease, coolant };
        db.Materials.AddRange(materials);
        await db.SaveChangesAsync(cancellationToken);

        var unitMap = new Dictionary<int, string>
        {
            [pcs.Id] = pcs.ShortName,
            [pack.Id] = pack.ShortName,
            [meter.Id] = meter.ShortName,
            [kg.Id] = kg.ShortName,
            [liter.Id] = liter.ShortName
        };

        var seedBaseDate = now.AddDays(-45);
        foreach (var mat in materials)
        {
            db.StockTransactions.Add(new StockTransaction
            {
                MaterialId = mat.Id,
                DeltaQuantity = mat.Quantity,
                BalanceAfter = mat.Quantity,
                UnitShortName = unitMap[mat.UnitId],
                OperationType = StockOperationType.InitialBalance,
                Comment = "Початкове введення залишків",
                CreatedAt = seedBaseDate
            });
        }

        var year = now.Year;

        var prevClosedOrder = new RepairOrder
        {
            OrderNumber = $"РВ-{year}-0001",
            Status = RepairOrderStatus.Closed,
            AssigneeId = asgKovalenko.Id,
            EquipmentId = eqGenerator.Id,
            Description = "Планове ТО дизельного генератора (попередній період)",
            CreatedAt = now.AddDays(-39),
            ClosedAt = now.AddDays(-38),
            Items =
            [
                new RepairOrderItem { MaterialId = motorOil.Id, UnitId = liter.Id, Quantity = 4.50m },
                new RepairOrderItem { MaterialId = bolt.Id, UnitId = pcs.Id, Quantity = 12m }
            ]
        };

        var currentClosedOrder1 = new RepairOrder
        {
            OrderNumber = $"РВ-{year}-0002",
            Status = RepairOrderStatus.Closed,
            AssigneeId = asgBrigade.Id,
            EquipmentId = eqCompressor.Id,
            Description = "Заміна силової проводки та пускового автомата компресора",
            CreatedAt = now.AddDays(-13),
            ClosedAt = now.AddDays(-12),
            Items =
            [
                new RepairOrderItem { MaterialId = cable.Id, UnitId = cm.Id, Quantity = 250m },
                new RepairOrderItem { MaterialId = heatShrink.Id, UnitId = cm.Id, Quantity = 80m },
                new RepairOrderItem { MaterialId = breaker.Id, UnitId = pcs.Id, Quantity = 2m }
            ]
        };

        var currentClosedOrder2 = new RepairOrder
        {
            OrderNumber = $"РВ-{year}-0003",
            Status = RepairOrderStatus.Closed,
            AssigneeId = asgMelnyk.Id,
            EquipmentId = eqForklift.Id,
            Description = "Долив технічних рідин та змащення вузлів щогли навантажувача",
            CreatedAt = now.AddDays(-6),
            ClosedAt = now.AddDays(-5),
            Items =
            [
                new RepairOrderItem { MaterialId = motorOil.Id, UnitId = ml.Id, Quantity = 1500m },
                new RepairOrderItem { MaterialId = grease.Id, UnitId = gram.Id, Quantity = 450m },
                new RepairOrderItem { MaterialId = coolant.Id, UnitId = liter.Id, Quantity = 3.00m }
            ]
        };

        var draftOrder = new RepairOrder
        {
            OrderNumber = $"РВ-{year}-0004",
            Status = RepairOrderStatus.Active,
            AssigneeId = asgBrigade.Id,
            EquipmentId = eqGenerator.Id,
            Description = "Діагностика клемної коробки та заміна кріплення кожуха",
            CreatedAt = now.AddDays(-1),
            ClosedAt = null,
            Items =
            [
                new RepairOrderItem { MaterialId = cable.Id, UnitId = cm.Id, Quantity = 150m },
                new RepairOrderItem { MaterialId = bolt.Id, UnitId = pcs.Id, Quantity = 8m },
                new RepairOrderItem { MaterialId = zipTie.Id, UnitId = pack.Id, Quantity = 1m }
            ]
        };

        db.RepairOrders.AddRange(prevClosedOrder, currentClosedOrder1, currentClosedOrder2, draftOrder);
        await db.SaveChangesAsync(cancellationToken);

        db.StockTransactions.AddRange(
            new StockTransaction
            {
                MaterialId = motorOil.Id,
                DeltaQuantity = -4.50m,
                BalanceAfter = motorOil.Quantity + 1.50m,
                UnitShortName = liter.ShortName,
                OperationType = StockOperationType.RepairWriteOff,
                RepairOrderId = prevClosedOrder.Id,
                Comment = $"Списання за відомістю № {prevClosedOrder.OrderNumber}",
                CreatedAt = prevClosedOrder.ClosedAt!.Value
            },
            new StockTransaction
            {
                MaterialId = bolt.Id,
                DeltaQuantity = -12m,
                BalanceAfter = bolt.Quantity,
                UnitShortName = pcs.ShortName,
                OperationType = StockOperationType.RepairWriteOff,
                RepairOrderId = prevClosedOrder.Id,
                Comment = $"Списання за відомістю № {prevClosedOrder.OrderNumber}",
                CreatedAt = prevClosedOrder.ClosedAt!.Value
            },
            new StockTransaction
            {
                MaterialId = cable.Id,
                DeltaQuantity = -2.50m,
                BalanceAfter = cable.Quantity,
                UnitShortName = meter.ShortName,
                OperationType = StockOperationType.RepairWriteOff,
                RepairOrderId = currentClosedOrder1.Id,
                Comment = $"Списання за відомістю № {currentClosedOrder1.OrderNumber}",
                CreatedAt = currentClosedOrder1.ClosedAt!.Value
            },
            new StockTransaction
            {
                MaterialId = heatShrink.Id,
                DeltaQuantity = -0.80m,
                BalanceAfter = heatShrink.Quantity,
                UnitShortName = meter.ShortName,
                OperationType = StockOperationType.RepairWriteOff,
                RepairOrderId = currentClosedOrder1.Id,
                Comment = $"Списання за відомістю № {currentClosedOrder1.OrderNumber}",
                CreatedAt = currentClosedOrder1.ClosedAt!.Value
            },
            new StockTransaction
            {
                MaterialId = breaker.Id,
                DeltaQuantity = -2m,
                BalanceAfter = breaker.Quantity,
                UnitShortName = pcs.ShortName,
                OperationType = StockOperationType.RepairWriteOff,
                RepairOrderId = currentClosedOrder1.Id,
                Comment = $"Списання за відомістю № {currentClosedOrder1.OrderNumber}",
                CreatedAt = currentClosedOrder1.ClosedAt!.Value
            },
            new StockTransaction
            {
                MaterialId = motorOil.Id,
                DeltaQuantity = -1.50m,
                BalanceAfter = motorOil.Quantity,
                UnitShortName = liter.ShortName,
                OperationType = StockOperationType.RepairWriteOff,
                RepairOrderId = currentClosedOrder2.Id,
                Comment = $"Списання за відомістю № {currentClosedOrder2.OrderNumber}",
                CreatedAt = currentClosedOrder2.ClosedAt!.Value
            },
            new StockTransaction
            {
                MaterialId = grease.Id,
                DeltaQuantity = -0.450m,
                BalanceAfter = grease.Quantity,
                UnitShortName = kg.ShortName,
                OperationType = StockOperationType.RepairWriteOff,
                RepairOrderId = currentClosedOrder2.Id,
                Comment = $"Списання за відомістю № {currentClosedOrder2.OrderNumber}",
                CreatedAt = currentClosedOrder2.ClosedAt!.Value
            },
            new StockTransaction
            {
                MaterialId = coolant.Id,
                DeltaQuantity = -3.00m,
                BalanceAfter = coolant.Quantity,
                UnitShortName = liter.ShortName,
                OperationType = StockOperationType.RepairWriteOff,
                RepairOrderId = currentClosedOrder2.Id,
                Comment = $"Списання за відомістю № {currentClosedOrder2.OrderNumber}",
                CreatedAt = currentClosedOrder2.ClosedAt!.Value
            });

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}


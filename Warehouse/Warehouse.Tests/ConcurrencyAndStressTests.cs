using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Warehouse.Core.Common;
using Warehouse.Core.Contracts.Analytics;
using Warehouse.Core.Contracts.RepairOrders;
using Warehouse.Core.Contracts.Stock;
using Warehouse.Core.Domain.Enums;
using Xunit;
using Xunit.Abstractions;

namespace Warehouse.Tests;

public sealed class ConcurrencyAndStressTests(ITestOutputHelper output)
{
    [Fact]
    public async Task CloseOrder_ConcurrentCompetingOrders_AllowsOnlyOneAndNeverNegativeStock()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);

        var units = await harness.Dictionaries.GetUnitsAsync();
        var meter = units.Single(u => u.ShortName == "м");
        var cm = units.Single(u => u.ShortName == "см");
        var categories = await harness.Dictionaries.GetCategoriesAsync();
        var assignees = await harness.Dictionaries.GetAssigneesAsync();

        // Створення матеріалу із залишком рівно 10.00 м
        var cable = (await harness.Stock.CreateMaterialAsync(
            new CreateMaterialRequest("Кабель дефіцитний для тесту паралельності", categories[0].Id, meter.Id, 10m))).Value;

        // 5 активних відомостей, кожна вимагає 600 см (= 6.00 м) — одночасно закритися може лише 1
        var orderIds = new List<int>(5);
        for (var i = 1; i <= 5; i++)
        {
            var draft = (await harness.RepairOrders.CreateDraftAsync(new SaveRepairOrderRequest(
                $"РВ-RACE-{i:D2}",
                assignees[0].Id,
                null,
                $"Конкурентна заявка #{i}",
                [new RepairOrderItemRequest(cable.Id, cm.Id, 600m)]))).Value;
            orderIds.Add(draft.Id);
        }

        var results = await Task.WhenAll(orderIds.Select(id => harness.RepairOrders.CloseOrderAsync(id)));

        var succeeded = results.Where(r => r.IsSuccess).ToList();
        var failed = results.Where(r => r.IsFailure).ToList();

        output.WriteLine($"[CONCURRENCY] CloseOrder конкурентні 5 заявок: успішно={succeeded.Count}, відхилено={failed.Count}");
        foreach (var f in failed)
        {
            output.WriteLine($"  Відхилення: {f.Error?.Code} — {f.Error?.Message}");
        }

        Assert.Single(succeeded);
        Assert.Equal(4, failed.Count);
        Assert.All(failed, f => Assert.Equal(ErrorCode.InsufficientStock, f.Error!.Code));

        var afterMaterial = await harness.Stock.GetMaterialByIdAsync(cable.Id);
        Assert.NotNull(afterMaterial);
        Assert.Equal(4m, afterMaterial!.Quantity);
        Assert.True(afterMaterial.Quantity >= 0m);

        var writeOffs = await harness.Analytics.GetStockTransactionsAsync(
            new StockTransactionFilter(MaterialId: cable.Id, OperationType: StockOperationType.RepairWriteOff));
        var tx = Assert.Single(writeOffs);
        Assert.Equal(-6m, tx.DeltaQuantity);
        Assert.Equal(4m, tx.BalanceAfter);
    }

    [Fact]
    public async Task CloseOrder_SameOrderInvokedConcurrently_ClosesOnce()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);

        var units = await harness.Dictionaries.GetUnitsAsync();
        var meter = units.Single(u => u.ShortName == "м");
        var categories = await harness.Dictionaries.GetCategoriesAsync();
        var assignees = await harness.Dictionaries.GetAssigneesAsync();

        var material = (await harness.Stock.CreateMaterialAsync(
            new CreateMaterialRequest("Кабель для тесту повторного закриття", categories[0].Id, meter.Id, 10m))).Value;

        var draft = (await harness.RepairOrders.CreateDraftAsync(new SaveRepairOrderRequest(
            "РВ-DOUBLE-CLOSE",
            assignees[0].Id,
            null,
            "Паралельне закриття однієї відомості",
            [new RepairOrderItemRequest(material.Id, meter.Id, 4m)]))).Value;

        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => harness.RepairOrders.CloseOrderAsync(draft.Id)));

        var succeeded = results.Where(r => r.IsSuccess).ToList();
        var failed = results.Where(r => r.IsFailure).ToList();

        output.WriteLine($"[CONCURRENCY] CloseOrder однієї відомості x5: успішно={succeeded.Count}, відхилено={failed.Count}");

        Assert.Single(succeeded);
        Assert.Equal(4, failed.Count);
        Assert.All(failed, f => Assert.Equal(ErrorCode.OrderAlreadyClosed, f.Error!.Code));

        var afterMaterial = await harness.Stock.GetMaterialByIdAsync(material.Id);
        Assert.Equal(6m, afterMaterial!.Quantity);
    }

    [Fact]
    public async Task SqliteWal_ConcurrentReadsAndSequentialWrites_StayConsistent()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);

        // Перевіряємо, що реально увімкнено WAL
        await using (var db = await harness.DbContextFactory.CreateDbContextAsync())
        {
            var conn = db.Database.GetDbConnection();
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode;";
            var mode = (await cmd.ExecuteScalarAsync())?.ToString();
            Assert.Equal("wal", mode, ignoreCase: true);
        }

        var material = (await harness.Stock.GetMaterialsAsync()).First();
        var initialQty = material.Quantity;
        const int writeSteps = 30;

        var writerTask = Task.Run(async () =>
        {
            for (var i = 1; i <= writeSteps; i++)
            {
                var res = await harness.Stock.AdjustQuantityAsync(material.Id, initialQty + i, $"WAL запис #{i}");
                Assert.True(res.IsSuccess);
            }
        });

        var readerTasks = Enumerable.Range(0, 8).Select(readerIndex => Task.Run(async () =>
        {
            for (var i = 0; i < 6; i++)
            {
                var catalog = await harness.Stock.GetCatalogAsync();
                Assert.NotEmpty(catalog);

                var mats = await harness.Stock.GetMaterialsAsync();
                Assert.NotEmpty(mats);

                var orders = await harness.RepairOrders.GetOrdersAsync();
                Assert.NotEmpty(orders);

                var analytics = await harness.Analytics.GetConsumptionAnalyticsAsync(
                    new DateTime(2026, 5, 1),
                    new DateTime(2026, 6, 30));
                Assert.True(analytics.IsSuccess);
            }

            output.WriteLine($"[WAL] Читач #{readerIndex + 1} завершив без помилок.");
        })).ToArray();

        await Task.WhenAll([writerTask, .. readerTasks]);

        var finalMaterial = await harness.Stock.GetMaterialByIdAsync(material.Id);
        Assert.Equal(initialQty + writeSteps, finalMaterial!.Quantity);

        var txs = await harness.Analytics.GetStockTransactionsAsync(new StockTransactionFilter(MaterialId: material.Id));
        Assert.True(txs.Count >= writeSteps);
        Assert.Equal(finalMaterial.Quantity, txs[0].BalanceAfter);
    }

    [Fact]
    public async Task StockService_ConcurrentDeltaAdjustments_NoLostUpdatesOrErrors()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);

        var units = await harness.Dictionaries.GetUnitsAsync();
        var pcs = units.Single(u => u.ShortName == "шт.");
        var categories = await harness.Dictionaries.GetCategoriesAsync();

        var material = (await harness.Stock.CreateMaterialAsync(
            new CreateMaterialRequest("Болт для паралельного інкременту", categories[0].Id, pcs.Id, 100m))).Value;

        const int concurrentOps = 20;
        var results = await Task.WhenAll(
            Enumerable.Range(1, concurrentOps)
                .Select(i => harness.Stock.AdjustQuantityByDeltaAsync(material.Id, 1m, $"Паралельний +1 #{i}")));

        Assert.All(results, r => Assert.True(r.IsSuccess, r.Error?.Message));

        var finalMaterial = await harness.Stock.GetMaterialByIdAsync(material.Id);
        Assert.Equal(100m + concurrentOps, finalMaterial!.Quantity);

        var txs = await harness.Analytics.GetStockTransactionsAsync(new StockTransactionFilter(MaterialId: material.Id));
        var sumDeltas = txs.Sum(t => t.DeltaQuantity);
        Assert.Equal(finalMaterial.Quantity, sumDeltas);
    }

    [Fact]
    public async Task UndoRedo_Rapid210AdjustmentsAnd200PlusUndoRedo_MaintainsExactTransactionSync()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);
        await harness.Settings.SaveAsync(harness.Settings.Current with { UndoStackDepth = 200 });

        var units = await harness.Dictionaries.GetUnitsAsync();
        var pcs = units.Single(u => u.ShortName == "шт.");
        var categories = await harness.Dictionaries.GetCategoriesAsync();

        var material = (await harness.Stock.CreateMaterialAsync(
            new CreateMaterialRequest("Реле для стрес-тесту Undo/Redo", categories[0].Id, pcs.Id, 100m))).Value;

        // 1. 210 швидких коригувань (101 .. 310) -> стек Undo має обрізатися до 200
        for (var step = 1; step <= 210; step++)
        {
            var res = await harness.Stock.AdjustQuantityAsync(material.Id, 100m + step, $"Крок #{step}");
            Assert.True(res.IsSuccess);
        }

        Assert.Equal(200, harness.UndoRedo.UndoCount);
        Assert.Equal(0, harness.UndoRedo.RedoCount);
        Assert.Equal(310m, (await harness.Stock.GetMaterialByIdAsync(material.Id))!.Quantity);

        // 2. 200 операцій Undo підряд -> баланс має повернутися до 110
        for (var i = 0; i < 200; i++)
        {
            var undo = await harness.UndoRedo.UndoAsync();
            Assert.True(undo.IsSuccess, $"Undo #{i + 1} провалився: {undo.Error?.Message}");
        }

        Assert.Equal(0, harness.UndoRedo.UndoCount);
        Assert.Equal(200, harness.UndoRedo.RedoCount);
        Assert.Equal(110m, (await harness.Stock.GetMaterialByIdAsync(material.Id))!.Quantity);

        // 3. 200 операцій Redo підряд -> баланс має повернутися до 310
        for (var i = 0; i < 200; i++)
        {
            var redo = await harness.UndoRedo.RedoAsync();
            Assert.True(redo.IsSuccess, $"Redo #{i + 1} провалився: {redo.Error?.Message}");
        }

        Assert.Equal(200, harness.UndoRedo.UndoCount);
        Assert.Equal(0, harness.UndoRedo.RedoCount);
        Assert.Equal(310m, (await harness.Stock.GetMaterialByIdAsync(material.Id))!.Quantity);

        // 4. 60 чергувань Undo/Redo + масове перенесення категорії
        for (var i = 0; i < 30; i++)
        {
            Assert.True((await harness.UndoRedo.UndoAsync()).IsSuccess);
            Assert.True((await harness.UndoRedo.RedoAsync()).IsSuccess);
        }

        var targetCat = categories.First(c => c.Id != material.CategoryId);
        var moveRes = await harness.Stock.MoveMaterialsToCategoryAsync([material.Id], targetCat.Id);
        Assert.True(moveRes.IsSuccess);
        Assert.True((await harness.UndoRedo.UndoAsync()).IsSuccess);
        Assert.Equal(material.CategoryId, (await harness.Stock.GetMaterialByIdAsync(material.Id))!.CategoryId);
        Assert.True((await harness.UndoRedo.RedoAsync()).IsSuccess);
        Assert.Equal(targetCat.Id, (await harness.Stock.GetMaterialByIdAsync(material.Id))!.CategoryId);

        // 5. Повна перевірка інваріанта StockTransactions <-> Materials.Quantity
        await using var db = await harness.DbContextFactory.CreateDbContextAsync();
        var dbMaterial = await db.Materials.AsNoTracking().SingleAsync(m => m.Id == material.Id);
        var orderedTxs = await db.StockTransactions
            .AsNoTracking()
            .Where(t => t.MaterialId == material.Id)
            .OrderBy(t => t.Id)
            .ToListAsync();

        // 1 InitialBalance + 210 Adjustments + 200 Undo + 200 Redo + 60 interleaved = 671 транзакція
        Assert.Equal(671, orderedTxs.Count);

        var runningBalance = 0m;
        foreach (var tx in orderedTxs)
        {
            runningBalance += tx.DeltaQuantity;
            Assert.Equal(runningBalance, tx.BalanceAfter);
        }

        Assert.Equal(dbMaterial.Quantity, runningBalance);
        output.WriteLine($"[STRESS] Undo/Redo 671 транзакція перевірена без розсинхронізації. Фінальний баланс: {dbMaterial.Quantity}");
    }
}


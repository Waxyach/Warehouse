using Warehouse.Core.Common;
using Warehouse.Core.Contracts.Dictionaries;
using Warehouse.Core.Contracts.RepairOrders;
using Warehouse.Core.Contracts.Stock;
using Xunit;

namespace Warehouse.Tests;

public sealed class StockAndUndoRedoTests
{
    [Fact]
    public async Task QuickAdjustQuantity_RoundsToUnitPrecision_AndRejectsNegative()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);

        var materials = await harness.Stock.GetMaterialsAsync();
        var bolt = materials.Single(m => m.UnitShortName == "шт." && m.Name.Contains("Болт"));
        var cable = materials.Single(m => m.UnitShortName == "м" && m.Name.Contains("Кабель"));

        // Цілочисельна одиниця (0 знаків)
        var roundedInt = await harness.Stock.AdjustQuantityAsync(bolt.Id, 123.7m);
        Assert.True(roundedInt.IsSuccess);
        Assert.Equal(124m, roundedInt.Value.Quantity);

        // Дробова одиниця (2 знаки)
        var roundedFrac = await harness.Stock.AdjustQuantityAsync(cable.Id, 10.456m);
        Assert.True(roundedFrac.IsSuccess);
        Assert.Equal(10.46m, roundedFrac.Value.Quantity);

        // Від'ємний залишок заборонено
        var negative = await harness.Stock.AdjustQuantityAsync(cable.Id, -1m);
        Assert.True(negative.IsFailure);
        Assert.Equal(ErrorCode.Validation, negative.Error!.Code);
    }

    [Fact]
    public async Task UpdateMaterialUnit_CompatibleRecalculates_IncompatibleFollowsRule2A()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);

        var units = await harness.Dictionaries.GetUnitsAsync();
        var categories = await harness.Dictionaries.GetCategoriesAsync();
        var assignees = await harness.Dictionaries.GetAssigneesAsync();

        var meter = units.Single(u => u.ShortName == "м");
        var cm = units.Single(u => u.ShortName == "см");
        var pack = units.Single(u => u.ShortName == "уп.");

        // 1. Сумісна зміна: 2.5 м -> 250 см
        var mat = (await harness.Stock.CreateMaterialAsync(
            new CreateMaterialRequest("Провід ПВС 2×1.5", categories[0].Id, meter.Id, 2.5m))).Value;

        var compatibleUpdate = await harness.Stock.UpdateMaterialAsync(
            mat.Id,
            new UpdateMaterialRequest(mat.Name, mat.CategoryId, cm.Id));
        Assert.True(compatibleUpdate.IsSuccess);
        Assert.Equal(250m, compatibleUpdate.Value.Quantity);
        Assert.Equal(cm.Id, compatibleUpdate.Value.UnitId);

        // 2. Несумісна зміна при залишку > 0 -> заборонено
        var incompatibleNonZero = await harness.Stock.UpdateMaterialAsync(
            mat.Id,
            new UpdateMaterialRequest(mat.Name, mat.CategoryId, pack.Id));
        Assert.True(incompatibleNonZero.IsFailure);
        Assert.Equal(ErrorCode.IncompatibleUnit, incompatibleNonZero.Error!.Code);

        // 3. Обнуляємо залишок, матеріал не у відомостях -> несумісна зміна дозволена
        await harness.Stock.AdjustQuantityAsync(mat.Id, 0m);
        var incompatibleClean = await harness.Stock.UpdateMaterialAsync(
            mat.Id,
            new UpdateMaterialRequest(mat.Name, mat.CategoryId, pack.Id));
        Assert.True(incompatibleClean.IsSuccess);
        Assert.Equal(pack.Id, incompatibleClean.Value.UnitId);
        Assert.Equal(0m, incompatibleClean.Value.Quantity);

        // 4. Додаємо матеріал у чернетку відомості -> навіть при залишку 0 несумісна зміна заборонена
        var draft = await harness.RepairOrders.CreateDraftAsync(new SaveRepairOrderRequest(
            "РВ-TEST-UNIT",
            assignees[0].Id,
            null,
            null,
            [new RepairOrderItemRequest(mat.Id, pack.Id, 1m)]));
        Assert.True(draft.IsSuccess);

        var incompatibleUsed = await harness.Stock.UpdateMaterialAsync(
            mat.Id,
            new UpdateMaterialRequest(mat.Name, mat.CategoryId, meter.Id));
        Assert.True(incompatibleUsed.IsFailure);
        Assert.Equal(ErrorCode.IncompatibleUnit, incompatibleUsed.Error!.Code);
    }

    [Fact]
    public async Task UndoRedo_QuantityAndBulkMove_AndConflictProtectionAfterOrderClose()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);

        var categories = await harness.Dictionaries.GetCategoriesAsync();
        var materials = await harness.Stock.GetMaterialsAsync();
        var assignees = await harness.Dictionaries.GetAssigneesAsync();

        var m1 = materials[0];
        var m2 = materials[1];
        var originalQty = m1.Quantity;

        var stateChangedCount = 0;
        harness.UndoRedo.StateChanged += (_, _) => stateChangedCount++;

        // 1. Швидка зміна кількості
        var adj = await harness.Stock.AdjustQuantityAsync(m1.Id, originalQty + 10m);
        Assert.True(adj.IsSuccess);
        Assert.True(harness.UndoRedo.CanUndo);
        Assert.False(harness.UndoRedo.CanRedo);
        Assert.Contains(m1.Name, harness.UndoRedo.UndoDescription);

        // 2. Масове перенесення в іншу категорію
        var targetCat = categories.First(c => c.Id != m1.CategoryId);
        var moveRes = await harness.Stock.MoveMaterialsToCategoryAsync([m1.Id, m2.Id], targetCat.Id);
        Assert.True(moveRes.IsSuccess);
        Assert.True(moveRes.Value >= 1);

        // Undo перенесення
        var undoMove = await harness.UndoRedo.UndoAsync();
        Assert.True(undoMove.IsSuccess);
        var m1AfterUndoMove = await harness.Stock.GetMaterialByIdAsync(m1.Id);
        Assert.Equal(m1.CategoryId, m1AfterUndoMove!.CategoryId);

        // Redo перенесення
        var redoMove = await harness.UndoRedo.RedoAsync();
        Assert.True(redoMove.IsSuccess);
        var m1AfterRedoMove = await harness.Stock.GetMaterialByIdAsync(m1.Id);
        Assert.Equal(targetCat.Id, m1AfterRedoMove!.CategoryId);

        // Undo перенесення, потім Undo кількості
        Assert.True((await harness.UndoRedo.UndoAsync()).IsSuccess);
        Assert.True((await harness.UndoRedo.UndoAsync()).IsSuccess);
        var m1Restored = await harness.Stock.GetMaterialByIdAsync(m1.Id);
        Assert.Equal(originalQty, m1Restored!.Quantity);

        // Redo кількості -> тепер кількість = originalQty + 10
        Assert.True((await harness.UndoRedo.RedoAsync()).IsSuccess);
        Assert.True(stateChangedCount > 0);

        // Закриваємо ремонтну відомість, що змінює залишок m1 на складі -> Undo має повернути UndoConflict
        var order = (await harness.RepairOrders.CreateDraftAsync(new SaveRepairOrderRequest(
            "РВ-CONFLICT-01",
            assignees[0].Id,
            null,
            "Тест конфлікту Undo",
            [new RepairOrderItemRequest(m1.Id, m1.UnitId, 1m)]))).Value;

        var closed = await harness.RepairOrders.CloseOrderAsync(order.Id);
        Assert.True(closed.IsSuccess);

        var conflictUndo = await harness.UndoRedo.UndoAsync();
        Assert.True(conflictUndo.IsFailure);
        Assert.Equal(ErrorCode.UndoConflict, conflictUndo.Error!.Code);
    }
}


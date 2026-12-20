using Warehouse.Core.Common;
using Warehouse.Core.Contracts.Dictionaries;
using Warehouse.Core.Contracts.RepairOrders;
using Warehouse.Core.Contracts.Stock;
using Xunit;

namespace Warehouse.Tests;

public sealed class UnitConversionAndDictionaryTests
{
    [Fact]
    public async Task UnitConversion_CompatibleUnitsConvertAccurately_AndIncompatibleAreBlocked()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);

        var units = await harness.Dictionaries.GetUnitsAsync();
        var meter = units.Single(u => u.ShortName == "м");
        var cm = units.Single(u => u.ShortName == "см");
        var mm = units.Single(u => u.ShortName == "мм");
        var kg = units.Single(u => u.ShortName == "кг");
        var gram = units.Single(u => u.ShortName == "г");
        var pack = units.Single(u => u.ShortName == "уп.");

        var mToCm = await harness.Stock.ConvertQuantityAsync(2.5m, meter.Id, cm.Id);
        Assert.True(mToCm.IsSuccess);
        Assert.Equal(250m, mToCm.Value);

        var mmToM = await harness.Stock.ConvertQuantityAsync(1750m, mm.Id, meter.Id);
        Assert.True(mmToM.IsSuccess);
        Assert.Equal(1.75m, mmToM.Value);

        var gToKg = await harness.Stock.ConvertQuantityAsync(450m, gram.Id, kg.Id);
        Assert.True(gToKg.IsSuccess);
        Assert.Equal(0.450m, gToKg.Value);

        var incompatible = await harness.Stock.ConvertQuantityAsync(3m, pack.Id, meter.Id);
        Assert.True(incompatible.IsFailure);
        Assert.Equal(ErrorCode.IncompatibleUnit, incompatible.Error!.Code);
    }

    [Fact]
    public async Task MeasurementUnit_CyclicReference_DirectAndMultiHop_IsRejected()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: false);

        var u1 = (await harness.Dictionaries.CreateUnitAsync(new SaveMeasurementUnitRequest("Кілометр", "км", 3))).Value;
        var u2 = (await harness.Dictionaries.CreateUnitAsync(new SaveMeasurementUnitRequest("Метр", "м", 2, u1.Id, 0.001m))).Value;
        var u3 = (await harness.Dictionaries.CreateUnitAsync(new SaveMeasurementUnitRequest("Сантиметр", "см", 1, u2.Id, 0.01m))).Value;

        // Прямий цикл: u1 -> u1
        var selfCycle = await harness.Dictionaries.UpdateUnitAsync(
            u1.Id,
            new SaveMeasurementUnitRequest("Кілометр", "км", 3, u1.Id, 1m));
        Assert.True(selfCycle.IsFailure);
        Assert.Equal(ErrorCode.CyclicUnitReference, selfCycle.Error!.Code);

        // Багатокроковий цикл: u1 -> u3 (-> u2 -> u1)
        var multiHopCycle = await harness.Dictionaries.UpdateUnitAsync(
            u1.Id,
            new SaveMeasurementUnitRequest("Кілометр", "км", 3, u3.Id, 100000m));
        Assert.True(multiHopCycle.IsFailure);
        Assert.Equal(ErrorCode.CyclicUnitReference, multiHopCycle.Error!.Code);
    }

    [Fact]
    public async Task Categories_Reorder_UpdatesSortOrder()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);

        var categories = await harness.Dictionaries.GetCategoriesAsync();
        Assert.Equal(3, categories.Count);

        var reversedIds = categories.Select(c => c.Id).Reverse().ToList();
        var reorderResult = await harness.Dictionaries.ReorderCategoriesAsync(reversedIds);
        Assert.True(reorderResult.IsSuccess);

        var updated = await harness.Dictionaries.GetCategoriesAsync();
        Assert.Equal(reversedIds, updated.Select(c => c.Id).ToList());
    }

    [Fact]
    public async Task ReferentialIntegrity_UsedDictionariesCannotBeDeleted_AndUnusedCanBeDeleted()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);

        var categories = await harness.Dictionaries.GetCategoriesAsync();
        var units = await harness.Dictionaries.GetUnitsAsync();
        var equipment = await harness.Dictionaries.GetEquipmentAsync();
        var assignees = await harness.Dictionaries.GetAssigneesAsync();

        // Використовувані записи заблоковані
        Assert.False(categories[0].CanDelete);
        var delUsedCat = await harness.Dictionaries.DeleteCategoryAsync(categories[0].Id);
        Assert.Equal(ErrorCode.InUse, delUsedCat.Error!.Code);

        var meter = units.Single(u => u.ShortName == "м");
        Assert.False(meter.CanDelete);
        var delUsedUnit = await harness.Dictionaries.DeleteUnitAsync(meter.Id);
        Assert.Equal(ErrorCode.InUse, delUsedUnit.Error!.Code);

        Assert.False(equipment[0].CanDelete);
        var delUsedEq = await harness.Dictionaries.DeleteEquipmentAsync(equipment[0].Id);
        Assert.Equal(ErrorCode.InUse, delUsedEq.Error!.Code);

        Assert.False(assignees[0].CanDelete);
        var delUsedAsg = await harness.Dictionaries.DeleteAssigneeAsync(assignees[0].Id);
        Assert.Equal(ErrorCode.InUse, delUsedAsg.Error!.Code);

        // Нові невикористовувані записи можна видалити
        var freeCat = (await harness.Dictionaries.CreateCategoryAsync(new SaveCategoryRequest("Тимчасова", "#8B5CF6"))).Value;
        Assert.True((await harness.Dictionaries.CanDeleteCategoryAsync(freeCat.Id)).CanDelete);
        Assert.True((await harness.Dictionaries.DeleteCategoryAsync(freeCat.Id)).IsSuccess);

        var freeUnit = (await harness.Dictionaries.CreateUnitAsync(new SaveMeasurementUnitRequest("Рулон", "рул.", 0))).Value;
        Assert.True((await harness.Dictionaries.CanDeleteUnitAsync(freeUnit.Id)).CanDelete);
        Assert.True((await harness.Dictionaries.DeleteUnitAsync(freeUnit.Id)).IsSuccess);

        var freeEq = (await harness.Dictionaries.CreateEquipmentAsync(new SaveEquipmentRequest("Зварювальний інвертор"))).Value;
        Assert.True((await harness.Dictionaries.CanDeleteEquipmentAsync(freeEq.Id)).CanDelete);
        Assert.True((await harness.Dictionaries.DeleteEquipmentAsync(freeEq.Id)).IsSuccess);

        var freeAsg = (await harness.Dictionaries.CreateAssigneeAsync(new SaveAssigneeRequest("Бригада №2"))).Value;
        Assert.True((await harness.Dictionaries.CanDeleteAssigneeAsync(freeAsg.Id)).CanDelete);
        Assert.True((await harness.Dictionaries.DeleteAssigneeAsync(freeAsg.Id)).IsSuccess);
    }

    [Fact]
    public async Task CyrillicCaseInsensitiveUniqueness_IsEnforced()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: false);

        var first = await harness.Dictionaries.CreateCategoryAsync(new SaveCategoryRequest("Ізоляція", "#3B82F6"));
        Assert.True(first.IsSuccess);

        var duplicateLower = await harness.Dictionaries.CreateCategoryAsync(new SaveCategoryRequest("ізоляція", "#10B981"));
        Assert.True(duplicateLower.IsFailure);
        Assert.Equal(ErrorCode.Duplicate, duplicateLower.Error!.Code);

        var unit = (await harness.Dictionaries.CreateUnitAsync(new SaveMeasurementUnitRequest("Штука", "шт.", 0))).Value;
        var mat1 = await harness.Stock.CreateMaterialAsync(new CreateMaterialRequest("Ізострічка ПВХ", first.Value.Id, unit.Id, 5m));
        Assert.True(mat1.IsSuccess);

        var matDup = await harness.Stock.CreateMaterialAsync(new CreateMaterialRequest("ізострічка пвх", first.Value.Id, unit.Id, 2m));
        Assert.True(matDup.IsFailure);
        Assert.Equal(ErrorCode.Duplicate, matDup.Error!.Code);

        // Перевіряємо пошук без урахування регістру кирилиці
        var found = await harness.Stock.GetMaterialsAsync(new StockFilter(SearchText: "ізострічка"));
        Assert.Single(found);
    }
}


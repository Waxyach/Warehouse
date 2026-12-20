using Warehouse.Core.Common;
using Warehouse.Core.Contracts.Analytics;
using Warehouse.Core.Contracts.Dictionaries;
using Warehouse.Core.Contracts.RepairOrders;
using Warehouse.Core.Contracts.Stock;
using Warehouse.Core.Domain.Entities;
using Warehouse.Core.Domain.Enums;
using Warehouse.Core.Domain.Services;
using Xunit;

namespace Warehouse.Tests;

public sealed class BoundaryAndEdgeCaseTests
{
    [Fact]
    public void UnitConverter_SmallLargeRoundTripAndDecimalPlacesRounding()
    {
        var km = new MeasurementUnit { Id = 1, Name = "Кілометр", ShortName = "км", DecimalPlaces = 4, FactorToBase = 1m };
        var m = new MeasurementUnit { Id = 2, Name = "Метр", ShortName = "м", DecimalPlaces = 2, BaseUnitId = 1, FactorToBase = 0.001m };
        var dm = new MeasurementUnit { Id = 3, Name = "Дециметр", ShortName = "дм", DecimalPlaces = 2, BaseUnitId = 2, FactorToBase = 0.1m };
        var cm = new MeasurementUnit { Id = 4, Name = "Сантиметр", ShortName = "см", DecimalPlaces = 1, BaseUnitId = 3, FactorToBase = 0.1m };
        var mm = new MeasurementUnit { Id = 5, Name = "Міліметр", ShortName = "мм", DecimalPlaces = 0, BaseUnitId = 4, FactorToBase = 0.1m };
        var pcs = new MeasurementUnit { Id = 6, Name = "Штука", ShortName = "шт.", DecimalPlaces = 0, FactorToBase = 1m };
        var kg = new MeasurementUnit { Id = 7, Name = "Кілограм", ShortName = "кг", DecimalPlaces = 3, FactorToBase = 1m };

        var map = new Dictionary<int, MeasurementUnit>
        {
            [km.Id] = km, [m.Id] = m, [dm.Id] = dm, [cm.Id] = cm, [mm.Id] = mm, [pcs.Id] = pcs, [kg.Id] = kg
        };

        // 1. 4-рівнева ієрархія
        Assert.Equal(km.Id, UnitConverter.GetRootUnitId(mm.Id, map));
        Assert.Equal(0.000001m, UnitConverter.GetFactorToRoot(mm.Id, map));
        Assert.True(UnitConverter.AreCompatible(km.Id, mm.Id, map));
        Assert.False(UnitConverter.AreCompatible(mm.Id, pcs.Id, map));

        // 2. Дуже малі та великі значення
        var tiny = UnitConverter.Convert(0.0001m, km.Id, mm.Id, map, roundToTargetPrecision: false);
        Assert.True(tiny.IsSuccess);
        Assert.Equal(100m, tiny.Value);

        var large = UnitConverter.Convert(999_999_999.9999m, m.Id, m.Id, map, roundToTargetPrecision: false);
        Assert.True(large.IsSuccess);
        Assert.Equal(999_999_999.9999m, large.Value);

        var largeToKm = UnitConverter.Convert(1_000_000m, m.Id, km.Id, map, roundToTargetPrecision: true);
        Assert.True(largeToKm.IsSuccess);
        Assert.Equal(1_000m, largeToKm.Value);

        // 3. 100 циклів зворотних конвертацій м -> см -> мм -> см -> м без накопичення похибки
        var qty = 123.45m;
        for (var i = 0; i < 100; i++)
        {
            qty = UnitConverter.Convert(qty, m.Id, cm.Id, map, roundToTargetPrecision: false).Value;
            qty = UnitConverter.Convert(qty, cm.Id, mm.Id, map, roundToTargetPrecision: false).Value;
            qty = UnitConverter.Convert(qty, mm.Id, cm.Id, map, roundToTargetPrecision: false).Value;
            qty = UnitConverter.Convert(qty, cm.Id, m.Id, map, roundToTargetPrecision: false).Value;
        }
        Assert.Equal(123.45m, qty);

        // 4. MidpointRounding.AwayFromZero для DecimalPlaces 0..4
        Assert.Equal(3m, pcs.Round(2.5m));
        Assert.Equal(1.3m, cm.Round(1.25m));
        Assert.Equal(0.01m, m.Round(0.005m));
        Assert.Equal(0.001m, kg.Round(0.0005m));
        Assert.Equal(0.0001m, km.Round(0.00005m));

        // 5. Невідомі ID -> NotFound; цикл у довіднику -> InvalidOperationException
        Assert.Equal(ErrorCode.NotFound, UnitConverter.Convert(1m, 999, m.Id, map).Error!.Code);
        Assert.Equal(ErrorCode.NotFound, UnitConverter.Convert(1m, m.Id, 999, map).Error!.Code);

        var cyclicA = new MeasurementUnit { Id = 10, ShortName = "a", BaseUnitId = 11, FactorToBase = 1m };
        var cyclicB = new MeasurementUnit { Id = 11, ShortName = "b", BaseUnitId = 10, FactorToBase = 1m };
        var cyclicMap = new Dictionary<int, MeasurementUnit> { [10] = cyclicA, [11] = cyclicB };
        Assert.Throws<InvalidOperationException>(() => UnitConverter.GetRootUnitId(10, cyclicMap));
        Assert.Throws<InvalidOperationException>(() => UnitConverter.GetFactorToRoot(10, cyclicMap));
    }

    [Fact]
    public async Task StringsAndSearch_CyrillicSpecialCharsWhitespaceSqlLikeAndMaxLength()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: false);

        var unit = (await harness.Dictionaries.CreateUnitAsync(new SaveMeasurementUnitRequest("Штука", "шт.", 0))).Value;
        var cat = (await harness.Dictionaries.CreateCategoryAsync(
            new SaveCategoryRequest("  Ґрунтовки, Їжаки та Ємності  ", "#803B82F6"))).Value;
        Assert.Equal("Ґрунтовки, Їжаки та Ємності", cat.Name);
        Assert.Equal("#803B82F6", cat.ColorHex);

        // Дублікат з пробілами та іншим регістром
        var dupCat = await harness.Dictionaries.CreateCategoryAsync(
            new SaveCategoryRequest("ґрунтовки, їжаки та ємності", "#3B82F6"));
        Assert.Equal(ErrorCode.Duplicate, dupCat.Error!.Code);

        // SQL-ін'єкційні та спецсимвольні назви
        const string sqlLikeName = "Кабель '; DROP TABLE Materials; -- %_\\<>\"' [3×2.5]";
        var sqlMat = await harness.Stock.CreateMaterialAsync(new CreateMaterialRequest($"  {sqlLikeName}  ", cat.Id, unit.Id, 7m));
        Assert.True(sqlMat.IsSuccess);
        Assert.Equal(sqlLikeName, sqlMat.Value.Name);

        var foundSql = await harness.Stock.GetMaterialsAsync(new StockFilter(SearchText: "DROP TABLE"));
        Assert.Single(foundSql);
        Assert.Equal(sqlMat.Value.Id, foundSql[0].Id);

        var foundSpecial = await harness.Stock.GetCatalogAsync(new StockFilter(SearchText: "%_\\<>"));
        Assert.Single(foundSpecial);
        Assert.Single(foundSpecial[0].Materials);

        // Граничні довжини: max приймається, max + 1 відхиляється
        var mat200 = new string('М', 200);
        var mat201 = new string('М', 201);
        Assert.True((await harness.Stock.CreateMaterialAsync(new CreateMaterialRequest(mat200, cat.Id, unit.Id, 1m))).IsSuccess);
        Assert.Equal(ErrorCode.Validation, (await harness.Stock.CreateMaterialAsync(new CreateMaterialRequest(mat201, cat.Id, unit.Id, 1m))).Error!.Code);

        var cat100 = new string('К', 100);
        var cat101 = new string('К', 101);
        Assert.True((await harness.Dictionaries.CreateCategoryAsync(new SaveCategoryRequest(cat100, "#10B981"))).IsSuccess);
        Assert.Equal(ErrorCode.Validation, (await harness.Dictionaries.CreateCategoryAsync(new SaveCategoryRequest(cat101, "#10B981"))).Error!.Code);

        var unitName100 = new string('О', 100);
        var unitShort20 = new string('о', 20);
        Assert.True((await harness.Dictionaries.CreateUnitAsync(new SaveMeasurementUnitRequest(unitName100, unitShort20, 4))).IsSuccess);
        Assert.Equal(ErrorCode.Validation, (await harness.Dictionaries.CreateUnitAsync(new SaveMeasurementUnitRequest(new string('О', 101), "о2", 0))).Error!.Code);
        Assert.Equal(ErrorCode.Validation, (await harness.Dictionaries.CreateUnitAsync(new SaveMeasurementUnitRequest("Одиниця 2", new string('о', 21), 0))).Error!.Code);

        var eq150 = new string('Т', 150);
        var asg150 = new string('В', 150);
        var eqOk = await harness.Dictionaries.CreateEquipmentAsync(new SaveEquipmentRequest(eq150));
        var asgOk = await harness.Dictionaries.CreateAssigneeAsync(new SaveAssigneeRequest(asg150));
        Assert.True(eqOk.IsSuccess);
        Assert.True(asgOk.IsSuccess);
        Assert.Equal(ErrorCode.Validation, (await harness.Dictionaries.CreateEquipmentAsync(new SaveEquipmentRequest(new string('Т', 151)))).Error!.Code);
        Assert.Equal(ErrorCode.Validation, (await harness.Dictionaries.CreateAssigneeAsync(new SaveAssigneeRequest(new string('В', 151)))).Error!.Code);

        var orderNum50 = new string('Р', 50);
        Assert.True((await harness.RepairOrders.CreateDraftAsync(new SaveRepairOrderRequest(orderNum50, asgOk.Value.Id, null, null, []))).IsSuccess);
        Assert.Equal(ErrorCode.Validation, (await harness.RepairOrders.CreateDraftAsync(new SaveRepairOrderRequest(new string('Р', 51), asgOk.Value.Id, null, null, []))).Error!.Code);

        // Некоректний HEX, DecimalPlaces, FactorToBase
        Assert.Equal(ErrorCode.Validation, (await harness.Dictionaries.CreateCategoryAsync(new SaveCategoryRequest("Невалідний колір", "3B82F6"))).Error!.Code);
        Assert.Equal(ErrorCode.Validation, (await harness.Dictionaries.CreateCategoryAsync(new SaveCategoryRequest("Невалідний колір 2", "#ZZZZZZ"))).Error!.Code);
        Assert.Equal(ErrorCode.Validation, (await harness.Dictionaries.CreateUnitAsync(new SaveMeasurementUnitRequest("Погана точність -1", "п1", -1))).Error!.Code);
        Assert.Equal(ErrorCode.Validation, (await harness.Dictionaries.CreateUnitAsync(new SaveMeasurementUnitRequest("Погана точність 5", "п2", 5))).Error!.Code);
        Assert.Equal(ErrorCode.Validation, (await harness.Dictionaries.CreateUnitAsync(new SaveMeasurementUnitRequest("Нульовий коеф.", "п3", 0, unit.Id, 0m))).Error!.Code);
        Assert.Equal(ErrorCode.Validation, (await harness.Dictionaries.CreateUnitAsync(new SaveMeasurementUnitRequest("Базова != 1", "п4", 0, null, 2m))).Error!.Code);
    }

    [Fact]
    public async Task Analytics_DateBoundariesYearRolloverEmptyPeriodsAndZeroDivision()
    {
        using var harness = new TestHarness(new DateTimeOffset(2025, 12, 30, 23, 59, 59, TimeSpan.Zero));
        await harness.InitializeAsync(seed: false);

        var pcs = (await harness.Dictionaries.CreateUnitAsync(new SaveMeasurementUnitRequest("Штука", "шт.", 0))).Value;
        var cat = (await harness.Dictionaries.CreateCategoryAsync(new SaveCategoryRequest("Електрика", "#3B82F6"))).Value;
        var asg = (await harness.Dictionaries.CreateAssigneeAsync(new SaveAssigneeRequest("Іваненко І.І."))).Value;
        var eq = (await harness.Dictionaries.CreateEquipmentAsync(new SaveEquipmentRequest("Кран мостовий"))).Value;
        var matA = (await harness.Stock.CreateMaterialAsync(new CreateMaterialRequest("Запобіжник A", cat.Id, pcs.Id, 100m))).Value;
        var matB = (await harness.Stock.CreateMaterialRequestHelper(harness, "Реле B", cat.Id, pcs.Id, 100m));

        // 1. Некоректний діапазон (end < start)
        var invalidRange = await harness.Analytics.GetConsumptionAnalyticsAsync(new DateTime(2026, 1, 10), new DateTime(2026, 1, 1));
        Assert.True(invalidRange.IsFailure);
        Assert.Equal(ErrorCode.Validation, invalidRange.Error!.Code);

        // 2. Обидва періоди порожні -> 0%, без ділення на нуль
        var bothEmpty = await harness.Analytics.GetConsumptionAnalyticsAsync(new DateTime(2026, 1, 1), new DateTime(2026, 1, 1));
        Assert.True(bothEmpty.IsSuccess);
        Assert.Equal(0, bothEmpty.Value.Summary.CurrentOrderCount);
        Assert.Equal(0, bothEmpty.Value.Summary.PreviousOrderCount);
        Assert.Equal(0m, bothEmpty.Value.Summary.OrderCountPercentChange);
        Assert.Empty(bothEmpty.Value.Materials);

        // 3. Створюємо відомості точно на межах стику року (2025-12-30 .. 2026-01-02):
        // - 2025-12-30 23:59:59 -> ПОЗА попереднім періодом (для 2026-01-01 .. 2026-01-01)
        await CreateAndCloseAtAsync(harness, "РВ-BEFORE-PREV", new DateTimeOffset(2025, 12, 30, 23, 59, 59, TimeSpan.Zero), asg.Id, null, matA.Id, pcs.Id, 50m);

        // - 2025-12-31 00:00:00 -> ВХОДИТЬ у попередній період (тільки відповідальний -> "Без прив'язки до техніки")
        await CreateAndCloseAtAsync(harness, "РВ-PREV-START", new DateTimeOffset(2025, 12, 31, 0, 0, 0, TimeSpan.Zero), asg.Id, null, matA.Id, pcs.Id, 10m);

        // - 2026-01-01 00:00:00 -> ВХОДИТЬ у поточний період (тільки техніка -> "Не призначено")
        await CreateAndCloseAtAsync(harness, "РВ-CURR-START", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), null, eq.Id, matA.Id, pcs.Id, 5m);

        // - 2026-01-01 23:59:59 -> ВХОДИТЬ у поточний період (новий матеріал matB, якого не було в попередньому -> PercentDelta = null)
        await CreateAndCloseAtAsync(harness, "РВ-CURR-END", new DateTimeOffset(2026, 1, 1, 23, 59, 59, TimeSpan.Zero), asg.Id, eq.Id, matB.Id, pcs.Id, 4m);

        // - 2026-01-02 00:00:00 -> ПОЗА поточним періодом
        await CreateAndCloseAtAsync(harness, "РВ-AFTER-CURR", new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero), asg.Id, eq.Id, matA.Id, pcs.Id, 30m);

        var rollover = await harness.Analytics.GetConsumptionAnalyticsAsync(new DateTime(2026, 1, 1), new DateTime(2026, 1, 1));
        Assert.True(rollover.IsSuccess);
        var data = rollover.Value;

        Assert.Equal(new DateTime(2025, 12, 31), data.Summary.PreviousPeriodStart);
        Assert.Equal(new DateTime(2025, 12, 31), data.Summary.PreviousPeriodEnd);
        Assert.Equal(2, data.Summary.CurrentOrderCount);
        Assert.Equal(1, data.Summary.PreviousOrderCount);
        Assert.Equal(100.0m, data.Summary.OrderCountPercentChange);

        var rowA = data.Materials.Single(r => r.MaterialId == matA.Id);
        Assert.Equal(5m, rowA.CurrentQuantity);
        Assert.Equal(10m, rowA.PreviousQuantity);
        Assert.Equal(-5m, rowA.AbsoluteDelta);
        Assert.Equal(-50.0m, rowA.PercentDelta);

        var rowB = data.Materials.Single(r => r.MaterialId == matB.Id);
        Assert.Equal(4m, rowB.CurrentQuantity);
        Assert.Equal(0m, rowB.PreviousQuantity);
        Assert.Equal(4m, rowB.AbsoluteDelta);
        Assert.Null(rowB.PercentDelta); // Порожній попередній період -> null, без DivideByZero

        // Перевіряємо запасні підписи, коли техніку або відповідального не вказано.
        Assert.Contains(data.ByEquipment, g => g.DimensionId is null && g.DimensionName == "Без прив'язки до техніки");
        Assert.Contains(data.ByAssignee, g => g.DimensionId is null && g.DimensionName == "Не призначено");

        // 4. Поточний період порожній, попередній непорожній (2026-01-03 .. 2026-01-03 порівнюється з 2026-01-02)
        var currentEmpty = await harness.Analytics.GetConsumptionAnalyticsAsync(new DateTime(2026, 1, 3), new DateTime(2026, 1, 3));
        Assert.True(currentEmpty.IsSuccess);
        Assert.Equal(0, currentEmpty.Value.Summary.CurrentOrderCount);
        Assert.Equal(1, currentEmpty.Value.Summary.PreviousOrderCount);
        Assert.Equal(-100.0m, currentEmpty.Value.Summary.OrderCountPercentChange);
        var onlyPrevRow = Assert.Single(currentEmpty.Value.Materials);
        Assert.Equal(0m, onlyPrevRow.CurrentQuantity);
        Assert.Equal(30m, onlyPrevRow.PreviousQuantity);
        Assert.Equal(-30m, onlyPrevRow.AbsoluteDelta);
        Assert.Equal(-100.0m, onlyPrevRow.PercentDelta);
    }

    [Fact]
    public async Task Filters_DateRangeSearchAndEmptyCategoriesBehavior()
    {
        using var harness = new TestHarness(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));
        await harness.InitializeAsync(seed: true);

        var emptyCat = (await harness.Dictionaries.CreateCategoryAsync(new SaveCategoryRequest("Порожня група", "#64748B"))).Value;

        // 1. IncludeEmptyCategories: за замовчуванням (true без пошуку, false з пошуком) і явні значення.
        var defaultNoSearch = await harness.Stock.GetCatalogAsync();
        Assert.Contains(defaultNoSearch, g => g.CategoryId == emptyCat.Id);

        var explicitExclude = await harness.Stock.GetCatalogAsync(new StockFilter(IncludeEmptyCategories: false));
        Assert.DoesNotContain(explicitExclude, g => g.CategoryId == emptyCat.Id);

        var defaultWithSearch = await harness.Stock.GetCatalogAsync(new StockFilter(SearchText: "Кабель"));
        Assert.DoesNotContain(defaultWithSearch, g => g.CategoryId == emptyCat.Id);

        var searchMatchesCategoryName = await harness.Stock.GetCatalogAsync(new StockFilter(SearchText: "Електрика"));
        Assert.Single(searchMatchesCategoryName);

        // 2. Фільтри RepairOrderService.GetOrdersAsync (номер, техніка, відповідальний, опис, дати)
        var byNumber = await harness.RepairOrders.GetOrdersAsync(new RepairOrderFilter(SearchText: "0002"));
        Assert.Single(byNumber);

        var byEquipment = await harness.RepairOrders.GetOrdersAsync(new RepairOrderFilter(SearchText: "Atlas Copco"));
        Assert.Single(byEquipment);

        var byAssignee = await harness.RepairOrders.GetOrdersAsync(new RepairOrderFilter(SearchText: "Мельник"));
        Assert.Single(byAssignee);

        var byDescription = await harness.RepairOrders.GetOrdersAsync(new RepairOrderFilter(SearchText: "клемної коробки"));
        Assert.Single(byDescription);

        // 3. Фільтри StockTransactions (DateFrom, DateTo, MaterialId, OperationType)
        var cable = (await harness.Stock.GetMaterialsAsync()).Single(m => m.Name.Contains("Кабель"));
        var cableWriteOffs = await harness.Analytics.GetStockTransactionsAsync(new StockTransactionFilter(
            DateFrom: new DateTime(2026, 6, 1),
            DateTo: new DateTime(2026, 6, 15),
            MaterialId: cable.Id,
            OperationType: StockOperationType.RepairWriteOff));
        Assert.Single(cableWriteOffs);
        Assert.Equal(-2.50m, cableWriteOffs[0].DeltaQuantity);
    }

    private static async Task CreateAndCloseAtAsync(
        TestHarness harness,
        string orderNumber,
        DateTimeOffset timestamp,
        int? assigneeId,
        int? equipmentId,
        int materialId,
        int unitId,
        decimal quantity)
    {
        harness.Time.Set(timestamp);
        var draft = await harness.RepairOrders.CreateDraftAsync(new SaveRepairOrderRequest(
            orderNumber,
            assigneeId,
            equipmentId,
            "Граничний тест аналітики",
            [new RepairOrderItemRequest(materialId, unitId, quantity)]));
        Assert.True(draft.IsSuccess, draft.Error?.Message);

        var closed = await harness.RepairOrders.CloseOrderAsync(draft.Value.Id);
        Assert.True(closed.IsSuccess, closed.Error?.Message);
    }
}

file static class BoundaryTestHelpers
{
    public static async Task<MaterialDto> CreateMaterialRequestHelper(
        this IStockService stock,
        TestHarness _,
        string name,
        int categoryId,
        int unitId,
        decimal qty)
    {
        var res = await stock.CreateMaterialAsync(new CreateMaterialRequest(name, categoryId, unitId, qty));
        Assert.True(res.IsSuccess, res.Error?.Message);
        return res.Value;
    }
}


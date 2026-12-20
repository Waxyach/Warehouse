using Warehouse.Core.Common;
using Warehouse.Core.Contracts.RepairOrders;
using Warehouse.Core.Domain.Enums;
using Xunit;

namespace Warehouse.Tests;

public sealed class RepairOrderTests
{
    [Fact]
    public async Task CreateDraft_RequiresAssigneeOrEquipment_AndGeneratesUniqueOrderNumbers()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);

        var assignees = await harness.Dictionaries.GetAssigneesAsync();
        var nextNumber = await harness.RepairOrders.GenerateNextOrderNumberAsync();
        Assert.Equal("РВ-2026-0005", nextNumber);

        // Без відповідального та без техніки -> помилка валідації
        var invalid = await harness.RepairOrders.CreateDraftAsync(
            new SaveRepairOrderRequest(nextNumber, null, null, "Опис", []));
        Assert.True(invalid.IsFailure);
        Assert.Equal(ErrorCode.Validation, invalid.Error!.Code);

        // З відповідальним -> успішно
        var created = await harness.RepairOrders.CreateDraftAsync(
            new SaveRepairOrderRequest(nextNumber, assignees[0].Id, null, "Тільки відповідальний", []));
        Assert.True(created.IsSuccess);
        Assert.Equal(RepairOrderStatus.Active, created.Value.Status);

        // Дублікат номера -> помилка Duplicate
        var dup = await harness.RepairOrders.CreateDraftAsync(
            new SaveRepairOrderRequest(nextNumber, assignees[0].Id, null, null, []));
        Assert.True(dup.IsFailure);
        Assert.Equal(ErrorCode.Duplicate, dup.Error!.Code);
    }

    [Fact]
    public async Task CloseOrder_AggregatesDuplicateMaterialsInMixedUnits_AndRollsBackOnShortage()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);

        var units = await harness.Dictionaries.GetUnitsAsync();
        var materials = await harness.Stock.GetMaterialsAsync();
        var equipment = await harness.Dictionaries.GetEquipmentAsync();

        var meter = units.Single(u => u.ShortName == "м");
        var cm = units.Single(u => u.ShortName == "см");

        var cable = materials.Single(m => m.Name.Contains("Кабель"));
        var breaker = materials.Single(m => m.Name.Contains("Автоматичний вимикач"));

        // Виставляємо точний залишок кабелю = 1.50 м
        await harness.Stock.AdjustQuantityAsync(cable.Id, 1.50m);
        var breakerBefore = breaker.Quantity;

        // Відомість містить 2 рядки того самого кабелю у різних сумісних одиницях: 1 м + 60 см = 1.60 м (> 1.50 м)
        // та 2 шт. вимикачів (достатньо)
        var draft = (await harness.RepairOrders.CreateDraftAsync(new SaveRepairOrderRequest(
            "РВ-SHORTAGE-01",
            null,
            equipment[0].Id,
            "Перевірка відкату при дефіциті",
            [
                new RepairOrderItemRequest(cable.Id, meter.Id, 1m),
                new RepairOrderItemRequest(cable.Id, cm.Id, 60m),
                new RepairOrderItemRequest(breaker.Id, breaker.UnitId, 2m)
            ]))).Value;

        // Попередня перевірка дефіциту
        var preview = await harness.RepairOrders.CheckShortagesAsync(draft.Id);
        Assert.True(preview.IsSuccess);
        Assert.False(preview.Value.IsSufficient);
        var shortage = Assert.Single(preview.Value.Shortages);
        Assert.Equal(cable.Id, shortage.MaterialId);
        Assert.Equal(1.60m, shortage.RequiredQuantity);
        Assert.Equal(1.50m, shortage.AvailableQuantity);
        Assert.Equal(0.10m, shortage.DeficitQuantity);

        // Спроба закриття -> відкат транзакції, вимикачі НЕ списуються, статус лишається Draft
        var closeFail = await harness.RepairOrders.CloseOrderAsync(draft.Id);
        Assert.True(closeFail.IsFailure);
        Assert.Equal(ErrorCode.InsufficientStock, closeFail.Error!.Code);
        Assert.NotNull(closeFail.Error.Shortages);
        Assert.Single(closeFail.Error.Shortages!);

        var cableAfterFail = await harness.Stock.GetMaterialByIdAsync(cable.Id);
        var breakerAfterFail = await harness.Stock.GetMaterialByIdAsync(breaker.Id);
        Assert.Equal(1.50m, cableAfterFail!.Quantity);
        Assert.Equal(breakerBefore, breakerAfterFail!.Quantity);

        // Зменшуємо другу позицію до 50 см (разом 1.50 м == залишку) -> закриття має пройти атомарно
        var updated = await harness.RepairOrders.UpdateDraftAsync(draft.Id, new SaveRepairOrderRequest(
            draft.OrderNumber,
            null,
            equipment[0].Id,
            "Оновлена кількість",
            [
                new RepairOrderItemRequest(cable.Id, meter.Id, 1m),
                new RepairOrderItemRequest(cable.Id, cm.Id, 50m),
                new RepairOrderItemRequest(breaker.Id, breaker.UnitId, 2m)
            ]));
        Assert.True(updated.IsSuccess);

        var closed = await harness.RepairOrders.CloseOrderAsync(draft.Id);
        Assert.True(closed.IsSuccess);
        Assert.Equal(RepairOrderStatus.Closed, closed.Value.Status);
        Assert.NotNull(closed.Value.ClosedAt);

        Assert.Equal(0m, (await harness.Stock.GetMaterialByIdAsync(cable.Id))!.Quantity);
        Assert.Equal(breakerBefore - 2m, (await harness.Stock.GetMaterialByIdAsync(breaker.Id))!.Quantity);

        // Редагування та видалення закритої відомості заборонені
        var editClosed = await harness.RepairOrders.UpdateDraftAsync(draft.Id, new SaveRepairOrderRequest(
            draft.OrderNumber, null, equipment[0].Id, "Спроба зміни", []));
        Assert.Equal(ErrorCode.OrderAlreadyClosed, editClosed.Error!.Code);

        var deleteClosed = await harness.RepairOrders.DeleteDraftAsync(draft.Id);
        Assert.Equal(ErrorCode.OrderAlreadyClosed, deleteClosed.Error!.Code);
    }

    [Fact]
    public async Task SaveDraft_FreeTextNewAssigneeAndEquipment_AutoCreatesDictionaryEntries()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);

        var assigneesBefore = await harness.Dictionaries.GetAssigneesAsync();
        var equipmentBefore = await harness.Dictionaries.GetEquipmentAsync();

        var created = await harness.RepairOrders.CreateDraftAsync(new SaveRepairOrderRequest(
            "РВ-FREETEXT-01",
            AssigneeId: null,
            EquipmentId: null,
            Description: "Вільне введення нових довідникових записів",
            Items: [],
            AssigneeName: "  Бригада швидкого реагування  ",
            EquipmentName: "  Генератор дизельний 15 кВт  "));

        Assert.True(created.IsSuccess);
        Assert.NotNull(created.Value.AssigneeId);
        Assert.Equal("Бригада швидкого реагування", created.Value.AssigneeName);
        Assert.NotNull(created.Value.EquipmentId);
        Assert.Equal("Генератор дизельний 15 кВт", created.Value.EquipmentName);

        var assigneesAfter = await harness.Dictionaries.GetAssigneesAsync();
        var equipmentAfter = await harness.Dictionaries.GetEquipmentAsync();

        Assert.Equal(assigneesBefore.Count + 1, assigneesAfter.Count);
        Assert.Equal(equipmentBefore.Count + 1, equipmentAfter.Count);
        Assert.Contains(assigneesAfter, a => a.Id == created.Value.AssigneeId && a.Name == "Бригада швидкого реагування");
        Assert.Contains(equipmentAfter, e => e.Id == created.Value.EquipmentId && e.Name == "Генератор дизельний 15 кВт");

        // Оновлення чернетки з новою технікою та порожнім відповідальним -> створює ще один запис техніки, відповідальний стає null
        var updated = await harness.RepairOrders.UpdateDraftAsync(created.Value.Id, new SaveRepairOrderRequest(
            "РВ-FREETEXT-01",
            AssigneeId: null,
            EquipmentId: null,
            Description: "Оновлено",
            Items: [],
            AssigneeName: "   ",
            EquipmentName: "Компресор поршневий КП-2"));

        Assert.True(updated.IsSuccess);
        Assert.Null(updated.Value.AssigneeId);
        Assert.Null(updated.Value.AssigneeName);
        Assert.NotNull(updated.Value.EquipmentId);
        Assert.Equal("Компресор поршневий КП-2", updated.Value.EquipmentName);

        var equipmentAfterUpdate = await harness.Dictionaries.GetEquipmentAsync();
        Assert.Equal(equipmentBefore.Count + 2, equipmentAfterUpdate.Count);
    }

    [Fact]
    public async Task SaveDraft_FreeTextCyrillicDifferentCase_ReusesExistingDictionaryRecordsWithoutDuplicates()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);

        // Створюємо початкові записи з кирилицею у змішаному регістрі
        var first = await harness.RepairOrders.CreateDraftAsync(new SaveRepairOrderRequest(
            "РВ-CASE-01",
            AssigneeId: null,
            EquipmentId: null,
            Description: null,
            Items: [],
            AssigneeName: "Бригада №1",
            EquipmentName: "Трактор МТЗ-82"));

        Assert.True(first.IsSuccess);

        var assigneesCountAfterFirst = (await harness.Dictionaries.GetAssigneesAsync()).Count;
        var equipmentCountAfterFirst = (await harness.Dictionaries.GetEquipmentAsync()).Count;

        // Повторне введення в іншому регістрі кирилицею та з пробілами по краях
        var second = await harness.RepairOrders.CreateDraftAsync(new SaveRepairOrderRequest(
            "РВ-CASE-02",
            AssigneeId: null,
            EquipmentId: null,
            Description: null,
            Items: [],
            AssigneeName: "  бригада №1  ",
            EquipmentName: "  ТРАКТОР мтз-82 "));

        Assert.True(second.IsSuccess);
        Assert.Equal(first.Value.AssigneeId, second.Value.AssigneeId);
        Assert.Equal("Бригада №1", second.Value.AssigneeName);
        Assert.Equal(first.Value.EquipmentId, second.Value.EquipmentId);
        Assert.Equal("Трактор МТЗ-82", second.Value.EquipmentName);

        // Дублікати не створюються
        Assert.Equal(assigneesCountAfterFirst, (await harness.Dictionaries.GetAssigneesAsync()).Count);
        Assert.Equal(equipmentCountAfterFirst, (await harness.Dictionaries.GetEquipmentAsync()).Count);
    }

    [Fact]
    public async Task SaveDraft_WhitespaceOrEmptyFreeTextForBothFields_ReturnsValidationError()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);

        var emptyBoth = await harness.RepairOrders.CreateDraftAsync(new SaveRepairOrderRequest(
            "РВ-EMPTY-TEXT-01",
            AssigneeId: null,
            EquipmentId: null,
            Description: "Обидва порожні",
            Items: [],
            AssigneeName: "",
            EquipmentName: ""));

        Assert.True(emptyBoth.IsFailure);
        Assert.Equal(ErrorCode.Validation, emptyBoth.Error!.Code);

        var whitespaceBoth = await harness.RepairOrders.CreateDraftAsync(new SaveRepairOrderRequest(
            "РВ-EMPTY-TEXT-02",
            AssigneeId: null,
            EquipmentId: null,
            Description: "Тільки пробіли",
            Items: [],
            AssigneeName: "   \t  ",
            EquipmentName: "   "));

        Assert.True(whitespaceBoth.IsFailure);
        Assert.Equal(ErrorCode.Validation, whitespaceBoth.Error!.Code);

        // Якщо заповнене хоча б одне поле (з пробілами по краях), друге з пробілів обрізається до null
        var onlyEquipment = await harness.RepairOrders.CreateDraftAsync(new SaveRepairOrderRequest(
            "РВ-TRIM-01",
            AssigneeId: null,
            EquipmentId: null,
            Description: null,
            Items: [],
            AssigneeName: "   ",
            EquipmentName: "  Навантажувач Н-5  "));

        Assert.True(onlyEquipment.IsSuccess);
        Assert.Null(onlyEquipment.Value.AssigneeId);
        Assert.Equal("Навантажувач Н-5", onlyEquipment.Value.EquipmentName);
    }

    [Fact]
    public async Task SaveDraft_TooLongAssigneeOrEquipmentName_ReturnsValidationErrorWithoutCreatingRecords()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);

        var assigneesBefore = (await harness.Dictionaries.GetAssigneesAsync()).Count;
        var equipmentBefore = (await harness.Dictionaries.GetEquipmentAsync()).Count;

        // Граничне значення: 150 символів -> має пройти
        var valid150 = new string('А', 150);
        var okResult = await harness.RepairOrders.CreateDraftAsync(new SaveRepairOrderRequest(
            "РВ-LEN-150",
            AssigneeId: null,
            EquipmentId: null,
            Description: null,
            Items: [],
            AssigneeName: $"  {valid150}  ",
            EquipmentName: null));
        Assert.True(okResult.IsSuccess);
        Assert.Equal(valid150, okResult.Value.AssigneeName);

        // 151 символ для відповідального -> помилка валідації
        var tooLongAssignee = await harness.RepairOrders.CreateDraftAsync(new SaveRepairOrderRequest(
            "РВ-LEN-151-A",
            AssigneeId: null,
            EquipmentId: null,
            Description: null,
            Items: [],
            AssigneeName: new string('Б', 151),
            EquipmentName: "Валідна техніка"));

        Assert.True(tooLongAssignee.IsFailure);
        Assert.Equal(ErrorCode.Validation, tooLongAssignee.Error!.Code);

        // 151 символ для техніки -> помилка валідації
        var tooLongEquipment = await harness.RepairOrders.CreateDraftAsync(new SaveRepairOrderRequest(
            "РВ-LEN-151-E",
            AssigneeId: null,
            EquipmentId: null,
            Description: null,
            Items: [],
            AssigneeName: "Валідний відповідальний",
            EquipmentName: new string('Т', 151)));

        Assert.True(tooLongEquipment.IsFailure);
        Assert.Equal(ErrorCode.Validation, tooLongEquipment.Error!.Code);

        // Жоден запис із відхилених запитів не потрапив до БД
        Assert.Equal(assigneesBefore + 1, (await harness.Dictionaries.GetAssigneesAsync()).Count);
        Assert.Equal(equipmentBefore, (await harness.Dictionaries.GetEquipmentAsync()).Count);
    }
}


using Warehouse.Core.Common;
using Warehouse.Core.Domain.Entities;

namespace Warehouse.Core.Domain.Services;

public static class UnitConverter
{
    public static int GetRootUnitId(int unitId, IReadOnlyDictionary<int, MeasurementUnit> units)
    {
        var visited = new HashSet<int>();
        var currentId = unitId;

        while (units.TryGetValue(currentId, out var current))
        {
            if (!visited.Add(currentId))
            {
                throw new InvalidOperationException($"Виявлено циклічне посилання в одиницях вимірювання (ID={unitId}).");
            }

            if (current.BaseUnitId is null)
            {
                return current.Id;
            }

            currentId = current.BaseUnitId.Value;
        }

        throw new KeyNotFoundException($"Одиницю вимірювання з ID={currentId} не знайдено.");
    }

    public static decimal GetFactorToRoot(int unitId, IReadOnlyDictionary<int, MeasurementUnit> units)
    {
        var visited = new HashSet<int>();
        var currentId = unitId;
        var factor = 1m;

        while (units.TryGetValue(currentId, out var current))
        {
            if (!visited.Add(currentId))
            {
                throw new InvalidOperationException($"Виявлено циклічне посилання в одиницях вимірювання (ID={unitId}).");
            }

            if (current.BaseUnitId is null)
            {
                return factor;
            }

            factor *= current.FactorToBase;
            currentId = current.BaseUnitId.Value;
        }

        throw new KeyNotFoundException($"Одиницю вимірювання з ID={currentId} не знайдено.");
    }

    public static bool WouldCreateCycle(int unitId, int? proposedBaseUnitId, IReadOnlyDictionary<int, MeasurementUnit> units)
    {
        if (proposedBaseUnitId is null)
        {
            return false;
        }

        if (proposedBaseUnitId.Value == unitId)
        {
            return true;
        }

        var visited = new HashSet<int> { unitId };
        var currentId = proposedBaseUnitId;

        while (currentId.HasValue)
        {
            if (!visited.Add(currentId.Value))
            {
                return true;
            }

            if (!units.TryGetValue(currentId.Value, out var current))
            {
                return false;
            }

            currentId = current.BaseUnitId;
        }

        return false;
    }

    public static bool AreCompatible(int sourceUnitId, int targetUnitId, IReadOnlyDictionary<int, MeasurementUnit> units)
    {
        if (!units.ContainsKey(sourceUnitId) || !units.ContainsKey(targetUnitId))
        {
            return false;
        }

        if (sourceUnitId == targetUnitId)
        {
            return true;
        }

        return GetRootUnitId(sourceUnitId, units) == GetRootUnitId(targetUnitId, units);
    }

    public static Result<decimal> Convert(
        decimal quantity,
        int sourceUnitId,
        int targetUnitId,
        IReadOnlyDictionary<int, MeasurementUnit> units,
        bool roundToTargetPrecision = false)
    {
        if (!units.TryGetValue(sourceUnitId, out var sourceUnit))
        {
            return Result<decimal>.Fail(Error.NotFound($"Вихідну одиницю вимірювання (ID={sourceUnitId}) не знайдено."));
        }

        if (!units.TryGetValue(targetUnitId, out var targetUnit))
        {
            return Result<decimal>.Fail(Error.NotFound($"Цільову одиницю вимірювання (ID={targetUnitId}) не знайдено."));
        }

        if (sourceUnitId == targetUnitId)
        {
            return Result<decimal>.Ok(roundToTargetPrecision ? targetUnit.Round(quantity) : quantity);
        }

        if (!AreCompatible(sourceUnitId, targetUnitId, units))
        {
            return Result<decimal>.Fail(Error.IncompatibleUnit(
                $"Неможливо конвертувати «{sourceUnit.ShortName}» у «{targetUnit.ShortName}»: одиниці вимірювання несумісні."));
        }

        var sourceFactor = GetFactorToRoot(sourceUnitId, units);
        var targetFactor = GetFactorToRoot(targetUnitId, units);
        var converted = quantity * sourceFactor / targetFactor;

        if (roundToTargetPrecision)
        {
            converted = targetUnit.Round(converted);
        }

        return Result<decimal>.Ok(converted);
    }
}


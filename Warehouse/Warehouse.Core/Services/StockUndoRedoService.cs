using Microsoft.EntityFrameworkCore;
using Warehouse.Core.Common;
using Warehouse.Core.Contracts.Settings;
using Warehouse.Core.Contracts.Stock;
using Warehouse.Core.Data;
using Warehouse.Core.Domain.Entities;
using Warehouse.Core.Domain.Enums;

namespace Warehouse.Core.Services;

internal abstract record StockUndoEntry(string Description);

internal sealed record QuantityChangeUndoEntry(
    int MaterialId,
    string MaterialName,
    int UnitId,
    string UnitShortName,
    decimal BeforeQuantity,
    decimal AfterQuantity,
    string Description) : StockUndoEntry(Description);

internal sealed record CategoryMoveItem(int MaterialId, int OldCategoryId, int NewCategoryId);

internal sealed record CategoryMoveUndoEntry(
    IReadOnlyList<CategoryMoveItem> Moves,
    string Description) : StockUndoEntry(Description);

public sealed class StockUndoRedoService : IStockUndoRedoService
{
    public const int MaxDepth = 50;

    private readonly IDbContextFactory<WarehouseDbContext> _dbContextFactory;
    private readonly ISettingsService _settingsService;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _sync = new(1, 1);
    private readonly LinkedList<StockUndoEntry> _undoStack = new();
    private readonly Stack<StockUndoEntry> _redoStack = new();

    public StockUndoRedoService(
        IDbContextFactory<WarehouseDbContext> dbContextFactory,
        ISettingsService settingsService,
        TimeProvider timeProvider)
    {
        _dbContextFactory = dbContextFactory;
        _settingsService = settingsService;
        _timeProvider = timeProvider;
        _settingsService.SettingsChanged += OnSettingsChanged;
    }

    private int CurrentMaxDepth => Math.Clamp(_settingsService.Current.UndoStackDepth, 5, 200);

    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        var changed = false;
        _sync.Wait();
        try
        {
            var maxDepth = Math.Clamp(settings.UndoStackDepth, 5, 200);
            while (_undoStack.Count > maxDepth)
            {
                _undoStack.RemoveFirst();
                changed = true;
            }
        }
        finally
        {
            _sync.Release();
        }

        if (changed)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool CanUndo => _undoStack.Count > 0;

    public bool CanRedo => _redoStack.Count > 0;

    public int UndoCount => _undoStack.Count;

    public int RedoCount => _redoStack.Count;

    public string? UndoDescription => _undoStack.Last?.Value.Description;

    public string? RedoDescription => _redoStack.Count > 0 ? _redoStack.Peek().Description : null;

    public event EventHandler? StateChanged;

    internal void Push(StockUndoEntry entry)
    {
        _sync.Wait();
        try
        {
            _undoStack.AddLast(entry);
            var maxDepth = CurrentMaxDepth;
            while (_undoStack.Count > maxDepth)
            {
                _undoStack.RemoveFirst();
            }

            _redoStack.Clear();
        }
        finally
        {
            _sync.Release();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<Result<string>> UndoAsync(CancellationToken cancellationToken = default)
    {
        Result<string> result;
        await _sync.WaitAsync(cancellationToken);
        try
        {
            if (_undoStack.Last is null)
            {
                return Result<string>.Fail(Error.Validation("Немає дій для скасування."));
            }

            var entry = _undoStack.Last.Value;
            var applyResult = await ApplyEntryAsync(entry, isUndo: true, cancellationToken);
            if (applyResult.IsFailure)
            {
                return Result<string>.Fail(applyResult.Error!);
            }

            _undoStack.RemoveLast();
            _redoStack.Push(entry);
            result = Result<string>.Ok(entry.Description);
        }
        finally
        {
            _sync.Release();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return result;
    }

    public async Task<Result<string>> RedoAsync(CancellationToken cancellationToken = default)
    {
        Result<string> result;
        await _sync.WaitAsync(cancellationToken);
        try
        {
            if (_redoStack.Count == 0)
            {
                return Result<string>.Fail(Error.Validation("Немає дій для повторення."));
            }

            var entry = _redoStack.Peek();
            var applyResult = await ApplyEntryAsync(entry, isUndo: false, cancellationToken);
            if (applyResult.IsFailure)
            {
                return Result<string>.Fail(applyResult.Error!);
            }

            _redoStack.Pop();
            _undoStack.AddLast(entry);
            var maxDepth = CurrentMaxDepth;
            while (_undoStack.Count > maxDepth)
            {
                _undoStack.RemoveFirst();
            }

            result = Result<string>.Ok(entry.Description);
        }
        finally
        {
            _sync.Release();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return result;
    }

    public void Clear()
    {
        _sync.Wait();
        try
        {
            _undoStack.Clear();
            _redoStack.Clear();
        }
        finally
        {
            _sync.Release();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task<Result> ApplyEntryAsync(
        StockUndoEntry entry,
        bool isUndo,
        CancellationToken cancellationToken)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var actionWord = isUndo ? "скасувати" : "повторити";

        switch (entry)
        {
            case QuantityChangeUndoEntry qtyEntry:
            {
                var material = await db.Materials
                    .Include(m => m.Unit)
                    .FirstOrDefaultAsync(m => m.Id == qtyEntry.MaterialId, cancellationToken);

                if (material is null)
                {
                    return Result.Fail(Error.UndoConflict(
                        $"Неможливо {actionWord} дію: матеріал «{qtyEntry.MaterialName}» більше не існує."));
                }

                if (material.UnitId != qtyEntry.UnitId)
                {
                    return Result.Fail(Error.UndoConflict(
                        $"Неможливо {actionWord} дію: одиницю вимірювання матеріалу «{material.Name}» було змінено."));
                }

                var expectedCurrent = isUndo ? qtyEntry.AfterQuantity : qtyEntry.BeforeQuantity;
                var targetQuantity = isUndo ? qtyEntry.BeforeQuantity : qtyEntry.AfterQuantity;

                if (material.Quantity != expectedCurrent)
                {
                    return Result.Fail(Error.UndoConflict(
                        $"Неможливо {actionWord} дію: залишок матеріалу «{material.Name}» вже було змінено іншою операцією."));
                }

                if (targetQuantity < 0m)
                {
                    return Result.Fail(Error.UndoConflict(
                        $"Неможливо {actionWord} дію: результат призведе до від'ємного залишку матеріалу «{material.Name}»."));
                }

                var delta = targetQuantity - material.Quantity;
                material.Quantity = targetQuantity;

                db.StockTransactions.Add(new StockTransaction
                {
                    MaterialId = material.Id,
                    DeltaQuantity = delta,
                    BalanceAfter = targetQuantity,
                    UnitShortName = material.Unit.ShortName,
                    OperationType = isUndo ? StockOperationType.UndoRevert : StockOperationType.RedoReapply,
                    Comment = isUndo ? $"Undo: {qtyEntry.Description}" : $"Redo: {qtyEntry.Description}",
                    CreatedAt = _timeProvider.GetLocalNow().DateTime
                });

                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return Result.Ok();
            }

            case CategoryMoveUndoEntry moveEntry:
            {
                var materialIds = moveEntry.Moves.Select(m => m.MaterialId).Distinct().ToList();
                var targetCategoryIds = moveEntry.Moves
                    .Select(m => isUndo ? m.OldCategoryId : m.NewCategoryId)
                    .Distinct()
                    .ToList();

                var materials = await db.Materials
                    .Where(m => materialIds.Contains(m.Id))
                    .ToDictionaryAsync(m => m.Id, cancellationToken);

                if (materials.Count != materialIds.Count)
                {
                    return Result.Fail(Error.UndoConflict(
                        $"Неможливо {actionWord} перенесення: частину матеріалів вже видалено."));
                }

                var existingCategories = await db.Categories
                    .AsNoTracking()
                    .Where(c => targetCategoryIds.Contains(c.Id))
                    .Select(c => c.Id)
                    .ToHashSetAsync(cancellationToken);

                if (existingCategories.Count != targetCategoryIds.Count)
                {
                    return Result.Fail(Error.UndoConflict(
                        $"Неможливо {actionWord} перенесення: цільову категорію вже видалено."));
                }

                foreach (var move in moveEntry.Moves)
                {
                    var material = materials[move.MaterialId];
                    var expectedCategoryId = isUndo ? move.NewCategoryId : move.OldCategoryId;
                    var targetCategoryId = isUndo ? move.OldCategoryId : move.NewCategoryId;

                    if (material.CategoryId != expectedCategoryId)
                    {
                        return Result.Fail(Error.UndoConflict(
                            $"Неможливо {actionWord} перенесення: категорію матеріалу «{material.Name}» вже змінено іншою операцією."));
                    }

                    material.CategoryId = targetCategoryId;
                }

                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return Result.Ok();
            }

            default:
                return Result.Fail(Error.Unexpected("Непідтримуваний тип операції Undo/Redo."));
        }
    }
}


using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;
using Warehouse.Core.Contracts.Dictionaries;
using Warehouse.Services;

namespace Warehouse.ViewModels;

public sealed partial class DictionariesViewModel : ObservableObject
{
    private readonly IDictionaryService _dictionaryService;
    private readonly IWindowService _windowService;

    private IReadOnlyList<CategoryDto> _allCategories = [];
    private IReadOnlyList<MeasurementUnitDto> _allUnits = [];
    private IReadOnlyList<EquipmentDto> _allEquipment = [];
    private IReadOnlyList<AssigneeDto> _allAssignees = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCategoriesTab))]
    [NotifyPropertyChangedFor(nameof(IsUnitsTab))]
    [NotifyPropertyChangedFor(nameof(IsEquipmentTab))]
    [NotifyPropertyChangedFor(nameof(IsAssigneesTab))]
    [NotifyPropertyChangedFor(nameof(SearchPlaceholder))]
    public partial DictionarySubTab ActiveSubTab { get; set; } = DictionarySubTab.Categories;

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial string NewEquipmentName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewAssigneeName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsCategoriesEmpty { get; set; }

    [ObservableProperty]
    public partial bool IsUnitsEmpty { get; set; }

    [ObservableProperty]
    public partial bool IsEquipmentEmpty { get; set; }

    [ObservableProperty]
    public partial bool IsAssigneesEmpty { get; set; }

    public DictionariesViewModel(
        IDictionaryService dictionaryService,
        IWindowService windowService)
    {
        _dictionaryService = dictionaryService;
        _windowService = windowService;
    }

    public IDictionaryService DictionaryService => _dictionaryService;

    public IWindowService WindowService => _windowService;

    public IReadOnlyList<MeasurementUnitDto> AllUnits => _allUnits;

    public bool IsCategoriesTab => ActiveSubTab == DictionarySubTab.Categories;

    public bool IsUnitsTab => ActiveSubTab == DictionarySubTab.Units;

    public bool IsEquipmentTab => ActiveSubTab == DictionarySubTab.Equipment;

    public bool IsAssigneesTab => ActiveSubTab == DictionarySubTab.Assignees;

    public string SearchPlaceholder => ActiveSubTab switch
    {
        DictionarySubTab.Categories => "Пошук категорії...",
        DictionarySubTab.Units => "Пошук одиниці...",
        DictionarySubTab.Equipment => "Пошук техніки...",
        DictionarySubTab.Assignees => "Пошук відповідального...",
        _ => "Пошук..."
    };

    public ObservableCollection<DictionaryCategoryRowViewModel> Categories { get; } = [];

    public ObservableCollection<DictionaryUnitRowViewModel> Units { get; } = [];

    public ObservableCollection<DictionarySimpleItemRowViewModel> Equipment { get; } = [];

    public ObservableCollection<DictionarySimpleItemRowViewModel> Assignees { get; } = [];

    public event Action? SubTabChanged;

    public async Task RefreshAsync()
    {
        IsLoading = true;
        try
        {
            _allCategories = await _dictionaryService.GetCategoriesAsync();
            _allUnits = await _dictionaryService.GetUnitsAsync();
            _allEquipment = await _dictionaryService.GetEquipmentAsync();
            _allAssignees = await _dictionaryService.GetAssigneesAsync();

            ApplyFilterToAllLists();
        }
        finally
        {
            IsLoading = false;
        }
    }

    public void SelectSubTab(DictionarySubTab tab)
    {
        if (ActiveSubTab == tab)
        {
            return;
        }

        ActiveSubTab = tab;
        SearchText = string.Empty;
        ApplyFilterToAllLists();
        SubTabChanged?.Invoke();
    }

    partial void OnSearchTextChanged(string value) => ApplyFilterToAllLists();

    public void ClearAllDragIndicators()
    {
        foreach (var cat in Categories)
        {
            cat.IsDragOver = false;
        }
    }

    #region Категорії

    public async Task MoveCategoryUpAsync(DictionaryCategoryRowViewModel row)
    {
        if (!row.CanMoveUp)
        {
            return;
        }

        var ordered = _allCategories.OrderBy(c => c.SortOrder).Select(c => c.Id).ToList();
        var index = ordered.IndexOf(row.Id);
        if (index <= 0)
        {
            return;
        }

        (ordered[index - 1], ordered[index]) = (ordered[index], ordered[index - 1]);
        await CommitCategoryReorderAsync(ordered);
    }

    public async Task MoveCategoryDownAsync(DictionaryCategoryRowViewModel row)
    {
        if (!row.CanMoveDown)
        {
            return;
        }

        var ordered = _allCategories.OrderBy(c => c.SortOrder).Select(c => c.Id).ToList();
        var index = ordered.IndexOf(row.Id);
        if (index < 0 || index >= ordered.Count - 1)
        {
            return;
        }

        (ordered[index + 1], ordered[index]) = (ordered[index], ordered[index + 1]);
        await CommitCategoryReorderAsync(ordered);
    }

    public async Task ReorderCategoriesAsync(int draggedId, int targetId)
    {
        if (draggedId == targetId || !string.IsNullOrWhiteSpace(SearchText))
        {
            return;
        }

        var ordered = _allCategories.OrderBy(c => c.SortOrder).Select(c => c.Id).ToList();
        var oldIndex = ordered.IndexOf(draggedId);
        var newIndex = ordered.IndexOf(targetId);
        if (oldIndex < 0 || newIndex < 0)
        {
            return;
        }

        ordered.RemoveAt(oldIndex);
        ordered.Insert(newIndex, draggedId);
        await CommitCategoryReorderAsync(ordered);
    }

    private async Task CommitCategoryReorderAsync(List<int> orderedIds)
    {
        var result = await _dictionaryService.ReorderCategoriesAsync(orderedIds);
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        await RefreshAsync();
    }

    public async Task DeleteCategoryAsync(DictionaryCategoryRowViewModel row)
    {
        var result = await _dictionaryService.DeleteCategoryAsync(row.Id);
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        _windowService.ShowNotification($"Категорію «{row.Name}» видалено.", InfoBarSeverity.Success);
        await RefreshAsync();
    }

    #endregion

    #region Одиниці вимірювання

    public async Task DeleteUnitAsync(DictionaryUnitRowViewModel row)
    {
        var result = await _dictionaryService.DeleteUnitAsync(row.Id);
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        _windowService.ShowNotification($"Одиницю вимірювання «{row.Name}» видалено.", InfoBarSeverity.Success);
        await RefreshAsync();
    }

    #endregion

    #region Техніка

    [RelayCommand]
    private async Task CreateEquipmentAsync()
    {
        var name = NewEquipmentName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name))
        {
            _windowService.ShowNotification("Введіть назву техніки або обладнання.", InfoBarSeverity.Warning);
            return;
        }

        var result = await _dictionaryService.CreateEquipmentAsync(new SaveEquipmentRequest(name));
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        NewEquipmentName = string.Empty;
        _windowService.ShowNotification($"Техніку «{result.Value.Name}» додано до довідника.", InfoBarSeverity.Success);
        await RefreshAsync();
    }

    public async Task SaveEquipmentEditAsync(DictionarySimpleItemRowViewModel row)
    {
        var newName = row.EditName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(newName))
        {
            _windowService.ShowNotification("Назва техніки не може бути порожньою.", InfoBarSeverity.Warning);
            return;
        }

        var result = await _dictionaryService.UpdateEquipmentAsync(row.Id, new SaveEquipmentRequest(newName, row.Notes));
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        row.IsEditing = false;
        _windowService.ShowNotification($"Запис техніки оновлено: «{result.Value.Name}».", InfoBarSeverity.Success);
        await RefreshAsync();
    }

    public async Task DeleteEquipmentAsync(DictionarySimpleItemRowViewModel row)
    {
        var result = await _dictionaryService.DeleteEquipmentAsync(row.Id);
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        _windowService.ShowNotification($"Техніку «{row.Name}» видалено.", InfoBarSeverity.Success);
        await RefreshAsync();
    }

    #endregion

    #region Відповідальні

    [RelayCommand]
    private async Task CreateAssigneeAsync()
    {
        var name = NewAssigneeName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name))
        {
            _windowService.ShowNotification("Введіть ПІБ майстра або назву бригади.", InfoBarSeverity.Warning);
            return;
        }

        var result = await _dictionaryService.CreateAssigneeAsync(new SaveAssigneeRequest(name));
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        NewAssigneeName = string.Empty;
        _windowService.ShowNotification($"Відповідального «{result.Value.Name}» додано до довідника.", InfoBarSeverity.Success);
        await RefreshAsync();
    }

    public async Task SaveAssigneeEditAsync(DictionarySimpleItemRowViewModel row)
    {
        var newName = row.EditName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(newName))
        {
            _windowService.ShowNotification("Ім'я або назва бригади не може бути порожньою.", InfoBarSeverity.Warning);
            return;
        }

        var result = await _dictionaryService.UpdateAssigneeAsync(row.Id, new SaveAssigneeRequest(newName, row.Notes));
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        row.IsEditing = false;
        _windowService.ShowNotification($"Відповідального оновлено: «{result.Value.Name}».", InfoBarSeverity.Success);
        await RefreshAsync();
    }

    public async Task DeleteAssigneeAsync(DictionarySimpleItemRowViewModel row)
    {
        var result = await _dictionaryService.DeleteAssigneeAsync(row.Id);
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        _windowService.ShowNotification($"Відповідального «{row.Name}» видалено.", InfoBarSeverity.Success);
        await RefreshAsync();
    }

    #endregion

    private void ApplyFilterToAllLists()
    {
        var search = SearchText?.Trim();
        var hasSearch = !string.IsNullOrWhiteSpace(search);

        Categories.Clear();
        var orderedCats = _allCategories.OrderBy(c => c.SortOrder).ToList();
        for (var i = 0; i < orderedCats.Count; i++)
        {
            var cat = orderedCats[i];
            if (hasSearch && !cat.Name.Contains(search!, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Categories.Add(new DictionaryCategoryRowViewModel(
                cat,
                displayPriority: i + 1,
                canMoveUp: !hasSearch && i > 0,
                canMoveDown: !hasSearch && i < orderedCats.Count - 1));
        }
        IsCategoriesEmpty = Categories.Count == 0;

        Units.Clear();
        foreach (var u in _allUnits)
        {
            if (hasSearch
                && !u.Name.Contains(search!, StringComparison.OrdinalIgnoreCase)
                && !u.ShortName.Contains(search!, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Units.Add(new DictionaryUnitRowViewModel(u));
        }
        IsUnitsEmpty = Units.Count == 0;

        Equipment.Clear();
        foreach (var eq in _allEquipment)
        {
            if (hasSearch && !eq.Name.Contains(search!, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Equipment.Add(new DictionarySimpleItemRowViewModel(
                eq.Id, eq.Name, eq.Notes, eq.RepairOrderCount, eq.CanDelete, "техніку"));
        }
        IsEquipmentEmpty = Equipment.Count == 0;

        Assignees.Clear();
        foreach (var asg in _allAssignees)
        {
            if (hasSearch && !asg.Name.Contains(search!, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Assignees.Add(new DictionarySimpleItemRowViewModel(
                asg.Id, asg.Name, asg.Notes, asg.RepairOrderCount, asg.CanDelete, "відповідального"));
        }
        IsAssigneesEmpty = Assignees.Count == 0;
    }
}


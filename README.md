# Складський облік

Desktop-додаток для обліку складських матеріалів, ремонтних відомостей та витрат на техніку. Додаток розроблено для Windows із використанням WinUI 3 і зберігає дані локально в SQLite.

## Можливості

- облік матеріалів за категоріями та одиницями виміру;
- індивідуальні та групові коригування залишків;
- історія рухів складу та функції Undo / Redo;
- створення, редагування та закриття ремонтних відомостей;
- перевірка наявності матеріалів перед списанням;
- архівування ремонтних відомостей з імпортом та експортом архіву;
- довідники категорій, одиниць виміру, техніки та відповідальних;
- аналітика витрат за період із порівнянням попереднього періоду;
- експорт залишків, відомостей і статистики в PDF або Excel;
- імпорт даних із старого Excel-файлу;
- резервне копіювання, відновлення та автоматичне керування копіями;
- налаштування папок експорту, префікса номерів і поведінки інтерфейсу.

## Скріншоти

<p align="center">
  <img src="docs/screenshots/materials.png" alt="Залишки" width="100%">
</p>
<p align="center">
  <img src="docs/screenshots/repairs.png" alt="Ремонтні відомості" width="100%">
</p>
<p align="center">
  <img src="docs/screenshots/analytics.png" alt="Статистика витрат" width="100%">
</p>

## Технології

- .NET 10 і C# 14;
- WinUI 3 / Windows App SDK;
- Entity Framework Core;
- SQLite;
- CommunityToolkit.Mvvm;
- ClosedXML для Excel;
- QuestPDF для PDF;
- xUnit для тестів.

## Вимоги

- Windows 10 версії 1809 або новішої;
- .NET 10 SDK;
- Visual Studio 2022 або новішої з компонентами:
  - **.NET desktop development**;
  - **Windows application development**;
  - Windows 10/11 SDK.

## Запуск

Клонувати репозиторій і відкрити `Warehouse.slnx` у Visual Studio, потім встановити проєкт `Warehouse/Warehouse` як запускний і натиснути **Start**.

Або запустити додаток з термінала Windows:

```powershell
dotnet restore Warehouse.slnx
dotnet run --project Warehouse/Warehouse/Warehouse.csproj -p:Platform=x64
```

Підтримуються конфігурації для `x86`, `x64` та `ARM64`.

## Тестування

Запустити набори тестів .NET:

```powershell
dotnet test Warehouse/Warehouse.Tests/Warehouse.Tests.csproj
```

Або виконати всі проєкти рішення:

```powershell
dotnet test Warehouse.slnx
```

## Структура проєкту

```text
Warehouse/
├── Warehouse.Core/       # Доменні моделі, EF Core, служби та контракти
├── Warehouse/            # WinUI-додаток, XAML-представлення та ViewModel-и
└── Warehouse.Tests/      # Інтеграційні та unit-тести
Warehouse.slnx
```

## Збереження даних

- база даних SQLite: `%LOCALAPPDATA%\Warehouse\warehouse.db`;
- налаштування: `%LOCALAPPDATA%\Warehouse\settings.json`;
- резервні копії за замовчуванням: `%USERPROFILE%\Documents\Warehouse\Backups`.

Шлях резервного копіювання та папку експорту можна змінити в розділі **Налаштування**.

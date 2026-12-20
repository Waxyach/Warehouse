using System.IO.Compression;
using System.Text;
using ClosedXML.Excel;
using Warehouse.Core.Common;
using Warehouse.Core.Contracts.Import;
using Xunit;

namespace Warehouse.Tests;

public sealed class ExcelImportTests
{
    [Fact]
    public async Task PreviewAndExecute_HandlesLatinSheetName_Anomalies_Units_And_SeparateDuplicates()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: false);

        var excelPath = Path.Combine(harness.TempDirectory, "LegacyWarehouse.xlsx");
        CreateSampleLegacyWorkbook(excelPath, useDistinctThemeColors: false);

        // 1. Попередній перегляд (за замовчуванням: без сумування дублікатів, палітра програми)
        var previewRes = await harness.ExcelImport.PreviewExcelImportAsync(
            excelPath,
            new ExcelImportOptions(ExcelImportMode.ReplaceStock, MergeDuplicatesInCategory: false, UseAppColorPalette: true));

        Assert.True(previewRes.IsSuccess);
        var preview = previewRes.Value;

        Assert.Equal("Cклад", preview.WorksheetName); // Латинська 'C' U+0043
        Assert.False(preview.ExcelHasDistinctCategoryColors); // В усіх категорій однаковий #DDD9C3
        Assert.True(preview.CanReplaceStock);
        Assert.Equal(2, preview.CategoriesCount);
        Assert.Equal(11, preview.MaterialsCount); // 11 валідних позицій (дублікати окремі)
        Assert.True(preview.SkippedRowsCount >= 3); // Порожній рядок з номером в A + 2 підзаголовки
        Assert.True(preview.WarningsCount > 0);
        Assert.Contains(preview.Categories, c => c.Name == "Кругляк та штоки");
        Assert.Contains(preview.Categories, c => c.Name == "Фарби та витратники");

        // Різні кольори з палітри програми.
        Assert.NotEqual(preview.Categories[0].ColorHex, preview.Categories[1].ColorHex);

        // 2. Виконання імпорту
        var execRes = await harness.ExcelImport.ExecuteExcelImportAsync(
            excelPath,
            new ExcelImportOptions(ExcelImportMode.ReplaceStock, MergeDuplicatesInCategory: false, UseAppColorPalette: true));

        Assert.True(execRes.IsSuccess);
        Assert.Equal(2, execRes.Value.CategoriesImported);
        Assert.Equal(11, execRes.Value.MaterialsImported);
        Assert.True(File.Exists(execRes.Value.SafetyBackupPath));
        Assert.StartsWith("pre_import_", Path.GetFileName(execRes.Value.SafetyBackupPath), StringComparison.OrdinalIgnoreCase);

        var units = await harness.Dictionaries.GetUnitsAsync();
        var materials = await harness.Stock.GetMaterialsAsync();

        // Перевірка від'ємного залишку -> 0
        var rod = materials.Single(m => m.Name == "Кругляк Ст45 Ø40");
        Assert.Equal(0m, rod.Quantity);
        Assert.Equal("кг", rod.UnitShortName);

        // Перевірка похибки float 3.700000000000006 -> 3.70 та п.м. (сумісна з м, коефіцієнт 1).
        var hose = materials.Single(m => m.Name == "Шланг армований");
        Assert.Equal(3.70m, hose.Quantity);
        Assert.Equal("п.м.", hose.UnitShortName);
        var pmUnit = units.Single(u => u.ShortName == "п.м.");
        var meterUnit = units.Single(u => u.ShortName == "м");
        Assert.Equal(meterUnit.Id, pmUnit.BaseUnitId);
        Assert.Equal(1m, pmUnit.FactorToBase);

        // Перевірка дробової «шт» -> «шт. (дроб.)» (сумісна з «шт.», коефіцієнт 1, 2 знаки).
        var paint = materials.Single(m => m.Name == "Фарба емаль синя");
        Assert.Equal(3.55m, paint.Quantity);
        Assert.Equal("шт. (дроб.)", paint.UnitShortName);
        var fracPcsUnit = units.Single(u => u.ShortName == "шт. (дроб.)");
        var pcsUnit = units.Single(u => u.ShortName == "шт.");
        Assert.Equal(pcsUnit.Id, fracPcsUnit.BaseUnitId);
        Assert.Equal(1m, fracPcsUnit.FactorToBase);
        Assert.Equal(2, fracPcsUnit.DecimalPlaces);

        // Перевірка десятих часток мм (12.5 мм)
        var bushing = materials.Single(m => m.Name == "Втулка бронзова");
        Assert.Equal(12.5m, bushing.Quantity);
        Assert.Equal("мм", bushing.UnitShortName);

        // Перевірка нормалізації одиниць: бита 'SP) (ED в порт)' -> шт., 'шг' -> шт., 'кмпл.' -> компл., 'гр' -> г, 'м2' -> м²
        Assert.Equal("шт.", materials.Single(m => m.Name == "Фітинг гідравлічний").UnitShortName);
        Assert.Equal("шт.", materials.Single(m => m.Name == "Гайка М10").UnitShortName);
        Assert.Equal("компл.", materials.Single(m => m.Name == "Ремкомплект циліндра").UnitShortName);
        Assert.Equal("г", materials.Single(m => m.Name == "Мастило графітне").UnitShortName);
        Assert.Equal("м²", materials.Single(m => m.Name == "Пароніт 2 мм").UnitShortName);

        // Перевірка дублікатів як окремих позицій
        Assert.Contains(materials, m => m.Name == "Шток Ø 56" && m.Quantity == 900m);
        Assert.Contains(materials, m => m.Name == "Шток Ø 56 (2)" && m.Quantity == 570m);
    }

    [Fact]
    public async Task MergeDuplicatesOption_SumsCompatibleDuplicatesInSameCategory()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: false);

        var excelPath = Path.Combine(harness.TempDirectory, "MergeDups.xlsx");
        CreateSampleLegacyWorkbook(excelPath, useDistinctThemeColors: true);

        var preview = (await harness.ExcelImport.PreviewExcelImportAsync(
            excelPath,
            new ExcelImportOptions(ExcelImportMode.ReplaceStock, MergeDuplicatesInCategory: true, UseAppColorPalette: false))).Value;

        Assert.True(preview.ExcelHasDistinctCategoryColors);
        Assert.Equal(10, preview.MaterialsCount); // 2 дублікати «Шток Ø 56» об'єднано в 1

        var exec = await harness.ExcelImport.ExecuteExcelImportAsync(
            excelPath,
            new ExcelImportOptions(ExcelImportMode.ReplaceStock, MergeDuplicatesInCategory: true, UseAppColorPalette: false));

        Assert.True(exec.IsSuccess);
        var materials = await harness.Stock.GetMaterialsAsync();
        var merged = materials.Single(m => m.Name == "Шток Ø 56");
        Assert.Equal(1470m, merged.Quantity); // 900 + 570 мм
    }

    [Fact]
    public async Task ReplaceMode_IsBlockedWhenRepairOrdersExist_WhileAppendSucceeds()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true); // Містить тестові ремонтні відомості

        var excelPath = Path.Combine(harness.TempDirectory, "AppendTest.xlsx");
        CreateSampleLegacyWorkbook(excelPath, useDistinctThemeColors: false);

        var preview = (await harness.ExcelImport.PreviewExcelImportAsync(
            excelPath,
            new ExcelImportOptions(ExcelImportMode.ReplaceStock))).Value;

        Assert.False(preview.CanReplaceStock);
        Assert.NotNull(preview.ReplaceBlockedReason);

        var replaceFail = await harness.ExcelImport.ExecuteExcelImportAsync(
            excelPath,
            new ExcelImportOptions(ExcelImportMode.ReplaceStock));
        Assert.True(replaceFail.IsFailure);
        Assert.Equal(ErrorCode.InUse, replaceFail.Error!.Code);

        var appendOk = await harness.ExcelImport.ExecuteExcelImportAsync(
            excelPath,
            new ExcelImportOptions(ExcelImportMode.AppendToExisting));
        Assert.True(appendOk.IsSuccess);
        Assert.Equal(11, appendOk.Value.MaterialsImported);
    }

    [Fact]
    public async Task SanitizeExcelZip_StripsDrawingsActiveXGifsAndCorruptedDefinedNames_PreservingStylesAndData()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: false);

        var excelPath = Path.Combine(harness.TempDirectory, "LegacyWithDrawingsAndActiveX.xlsx");
        CreateSampleLegacyWorkbook(excelPath, useDistinctThemeColors: true);

        // Додаємо у ZIP-архів проблемні елементи старого Excel: xl/drawings, xl/activeX, xl/media/*.gif, calcChain.xml,
        // биті <definedNames>, <drawing/>, <legacyDrawing/>, <controls>, <oleObjects>, <tableParts> та .rels
        var tempZip = Path.Combine(harness.TempDirectory, "Injected.xlsx");
        using (var srcFs = File.OpenRead(excelPath))
        using (var srcZip = new ZipArchive(srcFs, ZipArchiveMode.Read))
        using (var dstFs = File.Create(tempZip))
        using (var dstZip = new ZipArchive(dstFs, ZipArchiveMode.Create))
        {
            foreach (var entry in srcZip.Entries)
            {
                var target = dstZip.CreateEntry(entry.FullName);
                using var s = entry.Open();
                using var d = target.Open();

                if (string.Equals(entry.FullName, "xl/workbook.xml", StringComparison.OrdinalIgnoreCase))
                {
                    using var sr = new StreamReader(s, Encoding.UTF8);
                    var xml = sr.ReadToEnd();
                    xml = xml.Replace("</workbook>",
                        "<definedNames><definedName name=\"_BrokenName\">#REF!</definedName></definedNames><calcPr calcId=\"12345\"/></workbook>");
                    using var sw = new StreamWriter(d, new UTF8Encoding(false));
                    sw.Write(xml);
                }
                else if (string.Equals(entry.FullName, "xl/worksheets/sheet2.xml", StringComparison.OrdinalIgnoreCase))
                {
                    using var sr = new StreamReader(s, Encoding.UTF8);
                    var xml = sr.ReadToEnd();
                    xml = xml.Replace("</worksheet>",
                        "<drawing r:id=\"rId99\"/><legacyDrawing r:id=\"rId98\"/><legacyDrawingHF r:id=\"rId97\"/><controls><control r:id=\"rId96\"/></controls><oleObjects><oleObject r:id=\"rId95\"/></oleObjects><tableParts count=\"1\"><tablePart r:id=\"rId94\"/></tableParts></worksheet>");
                    using var sw = new StreamWriter(d, new UTF8Encoding(false));
                    sw.Write(xml);
                }
                else
                {
                    s.CopyTo(d);
                }
            }

            void AddTextEntry(string name, string content)
            {
                var e = dstZip.CreateEntry(name);
                using var sw = new StreamWriter(e.Open(), new UTF8Encoding(false));
                sw.Write(content);
            }

            AddTextEntry("xl/drawings/drawing1.xml", "<xdr:wsDr/>");
            AddTextEntry("xl/activeX/activeX1.xml", "<ax:ocx/>");
            AddTextEntry("xl/media/image1.gif", "GIF89a");
            AddTextEntry("xl/calcChain.xml", "<calcChain/>");
            AddTextEntry("xl/worksheets/_rels/sheet2.xml.rels",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId99\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/drawing\" Target=\"../drawings/drawing1.xml\"/>" +
                "<Relationship Id=\"rId98\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/vmlDrawing\" Target=\"../drawings/vmlDrawing1.vml\"/>" +
                "<Relationship Id=\"rId96\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/control\" Target=\"../activeX/activeX1.xml\"/>" +
                "<Relationship Id=\"rId95\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/oleObject\" Target=\"../embeddings/oleObject1.bin\"/>" +
                "</Relationships>");
        }

        var preview = await harness.ExcelImport.PreviewExcelImportAsync(
            tempZip,
            new ExcelImportOptions(ExcelImportMode.ReplaceStock, MergeDuplicatesInCategory: false, UseAppColorPalette: false));

        Assert.True(preview.IsSuccess);
        Assert.Equal("Cклад", preview.Value.WorksheetName);
        Assert.True(preview.Value.ExcelHasDistinctCategoryColors); // Тема/кольори та жирний шрифт збережені
        Assert.Equal(2, preview.Value.CategoriesCount);
        Assert.Equal(11, preview.Value.MaterialsCount);
    }

    private static void CreateSampleLegacyWorkbook(string path, bool useDistinctThemeColors)
    {
        using var wb = new XLWorkbook();
        wb.AddWorksheet("Інший аркуш");

        // Латинська 'C' (U+0043) + кириличні 'клад'
        var ws = wb.AddWorksheet("Cклад");

        // Шапка на рядку 4 (колонки B, C, F як у реальному файлі)
        ws.Cell(4, 1).Value = "№";
        ws.Cell(4, 2).Value = "Наименование товара";
        ws.Cell(4, 3).Value = "Ед. изм.";
        ws.Cell(4, 4).Value = "Приход";
        ws.Cell(4, 5).Value = "Расход";
        ws.Cell(4, 6).Value = "Остатки";

        // Категорія 1 (з суфіксом V та подвійним пробілом)
        ws.Cell(5, 1).Value = 1;
        ws.Cell(5, 2).Value = "Кругляк  та штоки  V ";
        ws.Cell(5, 2).Style.Font.Bold = true;
        if (useDistinctThemeColors)
        {
            ws.Cell(5, 2).Style.Fill.BackgroundColor = XLColor.FromTheme(XLThemeColor.Accent1, 0.4);
        }
        else
        {
            ws.Cell(5, 2).Style.Fill.BackgroundColor = XLColor.FromHtml("#DDD9C3");
        }

        // Інформаційний підзаголовок (без A, Ед, Остатки) -> пропустити
        ws.Cell(6, 2).Value = "Висування стріли: 20 комплектів";

        // Матеріали категорії 1
        ws.Cell(7, 2).Value = "Кругляк Ст45 Ø40";
        ws.Cell(7, 3).Value = "кг";
        ws.Cell(7, 6).Value = -80.3;

        ws.Cell(8, 2).Value = "Шток Ø 56";
        ws.Cell(8, 3).Value = "мм";
        ws.Cell(8, 6).Value = 900;

        ws.Cell(9, 2).Value = "Шток Ø 56";
        ws.Cell(9, 3).Value = "мм";
        ws.Cell(9, 6).Value = 570;

        ws.Cell(10, 2).Value = "Втулка бронзова";
        ws.Cell(10, 3).Value = "мм";
        ws.Cell(10, 6).Value = 12.5;

        ws.Cell(11, 2).Value = "Шланг армований";
        ws.Cell(11, 3).Value = "м.п.";
        ws.Cell(11, 6).Value = 3.700000000000006;

        // Категорія 2
        ws.Cell(12, 1).Value = 2;
        ws.Cell(12, 2).Value = "Фарби та витратники V";
        ws.Cell(12, 2).Style.Font.Bold = true;
        if (useDistinctThemeColors)
        {
            ws.Cell(12, 2).Style.Fill.BackgroundColor = XLColor.FromTheme(XLThemeColor.Accent6, 0.2);
        }
        else
        {
            ws.Cell(12, 2).Style.Fill.BackgroundColor = XLColor.FromHtml("#DDD9C3");
        }

        // Ще один підзаголовок -> пропустити
        ws.Cell(13, 2).Value = "Коробка 2 V";

        ws.Cell(14, 2).Value = "Фарба емаль синя";
        ws.Cell(14, 3).Value = "шт";
        ws.Cell(14, 6).Value = 3.55;

        ws.Cell(15, 2).Value = "Фітинг гідравлічний";
        ws.Cell(15, 3).Value = "SP) (ED в порт)";
        ws.Cell(15, 6).Value = 4;

        ws.Cell(16, 2).Value = "Гайка М10";
        ws.Cell(16, 3).Value = "шг";
        ws.Cell(16, 6).Value = 50;

        ws.Cell(17, 2).Value = "Ремкомплект циліндра";
        ws.Cell(17, 3).Value = "кмпл.";
        ws.Cell(17, 6).Value = 2;

        ws.Cell(18, 2).Value = "Мастило графітне";
        ws.Cell(18, 3).Value = "гр";
        ws.Cell(18, 6).Value = 450;

        ws.Cell(19, 2).Value = "Пароніт 2 мм";
        ws.Cell(19, 3).Value = "м2";
        ws.Cell(19, 6).Value = 1.25;

        // Порожній хвостовий рядок з номером у колонці A -> пропустити
        ws.Cell(20, 1).Value = 99;

        wb.SaveAs(path);
    }
}


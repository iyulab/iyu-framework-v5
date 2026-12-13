namespace Iyu.BulkImport.Excel;

/// <summary>Stages a workbook sheet through <see cref="IyuImportService"/>.</summary>
public static class IyuImportServiceExcelExtensions
{
    /// <summary>
    /// Stages one sheet of a workbook — <see cref="ExcelTable.Read"/> bounded by the service's limits, then
    /// <see cref="IyuImportService.StageAsync"/>. The file's size and, for <c>.xlsx</c>, what it unpacks to are bounded by
    /// <see cref="IyuBulkImportOptions.MaxInputChars"/> read as bytes.
    /// </summary>
    /// <param name="service">The import service.</param>
    /// <param name="templateKey">A declared template.</param>
    /// <param name="workbook">The file.</param>
    /// <param name="sheet">The sheet's name; null for the first.</param>
    /// <param name="source">The input's name, for a person (a file name); null for none.</param>
    /// <param name="userId">Who uploaded it; null when the host does not say.</param>
    /// <param name="cancellationToken">Cancels the staging.</param>
    /// <exception cref="ImportInputException">As for <see cref="ExcelTable.Read"/> and <see cref="IyuImportService.StageAsync"/>.</exception>
    public static Task<ImportJob> StageExcelAsync(
        this IyuImportService service, string templateKey, Stream workbook, string? sheet = null, string? source = null,
        string? userId = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        var options = service.Options;
        var template = service.Template(templateKey);
        var table = ExcelTable.Read(workbook, sheet, options.MaxRows + template.HeaderRow, options.MaxInputChars, options.MaxColumns);
        return service.StageAsync(templateKey, table, source, userId, cancellationToken);
    }
}

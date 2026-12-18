namespace DfE.CheckPerformanceData.Infrastructure.Ingress;

/// <summary>
/// One schema error in a supplier file. It names the place and the broken rule. Apart from the
/// LAESTAB, it never holds the value of a cell, because a supplier file holds personal data.
/// </summary>
/// <param name="DataFile">The name of the data file slot.</param>
/// <param name="Row">The row in the CSV file, where the header is row 1. Null for a generated sample data row.</param>
/// <param name="Field">The schema property, or the list of properties that the file does not have.</param>
public sealed record IngressRowError(string Laestab, string DataFile, int? Row, string Field, string Problem);

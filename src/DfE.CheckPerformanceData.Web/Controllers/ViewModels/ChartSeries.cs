namespace DfE.CheckPerformanceData.Web.Controllers.ViewModels;

public sealed record ChartSeries(string Name, string Colour, ChartMarker Marker, IReadOnlyList<double> Values);

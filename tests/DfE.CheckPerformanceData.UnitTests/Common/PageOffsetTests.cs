using DfE.CheckPerformanceData.Application.Common;

namespace DfE.CheckPerformanceData.Application.UnitTests.Common;

// A page number comes from a query string. Multiplied out in int arithmetic, a large one wraps to
// a negative OFFSET, which the database refuses with a 500. The offset is worked out in long
// arithmetic and held inside int.
public class PageOffsetTests
{
    [Theory]
    [InlineData(1, 20, 0)]
    [InlineData(3, 20, 40)]
    [InlineData(0, 20, 0)]
    [InlineData(-5, 20, 0)]
    [InlineData(int.MaxValue, 50, int.MaxValue)]
    [InlineData(107374184, 20, int.MaxValue)]
    public void Skip_IsNeverNegative_AndNeverWraps(int page, int pageSize, int expected)
    {
        Assert.Equal(expected, PageOffset.Skip(page, pageSize));
    }
}

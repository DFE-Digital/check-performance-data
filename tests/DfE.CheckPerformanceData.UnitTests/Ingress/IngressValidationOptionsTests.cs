using System.ComponentModel.DataAnnotations;
using DfE.CheckPerformanceData.Infrastructure.Ingress;

namespace DfE.CheckPerformanceData.Application.UnitTests.Ingress;

public sealed class IngressValidationOptionsTests
{
    private static bool IsValid(IngressValidationOptions options) =>
        Validator.TryValidateObject(options, new ValidationContext(options), null, validateAllProperties: true);

    [Fact]
    public void The_default_is_valid() => Assert.True(IsValid(new IngressValidationOptions()));

    [Theory]
    [InlineData(0)]
    [InlineData(IngressValidationOptions.HighestMaxErrorsShown + 1)]
    public void A_limit_out_of_range_is_not_valid(int limit) =>
        Assert.False(IsValid(new IngressValidationOptions { MaxErrorsShown = limit }));
}

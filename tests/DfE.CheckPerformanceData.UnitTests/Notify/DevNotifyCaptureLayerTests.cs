using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notify;

// The development email page in Web reads the capture through types that Application defines.
// Web depends on Application, not on Infrastructure.
public sealed class DevNotifyCaptureLayerTests
{
    [Fact]
    public void TheCaptureTypesTheWebPageReads_AreInApplication()
    {
        var application = typeof(INotifyEmailClient).Assembly;

        Assert.Same(application, typeof(IDevNotifyCapture).Assembly);
        Assert.Same(application, typeof(DevCapturedEmail).Assembly);
    }
}

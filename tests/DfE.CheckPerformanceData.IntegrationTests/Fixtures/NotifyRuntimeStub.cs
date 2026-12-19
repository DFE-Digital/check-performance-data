using DfE.CheckPerformanceData.Application.Notify;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Fixtures;

// An INotifyRuntime stand-in for tests that build a service which needs the runtime but do not
// test it. The outbox simulates, so nothing reads as held.
public static class NotifyRuntimeStub
{
    public static INotifyRuntime Simulating()
    {
        var runtime = Substitute.For<INotifyRuntime>();
        runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(new NotifyRuntimeState(
            Mode: NotifyMode.NoKey, KeySource: ValueSource.None, KeyName: null, KeyLast4: null,
            TemplateId: null, TemplateIdSource: ValueSource.None, ReplyToId: null, ReplyToIdSource: ValueSource.None,
            SendingEnabled: true, ServiceLabel: NotifyRuntimeState.UnlabelledNotSendingLabel,
            ConfiguredValueWarnings: [], DirectSends: DirectSendBehaviour.Mock, Outbox: OutboxBehaviour.Simulate));
        return runtime;
    }
}

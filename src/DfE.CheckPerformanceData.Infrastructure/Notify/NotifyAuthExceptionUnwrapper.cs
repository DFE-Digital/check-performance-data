namespace DfE.CheckPerformanceData.Infrastructure.Notify;

// The SDK signs a request — checking the service id and secret are GUIDs — synchronously inside
// what looks like an async method. Only construction throws the bare NotifyAuthException;
// signing failures on every authenticated call come back wrapped in an AggregateException
// (proven against the real SDK by NotifyApiKeyFormatSdkContractTests). A caller that only catches
// the bare type never sees the wrapped case and ends up treating a rejected key as an ordinary,
// retryable failure.
internal static class NotifyAuthExceptionUnwrapper
{
    public static bool IsNotifyAuthException(Exception ex) => ex switch
    {
        global::Notify.Exceptions.NotifyAuthException => true,
        AggregateException aggregate => aggregate.Flatten().InnerExceptions
            .Any(inner => inner is global::Notify.Exceptions.NotifyAuthException),
        _ => false
    };
}

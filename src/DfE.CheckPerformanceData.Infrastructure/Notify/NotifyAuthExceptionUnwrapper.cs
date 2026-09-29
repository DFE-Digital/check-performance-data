namespace DfE.CheckPerformanceData.Infrastructure.Notify;

// The SDK signs a request — checking the service id and secret are GUIDs — synchronously inside
// what looks like an async method, so that failure comes back as a bare NotifyAuthException from
// some call shapes and wrapped in an AggregateException from others (proven against the real SDK
// by NotifyApiKeyFormatSdkContractTests). A caller that only catches the bare type never sees the
// wrapped case and ends up treating a rejected key as an ordinary, retryable failure.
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

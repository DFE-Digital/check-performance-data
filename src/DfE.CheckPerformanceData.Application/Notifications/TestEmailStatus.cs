using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Application.Notifications;

public enum TestEmailStatus { Sent, Logged, SendFailed, NoIdentity, InvalidAddress, NotOnGuestList, Suppressed }

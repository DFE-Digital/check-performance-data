namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// One page-follow welcome that waits on <see cref="IPageFollowWelcomeQueue"/>. It holds ids only,
/// no address: <see cref="IPageFollowWelcomeService"/> reads the address when it sends.
/// </summary>
public sealed record PageFollowWelcome(string UserSub, Guid PageNodeId);

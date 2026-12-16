using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Entities;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace DfE.CheckPerformanceData.Persistence.Contexts;

public interface IPortalDbContext
{
    DatabaseFacade Database { get; }
    ChangeTracker ChangeTracker { get; }

    DbSet<ChangeRequest> ChangeRequests { get; }
    DbSet<AuditEntry> AuditEntries { get; }
    DbSet<CheckingWindow> CheckingWindows { get; }
    DbSet<CheckingWindowDataset> CheckingWindowDatasets { get; }
    DbSet<CheckingExercise> CheckingExercises { get; }
    DbSet<CheckingExerciseExtension> CheckingExerciseExtensions { get; }
    DbSet<CheckingExerciseExtensionSchool> CheckingExerciseExtensionSchools { get; }
    DbSet<CheckingWindowSampleSchool> CheckingWindowSampleSchools { get; }
    DbSet<ContentBlock> ContentBlocks { get; }
    DbSet<ContentBlockVersion> ContentBlockVersions { get; }
    DbSet<HomeBanner> HomeBanners { get; }
    DbSet<HomeBannerVersion> HomeBannerVersions { get; }
    DbSet<MediaAsset> MediaAssets { get; }
    DbSet<MediaAssetVersion> MediaAssetVersions { get; }
    DbSet<MediaUsage> MediaUsages { get; }
    DbSet<MediaFolder> MediaFolders { get; }
    DbSet<ContentStagingSession> ContentStagingSessions { get; }
    DbSet<RulesConfigVersion> RulesConfigVersions { get; }
    DbSet<Setting> Settings { get; }
    DbSet<Country> Countries { get; }
    DbSet<QueueMessageEntity> QueueMessages { get; }
    DbSet<DeadLetterEntity> DeadLetters { get; }
    DbSet<DevZendeskTicket> DevZendeskTickets { get; }
    DbSet<ContactMessage> ContactMessages { get; }
    DbSet<EgressRun> EgressRuns { get; }
    DbSet<EgressRunOutput> EgressRunOutputs { get; }
    DbSet<EgressNewLearner> EgressNewLearners { get; }
    DbSet<EgressRemoveLearner> EgressRemoveLearners { get; }
    DbSet<QueueMetricEvent> QueueMetricEvents { get; }
    DbSet<ShareToken> ShareTokens { get; }
    DbSet<PageNode> PageNodes { get; }
    DbSet<PageNodeVersion> PageNodeVersions { get; }
    DbSet<AdminSectionAccess> AdminSectionAccesses { get; }
    DbSet<AppLog> AppLogs { get; }
    DbSet<OrganisationLogin> OrganisationLogins { get; }
    DbSet<SearchEvent> SearchEvents { get; }
    DbSet<SearchEventResult> SearchEventResults { get; }
    DbSet<SearchMessage> SearchMessages { get; }
    DbSet<Subscriber> Subscribers { get; }
    DbSet<PageSubscription> PageSubscriptions { get; }
    DbSet<PageFollowerList> PageFollowerLists { get; }
    DbSet<MailingList> MailingLists { get; }
    DbSet<ListSubscription> ListSubscriptions { get; }
    DbSet<SubscriberToken> SubscriberTokens { get; }
    DbSet<NotificationRateLimit> NotificationRateLimits { get; }
    DbSet<EmailTemplate> EmailTemplates { get; }
    DbSet<EmailTemplateVersion> EmailTemplateVersions { get; }
    DbSet<EmailTemplateEvent> EmailTemplateEvents { get; }
    DbSet<NotificationSend> NotificationSends { get; }
    DbSet<NotificationSendRecipient> NotificationSendRecipients { get; }
    DbSet<NotificationDigestItem> NotificationDigestItems { get; }
    DbSet<NotificationDigestRun> NotificationDigestRuns { get; }
    DbSet<NotificationRule> NotificationRules { get; }
    DbSet<SubscriptionEvent> SubscriptionEvents { get; }
    DbSet<ProtectedKey> ProtectedKeys { get; }
    DbSet<NotifyServiceSettingsRow> NotifyServiceSettings { get; }
    DbSet<EmailLogEntry> EmailLogEntries { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
    Task ExecuteInTransactionAsync(Func<Task> work, CancellationToken cancellationToken = default);
    Task<T> ExecuteInTransactionAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken = default);
}
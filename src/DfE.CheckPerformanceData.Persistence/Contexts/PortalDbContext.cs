using System.Text.Json;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Persistence.Analytics;
using DfE.CheckPerformanceData.Persistence.Configurations;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace DfE.CheckPerformanceData.Persistence.Contexts;

public sealed class PortalDbContext(
    DbContextOptions<PortalDbContext> options,
    ICurrentUserService currentUserService) : DbContext(options), IPortalDbContext
{
    public DbSet<CheckingWindow> CheckingWindows => Set<CheckingWindow>();
    public DbSet<CheckingWindowDataset> CheckingWindowDatasets => Set<CheckingWindowDataset>();
    public DbSet<CheckingExercise> CheckingExercises => Set<CheckingExercise>();
    public DbSet<CheckingExerciseExtension> CheckingExerciseExtensions => Set<CheckingExerciseExtension>();
    public DbSet<CheckingExerciseExtensionSchool> CheckingExerciseExtensionSchools => Set<CheckingExerciseExtensionSchool>();
    public DbSet<CheckingWindowSampleSchool> CheckingWindowSampleSchools => Set<CheckingWindowSampleSchool>();
    public DbSet<ContentBlock> ContentBlocks => Set<ContentBlock>();
    public DbSet<ContentBlockVersion> ContentBlockVersions => Set<ContentBlockVersion>();
    public DbSet<HomeBanner> HomeBanners => Set<HomeBanner>();
    public DbSet<HomeBannerVersion> HomeBannerVersions => Set<HomeBannerVersion>();
    public DbSet<MediaAsset> MediaAssets => Set<MediaAsset>();
    public DbSet<MediaAssetVersion> MediaAssetVersions => Set<MediaAssetVersion>();
    public DbSet<MediaUsage> MediaUsages => Set<MediaUsage>();
    public DbSet<MediaFolder> MediaFolders => Set<MediaFolder>();
    public DbSet<ContentStagingSession> ContentStagingSessions => Set<ContentStagingSession>();
    public DbSet<RulesConfigVersion> RulesConfigVersions => Set<RulesConfigVersion>();
    public DbSet<ChangeRequest> ChangeRequests => Set<ChangeRequest>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<Country> Countries => Set<Country>();
    public DbSet<Setting> Settings => Set<Setting>();
    public DbSet<QueueMessageEntity> QueueMessages => Set<QueueMessageEntity>();
    public DbSet<DeadLetterEntity> DeadLetters => Set<DeadLetterEntity>();
    public DbSet<DevZendeskTicket> DevZendeskTickets => Set<DevZendeskTicket>();
    public DbSet<ContactMessage> ContactMessages => Set<ContactMessage>();
    public DbSet<EgressRun> EgressRuns => Set<EgressRun>();
    public DbSet<EgressRunOutput> EgressRunOutputs => Set<EgressRunOutput>();
    public DbSet<EgressNewLearner> EgressNewLearners => Set<EgressNewLearner>();
    public DbSet<EgressRemoveLearner> EgressRemoveLearners => Set<EgressRemoveLearner>();
    public DbSet<QueueMetricEvent> QueueMetricEvents => Set<QueueMetricEvent>();
    public DbSet<ShareToken> ShareTokens => Set<ShareToken>();
    public DbSet<PageNode> PageNodes => Set<PageNode>();
    public DbSet<PageNodeVersion> PageNodeVersions => Set<PageNodeVersion>();
    public DbSet<AdminSectionAccess> AdminSectionAccesses => Set<AdminSectionAccess>();
    public DbSet<AppLog> AppLogs => Set<AppLog>();
    public DbSet<OrganisationLogin> OrganisationLogins => Set<OrganisationLogin>();
    public DbSet<SearchEvent> SearchEvents => Set<SearchEvent>();
    public DbSet<SearchEventResult> SearchEventResults => Set<SearchEventResult>();
    public DbSet<SearchMessage> SearchMessages => Set<SearchMessage>();
    public DbSet<Subscriber> Subscribers => Set<Subscriber>();
    public DbSet<PageSubscription> PageSubscriptions => Set<PageSubscription>();
    public DbSet<PageFollowerList> PageFollowerLists => Set<PageFollowerList>();
    public DbSet<MailingList> MailingLists => Set<MailingList>();
    public DbSet<ListSubscription> ListSubscriptions => Set<ListSubscription>();
    public DbSet<SubscriberToken> SubscriberTokens => Set<SubscriberToken>();
    public DbSet<NotificationRateLimit> NotificationRateLimits => Set<NotificationRateLimit>();
    public DbSet<EmailTemplate> EmailTemplates => Set<EmailTemplate>();
    public DbSet<EmailTemplateVersion> EmailTemplateVersions => Set<EmailTemplateVersion>();
    public DbSet<EmailTemplateEvent> EmailTemplateEvents => Set<EmailTemplateEvent>();
    public DbSet<NotificationSend> NotificationSends => Set<NotificationSend>();
    public DbSet<NotificationSendRecipient> NotificationSendRecipients => Set<NotificationSendRecipient>();
    public DbSet<NotificationDigestItem> NotificationDigestItems => Set<NotificationDigestItem>();
    public DbSet<NotificationDigestRun> NotificationDigestRuns => Set<NotificationDigestRun>();
    public DbSet<NotificationRule> NotificationRules => Set<NotificationRule>();
    public DbSet<SubscriptionEvent> SubscriptionEvents => Set<SubscriptionEvent>();
    public DbSet<ProtectedKey> ProtectedKeys => Set<ProtectedKey>();
    public DbSet<NotifyServiceSettingsRow> NotifyServiceSettings => Set<NotifyServiceSettingsRow>();
    public DbSet<EmailLogEntry> EmailLogEntries => Set<EmailLogEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new CheckingWindowConfiguration());
        modelBuilder.ApplyConfiguration(new CheckingWindowDatasetConfiguration());
        modelBuilder.ApplyConfiguration(new CheckingExerciseConfiguration());
        modelBuilder.ApplyConfiguration(new CheckingExerciseReleaseConfiguration());
        modelBuilder.ApplyConfiguration(new CheckingExerciseReleaseFileConfiguration());
        modelBuilder.ApplyConfiguration(new CheckingExerciseExtensionConfiguration());
        modelBuilder.ApplyConfiguration(new CheckingExerciseExtensionSchoolConfiguration());
        modelBuilder.ApplyConfiguration(new CheckingWindowSampleSchoolConfiguration());
        modelBuilder.ApplyConfiguration(new ContentBlockConfiguration());
        modelBuilder.ApplyConfiguration(new ContentBlockVersionConfiguration());
        modelBuilder.ApplyConfiguration(new HomeBannerConfiguration());
        modelBuilder.ApplyConfiguration(new HomeBannerVersionConfiguration());
        modelBuilder.ApplyConfiguration(new MediaAssetConfiguration());
        modelBuilder.ApplyConfiguration(new MediaAssetVersionConfiguration());
        modelBuilder.ApplyConfiguration(new MediaUsageConfiguration());
        modelBuilder.ApplyConfiguration(new MediaFolderConfiguration());
        modelBuilder.ApplyConfiguration(new ContentStagingSessionConfiguration());
        modelBuilder.ApplyConfiguration(new RulesConfigVersionConfiguration());
        modelBuilder.ApplyConfiguration(new ChangeRequestConfiguration());
        modelBuilder.ApplyConfiguration(new AuditEntryConfiguration());
        modelBuilder.ApplyConfiguration(new CountryConfiguration());
        modelBuilder.ApplyConfiguration(new SettingConfiguration());
        modelBuilder.ApplyConfiguration(new QueueMessageConfiguration());
        modelBuilder.ApplyConfiguration(new DeadLetterConfiguration());
        modelBuilder.ApplyConfiguration(new DevZendeskTicketConfiguration());
        modelBuilder.ApplyConfiguration(new ContactMessageConfiguration());
        modelBuilder.ApplyConfiguration(new EgressRunConfiguration());
        modelBuilder.ApplyConfiguration(new EgressRunOutputConfiguration());
        modelBuilder.ApplyConfiguration(new EgressNewLearnerConfiguration());
        modelBuilder.ApplyConfiguration(new EgressRemoveLearnerConfiguration());
        modelBuilder.ApplyConfiguration(new QueueMetricEventConfiguration());
        modelBuilder.ApplyConfiguration(new ShareTokenConfiguration());
        modelBuilder.ApplyConfiguration(new PageNodeConfiguration());
        modelBuilder.ApplyConfiguration(new PageNodeVersionConfiguration());
        modelBuilder.ApplyConfiguration(new AdminSectionAccessConfiguration());
        modelBuilder.ApplyConfiguration(new AppLogConfiguration());
        modelBuilder.ApplyConfiguration(new OrganisationLoginConfiguration());
        modelBuilder.ApplyConfiguration(new SearchEventConfiguration());
        modelBuilder.ApplyConfiguration(new SearchEventResultConfiguration());
        modelBuilder.ApplyConfiguration(new SearchMessageConfiguration());
        modelBuilder.ApplyConfiguration(new SubscriberConfiguration());
        modelBuilder.ApplyConfiguration(new PageSubscriptionConfiguration());
        modelBuilder.ApplyConfiguration(new PageFollowerListConfiguration());
        modelBuilder.ApplyConfiguration(new MailingListConfiguration());
        modelBuilder.ApplyConfiguration(new ListSubscriptionConfiguration());
        modelBuilder.ApplyConfiguration(new SubscriberTokenConfiguration());
        modelBuilder.ApplyConfiguration(new NotificationRateLimitConfiguration());
        modelBuilder.ApplyConfiguration(new EmailTemplateConfiguration());
        modelBuilder.ApplyConfiguration(new EmailTemplateVersionConfiguration());
        modelBuilder.ApplyConfiguration(new EmailTemplateEventConfiguration());
        modelBuilder.ApplyConfiguration(new NotificationSendConfiguration());
        modelBuilder.ApplyConfiguration(new NotificationSendRecipientConfiguration());
        modelBuilder.ApplyConfiguration(new NotificationDigestItemConfiguration());
        modelBuilder.ApplyConfiguration(new NotificationDigestRunConfiguration());
        modelBuilder.ApplyConfiguration(new NotificationRuleConfiguration());
        modelBuilder.ApplyConfiguration(new SubscriptionEventConfiguration());
        modelBuilder.ApplyConfiguration(new ProtectedKeyConfiguration());
        modelBuilder.ApplyConfiguration(new NotifyServiceSettingsRowConfiguration());
        modelBuilder.ApplyConfiguration(new EmailLogEntryConfiguration());

        modelBuilder.ConfigureAnalyticsSync();
    }

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var pendingAudits = CollectAuditEntries();
        var result = await base.SaveChangesAsync(cancellationToken);

        if (pendingAudits.Count > 0)
        {
            await SavePendingAuditEntries(pendingAudits, cancellationToken);
        }

        return result;
    }

    // The delegate can run more than once. After a transient fault, EnableRetryOnFailure runs it
    // again from the start with this same context. The change tracker still holds what the
    // failed attempt did. A delegate that adds, changes or removes tracked entities must start
    // with ChangeTracker.Clear() (#753, #757). Without it, the retry saves the failed attempt's
    // rows and audit entries a second time. It can also lose an update that the database rolled
    // back. Read what the delegate needs inside the delegate: the clear detaches every entity
    // that the caller tracked before the call. A clear inside a caller's transaction is safe
    // only after the caller has saved. PostgresQueueService.RedriveAsync can run inside a
    // caller's transaction, so it clears only when it starts the transaction.
    public async Task ExecuteInTransactionAsync(Func<Task> work, CancellationToken cancellationToken = default)
    {
        // Re-entrant: when a transaction is already open (for example an audited admin action
        // that wraps a queue operation which itself opens a transaction), join the ambient one
        // rather than calling BeginTransactionAsync again — the provider does not allow a second
        // concurrent transaction on the connection and would throw. The outer caller owns the
        // commit, so the inner work simply enrols in it and stays atomic with the rest.
        if (Database.CurrentTransaction is not null)
        {
            await work();
            return;
        }

        var strategy = Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await Database.BeginTransactionAsync(cancellationToken);
            await work();
            await transaction.CommitAsync(cancellationToken);
        });
    }

    // M4: the same re-entrant/execution-strategy shape as the void overload, for callers (like the
    // egress terminal writes) that need to know how many rows a status-guarded update affected.
    public async Task<T> ExecuteInTransactionAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken = default)
    {
        if (Database.CurrentTransaction is not null)
        {
            return await work();
        }

        var strategy = Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await Database.BeginTransactionAsync(cancellationToken);
            var result = await work();
            await transaction.CommitAsync(cancellationToken);
            return result;
        });
    }

    private List<(AuditEntry Audit, EntityEntry Entry, bool HasTempKey)> CollectAuditEntries()
    {
        ChangeTracker.DetectChanges();
        var entries = new List<(AuditEntry, EntityEntry, bool)>();

        foreach (var entry in ChangeTracker.Entries().ToList())
        {
            if (entry.Entity is AuditEntry) continue;
            // Metric events are high-volume telemetry, not user data mutations: every processed
            // message writes one, so auditing them would double write volume on the hottest path
            // and retain reference numbers in audit_entries beyond the metrics retention purge.
            if (entry.Entity is QueueMetricEvent) continue;
            // Log rows are telemetry: auditing each one copies every log event into AuditEntries.
            if (entry.Entity is AppLog) continue;
            // Search-analytics events + hit rows are the same shape of high-volume telemetry:
            // every visitor search writes one parent + N children, so auditing them would
            // dominate the audit table and retain session ids past the events-retention purge.
            // Feedback messages ARE audited — they represent a deliberate user action.
            if (entry.Entity is SearchEvent) continue;
            if (entry.Entity is SearchEventResult) continue;
            // Organisation logins are the same shape of high-volume telemetry: every school
            // sign-in appends one, so auditing them would double the write volume of each
            // login and keep a second copy of organisation data in audit_entries, which has
            // no retention purge.
            if (entry.Entity is OrganisationLogin) continue;

            // Processed egress learner rows are derived data written in bulk from one deliberate
            // admin action; the run-level AuditEntry written at transfer (EgressRun / Transfer)
            // is the audit record AB#294553 asks for. Auditing each row would add hundreds of
            // audit_entries per run that say nothing the run row does not.
            if (entry.Entity is EgressNewLearner) continue;
            if (entry.Entity is EgressRemoveLearner) continue;
            // S1 (review): EgressRunOutput.RawRecordsJson is the raw pulled payload — names, DOB,
            // sex, UPN, every journey answer for every candidate — for the same reason as the two
            // learner rows above, and because AuditEntries has no retention purge of its own.
            if (entry.Entity is EgressRunOutput) continue;
            // A page-change send already writes its own explicit "Queue" AuditEntry (see
            // NotificationOutbox.EnqueuePageChangeAsync), which records who queued it and how many
            // inboxes it reached. Auto-auditing the send row too would duplicate that, and
            // auto-auditing a row per recipient would add thousands of audit_entries per send — the
            // same high-volume shape excluded above, in a table with no retention purge.
            if (entry.Entity is NotificationSend) continue;
            if (entry.Entity is NotificationSendRecipient) continue;
            // Digest items are one per held page change per follower: the same volume as recipient rows.
            if (entry.Entity is NotificationDigestItem) continue;
            if (entry.Entity is NotificationDigestRun) continue;
            // New entities opt out of automatic auditing through a model annotation instead of a
            // type check here — see AutoAuditAnnotations. Currently used by entities that hold a
            // protected secret, which write their own explicit AuditEntry alongside the change.
            if (entry.Metadata.IsExcludedFromAutoAudit()) continue;
            // AB#307773: ExerciseExtensionRepository writes a hand-written WindowAdmin row with every
            // extension change, in the same transaction; that row is the record, so these would only
            // add a second, generic one per extension and per school.
            if (entry.Entity is CheckingExerciseExtension) continue;
            if (entry.Entity is CheckingExerciseExtensionSchool) continue;
            // Media usages are derived from page content and rewritten on every page-version save.
            // The page version's own audit row records the change; auditing each usage would add
            // rows that say nothing new. Image uploads, replaces and edits (MediaAsset and
            // MediaAssetVersion) ARE audited.
            if (entry.Entity is MediaUsage) continue;
            // A Contact us message holds personal data, often about a child. The audit would copy
            // every value into audit_entries, a second copy with no reason to exist. The message
            // row records who sent it and when.
            if (entry.Entity is ContactMessage) continue;
            if (entry.State is EntityState.Detached or EntityState.Unchanged) continue;
            // Every sign-in of a subscriber refreshes its last-seen time (SubscriberReconciler). That
            // alone changes nothing anyone needs to trace, and would write an audit row per sign-in
            // into a table with no retention purge. Any other change to the row is still audited.
            if (entry.Entity is Subscriber && entry.State == EntityState.Modified
                && entry.Properties.Where(p => p.IsModified)
                    .All(p => p.Metadata.Name == nameof(Subscriber.LastSeenAtUtc))) continue;

            var audit = new AuditEntry
            {
                EntityType = entry.Entity.GetType().Name,
                Timestamp = DateTime.UtcNow,
                UserId = currentUserService.UserId
            };

            bool hasTempKey = false;

            switch (entry.State)
            {
                case EntityState.Added:
                    audit.Action = "Insert";
                    audit.NewValues = SerializeProperties(entry.CurrentValues);
                    hasTempKey = entry.Properties.Any(p => p.IsTemporary);
                    if (!hasTempKey)
                        audit.EntityId = GetPrimaryKeyValue(entry);
                    break;

                case EntityState.Modified:
                    audit.Action = "Update";
                    audit.EntityId = GetPrimaryKeyValue(entry);
                    audit.OldValues = SerializeChangedOldValues(entry);
                    audit.NewValues = SerializeChangedNewValues(entry);
                    audit.ChangedColumns = SerializeChangedColumns(entry);
                    break;

                case EntityState.Deleted:
                    audit.Action = "Delete";
                    audit.EntityId = GetPrimaryKeyValue(entry);
                    audit.OldValues = SerializeProperties(entry.OriginalValues);
                    break;
            }

            entries.Add((audit, entry, hasTempKey));

            if (!hasTempKey)
            {
                AuditEntries.Add(audit);
            }
        }

        return entries;
    }

    private async Task SavePendingAuditEntries(
        List<(AuditEntry Audit, EntityEntry Entry, bool HasTempKey)> pendingAudits,
        CancellationToken cancellationToken)
    {
        var hasDeferred = false;

        foreach (var (audit, entry, hasTempKey) in pendingAudits)
        {
            if (!hasTempKey) continue;

            audit.EntityId = GetPrimaryKeyValue(entry);
            audit.NewValues = SerializeProperties(entry.CurrentValues);
            AuditEntries.Add(audit);
            hasDeferred = true;
        }

        if (hasDeferred)
        {
            await base.SaveChangesAsync(cancellationToken);
        }
    }

    private static string GetPrimaryKeyValue(EntityEntry entry)
    {
        var keyProperties = entry.Metadata.FindPrimaryKey()?.Properties;
        if (keyProperties == null || keyProperties.Count == 0)
            return string.Empty;

        if (keyProperties.Count == 1)
            return entry.CurrentValues[keyProperties[0]]?.ToString() ?? string.Empty;

        var compositeKey = keyProperties
            .Select(p => entry.CurrentValues[p]?.ToString() ?? string.Empty);
        return string.Join(",", compositeKey);
    }

    private static string SerializeProperties(PropertyValues values)
    {
        var dict = new Dictionary<string, object?>();
        foreach (var prop in values.Properties)
        {
            dict[prop.Name] = prop.IsPersonalData() ? AutoAuditAnnotations.RedactedValue : values[prop];
        }
        return JsonSerializer.Serialize(dict);
    }

    private static string SerializeChangedOldValues(EntityEntry entry)
    {
        var dict = new Dictionary<string, object?>();
        foreach (var prop in entry.Properties.Where(p => p.IsModified))
        {
            dict[prop.Metadata.Name] = prop.Metadata.IsPersonalData()
                ? AutoAuditAnnotations.RedactedValue
                : prop.OriginalValue;
        }
        return JsonSerializer.Serialize(dict);
    }

    private static string SerializeChangedNewValues(EntityEntry entry)
    {
        var dict = new Dictionary<string, object?>();
        foreach (var prop in entry.Properties.Where(p => p.IsModified))
        {
            dict[prop.Metadata.Name] = prop.Metadata.IsPersonalData()
                ? AutoAuditAnnotations.RedactedValue
                : prop.CurrentValue;
        }
        return JsonSerializer.Serialize(dict);
    }

    private static string SerializeChangedColumns(EntityEntry entry)
    {
        var columns = entry.Properties
            .Where(p => p.IsModified)
            .Select(p => p.Metadata.Name)
            .ToList();
        return JsonSerializer.Serialize(columns);
    }
}

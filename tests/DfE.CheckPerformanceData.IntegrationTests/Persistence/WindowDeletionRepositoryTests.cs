using DfE.CheckPerformanceData.Application.RequestSubmission;
using DfE.CheckPerformanceData.Domain.Enums;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Persistence;

// A delete is a soft delete: it sets two columns on the window. The query filters do the rest,
// and only a real database says whether a filter through a navigation hides each child row.
[Collection(nameof(PostgresCollection))]
public sealed class WindowDeletionRepositoryTests(PostgresFixture fixture)
{
    private static readonly DateTime DeletedAt = new(2026, 6, 15, 9, 30, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Soft_delete_sets_the_two_columns_and_keeps_every_row()
    {
        var doomed = await SeedFullWindowAsync("Doomed");

        Assert.True(await Repository().SoftDeleteAsync(doomed.WindowId, DeletedAt, "admin@example.com", CancellationToken.None));

        await using var ctx = fixture.CreateContext();
        var window = await ctx.CheckingWindows.IgnoreQueryFilters().SingleAsync(w => w.Id == doomed.WindowId);
        Assert.Equal(DeletedAt, window.DeletedAt);
        Assert.Equal("admin@example.com", window.DeletedBy);
        var counts = await CountIgnoringFiltersAsync(ctx, doomed);
        Assert.All(counts, c => Assert.True(c.Value > 0, $"{c.Key} lost its rows"));
    }

    [Fact]
    public async Task Soft_delete_hides_the_window_and_every_child_row()
    {
        var doomed = await SeedFullWindowAsync("Doomed");

        await Repository().SoftDeleteAsync(doomed.WindowId, DeletedAt, "admin@example.com", CancellationToken.None);

        await using var ctx = fixture.CreateContext();
        var counts = await CountThroughFiltersAsync(ctx, doomed);
        Assert.All(counts, c => Assert.True(c.Value == 0, $"{c.Key} still shows {c.Value} rows"));
    }

    [Fact]
    public async Task Restore_shows_the_window_and_every_child_row_again()
    {
        var doomed = await SeedFullWindowAsync("Doomed");
        await using (var before = fixture.CreateContext())
        {
            var expected = await CountThroughFiltersAsync(before, doomed);
            await Repository().SoftDeleteAsync(doomed.WindowId, DeletedAt, "admin@example.com", CancellationToken.None);

            Assert.Equal("Doomed", await new DeletedWindowRepository(fixture.CreateContext())
                .RestoreAsync(doomed.WindowId, CancellationToken.None));

            await using var after = fixture.CreateContext();
            Assert.Equal(expected, await CountThroughFiltersAsync(after, doomed));
            var window = await after.CheckingWindows.SingleAsync(w => w.Id == doomed.WindowId);
            Assert.Null(window.DeletedAt);
            Assert.Null(window.DeletedBy);
        }
    }

    [Fact]
    public async Task Soft_delete_leaves_every_other_window_alone()
    {
        var doomed = await SeedFullWindowAsync("Doomed");
        var kept = await SeedFullWindowAsync("Kept");

        await Repository().SoftDeleteAsync(doomed.WindowId, DeletedAt, "admin@example.com", CancellationToken.None);

        await using var ctx = fixture.CreateContext();
        var counts = await CountThroughFiltersAsync(ctx, kept);
        Assert.All(counts, c => Assert.True(c.Value > 0, $"{c.Key} of the kept window shows no rows"));
    }

    [Fact]
    public async Task Soft_delete_of_an_unknown_or_deleted_window_returns_false_and_keeps_the_first_stamp()
    {
        var doomed = await SeedFullWindowAsync("Doomed");
        await Repository().SoftDeleteAsync(doomed.WindowId, DeletedAt, "first-admin", CancellationToken.None);

        Assert.False(await Repository().SoftDeleteAsync(Guid.NewGuid(), DeletedAt, "admin@example.com", CancellationToken.None));
        Assert.False(await Repository().SoftDeleteAsync(doomed.WindowId, DeletedAt.AddDays(1), "second-admin", CancellationToken.None));

        await using var ctx = fixture.CreateContext();
        var window = await ctx.CheckingWindows.IgnoreQueryFilters().SingleAsync(w => w.Id == doomed.WindowId);
        Assert.Equal("first-admin", window.DeletedBy);
        Assert.Equal(DeletedAt, window.DeletedAt);
    }

    [Fact]
    public async Task Restore_of_a_window_that_is_not_deleted_returns_null()
    {
        var live = await SeedFullWindowAsync("Live");

        Assert.Null(await new DeletedWindowRepository(fixture.CreateContext()).RestoreAsync(live.WindowId, CancellationToken.None));
        Assert.Null(await new DeletedWindowRepository(fixture.CreateContext()).RestoreAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task Deleted_windows_lists_and_recognises_only_deleted_windows()
    {
        var doomed = await SeedFullWindowAsync("Doomed");
        var live = await SeedFullWindowAsync("Live");
        await Repository().SoftDeleteAsync(doomed.WindowId, DeletedAt, "admin@example.com", CancellationToken.None);

        var repository = new DeletedWindowRepository(fixture.CreateContext());
        var listed = await repository.ListAsync(CancellationToken.None);

        Assert.Contains(listed, w => w.Id == doomed.WindowId && w.Title == "Doomed" && w.DeletedBy == "admin@example.com");
        Assert.DoesNotContain(listed, w => w.Id == live.WindowId);
        Assert.True(await repository.IsDeletedAsync(doomed.WindowId, CancellationToken.None));
        Assert.False(await repository.IsDeletedAsync(live.WindowId, CancellationToken.None));
        Assert.False(await repository.IsDeletedAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task Delete_and_restore_each_write_an_update_audit_entry_for_the_window()
    {
        var doomed = await SeedFullWindowAsync("Doomed");

        await Repository().SoftDeleteAsync(doomed.WindowId, DeletedAt, "admin@example.com", CancellationToken.None);
        await new DeletedWindowRepository(fixture.CreateContext()).RestoreAsync(doomed.WindowId, CancellationToken.None);

        await using var ctx = fixture.CreateContext();
        var audits = await ctx.AuditEntries
            .Where(a => a.EntityType == nameof(CheckingWindow) && a.EntityId == doomed.WindowId.ToString() && a.Action == "Update")
            .ToListAsync();
        Assert.Equal(2, audits.Count);
        Assert.All(audits, a => Assert.Contains(nameof(CheckingWindow.DeletedAt), a.ChangedColumns));
    }

    [Fact]
    public async Task Counts_are_scoped_to_the_window()
    {
        var a = await SeedWindowAsync("A");
        var b = await SeedWindowAsync("B");
        await SeedRequestAsync(a.WindowId, a.PupilDataId, RequestStatus.Submitted);
        await SeedRequestAsync(a.WindowId, a.PupilDataId, RequestStatus.Submitted);
        await SeedRequestAsync(a.WindowId, a.PupilDataId, RequestStatus.InProgress);
        await SeedRequestAsync(b.WindowId, b.PupilDataId, RequestStatus.Submitted);
        await SeedEgressRunAsync(a.WindowId);

        var counts = await Repository().CountRequestsByStatusAsync(a.WindowId, CancellationToken.None);

        Assert.Equal(2, counts[RequestStatus.Submitted]);
        Assert.Equal(1, counts[RequestStatus.InProgress]);
        Assert.Equal(2, counts.Count);
        Assert.Equal(1, await Repository().CountEgressRunsAsync(a.WindowId, CancellationToken.None));
        Assert.Equal(0, await Repository().CountEgressRunsAsync(b.WindowId, CancellationToken.None));
    }

    // #536: a submitted request has gone to Zendesk once it is TicketQueued or later. Decided and
    // undecided rows are still only here, so a delete loses them outright.
    [Fact]
    public async Task Sent_for_processing_counts_submitted_requests_queued_for_a_ticket_or_holding_one()
    {
        var a = await SeedWindowAsync("A");
        var b = await SeedWindowAsync("B");
        await SeedRequestAsync(a.WindowId, a.PupilDataId, RequestStatus.Submitted);
        await SeedRequestAsync(a.WindowId, a.PupilDataId, RequestStatus.Submitted, ProcessingStatus.Decided);
        await SeedRequestAsync(a.WindowId, a.PupilDataId, RequestStatus.Submitted, ProcessingStatus.TicketQueued);
        await SeedRequestAsync(a.WindowId, a.PupilDataId, RequestStatus.Submitted, ProcessingStatus.TicketCreating);
        await SeedRequestAsync(a.WindowId, a.PupilDataId, RequestStatus.Submitted, ProcessingStatus.TicketCreated);
        await SeedRequestAsync(b.WindowId, b.PupilDataId, RequestStatus.Submitted, ProcessingStatus.TicketQueued);

        Assert.Equal(3, await Repository().CountSentForProcessingAsync(a.WindowId, CancellationToken.None));
    }

    private WindowDeletionRepository Repository() => new(fixture.CreateContext());

    private sealed record SeededWindow(Guid WindowId, Guid PupilDataId, Guid[] ExerciseIds);

    // Each table that the window's filter must reach, counted through the query filters. The
    // release and run ids are read first, in their own queries: IgnoreQueryFilters in a subquery
    // turns off the filters for the whole query.
    private static async Task<Dictionary<string, int>> CountThroughFiltersAsync(PortalDbContext ctx, SeededWindow w)
    {
        var releaseIds = await ctx.Set<CheckingExerciseRelease>().IgnoreQueryFilters()
            .Where(r => w.ExerciseIds.Contains(r.CheckingExerciseId)).Select(r => r.Id).ToListAsync();
        var runIds = await ctx.EgressRuns.IgnoreQueryFilters()
            .Where(r => r.WindowId == w.WindowId).Select(r => r.Id).ToListAsync();

        return new Dictionary<string, int>
        {
            ["CheckingWindows"] = await ctx.CheckingWindows.CountAsync(x => x.Id == w.WindowId),
            ["CheckingExercises"] = await ctx.CheckingExercises.CountAsync(x => x.CheckingWindowId == w.WindowId),
            ["CheckingWindowDatasets"] = await ctx.CheckingWindowDatasets.CountAsync(x => w.ExerciseIds.Contains(x.CheckingExerciseId)),
            ["CheckingExerciseReleases"] = await ctx.Set<CheckingExerciseRelease>().CountAsync(x => w.ExerciseIds.Contains(x.CheckingExerciseId)),
            ["CheckingExerciseReleaseFiles"] = await ctx.Set<CheckingExerciseReleaseFile>().CountAsync(x => releaseIds.Contains(x.CheckingExerciseReleaseId)),
            ["CheckingExerciseExtensions"] = await ctx.CheckingExerciseExtensions.CountAsync(x => w.ExerciseIds.Contains(x.CheckingExerciseId)),
            ["CheckingExerciseExtensionSchools"] = await ctx.CheckingExerciseExtensionSchools.CountAsync(x => w.ExerciseIds.Contains(x.CheckingExerciseId)),
            ["CheckingWindowSampleSchools"] = await ctx.CheckingWindowSampleSchools.CountAsync(x => x.CheckingWindowId == w.WindowId),
            ["ChangeRequests"] = await ctx.ChangeRequests.CountAsync(x => x.WindowId == w.WindowId),
            ["EgressRuns"] = await ctx.EgressRuns.CountAsync(x => x.WindowId == w.WindowId),
            ["EgressRunOutputs"] = await ctx.EgressRunOutputs.CountAsync(x => x.WindowId == w.WindowId),
            ["EgressNewLearners"] = await ctx.EgressNewLearners.CountAsync(x => runIds.Contains(x.RunId)),
            ["EgressRemoveLearners"] = await ctx.EgressRemoveLearners.CountAsync(x => runIds.Contains(x.RunId))
        };
    }

    // The same counts, past the query filters: what is stored.
    private static async Task<Dictionary<string, int>> CountIgnoringFiltersAsync(
        PortalDbContext ctx, SeededWindow w) => new()
    {
        ["CheckingWindows"] = await ctx.CheckingWindows.IgnoreQueryFilters().CountAsync(x => x.Id == w.WindowId),
        ["CheckingExercises"] = await ctx.CheckingExercises.IgnoreQueryFilters().CountAsync(x => x.CheckingWindowId == w.WindowId),
        ["CheckingWindowDatasets"] = await ctx.CheckingWindowDatasets.IgnoreQueryFilters().CountAsync(x => w.ExerciseIds.Contains(x.CheckingExerciseId)),
        ["CheckingExerciseReleases"] = await ctx.Set<CheckingExerciseRelease>().IgnoreQueryFilters().CountAsync(x => w.ExerciseIds.Contains(x.CheckingExerciseId)),
        ["CheckingExerciseExtensions"] = await ctx.CheckingExerciseExtensions.IgnoreQueryFilters().CountAsync(x => w.ExerciseIds.Contains(x.CheckingExerciseId)),
        ["CheckingExerciseExtensionSchools"] = await ctx.CheckingExerciseExtensionSchools.IgnoreQueryFilters().CountAsync(x => w.ExerciseIds.Contains(x.CheckingExerciseId)),
        ["CheckingWindowSampleSchools"] = await ctx.CheckingWindowSampleSchools.IgnoreQueryFilters().CountAsync(x => x.CheckingWindowId == w.WindowId),
        ["ChangeRequests"] = await ctx.ChangeRequests.IgnoreQueryFilters().CountAsync(x => x.WindowId == w.WindowId),
        ["EgressRuns"] = await ctx.EgressRuns.IgnoreQueryFilters().CountAsync(x => x.WindowId == w.WindowId),
        ["EgressRunOutputs"] = await ctx.EgressRunOutputs.IgnoreQueryFilters().CountAsync(x => x.WindowId == w.WindowId)
    };

    // A window with a row in every table that its filter must reach.
    private async Task<SeededWindow> SeedFullWindowAsync(string title)
    {
        var seeded = await SeedWindowAsync(title);
        await SeedRequestAsync(seeded.WindowId, seeded.PupilDataId, RequestStatus.Submitted);
        await SeedEgressRunAsync(seeded.WindowId);

        await using var ctx = fixture.CreateContext();
        var extensionId = Guid.NewGuid();
        ctx.CheckingExerciseExtensions.Add(new CheckingExerciseExtension
        {
            Id = extensionId,
            CheckingExerciseId = seeded.PupilDataId,
            EndDate = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(30), DateTimeKind.Unspecified),
            CreatedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified),
            CreatedBy = "Test Admin",
            Schools = [new CheckingExerciseExtensionSchool { Id = Guid.NewGuid(), CheckingExerciseId = seeded.PupilDataId, Laestab = "9990001" }]
        });
        ctx.CheckingWindowSampleSchools.Add(new CheckingWindowSampleSchool
        {
            Id = Guid.NewGuid(),
            CheckingWindowId = seeded.WindowId,
            Laestab = "9990002",
            Urn = "999002",
            AddedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified),
            AddedBy = "Test Admin"
        });
        await ctx.SaveChangesAsync();
        return seeded;
    }

    // Two exercises, the second replacing the first, each with a dataset and a published release.
    private async Task<SeededWindow> SeedWindowAsync(string title)
    {
        await using var ctx = fixture.CreateContext();
        var start = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(-10), DateTimeKind.Unspecified);
        var end = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(20), DateTimeKind.Unspecified);
        var window = new CheckingWindow
        {
            Id = Guid.NewGuid(),
            Title = title,
            KeyStage = KeyStages.Post16,
            CheckingWindowType = CheckingWindowType.Post16,
            StartDate = start,
            EndDate = end
        };

        var first = Exercise(CheckingExerciseType.PupilData, start, end, replaces: null);
        var second = Exercise(CheckingExerciseType.PupilData, start, end, replaces: first.Id);
        window.CheckingExercises.Add(first);
        window.CheckingExercises.Add(second);

        ctx.CheckingWindows.Add(window);
        await ctx.SaveChangesAsync();
        return new SeededWindow(window.Id, first.Id, [first.Id, second.Id]);
    }

    private static CheckingExercise Exercise(CheckingExerciseType type, DateTime start, DateTime end, Guid? replaces)
    {
        var id = Guid.NewGuid();
        var datasetId = Guid.NewGuid();
        var releaseId = Guid.NewGuid();
        return new CheckingExercise
        {
            Id = id,
            ExerciseType = type,
            TabName = "Pupils",
            StartDate = start,
            EndDate = end,
            ReplacesCheckingExerciseId = replaces,
            CurrentReleaseId = releaseId,
            Datasets = [new CheckingWindowDataset { Id = datasetId, Name = "pupils" }],
            Releases =
            [
                new CheckingExerciseRelease
                {
                    Id = releaseId,
                    Number = 1,
                    PublishedAt = start,
                    Files = [new CheckingExerciseReleaseFile { Id = Guid.NewGuid(), DatasetId = datasetId, DatasetName = "pupils" }]
                }
            ]
        };
    }

    private Task SeedRequestAsync(Guid windowId, Guid exerciseId, RequestStatus status,
        ProcessingStatus? processingStatus = null) =>
        new RequestRepository(fixture.CreateContext()).UpsertAsync(new ChangeRequestData
        {
            WindowId = windowId,
            CheckingExerciseId = exerciseId,
            ReferenceNumber = $"REF-{Guid.NewGuid():N}"[..20],
            OrganisationUrn = 100000,
            PupilId = Guid.NewGuid(),
            PupilFirstname = "Jane",
            PupilSurname = "Smith",
            Timestamp = DateTime.UtcNow,
            SubmittedById = Guid.NewGuid(),
            SubmittedByName = "Test User",
            Status = status,
            RequestType = RequestType.Amendment,
            RequestTypeDescription = "Remove",
            ProcessingStatus = processingStatus
        });

    private async Task SeedEgressRunAsync(Guid windowId)
    {
        await using var ctx = fixture.CreateContext();
        var runId = Guid.NewGuid();
        ctx.EgressRuns.Add(new EgressRun
        {
            Id = runId, WindowId = windowId, Status = EgressRunStatus.TransferFailed,
            StartedById = Guid.NewGuid(), StartedByName = "Ops One", StartedAtUtc = DateTime.UtcNow
        });
        ctx.EgressRunOutputs.Add(new EgressRunOutput
        {
            Id = Guid.NewGuid(), RunId = runId, WindowId = windowId, OutputType = EgressOutputType.RemoveLearners,
            IsActive = false, RawRecordsJson = "[]", SourceRecordCount = 0
        });
        ctx.EgressNewLearners.Add(new EgressNewLearner { Id = Guid.NewGuid(), RunId = runId, ChangeRequestId = Guid.NewGuid(), ReferenceNumber = "REF-NEW" });
        ctx.EgressRemoveLearners.Add(new EgressRemoveLearner { Id = Guid.NewGuid(), RunId = runId, ChangeRequestId = Guid.NewGuid(), ReferenceNumber = "REF-REMOVE" });
        await ctx.SaveChangesAsync();
    }
}

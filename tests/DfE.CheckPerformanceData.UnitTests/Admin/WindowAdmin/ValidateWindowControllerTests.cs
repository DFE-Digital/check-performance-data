using DfE.CheckPerformanceData.Application.WindowManagement.SampleData;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.WindowManagement;
using DfE.CheckPerformanceData.Domain.Enums;
using DfE.CheckPerformanceData.Infrastructure.Ingress;
using DfE.CheckPerformanceData.Web.Controllers.ViewModels.WindowAdmin;
using DfE.CheckPerformanceData.Web.Controllers.WindowAdmin;
using System.Text.Json;
using DfE.CheckPerformanceData.Application.ResultsEnquiry;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Admin.WindowAdmin;

// #466 slice 2: the exercise-id addressed routes sit beside the existing kind-addressed ones.
// The kind route's own behaviour (ICsvSchemaFileProcessor + manual stamping) is unchanged and is
// not re-tested here; these tests cover only what slice 2 adds — running by exercise id through
// ICheckingExerciseIngress, and refusing an id that is not this window's.
public class ValidateWindowControllerTests
{
    private static readonly Guid WindowId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private readonly IWindowService _windowService = Substitute.For<IWindowService>();
    private readonly ICsvSchemaFileProcessor _processor = Substitute.For<ICsvSchemaFileProcessor>();
    private readonly ICheckingExerciseIngress _ingress = Substitute.For<ICheckingExerciseIngress>();
    private readonly IUrlHelper _urlHelper = Substitute.For<IUrlHelper>();
    private readonly ICurrentUserService _currentUser = Substitute.For<ICurrentUserService>();

    public ValidateWindowControllerTests()
    {
        _urlHelper.Action(Arg.Any<UrlActionContext>()).Returns("/dummy-url");
    }

    private readonly ISampleSchoolService _sampleSchools = SampleSchoolsOf("9334290");

    private static ISampleSchoolService SampleSchoolsOf(string laestab)
    {
        var service = Substitute.For<ISampleSchoolService>();
        service.ListAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns([new SampleSchoolDto(Guid.NewGuid(), Guid.Empty, laestab, "123456", DateTime.UtcNow, "Ada Admin")]);
        return service;
    }

    private ValidateWindowController Controller()
    {
        var controller = new ValidateWindowController(_windowService, _processor, _ingress, _currentUser, _sampleSchools)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
            Url = _urlHelper
        };
        return controller;
    }

    private static CheckingWindowDto Window(params CheckingExerciseDto[] exercises) => new()
    {
        Id = WindowId,
        Title = "KS4 June 2026",
        KeyStage = KeyStages.KS4,
        CheckingWindowType = CheckingWindowType.KS4June,
        StartDate = new DateTime(2026, 6, 1),
        EndDate = new DateTime(2026, 6, 30),
        Exercises = exercises.ToList()
    };

    private static CheckingExerciseDto Exercise(Guid id, CheckingExerciseType type = CheckingExerciseType.PupilData) => new()
    {
        Id = id,
        ExerciseType = type,
        StartDate = new DateTime(2026, 6, 1),
        EndDate = new DateTime(2026, 6, 30)
    };

    private static async IAsyncEnumerable<ValidationProgress> Progress(ValidationProgress progress)
    {
        yield return progress;
        await Task.CompletedTask;
    }

    [Fact]
    public async Task RunsTheExerciseTheRouteNames_ThroughTheExerciseIngress()
    {
        var exerciseId = Guid.NewGuid();
        _windowService.GetByIdAsync(WindowId, Arg.Any<CancellationToken>())
            .Returns(Window(Exercise(exerciseId)));
        _ingress.ProcessAsync(exerciseId, Arg.Any<CancellationToken>(), Arg.Any<string>())
            .Returns(Progress(new ValidationProgress("Done", "ok", 1, 1, 1, 0, true, false)));

        await Controller().Run(WindowId, exerciseId, CancellationToken.None);

        _ingress.Received(1).ProcessAsync(exerciseId, Arg.Any<CancellationToken>(), Arg.Any<string>());
    }

    [Fact]
    public async Task RunsExactlyOneExercise_WithExactlyOneTerminalEvent()
    {
        // Two progress events, only the last is terminal — the same shape the kind route already
        // relies on. There must be exactly one call into the ingress (never a loop over exercises).
        var exerciseId = Guid.NewGuid();
        _windowService.GetByIdAsync(WindowId, Arg.Any<CancellationToken>())
            .Returns(Window(Exercise(exerciseId)));

        static async IAsyncEnumerable<ValidationProgress> TwoSteps()
        {
            yield return new ValidationProgress("Reading", "reading", 1, 0, 0, 0, false, false);
            await Task.CompletedTask;
            yield return new ValidationProgress("Done", "done", 1, 1, 1, 0, true, false);
        }

        _ingress.ProcessAsync(exerciseId, Arg.Any<CancellationToken>(), Arg.Any<string>()).Returns(TwoSteps());

        var result = await Controller().Run(WindowId, exerciseId, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<ValidationViewModel>(view.Model);
        Assert.NotNull(model.ProcessingResult);
        Assert.Equal("done", model.ProcessingResult!.ErrorLogs.ToString());
        _ingress.Received(1).ProcessAsync(exerciseId, Arg.Any<CancellationToken>(), Arg.Any<string>());
    }

    [Fact]
    public async Task AnExerciseThatIsNotOnThisWindow_IsNotFound()
    {
        _windowService.GetByIdAsync(WindowId, Arg.Any<CancellationToken>())
            .Returns(Window(Exercise(Guid.NewGuid())));

        var result = await Controller().Run(WindowId, Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        _ingress.DidNotReceiveWithAnyArgs().ProcessAsync(default, default, default);
    }

    [Fact]
    public async Task AnExerciseIdFromAnUnknownWindow_IsNotFound()
    {
        _windowService.GetByIdAsync(WindowId, Arg.Any<CancellationToken>())
            .Returns((CheckingWindowDto?)null);

        var result = await Controller().Run(WindowId, Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task StreamForExercise_IsNotFound_ForAnExerciseIdNotOnThisWindow()
    {
        _windowService.GetByIdAsync(WindowId, Arg.Any<CancellationToken>())
            .Returns(Window(Exercise(Guid.NewGuid())));

        var result = await Controller().StreamForExercise(WindowId, Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.NotFound>(result);
    }

    [Fact]
    public async Task IndexForExercise_IsNotFound_ForAnExerciseIdNotOnThisWindow()
    {
        _windowService.GetByIdAsync(WindowId, Arg.Any<CancellationToken>())
            .Returns(Window(Exercise(Guid.NewGuid())));

        var result = await Controller().IndexForExercise(WindowId, Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task IndexForExercise_BuildsAViewModel_ForAKnownExercise()
    {
        var exerciseId = Guid.NewGuid();
        _windowService.GetByIdAsync(WindowId, Arg.Any<CancellationToken>())
            .Returns(Window(Exercise(exerciseId, CheckingExerciseType.ResultsEnquiry)));

        var result = await Controller().IndexForExercise(WindowId, exerciseId, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<ValidationViewModel>(view.Model);
        Assert.Equal(WindowId, model.WindowId);
    }

    // --- The existing kind route must still work unchanged (nothing already linked to it 404s) ---

    [Fact]
    public void Index_ByKind_StillReturnsTheValidationView()
    {
        IActionResult result = Controller().Index(WindowId, CheckingExerciseType.PupilData);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<ValidationViewModel>(view.Model);
        Assert.Equal(WindowId, model.WindowId);
        Assert.False(string.IsNullOrEmpty(model.ExerciseLabel));
    }

    [Fact]
    public async Task Validate_ByKind_OnALegacyRow_StillRunsThroughTheCsvSchemaFileProcessor()
    {
        // A row on the kind-based paths has no releases: its readers do not know the release
        // prefix, so its run must still write the kind-based paths.
        var exerciseId = Guid.NewGuid();
        var legacy = new CheckingExerciseDto
        {
            Id = exerciseId, ExerciseType = CheckingExerciseType.PupilData, UsesExerciseStorage = false,
            StartDate = new DateTime(2026, 6, 1), EndDate = new DateTime(2026, 6, 30)
        };
        _windowService.GetByIdAsync(WindowId, Arg.Any<CancellationToken>()).Returns(Window(legacy));
        _processor.ProcessAsync(WindowId, CheckingExerciseType.PupilData, Arg.Any<IReadOnlyList<IngressDataset>>(),
                Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>(),
                Arg.Any<CheckingDataType?>(), Arg.Any<Guid?>(), Arg.Any<IngressSummaryCapture?>(),
                Arg.Any<IReadOnlyList<SampleSchool>?>())
            .Returns(Progress(new ValidationProgress("Done", "ok", 1, 1, 1, 0, true, false)));

        var result = await Controller().Validate(WindowId, CheckingExerciseType.PupilData, CancellationToken.None);

        Assert.IsType<ViewResult>(result);
        _processor.Received(1).ProcessAsync(WindowId, CheckingExerciseType.PupilData,
            Arg.Any<IReadOnlyList<IngressDataset>>(), Arg.Any<bool>(), Arg.Any<bool>(),
            Arg.Any<CancellationToken>(), Arg.Any<Guid?>(), Arg.Any<CheckingDataType?>(), Arg.Any<Guid?>(),
            Arg.Any<IngressSummaryCapture?>(),
            // #938: the legacy route gives sample data too.
            Arg.Is<IReadOnlyList<SampleSchool>?>(l => l!.Single() == new SampleSchool("9334290", "123456")));
        _ingress.DidNotReceiveWithAnyArgs().ProcessAsync(default, default, default!);
    }

    [Fact]
    public async Task Validate_ByKind_OnAnExerciseStorageRow_RunsThroughTheIngressAsARelease()
    {
        // The kind route used to call the processor with no exercise id, which wrote the
        // kind-based paths. A row on the exercise-id storage is read from its own prefix, so that
        // run went where nothing reads. The ingress writes a release and makes it live.
        var exerciseId = Guid.NewGuid();
        _windowService.GetByIdAsync(WindowId, Arg.Any<CancellationToken>())
            .Returns(Window(Exercise(exerciseId, CheckingExerciseType.PupilData)));
        _currentUser.Email.Returns("admin@example.gov.uk");
        _ingress.ProcessAsync(exerciseId, Arg.Any<CancellationToken>(), "admin@example.gov.uk")
            .Returns(Progress(new ValidationProgress("Done", "ok", 1, 1, 1, 0, true, false)));

        var result = await Controller().Validate(WindowId, CheckingExerciseType.PupilData, CancellationToken.None);

        Assert.IsType<ViewResult>(result);
        _ingress.Received(1).ProcessAsync(exerciseId, Arg.Any<CancellationToken>(), "admin@example.gov.uk");
        _processor.DidNotReceiveWithAnyArgs().ProcessAsync(default, default, default!);
    }

    [Fact]
    public async Task RunsTheExerciseTheRouteNames_RecordingWhoStartedIt()
    {
        var exerciseId = Guid.NewGuid();
        _windowService.GetByIdAsync(WindowId, Arg.Any<CancellationToken>())
            .Returns(Window(Exercise(exerciseId)));
        _currentUser.Email.Returns("admin@example.gov.uk");
        _ingress.ProcessAsync(exerciseId, Arg.Any<CancellationToken>(), Arg.Any<string>())
            .Returns(Progress(new ValidationProgress("Done", "ok", 1, 1, 1, 0, true, false)));

        await Controller().Run(WindowId, exerciseId, CancellationToken.None);

        _ingress.Received(1).ProcessAsync(exerciseId, Arg.Any<CancellationToken>(), "admin@example.gov.uk");
    }

    private static ValidationProgress Failed(string dataFile) => new("Failed", "failed", 3, 3, 0, 1, true, true, null,
        [new IngressRowError("8604071", dataFile, 4, "URN", "The cell is empty. Expected a whole number.")]);

    private static async Task<string> DataFileOfTheStreamedErrorAsync(IResult result)
    {
        var context = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider()
        };
        context.Response.Body = new MemoryStream();

        await result.ExecuteAsync(context);

        context.Response.Body.Position = 0;
        var data = (await new StreamReader(context.Response.Body).ReadToEndAsync())
            .Split('\n').Single(line => line.StartsWith("data:", StringComparison.Ordinal));
        using var json = JsonDocument.Parse(data["data:".Length..]);
        return json.RootElement.GetProperty("rowErrors")[0].GetProperty("dataFile").GetString()!;
    }

    [Theory]
    [InlineData("pupils", "Pupils")]
    [InlineData(ResultsFileTags.Ks4Main, "Main results (KS4_MAIN)")]
    public async Task Run_ShowsTheDisplayNameOfTheDataFileInTheRowErrors(string slot, string label)
    {
        var exerciseId = Guid.NewGuid();
        _windowService.GetByIdAsync(WindowId, Arg.Any<CancellationToken>())
            .Returns(Window(Exercise(exerciseId)));
        _ingress.ProcessAsync(exerciseId, Arg.Any<CancellationToken>(), Arg.Any<string>())
            .Returns(Progress(Failed(slot)));

        var result = await Controller().Run(WindowId, exerciseId, CancellationToken.None);

        var model = Assert.IsType<ValidationViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(label, Assert.Single(model.ProcessingResult!.RowErrors!).DataFile);
    }

    [Fact]
    public async Task Run_KeepsTheOtherFieldsOfTheRowErrors()
    {
        var exerciseId = Guid.NewGuid();
        _windowService.GetByIdAsync(WindowId, Arg.Any<CancellationToken>())
            .Returns(Window(Exercise(exerciseId)));
        _ingress.ProcessAsync(exerciseId, Arg.Any<CancellationToken>(), Arg.Any<string>())
            .Returns(Progress(Failed("pupils")));

        var result = await Controller().Run(WindowId, exerciseId, CancellationToken.None);

        var model = Assert.IsType<ValidationViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(new IngressRowError("8604071", "Pupils", 4, "URN", "The cell is empty. Expected a whole number."),
            Assert.Single(model.ProcessingResult!.RowErrors!));
    }

    [Fact]
    public async Task Run_LeavesAnEventWithNoRowErrorsAsItIs()
    {
        var exerciseId = Guid.NewGuid();
        _windowService.GetByIdAsync(WindowId, Arg.Any<CancellationToken>())
            .Returns(Window(Exercise(exerciseId)));
        _ingress.ProcessAsync(exerciseId, Arg.Any<CancellationToken>(), Arg.Any<string>())
            .Returns(Progress(new ValidationProgress("Done", "ok", 1, 1, 1, 0, true, false)));

        var result = await Controller().Run(WindowId, exerciseId, CancellationToken.None);

        var model = Assert.IsType<ValidationViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Null(model.ProcessingResult!.RowErrors);
    }

    [Fact]
    public async Task Validate_ByKind_OnAnExerciseStorageRow_ShowsTheDisplayNameOfTheDataFile()
    {
        var exerciseId = Guid.NewGuid();
        _windowService.GetByIdAsync(WindowId, Arg.Any<CancellationToken>())
            .Returns(Window(Exercise(exerciseId, CheckingExerciseType.PupilData)));
        _ingress.ProcessAsync(exerciseId, Arg.Any<CancellationToken>(), Arg.Any<string>())
            .Returns(Progress(Failed("pupils")));

        var result = await Controller().Validate(WindowId, CheckingExerciseType.PupilData, CancellationToken.None);

        var model = Assert.IsType<ValidationViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("Pupils", Assert.Single(model.ProcessingResult!.RowErrors!).DataFile);
    }

    [Fact]
    public async Task StreamForExercise_ShowsTheDisplayNameOfTheDataFile()
    {
        var exerciseId = Guid.NewGuid();
        _windowService.GetByIdAsync(WindowId, Arg.Any<CancellationToken>())
            .Returns(Window(Exercise(exerciseId)));
        _ingress.ProcessAsync(exerciseId, Arg.Any<CancellationToken>(), Arg.Any<string>())
            .Returns(Progress(Failed("pupils")));

        var result = await Controller().StreamForExercise(WindowId, exerciseId, CancellationToken.None);

        Assert.Equal("Pupils", await DataFileOfTheStreamedErrorAsync(result));
    }

    [Fact]
    public async Task Stream_ByKind_ShowsTheDisplayNameOfTheDataFile()
    {
        var exerciseId = Guid.NewGuid();
        _windowService.GetByIdAsync(WindowId, Arg.Any<CancellationToken>())
            .Returns(Window(Exercise(exerciseId, CheckingExerciseType.PupilData)));
        _ingress.ProcessAsync(exerciseId, Arg.Any<CancellationToken>(), Arg.Any<string>())
            .Returns(Progress(Failed("pupils")));

        var result = Controller().Stream(WindowId, CheckingExerciseType.PupilData, CancellationToken.None);

        Assert.Equal("Pupils", await DataFileOfTheStreamedErrorAsync(result));
    }
}

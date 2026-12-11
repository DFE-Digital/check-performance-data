using DfE.CheckPerformanceData.Application.Analytics;
using DfE.CheckPerformanceData.Application.CheckYourPupilData;
using DfE.CheckPerformanceData.Application.CheckYourPupilData.Columns;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.LandingPage;
// Aliased, not imported: WindowManagement also declares a CheckingWindowDto, which would make the
// LandingPage one ambiguous here.
using CheckingExerciseService = DfE.CheckPerformanceData.Application.WindowManagement.CheckingExerciseService;
using ICheckingDataReader = DfE.CheckPerformanceData.Application.WindowManagement.ICheckingDataReader;
using LearnerNoun = DfE.CheckPerformanceData.Application.WindowManagement.LearnerNoun;
using DfE.CheckPerformanceData.Domain.Enums;
using DfE.CheckPerformanceData.Web.Controllers.CheckYourPupilData;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web;

public sealed class CheckYourPupilDataControllerAnalyticsTests
{
    private static readonly Guid WindowId = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");

    private readonly ICheckYourPupilDataService _service = Substitute.For<ICheckYourPupilDataService>();
    private readonly ICurrentUserService _currentUser = Substitute.For<ICurrentUserService>();
    private readonly IAnalyticsService _analytics = Substitute.For<IAnalyticsService>();
    private readonly FakeSession _session = new();
    private readonly CheckYourPupilDataController _sut;

    public CheckYourPupilDataControllerAnalyticsTests()
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Features.Set<ISessionFeature>(new TestSessionFeature(_session));

        _service.GetPupilTableAsync(WindowId, Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<int>())
            .Returns((PupilTable.Empty, 0));
        _service.GetCheckingWindowAsync(WindowId).Returns(Window());

        var checkingExercises = new CheckingExerciseService(TimeProvider.System);
        var tabBuilder = Substitute.For<IExerciseTabBuilder>();
        // No window here has a tab-drawing exercise: the fallback inclusion tabs are what these
        // tests exercise, exactly as before #466.
        tabBuilder.BuildAsync(Arg.Any<Application.WindowManagement.CheckingWindowDto>(), Arg.Any<string?>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<int>(),
                Arg.Any<CancellationToken>())
            .Returns(new List<ExerciseTab>());
        _sut = new CheckYourPupilDataController(
            _service, _currentUser, _analytics, new NextStepsService(checkingExercises), checkingExercises,
            tabBuilder, new ExerciseDisplayService())
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
    }

    [Fact]
    public async Task Impersonated_pupil_page_and_download_names_use_target_identifiers()
    {
        _currentUser.OrganisationName.Returns("Original establishment");
        _currentUser.OrganisationUrn.Returns("100001");
        var view = Substitute.For<DfE.CheckPerformanceData.Application.Impersonation.IEstablishmentViewContext>();
        view.IsImpersonating.Returns(true);
        view.OrganisationLaestab.Returns("7654321");
        view.OrganisationUrn.Returns("100002");
        var exercises = new CheckingExerciseService(TimeProvider.System);
        var controller = new CheckYourPupilDataController(_service, _currentUser, _analytics,
            new NextStepsService(exercises), exercises, Substitute.For<IExerciseTabBuilder>(), new ExerciseDisplayService(), view) { ControllerContext = _sut.ControllerContext };
        var page = Assert.IsType<ViewResult>(await controller.Index(WindowId));
        Assert.Equal("LAESTAB 7654321, URN 100002", Assert.IsType<CheckYourPupilDataViewModel>(page.Model).OrganisationName);
        _service.GetPupilCsvAsync(WindowId, true).Returns(PupilTable.Empty);
        var download = Assert.IsType<FileContentResult>(await controller.DownloadIncluded(WindowId));
        Assert.Contains("100002", download.FileDownloadName);
        Assert.DoesNotContain("100001", download.FileDownloadName);
    }

    [Fact]
    public async Task Index_WithIncludedSearch_EmitsSearchResults()
    {
        _service.GetPupilTableAsync(WindowId, true, "smith", 0, 10)
            .Returns((PupilTable.Empty, 3));

        await _sut.Index(WindowId, includedSearch: "smith");

        await _analytics.Received(1).TrackAsync(
            Arg.Is<PupilDataSearchResultsEvent>(e => e.ResultCount == 3 && e.ActiveTab == "included"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Index_WithoutSearch_DoesNotEmitSearchResults()
    {
        await _sut.Index(WindowId);

        await _analytics.DidNotReceive().TrackAsync(Arg.Any<PupilDataSearchResultsEvent>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task NextStep_WhenNoSelection_EmitsValidationError()
    {
        await _sut.NextStep(WindowId, InputVm(next: null));

        await _analytics.Received(1).TrackAsync(
            Arg.Is<ValidationErrorEvent>(e => e.ErrorCount == 1 && e.ErrorCodes.Contains("no_selection")),
            Arg.Any<CancellationToken>());
    }

    private static CheckYourPupilDataViewModel InputVm(NextSteps? next) => new()
    {
        WindowId = WindowId.ToString(),
        Sections = [], SectionsAsTabs = true,
        WindowTitle = "", AvailableNextSteps = [], OrganisationName = "",
        SelectedNextStep = next,
        LearnerNoun = LearnerNoun.Pupil,
        TitleContentKey = "check-pupil-data-title-ks4june",
    };

    private static CheckingWindowDto Window() => new()
    {
        Id = Guid.NewGuid(),
        Title = "W",
        KeyStage = KeyStages.KS4,
        CheckingWindowType = CheckingWindowType.KS4June,
        StartDate = DateTime.UtcNow.AddDays(-1),
        EndDate = DateTime.UtcNow.AddDays(10),
        // #317: the page's options come from the exercise rows, so a window without one offers
        // nothing and the "no selection" path below would never be reached.
        Exercises =
        [
            new()
            {
                ExerciseType = CheckingExerciseType.PupilData,
                StartDate = DateTime.UtcNow.AddDays(-1),
                EndDate = DateTime.UtcNow.AddDays(10)
            }
        ]
    };

    private sealed class FakeSession : ISession
    {
        private readonly Dictionary<string, byte[]> _store = new();
        public bool TryGetValue(string key, out byte[] value) => _store.TryGetValue(key, out value!);
        public void Set(string key, byte[] value) => _store[key] = value;
        public void Remove(string key) => _store.Remove(key);
        public void Clear() => _store.Clear();
        public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool IsAvailable => true;
        public string Id => "test-session";
        public IEnumerable<string> Keys => _store.Keys;
    }

    private sealed class TestSessionFeature(ISession session) : ISessionFeature
    {
        public ISession Session { get; set; } = session;
    }
}

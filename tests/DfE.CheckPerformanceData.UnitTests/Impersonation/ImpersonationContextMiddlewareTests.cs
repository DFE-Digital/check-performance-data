using System.Security.Claims;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using DfE.CheckPerformanceData.Application.Audit;
using DfE.CheckPerformanceData.Application.CheckYourPupilData;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Impersonation;
using DfE.CheckPerformanceData.Infrastructure.Authentication;
using DfE.CheckPerformanceData.Infrastructure.Impersonation;
using DfE.CheckPerformanceData.Web.Impersonation;
using DfE.CheckPerformanceData.Web.Middleware;
using DfE.CheckPerformanceData.Web.Session;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Impersonation;

public sealed class ImpersonationContextMiddlewareTests
{
    [Fact]
    public async Task Exit_action_clears_preview_state_through_the_middleware_session_wrapper()
    {
        var protection = new EphemeralDataProtectionProvider();
        var cache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var store = new DistributedImpersonationSessionStore(cache, protection);
        var preview = new DistributedImpersonationPreviewStore(cache, protection);
        var original = Substitute.For<ICurrentUserService>();
        original.UserId.Returns("11111111-1111-1111-1111-111111111111");
        original.OrganisationLaestab.Returns("860/4070");
        original.OrganisationUrn.Returns("142313");
        var session = new TestSession();
        var context = new DefaultHttpContext();
        context.Features.Set<ISessionFeature>(new SessionFeature { Session = session });
        context.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, original.UserId), new Claim(ClaimTypes.Role, ImpersonationAccessPolicy.AdminRole)],
            "Cookies"));
        context.Items[AuthenticatedSessionBinding.ItemKey] = "authenticated-session";
        context.Request.Method = HttpMethods.Post;
        context.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new ControllerActionDescriptor
            {
                ControllerName = "Impersonation",
                ActionName = "Exit"
            }),
            "Impersonation exit"));

        var sessionService = new ImpersonationSessionService(
            new HttpContextAccessor { HttpContext = context }, original, store, protection,
            Substitute.For<ICheckYourPupilDataRepository>(), preview);
        var binding = sessionService.ResolveBinding(context)!;
        const string generation = "active-generation";
        await store.SetAsync(binding, new(generation, new("7654321", "100002", 4, 11)), default);
        await preview.LoadAsync(binding, generation, default);
        preview.Set("request_window", [1]);
        await preview.SaveAsync(default);

        var audit = Substitute.For<IImpersonationAuditWriter>();
        audit.RecordAsync(Arg.Any<ImpersonationAuditRecord>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        var middleware = new ImpersonationContextMiddleware(_ =>
            sessionService.SetSelectionAsync(null, CancellationToken.None));

        await middleware.InvokeAsync(context, sessionService, new NoOpSessionLock(), audit, original);

        // A second store over the same cache stands in for the other web replica.
        var otherReplica = new DistributedImpersonationPreviewStore(cache, protection);
        await otherReplica.LoadAsync(binding, generation, default);
        Assert.False(otherReplica.TryGet("request_window", out _));
        Assert.Null((await store.GetAsync(binding, default))?.Selection);
    }

    [Fact]
    public async Task Marked_read_commits_the_session_and_releases_the_lock_before_the_action_runs()
    {
        var events = await RunAsync(HttpMethods.Get, "Observability", "Stream", marked: true);

        Assert.Equal(new[] { "acquire", "commit", "release", "action" }, events);
    }

    [Fact]
    public async Task Unmarked_read_holds_the_lock_until_the_action_ends()
    {
        var events = await RunAsync(HttpMethods.Get, "Observability", "Index", marked: false);

        AssertHeldThroughTheAction(events);
    }

    [Fact]
    public async Task Marked_write_holds_the_lock_until_the_action_ends()
    {
        var events = await RunAsync(HttpMethods.Post, "Impersonation", "Exit", marked: true);

        AssertHeldThroughTheAction(events);
    }

    [Fact]
    public async Task Marked_read_holds_the_lock_while_an_admin_views_as_an_establishment()
    {
        var events = await RunAsync(HttpMethods.Get, "LandingPage", "Index", marked: true, impersonating: true);

        AssertHeldThroughTheAction(events);
    }

    [Fact]
    public async Task Marked_read_gives_the_action_a_session_that_refuses_a_write()
    {
        ISession? inAction = null;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RunAsync(HttpMethods.Get, "Observability", "Stream", marked: true,
                inAction: c =>
                {
                    inAction = c.Session;
                    c.Session.Set("key", [1]);
                }));

        Assert.IsType<LongLivedReadSession>(inAction);
    }

    [Fact]
    public async Task Marked_read_puts_the_original_session_back_when_the_action_ends()
    {
        HttpContext? request = null;

        await RunAsync(HttpMethods.Get, "Observability", "Stream", marked: true, inAction: c => request = c);

        Assert.IsType<TestSession>(request!.Session);
    }

    [Fact]
    public async Task Marked_read_puts_the_original_session_back_when_the_action_fails()
    {
        HttpContext? request = null;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RunAsync(HttpMethods.Get, "Observability", "Stream", marked: true,
                inAction: c =>
                {
                    request = c;
                    c.Session.Set("key", [1]);
                }));

        Assert.IsType<TestSession>(request!.Session);
    }

    [Fact]
    public async Task Unmarked_read_gives_the_action_a_session_that_accepts_a_write()
    {
        byte[]? stored = null;

        await RunAsync(HttpMethods.Get, "Observability", "Index", marked: false,
            inAction: c =>
            {
                c.Session.Set("key", [1]);
                c.Session.TryGetValue("key", out stored);
            });

        Assert.Equal([1], stored);
    }

    private static void AssertHeldThroughTheAction(List<string> events)
    {
        Assert.Equal(1, events.Count(e => e == "release"));
        Assert.True(events.IndexOf("action") >= 0, "The action did not run.");
        Assert.True(events.IndexOf("action") < events.IndexOf("release"),
            "The lock was released before the action ended: " + string.Join(", ", events));
    }

    private static async Task<List<string>> RunAsync(
        string method, string controller, string action, bool marked, bool impersonating = false,
        Action<HttpContext>? inAction = null)
    {
        var events = new List<string>();
        var protection = new EphemeralDataProtectionProvider();
        var cache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var store = new DistributedImpersonationSessionStore(cache, protection);
        var preview = new DistributedImpersonationPreviewStore(cache, protection);
        var original = Substitute.For<ICurrentUserService>();
        original.UserId.Returns("11111111-1111-1111-1111-111111111111");
        var context = new DefaultHttpContext();
        context.Features.Set<ISessionFeature>(
            new SessionFeature { Session = new TestSession(() => events.Add("commit")) });
        context.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, original.UserId), new Claim(ClaimTypes.Role, ImpersonationAccessPolicy.AdminRole)],
            "Cookies"));
        context.Items[AuthenticatedSessionBinding.ItemKey] = "authenticated-session";
        context.Request.Method = method;
        var metadata = new List<object>
        {
            new ControllerActionDescriptor { ControllerName = controller, ActionName = action }
        };
        if (marked) metadata.Add(new LongLivedReadResponseAttribute());
        context.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask, new EndpointMetadataCollection(metadata), "Test endpoint"));

        var sessionService = new ImpersonationSessionService(
            new HttpContextAccessor { HttpContext = context }, original, store, protection,
            Substitute.For<ICheckYourPupilDataRepository>(), preview);
        if (impersonating)
        {
            await store.SetAsync(sessionService.ResolveBinding(context)!,
                new("active-generation", new("7654321", "100002", 4, 11)), default);
        }

        var middleware = new ImpersonationContextMiddleware(actionContext =>
        {
            events.Add("action");
            inAction?.Invoke(actionContext);
            return Task.CompletedTask;
        });
        await middleware.InvokeAsync(context, sessionService, new RecordingSessionLock(events),
            Substitute.For<IImpersonationAuditWriter>(), original);
        return events;
    }

    private sealed class RecordingSessionLock(List<string> events) : IImpersonationSessionLock
    {
        public Task<IAsyncDisposable> AcquireAsync(string binding, CancellationToken ct)
        {
            events.Add("acquire");
            return Task.FromResult<IAsyncDisposable>(new Lease(events));
        }

        private sealed class Lease(List<string> events) : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                events.Add("release");
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class NoOpSessionLock : IImpersonationSessionLock
    {
        public Task<IAsyncDisposable> AcquireAsync(string binding, CancellationToken ct) =>
            Task.FromResult<IAsyncDisposable>(new Lease());

        private sealed class Lease : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class SessionFeature : ISessionFeature
    {
        public ISession Session { get; set; } = null!;
    }

    private sealed class TestSession(Action? onCommit = null) : ISession
    {
        private readonly Dictionary<string, byte[]> _values = new(StringComparer.Ordinal)
        {
            [CpdSessionIdentity.IdKey] = Encoding.UTF8.GetBytes("middleware-session-id")
        };

        public bool IsAvailable => true;
        public string Id => "middleware-session";
        public IEnumerable<string> Keys => _values.Keys;
        public void Clear() => _values.Clear();
        public void Remove(string key) => _values.Remove(key);
        public void Set(string key, byte[] value) => _values[key] = value.ToArray();
        public bool TryGetValue(string key, [NotNullWhen(true)] out byte[]? value)
        {
            if (_values.TryGetValue(key, out var found))
            {
                value = found.ToArray();
                return true;
            }

            value = null;
            return false;
        }
        public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CommitAsync(CancellationToken cancellationToken = default)
        {
            onCommit?.Invoke();
            return Task.CompletedTask;
        }
    }
}

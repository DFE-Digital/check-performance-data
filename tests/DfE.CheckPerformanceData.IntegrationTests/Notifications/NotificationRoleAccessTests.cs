using System.Reflection;
using System.Security.Claims;
using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Repositories;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// A custom role that holds only the email template key and the mailing list key reaches the
/// pages behind those two keys and gets a 404 on every other notification page. The grants go
/// through the real access policy and database, and each gate is the real attribute, found by
/// reflection over the web assembly so that a page added later is covered too.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class NotificationRoleAccessTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly string _role = $"z8-role-{Guid.NewGuid():N}";

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await new AdminAccessPolicy(new AdminSectionAccessRepository(ctx), new MemoryCache(new MemoryCacheOptions()))
            .SetGrantsForRoleAsync(_role, [], null);
    }

    private static readonly string[] NotificationKeys =
    [
        AdminNavKeys.NotificationTemplates, AdminNavKeys.NotificationTemplatePublish,
        AdminNavKeys.NotificationTemplateTestSend, AdminNavKeys.MailingLists, AdminNavKeys.MailingListExport,
        AdminNavKeys.NotificationRules, AdminNavKeys.NotificationSend, AdminNavKeys.NotificationSends,
        AdminNavKeys.NotificationStats, AdminNavKeys.NotificationSettings, AdminNavKeys.NotificationTestEmail,
        AdminNavKeys.Subscribers, AdminNavKeys.SubscriberErase, AdminNavKeys.PageFollowers,
        AdminNavKeys.EmailLog, AdminNavKeys.EmailLogManage
    ];

    // Every class-level and action-level gate in the web assembly that names a notification key.
    private static List<(string Where, string Key)> NotificationGates()
    {
        var gates = new List<(string, string)>();
        foreach (var type in typeof(NotificationControllerBase).Assembly.GetTypes().Where(t => t.IsClass))
        {
            if (type.GetCustomAttribute<RequireAdminSectionAttribute>() is { SectionKey: { } classKey }
                && NotificationKeys.Contains(classKey))
                gates.Add((type.Name, classKey));

            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (method.GetCustomAttribute<RequireAdminSectionAttribute>() is { SectionKey: { } key }
                    && NotificationKeys.Contains(key))
                    gates.Add(($"{type.Name}.{method.Name}", key));
            }
        }
        return gates;
    }

    private async Task<bool> PassesAsync(IAdminAccessPolicy policy, string key)
    {
        var services = new ServiceCollection().AddSingleton(policy).BuildServiceProvider();
        var http = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, "z8-user"), new Claim(ClaimTypes.Role, _role)], "TestAuth"))
        };
        var context = new AuthorizationFilterContext(
            new ActionContext(http, new RouteData(), new ActionDescriptor()), []);

        await new RequireAdminSectionAttribute(key).OnAuthorizationAsync(context);

        if (context.Result is null) return true;
        Assert.IsType<NotFoundResult>(context.Result);
        return false;
    }

    [Fact]
    public async Task ARoleWithOnlyTheTemplateAndListKeys_ReachesThosePages_AndGetsA404OnEveryOtherNotificationPage()
    {
        await using var ctx = fixture.CreateContext();
        var policy = new AdminAccessPolicy(
            new AdminSectionAccessRepository(ctx), new MemoryCache(new MemoryCacheOptions()));
        await policy.SetGrantsForRoleAsync(
            _role, [AdminNavKeys.NotificationTemplates, AdminNavKeys.MailingLists], "test");

        var gates = NotificationGates();
        Assert.Contains(gates, g => g.Key == AdminNavKeys.NotificationTemplates);
        Assert.Contains(gates, g => g.Key == AdminNavKeys.MailingLists);
        Assert.Contains(gates, g => g.Key == AdminNavKeys.NotificationRules);

        foreach (var (where, key) in gates)
        {
            var granted = key is AdminNavKeys.NotificationTemplates or AdminNavKeys.MailingLists;
            Assert.True(granted == await PassesAsync(policy, key),
                $"{where} is gated by '{key}': expected {(granted ? "access" : "a 404")}.");
        }
    }

    [Fact]
    public async Task ARoleWithNoGrants_GetsA404OnEveryNotificationPage()
    {
        await using var ctx = fixture.CreateContext();
        var policy = new AdminAccessPolicy(
            new AdminSectionAccessRepository(ctx), new MemoryCache(new MemoryCacheOptions()));

        foreach (var (where, key) in NotificationGates())
            Assert.False(await PassesAsync(policy, key), $"{where} ('{key}') let a role with no grants in.");
    }
}

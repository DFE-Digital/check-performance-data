using System.Reflection;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Controllers;

namespace DfE.CheckPerformanceData.Application.UnitTests.Admin;

// The role-access tests find each notification gate by reflection, so they check every gate that
// exists. A gate that is deleted is no longer found, and those tests still pass. This baseline
// lists the gates that must exist. A new gate does not fail it. A gate that is removed, or that
// changes its key, fails it. To remove a gate on purpose, remove its line here in the same change.
public sealed class NotificationGateBaselineTests
{
    // Class-level gates: every action of the controller needs the key.
    public static TheoryData<Type, string> ClassGates => new()
    {
        { typeof(DevImpersonationEmailController), AdminNavKeys.NotificationSettings },
        { typeof(DevNotifyDigestController), AdminNavKeys.NotificationSettings },
        { typeof(DevNotifyEmailsController), AdminNavKeys.NotificationSettings },
        { typeof(EmailLogController), AdminNavKeys.EmailLog },
        { typeof(EmailTemplateTestSendController), AdminNavKeys.NotificationTemplates },
        { typeof(EmailTemplatesAdminController), AdminNavKeys.NotificationTemplates },
        { typeof(MailingListAdminController), AdminNavKeys.MailingLists },
        { typeof(NotificationRulesController), AdminNavKeys.NotificationRules },
        { typeof(NotificationSendsController), AdminNavKeys.NotificationSends },
        { typeof(NotificationStatsController), AdminNavKeys.NotificationStats },
        { typeof(NotificationSuppressionsController), AdminNavKeys.MailingLists },
        { typeof(NotifySettingsController), AdminNavKeys.NotificationSettings },
        { typeof(NotifyTestEmailController), AdminNavKeys.NotificationSettings },
        { typeof(PageFollowerAdminController), AdminNavKeys.PageFollowers },
        { typeof(SubscriberAdminController), AdminNavKeys.Subscribers },
    };

    // Action-level gates: exactly how many actions of the controller carry the key. An exact count,
    // because "at least" lets one gate be dropped while another is added.
    public static TheoryData<Type, string, int> ActionGates => new()
    {
        { typeof(EmailLogController), AdminNavKeys.EmailLogManage, 3 },
        { typeof(EmailTemplatesAdminController), AdminNavKeys.NotificationTemplatePublish, 11 },
        { typeof(EmailTemplateTestSendController), AdminNavKeys.NotificationTemplateTestSend, 1 },
        { typeof(MailingListAdminController), AdminNavKeys.MailingListExport, 1 },
        { typeof(NotificationSendsController), AdminNavKeys.NotificationSend, 3 },
        { typeof(NotificationSuppressionsController), AdminNavKeys.Subscribers, 2 },
        { typeof(NotifyTestEmailController), AdminNavKeys.NotificationTestEmail, 2 },
        { typeof(PageFollowerAdminController), AdminNavKeys.Subscribers, 4 },
        { typeof(PageTreeAdminController), AdminNavKeys.NotificationSend, 3 },
        { typeof(SubscriberAdminController), AdminNavKeys.MailingLists, 1 },
        { typeof(SubscriberAdminController), AdminNavKeys.PageFollowers, 1 },
        { typeof(SubscriberAdminController), AdminNavKeys.SubscriberErase, 2 },
    };

    [Theory]
    [MemberData(nameof(ClassGates))]
    public void TheController_KeepsItsClassGate(Type controller, string key)
    {
        var gate = controller.GetCustomAttribute<RequireAdminSectionAttribute>();

        Assert.True(gate is not null, $"{controller.Name} has lost its class gate '{key}'.");
        Assert.Equal(key, gate!.SectionKey);
    }

    [Theory]
    [MemberData(nameof(ActionGates))]
    public void TheController_KeepsItsActionGates(Type controller, string key, int expected)
    {
        var gated = controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Count(m => m.GetCustomAttribute<RequireAdminSectionAttribute>()?.SectionKey == key);

        Assert.True(gated == expected, $"{controller.Name} has {gated} action(s) gated by '{key}', not {expected}.");
    }
}

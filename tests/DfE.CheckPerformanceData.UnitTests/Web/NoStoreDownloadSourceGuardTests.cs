using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web;

// #615 (OWASP A04): every response that carries personal data is stamped with the one shared
// NoStore() helper. This guard inspects the compiled Web assembly rather than counting text, so a
// call written in a comment cannot satisfy it, a call on the wrong action cannot hide, and adding
// a download does not mean editing a tally:
//   - every method that builds a file response must carry [RequiresNoStore] or be listed below
//     with the reason it needs no header;
//   - every [RequiresNoStore] method must call NoStore() exactly once;
//   - every IActionResult implementation (the streamed CSV writers) must call it too;
//   - an action whose route says "download" must carry the marker;
//   - the "no-store" literal must be loaded by no method other than the helper.
public sealed class NoStoreDownloadSourceGuardTests
{
    private static readonly Assembly WebAssembly = typeof(HttpResponseExtensions).Assembly;
    private static readonly MethodInfo NoStoreMethod =
        typeof(HttpResponseExtensions).GetMethod(nameof(HttpResponseExtensions.NoStore))!;

    // File responses that deliberately do not carry personal data. The reason lives here so a
    // reader can tell an exclusion from an oversight.
    private static readonly Dictionary<string, string> FileResponsesWithoutNoStore = new()
    {
        [$"{typeof(ContentStagingController).FullName}.ExportFile"] =
            "exports a content bundle (pages, blocks, banners) for another environment; no personal data",
        [Describe<ObservabilityController>(nameof(ObservabilityController.Export))] =
            "pipeline throughput and latency metrics for the admin dashboard; no personal data",
        [Describe<MediaFileController>(nameof(MediaFileController.Get))] =
            "public media library images, cached for a year on purpose; no personal data",
    };

    // Pages named here must keep the marker whatever the discovery rules below decide. They were
    // the first personal-data pages listed by hand.
    private static readonly string[] PersonalDataWithoutFileResponse =
    [
        Describe<StorageAdminController>(nameof(StorageAdminController.Preview)),
        Describe<NotificationSuppressionsController>(nameof(NotificationSuppressionsController.Index)),
        Describe<EmailTemplateTestSendController>(nameof(EmailTemplateTestSendController.Index)),
        Describe<NotificationSignupConfirmationController>(nameof(NotificationSignupConfirmationController.SignupConfirmed)),
        Describe<NotificationSignupConfirmationController>(nameof(NotificationSignupConfirmationController.ConfirmSignup)),
        Describe<NotificationSignupConfirmationController>(nameof(NotificationSignupConfirmationController.DoConfirmSignup)),
        Describe<NotificationListSignupController>(nameof(NotificationListSignupController.RequestJoinList)),
        Describe<NotificationSuppressionsController>(nameof(NotificationSuppressionsController.ConfirmLift)),
        Describe<EmailTemplateTestSendController>(nameof(EmailTemplateTestSendController.SendToMe)),
        Describe<EmailTemplateTestSendController>(nameof(EmailTemplateTestSendController.SendToAddresses)),
        Describe<DevImpersonationEmailController>(nameof(DevImpersonationEmailController.Index)),
        Describe<DevImpersonationEmailController>(nameof(DevImpersonationEmailController.Save)),
        Describe<PageTreeAdminController>(nameof(PageTreeAdminController.ConfirmPublishAndNotify)),
        Describe<PageTreeAdminController>(nameof(PageTreeAdminController.PublishAndNotify)),
        // The member export streams addresses and names. Its route has no "download" in it, and
        // its result type is not a File(...) call, so no discovery rule above finds it.
        Describe<MailingListAdminController>(nameof(MailingListAdminController.Export)),
    ];

    // Result types that write the response themselves are missed by the File(...) discovery.
    // A redirect carries only a path and a status code, no body, so it needs no cache header.
    private static readonly Dictionary<string, string> ResultsWithoutNoStore = new()
    {
        [typeof(DfE.CheckPerformanceData.Web.Common.SeeOtherRedirectResult).FullName!] =
            "answers 303 with a Location header and no body, so nothing personal is cached",
    };

    // Download routes on actions that do not call the helper themselves. Coverage must still
    // exist somewhere the other guard tests reach, and the reason says where.
    private static readonly Dictionary<string, string> DownloadRoutesWithoutNoStore = new()
    {
        [Describe<AppLogsController>(nameof(AppLogsController.Download))] =
            "returns a StreamedCsvResult, which calls the helper in ExecuteResultAsync; asserted by "
            + nameof(Every_streamed_result_type_calls_the_helper_exactly_once),
    };

    [Fact]
    public void Every_file_response_is_marked_or_deliberately_excluded()
    {
        var writers = WebMethods().Where(method => CallsFile(method).Any()).ToList();

        var unclassified = writers
            .Where(method => !IsMarked(method) && !FileResponsesWithoutNoStore.ContainsKey(Describe(method)))
            .Select(Describe)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.True(unclassified.Count == 0,
            "A file response must carry [RequiresNoStore] or be listed in FileResponsesWithoutNoStore:"
            + Environment.NewLine + string.Join(Environment.NewLine, unclassified));

        var known = writers.Select(Describe).ToHashSet(StringComparer.Ordinal);
        var stale = FileResponsesWithoutNoStore.Keys.Where(name => !known.Contains(name)).ToList();
        Assert.True(stale.Count == 0,
            "Stale exclusion(s) — the method no longer produces a file response:"
            + Environment.NewLine + string.Join(Environment.NewLine, stale));
    }

    [Fact]
    public void Every_download_route_is_marked_or_deliberately_excluded()
    {
        var downloadActions = WebMethods()
            .Where(method => RouteTemplates(method).Any(route => route.Contains("download", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        Assert.NotEmpty(downloadActions);

        var unmarked = downloadActions
            .Where(method => !IsMarked(method) && !DownloadRoutesWithoutNoStore.ContainsKey(Describe(method)))
            .Select(Describe)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.True(unmarked.Count == 0,
            "A download route must carry [RequiresNoStore] or be listed in DownloadRoutesWithoutNoStore:"
            + Environment.NewLine + string.Join(Environment.NewLine, unmarked));
    }

    // Notification admin controllers whose pages each show a Notify key, a Notify id, or a
    // person's email address or name. Every GET page on them must carry the marker, so a new page
    // added to one of them cannot leave the shared cache open.
    public static TheoryData<Type> NotificationAdminControllersWithPersonalData() => new(
        typeof(NotifySettingsController),
        typeof(SubscriberAdminController),
        typeof(EmailLogController),
        typeof(NotificationSuppressionsController),
        typeof(PageFollowerAdminController));

    [Theory]
    [MemberData(nameof(NotificationAdminControllersWithPersonalData))]
    public void Every_get_page_of_a_notification_admin_controller_with_personal_data_is_marked(Type controller)
    {
        var unmarked = controller
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(method => method.GetCustomAttribute<HttpGetAttribute>() is not null && !IsMarked(method))
            .Select(Describe)
            .ToList();

        Assert.True(unmarked.Count == 0,
            "A GET page that shows a key, an id or personal data must carry [RequiresNoStore]:"
            + Environment.NewLine + string.Join(Environment.NewLine, unmarked));
    }

    [Fact]
    public void Every_marked_action_calls_the_helper_exactly_once()
    {
        var marked = WebMethods().Where(IsMarked).ToList();

        Assert.NotEmpty(marked);
        var failures = marked
            .Select(method => (Name: Describe(method), Calls: CountCalls(method, NoStoreMethod)))
            .Where(result => result.Calls != 1)
            .Select(result => $"{result.Name}: expected exactly one call to NoStore(), found {result.Calls}")
            .ToList();

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void Every_personal_data_page_is_marked()
    {
        var missing = PersonalDataWithoutFileResponse
            .Where(name => !WebMethods().Any(method => IsMarked(method) && Describe(method) == name))
            .ToList();

        Assert.True(missing.Count == 0,
            "These responses carry personal data but lost [RequiresNoStore]:"
            + Environment.NewLine + string.Join(Environment.NewLine, missing));
    }

    [Fact]
    public void Every_streamed_result_type_calls_the_helper_exactly_once()
    {
        var resultTypes = WebAssembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false, ContainsGenericParameters: false })
            .Where(type => typeof(IActionResult).IsAssignableFrom(type))
            .Where(type => !type.Name.StartsWith('<'))
            .ToList();

        Assert.NotEmpty(resultTypes);
        var failures = new List<string>();
        foreach (var type in resultTypes)
        {
            var name = type.FullName!;
            if (ResultsWithoutNoStore.ContainsKey(name)) continue;

            var execute = type.GetMethod(nameof(IActionResult.ExecuteResultAsync),
                BindingFlags.Public | BindingFlags.Instance);
            Assert.NotNull(execute);
            var calls = CountCalls(execute!, NoStoreMethod);
            if (calls != 1) failures.Add($"{name}: expected exactly one call to NoStore(), found {calls}");
        }

        Assert.True(failures.Count == 0,
            "A result type that writes personal data must call NoStore() exactly once:"
            + Environment.NewLine + string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void The_no_store_literal_is_written_only_by_the_helper()
    {
        var writers = WebMethods()
            .Where(method => LoadedStrings(method).Contains(HttpResponseExtensions.NoStoreValue, StringComparer.Ordinal))
            .Select(Describe)
            .ToList();

        Assert.Equal(new[] { Describe(NoStoreMethod) }, writers);
    }

    // Discovery of personal-data pages. A controller is in scope when its name says it handles
    // notifications, subscribers, mailing lists, e-mail or people, or when any of its views render a
    // subscriber, an e-mail address or a recipient. Every action of an in-scope controller must be
    // marked (or call NoStore() itself) unless it appears in ActionsShowingNoPersonalData with the
    // reason. A new action, or a new controller whose views show such data, fails here until it is
    // marked or explicitly exempted.
    private static readonly System.Text.RegularExpressions.Regex PersonalDataControllerName = new(
        "^(Notification|Subscriber|MailingList|EmailLog|Email|NotifySettings|NotifyTest|PageFollower|Person|DevImpersonationEmail)",
        System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex PersonalDataInView = new(
        @"subscriber|\.Email\b|EmailAddress|MaskedEmail|ToAddress|Recipient",
        System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    // Actions in scope that show no personal data: pure redirects, form posts that only change
    // settings or templates, and pages of aggregate counts.
    private static readonly Dictionary<string, string> ActionsShowingNoPersonalData = new()
    {
        [$"{typeof(EmailTemplatesAdminController).FullName}.ArchiveTemplate"] =
            "edits template wording and placeholders; the preview uses made-up sample values",
        [$"{typeof(EmailTemplatesAdminController).FullName}.CancelSchedule"] =
            "edits template wording and placeholders; the preview uses made-up sample values",
        [$"{typeof(EmailTemplatesAdminController).FullName}.ConfirmArchiveTemplate"] =
            "edits template wording and placeholders; the preview uses made-up sample values",
        [$"{typeof(EmailTemplatesAdminController).FullName}.ConfirmDelete"] =
            "edits template wording and placeholders; the preview uses made-up sample values",
        [$"{typeof(EmailTemplatesAdminController).FullName}.ConfirmRestoreTemplate"] =
            "edits template wording and placeholders; the preview uses made-up sample values",
        [$"{typeof(EmailTemplatesAdminController).FullName}.Create"] =
            "edits template wording and placeholders; the preview uses made-up sample values",
        [$"{typeof(EmailTemplatesAdminController).FullName}.Delete"] =
            "edits template wording and placeholders; the preview uses made-up sample values",
        [$"{typeof(EmailTemplatesAdminController).FullName}.Details"] =
            "edits template wording and placeholders; the preview uses made-up sample values",
        [$"{typeof(EmailTemplatesAdminController).FullName}.Edit"] =
            "edits template wording and placeholders; the preview uses made-up sample values",
        [$"{typeof(EmailTemplatesAdminController).FullName}.Index"] =
            "edits template wording and placeholders; the preview uses made-up sample values",
        [$"{typeof(EmailTemplatesAdminController).FullName}.New"] =
            "edits template wording and placeholders; the preview uses made-up sample values",
        [$"{typeof(EmailTemplatesAdminController).FullName}.Preview"] =
            "edits template wording and placeholders; the preview uses made-up sample values",
        [$"{typeof(EmailTemplatesAdminController).FullName}.Publish"] =
            "edits template wording and placeholders; the preview uses made-up sample values",
        [$"{typeof(EmailTemplatesAdminController).FullName}.Save"] =
            "edits template wording and placeholders; the preview uses made-up sample values",
        [$"{typeof(EmailTemplatesAdminController).FullName}.SaveAndPreview"] =
            "edits template wording and placeholders; the preview uses made-up sample values",
        [$"{typeof(EmailTemplatesAdminController).FullName}.SaveAndSchedule"] =
            "edits template wording and placeholders; the preview uses made-up sample values",
        [$"{typeof(EmailTemplatesAdminController).FullName}.SaveDetails"] =
            "edits template wording and placeholders; the preview uses made-up sample values",
        [$"{typeof(EmailTemplatesAdminController).FullName}.SaveSchedule"] =
            "edits template wording and placeholders; the preview uses made-up sample values",
        [$"{typeof(EmailTemplatesAdminController).FullName}.Schedule"] =
            "edits template wording and placeholders; the preview uses made-up sample values",
        [$"{typeof(EmailTemplatesAdminController).FullName}.Versions"] =
            "edits template wording and placeholders; the preview uses made-up sample values",
        [$"{typeof(MailingListAdminController).FullName}.ConfirmClose"] =
            "shows list names and settings only; the member page is marked",
        [$"{typeof(MailingListAdminController).FullName}.ConfirmDelete"] =
            "shows list names and settings only; the member page is marked",
        [$"{typeof(MailingListAdminController).FullName}.Create"] =
            "shows list names and settings only; the member page is marked",
        [$"{typeof(MailingListAdminController).FullName}.Edit"] =
            "shows list names and settings only; the member page is marked",
        [$"{typeof(MailingListAdminController).FullName}.Index"] =
            "shows list names and settings only; the member page is marked",
        [$"{typeof(MailingListAdminController).FullName}.New"] =
            "shows list names and settings only; the member page is marked",
        [$"{typeof(MailingListAdminController).FullName}.Update"] =
            "shows list names and settings only; the member page is marked",
        [$"{typeof(MessagesController).FullName}.Inbox"] =
            "shows message counts and a flag for whether an address exists, never the address",
        [$"{typeof(MessagesController).FullName}.Index"] =
            "shows message counts and a flag for whether an address exists, never the address",
        [$"{typeof(NotificationRulesController).FullName}.Create"] =
            "shows rule names and settings only",
        [$"{typeof(NotificationRulesController).FullName}.Edit"] =
            "shows rule names and settings only",
        [$"{typeof(NotificationRulesController).FullName}.Index"] =
            "shows rule names and settings only",
        [$"{typeof(NotificationStatsController).FullName}.Index"] =
            "shows aggregate counts only",
        [$"{typeof(PageTreeAdminController).FullName}.Create"] =
            "edits the page tree and its content; the follower tab and the notify pages are marked",
        [$"{typeof(PageTreeAdminController).FullName}.DeleteConfirm"] =
            "edits the page tree and its content; the follower tab and the notify pages are marked",
        [$"{typeof(PageTreeAdminController).FullName}.DeletePost"] =
            "edits the page tree and its content; the follower tab and the notify pages are marked",
        [$"{typeof(PageTreeAdminController).FullName}.Index"] =
            "edits the page tree and its content; the follower tab and the notify pages are marked",
        [$"{typeof(PageTreeAdminController).FullName}.New"] =
            "edits the page tree and its content; the follower tab and the notify pages are marked",
        [$"{typeof(PageTreeAdminController).FullName}.VersionPreview"] =
            "edits the page tree and its content; the follower tab and the notify pages are marked",
        [$"{typeof(SearchController).FullName}.Index"] =
            "search results page; the feedback form lives on another controller",
        [$"{typeof(SearchFeedbackController).FullName}.Confirmation"] =
            "thank-you page with no submitted data",
    };

    [Fact]
    public void Every_action_that_can_show_personal_data_is_marked_or_deliberately_exempt()
    {
        var actions = PersonalDataActions().ToList();

        Assert.True(actions.Count > 0, "Discovery found no actions; the scope rules no longer match the controllers.");

        var uncovered = actions
            .Where(method => !IsMarked(method)
                && !SendsNoStore(method.DeclaringType!, method)
                && !ActionsShowingNoPersonalData.ContainsKey(Describe(method)))
            .Select(Describe)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.True(uncovered.Count == 0,
            "These actions can show personal data but carry no [RequiresNoStore] and call no NoStore(). "
            + "Mark them, or list them in ActionsShowingNoPersonalData with the reason:"
            + Environment.NewLine + string.Join(Environment.NewLine, uncovered));

        var known = actions.Select(Describe).ToHashSet(StringComparer.Ordinal);
        var stale = ActionsShowingNoPersonalData.Keys.Where(name => !known.Contains(name)).ToList();
        Assert.True(stale.Count == 0,
            "Stale exemption(s): the action no longer exists or is out of scope:"
            + Environment.NewLine + string.Join(Environment.NewLine, stale));

        var redundant = ActionsShowingNoPersonalData.Keys
            .Where(name => actions.Any(method => Describe(method) == name && IsMarked(method)))
            .ToList();
        Assert.True(redundant.Count == 0,
            "Exempt actions that are marked anyway; remove the exemption:"
            + Environment.NewLine + string.Join(Environment.NewLine, redundant));
    }

    private static IEnumerable<MethodInfo> PersonalDataActions()
    {
        var viewsRoot = FindViewsRoot();
        return WebAssembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(ControllerBase).IsAssignableFrom(type))
            .Where(type => type.Name.EndsWith("Controller", StringComparison.Ordinal))
            .Where(type => PersonalDataControllerName.IsMatch(type.Name[..^"Controller".Length])
                || ViewsShowPersonalData(viewsRoot, type))
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(method => !method.IsSpecialName
                    && !method.IsDefined(typeof(NonActionAttribute), inherit: true)
                    && (method.IsDefined(typeof(HttpMethodAttribute), inherit: true)
                        || typeof(IActionResult).IsAssignableFrom(UnwrapTask(method.ReturnType)))
                    && RendersContent(type, method)));
    }

    private static Type UnwrapTask(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>) ? type.GetGenericArguments()[0] : type;

    // An action that only redirects or returns a status cannot put personal data in a response
    // body. Anything that builds a view, partial, view component, JSON or content body can. The
    // call may sit in a private helper of the same controller, so follow those calls too.
    private static bool RendersContent(Type controller, MethodBase action) =>
        ReachableInstructions(controller, action).Any(instruction =>
        {
            var target = instruction.Method;
            if (target?.DeclaringType is not { } owner) return false;
            if (owner != controller && owner.IsAssignableFrom(controller) && IsBodyBuilder(target)) return true;
            return typeof(ViewResult).IsAssignableFrom(owner)
                || typeof(PartialViewResult).IsAssignableFrom(owner)
                || typeof(ContentResult).IsAssignableFrom(owner)
                || typeof(JsonResult).IsAssignableFrom(owner);
        });

    // Calls NoStore() itself or through a private helper of the same controller.
    private static bool SendsNoStore(Type controller, MethodBase action) =>
        ReachableInstructions(controller, action).Any(instruction => CallsTarget(instruction, NoStoreMethod));

    // Every instruction of the action and of the methods of the same controller that it calls.
    private static IEnumerable<Instruction> ReachableInstructions(Type controller, MethodBase action)
    {
        var seen = new HashSet<MethodBase> { action };
        var pending = new Stack<MethodBase>();
        pending.Push(action);
        while (pending.Count > 0)
        {
            foreach (var instruction in Body(pending.Pop()))
            {
                yield return instruction;
                if (instruction.Method is { } target && target.DeclaringType == controller && seen.Add(target))
                    pending.Push(target);
            }
        }
    }

    private static bool IsBodyBuilder(MethodBase call) =>
        call.Name is "View" or "PartialView" or "ViewComponent" or "Json" or "Content";

    // The conventional Views/<Controller> folder, plus the folder of every explicit
    // "~/Views/..." path the controller names.
    private static bool ViewsShowPersonalData(string viewsRoot, Type controller)
    {
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(viewsRoot, controller.Name[..^"Controller".Length]),
        };

        var methods = controller.GetMethods(BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
        foreach (var path in methods.SelectMany(LoadedStrings)
                     .Concat(controller.GetFields(BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Public)
                         .Where(field => field.IsLiteral && field.FieldType == typeof(string))
                         .Select(field => (string?)field.GetRawConstantValue() ?? string.Empty))
                     .Where(text => text.StartsWith("~/Views/", StringComparison.Ordinal)))
        {
            var directory = Path.GetDirectoryName(path["~/Views/".Length..]);
            if (!string.IsNullOrEmpty(directory)) folders.Add(Path.Combine(viewsRoot, directory));
        }

        return folders.Any(folder => Directory.Exists(folder)
            && Directory.EnumerateFiles(folder, "*.cshtml", SearchOption.TopDirectoryOnly)
                .Any(file => PersonalDataInView.IsMatch(File.ReadAllText(file))));
    }

    private static string FindViewsRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "DfE.CheckPerformanceData.Web", "Views");
            if (Directory.Exists(candidate)) return candidate;
        }

        throw new DirectoryNotFoundException("Could not locate the Web project's Views folder from " + AppContext.BaseDirectory);
    }

    private sealed record Instruction(OpCode OpCode, MethodBase? Method, string? String);

    private static readonly OpCode[] OneByteOpCodes = new OpCode[0x100];
    private static readonly OpCode[] TwoByteOpCodes = new OpCode[0x100];

    static NoStoreDownloadSourceGuardTests()
    {
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is not OpCode opCode) continue;
            var value = (ushort)opCode.Value;
            if (value < 0x100) OneByteOpCodes[value] = opCode;
            else if ((value & 0xff00) == 0xfe00) TwoByteOpCodes[value & 0xff] = opCode;
        }
    }

    private static string Describe<T>(string method) => $"{typeof(T).FullName}.{method}";

    private static string Describe(MethodBase method) =>
        $"{method.DeclaringType?.FullName}.{method.Name}";

    private static bool IsMarked(MethodBase method) =>
        method.IsDefined(typeof(RequiresNoStoreAttribute), inherit: false);

    private static IEnumerable<MethodBase> WebMethods() =>
        WebAssembly.GetTypes()
            .Where(type => !type.Name.StartsWith('<'))
            .SelectMany(type => type.GetMethods(
                BindingFlags.Public | BindingFlags.NonPublic
                | BindingFlags.Instance | BindingFlags.Static
                | BindingFlags.DeclaredOnly))
            .Where(method => method.DeclaringType is not null);

    private static IEnumerable<string> RouteTemplates(MethodBase method) =>
        method.GetCustomAttributes(inherit: false)
            .Select(attribute => attribute switch
            {
                HttpMethodAttribute http => http.Template,
                RouteAttribute route => route.Template,
                _ => null,
            })
            .Where(template => !string.IsNullOrEmpty(template))
            .Select(template => template!);

    private static IEnumerable<MethodBase> CallsFile(MethodBase method) =>
        Body(method)
            .Where(instruction => instruction.OpCode == OpCodes.Call
                || instruction.OpCode == OpCodes.Callvirt
                || instruction.OpCode == OpCodes.Newobj)
            .Select(instruction => instruction.Method)
            .Where(target => target is not null && IsFileResponse(target))
            .Select(target => target!);

    private static bool IsFileResponse(MethodBase call)
    {
        var declaring = call.DeclaringType;
        if (declaring is null) return false;

        // new FileContentResult(...) / new FileStreamResult(...) and the like.
        if (typeof(FileResult).IsAssignableFrom(declaring)) return true;

        // return File(...) / return PhysicalFile(...) on a controller.
        return declaring == typeof(ControllerBase) && call.Name is nameof(ControllerBase.File) or "PhysicalFile";
    }

    private static int CountCalls(MethodBase method, MethodInfo target) =>
        Body(method).Count(instruction => CallsTarget(instruction, target));

    private static bool CallsTarget(Instruction instruction, MethodInfo target) =>
        (instruction.OpCode == OpCodes.Call || instruction.OpCode == OpCodes.Callvirt)
        && instruction.Method is not null
        && instruction.Method.MetadataToken == target.MetadataToken
        && instruction.Method.Module == target.Module;

    private static IEnumerable<string> LoadedStrings(MethodBase method) =>
        Body(method)
            .Where(instruction => instruction.OpCode == OpCodes.Ldstr && instruction.String is not null)
            .Select(instruction => instruction.String!);

    // An async action's real code lives in the state machine's MoveNext, not in the kickoff stub
    // that reflection returns. Iterators are the same shape.
    private static IEnumerable<Instruction> Body(MethodBase method)
    {
        var stateMachine = method.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType
            ?? (Type?)method.GetCustomAttribute<IteratorStateMachineAttribute>()?.StateMachineType;

        var moveNext = stateMachine?.GetMethod("MoveNext",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        return moveNext is not null ? Disassemble(moveNext) : Disassemble(method);
    }

    private static IEnumerable<Instruction> Disassemble(MethodBase method)
    {
        var body = method.GetMethodBody();
        var il = body?.GetILAsByteArray();
        if (il is null) yield break;

        var module = method.Module;
        var offset = 0;
        while (offset < il.Length)
        {
            OpCode opCode;
            if (il[offset] == 0xFE)
            {
                opCode = TwoByteOpCodes[il[offset + 1]];
                offset += 2;
            }
            else
            {
                opCode = OneByteOpCodes[il[offset]];
                offset++;
            }

            MethodBase? called = null;
            string? literal = null;
            if (opCode == OpCodes.Call || opCode == OpCodes.Callvirt || opCode == OpCodes.Newobj)
            {
                try
                {
                    called = module.ResolveMethod(BitConverter.ToInt32(il, offset));
                }
                catch (ArgumentException)
                {
                    // A generic context the reflection API cannot resolve outside the method body;
                    // no in-scope call needs it.
                }
            }
            else if (opCode == OpCodes.Ldstr)
            {
                literal = module.ResolveString(BitConverter.ToInt32(il, offset));
            }

            yield return new Instruction(opCode, called, literal);
            offset += OperandSize(opCode, il, offset);
        }
    }

    private static int OperandSize(OpCode opCode, byte[] il, int at) => opCode.OperandType switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineI or OperandType.ShortInlineVar
            or OperandType.ShortInlineBrTarget => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineI or OperandType.InlineBrTarget or OperandType.InlineMethod
            or OperandType.InlineField or OperandType.InlineType or OperandType.InlineTok
            or OperandType.InlineString or OperandType.InlineSig
            or OperandType.ShortInlineR => 4,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, at),
        _ => throw new NotSupportedException(opCode.OperandType.ToString()),
    };
}

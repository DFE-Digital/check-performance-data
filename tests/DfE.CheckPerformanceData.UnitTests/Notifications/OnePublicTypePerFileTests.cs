using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

/// <summary>
/// The notification code keeps one public type in each file, and the file name is the type name.
/// A reader can then find a type from its name alone.
/// The rule covers the notification folders and the notification files in other folders (see
/// <see cref="IsNotificationCode"/>). Older code in the repository does not follow the rule yet, so
/// the test does not scan it.
/// </summary>
public sealed partial class OnePublicTypePerFileTests
{
    private const string ParentFolder = "..";

    // Folders that hold only notification code, in any project.
    private static readonly string[] NotificationFolders =
        ["Notifications", "Notify", "NotifySettings", "NotifyTestEmail", "EmailTemplates"];

    // Notification files in shared folders, such as Controllers or Health, start with one of these.
    private static readonly string[] NotificationFilePrefixes =
    [
        "Notification", "Notify", "MailingList", "Subscriber", "Subscription", "EmailTemplate", "EmailLog",
        "PageFollow", "Digest"
    ];

    // Shared files outside that scope that the notification pages added a type to.
    private static readonly string[] OtherCoveredFiles =
    [
        "DfE.CheckPerformanceData.Web/Extensions/LondonTime.cs",
        "DfE.CheckPerformanceData.Web/Extensions/UtcTime.cs"
    ];

    private static readonly string[] SkippedFolders = ["bin", "obj", "Migrations"];

    [Fact]
    public void Each_notification_source_file_declares_one_public_type_named_like_the_file()
    {
        Assert.True(Directory.Exists(SourceFolder), $"The source folder is not at {SourceFolder}.");

        var files = Directory.GetFiles(SourceFolder, "*.cs", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(SourceFolder, file))
            .Where(file => !Folders(file).Any(SkippedFolders.Contains) && IsNotificationCode(file))
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.True(files.Count > 400, $"Only {files.Count} notification files were found. The scope is wrong.");

        var problems = files
            .Select(file => Problem(file, PublicTopLevelTypes(File.ReadAllText(Path.Combine(SourceFolder, file)))))
            .OfType<string>()
            .ToList();

        Assert.True(problems.Count == 0,
            $"Give each public type its own file, named like the type:{Environment.NewLine}"
            + string.Join(Environment.NewLine, problems));
    }

    [Theory]
    [InlineData("namespace A;\n\npublic sealed class Foo\n{\n    public sealed class Nested { }\n}\n", "Foo")]
    [InlineData("namespace A;\n\npublic interface IFoo<T>\n{\n}\n", "IFoo")]
    [InlineData("namespace A;\n\npublic sealed record Foo(string Name);\ninternal sealed class Helper { }\n", "Foo")]
    [InlineData("namespace A;\n\npublic readonly record struct Foo(int Value);\n", "Foo")]
    [InlineData("namespace A;\n\npublic enum Foo { One, Two }\n", "Foo")]
    [InlineData("namespace A;\n\npublic static partial class Foo { }\n", "Foo")]
    [InlineData("namespace A;\n\n// public class Commented { }\n/* public class InABlock { } */\npublic class Foo { }\n", "Foo")]
    [InlineData("namespace A\n{\n    public class Foo\n    {\n        public class Nested { }\n    }\n}\n", "Foo")]
    public void The_scan_finds_each_public_top_level_type_and_no_other(string code, string expected) =>
        Assert.Equal([expected], PublicTopLevelTypes(code));

    [Fact]
    public void The_scan_finds_a_second_public_type()
    {
        const string code = "namespace A;\n\npublic interface IFoo { }\n\npublic sealed record FooResult(int Count);\n";

        Assert.Equal(["IFoo", "FooResult"], PublicTopLevelTypes(code));
    }

    [Theory]
    [InlineData("Notifications/Foo.cs", "Foo", null)]
    [InlineData("Notifications/IFoo.cs", "IFoo", null)]
    [InlineData("Notifications/Foo.cs", "Bar", "Notifications/Foo.cs declares Bar")]
    [InlineData("Notifications/Foo.cs", "Foo,Bar", "Notifications/Foo.cs declares Foo, Bar")]
    [InlineData("Notifications/Foo.cs", "", null)]
    public void A_file_is_a_problem_when_its_types_do_not_match_its_name(string file, string types, string? expected) =>
        Assert.Equal(expected, Problem(file, types.Split(',', StringSplitOptions.RemoveEmptyEntries)));

    [Theory]
    [InlineData("DfE.CheckPerformanceData.Application/Notifications/Foo.cs", true)]
    [InlineData("DfE.CheckPerformanceData.Web/Models/EmailTemplates/Foo.cs", true)]
    [InlineData("DfE.CheckPerformanceData.Web/Controllers/NotificationPreferencesController.cs", true)]
    [InlineData("DfE.CheckPerformanceData.RulesEngineWorker/Health/NotificationBacklogHealthCheck.cs", true)]
    [InlineData("DfE.CheckPerformanceData.Web/Extensions/UtcTime.cs", true)]
    [InlineData("DfE.CheckPerformanceData.Web/Controllers/JourneyController.cs", false)]
    [InlineData("DfE.CheckPerformanceData.Application/PageTree/IPageNodeService.cs", false)]
    public void The_scope_is_the_notification_code(string file, bool expected) =>
        Assert.Equal(expected, IsNotificationCode(file.Replace('/', Path.DirectorySeparatorChar)));

    private static bool IsNotificationCode(string relativePath) =>
        Folders(relativePath).Any(NotificationFolders.Contains)
        || OtherCoveredFiles.Any(file => file.Replace('/', Path.DirectorySeparatorChar) == relativePath)
        || NotificationFilePrefixes.Any(prefix => Path.GetFileName(relativePath).StartsWith(prefix, StringComparison.Ordinal));

    private static string[] Folders(string relativePath) =>
        Path.GetDirectoryName(relativePath)?.Split(Path.DirectorySeparatorChar) ?? [];

    private static string? Problem(string file, IReadOnlyList<string> types)
    {
        var expected = Path.GetFileNameWithoutExtension(file);
        if (types.Count == 0 || (types.Count == 1 && types[0] == expected)) return null;
        return $"{file.Replace(Path.DirectorySeparatorChar, '/')} declares {string.Join(", ", types)}";
    }

    // A top-level type starts at the left margin in a file-scoped namespace, and four spaces in
    // in a block namespace. Nested types are further in. Comments are removed first.
    private static List<string> PublicTopLevelTypes(string code)
    {
        var text = BlockComment().Replace(LineComment().Replace(code, string.Empty), string.Empty);
        var indent = FileScopedNamespace().IsMatch(text) || !BlockNamespace().IsMatch(text) ? string.Empty : "    ";

        return TypeDeclaration().Matches(text)
            .Where(match => match.Groups["indent"].Value == indent
                && match.Groups["modifiers"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("public"))
            .Select(match => match.Groups["name"].Value)
            .ToList();
    }

    [GeneratedRegex(@"//[^\n]*")]
    private static partial Regex LineComment();

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex BlockComment();

    [GeneratedRegex(@"^namespace\s+[\w.]+\s*;", RegexOptions.Multiline)]
    private static partial Regex FileScopedNamespace();

    [GeneratedRegex(@"^namespace\s+[\w.]+\s*(\{|$)", RegexOptions.Multiline)]
    private static partial Regex BlockNamespace();

    [GeneratedRegex(
        @"^(?<indent>[ ]*)(?<modifiers>(?:(?:public|internal|private|protected|file|sealed|static|abstract|partial|readonly|ref|unsafe|new)[ ]+)*)(?:class|interface|enum|struct|record(?:[ ]+(?:class|struct))?|delegate[ ]+[\w<>\[\],.? ]+?)[ ]+(?<name>\w+)",
        RegexOptions.Multiline)]
    private static partial Regex TypeDeclaration();

    private static string SourceFolder =>
        Path.GetFullPath(Path.Combine(ThisFilePath(), ParentFolder, ParentFolder, ParentFolder, ParentFolder, "src"));

    private static string ThisFilePath([CallerFilePath] string path = "") => path;
}

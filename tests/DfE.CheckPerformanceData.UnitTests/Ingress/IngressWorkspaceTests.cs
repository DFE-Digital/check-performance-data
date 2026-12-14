using DfE.CheckPerformanceData.Infrastructure.Ingress;

namespace DfE.CheckPerformanceData.UnitTests.Ingress;

public sealed class IngressWorkspaceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cpd-ingress-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Each_workspace_gets_its_own_directory_under_the_root()
    {
        using IngressWorkspace first = new(_root);
        using IngressWorkspace second = new(_root);

        Assert.True(Directory.Exists(first.DirectoryPath));
        Assert.True(Directory.Exists(second.DirectoryPath));
        Assert.NotEqual(first.DirectoryPath, second.DirectoryPath);
        Assert.Equal(_root, Path.GetDirectoryName(first.DirectoryPath));
    }

    [Fact]
    public void New_file_paths_are_random_and_inside_the_workspace()
    {
        using IngressWorkspace workspace = new(_root);

        string first = workspace.NewFilePath();
        string second = workspace.NewFilePath();

        Assert.NotEqual(first, second);
        Assert.Equal(workspace.DirectoryPath, Path.GetDirectoryName(first));
        Assert.Matches("^[0-9a-f]{32}\\.tmp$", Path.GetFileName(first));
    }

    [Fact]
    public void Dispose_deletes_the_directory_and_every_file()
    {
        IngressWorkspace workspace = new(_root);
        using (FileStream file = workspace.CreateFile())
        {
            file.WriteByte(1);
        }

        string directory = workspace.DirectoryPath;
        workspace.Dispose();

        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public void Dispose_can_run_twice_and_blocks_new_files()
    {
        IngressWorkspace workspace = new(_root);
        workspace.Dispose();

        workspace.Dispose();

        Assert.Throws<ObjectDisposedException>(() => workspace.NewFilePath());
    }

    [Fact]
    public void The_directory_and_its_files_are_readable_by_the_owner_only()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using IngressWorkspace workspace = new(_root);
        using FileStream file = workspace.CreateFile();

        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            File.GetUnixFileMode(workspace.DirectoryPath));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file.Name));
    }

    [Fact]
    public void Delete_stale_removes_old_workspaces_and_keeps_recent_ones()
    {
        using IngressWorkspace recent = new(_root);
        IngressWorkspace old = new(_root);
        string oldDirectory = old.DirectoryPath;
        Directory.SetLastWriteTimeUtc(oldDirectory, DateTime.UtcNow.AddDays(-3));

        int deleted = IngressWorkspace.DeleteStale(TimeSpan.FromDays(1), _root);

        Assert.Equal(1, deleted);
        Assert.False(Directory.Exists(oldDirectory));
        Assert.True(Directory.Exists(recent.DirectoryPath));
    }

    [Fact]
    public void Delete_stale_does_nothing_when_the_root_does_not_exist()
    {
        Assert.Equal(0, IngressWorkspace.DeleteStale(TimeSpan.FromDays(1), _root));
    }
}

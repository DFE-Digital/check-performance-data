namespace DfE.CheckPerformanceData.Infrastructure.Ingress;

/// <summary>
/// A private temporary directory for one ingress run. The files hold pupil data, so the directory
/// is readable by its owner only, every name is random, and <see cref="Dispose"/> deletes the
/// directory and all that it holds.
/// </summary>
internal sealed class IngressWorkspace : IDisposable
{
    private const string RootDirectoryName = "cpd-ingress";

    private const UnixFileMode OwnerOnlyDirectory =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private const UnixFileMode OwnerOnlyFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private bool _disposed;

    /// <param name="rootDirectory">The parent of every workspace. The default is a folder in the temporary directory.</param>
    public IngressWorkspace(string? rootDirectory = null)
    {
        string root = rootDirectory ?? DefaultRoot();
        CreatePrivateDirectory(root);

        DirectoryPath = Path.Combine(root, Guid.NewGuid().ToString("N"));
        CreatePrivateDirectory(DirectoryPath);
    }

    public string DirectoryPath { get; }

    public static string DefaultRoot() => Path.Combine(Path.GetTempPath(), RootDirectoryName);

    /// <summary>A path for a new file in the workspace. The name is random and holds no data.</summary>
    public string NewFilePath()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return Path.Combine(DirectoryPath, Guid.NewGuid().ToString("N") + ".tmp");
    }

    /// <summary>Creates a new file that only the owner can read, and opens it for writing.</summary>
    public FileStream CreateFile(int bufferSize = 81920)
    {
        FileStreamOptions options = new()
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            BufferSize = bufferSize,
            Options = FileOptions.Asynchronous
        };

        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = OwnerOnlyFile;
        }

        return new FileStream(NewFilePath(), options);
    }

    /// <summary>
    /// Deletes the workspaces that a process left behind, for example after a crash. A workspace is
    /// stale when nothing in it changed for <paramref name="olderThan"/>, so a running ingress is safe
    /// when the age is longer than any run.
    /// </summary>
    /// <returns>The number of directories deleted.</returns>
    public static int DeleteStale(TimeSpan olderThan, string? rootDirectory = null, DateTime? utcNow = null)
    {
        string root = rootDirectory ?? DefaultRoot();
        if (!Directory.Exists(root))
        {
            return 0;
        }

        DateTime cutoff = (utcNow ?? DateTime.UtcNow) - olderThan;
        int deleted = 0;
        foreach (string directory in Directory.EnumerateDirectories(root))
        {
            if (Directory.GetLastWriteTimeUtc(directory) > cutoff)
            {
                continue;
            }

            if (TryDelete(directory))
            {
                deleted++;
            }
        }

        return deleted;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        TryDelete(DirectoryPath);
    }

    private static void CreatePrivateDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(path, OwnerOnlyDirectory);
        }
    }

    // A failed delete must not hide the result or the error of the ingress run. The start-up
    // cleanup removes what is left.
    private static bool TryDelete(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

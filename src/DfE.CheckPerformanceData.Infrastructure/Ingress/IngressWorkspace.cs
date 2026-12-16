using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;

namespace DfE.CheckPerformanceData.Infrastructure.Ingress;

/// <summary>
/// A private temporary blob container for one ingress run. The blobs hold pupil data, so the
/// container is never public, every blob name is random, and <see cref="Dispose"/> deletes the
/// container and all that it holds. The app host disk holds nothing.
/// </summary>
internal sealed class IngressWorkspace : IDisposable
{
    public const string ContainerPrefix = "cpd-ingress-";

    private readonly BlobContainerClient _container;
    private bool _disposed;

    public IngressWorkspace(BlobServiceClient service)
    {
        ContainerName = ContainerPrefix + Guid.NewGuid().ToString("N");
        _container = service.GetBlobContainerClient(ContainerName);
        _container.Create(PublicAccessType.None);
    }

    public string ContainerName { get; }

    /// <summary>Creates a new empty blob with a random name, and opens it for writing.</summary>
    public TempBlobWriter CreateWriter()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string name = Guid.NewGuid().ToString("N") + ".tmp";
        AppendBlobClient blob = _container.GetAppendBlobClient(name);
        blob.Create();
        return new TempBlobWriter(name, blob);
    }

    public Stream OpenRead(string name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _container.GetBlobClient(name).OpenRead();
    }

    public void Delete(string name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _container.GetBlobClient(name).DeleteIfExists();
    }

    /// <summary>
    /// Deletes the containers that a process left behind, for example after a crash. A container is
    /// stale when it is older than <paramref name="olderThan"/>, so a running ingress is safe when the
    /// age is longer than any run.
    /// </summary>
    /// <returns>The number of containers deleted.</returns>
    public static int DeleteStale(BlobServiceClient service, TimeSpan olderThan, DateTimeOffset? utcNow = null)
    {
        DateTimeOffset cutoff = (utcNow ?? DateTimeOffset.UtcNow) - olderThan;
        int deleted = 0;

        try
        {
            foreach (BlobContainerItem item in service.GetBlobContainers(prefix: ContainerPrefix))
            {
                if (item.Properties.LastModified > cutoff)
                {
                    continue;
                }

                if (TryDelete(service.GetBlobContainerClient(item.Name)))
                {
                    deleted++;
                }
            }
        }
        catch (RequestFailedException)
        {
            // The clean-up must not stop a run. The next run tries again.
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
        TryDelete(_container);
    }

    // A failed delete must not hide the result or the error of the ingress run. The start-up
    // cleanup removes what is left.
    private static bool TryDelete(BlobContainerClient container)
    {
        try
        {
            return container.DeleteIfExists().Value;
        }
        catch (RequestFailedException)
        {
            return false;
        }
    }

    /// <summary>
    /// A write-only stream onto an append blob. It buffers the bytes and appends them in blocks, so
    /// a row at a time does not cost a request at a time.
    /// </summary>
    internal sealed class TempBlobWriter : Stream
    {
        // The service accepts at most 4 MiB in one append block.
        private const int BlockSize = 1024 * 1024;

        private readonly AppendBlobClient _blob;
        private readonly byte[] _buffer = new byte[BlockSize];
        private int _length;
        private bool _closed;

        internal TempBlobWriter(string name, AppendBlobClient blob)
        {
            Name = name;
            _blob = blob;
        }

        public string Name { get; }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> data)
        {
            while (!data.IsEmpty)
            {
                int copied = Fill(data);
                data = data[copied..];
                if (_length == BlockSize)
                {
                    Flush();
                }
            }
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
        {
            while (!data.IsEmpty)
            {
                int copied = Fill(data.Span);
                data = data[copied..];
                if (_length == BlockSize)
                {
                    await FlushAsync(cancellationToken);
                }
            }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
            if (_length == 0)
            {
                return;
            }

            using MemoryStream block = new(_buffer, 0, _length, writable: false);
            _blob.AppendBlock(block);
            _length = 0;
        }

        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            if (_length == 0)
            {
                return;
            }

            using MemoryStream block = new(_buffer, 0, _length, writable: false);
            await _blob.AppendBlockAsync(block, cancellationToken: cancellationToken);
            _length = 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_closed)
            {
                _closed = true;
                Flush();
            }

            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (!_closed)
            {
                _closed = true;
                await FlushAsync(CancellationToken.None);
            }

            await base.DisposeAsync();
        }

        private int Fill(ReadOnlySpan<byte> data)
        {
            int count = Math.Min(data.Length, BlockSize - _length);
            data[..count].CopyTo(_buffer.AsSpan(_length));
            _length += count;
            return count;
        }
    }
}

using Microsoft.Extensions.Options;
using StackInspection.Application.Abstractions;
using StackInspection.Application.Configuration;
using StackInspection.Infrastructure.Vision;

namespace StackInspection.Infrastructure.Jobs;

/// <summary>Foto job di folder lokal <c>Queue:StoragePath</c>, satu file <c>{jobId}.img</c> per job.</summary>
public sealed class FileSystemJobPhotoStore : IJobPhotoStore
{
    private readonly string _root;

    public FileSystemJobPhotoStore(IOptions<QueueOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _root = OnnxCartonDetector.ResolvePath(options.Value.StoragePath);
    }

    public async Task<string> SaveAsync(Guid jobId, ReadOnlyMemory<byte> photo, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_root);
        string name = $"{jobId:N}.img";
        string temporary = FullPath($"{jobId:N}.tmp");
        try
        {
            // tulis lalu rename: worker tidak pernah membaca foto yang setengah tertulis
            await File.WriteAllBytesAsync(temporary, photo.ToArray(), cancellationToken).ConfigureAwait(false);
            File.Move(temporary, FullPath(name));
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }

        return name;
    }

    public async Task<byte[]?> ReadAsync(string imagePath, CancellationToken cancellationToken)
    {
        string path = FullPath(imagePath);
        return File.Exists(path) ? await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false) : null;
    }

    public void Delete(string imagePath)
    {
        string path = FullPath(imagePath);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    public int DeleteOrphans(IReadOnlyCollection<string> active, TimeSpan olderThan)
    {
        ArgumentNullException.ThrowIfNull(active);
        if (!Directory.Exists(_root))
        {
            return 0;
        }

        DateTime limit = DateTime.UtcNow - olderThan;
        int deleted = 0;
        foreach (string path in Directory.EnumerateFiles(_root))
        {
            // hanya file buatan store ini, supaya file lain di volume tidak pernah tersentuh
            bool own = Path.GetExtension(path) is ".img" or ".tmp" && Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _);
            if (own && File.GetLastWriteTimeUtc(path) < limit && !active.Contains(Path.GetFileName(path)))
            {
                File.Delete(path);
                deleted++;
            }
        }

        return deleted;
    }

    public long GetFreeDiskMb()
    {
        Directory.CreateDirectory(_root);
        string drive = OperatingSystem.IsWindows() ? Path.GetPathRoot(_root)! : _root;
        return new DriveInfo(drive).AvailableFreeSpace / (1024 * 1024);
    }

    private string FullPath(string name) => Path.Combine(_root, Path.GetFileName(name));
}

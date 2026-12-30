using Microsoft.Extensions.Options;
using StackInspection.Application.Configuration;
using StackInspection.Infrastructure.Jobs;

namespace StackInspection.Infrastructure.Tests;

public sealed class FileSystemJobPhotoStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"job-photos-{Guid.NewGuid():N}");
    private readonly FileSystemJobPhotoStore _store;

    public FileSystemJobPhotoStoreTests()
    {
        _store = new FileSystemJobPhotoStore(Options.Create(new QueueOptions { StoragePath = _root }));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task SaveReadDelete_RoundTrips()
    {
        string name = await _store.SaveAsync(Guid.NewGuid(), new byte[] { 1, 2, 3 }, CancellationToken.None);

        Assert.Equal([1, 2, 3], await _store.ReadAsync(name, CancellationToken.None));
        Assert.Single(Directory.GetFiles(_root)); // tidak ada file .tmp tersisa
        _store.Delete(name);
        Assert.Null(await _store.ReadAsync(name, CancellationToken.None));
        _store.Delete(name); // sudah tidak ada: bukan error
    }

    [Fact]
    public async Task DeleteOrphans_KeepsActiveRecentAndForeignFiles()
    {
        string orphan = await _store.SaveAsync(Guid.NewGuid(), new byte[] { 1 }, CancellationToken.None);
        string active = await _store.SaveAsync(Guid.NewGuid(), new byte[] { 1 }, CancellationToken.None);
        string recent = await _store.SaveAsync(Guid.NewGuid(), new byte[] { 1 }, CancellationToken.None);
        string foreign = Path.Combine(_root, "catatan.txt");
        await File.WriteAllTextAsync(foreign, "x");
        foreach (string path in new[] { Path.Combine(_root, orphan), Path.Combine(_root, active), foreign })
        {
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-2));
        }

        Assert.Equal(1, _store.DeleteOrphans([active], TimeSpan.FromHours(1)));

        Assert.Equal(
            new[] { active, recent, "catatan.txt" }.Order(StringComparer.Ordinal),
            Directory.GetFiles(_root).Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void GetFreeDiskMb_CreatesFolderAndReturnsPositive() => Assert.True(_store.GetFreeDiskMb() > 0);
}

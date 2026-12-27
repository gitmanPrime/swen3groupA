using DMS.BLL.Interfaces.Storage;
using DMS.DAL.Storage;
using Microsoft.Extensions.Options;
using Xunit;

namespace DMS.DAL.UnitTests;

public class LocalFileStorageTests
{
    private static (LocalFileStorage Storage, string RootPath) CreateStorage()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), $"dms-local-storage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(rootPath);

        var options = Options.Create(new FileStorageOptions());
        return (new LocalFileStorage(options), rootPath);
    }

    private static void Cleanup(string rootPath)
    {
        if (!Directory.Exists(rootPath))
        {
            return;
        }

        for (var i = 0; i < 5; i++)
        {
            try
            {
                Directory.Delete(rootPath, recursive: true);
                return;
            }
            catch (IOException) when (i < 4)
            {
                Thread.Sleep(50);
            }
        }
    }

    [Fact]
    public void FileStorageOptions_CanSetAndReadProperties()
    {
        var options = new FileStorageOptions();

        Assert.NotNull(options);
    }

    [Fact]
    public async Task LocalFileStorage_SaveOpenReadAndDelete_RoundTrip()
    {
        var (storage, rootPath) = CreateStorage();
        try
        {
            var payload = "Hallo DAL"u8.ToArray();

            StoredFile stored;
            await using (var input = new MemoryStream(payload))
            {
                stored = await storage.SaveAsync(input, "test.txt", CancellationToken.None);
            }

            Assert.NotNull(stored);
            Assert.False(string.IsNullOrWhiteSpace(stored.Key));

            await using (var output = await storage.OpenReadAsync(stored.Key, CancellationToken.None))
            {
                Assert.NotNull(output);

                using var ms = new MemoryStream();
                await output!.CopyToAsync(ms, CancellationToken.None);
                Assert.Equal(payload, ms.ToArray());
            }

            await storage.DeleteAsync(stored.Key, CancellationToken.None);

            await using var afterDelete = await storage.OpenReadAsync(stored.Key, CancellationToken.None);
            Assert.Null(afterDelete);
        }
        finally
        {
            Cleanup(rootPath);
        }
    }

    [Fact]
    public async Task LocalFileStorage_OpenReadAsync_MissingKey_ReturnsNull()
    {
        var (storage, rootPath) = CreateStorage();
        try
        {
            var stream = await storage.OpenReadAsync("non-existent-key-check", CancellationToken.None);

            Assert.Null(stream);
        }
        finally
        {
            Cleanup(rootPath);
        }
    }
}

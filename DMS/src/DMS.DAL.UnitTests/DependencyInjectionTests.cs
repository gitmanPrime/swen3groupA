using Amazon.S3;
using DMS.BLL.Interfaces.Repositories;
using DMS.BLL.Interfaces.Storage;
using DMS.DAL.Repositories;
using DMS.DAL.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace DMS.DAL.UnitTests;

public class DependencyInjectionTests
{
    private static IConfiguration BuildValidConfiguration(string? postgresConnectionString = "Host=localhost;Database=dms_test;Username=test;Password=test")
    {
        var values = new Dictionary<string, string?>
        {
            [$"{FileStorageOptions.SectionName}:Endpoint"] = "http://localhost:9000",
            [$"{FileStorageOptions.SectionName}:AccessKey"] = "minioadmin",
            [$"{FileStorageOptions.SectionName}:SecretKey"] = "minioadmin",
            [$"{FileStorageOptions.SectionName}:Bucket"] = "documents"
        };

        if (postgresConnectionString is not null)
        {
            values["ConnectionStrings:Postgres"] = postgresConnectionString;
        }

        return new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();
    }

    [Fact]
    public void AddDataAccess_WithoutPostgresConnectionString_ThrowsInvalidOperationException()
    {
        var configuration = BuildValidConfiguration(postgresConnectionString: null);
        var services = new ServiceCollection();

        var ex = Assert.Throws<InvalidOperationException>(() => services.AddDataAccess(configuration));
        Assert.Contains("ConnectionStrings:Postgres", ex.Message);
    }

    [Fact]
    public void AddDataAccess_RegistersDbContextRepositoriesAndFileStorage()
    {
        var configuration = BuildValidConfiguration();
        var services = new ServiceCollection();

        services.AddDataAccess(configuration);

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var scoped = scope.ServiceProvider;

        Assert.NotNull(scoped.GetService<DmsDbContext>());
        Assert.NotNull(scoped.GetService<IDocumentRepository>());
        Assert.NotNull(scoped.GetService<ICollectionRepository>());
        Assert.NotNull(scoped.GetService<ITagRepository>());
        Assert.NotNull(scoped.GetService<LocalFileStorage>());
        Assert.NotNull(scoped.GetService<IFileStorage>());

        var options = provider.GetRequiredService<IOptions<FileStorageOptions>>().Value;
        Assert.Equal("http://localhost:9000", options.Endpoint);
        Assert.Equal("documents", options.Bucket);

        var s3Client = provider.GetRequiredService<IAmazonS3>();
        Assert.IsType<AmazonS3Client>(s3Client);
    }

    [Fact]
    public void AddFileStorage_InvalidEndpoint_FailsValidationOnStart()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{FileStorageOptions.SectionName}:Endpoint"] = "not-a-valid-url",
                [$"{FileStorageOptions.SectionName}:AccessKey"] = "minioadmin",
                [$"{FileStorageOptions.SectionName}:SecretKey"] = "minioadmin",
                [$"{FileStorageOptions.SectionName}:Bucket"] = "documents"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddFileStorage(configuration);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true
        });

        Assert.Throws<OptionsValidationException>(() =>
            provider.GetRequiredService<IOptions<FileStorageOptions>>().Value);
    }
}

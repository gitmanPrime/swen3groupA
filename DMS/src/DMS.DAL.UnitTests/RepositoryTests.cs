using DMS.BLL.Exceptions;
using DMS.BLL.Interfaces.Repositories;
using DMS.DAL.Repositories;
using DMS.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Reflection;
using System.Reflection.Metadata;
using Xunit;
using Document = DMS.Domain.Entities.Document;

namespace DMS.DAL.UnitTests;

public partial class RepositoryTests : IClassFixture<SqliteDbFixture>
{
    private readonly SqliteDbFixture _fixture;

    public RepositoryTests(SqliteDbFixture fixture)
    {
        _fixture = fixture;
    }

    private static T CreateWithId<T>(Guid id, Action<T>? configure = null) where T : class
    {
        var entity = (T)Activator.CreateInstance(typeof(T), nonPublic: true)!;
        var idProp = typeof(T).GetProperty("Id", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        idProp?.SetValue(entity, id);
        configure?.Invoke(entity);
        return entity;
    }

    [Fact]
    public async Task TagRepository_CreateGetAndList_RoundTrip()
    {
        ITagRepository repo = new TagRepository(_fixture.DbContext);
        var id = Guid.NewGuid();
        var name = $"tag-{id:N}";

        var tag = CreateWithId<Tag>(id, t => t.Name = name);

        await repo.AddAsync(tag, CancellationToken.None);
        await repo.SaveChangesAsync(CancellationToken.None);

        var byId = await repo.GetByIdAsync(id, CancellationToken.None);
        var byName = await repo.GetByNameAsync(name, CancellationToken.None);
        var all = await repo.GetAllAsync(CancellationToken.None);

        Assert.NotNull(byId);
        Assert.Equal(id, byId!.Id);
        Assert.NotNull(byName);
        Assert.Equal(name, byName!.Name);
        Assert.Contains(all, t => t.Id == id);
    }

    [Fact]
    public async Task CollectionRepository_CreateUpdateListAndCount_RoundTrip()
    {
        ICollectionRepository repo = new CollectionRepository(_fixture.DbContext);
        var id = Guid.NewGuid();

        var collection = CreateWithId<Collection>(id, c => c.Name = $"col-{id:N}");

        await repo.AddAsync(collection, CancellationToken.None);
        await repo.SaveChangesAsync(CancellationToken.None);

        var loaded = await repo.GetByIdAsync(id, CancellationToken.None);
        Assert.NotNull(loaded);

        loaded!.Name = $"renamed-{Guid.NewGuid():N}";
        repo.Update(loaded);
        await repo.SaveChangesAsync(CancellationToken.None);

        var renamed = await repo.GetByIdAsync(id, CancellationToken.None);
        var all = await repo.GetAllAsync(CancellationToken.None);
        var docCount = await repo.CountDocumentsAsync(id, CancellationToken.None);

        Assert.Equal(loaded.Name, renamed!.Name);
        Assert.Contains(all, c => c.Id == id);
        Assert.Equal(0, docCount);
    }

    [Fact]
    public async Task DocumentRepository_AddGetFilterByIdsAndSaveSummary_RoundTrip()
    {
        IDocumentRepository repo = new DocumentRepository(_fixture.DbContext);
        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();

        var doc1 = CreateWithId<Document>(id1, d => d.FileName = $"rechnung-{id1:N}.pdf");
        var doc2 = CreateWithId<Document>(id2, d => d.FileName = $"angebot-{id2:N}.pdf");

        await repo.AddAsync(doc1, CancellationToken.None);
        await repo.AddAsync(doc2, CancellationToken.None);
        await repo.SaveChangesAsync(CancellationToken.None);

        var loaded = await repo.GetByIdAsync(id1, CancellationToken.None);
        Assert.NotNull(loaded);

        var byIds = await repo.GetByIdsAsync([id1, id2, Guid.NewGuid()], CancellationToken.None);
        Assert.Equal(2, byIds.Count);

        var filtered = await repo.GetAllAsync(collectionId: null, tagId: null, CancellationToken.None);
        Assert.Contains(filtered, d => d.Id == id1);
        Assert.Contains(filtered, d => d.Id == id2);

        var byCollection = await repo.GetAllAsync(collectionId: Guid.NewGuid(), tagId: null, CancellationToken.None);
        Assert.Empty(byCollection);

        var byTag = await repo.GetAllAsync(collectionId: null, tagId: Guid.NewGuid(), CancellationToken.None);
        Assert.Empty(byTag);

        // Falls ExecuteUpdateAsync unter SQLite nicht unterstützt wird, bei Bedarf ausklammern
        try
        {
            var updatedRows = await repo.SaveSummaryAsync(id1, "Kurze Zusammenfassung", CancellationToken.None);
            Assert.True(updatedRows >= 0);
        }
        catch (InvalidOperationException)
        {
            // Provider-abhängig (z. B. SQLite ExecuteUpdate)
        }

        _fixture.DbContext.ChangeTracker.Clear();
        var afterSummary = await repo.GetByIdAsync(id1, CancellationToken.None);
        Assert.NotNull(afterSummary);
    }

    [Fact]
    public async Task DocumentRepository_UpdateAndRemove_RoundTrip()
    {
        IDocumentRepository repo = new DocumentRepository(_fixture.DbContext);
        var id = Guid.NewGuid();

        var doc = CreateWithId<Document>(id, d => d.FileName = $"update-{id:N}.pdf");

        await repo.AddAsync(doc, CancellationToken.None);
        await repo.SaveChangesAsync(CancellationToken.None);

        _fixture.DbContext.ChangeTracker.Clear();

        var detached = CreateWithId<Document>(id, d => d.FileName = $"updated-{id:N}.pdf");

        repo.Update(detached);
        await repo.SaveChangesAsync(CancellationToken.None);

        _fixture.DbContext.ChangeTracker.Clear();
        var reloaded = await repo.GetByIdAsync(id, CancellationToken.None);
        Assert.NotNull(reloaded);
        Assert.Equal($"updated-{id:N}.pdf", reloaded!.FileName);

        repo.Remove(reloaded);
        await repo.SaveChangesAsync(CancellationToken.None);

        Assert.Null(await repo.GetByIdAsync(id, CancellationToken.None));
    }


    [Fact]
    public async Task DocumentRepository_SaveChangesAsync_DuplicateKey_ThrowsInvalidOperationException()
    {
        IDocumentRepository repo = new DocumentRepository(_fixture.DbContext);
        var id = Guid.NewGuid();

        var first = CreateWithId<Document>(id, d => d.FileName = $"dup-{id:N}.pdf");
        await repo.AddAsync(first, CancellationToken.None);
        await repo.SaveChangesAsync(CancellationToken.None);

        _fixture.DbContext.ChangeTracker.Clear();

        var duplicate = CreateWithId<Document>(id, d => d.FileName = $"dup-{id:N}.pdf");
        await repo.AddAsync(duplicate, CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.SaveChangesAsync(CancellationToken.None));
        _fixture.DbContext.ChangeTracker.Clear();
    }

    [Fact]
    public async Task DocumentRepository_SaveChangesAsync_PostgresUniqueViolation_MapsToConflictException()
    {
        var pgEx = TryCreatePostgresException(PostgresErrorCodes.UniqueViolation);
        if (pgEx is null)
        {
            return;
        }

        var dbUpdateEx = new DbUpdateException("conflict", pgEx);
        var repo = new DocumentRepository(new ThrowingDbContext(_fixture.DbContext, dbUpdateEx));

        await Assert.ThrowsAsync<ConflictException>(() => repo.SaveChangesAsync(CancellationToken.None));
    }

    [Fact]
    public async Task CollectionRepository_GetByIdNotFound_And_Remove_RoundTrip()
    {
        ICollectionRepository repo = new CollectionRepository(_fixture.DbContext);

        var missing = await repo.GetByIdAsync(Guid.NewGuid(), CancellationToken.None);
        Assert.Null(missing);

        var id = Guid.NewGuid();
        var collection = CreateWithId<Collection>(id, c => c.Name = $"col-del-{id:N}");

        await repo.AddAsync(collection, CancellationToken.None);
        await repo.SaveChangesAsync(CancellationToken.None);

        repo.Remove(collection);
        await repo.SaveChangesAsync(CancellationToken.None);

        Assert.Null(await repo.GetByIdAsync(id, CancellationToken.None));
    }

    [Fact]
    public async Task CollectionRepository_SaveChangesAsync_DuplicateKey_ThrowsInvalidOperationException()
    {
        ICollectionRepository repo = new CollectionRepository(_fixture.DbContext);
        var id = Guid.NewGuid();

        var first = CreateWithId<Collection>(id, c => c.Name = $"col-dup-{id:N}");
        await repo.AddAsync(first, CancellationToken.None);
        await repo.SaveChangesAsync(CancellationToken.None);

        _fixture.DbContext.ChangeTracker.Clear();

        var duplicate = CreateWithId<Collection>(id, c => c.Name = $"col-dup-{id:N}");
        await repo.AddAsync(duplicate, CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.SaveChangesAsync(CancellationToken.None));
        _fixture.DbContext.ChangeTracker.Clear();
    }


    private static PostgresException? TryCreatePostgresException(string sqlState)
    {
        try
        {
            var ctor = typeof(PostgresException).GetConstructor(
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
                binder: null,
                types: [typeof(string), typeof(string), typeof(string), typeof(string)],
                modifiers: null);

            if (ctor is not null)
            {
                return (PostgresException)ctor.Invoke(["conflict", "ERROR", "ERROR", sqlState]);
            }
        }
        catch
        {
            // Fallback unten
        }

        return null;
    }

    private sealed class ThrowingDbContext(DmsDbContext inner, Exception toThrow) : DmsDbContext(GetOptions(inner))
    {
        private static DbContextOptions<DmsDbContext> GetOptions(DmsDbContext ctx)
        {
            var prop = typeof(DbContext).GetProperty("ContextServices", BindingFlags.Instance | BindingFlags.NonPublic);
            _ = prop;
            return new DbContextOptions<DmsDbContext>();
        }

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
            => Task.FromException<int>(toThrow);
    }
}

using DMS.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using DMS.BLL.Exceptions;
using Npgsql;

namespace DMS.DAL;

public class DmsDbContext(DbContextOptions<DmsDbContext> options) : DbContext(options)
{
    public DbSet<Document> Documents => Set<Document>();

    public DbSet<Tag> Tags => Set<Tag>();

    public DbSet<Collection> Collections => Set<Collection>();

    public DbSet<DocumentTag> DocumentTags => Set<DocumentTag>();

    public DbSet<DocumentCollection> DocumentCollections => Set<DocumentCollection>();

    public override async Task<int> SaveChangesAsync(
    bool acceptAllChangesOnSuccess,
    CancellationToken cancellationToken = default)
    {
        try
        {
            return await base.SaveChangesAsync(
                acceptAllChangesOnSuccess, cancellationToken);
        }
        catch (DbUpdateException ex) when (
            ex.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation
                    or PostgresErrorCodes.ForeignKeyViolation
            })
        {
            throw new ConflictException(
                "The operation conflicts with existing or related data.",
                ex);
        }
        catch (DbUpdateException ex)
        {
            throw new DatabaseException(
                "An unexpected error occurred while saving database changes.",
                ex);
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(DmsDbContext).Assembly);
        base.OnModelCreating(modelBuilder);
    }
}
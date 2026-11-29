using Document.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Document.Api.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Document.Api.Models.Document> Documents => Set<Document.Api.Models.Document>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Document.Api.Models.Document>(entity =>
        {
            entity.HasKey(d => d.Id);
            entity.Property(d => d.Title).IsRequired().HasMaxLength(200);
            entity.Property(d => d.Content).IsRequired();
            entity.Property(d => d.Creator).IsRequired().HasMaxLength(100);
            entity.Property(d => d.Approver).IsRequired().HasMaxLength(100);
            entity.Property(d => d.Status).HasConversion<string>().HasMaxLength(30);
        });
    }
}

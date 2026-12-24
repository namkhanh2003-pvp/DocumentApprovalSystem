using Document.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Document.Api.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Models.Document> Documents => Set<Models.Document>();
    public DbSet<DocumentHistory> DocumentHistories => Set<DocumentHistory>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Models.Document>(entity =>
        {
            entity.HasKey(d => d.Id);
            entity.Property(d => d.Title).IsRequired().HasMaxLength(200);
            entity.Property(d => d.Content).IsRequired();
            entity.Property(d => d.Creator).IsRequired().HasMaxLength(100);
            entity.Property(d => d.Approver).IsRequired().HasMaxLength(100);
            entity.Property(d => d.Status).HasConversion<string>().HasMaxLength(30);
        });

        modelBuilder.Entity<DocumentHistory>(entity =>
        {
            entity.HasKey(h => h.Id);
            entity.Property(h => h.Action).IsRequired().HasMaxLength(50);
            entity.Property(h => h.FromStatus).HasConversion<string?>().HasMaxLength(30);
            entity.Property(h => h.ToStatus).HasConversion<string>().HasMaxLength(30);
            entity.Property(h => h.Actor).IsRequired().HasMaxLength(100);
            entity.Property(h => h.CorrelationId).IsRequired().HasMaxLength(64);
            entity.HasOne(h => h.Document)
                .WithMany(d => d.Histories)
                .HasForeignKey(h => h.DocumentId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(h => h.DocumentId);
        });

        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.HasKey(o => o.Id);
            entity.Property(o => o.EventType).IsRequired().HasMaxLength(100);
            entity.Property(o => o.RoutingKey).IsRequired().HasMaxLength(100);
            entity.Property(o => o.Payload).IsRequired();
            entity.Property(o => o.CorrelationId).IsRequired().HasMaxLength(64);
            entity.HasIndex(o => o.ProcessedAtUtc);
        });
    }
}

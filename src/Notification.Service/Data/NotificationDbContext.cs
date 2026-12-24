using Microsoft.EntityFrameworkCore;
using Notification.Service.Models;

namespace Notification.Service.Data;

public class NotificationDbContext(DbContextOptions<NotificationDbContext> options) : DbContext(options)
{
    public DbSet<NotificationRecord> Notifications => Set<NotificationRecord>();
    public DbSet<ProcessedEvent> ProcessedEvents => Set<ProcessedEvent>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<NotificationRecord>(entity =>
        {
            entity.HasKey(n => n.Id);
            entity.Property(n => n.Recipient).IsRequired().HasMaxLength(100);
            entity.Property(n => n.Title).IsRequired().HasMaxLength(200);
            entity.Property(n => n.Message).IsRequired().HasMaxLength(1000);
            entity.Property(n => n.Status).HasConversion<string>().HasMaxLength(30);
            entity.Property(n => n.CorrelationId).IsRequired().HasMaxLength(64);
            entity.HasIndex(n => n.Recipient);
            entity.HasIndex(n => n.CreatedAtUtc);
        });

        modelBuilder.Entity<ProcessedEvent>(entity =>
        {
            entity.HasKey(p => p.EventId);
            entity.Property(p => p.EventType).IsRequired().HasMaxLength(100);
            entity.Property(p => p.CorrelationId).IsRequired().HasMaxLength(64);
        });
    }
}

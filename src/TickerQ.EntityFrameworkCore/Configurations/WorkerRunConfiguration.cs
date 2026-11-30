using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TickerQ.EntityFrameworkCore.Entities;

namespace TickerQ.EntityFrameworkCore.Configurations;

internal sealed class WorkerRunConfiguration(string schema) : IEntityTypeConfiguration<WorkerRunEntity>
{
    public void Configure(EntityTypeBuilder<WorkerRunEntity> builder)
    {
        builder.ToTable("TickerQWorkerRuns", schema);
        builder.HasKey(x => new { x.ApplicationNamespaceKey, x.Key });
        builder.Property(x => x.ApplicationNamespaceKey).HasMaxLength(80);
        builder.Property(x => x.Key).HasMaxLength(96);
        builder.Property(x => x.StateJson).IsRequired();
    }
}

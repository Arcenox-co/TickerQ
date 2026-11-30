using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TickerQ.EntityFrameworkCore.Entities;

namespace TickerQ.EntityFrameworkCore.Configurations;

/// <summary>
/// The scripts table. <c>StateJson</c> holds a script's draft, published source, and version history, or a library's
/// source, so it has no length limit; on Oracle <see cref="TickerProviderModelConventions"/> makes it an NCLOB.
/// </summary>
public sealed class TickerQScriptConfigurations(string schema = Constants.DefaultSchema)
    : IEntityTypeConfiguration<TickerQScriptEntity>
{
    public void Configure(EntityTypeBuilder<TickerQScriptEntity> builder)
    {
        builder.HasKey(x => new { x.ApplicationNamespaceKey, x.Id });
        builder.Property(x => x.ApplicationNamespaceKey).HasMaxLength(80).IsRequired();
        builder.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Name).HasMaxLength(200).IsRequired();
        builder.Property(x => x.StateJson).IsRequired();
        builder.HasIndex(x => new { x.ApplicationNamespaceKey, x.Kind, x.Name })
            .HasDatabaseName("IX_TickerQScripts_Kind_Name");
        builder.ToTable("TickerQScripts", schema);
    }
}

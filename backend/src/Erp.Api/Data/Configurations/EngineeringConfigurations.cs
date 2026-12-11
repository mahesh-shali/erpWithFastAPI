using Erp.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Erp.Api.Data.Configurations;

public sealed class MaterialConfiguration : IEntityTypeConfiguration<Material>
{
    public void Configure(EntityTypeBuilder<Material> e)
    {
        e.ToTable("materials", t => t.HasCheckConstraint("ck_materials_density", "density IS NULL OR density > 0"));
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Code).HasMaxLength(30);
        e.Property(x => x.Name).HasMaxLength(100);
        e.Property(x => x.Specification).HasMaxLength(100);
        e.Property(x => x.Density).HasPrecision(8, 4);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.OrganizationId, x.Code }).IsUnique().HasDatabaseName("ux_materials_org_code");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class ManufacturingProcessConfiguration : IEntityTypeConfiguration<ManufacturingProcess>
{
    public void Configure(EntityTypeBuilder<ManufacturingProcess> e)
    {
        e.ToTable("processes", t =>
        {
            t.HasCheckConstraint("ck_processes_kind", "kind IN ('In-house', 'Subcontract')");
            t.HasCheckConstraint("ck_processes_hourly_rate", "hourly_rate >= 0");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Code).HasMaxLength(20);
        e.Property(x => x.Name).HasMaxLength(100);
        e.Property(x => x.Kind).HasMaxLength(20);
        e.Property(x => x.HourlyRate).HasPrecision(12, 2);
        e.Property(x => x.Description).HasMaxLength(300);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.OrganizationId, x.Code }).IsUnique().HasDatabaseName("ux_processes_org_code");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}

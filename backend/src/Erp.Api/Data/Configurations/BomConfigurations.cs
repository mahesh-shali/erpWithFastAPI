using Erp.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Erp.Api.Data.Configurations;

public sealed class BomConfiguration : IEntityTypeConfiguration<Bom>
{
    public void Configure(EntityTypeBuilder<Bom> e)
    {
        e.ToTable("boms", t =>
        {
            t.HasCheckConstraint("ck_boms_status", "status IN ('Draft', 'Active', 'Obsolete')");
            t.HasCheckConstraint("ck_boms_output_quantity", "output_quantity > 0");
            t.HasCheckConstraint("ck_boms_revision", "revision > 0");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Status).HasMaxLength(20);
        e.Property(x => x.OutputQuantity).HasPrecision(12, 4);
        e.Property(x => x.Remarks).HasMaxLength(500);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.OrganizationId, x.ProductId, x.Revision }).IsUnique().HasDatabaseName("ux_boms_org_product_revision");
        // At most one active revision per item (and the activation race ends in a unique violation, not two active BOMs).
        e.HasIndex(x => x.ProductId).IsUnique().HasFilter("status = 'Active'").HasDatabaseName("ux_boms_active_product");
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.BomId).OnDelete(DeleteBehavior.Cascade);
        e.HasMany(x => x.Operations).WithOne().HasForeignKey(x => x.BomId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class BomLineConfiguration : IEntityTypeConfiguration<BomLine>
{
    public void Configure(EntityTypeBuilder<BomLine> e)
    {
        e.ToTable("bom_lines", t =>
        {
            t.HasCheckConstraint("ck_bom_lines_quantity", "quantity > 0");
            t.HasCheckConstraint("ck_bom_lines_scrap", "scrap_percent >= 0 AND scrap_percent < 100");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Quantity).HasPrecision(12, 4);
        e.Property(x => x.ScrapPercent).HasPrecision(5, 2);
        e.Property(x => x.Remarks).HasMaxLength(200);
        e.HasIndex(x => new { x.BomId, x.ProductId }).IsUnique().HasDatabaseName("ux_bom_lines_bom_product");
        e.HasIndex(x => x.ProductId).HasDatabaseName("ix_bom_lines_product");
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class BomOperationConfiguration : IEntityTypeConfiguration<BomOperation>
{
    public void Configure(EntityTypeBuilder<BomOperation> e)
    {
        e.ToTable("bom_operations", t =>
        {
            t.HasCheckConstraint("ck_bom_operations_sequence", "sequence > 0");
            t.HasCheckConstraint("ck_bom_operations_minutes", "setup_minutes >= 0 AND cycle_minutes >= 0");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.SetupMinutes).HasPrecision(8, 2);
        e.Property(x => x.CycleMinutes).HasPrecision(8, 2);
        e.Property(x => x.Remarks).HasMaxLength(200);
        e.HasIndex(x => new { x.BomId, x.Sequence }).IsUnique().HasDatabaseName("ux_bom_operations_bom_sequence");
        e.HasIndex(x => x.ProcessId).HasDatabaseName("ix_bom_operations_process");
        e.HasOne(x => x.Process).WithMany().HasForeignKey(x => x.ProcessId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}

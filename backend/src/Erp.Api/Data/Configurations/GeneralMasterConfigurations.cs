using Erp.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Erp.Api.Data.Configurations;

public sealed class MachineConfiguration : IEntityTypeConfiguration<Machine>
{
    public void Configure(EntityTypeBuilder<Machine> e)
    {
        e.ToTable("machines");
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Code).HasMaxLength(30);
        e.Property(x => x.Name).HasMaxLength(100);
        e.Property(x => x.Make).HasMaxLength(100);
        e.Property(x => x.Model).HasMaxLength(100);
        e.Property(x => x.SerialNo).HasMaxLength(100);
        e.Property(x => x.Location).HasMaxLength(100);
        e.Property(x => x.Capacity).HasMaxLength(100);
        e.Property(x => x.Remarks).HasMaxLength(500);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.OrganizationId, x.Code }).IsUnique().HasDatabaseName("ux_machines_org_code");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Process).WithMany().HasForeignKey(x => x.ProcessId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class RejectionReasonConfiguration : IEntityTypeConfiguration<RejectionReason>
{
    public void Configure(EntityTypeBuilder<RejectionReason> e)
    {
        e.ToTable("rejection_reasons");
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Name).HasMaxLength(200);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.OrganizationId, x.Name }).IsUnique().HasDatabaseName("ux_rejection_reasons_org_name");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class StandardTermConfiguration : IEntityTypeConfiguration<StandardTerm>
{
    public void Configure(EntityTypeBuilder<StandardTerm> e)
    {
        e.ToTable("standard_terms", t => t.HasCheckConstraint("ck_standard_terms_kind", "kind IN ('Payment', 'Delivery')"));
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Kind).HasMaxLength(20);
        e.Property(x => x.Text).HasMaxLength(200);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.OrganizationId, x.Kind, x.Text }).IsUnique().HasDatabaseName("ux_standard_terms_org_kind_text");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}

using Erp.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Erp.Api.Data.Configurations;

// IsActive has no EF default on purpose (EF would skip an explicit false on insert; see products.is_active).

public sealed class ItemCategoryConfiguration : IEntityTypeConfiguration<ItemCategory>
{
    public void Configure(EntityTypeBuilder<ItemCategory> e)
    {
        e.ToTable("item_categories");
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Name).HasMaxLength(100);
        e.Property(x => x.Description).HasMaxLength(300);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.OrganizationId, x.Name }).IsUnique().HasDatabaseName("ux_item_categories_org_name");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class HsnCodeConfiguration : IEntityTypeConfiguration<HsnCode>
{
    public void Configure(EntityTypeBuilder<HsnCode> e)
    {
        e.ToTable("hsn_codes", t =>
        {
            t.HasCheckConstraint("ck_hsn_codes_code", $"code ~ '{HsnCode.Pattern}'");
            t.HasCheckConstraint("ck_hsn_codes_kind", "kind IN ('HSN', 'SAC')");
            t.HasCheckConstraint("ck_hsn_codes_tax_rate", "tax_rate >= 0 AND tax_rate <= 100");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Code).HasMaxLength(8);
        e.Property(x => x.Kind).HasMaxLength(3);
        e.Property(x => x.Description).HasMaxLength(300);
        e.Property(x => x.TaxRate).HasPrecision(5, 2);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.OrganizationId, x.Code }).IsUnique().HasDatabaseName("ux_hsn_codes_org_code");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}

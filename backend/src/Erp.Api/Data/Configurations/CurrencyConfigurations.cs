using Erp.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Erp.Api.Data.Configurations;

public sealed class CurrencyConfiguration : IEntityTypeConfiguration<Currency>
{
    public void Configure(EntityTypeBuilder<Currency> e)
    {
        e.ToTable("currencies", t => t.HasCheckConstraint("ck_currencies_code", "code ~ '^[A-Z]{3}$' AND code <> 'INR'"));
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Code).HasMaxLength(3);
        e.Property(x => x.Name).HasMaxLength(60);
        e.Property(x => x.Symbol).HasMaxLength(5);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.OrganizationId, x.Code }).IsUnique().HasDatabaseName("ux_currencies_org_code");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasMany(x => x.Rates).WithOne().HasForeignKey(x => x.CurrencyId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class CurrencyRateConfiguration : IEntityTypeConfiguration<CurrencyRate>
{
    public void Configure(EntityTypeBuilder<CurrencyRate> e)
    {
        e.ToTable("currency_rates", t => t.HasCheckConstraint("ck_currency_rates_rate", "rate > 0"));
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Rate).HasPrecision(12, 4);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.CurrencyId, x.RateDate }).IsUnique().HasDatabaseName("ux_currency_rates_currency_date");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}

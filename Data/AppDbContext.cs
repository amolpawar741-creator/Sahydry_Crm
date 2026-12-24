using Microsoft.EntityFrameworkCore;
using ShaydreCrm.Api.Models;
using System.Reflection.Emit;
namespace ShaydreCrm.Api.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> o) : base(o) { }
    public DbSet<LoginNames> LoginNames => Set<LoginNames>();
    public DbSet<Agent> Agents => Set<Agent>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<CustomerRequirements> Requirements => Set<CustomerRequirements>();
    public DbSet<MidcLocation> MidcLocations => Set<MidcLocation>();
    public DbSet<Plot> Plots => Set<Plot>();
    public DbSet<FollowUp> FollowUps => Set<FollowUp>();
    public DbSet<Quotations> Quotations => Set<Quotations>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<DocumentFile> Documents => Set<DocumentFile>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<Districts> districts => Set<Districts>();
    public DbSet<IndustryArea> IndustryAreas => Set<IndustryArea>();
    public DbSet<MouLink> MouLinks => Set<MouLink>();
    public DbSet<MidcPlotRecords> MidcPlotRecords { get; set; }

    public DbSet<RegionalOffice> RegionalOffices => Set<RegionalOffice>();
    public DbSet<MidcAreaDetail> MidcAreaDetails => Set<MidcAreaDetail>();


    protected override void ConfigureConventions(ModelConfigurationBuilder c) =>
        c.Properties<decimal>().HavePrecision(14, 2);

    protected override void OnModelCreating(ModelBuilder b)
    {
        // Columns computed by SQL Server (see database/01_schema.sql) - EF must never write them.
        b.Entity<Agent>().Property(x => x.AgentCode).HasComputedColumnSql("''", stored: true);
        b.Entity<Customer>().Property(x => x.CustomerCode).HasComputedColumnSql("''", stored: true);
        var q = b.Entity<Quotations>();
        q.Property(x => x.QuotationNo).HasComputedColumnSql("''", stored: true);
        q.Property(x => x.PlotValue).HasComputedColumnSql("0", stored: true);
        q.Property(x => x.ConsultancyFee).HasComputedColumnSql("0", stored: true);
        q.Property(x => x.GstAmount).HasComputedColumnSql("0", stored: true);
        q.Property(x => x.GrandTotal).HasComputedColumnSql("0", stored: true);

        b.Entity<Customer>().Property(x => x.EnquiryDate).HasColumnType("date");
        b.Entity<Customer>().Property(x => x.NextFollowUpDate).HasColumnType("date");
        b.Entity<FollowUp>().Property(x => x.NextFollowUpDate).HasColumnType("date");
        b.Entity<Quotations>().Property(x => x.QuotationDate).HasColumnType("date");
        b.Entity<Quotations>().Property(x => x.ValidUntil).HasColumnType("date");
        b.Entity<Payment>().Property(x => x.PaymentDate).HasColumnType("date");
        b.Entity<Agent>().Property(x => x.JoinDate).HasColumnType("date");
        b.Entity<Plot>().Property(x => x.Category).HasMaxLength(20);

        b.Entity<Customer>()
    .HasOne(c => c.MidcPlotRecord)
    .WithMany()
    .HasForeignKey(c => c.MidcPlotRecordId)
    .OnDelete(DeleteBehavior.SetNull);

        b.Entity<LoginNames>().HasIndex(x => x.Username).IsUnique();
        b.Entity<Customer>().HasMany(c => c.Requirements).WithOne().HasForeignKey(r => r.CustomerId);
        b.Entity<Customer>().HasMany(c => c.FollowUps).WithOne(f => f.Customer).HasForeignKey(f => f.CustomerId);
        b.Entity<Quotations>().HasMany(x => x.Payments).WithOne().HasForeignKey(p => p.QuotationId);
        b.Entity<AuditLog>().ToTable("AuditLogs");
        b.Entity<DocumentFile>().ToTable("Documents");
        b.Entity<CustomerRequirements>().ToTable("CustomerRequirements");
        b.Entity<Customer>().HasQueryFilter(c => c.IsActive);
        b.Entity<Customer>()
    .HasOne(c => c.MidcLocation)
    .WithMany()
    .HasForeignKey(c => c.MidcLocationId)
    .OnDelete(DeleteBehavior.SetNull);
    }
}

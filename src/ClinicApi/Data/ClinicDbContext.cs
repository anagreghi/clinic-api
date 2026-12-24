using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;

namespace ClinicApi.Data;

public sealed class ClinicDbContext(DbContextOptions<ClinicDbContext> options) : DbContext(options)
{
    public DbSet<Service> Services => Set<Service>();
    public DbSet<Professional> Professionals => Set<Professional>();
    public DbSet<TimeOff> TimeOff => Set<TimeOff>();
    public DbSet<Appointment> Appointments => Set<Appointment>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Service>(e =>
        {
            e.Property(s => s.Id).HasMaxLength(30);
            e.Property(s => s.Name).HasMaxLength(80);
            e.Property(s => s.Description).HasMaxLength(300);
            e.Property(s => s.Price).HasPrecision(10, 2);
        });

        model.Entity<Professional>(e =>
        {
            e.Property(p => p.Id).HasMaxLength(30);
            e.Property(p => p.Name).HasMaxLength(100);
            e.HasMany(p => p.WorkingHours).WithOne().HasForeignKey(w => w.ProfessionalId);
            e.HasMany(p => p.Services).WithOne().HasForeignKey(ps => ps.ProfessionalId);
        });

        model.Entity<ProfessionalService>(e =>
        {
            e.HasKey(ps => new { ps.ProfessionalId, ps.ServiceId });
            e.HasOne<Service>().WithMany().HasForeignKey(ps => ps.ServiceId);
        });

        model.Entity<TimeOff>(e =>
        {
            e.ToTable("TimeOff");
            e.HasOne<Professional>().WithMany().HasForeignKey(t => t.ProfessionalId);
            e.HasIndex(t => new { t.ProfessionalId, t.To });
        });

        model.Entity<Appointment>(e =>
        {
            e.Property(a => a.Protocol).HasMaxLength(20);
            e.HasIndex(a => a.Protocol).IsUnique();
            e.Property(a => a.Mode).HasConversion<string>().HasMaxLength(20);
            e.Property(a => a.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(a => a.PatientName).HasMaxLength(100);
            e.Property(a => a.Email).HasMaxLength(200);
            e.Property(a => a.Phone).HasMaxLength(20);
            e.Property(a => a.Message).HasMaxLength(500);

            // last line of defence against double booking: a professional can't have two
            // confirmed sessions starting at the same time
            e.HasIndex(a => new { a.ProfessionalId, a.Start })
                .IsUnique()
                .HasFilter("\"Status\" = 'Confirmed'");
        });

        Seed.Apply(model);
    }
}

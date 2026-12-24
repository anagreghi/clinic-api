using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;

namespace ClinicApi.Data;

/// <summary>Initial data for the fictional Acolher clinic (the same as the Blazor website).</summary>
internal static class Seed
{
    public static void Apply(ModelBuilder model)
    {
        model.Entity<Service>().HasData(
            new Service
            {
                Id = "individual", SortOrder = 1, Name = "Individual therapy", DurationMinutes = 50, Price = 180m, AllowsOnline = true,
                Description = "A safe space to talk about anxiety, self-esteem, grief, relationships and times of change.",
            },
            new Service
            {
                Id = "couples", SortOrder = 2, Name = "Couples therapy", DurationMinutes = 80, Price = 260m, AllowsOnline = true,
                Description = "Helps couples communicate better, handle conflict and rebuild their agreements.",
            },
            new Service
            {
                Id = "child", SortOrder = 3, Name = "Child psychology", DurationMinutes = 50, Price = 190m, AllowsOnline = false,
                Description = "Play-based sessions for children aged 4 to 12, with ongoing guidance for parents and caregivers.",
            },
            new Service
            {
                Id = "assessment", SortOrder = 4, Name = "Psychological assessment", DurationMinutes = 90, Price = 320m, AllowsOnline = false,
                Description = "Initial interview of the assessment process, with standardised tests and a written report at the end.",
            });

        model.Entity<Professional>().HasData(
            new Professional
            {
                Id = "marina", Name = "Marina Costa", License = "CRP 08/00001", Approach = "Cognitive Behavioural Therapy",
                Bio = "Works with adults and couples, mainly on anxiety, stress and relationships.",
            },
            new Professional
            {
                Id = "rafael", Name = "Rafael Lima", License = "CRP 08/00002", Approach = "Psychoanalysis",
                Bio = "Works with adults and teenagers on self-knowledge, grief and identity issues.",
            },
            new Professional
            {
                Id = "beatriz", Name = "Beatriz Nogueira", License = "CRP 08/00003",
                Approach = "Child Psychology and Behaviour Analysis",
                Bio = "Works with children and guides families on development, school and behaviour.",
            });

        model.Entity<ProfessionalService>().HasData(
            new ProfessionalService { ProfessionalId = "marina", ServiceId = "individual" },
            new ProfessionalService { ProfessionalId = "marina", ServiceId = "couples" },
            new ProfessionalService { ProfessionalId = "rafael", ServiceId = "individual" },
            new ProfessionalService { ProfessionalId = "rafael", ServiceId = "assessment" },
            new ProfessionalService { ProfessionalId = "beatriz", ServiceId = "child" },
            new ProfessionalService { ProfessionalId = "beatriz", ServiceId = "assessment" },
            new ProfessionalService { ProfessionalId = "beatriz", ServiceId = "individual" });

        var id = 0;
        WorkingHours H(string professional, DayOfWeek day, int from, int to) => new()
        {
            Id = ++id, ProfessionalId = professional, Day = day, Start = new TimeOnly(from, 0), End = new TimeOnly(to, 0),
        };

        model.Entity<WorkingHours>().HasData(
            H("marina", DayOfWeek.Monday, 8, 12),
            H("marina", DayOfWeek.Wednesday, 8, 12),
            H("marina", DayOfWeek.Friday, 8, 12),
            H("marina", DayOfWeek.Monday, 14, 18),
            H("marina", DayOfWeek.Wednesday, 14, 18),
            H("rafael", DayOfWeek.Tuesday, 13, 20),
            H("rafael", DayOfWeek.Thursday, 13, 20),
            H("rafael", DayOfWeek.Saturday, 8, 12),
            H("beatriz", DayOfWeek.Monday, 8, 12),
            H("beatriz", DayOfWeek.Tuesday, 8, 12),
            H("beatriz", DayOfWeek.Thursday, 8, 12),
            H("beatriz", DayOfWeek.Friday, 14, 19));
    }
}

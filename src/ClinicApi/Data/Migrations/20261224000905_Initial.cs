using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace ClinicApi.Data.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Professionals",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    License = table.Column<string>(type: "TEXT", nullable: false),
                    Approach = table.Column<string>(type: "TEXT", nullable: false),
                    Bio = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Professionals", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Services",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    DurationMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    Price = table.Column<decimal>(type: "TEXT", precision: 10, scale: 2, nullable: false),
                    AllowsOnline = table.Column<bool>(type: "INTEGER", nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Services", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TimeOff",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ProfessionalId = table.Column<string>(type: "TEXT", nullable: false),
                    From = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    To = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    StartTime = table.Column<TimeOnly>(type: "TEXT", nullable: true),
                    EndTime = table.Column<TimeOnly>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TimeOff", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TimeOff_Professionals_ProfessionalId",
                        column: x => x.ProfessionalId,
                        principalTable: "Professionals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkingHours",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ProfessionalId = table.Column<string>(type: "TEXT", nullable: false),
                    Day = table.Column<int>(type: "INTEGER", nullable: false),
                    Start = table.Column<TimeOnly>(type: "TEXT", nullable: false),
                    End = table.Column<TimeOnly>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkingHours", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkingHours_Professionals_ProfessionalId",
                        column: x => x.ProfessionalId,
                        principalTable: "Professionals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Appointments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Protocol = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    ServiceId = table.Column<string>(type: "TEXT", nullable: false),
                    ProfessionalId = table.Column<string>(type: "TEXT", nullable: false),
                    Start = table.Column<DateTime>(type: "TEXT", nullable: false),
                    End = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Mode = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    PatientName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Email = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Phone = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Message = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    AccessCodeHash = table.Column<byte[]>(type: "BLOB", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CancelledAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Appointments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Appointments_Professionals_ProfessionalId",
                        column: x => x.ProfessionalId,
                        principalTable: "Professionals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Appointments_Services_ServiceId",
                        column: x => x.ServiceId,
                        principalTable: "Services",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProfessionalService",
                columns: table => new
                {
                    ProfessionalId = table.Column<string>(type: "TEXT", nullable: false),
                    ServiceId = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProfessionalService", x => new { x.ProfessionalId, x.ServiceId });
                    table.ForeignKey(
                        name: "FK_ProfessionalService_Professionals_ProfessionalId",
                        column: x => x.ProfessionalId,
                        principalTable: "Professionals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ProfessionalService_Services_ServiceId",
                        column: x => x.ServiceId,
                        principalTable: "Services",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "Professionals",
                columns: new[] { "Id", "Approach", "Bio", "License", "Name" },
                values: new object[,]
                {
                    { "beatriz", "Child Psychology and Behaviour Analysis", "Works with children and guides families on development, school and behaviour.", "CRP 08/00003", "Beatriz Nogueira" },
                    { "marina", "Cognitive Behavioural Therapy", "Works with adults and couples, mainly on anxiety, stress and relationships.", "CRP 08/00001", "Marina Costa" },
                    { "rafael", "Psychoanalysis", "Works with adults and teenagers on self-knowledge, grief and identity issues.", "CRP 08/00002", "Rafael Lima" }
                });

            migrationBuilder.InsertData(
                table: "Services",
                columns: new[] { "Id", "AllowsOnline", "Description", "DurationMinutes", "Name", "Price", "SortOrder" },
                values: new object[,]
                {
                    { "assessment", false, "Initial interview of the assessment process, with standardised tests and a written report at the end.", 90, "Psychological assessment", 320m, 4 },
                    { "child", false, "Play-based sessions for children aged 4 to 12, with ongoing guidance for parents and caregivers.", 50, "Child psychology", 190m, 3 },
                    { "couples", true, "Helps couples communicate better, handle conflict and rebuild their agreements.", 80, "Couples therapy", 260m, 2 },
                    { "individual", true, "A safe space to talk about anxiety, self-esteem, grief, relationships and times of change.", 50, "Individual therapy", 180m, 1 }
                });

            migrationBuilder.InsertData(
                table: "ProfessionalService",
                columns: new[] { "ProfessionalId", "ServiceId" },
                values: new object[,]
                {
                    { "beatriz", "assessment" },
                    { "beatriz", "child" },
                    { "beatriz", "individual" },
                    { "marina", "couples" },
                    { "marina", "individual" },
                    { "rafael", "assessment" },
                    { "rafael", "individual" }
                });

            migrationBuilder.InsertData(
                table: "WorkingHours",
                columns: new[] { "Id", "Day", "End", "ProfessionalId", "Start" },
                values: new object[,]
                {
                    { 1, 1, new TimeOnly(12, 0, 0), "marina", new TimeOnly(8, 0, 0) },
                    { 2, 3, new TimeOnly(12, 0, 0), "marina", new TimeOnly(8, 0, 0) },
                    { 3, 5, new TimeOnly(12, 0, 0), "marina", new TimeOnly(8, 0, 0) },
                    { 4, 1, new TimeOnly(18, 0, 0), "marina", new TimeOnly(14, 0, 0) },
                    { 5, 3, new TimeOnly(18, 0, 0), "marina", new TimeOnly(14, 0, 0) },
                    { 6, 2, new TimeOnly(20, 0, 0), "rafael", new TimeOnly(13, 0, 0) },
                    { 7, 4, new TimeOnly(20, 0, 0), "rafael", new TimeOnly(13, 0, 0) },
                    { 8, 6, new TimeOnly(12, 0, 0), "rafael", new TimeOnly(8, 0, 0) },
                    { 9, 1, new TimeOnly(12, 0, 0), "beatriz", new TimeOnly(8, 0, 0) },
                    { 10, 2, new TimeOnly(12, 0, 0), "beatriz", new TimeOnly(8, 0, 0) },
                    { 11, 4, new TimeOnly(12, 0, 0), "beatriz", new TimeOnly(8, 0, 0) },
                    { 12, 5, new TimeOnly(19, 0, 0), "beatriz", new TimeOnly(14, 0, 0) }
                });

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_ProfessionalId_Start",
                table: "Appointments",
                columns: new[] { "ProfessionalId", "Start" },
                unique: true,
                filter: "\"Status\" = 'Confirmed'");

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_Protocol",
                table: "Appointments",
                column: "Protocol",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_ServiceId",
                table: "Appointments",
                column: "ServiceId");

            migrationBuilder.CreateIndex(
                name: "IX_ProfessionalService_ServiceId",
                table: "ProfessionalService",
                column: "ServiceId");

            migrationBuilder.CreateIndex(
                name: "IX_TimeOff_ProfessionalId_To",
                table: "TimeOff",
                columns: new[] { "ProfessionalId", "To" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkingHours_ProfessionalId",
                table: "WorkingHours",
                column: "ProfessionalId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Appointments");

            migrationBuilder.DropTable(
                name: "ProfessionalService");

            migrationBuilder.DropTable(
                name: "TimeOff");

            migrationBuilder.DropTable(
                name: "WorkingHours");

            migrationBuilder.DropTable(
                name: "Services");

            migrationBuilder.DropTable(
                name: "Professionals");
        }
    }
}

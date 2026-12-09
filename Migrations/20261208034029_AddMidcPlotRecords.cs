using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShaydreCrm.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddMidcPlotRecords : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "MidcPlotRecords",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    RegionalOffice = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    District = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    IndustrialArea = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    PlotNumber = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    IaCode = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    PropertyId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    GisUrl = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    LastSyncedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MidcPlotRecords", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MidcPlotRecords_IaCode",
                table: "MidcPlotRecords",
                column: "IaCode");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MidcPlotRecords");
        }
    }
}

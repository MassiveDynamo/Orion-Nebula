using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class AddFSSSignalDiscovered : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FSSSignalDiscovered",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Timestamp = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Event = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    SystemAddress = table.Column<long>(type: "bigint", nullable: true),
                    SignalName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    SignalName_Localised = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    SignalType = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FSSSignalDiscovered", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FSSSignalDiscovered_SystemAddress",
                table: "FSSSignalDiscovered",
                column: "SystemAddress");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FSSSignalDiscovered");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace SamosControl.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ContractsModernization : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LegalRepresentative",
                table: "Customers",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LegalRepresentativeDocument",
                table: "Customers",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StyleKey",
                table: "ContractTemplates",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Version",
                table: "ContractTemplates",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<DateTime>(
                name: "CancelledAt",
                table: "Contracts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Establishments",
                table: "Contracts",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "GraceEnd",
                table: "Contracts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "GraceStart",
                table: "Contracts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OriginalPdfHash",
                table: "Contracts",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OriginalPdfPath",
                table: "Contracts",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PreviousContractId",
                table: "Contracts",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Revision",
                table: "Contracts",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "ServicesDescription",
                table: "Contracts",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SnapshotJson",
                table: "Contracts",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceBody",
                table: "Contracts",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SpecialConditions",
                table: "Contracts",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StyleKey",
                table: "Contracts",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TemplateVersion",
                table: "Contracts",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ContractTemplateVersions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TemplateId = table.Column<int>(type: "integer", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    Body = table.Column<string>(type: "text", nullable: false),
                    StyleKey = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    ChangedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Note = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    ChangedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContractTemplateVersions", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ContractTemplateVersions_TemplateId_Version",
                table: "ContractTemplateVersions",
                columns: new[] { "TemplateId", "Version" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ContractTemplateVersions");

            migrationBuilder.DropColumn(
                name: "LegalRepresentative",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "LegalRepresentativeDocument",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "StyleKey",
                table: "ContractTemplates");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "ContractTemplates");

            migrationBuilder.DropColumn(
                name: "CancelledAt",
                table: "Contracts");

            migrationBuilder.DropColumn(
                name: "Establishments",
                table: "Contracts");

            migrationBuilder.DropColumn(
                name: "GraceEnd",
                table: "Contracts");

            migrationBuilder.DropColumn(
                name: "GraceStart",
                table: "Contracts");

            migrationBuilder.DropColumn(
                name: "OriginalPdfHash",
                table: "Contracts");

            migrationBuilder.DropColumn(
                name: "OriginalPdfPath",
                table: "Contracts");

            migrationBuilder.DropColumn(
                name: "PreviousContractId",
                table: "Contracts");

            migrationBuilder.DropColumn(
                name: "Revision",
                table: "Contracts");

            migrationBuilder.DropColumn(
                name: "ServicesDescription",
                table: "Contracts");

            migrationBuilder.DropColumn(
                name: "SnapshotJson",
                table: "Contracts");

            migrationBuilder.DropColumn(
                name: "SourceBody",
                table: "Contracts");

            migrationBuilder.DropColumn(
                name: "SpecialConditions",
                table: "Contracts");

            migrationBuilder.DropColumn(
                name: "StyleKey",
                table: "Contracts");

            migrationBuilder.DropColumn(
                name: "TemplateVersion",
                table: "Contracts");
        }
    }
}

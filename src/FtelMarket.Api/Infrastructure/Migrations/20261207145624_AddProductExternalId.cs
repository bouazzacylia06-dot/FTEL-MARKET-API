using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FtelMarket.Api.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddProductExternalId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "external_id",
                table: "products",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "reference",
                table: "products",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_products_external_id",
                table: "products",
                column: "external_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_products_external_id",
                table: "products");

            migrationBuilder.DropColumn(
                name: "external_id",
                table: "products");

            migrationBuilder.DropColumn(
                name: "reference",
                table: "products");
        }
    }
}

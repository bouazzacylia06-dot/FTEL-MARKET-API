using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace FtelMarket.Api.Infrastructure.Migrations
{
    /// <summary>
    /// Modèle du TP 3 : vendeurs (<c>sellers</c>), avis (<c>reviews</c>) et nom
    /// complet calculé des clients.
    /// </summary>
    /// <remarks>
    /// Migration retouchée à la main. EF Core proposait de supprimer la table
    /// <c>users</c> puis de créer <c>sellers</c> : les vendeurs existants auraient
    /// été perdus, et la nouvelle clé étrangère aurait échoué sur les produits
    /// existants. Ici, <c>users</c> est renommée en <c>sellers</c> : les identifiants
    /// sont conservés et les produits gardent leur vendeur.
    /// </remarks>
    public partial class AddPerformanceModel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 1. users devient sellers, en conservant les lignes.
            migrationBuilder.DropForeignKey(
                name: "fk_products_users_seller_id",
                table: "products");

            // Deux sociétés peuvent porter le même nom : plus d'unicité.
            migrationBuilder.DropIndex(
                name: "ix_users_user_name",
                table: "users");

            migrationBuilder.DropPrimaryKey(
                name: "pk_users",
                table: "users");

            migrationBuilder.RenameTable(
                name: "users",
                newName: "sellers");

            migrationBuilder.AddPrimaryKey(
                name: "pk_sellers",
                table: "sellers",
                column: "id");

            migrationBuilder.RenameColumn(
                name: "user_name",
                table: "sellers",
                newName: "company_name");

            migrationBuilder.AlterColumn<string>(
                name: "company_name",
                table: "sellers",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(50)",
                oldMaxLength: 50);

            migrationBuilder.DropColumn(
                name: "created_at",
                table: "sellers");

            // Les vendeurs existants (« demo », « flaky ») reçoivent un pays ; la
            // valeur par défaut est ensuite retirée : c'est l'API qui la fournit.
            migrationBuilder.AddColumn<string>(
                name: "country",
                table: "sellers",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "France");

            migrationBuilder.Sql("ALTER TABLE sellers ALTER COLUMN country DROP DEFAULT;");

            // 2. Le vendeur d'un produit devient facultatif (SellerId int?).
            migrationBuilder.AlterColumn<int>(
                name: "seller_id",
                table: "products",
                type: "integer",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AddForeignKey(
                name: "fk_products_sellers_seller_id",
                table: "products",
                column: "seller_id",
                principalTable: "sellers",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            // 3. Nom complet calculé par PostgreSQL.
            migrationBuilder.AddColumn<string>(
                name: "full_name",
                table: "customers",
                type: "character varying(201)",
                maxLength: 201,
                nullable: false,
                computedColumnSql: "first_name || ' ' || last_name",
                stored: true);

            // 4. Avis sur les produits.
            migrationBuilder.CreateTable(
                name: "reviews",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    rating = table.Column<int>(type: "integer", nullable: false),
                    comment = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    product_id = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reviews", x => x.id);
                    table.CheckConstraint("ck_reviews_rating_range", "rating BETWEEN 1 AND 5");
                    table.ForeignKey(
                        name: "fk_reviews_products_product_id",
                        column: x => x.product_id,
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_reviews_product_id",
                table: "reviews",
                column: "product_id");
        }

        /// <inheritdoc />
        /// <remarks>
        /// Échoue si des produits n'ont pas de vendeur ou si un nom de vendeur
        /// dépasse 50 caractères ou existe en double : la base ne peut alors pas
        /// revenir au modèle des TP 1 et 2 sans perte de données.
        /// </remarks>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "reviews");

            migrationBuilder.DropColumn(
                name: "full_name",
                table: "customers");

            migrationBuilder.DropForeignKey(
                name: "fk_products_sellers_seller_id",
                table: "products");

            migrationBuilder.AlterColumn<int>(
                name: "seller_id",
                table: "products",
                type: "integer",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);

            migrationBuilder.DropColumn(
                name: "country",
                table: "sellers");

            migrationBuilder.AddColumn<DateTime>(
                name: "created_at",
                table: "sellers",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "now()");

            migrationBuilder.Sql("ALTER TABLE sellers ALTER COLUMN created_at DROP DEFAULT;");

            migrationBuilder.AlterColumn<string>(
                name: "company_name",
                table: "sellers",
                type: "character varying(50)",
                maxLength: 50,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200);

            migrationBuilder.RenameColumn(
                name: "company_name",
                table: "sellers",
                newName: "user_name");

            migrationBuilder.DropPrimaryKey(
                name: "pk_sellers",
                table: "sellers");

            migrationBuilder.RenameTable(
                name: "sellers",
                newName: "users");

            migrationBuilder.AddPrimaryKey(
                name: "pk_users",
                table: "users",
                column: "id");

            migrationBuilder.CreateIndex(
                name: "ix_users_user_name",
                table: "users",
                column: "user_name",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_products_users_seller_id",
                table: "products",
                column: "seller_id",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}

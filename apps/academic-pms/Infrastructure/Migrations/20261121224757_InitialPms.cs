using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace AcademicPms.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InitialPms : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "channels",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:IdentitySequenceOptions", "'1000', '1', '', '', 'False', '1'")
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_channels", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "properties",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    price = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    source_listing_id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    room_type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    neighbourhood = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    latitude = table.Column<decimal>(type: "numeric(18,15)", precision: 18, scale: 15, nullable: true),
                    longitude = table.Column<decimal>(type: "numeric(18,15)", precision: 18, scale: 15, nullable: true),
                    minimum_nights = table.Column<int>(type: "integer", nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_properties", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "property_changes",
                columns: table => new
                {
                    sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    event_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    occurred_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    state_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    state_price = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    source_listing_id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    state_room_type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    state_neighbourhood = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    state_latitude = table.Column<decimal>(type: "numeric(18,15)", precision: 18, scale: 15, nullable: true),
                    state_longitude = table.Column<decimal>(type: "numeric(18,15)", precision: 18, scale: 15, nullable: true),
                    state_minimum_nights = table.Column<int>(type: "integer", nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_property_changes", x => x.sequence);
                });

            migrationBuilder.CreateTable(
                name: "calendar_days",
                columns: table => new
                {
                    property_id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    is_available = table.Column<bool>(type: "boolean", nullable: false),
                    minimum_nights = table.Column<int>(type: "integer", nullable: false),
                    maximum_nights = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_calendar_days", x => new { x.property_id, x.date });
                    table.ForeignKey(
                        name: "FK_calendar_days_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "publications",
                columns: table => new
                {
                    property_id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    channel_id = table.Column<long>(type: "bigint", nullable: false),
                    external_property_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    published = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_publications", x => new { x.property_id, x.channel_id });
                    table.ForeignKey(
                        name: "FK_publications_channels_channel_id",
                        column: x => x.channel_id,
                        principalTable: "channels",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_publications_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "channels",
                columns: new[] { "id", "code", "created_at", "is_enabled", "name", "updated_at" },
                values: new object[,]
                {
                    { 1L, "ota-a", new DateTime(2026, 9, 29, 0, 0, 0, 0, DateTimeKind.Utc), true, "OTA A", new DateTime(2026, 9, 29, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { 2L, "ota-b", new DateTime(2026, 9, 29, 0, 0, 0, 0, DateTimeKind.Utc), true, "OTA B", new DateTime(2026, 9, 29, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { 3L, "ota-replace-simulator", new DateTime(2026, 9, 29, 0, 0, 0, 0, DateTimeKind.Utc), true, "OTA Replace Simulator", new DateTime(2026, 9, 29, 0, 0, 0, 0, DateTimeKind.Utc) }
                });

            migrationBuilder.CreateIndex(
                name: "IX_calendar_days_date_is_available",
                table: "calendar_days",
                columns: new[] { "date", "is_available" });

            migrationBuilder.CreateIndex(
                name: "IX_channels_code",
                table: "channels",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_properties_source_listing_id",
                table: "properties",
                column: "source_listing_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_property_changes_event_id",
                table: "property_changes",
                column: "event_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_property_changes_property_id_version",
                table: "property_changes",
                columns: new[] { "property_id", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_publications_channel_id_external_property_id",
                table: "publications",
                columns: new[] { "channel_id", "external_property_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_publications_channel_id_published",
                table: "publications",
                columns: new[] { "channel_id", "published" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "calendar_days");

            migrationBuilder.DropTable(
                name: "property_changes");

            migrationBuilder.DropTable(
                name: "publications");

            migrationBuilder.DropTable(
                name: "channels");

            migrationBuilder.DropTable(
                name: "properties");
        }
    }
}

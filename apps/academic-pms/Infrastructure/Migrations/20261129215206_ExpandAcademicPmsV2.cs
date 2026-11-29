using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace AcademicPms.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ExpandAcademicPmsV2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "experimental_data_provenance",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    scenario_key = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    rule_version = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    seed = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    source_snapshot = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    entity_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    entity_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_experimental_data_provenance", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "property_resources",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    parent_resource_id = table.Column<Guid>(type: "uuid", nullable: true),
                    resource_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    is_reservable = table.Column<bool>(type: "boolean", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_property_resources", x => x.id);
                    table.UniqueConstraint("AK_property_resources_id_property_id", x => new { x.id, x.property_id });
                    table.CheckConstraint("CK_property_resources_parent_not_self", "parent_resource_id IS NULL OR parent_resource_id <> id");
                    table.ForeignKey(
                        name: "FK_property_resources_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_property_resources_property_resources_parent_resource_id_pr~",
                        columns: x => new { x.parent_resource_id, x.property_id },
                        principalTable: "property_resources",
                        principalColumns: new[] { "id", "property_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "publication_operations",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    property_id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    channel_id = table.Column<long>(type: "bigint", nullable: false),
                    operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sequence = table.Column<long>(type: "bigint", nullable: false),
                    operation = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    observed_state = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    external_property_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    result_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    result_message = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    requested_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_publication_operations", x => x.id);
                    table.CheckConstraint("CK_publication_operations_kind", "operation IN ('Publish','Close','Open','Remove')");
                    table.CheckConstraint("CK_publication_operations_observed_state", "observed_state IS NULL OR observed_state IN ('Absent','Published','Closed','Removed')");
                    table.CheckConstraint("CK_publication_operations_status", "status IN ('Requested','Succeeded','Failed','OutcomeUnknown')");
                    table.ForeignKey(
                        name: "FK_publication_operations_publications_property_id_channel_id",
                        columns: x => new { x.property_id, x.channel_id },
                        principalTable: "publications",
                        principalColumns: new[] { "property_id", "channel_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "maintenance_orders",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    resource_id = table.Column<Guid>(type: "uuid", nullable: true),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    starts_on = table.Column<DateOnly>(type: "date", nullable: false),
                    ends_on = table.Column<DateOnly>(type: "date", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    scenario_key = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_maintenance_orders", x => x.id);
                    table.CheckConstraint("CK_maintenance_orders_dates", "ends_on > starts_on");
                    table.CheckConstraint("CK_maintenance_orders_status", "status IN ('Scheduled','InProgress','Completed','Cancelled')");
                    table.ForeignKey(
                        name: "FK_maintenance_orders_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_maintenance_orders_property_resources_resource_id_property_~",
                        columns: x => new { x.resource_id, x.property_id },
                        principalTable: "property_resources",
                        principalColumns: new[] { "id", "property_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "operational_changes",
                columns: table => new
                {
                    sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    resource_id = table.Column<Guid>(type: "uuid", nullable: true),
                    change_kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    starts_on = table.Column<DateOnly>(type: "date", nullable: false),
                    ends_on = table.Column<DateOnly>(type: "date", nullable: false),
                    occurred_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_operational_changes", x => x.sequence);
                    table.CheckConstraint("CK_operational_changes_dates", "ends_on > starts_on");
                    table.CheckConstraint("CK_operational_changes_kind", "change_kind IN ('CalendarSnapshotImported','RateDefined','ReservationCreated','MaintenanceScheduled')");
                    table.ForeignKey(
                        name: "FK_operational_changes_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_operational_changes_property_resources_resource_id_property~",
                        columns: x => new { x.resource_id, x.property_id },
                        principalTable: "property_resources",
                        principalColumns: new[] { "id", "property_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "pms_rates",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    resource_id = table.Column<Guid>(type: "uuid", nullable: true),
                    starts_on = table.Column<DateOnly>(type: "date", nullable: false),
                    ends_on = table.Column<DateOnly>(type: "date", nullable: false),
                    nightly_amount = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    currency_code = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    scenario_key = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pms_rates", x => x.id);
                    table.CheckConstraint("CK_pms_rates_amount", "nightly_amount >= 0");
                    table.CheckConstraint("CK_pms_rates_currency", "currency_code ~ '^[A-Z]{3}$'");
                    table.CheckConstraint("CK_pms_rates_dates", "ends_on > starts_on");
                    table.ForeignKey(
                        name: "FK_pms_rates_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_pms_rates_property_resources_resource_id_property_id",
                        columns: x => new { x.resource_id, x.property_id },
                        principalTable: "property_resources",
                        principalColumns: new[] { "id", "property_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "reservations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    resource_id = table.Column<Guid>(type: "uuid", nullable: true),
                    starts_on = table.Column<DateOnly>(type: "date", nullable: false),
                    ends_on = table.Column<DateOnly>(type: "date", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    guest_count = table.Column<int>(type: "integer", nullable: false),
                    agreed_amount = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: true),
                    currency_code = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    scenario_key = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_reservations", x => x.id);
                    table.CheckConstraint("CK_reservations_agreed_amount", "agreed_amount IS NULL OR agreed_amount >= 0");
                    table.CheckConstraint("CK_reservations_agreed_price_pair", "(agreed_amount IS NULL) = (currency_code IS NULL)");
                    table.CheckConstraint("CK_reservations_currency", "currency_code IS NULL OR currency_code ~ '^[A-Z]{3}$'");
                    table.CheckConstraint("CK_reservations_dates", "ends_on > starts_on");
                    table.CheckConstraint("CK_reservations_guest_count", "guest_count > 0");
                    table.CheckConstraint("CK_reservations_status", "status IN ('Requested','Confirmed','CheckedIn','Completed','Cancelled','Rejected')");
                    table.ForeignKey(
                        name: "FK_reservations_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_reservations_property_resources_resource_id_property_id",
                        columns: x => new { x.resource_id, x.property_id },
                        principalTable: "property_resources",
                        principalColumns: new[] { "id", "property_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_experimental_data_provenance_entity_type_entity_id",
                table: "experimental_data_provenance",
                columns: new[] { "entity_type", "entity_id" });

            migrationBuilder.CreateIndex(
                name: "IX_experimental_data_provenance_scenario_key",
                table: "experimental_data_provenance",
                column: "scenario_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_maintenance_orders_property_id_starts_on_ends_on",
                table: "maintenance_orders",
                columns: new[] { "property_id", "starts_on", "ends_on" });

            migrationBuilder.CreateIndex(
                name: "IX_maintenance_orders_resource_id_property_id",
                table: "maintenance_orders",
                columns: new[] { "resource_id", "property_id" });

            migrationBuilder.CreateIndex(
                name: "IX_maintenance_orders_scenario_key",
                table: "maintenance_orders",
                column: "scenario_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_operational_changes_event_id",
                table: "operational_changes",
                column: "event_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_operational_changes_property_id_sequence",
                table: "operational_changes",
                columns: new[] { "property_id", "sequence" });

            migrationBuilder.CreateIndex(
                name: "IX_operational_changes_resource_id_property_id",
                table: "operational_changes",
                columns: new[] { "resource_id", "property_id" });

            migrationBuilder.CreateIndex(
                name: "IX_pms_rates_property_id_starts_on_ends_on",
                table: "pms_rates",
                columns: new[] { "property_id", "starts_on", "ends_on" });

            migrationBuilder.CreateIndex(
                name: "IX_pms_rates_resource_id_property_id",
                table: "pms_rates",
                columns: new[] { "resource_id", "property_id" });

            migrationBuilder.CreateIndex(
                name: "IX_pms_rates_scenario_key",
                table: "pms_rates",
                column: "scenario_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_property_resources_parent_resource_id_property_id",
                table: "property_resources",
                columns: new[] { "parent_resource_id", "property_id" });

            migrationBuilder.CreateIndex(
                name: "IX_property_resources_property_id_resource_key",
                table: "property_resources",
                columns: new[] { "property_id", "resource_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_publication_operations_operation_id",
                table: "publication_operations",
                column: "operation_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_publication_operations_property_id_channel_id_sequence",
                table: "publication_operations",
                columns: new[] { "property_id", "channel_id", "sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_reservations_property_id_starts_on_ends_on",
                table: "reservations",
                columns: new[] { "property_id", "starts_on", "ends_on" });

            migrationBuilder.CreateIndex(
                name: "IX_reservations_resource_id_property_id",
                table: "reservations",
                columns: new[] { "resource_id", "property_id" });

            migrationBuilder.CreateIndex(
                name: "IX_reservations_scenario_key",
                table: "reservations",
                column: "scenario_key",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "experimental_data_provenance");

            migrationBuilder.DropTable(
                name: "maintenance_orders");

            migrationBuilder.DropTable(
                name: "operational_changes");

            migrationBuilder.DropTable(
                name: "pms_rates");

            migrationBuilder.DropTable(
                name: "publication_operations");

            migrationBuilder.DropTable(
                name: "reservations");

            migrationBuilder.DropTable(
                name: "property_resources");
        }
    }
}

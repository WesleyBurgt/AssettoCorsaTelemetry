using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AssettoCorsaTelemetry.DAL.Migrations
{
    /// <inheritdoc />
    public partial class AddSessionPartitioning : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_PhysicsData",
                table: "PhysicsData");

            migrationBuilder.AddPrimaryKey(
                name: "PK_PhysicsData",
                table: "PhysicsData",
                columns: new[] { "Timestamp", "Id", "SessionId" });
            
            migrationBuilder.Sql("""
                                 SELECT add_dimension(
                                     'public."PhysicsData"',
                                     by_hash('SessionId', 4)
                                 );
                                 """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_PhysicsData",
                table: "PhysicsData");

            migrationBuilder.AddPrimaryKey(
                name: "PK_PhysicsData",
                table: "PhysicsData",
                columns: new[] { "Timestamp", "Id" });
        }
    }
}

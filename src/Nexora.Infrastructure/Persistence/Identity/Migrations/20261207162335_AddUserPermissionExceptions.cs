using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nexora.Infrastructure.Persistence.Identity.Migrations
{
    /// <inheritdoc />
    public partial class AddUserPermissionExceptions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "UserPermissionExceptions",
                schema: "identity",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PermissionId = table.Column<int>(type: "int", nullable: false),
                    Effect = table.Column<byte>(type: "tinyint", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModifiedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ModifiedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserPermissionExceptions", x => x.Id);
                    table.CheckConstraint("CK_UserPermissionExceptions_Effect", "[Effect] IN (0, 1)");
                    table.ForeignKey(
                        name: "FK_UserPermissionExceptions_Permissions_PermissionId",
                        column: x => x.PermissionId,
                        principalSchema: "identity",
                        principalTable: "Permissions",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_UserPermissionExceptions_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalSchema: "identity",
                        principalTable: "Users",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_UserPermissionExceptions_Users_ModifiedByUserId",
                        column: x => x.ModifiedByUserId,
                        principalSchema: "identity",
                        principalTable: "Users",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_UserPermissionExceptions_Users_UserId",
                        column: x => x.UserId,
                        principalSchema: "identity",
                        principalTable: "Users",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_UserPermissionExceptions_CreatedByUserId",
                schema: "identity",
                table: "UserPermissionExceptions",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_UserPermissionExceptions_ModifiedByUserId",
                schema: "identity",
                table: "UserPermissionExceptions",
                column: "ModifiedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_UserPermissionExceptions_PermissionId",
                schema: "identity",
                table: "UserPermissionExceptions",
                column: "PermissionId");

            migrationBuilder.CreateIndex(
                name: "IX_UserPermissionExceptions_UserId",
                schema: "identity",
                table: "UserPermissionExceptions",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "UX_UserPermissionExceptions_UserId_PermissionId",
                schema: "identity",
                table: "UserPermissionExceptions",
                columns: new[] { "UserId", "PermissionId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "UserPermissionExceptions",
                schema: "identity");
        }
    }
}

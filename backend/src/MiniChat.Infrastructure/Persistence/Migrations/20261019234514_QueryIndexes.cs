using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MiniChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class QueryIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_RoomMembers_RoomId_JoinedAtUtc_UserId",
                table: "RoomMembers",
                columns: new[] { "RoomId", "JoinedAtUtc", "UserId" },
                descending: new[] { false, true, true });

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_UnreadRecipient",
                table: "Notifications",
                column: "RecipientId",
                filter: "\"ReadAtUtc\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_RoomMembers_RoomId_JoinedAtUtc_UserId",
                table: "RoomMembers");

            migrationBuilder.DropIndex(
                name: "IX_Notifications_UnreadRecipient",
                table: "Notifications");
        }
    }
}

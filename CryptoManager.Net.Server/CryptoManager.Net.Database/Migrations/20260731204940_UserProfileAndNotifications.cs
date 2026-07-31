using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CryptoManager.Net.Database.Migrations
{
    /// <inheritdoc />
    public partial class UserProfileAndNotifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AvatarUrl",
                table: "Users",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "NotifyAlertEmail",
                table: "Users",
                type: "bit",
                nullable: false,
                defaultValue: false);

            // Default true (not false, unlike the other three notification flags) - Telegram alerts already
            // fire unconditionally today for existing users (admin-chat Copytrading journal alerts, and
            // per-user password-reset links whenever TelegramChatId is set) - this default preserves that
            // existing behavior instead of silently opting everyone out until they visit the new Profile
            // page. C# property initializers on User.cs don't affect already-migrated rows, only this
            // migration's own defaultValue does - see User.cs's NotifyAlertTelegram doc comment.
            migrationBuilder.AddColumn<bool>(
                name: "NotifyAlertTelegram",
                table: "Users",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "NotifyInfoEmail",
                table: "Users",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "NotifyInfoTelegram",
                table: "Users",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Username",
                table: "Users",
                type: "nvarchar(max)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AvatarUrl",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "NotifyAlertEmail",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "NotifyAlertTelegram",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "NotifyInfoEmail",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "NotifyInfoTelegram",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "Username",
                table: "Users");
        }
    }
}

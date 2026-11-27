using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlobDock.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddThumbnailDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "thumbnail_sha256",
                table: "files",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "thumbnail_size",
                table: "files",
                type: "bigint",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "thumbnail_sha256",
                table: "files");

            migrationBuilder.DropColumn(
                name: "thumbnail_size",
                table: "files");
        }
    }
}

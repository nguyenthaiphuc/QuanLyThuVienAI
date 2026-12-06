using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuanLyThuVien.Migrations
{
    /// <inheritdoc />
    public partial class RemoveAiSettingsTable : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AiSettings");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AiSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CustomSystemPrompt = table.Column<string>(type: "nvarchar(max)", maxLength: 8000, nullable: true),
                    EncryptedGeminiApiKey = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    EncryptedQdrantApiKey = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    GeminiChatModel = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    GeminiSpeechModel = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    IsChatbotEnabled = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    MaintenanceMessage = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    MaxAudioBytes = table.Column<int>(type: "int", nullable: true),
                    OllamaEmbeddingModel = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    OllamaEndpoint = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    QdrantBooksCollectionName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                    QdrantChunksCollectionName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                    QdrantEndpoint = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    SpeechTimeoutSeconds = table.Column<int>(type: "int", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UpdatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    VectorDimensions = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiSettings", x => x.Id);
                });
        }
    }
}
